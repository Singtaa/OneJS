# OneJS WebGL Plugin

Browser JavaScript bridge for WebGL builds.

## Architecture

In WebGL builds, JavaScript runs directly in the browser's JS engine (V8/SpiderMonkey) with JIT optimization, rather than in QuickJS compiled to WASM. This provides significant performance benefits.

```
┌─────────────────────────────────────────────────────────────┐
│                      Browser Environment                     │
├─────────────────────────────────────────────────────────────┤
│  Unity WASM Module                                           │
│      ↓                                                       │
│  C# Code (IL2CPP → WASM)                                    │
│      ↓ [DllImport("__Internal")]                            │
│  OneJSWebGL.jslib (mergeInto LibraryManager.library)        │
│      ↓                                                       │
│  Browser JavaScript (with JIT!)                              │
│      ↓                                                       │
│  QuickJSBootstrap.js (runs in browser context)              │
└─────────────────────────────────────────────────────────────┘
```

## Files

| File | Purpose |
|------|---------|
| `OneJSWebGL.jslib` | Emscripten library implementing qjs_* functions |
| `OneJSSLWeb.jslib` | Compiles shader language programs (WGSL or GLSL ES) on Unity's own device and draws them into a RenderTexture, on WebGPU inside Unity's own batch so a program sees this frame's scene; closure-private, reached only through `Runtime/SL/SLWeb.cs` |
| `OneJSSimPass.jslib` | Sim passes: one WGSL source with a fixed group 0 layout, its compute stepped in submit order and drawn into the scene texture each frame inside Unity's own batch, after the scene; builds on OJSL's device and texture handles, reached only through `Runtime/Models/ModelBridge.SimPass.cs` |

## How It Works

### C# → JavaScript (eval)
1. C# calls `qjs_eval()` via `[DllImport("__Internal")]`
2. Emscripten routes to `OneJSWebGL.jslib`
3. jslib uses browser's `eval()` to execute code
4. Result marshaled back via shared WASM heap

### JavaScript → C# (invoke)
1. JS calls `__cs_invoke()` (set up by bootstrap)
2. jslib marshals arguments to WASM heap structs
3. `makeDynCall` invokes C# callback delegate
4. C# processes request via reflection (same as native QuickJS path)
5. Result marshaled back to JS

### JS → C# Delegate Callbacks (events, delegate props)
When JS passes a function to C# (event subscription via `add_X`, delegate-typed
argument, or delegate property assignment):
1. Bootstrap's `__resolveValue` calls its realm's `__registerCallback(fn)`
   (installed by `OneJS.init()` on the page and by `OneJS.createRealm` in an
   iframe realm), which stores the function in its context's `registry` and
   returns an integer handle (one page counter, so handles never repeat)
2. The `{ __csCallbackHandle: N }` marker crosses the bridge as JSON;
   C# `ConvertToTargetType` wraps it in a cached delegate (`CreateDelegateWrapper`)
3. When C# raises the event, the delegate calls `qjs_invoke_callback` with the
   context it was made in, which looks up that context's registry, unmarshals args, and invokes the JS function
4. `__unregisterCallback(id)` frees the entry (bootstrap's `add_`/`remove_` and
   delegate-reassignment bookkeeping call it automatically)

Contract notes:
- Argument memory is owned by the C# caller (`InvokeCallback`/`NoAlloc` allocate
  and free): the jslib must not free it
- `outResultPtr` is null for the zero-alloc invoke family
- A handler that throws logs `console.error`. A call that wants no result still
  returns 0, so one broken JS handler can't abort remaining C# listeners on the
  same event; a call that wants one returns -5
- A stale handle returns -6 and a dead context -1. The C# wrappers warn once and
  carry on

### Event Dispatch (optimized)
1. C# calls `qjs_dispatch_event(ctx, ...)` directly (not eval)
2. jslib calls the context's realm's `__dispatchEvent()` with JSON parsed by that realm
3. Avoids eval overhead for high-frequency events

