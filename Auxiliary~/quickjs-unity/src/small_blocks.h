// Memory for what JavaScript makes and throws away all the time: objects, small arrays, closures, short strings.
//
// QuickJS asks for three blocks to make one small array and gives them back a moment later, thousands of times a
// frame. The system's malloc takes locks and checks for each of them; this takes a block off a list and puts it back.
// Blocks of up to 256 bytes come from here, anything bigger from the system as before.
//
// One stretch of addresses is set aside for the process and handed out in 64 KB pages, each cut into blocks of one
// size, so an address alone tells whose block it is and how big. A page belongs to one runtime until that runtime
// ends. A runtime is used by one thread at a time, so only taking and returning pages needs a lock.
// When the stretch is used up, or can't be had, everything comes from the system.
// Built with SB_OFF everything comes from the system: quickjs-ng, which the MSVC build uses, wants other functions.
#ifndef SMALL_BLOCKS_H
#define SMALL_BLOCKS_H

#ifdef SB_OFF
#include "quickjs.h"
typedef int SBHeap;
static JSRuntime* sb_new_runtime(SBHeap* h) { *h = 0; return JS_NewRuntime(); }
static void sb_end(SBHeap* h) { (void)h; }
#else

#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#if defined(_WIN32)
#include <windows.h>
#include <malloc.h>
#else
#include <pthread.h>
#include <sys/mman.h>
#if defined(__APPLE__)
#include <malloc/malloc.h>
#else
#include <malloc.h>
#endif
#endif
#include "quickjs.h"

#define SB_PAGE_BITS 16
#define SB_PAGE ((size_t)1 << SB_PAGE_BITS)
#define SB_PAGES (sizeof(void*) == 8 ? 4096 : 512) // 256 MB of addresses, 32 MB on a 32-bit phone
#define SB_BIGGEST 256
#define SB_CLASSES (SB_BIGGEST / 16)

typedef struct SBBlock { struct SBBlock* next; } SBBlock;

typedef struct {
    SBBlock* free[SB_CLASSES];
    char* fresh[SB_CLASSES]; // The part of the newest page that was never handed out
    char* fresh_end[SB_CLASSES];
    int pages;               // First of this runtime's pages, -1 for none
} SBHeap;

static struct {
    char* base;              // NULL until the first runtime, and for good when no addresses could be had
    int tried, used, free;   // `used` pages were handed out at least once; `free` heads the list of returned ones
    uint8_t size16[4096];    // What a page is cut into, in sixteens
    int next[4096];
} sb = { .free = -1 };

#if defined(_WIN32)
static SRWLOCK sb_lock = SRWLOCK_INIT;
#define SB_LOCK() AcquireSRWLockExclusive(&sb_lock)
#define SB_UNLOCK() ReleaseSRWLockExclusive(&sb_lock)
static char* sb_reserve(size_t size) { return (char*)VirtualAlloc(NULL, size, MEM_RESERVE, PAGE_NOACCESS); }
static int sb_commit(char* page) { return VirtualAlloc(page, SB_PAGE, MEM_COMMIT, PAGE_READWRITE) != NULL; }
static void sb_give_back(char* page) { VirtualFree(page, SB_PAGE, MEM_DECOMMIT); }
static size_t sb_system_size(const void* p) { return _msize((void*)p); }
#else
static pthread_mutex_t sb_lock = PTHREAD_MUTEX_INITIALIZER;
#define SB_LOCK() pthread_mutex_lock(&sb_lock)
#define SB_UNLOCK() pthread_mutex_unlock(&sb_lock)
static char* sb_reserve(size_t size) {
    void* p = mmap(NULL, size, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANON | MAP_NORESERVE, -1, 0);
    return p == MAP_FAILED ? NULL : (char*)p;
}
#if defined(__APPLE__)
// The pair of calls that takes a returned page off the app's memory count, which iOS stops apps by.
static int sb_commit(char* page) { madvise(page, SB_PAGE, MADV_FREE_REUSE); return 1; }
static void sb_give_back(char* page) { madvise(page, SB_PAGE, MADV_FREE_REUSABLE); }
static size_t sb_system_size(const void* p) { return malloc_size(p); }
#else
static int sb_commit(char* page) { (void)page; return 1; }
static void sb_give_back(char* page) { madvise(page, SB_PAGE, MADV_DONTNEED); }
static size_t sb_system_size(const void* p) { return malloc_usable_size((void*)p); }
#endif
#endif

