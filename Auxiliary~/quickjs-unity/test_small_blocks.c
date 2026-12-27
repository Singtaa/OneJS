// What small_blocks.h promises, checked without Unity. Exits non-zero and says which line failed.
//   cc -g -fsanitize=address,undefined -Iquickjs -Isrc -o /tmp/tsb test_small_blocks.c quickjs/libquickjs.a -lm -lpthread && /tmp/tsb
#include <assert.h>
#include <stdio.h>
#include "small_blocks.h"
#undef assert
#define assert(x) do { if (!(x)) { fprintf(stderr, "FAILED line %d: %s\n", __LINE__, #x); exit(1); } } while (0)

typedef struct { JSMallocState s; SBHeap h; } Mem;
static void begin(Mem* m) {
    memset(m, 0, sizeof *m); m->s.malloc_limit = (size_t)-1; m->s.opaque = &m->h; m->h.pages = -1;
}
static unsigned seed = 1;
static unsigned roll(void) { seed = seed * 1103515245u + 12345u; return seed >> 8; }

// Blocks of every size, taken, grown, shrunk and returned at random: nobody writes into anybody else's.
static void churn(Mem* m, int steps) {
    enum { N = 4000 }; static unsigned char* p[N]; static size_t n[N]; memset(p, 0, sizeof p);
    for (int i = 0; i < steps; i++) {
        int k = roll() % N; unsigned char mark = (unsigned char)(k * 7 + 1);
        if (p[k]) for (size_t j = 0; j < n[k]; j++) assert(p[k][j] == mark);
        size_t want = 1 + roll() % (roll() % 8 ? 256 : 5000);
        if (!p[k]) p[k] = sb_malloc(&m->s, want);
        else if (roll() % 2) { sb_free(&m->s, p[k]); p[k] = NULL; continue; }
        else p[k] = sb_realloc(&m->s, p[k], want);
        assert(p[k] && ((uintptr_t)p[k] & 15) == 0 && sb_size(p[k]) >= want);
        n[k] = want; memset(p[k], mark, want);
    }
    for (int k = 0; k < N; k++) sb_free(&m->s, p[k]);
    assert(m->s.malloc_count == 0 && m->s.malloc_size == 0);
}

#if !defined(_WIN32)
static void* one_thread(void* out) {
    SBHeap h;
    for (int i = 0; i < 40; i++) {
        JSRuntime* rt = sb_new_runtime(&h); JSContext* ctx = JS_NewContext(rt);
        const char* code = "let a = []; for (let i = 0; i < 20000; i++) a.push([i, { i }]); a.filter((x) => x[1].i === x[0]).length";
        JSValue v = JS_Eval(ctx, code, strlen(code), "t.js", 0); int n = 0; JS_ToInt32(ctx, &n, v); JS_FreeValue(ctx, v);
        if (n != 20000) *(int*)out = 1;
        JS_FreeContext(ctx); JS_FreeRuntime(rt); sb_end(&h);
    }
    return NULL;
}
#endif

int main(void) {
    SBHeap h; JSRuntime* rt = sb_new_runtime(&h); assert(rt && sb.base);
    JS_FreeRuntime(rt); sb_end(&h);

    static Mem a, b; begin(&a); begin(&b);
    churn(&a, 2000000); churn(&b, 200000);
    void* x = sb_malloc(&a.s, 256); void* y = sb_malloc(&a.s, 257); assert(sb_mine(x) && !sb_mine(y)); sb_free(&a.s, x); sb_free(&a.s, y);
    x = sb_malloc(&a.s, 40); a.s.malloc_limit = a.s.malloc_size + 10; assert(!sb_malloc(&a.s, 100) && !sb_realloc(&a.s, x, 200)); a.s.malloc_limit = (size_t)-1; sb_free(&a.s, x);

    // Returned pages are used again: a thousand short lives take no more addresses than one.
    sb_end(&a.h); sb_end(&b.h); int used = sb.used;
    for (int i = 0; i < 1000; i++) { begin(&a); for (int j = 0; j < 3000; j++) sb_malloc(&a.s, 64); sb_end(&a.h); }
    assert(sb.used == used);

    // Past the end of the stretch the system serves on.
    begin(&a); void* last = NULL; for (size_t i = 0; i < SB_PAGES * (SB_PAGE / 256) + 1000; i++) { last = sb_malloc(&a.s, 256); assert(last); }
    assert(!sb_mine(last)); sb_free(&a.s, last); sb_end(&a.h); // The other 999 leak, on purpose.

#if !defined(_WIN32)
    pthread_t t[8]; int bad[8] = { 0 };
    for (int i = 0; i < 8; i++) pthread_create(&t[i], NULL, one_thread, &bad[i]);
    for (int i = 0; i < 8; i++) { pthread_join(t[i], NULL); assert(!bad[i]); }
#endif
    puts("small blocks: all fine");
    return 0;
}