### Tick Loop (RAF)
In WebGL, the tick loop uses browser's native `requestAnimationFrame` instead of Unity's Update:
1. `__startWebGLTick()` called after script loads (`JSRunner.RunScript`)
2. Browser RAF drives `__webglTick()` every animation frame
3. Processes RAF callbacks, timeouts, intervals
4. Avoids PlayerLoop recursion (C# Update → JS → C# interop)

## Target Platform

- **Unity 6+** (Emscripten 3.1.38+)
- Uses `makeDynCall` (not deprecated `dynCall`)
- Uses `UTF8ToString` (not deprecated `Pointer_stringify`)

## Build Process

No special setup required:
- Plugin automatically included only in WebGL builds (via .meta settings)
- Editor/Play Mode continues using native QuickJS
- Just press Ctrl+B / Cmd+B to build

### Bundle Loading
The bundle ships as a TextAsset, as on every other platform (nothing goes through StreamingAssets):
1. `JSRunner` passes `_bundleAsset.text` to `qjs_eval`
2. The jslib runs it with indirect `eval()` in its context's global scope (the page's, or its iframe's; see gotcha 9); only the result string goes back through the C# buffer
3. `__startWebGLTick()` is called after it runs

## Implementation Status

### Phase 1: Basic Bridge ✅
- [x] `qjs_create` / `qjs_destroy`
- [x] `qjs_eval`: Execute JS in browser
- [x] `qjs_run_gc`: No-op (browser GC)
- [x] `qjs_execute_pending_jobs`: No-op (browser event loop)
- [x] Callback registration functions
- [x] `[MonoPInvokeCallback]` attributes for IL2CPP

### Phase 2: Full Interop ✅
- [x] `__cs_invoke`: Full argument marshaling (JS→C#)
- [x] `marshalValue`: JS values to WASM heap structs
- [x] `unmarshalValue`: WASM heap structs to JS values
- [x] Support for all InteropType values (primitives, strings, handles, vectors)
- [x] Memory management (alloc/free for strings, args, results)
- [x] Delegate/callback marshaling (`__registerCallback` registry + `qjs_invoke_callback`): JS functions as C# event handlers, delegate args, and delegate props; also powers `onPlay`/`onStop`

### Phase 3: Production Ready ✅
- [x] `qjs_dispatch_event`: Fast event dispatch (avoids eval)
- [x] Native RAF tick loop (avoids PlayerLoop recursion)
- [x] Platform defines injection (UNITY_WEBGL, etc.)
- [x] Bundle evaluated from the embedded TextAsset

## Key Differences from Native QuickJS

| Aspect | Native QuickJS | WebGL |
|--------|---------------|-------|
| JS Engine | QuickJS (interpreter) | Browser V8/SpiderMonkey (JIT) |
| Tick Loop | Unity Update → `__tick()` | Browser RAF → `__webglTick()` |
| Microtasks | `ExecutePendingJobs()` | Browser handles natively |
| GC | QuickJS GC | Browser GC |
| Event Dispatch | `DispatchEventFast` for most events, `qjs_eval()` for strings and fallback | `qjs_dispatch_event()` (fast path) |
| Delegate Callbacks | Native callback table (4096 slots) | Per-context `Map` registry (unbounded) |

## Gotchas

1. **Bootstrap timing**: The bootstrap runs before platform defines are set. Check for `__nativeRequestAnimationFrame` instead of `UNITY_WEBGL`.

2. **PlayerLoop recursion**: Never call back into C# from Unity's Update loop in a way that triggers more JS execution. Use native RAF instead.

3. **Large scripts**: Don't return large scripts through C# eval buffer. Execute directly in JS via `eval()`.

4. **performance.now()**: Don't override browser's `performance` object. Unity WebGL uses it.

5. **Shared global scope**: `qjs_eval` uses indirect eval, so the bootstrap and app code run in the **embedding page's** global scope, there is no isolation from the host website. Two rules follow:
   - All bootstrap polyfills (`URL`, `URLSearchParams`, `localStorage`, `sessionStorage`, `btoa`, `atob`, `queueMicrotask`, `performance`, `fetch`, `Headers`, `Response`, `AbortController`, `WebSocket`) are install-if-missing: on WebGL the browser natives win, the polyfills only exist for QuickJS. Never assign a polyfill to `globalThis` unconditionally, it would clobber the native for every script on the host page (e.g. a non-iterable `URLSearchParams` breaks Next.js routing).
   - The whole bootstrap body lives inside an IIFE, because in sloppy-mode indirect eval **top-level `function`/`var` declarations also become own properties of the host page's `window`** (a top-level `function addEventListener(element, ...)` shadows `EventTarget.prototype.addEventListener` for the entire page). Keep every new declaration inside the IIFE; anything needed by the user bundle, C#, or the jslib must be exported explicitly via `globalThis.*`.

6. **Timer overrides capture the host page** (known limitation, mitigated by teardown): `setTimeout`/`setInterval`/`requestAnimationFrame` are intentionally replaced with tick-queue versions (React must run on OneJS's tick), but because the global scope is shared, everything registered after boot is rerouted, **including Unity's own main loop**: Emscripten's `MainLoop.requestAnimationFrame` resolves the bare global at call time, so every Unity frame runs from inside `__webglTick`. While the app runs this is invisible; the sharp edge is context destruction. Destroying a context therefore calls its realm's `__teardownTimers()`, which stops the RAF tick, migrates still-pending queue entries onto native timers, restores the native functions, and, when anything was migrated, leaves thin `clear*`/`cancel*` wrappers that route old override ids (always >= `1 << 30`, so they never collide with the browser's small sequential ids) to the migrated native timers; with nothing pending, the raw natives come back untouched. Additionally, `invokeCs`, the zero-alloc invoke, and `releaseHandle` refuse calls once their realm's context is destroyed (one-time console warning): page-scope JS outlives the C# context, and after `Application.Quit` / `unityInstance.Quit()` a surviving module-level interval would otherwise dynCall into a shut-down IL2CPP runtime. Supporting mechanics: the true natives are stashed once per page in `globalThis.__onejsNativeTimers` so a bootstrap re-eval never captures a predecessor's overrides as "native"; a new bootstrap generation retires the previous one (stops its tick, migrates its queues) before installing itself; the scheduler clock seeds from `performance.now()` so pre-first-tick timers keep their real due times; and the override `clear*`/`cancel*` fall through to the natives for ids they do not own. Due timers run one per task through a `MessageChannel` (so the browser drains microtasks between them, as with its own timers); a hop still queued at teardown finds the pass cleared and runs nothing, and what it had not reached is migrated with the rest. All of this is pinned by `Tests/QuickJSSchedulerTests.cs`. A real fix for the capture itself still requires isolating OneJS execution in its own realm (iframe/ShadowRealm) or scoping the overrides to OneJS code only.

7. **`marshalValue` ordering and duck-typing**: `marshalValue` re-implements the native C marshaler's JS→C# conversion, so any classification difference is a platform-specific bug. Two hard rules: (a) objects carrying `__type` (JSON-round-tripped C# structs, e.g. `Translate` returned by a data-only-struct ctor) must cross as `TYPE_JSON_OBJECT` **before** any vector duck-typing, their `x`/`y`/`z` members can be nested structs, and `HEAPF32` writes would mangle them into NaN; (b) the Vector3/Vector4/Color duck-checks require `typeof === "number"` members, never just `!== undefined`. C# rebuilds `__type` payloads via `DeserializeFromDict`.

8. **A Color's type hint is a shared buffer**: C# marks a Vector4-packed `Color` with the `"color"` typeHint that `unmarshalValue` (and the native `interop_value_to_js`) turn into `{r, g, b, a}`. That hint is one process-wide buffer registered through `qjs_set_shared_type_hint`, because a Color crosses on paths that promise no allocation. The two places that free a C#-allocated result hint (`invokeCs` and the zero-alloc invoke) must skip that pointer; freeing it once leaves every later Color reading from freed heap.

9. **One realm per context**: a context's bootstrap and app own their realm's globals (`__dispatchEvent`, `__eventAPI`, the timer overrides, `__onTeardown`/`__runTeardown`, `__root`), so two contexts cannot share one. `qjs_create` hands out a fresh id per context, never reused, and C# passes it back on every call. The first context, or any created while no other holds the page, runs in the page's realm exactly as a single runner always has. One created while the page realm is taken gets a hidden same-origin iframe (`data-onejs-context` = its id): `OneJS.createRealm` installs that realm's bridge globals bound to the context, gives it the page's `performance` and pre-seeds `__onejsNativeTimers` with the page's true natives, so its tick runs on the page's animation frames and clock (a `display:none` iframe gets none of its own). `qjs_eval`, `qjs_dispatch_event` and `qjs_invoke_callback` route by id; destroying an iframe context tears down its timers and removes the iframe, and leaves the page's alone. What follows the page realm only: the wheel normaliser, which listens on the page's `document` and so goes when the page realm's context does, and any app code that reaches the DOM, which in an iframe realm sees the iframe's empty document. The container's `Tools/webgl-multi-runner` checks two runners in a real browser.

10. **A strict bundle's `__exports`**: an indirect eval gives strict code its own variable environment, so a strict bundle's top-level `var __exports` would stay out of the global scope, where QuickJS's global script puts it, and `JsHost.RegisterExport` would never find `onPlay`/`onStop`. Every scaffolded app is strict (its tsconfig has `strict: true`). `qjs_eval` therefore appends one statement to code that declares `var __exports`, publishing it as `globalThis.__exports` from inside that scope; other top-level declarations stay private, and other evals are untouched. `Tests/WebGL~/qjs-eval.test.mjs` runs `qjs_eval` in node, whose indirect eval scopes as a browser's does: `node --test "Tests/WebGL~/qjs-eval.test.mjs"`.

11. **Wheel events are resent**: Unity keeps only the sign and the number of wheel events, so the bootstrap's listener stops the browser's own over the canvas and sends Unity one event for each 4 px of travel, the first at once. `OneJS.WheelScroll.ReportPage` gets what those notches leave over, which is how a ScrollView moves by the pixel. `Tests/WebGL~/wheel.test.mjs` runs the listener in node.