static inline int sb_mine(const void* p) { return sb.base && (size_t)((const char*)p - sb.base) < SB_PAGES * SB_PAGE; }
static inline size_t sb_size(const void* p) {
    return sb_mine(p) ? (size_t)sb.size16[((const char*)p - sb.base) >> SB_PAGE_BITS] << 4 : sb_system_size(p);
}

static void* sb_new_page(SBHeap* h, int c) {
    int page = -1;
    SB_LOCK();
    if (sb.base) {
        if (sb.free >= 0) { page = sb.free; sb.free = sb.next[page]; }
        else if (sb.used < (int)SB_PAGES) page = sb.used++;
        if (page >= 0 && !sb_commit(sb.base + ((size_t)page << SB_PAGE_BITS))) { sb.next[page] = sb.free; sb.free = page; page = -1; }
        if (page >= 0) { sb.size16[page] = (uint8_t)(c + 1); sb.next[page] = h->pages; h->pages = page; }
    }
    SB_UNLOCK();
    if (page < 0) return NULL;
    size_t size = (size_t)(c + 1) << 4;
    char* p = sb.base + ((size_t)page << SB_PAGE_BITS);
    h->fresh[c] = p + size;
    h->fresh_end[c] = p + SB_PAGE / size * size;
    return p;
}

static inline void* sb_take(SBHeap* h, size_t size) {
    if (size > SB_BIGGEST) return malloc(size);
    int c = (int)((size - 1) >> 4);
    SBBlock* b = h->free[c];
    if (b) { h->free[c] = b->next; return b; }
    if (h->fresh[c] != h->fresh_end[c]) { char* p = h->fresh[c]; h->fresh[c] += (size_t)(c + 1) << 4; return p; }
    void* p = sb_new_page(h, c);
    return p ? p : malloc(size);
}

static void* sb_malloc(JSMallocState* s, size_t size) {
    if (s->malloc_size + size > s->malloc_limit) return NULL;
    void* p = sb_take((SBHeap*)s->opaque, size);
    if (!p) return NULL;
    s->malloc_count++;
    s->malloc_size += sb_size(p);
    return p;
}

static void sb_free(JSMallocState* s, void* p) {
    if (!p) return;
    size_t size = sb_size(p);
    s->malloc_count--;
    s->malloc_size -= size;
    if (!sb_mine(p)) { free(p); return; }
    SBHeap* h = (SBHeap*)s->opaque;
    ((SBBlock*)p)->next = h->free[(size >> 4) - 1];
    h->free[(size >> 4) - 1] = (SBBlock*)p;
}

static void* sb_realloc(JSMallocState* s, void* p, size_t size) {
    if (!p) return size ? sb_malloc(s, size) : NULL;
    if (!size) { sb_free(s, p); return NULL; }
    size_t old = sb_size(p);
    if (size <= old && sb_mine(p)) return p;
    if (s->malloc_size + size - old > s->malloc_limit) return NULL;
    if (!sb_mine(p)) {
        void* q = realloc(p, size);
        if (q) s->malloc_size += sb_size(q) - old;
        return q;
    }
    void* q = sb_malloc(s, size);
    if (!q) return NULL;
    memcpy(q, p, old);
    sb_free(s, p);
    return q;
}

static const JSMallocFunctions sb_functions = { sb_malloc, sb_free, sb_realloc, sb_size };

static JSRuntime* sb_new_runtime(SBHeap* h) {
    memset(h, 0, sizeof *h);
    h->pages = -1;
    SB_LOCK();
    if (!sb.tried) { sb.tried = 1; sb.base = sb_reserve(SB_PAGES * SB_PAGE); }
    SB_UNLOCK();
    return JS_NewRuntime2(&sb_functions, h);
}

// Only once the runtime is gone: everything that lived in its pages goes with them.
static void sb_end(SBHeap* h) {
    SB_LOCK();
    for (int page = h->pages; page >= 0;) {
        int next = sb.next[page];
        sb_give_back(sb.base + ((size_t)page << SB_PAGE_BITS));
        sb.next[page] = sb.free;
        sb.free = page;
        page = next;
    }
    SB_UNLOCK();
    h->pages = -1;
}

#endif
#endif
