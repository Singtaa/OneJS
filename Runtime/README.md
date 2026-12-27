# OneJS Runtime

Core C# runtime for QuickJS integration with Unity.

## Platform Support

| Platform | JS Engine | Notes |
|----------|-----------|-------|
| Editor/Standalone | Native QuickJS | `libquickjs_unity.dylib`, `quickjs_unity.dll`, `libquickjs_unity.so` |
| Android | Native QuickJS | `libquickjs_unity.so` per ABI (arm64-v8a, armeabi-v7a, x86_64) |
| iOS | Native QuickJS | Statically linked (`__Internal`) |
| WebGL | Browser JS | Via `OneJSWebGL.jslib`: runs with JIT! |

For WebGL details, see `../Plugins/WebGL/README.md`; for the native libraries, `../Plugins/README.md`.

**Engine modules.** Naming a type from an engine module OneJS does not use yet means declaring `com.unity.modules.<name>` in the package's `package.json`. CI builds its host project from that list, so an undeclared module fails there even though a project with every module enabled compiles fine.

## Files

| File | Purpose |
|------|---------|
| `QuickJSContext.cs` | Managed wrapper for QuickJS context (Eval, ExecutePendingJobs, callbacks) |
| `QuickJSUIBridge.cs` | UI Toolkit integration, event delegation, scheduling (RAF, timers) |
| `JSRunner.cs` | MonoBehaviour entry point with auto-scaffolding and live reload |
| `RootCarts.cs` | Editor only: the root carts a runner can link by name (`<root>/*/oj.json`), name resolution and its refusals, and the paths a cart builds to |
| `JSPad.cs` | Inline TSX runner with no external working directory |
| `JsHost.cs` | The context, globals, onPlay/onStop, tick and rebuild JSRunner and JSPad share (internal) |
| `ScaffoldRecord.cs` | `~/.onejs/scaffold`: the default files a working directory has been given (see Auto-Scaffolding) |
| `JsFunctionBinding.cs` | Backs `GetJSFunction`: a named JS function as a typed C# delegate |
| `JsLog.cs` | Routes JS console output to the matching Unity log level (the bootstrap encodes it, and names the bridge on an error line); an error with JS frames logs as a `JSException` read through that bridge's source map; `ErrorCount`/`LastError` for tests |
| `JSException.cs` | A JS error as C# sees it: `Message` is the JS text, `StackTrace` the (source-mapped) JS frames in Unity's form, so `Debug.LogException` links the Console entry to the script. `QuickJSContext.Eval` throws it, and so does a JS callback C# invokes (`onPlay`, a delegate handler), whose error the native library keeps for `qjs_take_last_error` |
| `OneJSLog.cs` | `OneJSLog.Exception(message, ex, context, translate)`: how OneJS logs a caught exception, through `Debug.LogException` with its stack. A text log of a caught exception is an expected failure listed in `ExceptionLoggingGuardTests` with its reason |
| `AssemblyInfo.cs` | `InternalsVisibleTo` for `OneJS.Runtime.InputSystem` (`JSRunner.AddInputSystemModule`) and `OneJS.Tests` (`JsHost`) |
| `Janitor.cs` | Marker component for live reload cleanup of JS-created GameObjects |
| `Network.cs` | Fetch API implementation using UnityWebRequest; `LoadTextureFromUrl` for `<Image src>` on a URL, with `readable` false for a picture that is only drawn, which then keeps no pixels in memory beside the GPU's; `LoadFontFromUrl` for a game's own font file |
| `LiveObjects.cs` | `CountJson(largest)`: the meshes, textures, render textures, materials, GameObjects and compute buffers alive now, with their bytes in memory and on the GPU apart, the animation and sound clips by count alone, the handles JavaScript holds by C# type (and how many of those objects are already destroyed), and Unity's and C#'s heaps: count twice to find what was never let go |
| `JsonText.cs` | The one escaper for text going into JSON that JS parses (events, structs, fetch answers), half a surrogate pair included |
| `Fonts.cs` | A dynamic SDF font asset from a .ttf or .otf file's bytes (written once to the temporary cache, since Unity reads a font only from a path); `Release` empties its atlas without destroying it, since a font destroyed the frame it drew new glyphs throws from the next text update; `DefinitionOf` for a style's font |
| `WebSocketBridge.cs` | WebSocket on native platforms (`ClientWebSocket` on background threads, events drained per context in `Tick`); WebGL uses the browser's |
| `PerElementEventSupport.cs` | Per-element C# handlers for events that never pass the root (captured pointer events, `GeometryChangedEvent`) and for ones registered only where JS listens (mouse, input, transition) |
| `PointerEvents.cs` | `MoveEventsEnabled`: whether pointermove reaches JS at all (off saves ~0.6KB/frame when polling) |
| `FileSystem.cs` | File system access for runtime loading (readTextFile, writeTextFile, etc.) |
| `AssetLoader.cs` | Async resource loading (loadResourceAsync) wrapping Resources.LoadAsync |
| `SourceMapParser.cs` | Parses source maps for error stack trace translation; `Load` resolves sources to paths from the project root, which the Console can open |
| `VirtualClock.cs` | Deterministic stand-in for engine realtime; lets an offline renderer frame-step the UI (see below) |
| `TimerDrain.cs` | The host's half of the timer drain on QuickJS: runs the calling context's pending jobs between due timers, and says whether the frame budget applies (see Scheduling) |
| `TickClock.cs` | The dt shader effects, particles and 2D physics tick by, read from `VirtualClock` (see below) |
| `Pack.cs` | Pack asset for packaged UI modules (namespace/slug identity, optional content version). Keeps the script GUID `UICartridge.cs` had, so assets made as UICartridge load as Pack |
| `PackTypeGenerator.cs` | Generates TypeScript declarations for pack types (`__pack`, plus `__cart` marked deprecated) |
| `PackUtils.cs` | Extracting packs to a runner's pack folder and exposing them to JS, used by JSRunner and JSPad |
| `RunnerUtils.cs` | Context setup helpers JSRunner and JSPad share: JS string escaping, stylesheets, platform defines |
| `UICartridge.cs` | Obsolete abstract base of `Pack`, so anything typed `UICartridge` still holds and finds a pack |
| `CartridgeUtils.cs`, `CartridgeTypeGenerator.cs` | Obsolete forwarders for the names from before cartridges became packs |
| `StyleBridge.cs` | Batched style + class-list application; typed IStyle setters for common props (no reflection), reflection fallback for the long tail; a null value clears the inline value (`ClearsNull`), which is how onejs-react sends a removed key; transforms and the common lengths, floats and colours read as plain data without `ConvertToTargetType` (`TakesPlainTransforms` tells onejs-elements it may send `scale`, `rotate`, `translate` and `transformOrigin` that way); `fontFamily` and `unityFontDefinition` take a loaded font (a name warns once) |
| `PainterBridge.cs` | Batched vector drawing: replays a Painter2D command buffer in one crossing |
| `TreeViewBridge.cs` | TreeView data plumbing: wraps the generic `SetRootItems<T>` (generic methods are unreachable from JS) taking the tree as parallel pre-order int arrays with data kept JS-side, plus int[] selection getters (`IEnumerable<int>` cannot cross) |
| `Particles/ParticleSystem2D.cs` | 2D particle system: C#-owned SoA sim + quad mesh write inside a host element |
| `Particles/ParticleBridge.cs` | JS entry (`Create`), live-system registry, `TickAll` (driven from `QuickJSUIBridge.TickSystems()`) |
| `Particles/ParticleWire.cs` | Versioned wire schema + validation (the C#-JS contract; parity with onejs-react particles.test.ts) |
| `Physics2D/Physics2DBridge.cs` | JS entry for 2D physics worlds, `TickAll`, `DisposeOwnedBy` / `DisposeAll` (same shape as `ParticleBridge`) |
| `Physics2D/PhysicsWorld2D.cs` | A script-simulated Unity 2D physics world (`Rigidbody2D`) whose bodies drive VisualElements by `transform.position`; contacts come back as one flat event buffer |
| `Physics2D/Physics2DWire.cs` | Versioned wire schema (v1) shared with onejs-unity `src/physics2d/index.ts`; change both together |
| `Physics2D/ElementPlacer.cs` | Moves many elements in one call: `Register` an element once, then `PlaceMany([id, x, y, degrees, ...])` sets each one's translate and rotate so its centre lands at (x, y). How ojplay's Rapier 2D worlds carry their elements |
| `Lighting/LightBaker.cs` | Runtime baked light on the GPU: sky and bounced light into a lightmap for static triangles and a probe grid as spherical harmonics, a slice at a time (see `Lighting/README.md`) |
| `Lighting/Bvh.cs`, `Lighting/ProbeSolve.cs` | The bake's triangle hierarchy, and its probe sums turned into Unity's ambient probe format with probes inside solids filled from outside |
| `Lighting/LightFile.cs` | A finished bake (lightmap and probes) as one PNG, and back |
| `Models/ModelBridge.cs` | 3D models for ojplay's `useScene`: `.glb` loads, models made from arrays, actors, sun, ambient, fog and point lights by handle (optional assembly, needs glTFast) |
| `Models/ModelBridge.Packs.cs` | Loads actor prefabs from verified Unity AssetBundle bytes. Packed templates share the bundle's lifetime and use the same skin and animation preparation as glTF. |
| `Models/ModelBridge.LoadBudget.cs` | `LoadBudget`: the milliseconds a frame loading models may take, shared by every load in flight; 0 keeps glTFast's own agent |
| `Models/ModelBridge.Scatter.cs` | Copies of a model that never move, drawn in chunks from a copy texture with no GameObject |
| `Models/ModelBridge.SceneTexture.cs` | The scene drawn into a shared texture a program reads, while anything reads it |
| `Models/ModelBridge.SimPass.cs` | Sim passes (onejs-play's `scene.simPass`): a game's WGSL particles stepped and drawn into the scene texture through `Plugins/WebGL/OneJSSimPass.jslib`, WebGPU pages only, saying why elsewhere |
| `Models/ModelBridge.SceneDepth.cs` | The scene's distances in metres, in a shared texture a program reads, drawn by the pipeline's `ISceneDepthPipeline` (URP: `Models/URP/UrpSceneDepth.cs`, shader `Models/Resources/OneJS/SceneDepth.shader`) |
| `Models/ModelBridge.Light.cs` | Baked light for ojplay's `scene.bake`: the static models' triangles out and their unwraps in, the bake stepped a frame at a time, the lightmap onto static actors and copies and the probes onto everything else, and a finished bake saved as a light file or a saved one shown |
| `Models/ModelFog.cs` | The fog ModelLit, GroundLit and the Sky draw, as three shader globals set before every frame from `RenderSettings` and a height falloff, read by `Resources/OneJS/OneJSFog.hlsl`: no fog keywords |
| `Models/ModelBridge.Sky.cs` | A gradient sky with the sun's disc, stars and a horizon that meets the fog, as the scene camera's own skybox, and on request the same sky as globals ModelLit reflects (`Resources/OneJS/OneJSSky.hlsl`) |
| `Models/ModelBridge.Skin.cs` | What a skinned actor costs unseen: bounds fixed at load to hold every clip's reach, no deforming or clip sampling off screen, and the unseen clip's time kept running |
| `Models/ModelBridge.GpuSkin.cs` | Skinning on the graphics card. ModelLit's `_OJ_SKIN` variant reads a joint palette for enabled parts, one range an actor whatever its parts. The bridge writes their joints when a seen actor's pose changes and refreshes a part's joints when it is shown. |
| `Models/ModelBridge.Look.cs` | How a mesh model draws besides its colours: cut out by its alpha, both sides, unlit, blended (added or premultiplied), and swayed by the scene's wind |
| `Models/ModelBridge.ActorLight.cs` | An actor's own light, an ambient and one directional light held as its SH, in place of the scene's ambient, probes and baked light |
| `Models/Resources/OneJS/ModelLit.shader` | Actor materials, with a pack-authored `_AmbientTint` color that multiplies the diffuse probe light. Its default is white. Direct lights, specular reflection, emission and baked lightmaps use their original colors. |
| `Models/ModelBridge.Ground.cs` | Pictures on a mesh model: one texture tiled on ModelLit, or up to four painted by weights a vertex on GroundLit, from the bridge's own repeating, mip-mapped copies |
| `Models/ModelBridge.JointTurns.cs` | An actor's joints turned on top of its clip for a frame, and where the clip has them read back |
| `Models/ModelBridge.SplatPicture.cs` | A splat's weights, and the ground's colour, from a small picture laid over the mesh's uvs rather than from its vertices, shared by the meshes that show it |
| `Models/ModelBridge.SunShadows.cs` | The sun's shadow distance, cascades, softness and resolution, from a cart |
| `Models/URP/UrpSunShadows.cs` | The sun's shadow settings on URP's asset and light, kept and put back with the scene (its own assembly, `OneJS.Runtime.Models.URP`, compiled only where URP is installed) |
| `Models/URP/UrpSceneDepth.cs` | scene.depth's render graph pass on URP: the scene camera's depth texture to metres along each ray, enqueued only while read |
| `Models/ModelImport.cs` | glTFast's importer minus a skinned mesh's vertex colours, so it is built in the streams Unity skins from |
| `Models/ModelMaterialGenerator.cs` | glTF materials on `ModelLit`, falling back to glTFast's own where it has no SubShader |
| `Audio/AudioBridge.cs` | Sound on every platform: clips load once to a handle, plays are single calls on a pool of 24 `AudioSource` voices |
| `Fx/FxBridge.cs` | Image operation chains (onejs-unity `fx`): one flat float buffer per chain, per-pixel ops fused into one `OneJS/FxOps` blit |
| `ShaderFX/ShaderEffectElement.cs` | Runs a shader into an element's `backgroundImage` via a per-frame blit to a RenderTexture; the drawing is its `ShaderPass`'s |
| `ShaderFX/ShaderPass.cs` | A shader or program drawn into a texture every frame: the program, clock, previous frame and drawing behind every element, and on its own a pass (`usePass`) that another program reads |
| `ShaderFX/ShaderEffectBridge.cs` | Live-effect registry, `TickAll` (driven from `QuickJSUIBridge.TickSystems()`), built-in procedural textures and ramp cache |
| `SL/SLProgramBridge.cs` | Shader language programs: finds the shader generated from a program, or hands a WebGL page its WGSL and GLSL; uniforms and textures by slot; `PendingCompiles`, the page programs not yet drawn once |
| `SL/SLShaderRegistry.cs` | Every generated shader by program hash, as the Resources asset a native build writes so the player packs them |
| `SL/SLWeb.cs` | Compiled programs in a WebGL player, through `Plugins/WebGL/OneJSSLWeb.jslib`; `Describe()` is the startup handle check |
| `NodeBridge.cs` | Zero-alloc tree wiring (Add/Insert/RemoveFromHierarchy) by element handle. Add/Insert log an error on an unresolvable handle; detach stays a tolerant no-op |
| `GPU/GPUBridge.cs` | Compute shader API for JavaScript (see `GPU/README.md`) |
| `GPU/ComputeShaderProvider.cs` | MonoBehaviour for registering shaders via inspector |
| `GPU/FrostedGlassElement.cs` | `<FrostedGlass>`: a VisualElement showing the blurred scene behind it, with `blur` and `tint` |
| `GPU/BackdropBlurManager.cs` | Scene capture and two-pass blur for every FrostedGlassElement; created by the first, destroyed with the last |
| `Proc/MeshGenerator.cs` | Procedural primitive meshes (cube, sphere, cylinder, cone, plane, torus, quad); see `Proc/README.md` |
| `Input/InputBridge.cs` | Input System bridge for keyboard, mouse, gamepad, touch, and which pointer pressed last (`GetPointerType`); its own assembly, built only when the package is installed (see `Input/README.md`) |
| `Input/InputSystemUIModule.cs` | Adds the `InputSystemUIInputModule` to the EventSystem JSRunner creates, so `OneJS.Runtime` never references the Input System |
| `Styling/UssCompiler.cs` | Runtime USS compilation from strings, with diagnostics (see `Styling/README.md`) |
| `Styling/PrecompiledStyles.cs` | The sheets a player build compiled ahead of time, found by their text |
| `Styling/ExCSS/` | The CSS parser `UssCompiler` reads, ExCSS v4.3.2 as `OneJS.ExCSS.dll` and its `.pdb`, built from `Auxiliary~/ExCSS` |
| `Styling/StyleSheetBuilderWrapper.cs` | Reflection wrapper for Unity's internal StyleSheetBuilder |
| `Controls/CodeField.cs` | TextField with syntax highlighting via per-glyph vertex coloring |
| `Utils/UIDebugger.cs` | Runtime UI debugger for dumping visual tree and inspecting USS classes |
| `Utils/SVGUtils.cs` | `LoadFromString`: SVG text to a `VectorImage` entirely in C# (the parser's `SceneInfo` cannot cross to JS); used by `loadImage` for `.svg` |
| `Utils/FindCompat.cs` | Version-portable FindObjectsByType wrappers (FindObjectsSortMode overloads are obsolete on Unity 6.4+) |
| `Utils/RenderTextureUtils.cs` | `EnsureCreated` re-creates a RenderTexture the device dropped (standby, backgrounding, fullscreen toggle) |

## Controls (`Controls/` folder)

Custom UI Toolkit controls for OneJS applications. See `Controls/README.md` for details.

| Control | Description |
|---------|-------------|
| `CodeField` | TextField with syntax highlighting. Uses `PostProcessTextVertices` to colorize glyphs without affecting cursor positioning. Includes built-in JS/TS highlighter. |

## JSRunner Features

The `JSRunner` MonoBehaviour is the primary way to run JavaScript apps in Unity.

### Panel Settings as Project Marker

JSRunner uses the **assigned PanelSettings asset** as the source of truth for project identity and location. The folder containing the PanelSettings asset is the **instance folder**: all project files (working directory, bundle, source map) live alongside it.

**Setup flow:**
1. Add JSRunner to a GameObject
2. Click **Initialize Project** in the inspector
3. This creates the instance folder, PanelSettings, working directory, and runs `npm install` + `npm run build`

**Or** assign an existing PanelSettings asset: its folder becomes the active project folder.

### Directory Structure

```
Assets/Scenes/Level1.unity          # Your scene
Assets/Scenes/Level1/               # Auto-created folder next to scene
├── MainUI/                         # Instance folder (counter-based: MainUI, MainUI_1, ...)
│   ├── ~/                          # Working directory (~ makes Unity ignore it)
│   │   ├── package.json            # Scaffolded on Initialize
│   │   ├── index.tsx               # Source file
│   │   └── esbuild.config.mjs      # Outputs to ../app.js.txt
│   ├── PanelSettings.asset         # Project marker (source of truth)
│   ├── UIDocument.uxml             # Auto-synced VisualTreeAsset
│   ├── app.js.txt                  # Built bundle (esbuild output + TextAsset)
│   └── app.js.map.txt              # Source map (optional)
```

**Key points:**
- **PanelSettings location = project folder**. Moving the PanelSettings asset moves the project.
- Each JSRunner gets its own isolated workspace (counter suffix added if name conflicts)
- `~` suffix on the working directory makes Unity ignore it (no .meta files)
- UIDocument component is added at runtime (not `[RequireComponent]`)
- VisualTreeAsset is auto-synced from the PanelSettings folder

### Folder Validation

A PanelSettings folder is considered **valid** when it contains:
- A `~` subfolder (working directory), **or**
- An `app.js` / `app.js.txt` file

When PanelSettings points to a folder that doesn't meet this criteria, the inspector shows a "Not Valid" status and hides the project tabs.

### Root Carts

A runner with `_cart` set runs a **root cart** instead: a folder at the project root, beside `Assets`, holding an `oj.json` whose `name` matches (`RootCarts.cs`, editor only). The user runs `ojplay new` (which makes the cart locally) or clones one at the root, then picks it on the runner. Everything in this section from Panel Settings as Project Marker down describes a runner with no cart, which is unchanged.

| | App under `Assets` | Root cart |
|---|---|---|
| Identity | The PanelSettings asset's folder | The `oj.json` name, resolved by a one-level scan of the root |
| PanelSettings | Project marker | Panel settings only; any asset |
| Working directory (`__workingDir`) | `{instance}/~` | The cart folder |
| Editor bundle | `{instance}/app.js.txt` | `Library/OneJS/Carts/{folder}/app.js.txt`, built by the cart's own ojplay |
| Player bundle | `{instance}/app.js.txt` | `Assets/OneJS.Generated/Carts/{folder}/app.js.txt`, made only by a build of a cart |
| Shipped files | `StreamingAssets/onejs/assets/` | `StreamingAssets/onejs/carts/{folder}/` |
| Scaffolding, packs, type generation | Yes | No: Unity writes nothing inside a cart |

A name that resolves to no cart, or to two, does not run, logs once, and fails a player build. The editor side (Set Up, the watcher, the player build) is in `Editor/CartRunners.cs`; see the Editor README.

### Edit-Mode Preview (Editor Only)

JSRunner supports rendering UI in the Game view **without entering Play mode**. This is driven by `[ExecuteAlways]` (conditionally applied via `#if UNITY_EDITOR`) and `EditorApplication.update`.

**How it works:**
1. When JSRunner is enabled in edit mode and has a valid PanelSettings + built entry file, it automatically starts the preview
2. The existing `InitializeBridge()` → `RunScript()` path is reused: no separate code path
3. A 30Hz tick via `EditorApplication.update` drives `bridge.Tick()` and `CheckForFileChanges()`
4. Live reload works in edit mode (file changes trigger `Reload()`)

**Lifecycle:**
| Event | Action |
|-------|--------|
| `OnEnable()` (edit mode) | `SchedulePreviewAutoStart()` → retried `TryStartEditModePreview()` |
| `OnDisable()` (edit mode) | `StopEditModePreview()`: unregisters tick, disposes bridge, clears UI |
| Domain reload | `OnDisable` → reload → `OnEnable` → reinit from scratch |
| Enter Play mode | `EditModeTick()` detects `isPlaying` → stops preview; `Start()` takes over |
| Exit Play mode | `OnEnable()` → `SchedulePreviewAutoStart()` → restarts preview |

**Key implementation details:**
- `SchedulePreviewAutoStart()` retries `TryStartEditModePreview()` on `EditorApplication.update` (every 0.25s, 10s window) until the UIDocument panel settles after a domain reload. `EditorApplication.delayCall` is deliberately not used: in an unfocused/idle editor the delayCall queue can starve indefinitely (it only drains with inspector/GUI activity), which left the preview off after externally-triggered reloads (MCP agents, scripted recompiles) until the editor regained focus. For the same reason the retry adds the UIDocument itself when OnValidate's deferred add has not run yet (#141).
- `QueuePlayerLoopUpdate()` forces Game view repaint on initial render and after live reload
- `Update()` and `Start()` are guarded with `if (!Application.isPlaying) return;`
- Reload failures in edit mode call `StopEditModePreview()` to prevent broken state

**Public API:**
```csharp
bool IsEditModePreviewActive { get; }  // Whether edit-mode preview is currently running
```

### UIDocument vs PanelRenderer (Unity 6.5+)

Unity 6.5 introduced `UnityEngine.UIElements.PanelRenderer` as the successor to `UIDocument` (which moves to *UI Toolkit/Legacy* in the Add Component menu). **OneJS deliberately stays on `UIDocument`**: a considered decision, not an oversight:

- `UIDocument` is **not** marked `[Obsolete]` in 6.5. It compiles clean with no warnings, and Unity has announced no removal.
- `PanelRenderer` **cannot drive edit-mode preview.** Verified on 6000.5.2f1: with a valid PanelSettings assigned, `root.panel` stays null in edit mode and the registered `UIReloadCallback` never fires. The same GameObject in Play mode fires immediately with a live panel; `UIDocument` under identical conditions is live in edit mode.

Unity 6.5's UIDocument inspector suggests migrating to Panel Renderer, with an Add Component button. JSRunner's inspector answers it on 6.5 and newer with one line, shown while the GameObject has a UIDocument: keep it, do not migrate (`OneJSEditorDesign.Texts.KeepUIDocument`). Unity's own inspector is left as it is.

The cause is structural, not a toggle:

| Component | Attach path |
|-----------|-------------|
| `UIDocument` | `OnEnable()` → `_Enable()` → `RecreateUI()` / `AddRootVisualElementToTree()`: eager, and the component is `[ExecuteAlways]` |
| `PanelRenderer` | only `IPanelComponent.PerformUpdate()`, reached solely via `UIElementsRuntimeUtility.UpdatePanels()`, which the player loop drives |

`UpdatePanels()` additionally early-returns before `UpdatePanelRenderers()` when there are no player panels. Unity's own authoring-time preview goes through a separate subsystem (`UIElementsRuntimeUtility.FindOrCreateAuthoringPanel`, `UIToolkitAuthoringModule`) that is entirely internal, so there is no supported way to make a `PanelRenderer` live at authoring time.

**Revisit when either** Unity marks `UIDocument` `[Obsolete]` / announces removal, **or** ships a public authoring-panel API. Until then, a `PanelRenderer` path would cost an abstraction plus a second implementation that is strictly less capable.

**Landmines for whoever does the migration:**

- `PanelRenderer` exposes **no public `rootVisualElement`** (it is `internal`). Unity states this is intentional: the register-callback pattern exists so live reload can hand out a fresh root. JSRunner's model is pull-based (`EnsureUIDocument()` → `rootVisualElement` on demand), so porting is a pull → push inversion. That is the bulk of the work.
- `panelSettings` / `visualTreeAsset` are **native properties**: assigning them from script at edit time does *not* serialize. Go through `SerializedObject` on `m_PanelSettings` / `sourceAsset` (the field is `sourceAsset`, not `m_VisualTreeAsset`) plus `SetDirty`.
- `sortingOrder` differs: `float` read/write on `UIDocument`, `int` on `PanelRenderer` (inherited from `Renderer`), read-only `float` on the shared interface.
- `IPanelComponent` (public, implemented by both) covers `panelSettings` / `visualTreeAsset` but has **no root element member**, so it cannot serve as the whole abstraction.
- `PanelRenderer` tracks an internal `firstChildInsertIndex`; JSRunner's habit of calling `root.Clear()` wholesale needs review on that path.

### Lifecycle Hooks (`onPlay` / `onStop`)

JSRunner and JSPad support `onPlay()` and `onStop()` lifecycle hooks exported from the user's entry file. These let users separate game logic (play mode only) from UI setup (runs in both edit-mode preview and play mode).

**User-facing API:**
```tsx
import { render, View, Label } from "onejs-react"

// Module-level: runs in BOTH edit-mode preview and play mode
render(<App />, __root)

// Only called when entering Play mode (or after live reload during play)
export function onPlay() {
    // Spawn GameObjects, start physics, connect to game systems
}

// Only called when exiting Play mode (or before live reload during play)
export function onStop() {
    // Cleanup, save state, disconnect
}
```

**How it works:** both components run their app through one internal `JsHost` (`JsHost.cs`), so the two behave the same.
1. esbuild bundles with `format: "iife"` and `globalName: "__exports"`, so exported functions become `__exports.onPlay` / `__exports.onStop`
2. `JsHost.Run()` evaluates the bundle, then registers these exports via `__registerCallback()` alongside the tick and event callbacks
3. `InvokeOnPlay()` / `InvokeOnStop()` use `InvokeCallbackNoAlloc()` for zero-allocation invocation, play mode only, and onStop at most once per onPlay
4. Every rebuild of a running app goes through `JsHost.Recreate()` (JSRunner's `RecreateContext()`): onStop, the Janitor and panel clear, a fresh context, the bundle, onPlay, then JSRunner's `Reloaded`

**Lifecycle flow:**

| Context | onPlay | onStop |
|---------|--------|--------|
| Edit-mode preview | Never | Never |
| Enter Play mode | After the bundle runs | - |
| Live reload (play mode) | After rebuild | Before teardown |
| Component re-enabled, panel rebuilt (play mode) | After rebuild | Before teardown |
| JSPad disabled (play mode) | - | Before teardown |
| Exit Play mode | - | On `ExitingPlayMode` |
| `OnDestroy()` (play mode) | - | Before bridge disposal |

**`__isPlaying` global:** Injected by `JsHost.Create()` in both components, `true` in play mode, `false` in edit-mode preview. Also `onejs.isPlaying`.

### Teardown Hooks (framework cleanup before context destruction)

Distinct from the user-facing `onStop`, teardown hooks are a framework-level mechanism that runs **on every teardown path** (hot reload, play/edit stop, destroy) in **both edit and play mode**. They let JS code release resources while the context is still alive.

The React reconciler registers `unmountAll` as a teardown hook (via `globalThis.__onTeardown`) the first time `render()` is called. Without this, hot reload would destroy the context without unmounting the React tree, so `useEffect`/`useLayoutEffect` cleanup functions would never run, leaving stale C# subscriptions (e.g. from `useEventSync`) that fail with `[QuickJS] Callback invocation failed with code -3` after reload.

**How it works:**
1. The bootstrap exposes `globalThis.__onTeardown(fn)` and `globalThis.__runTeardown()` (idempotent: it drains its callback list, so repeat calls are no-ops).
2. `QuickJSUIBridge.Dispose(disposing: true)` calls `RunTeardownHooks()` **first**, evaluating `__runTeardown()` and flushing pending jobs while the context is still alive. This is the single chokepoint covering all teardown paths.
3. The finalizer path (`Dispose(false)`, GC thread) skips this: calling back into QuickJS off the main thread would be unsafe.
4. React's `unmount` tears the tree down synchronously (`updateContainerSync` + `flushSyncWork` + `flushPassiveEffects`) so cleanups run immediately rather than waiting for a scheduler tick that never comes before the context is destroyed.

**Subsystem safety net.** Right after the hooks, every C#-owned subsystem gets `DisposeOwnedBy(contextId)` as a safety net: Particles, Physics2D, ShaderFX, Fx, SL, GPU and Audio by name, then Input and Models, which live in assemblies this one cannot name, through the internal `ContextTornDown` event they subscribe to on load. Each records the context that made each resource (`QuickJSNative.CurrentContextId`), so tearing one JSRunner down leaves another's running. The last bridge also calls each one's `DisposeAll` (`GPUBridge.Cleanup`, `AudioBridge.Dispose`), through `LastContextTornDown` for the two optional assemblies. `SubsystemTeardownPlaymodeTests` and `Tests/Models/ModelTeardownPlaymodeTests` hold Audio, GPU, SL, Input and Models to it.

### Platform Behavior

| Context | JS Loading | Live Reload |
|---------|------------|-------------|
| Editor (Play mode) | From disk (working directory) | Yes (polling) |
| Editor (Edit mode) | From disk (edit-mode preview) | Yes (polling, 30Hz tick) |
| Standalone/Mobile | TextAsset (auto-created during build) | No |
| WebGL | TextAsset embedded in build | No |

### Initialization Flow

Unlike previous versions where project setup happened automatically on first Play mode, initialization is now **explicit**:

1. **Initialize Project** button creates the instance folder, PanelSettings asset, VisualTreeAsset, working directory, scaffolds default files, and runs `npm install` + `npm run build`
2. **Play mode** runs the project if PanelSettings is assigned and valid, scaffolding and building it first if needed. It creates nothing: a runner without PanelSettings logs one warning that it runs nothing and names Initialize Project
3. **Assigning PanelSettings** manually (drag & drop) syncs the VisualTreeAsset from the same folder and adds a UIDocument component in the editor

The "Use Scene Name as Root Folder" option (right-click the status block) controls whether the instance folder is created under `{SceneDir}/{SceneName}/` (default) or directly under `{SceneDir}/`.

Prefabs in the Project window (not placed in a scene) are also supported: the instance folder is created next to the prefab asset.

### Auto-Scaffolding (Editor Only)
JSRunner writes each default file once (`EnsureProjectSetup`, on Initialize and before every Play). Existing files are never overwritten, and a file the user deletes stays deleted.

- **`~/.onejs/scaffold`** (`ScaffoldRecord`) lists every default path the app has been given, one per line with a hash of the content written. A path recorded without writing (a file already there, or seeded) gets the template's hash only when the file is the template's content, then or on any later Play; otherwise it has none. A recorded path is never written again. It lives in the working directory, not on the component, so runners and prefab instances sharing a folder agree, and a scene is never dirtied.
- **`~/.onejs/`** is the home for per-app OneJS state: only small state a project commits goes there, never caches or machine-local files. The scaffolded `.gitignore` leaves it in.
- **A new app** (no record, no `package.json`) gets every default file. **An app from before the record** (no record, a `package.json`) is seeded with every default path on disk or in the runner's list, so nothing deleted comes back. Then, in either case, a default path the record lacks (a template a newer OneJS added, or one the runner's list never had) is written once, with one log line naming it.
- **Default Files**: the runner's list of `path → TextAsset` pairs, relative to Working Dir. It decides a path's content where it has one; OneJS templates it does not cover are given too. Initialize Project adds missing templates and keeps the rest (`AddMissingDefaultFiles`); Reset to Defaults replaces the list. Neither touches disk.
- **The Scaffolding list** shows `ScaffoldingPaths`: the runner's list, then the OneJS templates it lacks (muted), which is the set the missing-file warning names, so every file it tells you to Restore has a row.
- **Restore** (`RestoreDefaultFile(path)`) writes one file from its template, on purpose, and records its hash. Status, line endings ignored: Up to date; Missing (normal, not an error); Template newer (matches the recorded hash, so the template moved); Modified (differs from the recorded hash, so the user changed it); Differs (no recorded hash, so nobody can tell which).
- A build or watcher that fails with default files missing, edit-mode preview with no `package.json` (once per working directory), and Initialize Project name them and point at Restore (`DescribeMissingDefaultFiles`).

Default template files (in `Assets/Singtaa/OneJS/Editor/Templates/`), with the path each is written to (`PackageDefaultFiles`):
- `package.json.txt` → `package.json`: npm configuration with React and onejs-react dependencies
- `esbuild.config.mjs.txt` → `esbuild.config.mjs`: Build configuration with CSS Modules and Tailwind support
- `tsconfig.json.txt` → `tsconfig.json`: TypeScript configuration
- `global.d.ts.txt` → `types/global.d.ts`: TypeScript declarations for OneJS globals
- `index.tsx.txt` → `index.tsx`: Sample React application
- `main.uss.txt` → `styles/main.uss`: Sample USS stylesheet
- `gitignore.txt` → `.gitignore`: ignores `node_modules/`, logs, `.DS_Store`
- `AGENTS.md.txt` → `AGENTS.md`: the app's guide for coding agents
- `CLAUDE.md.txt` → `CLAUDE.md`: one line, `@AGENTS.md`, so Claude Code loads that guide

### Inspector Layout

The inspector adapts to the project state:

**When PanelSettings is not assigned:**
- Panel Settings field shown at top
- Status block shows "Not Initialized" with **Initialize Project** button
- Tabs and actions are hidden

**When PanelSettings is assigned but invalid:**
- Status block shows "Not Valid" with **Remove Settings** button
- Tabs and actions are hidden

**When PanelSettings is valid (normal state):**
- Status block shows Running/Stopped, watcher state, project folder path
- Four tabs: **Project**, **UI**, **Packs**, **Build**
- Action buttons: Reload, Rebuild, Open Folder, Open Terminal, Open Code Editor

**Dev Mode** (right-click script header > Toggle Dev Mode): shows tabs and actions even without valid PanelSettings, useful for debugging.

### Inspector Fields

| Field | Purpose |
|-------|---------|
| **Panel Settings** (top-level) | PanelSettings asset: its folder is the project folder |
| **Project tab** | |
| Live Reload | Toggle live reload on/off |
| Keep Component State | A live reload keeps components' `useState`, `useReducer` and `useRef` values (default on) |
| Enable Janitor | Auto-cleanup of JS-created GameObjects on reload |
| Preloads | TextAssets eval'd before entry file (e.g., polyfills) |
| Globals | `key → Object` pairs injected as `globalThis[key]`, and declared for TypeScript in `types/jsrunner.d.ts` |
| **UI tab** | |
| Stylesheets | USS StyleSheets applied on init/reload |
| Panel Settings | Embedded PanelSettings inspector for inline configuration |
| **Build tab** | |
| Include Source Map | Whether to include source maps in builds |
| Precompile Styles | A player build compiles the app's style sheets ahead of time (default off; see `Styling/README.md`) |
| Bundle/Source Map status | Shows current TextAsset assignment state |
| Type Generation | Generate `.d.ts` files from C# assemblies |
| Scaffolding | Default Files list with Restore, and Reset to Defaults |
| **Packs tab** | |
| Packs | Packaged UI module assets; extracts on assignment (never overwriting), E/D re-extract and delete controls, flags stale extractions as Outdated via the version stamped in the generated `.d.ts` |

### Context Menu Options

**Right-click on status block:**
- **Run in Background**: toggle Unity's `PlayerSettings.runInBackground`
- **Use Scene Name as Root Folder**: toggle whether instance folder is nested under scene name

### Live Reload (Editor Only)
- `BundleWatcher` says when the bundle (`app.js.txt`) may have changed, and the runner then compares a content hash, not the mtime (NTFS can report a stale mtime for a file esbuild deletes and recreates), so a duplicate event or a write that changed nothing reloads nothing
- A thread of its own compares the bundle's size and write time every 30 ms, the same on every platform, so the suite Linux CI runs tests what macOS and Windows run. The check waits 50 ms after the last change it saw, because esbuild writes the bundle in place and a large write can be seen half done. `BundleWatcherTests.ThereIsOneWayToSeeAChangeOnEveryPlatform` fails on a `FileSystemWatcher` or a platform branch in `BundleWatcher.cs`
- Not the operating system's events: under Unity's Mono a `FileSystemWatcher` is FSEvents on macOS (late while other processes churn files), inotify on Linux, and on Windows `DefaultWatcher`, a managed thread that looks every 750 ms. A stat holds no handle on the folder, so the folder and every folder above it can still be renamed while the preview runs
- Save to new UI measured 103 to 116 ms median on a quiet Mac, against 237 ms for the 0.5 s poll of 3.9.16 (6000.5.2f1, an 810 KB bundle). In an idle editor the check costs about 0.7 s of CPU a minute, about 0.4 s more than the poll alone. A `System.Threading.Timer` cost 1.1 to 1.9 s, since Mono's thread pool workers spin, so the watcher keeps a thread of its own
- While nothing changes the runner hashes nothing (`BundleWatcherTests.NothingChangedMeansNoCheck`). A rewrite that keeps both the size and the write time, possible only on a file system with timestamps of a second or more (FAT, some network drives), is seen with the next change. `JSRunner.PollInterval` is obsolete and the inspector no longer shows it
- Each change also wakes an unfocused editor (`QueuePlayerLoopUpdate`, from the watching thread), where `EditorApplication.update` otherwise throttles
- The reload disposes the context, clears the UI and recreates it fresh. With Keep Component State on, `JsHost.Recreate` first asks onejs-react for its components' state (`__onejsCaptureState`, into `QuickJSUIBridge.ReloadSnapshot`) and hands it to the new context as `__onejsReloadSnapshot` before the bundle runs; onejs-react's README has the rest. `__onejsTakeReloadReport()` gives the line the `Reloaded` log ends with
- **Janitor cleanup**: When enabled, destroys JS-created GameObjects on reload (see below)

### Janitor (Live Reload Cleanup)

The Janitor feature automatically cleans up GameObjects created by JavaScript during live reload.

**How it works:**
1. When Play mode starts (and Janitor is enabled), a `Janitor` GameObject is spawned
2. The Janitor serves as a marker in the scene hierarchy
3. On each live reload, all root GameObjects **after** the Janitor are destroyed
4. This allows JS code to instantiate GameObjects that get cleaned up automatically

**Configuration:**
- Enable via `Enable Janitor` toggle in Project tab (under Live Reload settings)
- Enabled by default

**Use case:**
```javascript
// JS code creates GameObjects at runtime
const cube = new CS.UnityEngine.GameObject("MyCube")
// On live reload, this cube is automatically destroyed
```

### Build Support
For standalone/mobile builds, JSRunner loads from a TextAsset:
- **Same file**: esbuild outputs directly to `app.js.txt` which is also the TextAsset
- **Bundle path**: `{InstanceFolder}/app.js.txt`
- **Source maps**: Optional `app.js.map.txt` for error stack translation
- **Pre-assigned**: If a bundle TextAsset is already assigned, build processor skips it

### Public API
```csharp
// Properties
bool IsRunning { get; }
bool IsLiveReloadEnabled { get; }
bool IsEditModePreviewActive { get; }  // Editor only
int ReloadCount { get; }
DateTime LastModifiedTime { get; }

// Path properties (Editor only, derived from PanelSettings location)
string SceneFolder { get; }            // {SceneName}/ next to scene file
string InstanceFolder { get; }         // Folder containing PanelSettings asset (full path)
string InstanceFolderAssetPath { get; } // Same as above, Unity-relative asset path
string WorkingDirFullPath { get; }     // {InstanceFolder}/~/
string EntryFileFullPath { get; }      // {InstanceFolder}/app.js.txt
string BundleAssetPath { get; }        // Same as EntryFileFullPath
string SourceMapAssetPath { get; }     // {InstanceFolder}/app.js.map.txt
string PanelSettingsAssetPath { get; }  // {InstanceFolder}/PanelSettings.asset
string VisualTreeAssetPath { get; }     // {InstanceFolder}/UIDocument.uxml

// Validation
bool IsSceneSaved { get; }                    // True when scene has been saved
bool IsPanelSettingsInValidProjectFolder();   // True when PanelSettings folder is valid

// Methods
void ForceReload();                                        // Manually trigger reload (Editor only)
void SetPanelSettings(PanelSettings ps);                   // Assign PanelSettings at runtime
void SetVisualTreeAsset(VisualTreeAsset vta);              // Assign VisualTreeAsset at runtime
void EnsureProjectFolderAndAssets(bool useSceneName);      // Create folder + PanelSettings + UXML
string GetInvalidProjectFolderReason();                    // Why the PanelSettings folder is not valid, or null
bool EnsureProjectSetup();                                 // Scaffold a new app, and each default file once
string DescribeMissingDefaultFiles();                      // Missing default files and how to restore, or null
void AddMissingDefaultFiles();                             // Add templates the list lacks, keep the rest
IReadOnlyList<string> ScaffoldingPaths { get; }            // The runner's list, then the templates it lacks
bool RestoreDefaultFile(string path);                      // Rewrite one default file from its template
TDelegate GetJSFunction<TDelegate>(string globalName);     // Typed delegate for a JS function (survives hot reload)

// Events
event Action<JSRunner> Reloaded;                           // After each rebuild: hot reload, re-enable, rebuilt panel
```

### Calling JS from C# (`GetJSFunction`)

`GetJSFunction<TDelegate>(name)` returns a typed delegate that calls a JS
function by global name (dotted paths like `"game.ui.showToast"` resolve from
`globalThis`). Exists on `JSRunner`, `QuickJSUIBridge`, and `QuickJSContext`;
only the JSRunner variant re-resolves after hot reload (the others bind to one
context). Resolution is lazy and cached per `(name, delegate type)`; `Func`
delegates marshal the JS return value. Backed by `JsFunctionBinding.cs`, which
reuses the `__registerCallback` + `InvokeCallback` machinery.

Callback handles are generation-tagged (18-bit context generation + 12-bit
slot, mirrored in `quickjs_unity.c`): a handle minted by a destroyed context
fails with a stale-handle error instead of silently indexing into a newer
context's table. The C# runtime and native library also verify a shared ABI
version at startup (`qjs_abi_version`); on mismatch (editor still has an older
dylib loaded after a package update) context creation fails with a
restart-the-editor message. JS functions assigned to C# `Func<...>` delegate
fields marshal return values through the same `InvokeRet` path (arities 0-4);
JS arrays returned to C# arrive as `object[]` via `__csArray` marker JSON.

## JSRunner vs JSPad: Choosing the Right Tool

OneJS provides two MonoBehaviours for running JavaScript: **JSRunner** (production framework) and **JSPad** (rapid prototyping tool). They share the same underlying runtime (`QuickJSUIBridge`, `QuickJSContext`) but offer different developer experiences optimized for their respective use cases.

### Goals & Use Cases

| | JSRunner | JSPad |
|--|----------|-------|
| **Primary Goal** | Production-ready application framework | Quick experimentation & prototyping |
| **Developer Experience** | Full IDE workflow with external files | Zero-config with inline code editor |
| **Team Collaboration** | Version-controllable files | Self-contained in scene |
| **Iteration Speed** | Live reload on file save | Manual Build (Build & Reload in Play mode) |
| **Build Complexity** | Developer manages npm/build | Editor handles everything |

**Use JSRunner when:**
- Building complete React/JavaScript applications
- Working in a team (files are version-controllable)
- Needing live reload for rapid iteration
- Deploying to production (desktop, mobile, web, console)
- Managing multiple JS components across scenes
- Long-term maintenance is expected

**Use JSPad when:**
- Testing OneJS features quickly
- Prototyping UI ideas before committing to full project
- Learning OneJS by tinkering
- Creating simple single-component UIs
- Quick bug reproduction
- Teaching or demos
- Shipping prototype builds without npm in build pipeline

### Technical Comparison

| Aspect | JSRunner | JSPad |
|--------|----------|-------|
| Source | External files | Inline TextArea |
| Working Dir | `{InstanceFolder}/~/` (next to PanelSettings) | Hidden in `Temp/OneJSPad/` |
| Live Reload | Yes (automatic file polling) | No (manual Build, or Build & Reload in Play mode) |
| Build | Developer runs npm | Editor runs esbuild |
| Scaffolding | Full project (package.json, tsconfig, etc.) | Minimal essentials |
| npm Management | Developer responsibility | Automated by editor |
| Build Output | `app.js.txt` (in instance folder) | `@outputs/app.js` in temp |
| Standalone Build | Pre-built TextAsset | Serialized to component |

## JSPad (Inline TSX Runner)

`JSPad` is a simpler alternative to `JSRunner` for quick experimentation. Write TSX directly in the inspector with no external working directory.

### Usage
1. Add `JSPad` to a GameObject (`UIDocument` is added with it: `[RequireComponent]`)
2. Write TSX code in the Source Code field (a `CodeField`)
3. Click **Build**: `npm install` if needed, then esbuild
4. Enter Play Mode: `Start()` runs the saved bundle

First build installs dependencies (~10s), subsequent builds are fast.

### Custom Inspector
- **Build** (edit mode): install if needed, build, save the bundle to the component
- **Build & Reload** (Play mode): build without `npm install`, then reload
- **⋮ menu**: **Open Folder** reveals the temp directory; **Clean** stops the pad and deletes the temp directory, `node_modules` included
- Tabs: **UI**, **Packs**, **Modules**

### Standalone Build Support

JSPad works in standalone builds without requiring npm/node at runtime:

1. **Bundle Serialization**: every successful build saves the bundle and source map to the component (`SaveBundleToSerializedFields`), GZip-compressed and Base64-encoded in hidden `_compressedBundle` / `_compressedSourceMap` fields
2. **Scene Auto-Save**: outside Play mode the scene is saved right after, so the bundle persists for builds
3. **Runtime Loading**: `Start()` (and re-enable) runs the serialized bundle whenever `HasBuiltBundle` is true, in the editor and in a player
4. **Two bundles per build**: both IIFE with `globalName: "__exports"`, so `onPlay`/`onStop` are found. `@outputs/app.js` defines `NODE_ENV` as production and is the one serialized and shipped; `@outputs/app.dev.js` keeps React's development build and warnings, and Play mode in the Editor runs it when it exists

A bundle built during Play mode is cached under `Temp/JSPadCache/` on exit, meant to be restored to the component in edit mode; the restore still targets the pre-compression `_builtBundle` field, so it currently restores nothing.

**Error Messages**: Stack traces in standalone builds are translated using the embedded source map, showing original TypeScript line numbers instead of bundled JS locations.

### Temp Directory Structure
```
Temp/OneJSPad/{instanceId}/
├── package.json        # Auto-generated
├── tsconfig.json       # Auto-generated
├── esbuild.config.mjs  # Auto-generated
├── global.d.ts         # TypeScript declarations
├── index.tsx           # Written from Source Code
├── node_modules/       # npm install (cached)
└── @outputs/           # app.js, app.js.map, app.sl.json (shader programs, recorded after each build)
```

## QuickJSNative Partial Classes

| File | Purpose |
|------|---------|
| `QuickJSNative.cs` | DllImports, enums, structs, string helpers (platform-conditional) |
| `QuickJSNative.Handles.cs` | Handle table for C# object references with monitoring |
| `QuickJSNative.Reflection.cs` | Type/method/property resolution and caching |
| `QuickJSNative.Structs.cs` | Struct serialization with auto-registration |
| `QuickJSNative.Dispatch.cs` | JS→C# callback dispatch, value conversion, exception handling |
| `QuickJSNative.FastPath.cs` | Zero-allocation fast path for hot properties/methods/constructors |
| `QuickJSNative.Tasks.cs` | C# Task/Promise bridging with queue monitoring |
| `QuickJSNative.ZeroAlloc.cs` | Zero-allocation interop for GPU and hot-path operations |

### Interface Views (QuickJSNative.Reflection.cs)

A member is looked up on the object's own type, then on its interfaces in order. Two interfaces can declare the same name, both implemented explicitly: a `VisualElement` has IResolvedStyle's get-only `position` (a `Position`) and ITransform's `position` (a `Vector3`). C# picks by the interface it reaches the object through, so JS does too:

- A member declared to return an interface (`VisualElement.transform` is `ITransform`) hands JS a **view** of the object when the interface implements members the plain lookup does not reach as it would (`InterfaceViewOf`, cached per runtime type and interface). The type hint travels as `Runtime.Type|Interface.Type`; the bootstrap keeps the object's own proxy and returns a second proxy named for the interface (`__interfaceView`), whose calls resolve on the interface first. The view holds its base proxy, which owns the handle, so `el.transform === el` is false while both are the same object in C#.
- On the object itself a name resolves to its first declaration, for reads and writes alike, so `el.position` is IResolvedStyle's. Writing it fails with a message naming the view to write through (`ReadOnlyInterfaceMemberMessage`: "use .transform.position"); it is never redirected to ITransform's, which would make `el.position = el.position` mean two members.

Most interface returns need no view (IStyle on `style`, an `IList` on a `List`) and get the object's own proxy, as before.

### Struct Auto-Registration (QuickJSNative.Structs.cs)

Structs are automatically serialized between JS and C# without manual registration. The system works as follows:

**Auto-Registration**: Any struct with public fields or properties is automatically registered on first use:
```csharp
// ShouldAutoRegister checks:
// 1. Is it a value type (not primitive, not enum)?
// 2. Does it have public fields or properties?
// 3. Is it not a compiler-generated type?
// 4. Does every member survive JSON (a value type, a string, or an array or List of those)?
// Result: automatic serialization support
```

A struct that fails check 4 holds a reference, such as `FontDefinition` (a `Font`) or `FillGradient` (a `Gradient`), and crosses as a handle instead, so the reference survives the round trip.

**Pre-Registered Types**: Common Unity types are pre-registered at startup for performance:
- Vectors: `Vector2`, `Vector3`, `Vector4`, `Vector2Int`, `Vector3Int`
- Colors: `Color`, `Color32`
- Geometry: `Quaternion`, `Rect`, `RectInt`, `Bounds`, `BoundsInt`, `Matrix4x4`
- Physics: `Ray`, `Ray2D`, `Plane`
- UI Toolkit: `Length`, `Angle`, `StyleLength`, `StyleFloat`, `StyleInt`, `StyleColor`

**When Manual Registration is Needed**:
| Situation | Action |
|-----------|--------|
| Struct with only private fields | Won't auto-register (rare) |
| Custom serialization logic needed | Add custom serializer in `EnsureStructsInitialized()` |
| Performance-critical hot path | Pre-register for cache warmup (optional) |

**Serialization Flow**:
1. JS passes struct as object/dictionary → JSON serialization
2. Native layer detects `__type` marker → passes as STRING type
3. C# `ConvertToTargetType` deserializes to target struct type
4. Method matching via `IsArgCompatible` handles type compatibility

**Special Conversions**:
- `Vector3 → Vector2`: Automatic (C# returns Vector2 as Vector3 with z=0 for efficiency)
- `Dictionary → Struct`: Deserialized via field/property matching
- `JSON String → Struct`: Parsed when `__type` marker present
- `Array / List<T> fields`: Struct fields typed `T[]` or `List<T>` round-trip as JSON arrays in both directions. Elements may be primitives, strings, enums, or nested structs.

### Zero-Alloc Constructors (QuickJSNative.FastPath.cs)

Constructors are intercepted in the zero-alloc fast path (before any string allocation) and resolved by **type-name hash**: a ctor has no target handle, so this sidesteps the concrete-type keying that limits instance-method fast paths. Registered in `RegisterFastConstructors()`; covered by `FastCtor_*` tests in `QuickJSFastPathPlaymodeTests`.

**Blittable structs**: `new CS.UnityEngine.Vector2/Vector3/Vector4/Color/Quaternion(...)` build through the fast path instead of reflection (`GetConstructors` + `ConvertToTargetType` + `ctor.Invoke`, plus an `object[]` and per-arg boxing). The numeric args are read straight from the `InteropValue` buffer, the struct is built on the stack, and the result is packed with the same field layout the reflection path produces, identical value, no allocation or reflection. Only purely-numeric args qualify; anything else falls through.

**Element types**: the parameterless ctors the reconciler runs on every mount (`VisualElement`, `TextElement`, `Label`, `Button`, `TextField`, `Toggle`, `Slider`, `ScrollView`, `Image`, `ListView`) build via a typed factory instead of the reflection ctor, then return as a handle (same packing as the slow path). Only parameterless construction is fast-pathed; a parameterized element ctor (e.g. `new Slider(0, 100)`) falls through to reflection.

## 2D Particle Engine (`Particles/` folder)

C#-owned particle systems rendered inside UI Toolkit elements. JS is a control
plane only: config crosses once as a versioned wire JSON (`ParticleWire`, v4),
imperative tweaks (`SetEmitterPos`, `Burst`, `SetEmitterRate`, ...) are single
crossings, and steady-state emission costs zero JS work.

- **Simulation** (`ParticleSystem2D`): SoA arrays sized at creation, swap-back
  reaping, autonomous emitters (rate/shape/ranges/gravity/drag), <=8-key linear
  curves for color/size over life, seeded xorshift RNG (deterministic: see
  `Sim_SameSeed_IsDeterministic`). `space: 1` (panel) keeps positions in panel
  space and compensates with the element's inverse `worldTransform` so trails
  don't drag when the element moves.
- **Attraction** (v2): `attractStrength > 0` blends the particle's velocity
  toward the one that lands exactly on `(attractX, attractY)` at end of life.
  The blend weight is a function of normalized life (not per-frame accumulation),
  so convergence is framerate-independent, and `strength: 1` arrives exactly.
  Deliberately not a physical attractor: gravity wells overshoot and orbit,
  whereas UI collect effects have to land. Retargetable via `SetEmitterAttractor`.
- **Edges** (v2): `edge` = kill / bounce (scaled by `bounciness`) / stick against
  the host element's `contentRect` (`worldBound` in panel space). Stuck particles
  set a flag bit that skips integration; they still age and fade out. Skipped
  entirely while the element has no resolved rect.
- **Rendering**: subscribes to the host element's `generateVisualContent` in C#
  (no native callback-table slot), writes one quad per particle through
  `mgc.Allocate` (chunked at 16k quads for the ushort index limit), textured
  with a lazily generated soft-disc sprite or a user texture (author user
  textures premultiplied). Quads are non-square when `aspect != 1` (v2), which
  is how rain streaks and confetti strips avoid needing a bespoke sprite.
- **Per-emitter textures** (v2): `SetEmitterTexture` (a setup-time crossing, since
  textures can't ride the JSON document) assigns a sprite per emitter. Emitters
  are bucketed into texture groups; when more than one group exists, the repaint
  counting-sorts the alive set into per-group runs so each distinct texture costs
  exactly one `Allocate`. The single-texture path is unchanged and allocates no
  scratch arrays.
- **Per-particle tint** (v2): `tintPalette` (<=16 colors) is sampled at spawn into
  a 1-byte index and *multiplied* into the `colorOverLife` result, so one emitter
  produces multicolored confetti without losing its fade ramp.
- **Flipbook** (v3): an emitter can treat its texture as a `cols x rows` grid.
  `ParticleSystem2D.SheetFrame` (public and pure, so it is unit-tested without a
  GPU) picks the frame from the particle's age: mode 0 spreads `sheetFrames`
  over the lifetime, mode 1 plays at `sheetFps` and loops, and the renderer
  narrows the quad's UVs to that cell. Frame 0 is the sheet's top-left; texture V
  runs bottom-up, so row r maps to `v1 = 1 - r*dv`. `sheetRandomStart` costs one
  byte per particle and only draws RNG when enabled. `Parse` resolves
  `sheetFrames` from the grid so JS never duplicates `cols*rows`. A 1x1 grid
  resolves to a single frame and takes the untouched v2 UV path.
- **Pivot** (v4): `pivotX`/`pivotY` (normalized quad coords, `0,0` = center,
  `0,0.5` = bottom edge) choose the sprite point that sits on the particle
  position and that the quad rotates about, offset along the quad's own axes.
- **Host ownership**: the system sets `style.unityMaterial` on its host element,
  which replaces the standard UI material for that element's draw. A host that
  also carries `borderWidth`/`borderRadius` therefore loses UIR's analytic
  antialiasing on that chrome. Isolated by A/B on one rendered frame: a plain
  bordered rounded box and the same box with a `generateVisualContent` handler
  both resolve 27 distinct coverage levels across a corner; hosting a particle
  system drops it to 3 (`bg, fill, border`: a hard staircase). So the material
  is the cause and `generateVisualContent` is free. `WarnIfHostIsStyled` logs
  once per system when a host has a border/radius (gated on `_premultiplied`,
  since the fallback path leaves the host's material alone); it runs from Tick
  because `resolvedStyle` is only meaningful once attached and laid out. Docs and
  samples direct users to a dedicated, unstyled overlay `<View>` for the host.
- **Blending**: assigns the `OneJS/UIEParticles` shader (in `Resources/OneJS/`,
  a thin wrapper over the engine's internal `UnityUIE.cginc` std entry points
  with `Blend One OneMinusSrcAlpha`) via `style.unityMaterial`. CPU-premultiplied
  tints (`rgb = color*alpha`, `a = alpha*(1-additiveness)`) give each emitter a
  per-particle continuum from normal alpha (0) to pure additive (1) in one draw
  call. If the shader is unavailable (e.g. a Unity upgrade renames the cginc
  entry points: fails loudly at import), the system falls back to the default
  material: straight tints, additiveness ignored, everything still renders.
- **Ticking**: `ParticleBridge.TickAll()` is called from `QuickJSUIBridge.TickSystems()`,
  which `Tick()` runs (play mode, edit-mode preview, JSPad) and which a WebGL
  player's `JSRunner.Update` runs on its own, since `Tick` never runs there; dt clamped to
  50ms and guarded against double-ticks when multiple bridges are alive.
- **Lifecycle**: `ParticleBridge.Create(ve, json, texture)` returns the system
  (one handle). JS disposes via effect cleanup (runs on unmount and hot reload
  through the teardown hooks); `ParticleBridge.DisposeOwnedBy(contextId)` in
  `QuickJSUIBridge.Dispose()` is the leak safety net. Each system records the
  context that created it, so tearing one JSRunner down leaves another's
  running; the last bridge's `DisposeAll()` sweeps anything made outside a JS
  call. Physics worlds, shader effects, fx handles, SL programs, GPU buffers,
  sounds, input actions and the 3D scene follow the same ownership rule. Bursts drop when at
  capacity (`max` is the budget knob).
- **Default dot**: without a `texture`, a 64 px disc solid to half its radius with a soft
  edge to nothing at the rim (`SoftDiscAlpha`), so a particle reads as the `size` it was
  given. The quadratic glow it replaced was half bright across only 0.29 of `size`.

**Wire versioning**: the parser accepts v1..v4. Every added field defaults to the
previous behavior, so an older onejs-react keeps working against a newer package;
a newer document reaching an older package is rejected by the version check
rather than silently losing the new fields. RNG draws added by v2/v3
(`aspect`, `tintPalette`, `sheetRandomStart`) are taken only when those features
are configured, so existing configs keep their exact original particle streams.

Tests: `Tests/ParticleTests.cs` (wire parse/validation incl. v1 back-compat,
deterministic sim, attraction arrival, edge modes against a panel-backed rect,
texture grouping, the default dot's width, imperative API semantics, and RT-readback render smoke tests
that verify the additive path and the non-square quad basis end to end).

## ShaderFX (`ShaderFX/` folder)

Runs a fragment shader into a UI element's background, one blit per frame.

The effect is blitted into a RenderTexture shown through `style.backgroundImage`,
**not** assigned as `style.unityMaterial`. That is the whole design decision:

- the shader is an ordinary unlit shader, not a UI Toolkit one, so it owns its
  fragment completely and does not depend on the engine's private
  `UnityUIE.cginc` entry points (which the particle engine does depend on);
- the element stays a normal UI element, so border-radius, clipping, opacity and
  analytic antialiasing all still work. A custom `unityMaterial` costs an element
  its AA, which is what produced the jagged-corner bug in the particle hosts.

`ShaderEffectElement` is deliberately generic (any shader, any
float/vector/colour/texture property), so an effect is a shader file plus a thin
JS wrapper and costs **no engine code**. `<Flame>` is a preset over `<TextureFX>`,
which is itself a preset over `<ShaderEffect>` pointed at `OneJS/TextureFX.shader`.

**The layer stack is data, not generated code.** Runtime shader compilation is
unavailable in player builds, so `onejs-react/src/texturefx.ts` flattens the
builder's layers into uniform arrays (`_LScale/_LScroll/_LParams/_LMode`) that one
shader evaluates in a bounded loop. Hence the fixed `MAX_LAYERS 6` ceiling, shared
between the shader and `MAX_TEXTUREFX_LAYERS` in TS.

**`SetVectorArray` takes `object`, not `float[]`.** A plain JS array of whole
numbers arrives as `int[]`, which does not bind to a `float[]` parameter and makes
the whole method invisible to reflection ("Method not found"). onejs-react sends a
`Float32Array`, which arrives as a `float[]`; `QuickJSNative.ConvertToTargetType`
takes either, the same path PainterBridge uses.

**Scroll units are element-relative.** The shader samples in noise space
(`uv * scale + scroll * t`), so the builder pre-multiplies scroll by scale before
it crosses. Authoring scroll in raw noise cells meant raising `scale` silently
slowed the animation; element-heights per second keeps feature size and speed
independent.

**Painting is driven by layout, not only by ticks.** A freshly attached element
has no rect, so the first `Tick` cannot size a render target. Waiting for the next
tick is fine in play mode but not in edit-mode preview, where
`EditorApplication.update` is throttled hard while the editor is unfocused: the
gap stretches from a frame to seconds and every hot reload reads as a broken
effect. `ShaderEffectElement` therefore also paints from `GeometryChangedEvent`,
guarded against re-entrancy (assigning `backgroundImage` re-dirties layout).

**A program runs compiled in a browser.** A WebGL player cannot compile a
shader either, but its page can: a program arrives with WGSL and GLSL ES printed
by onejs-unity, `SLProgramBridge.SetWebSource` hands them to
`Plugins/WebGL/OneJSSLWeb.jslib`, and `Tick` draws the compiled program into
the same target, at the same point in the frame, where it would otherwise blit
a material. That is the only way a program draws there
(`SLProgramBridge.CompiledOnly`): an element draws nothing until the browser
has compiled its program, a compile
error is logged once by the host, and a page that cannot compile at all throws
when the program is made. The host reads three handles private to
Unity's framework (`GL.textures`, `Module.WebGPU.device`, lib_webgpu's `wgpu`
table); `SLWeb.Describe()` checks all three on first use, so a Unity upgrade
that renames one reports "unavailable" rather than drawing wrong.

**A native player runs a program compiled too.** At the start of every native
build `SLShaderBuildStep` (in the editor assembly) generates a shader for every
program in every `*.sl.json` manifest and writes `SLShaderRegistry` to
`Assets/OneJS.Generated/Resources/OneJS/`. The registry is what makes the build
pack them: `Shader.Find` in a player sees only shaders the build packed.
`SLProgramBridge.FindGenerated` looks there first; the editor also falls back to
`Shader.Find`, because it generates shaders mid session when it records one. A
program the registry lacks draws nothing and logs one error naming its hash.
A program built in code is known only once the editor has drawn it, so it ships
only from the committed `Assets/OneJS.Recorded.sl.json`. Each generated shader
names the hash scheme it was made under (`// SL_HASH_VERSION`) and each app's
manifest names its own (`hashVersion`), so the build fails, saying to run the
app in the editor, when a recorded program is under a scheme no app produces
any more, as every one is after an onejs-sl that changed the scheme; the editor
drops such programs when it records their replacements. `IsCompiled` is true
for either compiled path, and `Census` sorts every live program into drawing
compiled or drawing nothing, which is how a player can report what it draws.

**The editor compiles a program the first time it draws it.** Until then the
program draws nothing:
`CreateMaterial` returns no material, the host hands its HLSL to the recorder,
the next editor update generates the shader, and `AdoptGenerated` gives the
program a material, which the element's `ShaderPass` picks up through
`SLProgramBridge.CurrentMaterial` on its next tick. A program still waiting after
a few seconds warns once. A `.sl` program never waits: `JSRunner` raises
`EditorLoadingBundle` before every editor load, and the generator builds the
shaders of the app.sl.json beside the bundle first.

**A program that reads the frame before keeps a history pair.** Whether it
does is read from its compiled form, not sent by the host: a generated shader
with a `_Prev` property, or web source declaring the previous frame's binding
(`SLProgramBridge.ReadsPrevious`). Such a program draws its raw result into one
half of two `ARGBHalf` linear targets, reading the other half as `_Prev` (the
web page binds it on its own unit), and a display pass copies the new half into
the element's target. Every program gets `frame` and the step in `_Res.zw`
(`sl_Res.w` and `sl_Opt.z` on the web). A frame is one step of the element's
clock: a tick or `Step(dt)` that moved time advances the count and swaps the
halves, a draw at the same time draws the same frame again, and a new program,
a new size, `SetTime` or `ResetTime` makes the next frame frame 0. Frame 0 reads
`Texture2D.blackTexture` (transparent black) instead of a half cleared first,
because in a WebGPU player Unity submits its own clear at the end of the frame,
and a program's first draw into a new texture is submitted before that (the
page checks it alone first), so the clear wiped it. Every later draw is
recorded into Unity's own batch and runs in order, as WebGL2 and native always
do (`OneJSSLWeb.jslib` says how). The plan is
committed only when a frame is drawn,
so a program the page is still compiling steps by all the time that passed
meanwhile. `AcceptsSteppedPrograms` is what a host checks before sending a
program that reads `previous`, `frame` or `deltaTime`.

**A program reads another through a pass.** `ShaderPass` is the drawing
behind every element (program, clock, previous frame, target); the element
sizes it from its layout and shows its target. Made on its own (onejs-react's
`usePass`), a pass is drawn for whatever reads it: `SetProgramPass(slot, pass)`
binds it to a texture slot, and every draw first draws the passes it reads
that have not drawn in this draw (`ShaderEffectBridge.Draws`, counted by
`TickAll`, `Step` and the paint on layout), then binds their `Output`. So a
reader sees this frame's picture, and a pass read twice draws once. `Output`
is wherever the last frame is, a history half included, rebound every draw,
because a Unity side copy could reach a WebGPU player's GPU after the page's
draw, when that draw is the first into its textures. A pass keeps its picture raw like the previous frame (`ARGBHalf`,
linear), sizes itself as a fraction (`Scale`) of the picture it ends up in,
and follows its reader's `SetTime`, `ResetTime` and `Step`. A binding that
would close a cycle is refused with an error, so drawing never loops.
Standalone passes register only to be disposed with their context.

`ShaderEffectElement.SetProgram` keeps the shape it had when a program also
carried the shader language VM's encoding, and ignores that part, so an
onejs-react that still sends a buffer binds its programs; `SetCompiled` is kept
as a no-op for the same reason. `AcceptsCompiledPrograms` is what a host checks
before sending a program with no buffer.

Tests: `Tests/ShaderFXTests.cs` (render-target lifecycle against real layout with
no tick at all, explicit-resolution override, bridge registration, uniform
marshalling contract, ramp/built-in texture caching). The panel fixture is shared
with ParticleTests in `Tests/Fixtures/PanelHost.cs`.

## 2D Physics (`Physics2D/` folder)

JS side: `createPhysicsWorld(host, config)` from `onejs-unity/physics2d`.

- **Shape**: the same as the particle engine. A world crosses once as a versioned wire JSON (`Physics2DWire`, v1), is ticked from `QuickJSUIBridge.TickSystems()` and disposed with the context that created it (`Physics2DBridge.DisposeOwnedBy`).
- **Bodies drive elements**: `PhysicsWorld2D` owns `Rigidbody2D`s under a hidden root and writes each body's element `transform.position` (render time, no relayout). A hundred bodies cost JS nothing per frame.
- **Coordinates**: everything crossing the boundary is in panel units (Y down); this class is the only place they meet physics units (Y up).
- **Contacts**: recorded as flat numbers (`EventStride`, 6 per contact) and handed to JS in one `DrainEvents()` call per frame.
- **Simulation**: `Physics2D.simulationMode = Script`, stepped with `dt` clamped to 50ms.

Tests: `Tests/Physics2DBodyTests.cs`. The wire must match onejs-unity's `src/physics2d/index.ts` field for field, so change both together.

`ElementPlacer` is separate from this world: ojplay simulates its 2D worlds in JS (Rapier 2D) and only hands the frame's placements across, one `PlaceMany` call for every body that carries an element. Elements are held weakly, so a torn down panel takes them with it. Tests: `Tests/Editor/ElementPlacerTests.cs`.

## 3D Models (`Models/` folder)

JS side: `useScene`, `useModel` and `scene.mesh` from ojplay (`src/models.ts`). An optional assembly, `OneJS.Runtime.Models`, compiled only when glTFast (`com.unity.cloud.gltfast` 6.0 or newer) is installed; JS looks `ModelBridge` up by name and names the package when it is missing.

- **Handles only**: `ModelBridge` loads a `.glb` as an inactive template (`Load` is a Task), spawns copies, moves, animates (legacy `Animation`, stepped by hand in edit mode), picks, dissolves and lights them, all through integer handles.
- **One shader**: `ModelMaterialGenerator` builds every glTF material on `Resources/OneJS/ModelLit.shader`: URP's PBR lighting with soft main light shadows, plus a built-in pipeline SubShader on Standard lighting. Every SubShader requires glTFast (`PackageRequirements`), so a project without it builds nothing extra, and `Editor/ModelShaderStripper.cs` drops the built-in one (ModelLit's and GroundLit's) from scriptable pipeline builds. Where neither SubShader runs (HDRP) glTFast's own materials are used and only the dissolve is lost. Both SubShaders' colour pass takes `_ColorMask` (default 15, every channel): 0 writes depth alone, for a shadow fan or an occluder that should cost no blending (`ColorMaskZero_DrawsNoColour`).
- **Models from arrays**: `CreateMesh` makes a model with no file (a template holding a `Mesh` and a ModelLit material it owns), and `SetMesh` gives it positions, indices and the streams it was made with (normals, computed from the triangles when not given, sRGB vertex colours made linear in a linear project, UVs). Positions cross as `Vector3[]` from a Float32Array; indices as the array their typed array names, checked by exact type since the CLR lets an `int[]` pass `is uint[]`. `SetMesh` returns what was wrong as text instead of throwing, so a cart reads the reason rather than an invoke error. The buffers keep a capacity: made exactly its size, marked dynamic on its first redraw, doubling when a redraw outgrows it, 32-bit indices past 65,535 vertices. Vertex colours draw under ModelLit's `_VERTEX_COLOR` (`multi_compile_local`, since the material is made at run time); an alpha below 1 makes the material see-through (`ModelMaterialGenerator.SetSeeThrough`, shared with glTF's Blend). `SetMesh` keeps what a later set may leave out (the indices, and the streams a splat's weights or a sway share) and leaves the `Mesh` readable; `SetMeshOnce` writes a mesh's first vertices from flat numbers and keeps neither, since most meshes are never set again and in a browser each copy is in the 2 GB heap the whole game has. A `SetMesh` after it draws through a new `Mesh` and must bring every stream and the indices, and says which one is missing; `LightMesh` and `SetLightUnwrap` refuse a mesh that kept nothing, with an error naming `SetMesh`. onejs-play does both refills from the arrays it holds outside that heap. Tests: `Tests/Models/Editor/MeshModelEditModeTests.cs`, which also sends the arrays from QuickJS, and `MeshMemoryEditModeTests.cs`. `SetDepthOnly` makes one write depth and no colour: `_ColorMask` 0 at `Geometry - 1`, so its depth is down before what it hides, no shadow for any actor or scatter of it, and an alpha below 1 no longer making it see-through.
- **Ground** (`ModelBridge.Ground.cs`, for onejs-play's `scene.mesh({ texture })` and `({ splat })`): `SetMeshTexture(model, texture, tileU, tileV)` puts a picture on a mesh model's `_BaseMap`, tiled by `_BaseMap_ST`, read at its uvs. A cart's picture is loaded clamped and, on the web, without mips, so the bridge draws its own copy of each: a sRGB `RenderTexture` the picture is blitted into once, repeating, trilinear, anisotropic 4, its mips made by the GPU, shared by every model given the same picture (by reference) and freed with the last of them. `SetMeshSplat(model, layer0..3, tileU, tileV, heightBlend)` paints one from up to four such copies on `Resources/OneJS/GroundLit.shader`, before its first vertices: it moves the model to a GroundLit material and adds `TEXCOORD2` (four floats, the weights) to the colour stream beside the colours (`ColorWeights`), which it adds white when the cart gave none, since a mesh has four streams and a splat with uvs and colours would need a fifth. `SetMesh`'s seven-argument overload takes the weights, one a layer a vertex, as colours are taken; the six-argument one is the same with none. GroundLit is ModelLit's pass code with `MODEL_SPLAT` defined: `ModelLitURP.hlsl` (the textures, `UnityPerMaterial`, the actor values, the baked light, the clip), `ModelLitForward.hlsl`, `ModelLitDepth.hlsl` (shadow caster, depth, depth normals, chosen by a define) and `ModelLitSurface.hlsl` (the built-in pipeline) serve both shaders, and `ModelSplat.hlsl` mixes the layers: the weights normalised, and with `_HeightBlend` above 0 each layer's alpha read as its height, a layer showing where height plus weight comes within `_HeightBlend` of the highest. A define rather than a keyword, so neither shader gains a variant, and a second shader rather than a `multi_compile` on ModelLit, which would double its variants in every build; `GroundLitInstancing.mat` keeps its instancing variants as ModelLit's does. `SetMeshSplatTriplanar(model, metres0..3)` projects chosen layers from the sides in world space instead (`triplanar` in onejs-play): `_SplatTriplanar` holds each layer's repeats a metre, 0 for its uvs, and `SplatLayer` branches on it, a material value, so no variant is added. A triplanar layer blends the three axis projections by the normal to the eighth power (`SplatPlanes`; the fourth gave a 65 degree face 4.5% of the projection from above, stretched down it), drops any under 0.01, and reads all three, so a triplanar layer costs three reads: a per-pixel branch skipping a dropped plane's read compiled, for WebGL 2, to a compare mask in a float register, the NaN bits `ShaderWebGL2NaNTests` refuses. The light unwrap keeps `TEXCOORD2`, and `BakeSceneBuilder` bounces a splat's layers' means mixed by each triangle's weights. Tests: `Tests/Models/Editor/GroundEditModeTests.cs` (drawn colours, copies, refusals, the unwrap, triplanar and its projections' shares) and `Tests/Models/GroundPlayModeTests.cs` (the bake's albedo).
- **A splat's picture** (`ModelBridge.SplatPicture.cs`, for onejs-play's `scene.splatPicture`): `CreateSplatPicture(size)` and `SetSplatPicture(picture, weights, colors)` hold four weight bytes and optionally an sRGB colour a dot, the outer dots on uv 0 and 1, row 0 at v 0. `SetMeshSplatPicture(model, picture, channel0..3, fadeFrom, fadeTo, seconds)` lays it on a splat: a layer's channel is the byte that paints it, or -1 to leave it to the vertices while the others divide the rest. Dots of all zeros, and everything past `fadeTo` metres, are painted by the vertices. GroundLit reads it only where `_SplatPicture.x` is above 0, a material value rather than a keyword, so a splat without one draws the bytes it always drew (`SplatPictureEditModeTests`) and there is no variant to strip. The colours take the place of the vertices' as far as the picture paints. The baked bounce still reads the vertices' paint.
- **Scatter**: `Scatter` takes five floats a copy (x, y, z, yaw, scale) and keeps no GameObject. The copies are sorted in Morton order on x and z and cut every 1,023 (RenderMeshInstanced's limit, for the parts that still draw through it), so a chunk is a patch of ground, and each chunk is one `Graphics.RenderMeshPrimitives` a renderer and submesh. Every copy as each renderer draws it (its matrix with the renderer's own place in the model applied, its tint, its baked light's rectangle) is written once into the scatter's copy texture (`WriteCopies`: RGBAFloat, 1,024 texels a row, five a record, chunk by chunk and renderer by renderer), when the scatter is made and when its baked light changes, and the draw's block says where its records start (`_OjScatterBase`), so a frame hands the graphics card no copy's data. The draw is issued per camera from `RenderPipelineManager.beginCameraRendering` (URP) or `Camera.onPreCull` (built-in), before that camera culls, with the chunk's bounds as `RenderParams.worldBounds`, so Unity culls each chunk for the view and for every shadow pass; a frustum test of its own against the view would drop shadows cast from just outside it. The callbacks are registered only while a scatter exists. A skinned model is refused (0), a model with a scatter stays loaded, and a mesh model's `SetMesh` moving its bounds is followed on the next draw. `ScatterWith(model, data, stride, from, to, fade)` takes ten floats a copy as well (x, y, z, yaw, pitch, roll, scale, then an sRGB tint), rotated `Quaternion.Euler(pitch, yaw, roll)` as onejs-play's actors are, and a range of the camera's distance to each copy's foot: a tint rides in the copy texture, and a range in each renderer's block (`blocks`) as `_ScatterRange`; for the parts drawn with the model's own material, the tint and range ride in a chunk's own `MaterialPropertyBlock` (`look`, or the baked chunk's `light`, which `Dress` fills alike) as the instanced `_ActorTint` and `_ScatterRange`. A chunk whose bounds lie wholly outside its range is not drawn at all (`OutOfRange`), shadows included; inside, `ModelRange.hlsl` dithers each copy across `fade` by interleaved gradient noise against the copy's distance from `_OjEye` (the camera drawn for, set globally per camera so a shadow pass measures from it too), with the near edge using the noise's complement, so a near and a far scatter meeting at one edge cover each pixel once. A copy its range drops whole is collapsed onto its origin in the vertex stage (`ModelRangeKeep`), so in a chunk only partly in range it costs its vertices and nothing after them. A near and far pair costs about what each costs alone, so the far mesh is worth its saving only when it is far cheaper than the near one in pixels as well as triangles, and casts a smaller shadow. Shadow passes cut at the edges without dithering. A tint is drawn over a copy's baked light and left out of the bake's albedo, since the light file's record does not carry it. A copy draws with its own material, a copy of the model's with `_SCATTER` on and Unity's instancing off (`DrawnWith`, `Fit`), whose passes read the copy by `SV_InstanceID` from the copy texture (`ModelScatterCopy.hlsl`, a texture rather than a storage buffer as the skin's palette is, for WebGL 2 and for WebGPU devices with no vertex-stage storage) and reach the world through `ModelObjectToWorld` and its siblings in place of URP's, which read the draw's own matrix. The draw has no per-instance arrays at all: RenderMeshInstanced, which drew copies until 16 Nov 2026, uploads its arrays at their whole capacity on every draw of every pass, 128 copies and 12 KB a draw on WebGPU, 2.1 MB a frame for 20 scatters of 1,000 (PrimoEden). `ModelShaderStripper` keeps the variant only without instancing. The copy follows the model's material by `ComputeCRC`, read once a camera, and is destroyed with its last scatter. A part whose node does not scale alike on every axis (`ScaledAlike`), a scene with Unity's own light probes and the built-in pipeline draw with the model's material instead. `SetScatterShadows(scatter, cast, receive)` turns a scatter's shadow casting off (no shadow pass draws it) and its received shadows off (`_ScatterShadowless` in the chunk's block, read as `MODEL_ACTOR_SHADOWLESS`); `SetScatterVisible(scatter, false)` skips every draw of it until it is shown again. Tests: `Tests/Models/Editor/ScatterEditModeTests.cs`, `ScatterLookEditModeTests.cs`, `ScatterShaderTests.cs` (the compiled variant's constant buffers), and `ShadowReceiveEditModeTests.cs`.
- **Look** (`ModelBridge.Look.cs`, for onejs-play's `scene.mesh({ cutout, twoSided, sway })` and `scene.wind`): `SetMeshCutout(model, cutout)` turns on ModelLit's `_AlphaClip` at `_Cutoff` and keeps the model opaque in the alpha test queue, its alpha being the picture's, the colour's and, newly in every depth pass under `_VERTEX_COLOR`, the vertex colours'. `SetMeshTwoSided(model)` sets `_Cull` off and `_KeepBackNormal`, so a back face is lit by its normal as given. `SetMeshAdditive(model)` and `SetMeshPremultiplied(model, texture)` blend it (`MeshBlend`): added is SrcAlpha and One; premultiplied is One and OneMinusSrcAlpha with `_Premultiplied` 1 (the picture's colour times its alpha) or 2 (taken as it is), the colour's and vertex colours' alphas never touching the colour, and fog, the waterline and `soften` covering as far as its alpha does. Either draws after the opaques with no depth or shadow, and one blend refuses another. `SetMeshSway(model)` adds `TEXCOORD3`, one float, to stream 0 beside the position (`PositionSway`), before the first vertices, since all four streams can be in use already; `SetMesh`'s eight-argument overload takes it, one a vertex, and the light unwrap keeps it. `_Sway` gates `ModelWind.hlsl`'s `ModelSwayed` by a material value, so no variant is added: each vertex moves along the wind by its sway times the copy's scale, `_OjWind`'s strength and a swell, at a phase from the copy's origin, in every pass, so its shadow sways with it. `SetMeshSwayLayers(model)` makes that `TEXCOORD3` four wide (`PositionSwayLayers`: trunk, limb, leaf and phase a vertex, `SetMesh` taking four a vertex) and sets `_Sway` to 2, which takes `ModelSwayedLayered` in place of `ModelSwayed`: a limb's swing and a leaf's flutter along the vertex's world normal, the limb's beat offset by the limb's phase (the fourth's whole part, in 256ths of a turn) and the leaf's by that and the card's (its fraction), so a card whose root carries its wood's trunk, limb and phase moves there as the wood does, then the trunk's bend held to the vertex's distance from the copy's origin, under a gust that is value noise over the ground carried downwind, read at the copy's origin. Both read `float4 sway`, a plain sway's one-wide stream arriving as `(sway, 0, 0, 1)`, and every depth pass, DepthOnly included, now reads the normal so a vertex moves alike in each; a plain sway's path is the code it was, and its bytes are kept by `SwayLayersEditModeTests`. A light unwrap keeps the stream at the width it had. `SetWind` and `SetWindClock` are globals: the clock is onejs-play's scene clock rather than `_Time`, so a paused scene stands still and a recording repeats; `DisposeAll` stills it. Each look is set on the material again when a splat replaces it (`ApplyLook`). Tests: `Tests/Models/Editor/MeshLookEditModeTests.cs` and `SwayLayersEditModeTests.cs`.
- **Leaf light** (`ModelBridge.Material.cs`, for onejs-play's `scene.mesh({ wrap, backLight, backLightColor, backLightFocus, edgeFade })`): `SetMeshLeafLight(model, wrap, backLight, focus, r, g, b)`, wrap and backLight 0 to 1, focus 1 to 16 (4 by default) and the tint sRGB, sets `_LeafLight` (focus in z) and `_LeafTint` at the end of ModelLit's `UnityPerMaterial` (not GroundLit's: a splat is refused it). ModelLit's ForwardLit adds `ModelLeafLight.hlsl` after `UniversalFragmentPBR` and the sky reflection, before the fog: the sun's diffuse light wrapped past the shadow line, as the difference from plain `N.L`, and the sun seen through the surface from behind, tinted by its albedo and `_LeafTint` and raised to the focus, both through URP's `GetMainLight` with its shadow and SSAO's direct occlusion (the shadow is read a second time). One branch on a material value: no keyword, no pass, and at 0 and 0 it adds nothing, so a mesh that does not ask reads the same bytes as before (`LeafLightEditModeTests` keeps them by GPU). The sun only; URP only. `SetMeshEdgeFade(model, start, end)` sets `_LeafEdge`: `ModelEdgeFade.hlsl` dithers a pixel away by `|N.V|` of the triangle's own face, from the screen derivatives of its world position, in ForwardLit and in the DepthOnly and DepthNormals passes alike (so SSAO sees what is drawn), not in the shadow caster; `[0, 0]` takes it off and returns before any of it. `SetMeshNearFade(model, start, end)` (`scene.mesh({ nearFade })`) sets its other half, zw: the same passes dither a pixel away by its own distance from the camera, gone nearer than `start` metres and whole from `end`, so a leaf card at the lens does not fill the screen. Every dither (the range's, the edge's, the near one) is worked out first and clipped after the pass's last picture is read, in ModelLitForward, ModelLitDepth and ModelLitSurface: a picture read beside a pixel already discarded comes from its smallest mip in a browser, and a fading leaf card showed as a solid box. `MeshNormalsEditModeTests` holds a mesh's given normals on an actor and on a scattered copy, near, far and unranged.
- **Sun shadows** (`ModelBridge.SunShadows.cs`, for onejs-play's `sun({ shadows: { distance, cascades, softness, resolution } })`; SHADOWS_DESIGN.md in the container): `SetSunShadows(distance, cascades, softness, resolution)` follows `SetSun`, each value -1 for the project's own. Hard or soft is the light's own; the rest goes through `ISunShadowPipeline`, which `OneJS.Runtime.Models.URP` (`Models/URP/`, `ONEJS_URP` from `versionDefines`, so a project without URP compiles nothing of it) registers on load, marked `AlwaysLinkAssembly` because nothing references it and a player's linker would otherwise drop it with its load hook: distance, cascades and resolution on the active `UniversalRenderPipelineAsset`, in play mode only, their values kept the first time a scene changes them and put back by `DisposeAll`, by a -1, and on leaving play mode; softness as `UniversalAdditionalLightData.softShadowQuality`, a per-light uniform on every target but mobile XR, so no variant is added. A grid of shade per mesh, laid with the realtime shadow by the darker of the two, is built and parked on the `mesh-shade` branch until a cart needs it. Tests: `Tests/Models/URP/SunShadowsPlayModeTests.cs`.
- **Baked light** (`ModelBridge.Light.cs`, for onejs-play's `scene.bake`): onejs-play owns the layout, since xatlas runs there. `LightMesh` hands it a model's triangles in model space as base64 (counts, float32 positions, uint32 indices, every part placed in the model), or "" for a model that cannot be baked into (skinned, depth-only, points or lines); `SetLightUnwrap` rebuilds each part's mesh from the unwrap's `xref`, `uv` and `indices`, every attribute carried over and the layout in TEXCOORD1, and swaps it into the template, the actors and the scatters (whose parts read the template's `MeshFilter` at draw time). `BeginBake` takes each static actor's and copy's atlas rectangle, the probe grid and the bake's samples, bounces (up to `LightBaker.MaxBounces`) and occlusion, gathers the world's triangles with each submesh's diffuse albedo (base colour times its map's mean, less metal) into a `LightBaker`, and bounces the ambient probe's two hemispheres (`sh[c,0] ± sh[c,1]`, the inverse of `HemisphereProbe`) and the live sun. The albedo waits on each base and metallic map's mean, read back through `Lighting/TextureRead.cs` (in a browser, a frame or more later), so the baker itself starts in the first `StepBake` after they land, which answers 0 until then. `StepBake(tiles)` steps it by whole tiles (`LightBaker.TilePaths` paths each, at least one) and shows what is ready: the probes, then each page's draft, then its final, and answers 1 only once the probes are read back. `BakePhase()` says what the steps do now (0 none, 1 the probes, 2 the lightmap while the probes read back, 3 the lightmap, 4 finishing), and `BakePage()` which page: the frame budget starts over when either changes, since a path of each costs differently and the frames a phase or a page changes in are slow at any count. `LightFile()` is the finished bake as `Lighting/LightFile.cs`'s PNG in base64, "" until the lightmap's read lands, and `LoadLight(file, actors, copies, grid, width, height, pages)` shows one in place of a bake, with the same rectangles and grid `BeginBake` takes, refusing a file of another size. The lightmap is the global `_OjLightmap`, a texture array of up to 4 pages (a black one-slice array while there is none, since ModelLit declares an array); a rectangle's page rides in its offset's whole part, and an actor or chunk on a page draws from it once the page has its draft, from the probes before. A baked actor carries `_ActorLightmapST` in its property block (in ModelLit's instancing buffer, beside the dissolve), a scatter chunk carries one per copy, and every other actor gets the probe light at its middle as Unity's own per-renderer SH (`LightProbeUsage.CustomProvided`), which `SampleSH` reads unchanged. A property block costs the SRP Batcher as the dissolve's does, so only actors that need one get one; once a bake has probes that is every actor, baked or moving, so a baked scene leaves the batcher whole and draws instanced (Mac 004 measured that as a win for repeated meshes and about 2 µs a unique actor, on Metal). `ClearLight` (also run by `DisposeAll`) takes them all off. A mesh model's `SetMesh` drops its unwrap. Probes are updated from `beginContextRendering` / `Camera.onPreCull`, registered only while there are probes, for actors that moved a millimetre. Tests: `Tests/Models/ModelLightPlayModeTests.cs`, and `Tests/Models/Editor/ModelLitCompileTests.cs` compiles ModelLit and GroundLit plain and instanced for WebGL 2, WebGPU, Vulkan, D3D and Metal.
- **Scene texture**: `AcquireSceneTexture` counts readers. The first points the bridge's camera at a screen-sized linear texture (ARGBHalf where supported, depth 24), disables it and renders it by hand from `ShaderEffectBridge.BeforeDraw`, raised once a frame just before the effects draw, so a program reads this frame's scene rather than the last. While anything reads the scene in play mode, the effects draw from a player loop entry just before `PostLateUpdate.FinishFrameRendering` (`ShaderEffectBridge.DrawAfterPoses`) rather than as they tick in Update: Unity plays the legacy animations after every Update and deforms the CPU's skins after every LateUpdate, so a scene drawn sooner shows a body, or what hangs on its joints, a frame late (`Tests/Models/SceneTextureTimingPlayModeTests.cs`). Edit mode and an offline renderer draw as they tick. Readers share one texture, resized in place when the screen changes, so a material's binding stays good (WebGL reads its native id each draw). In play mode a camera named `OneJS Clear`, culling nothing, clears the screen in the scene's background colour, since the bridge has switched the scene's own cameras off. The last `ReleaseSceneTexture` gives the camera back to the screen and frees the texture; `DisposeAll` takes both along. Tests: `Tests/Models/Editor/SceneTextureEditModeTests.cs`, `Tests/Models/SceneTexturePlayModeTests.cs`.
- **Scene depth**: `AcquireSceneDepth` counts readers. The first makes a screen-sized R16_SFloat texture (R32_SFloat where a GPU cannot draw halves, null with a warning where neither, or where no pipeline registered `SceneDepthPipeline`), asks for the camera's depth through `WantDepth`, and starts the pipeline's pass. On URP, `UrpSceneDepth` enqueues one render graph pass on the scene camera at `BeforeRenderingTransparents` from `beginCameraRendering`, so the project's renderer needs no feature; it resizes the texture in place to the camera's target and writes the radial distance in metres from `_CameraDepthTexture` (the eye depth times the ray's length, the plane distance for an orthographic camera, the far distance for the sky). Read beside the scene texture it is the same frame, since that camera render is the one `RenderScene` triggers; read alone it is the frame before. The last `ReleaseSceneDepth`, or `DisposeAll`, ends the pass, lets the depth go and frees the texture. Tests: `Tests/Models/Editor/SceneDepthEditModeTests.cs`.
- **Sim passes**: `CreateSimPass` always returns a handle; where it cannot run (not a WebGPU page, no depth pipeline) the handle carries the reason, which `SimPassReady` answers, and every other call does nothing. A runnable pass holds one scene depth reader and a page pass in `OneJSSimPass.jslib`, which compiles the source off the frame and builds its pipelines with explicit layouts. `StepSimPass` writes the uniform block and submits the dispatch at once, so steps run in order, each on its own block. `RenderScene` calls `DrawSimPasses` after `_camera.Render()`, so the particles land in the scene texture before any program reads it, blended premultiplied with no depth attachment; the fragment stage reads `scene.depth` itself. `ReadSimPass` copies through a mapped buffer and polls a frame at a time. `DestroySimPass` and `DisposeAll` free the page pass and the depth reader. Tests: `Tests/Models/Editor/SimPassEditModeTests.cs`; the GPU half is checked in a browser.
- **Sky**: `SetSky` draws `Resources/OneJS/Sky.shader` (no keywords, gated on glTFast like ModelLit) as a `Skybox` component on the bridge's camera with its clear set to Skybox, so the open scene's `RenderSettings.skybox` and ambient are never touched and nothing needs restoring. A gradient (horizon to top above, to bottom below, square root of the height so the horizon is a band), stars, and the sun's disc and glow from the bridge's sun, else `RenderSettings.sun`, else in edit mode the scene's own directional light, in that light's colour. While a sky is up a camera callback (`beginCameraRendering`, `onPreCull`, as scatter's) copies the sun's direction each frame, so a moved sun moves the disc. The fog is ModelFog's globals (below): a band at the horizon in the fog's colour, or with height fog the haze along each ray to infinity. `SetSky(false)` puts SolidColor back and frees the material; `DisposeAll` does too. Tests: `Tests/Models/Editor/SkyEditModeTests.cs`. `SetSkyReflect(true)` (onejs-play's `sky: { reflect: true }`) copies the sky's colours, sun and glow into `_OjSky*` globals each frame, and ModelLit's and GroundLit's ForwardLit add, after `UniversalFragmentPBR`, URP's own environment term with the sky along the reflected ray (`OneJSSkyReflected`, gradient and glow, no disc or stars, softened by roughness, then the fog's sky haze) in place of `_GlossyEnvironmentColor`. One branch on the `_OjSkyReflect` global: no keyword, no pass, no texture, and off it adds nothing, so a scene that does not ask reads the same bytes as before (`SkyReflectEditModeTests` keeps those bytes by GPU). The gradient and glow are `OneJSSky.hlsl`, which `Sky.shader` calls too. `SetSky(false)` turns it off. URP only; the built-in pipeline warns once.
- **Fog** (`ModelFog.cs`, `Resources/OneJS/OneJSFog.hlsl`, for onejs-play's `scene.fog`): no `multi_compile_fog`. `ModelFog` hooks `beginContextRendering` and `Camera.onPreCull` from load and writes `_OneJSFogColor` (linear colour, mode in a), `_OneJSFogParams` (the linear ramp as `unity_FogParams` carries it, the start and the density) and `_OneJSFogHeight` (base, 1 over the thickness) from `RenderSettings` and `ModelFog.HeightBase`/`HeightThickness`, so a project that sets Unity's fog itself fogs its models in every mode. Linear is URP's own per-pixel ramp over the eye depth past the near plane, so a scene drawn with it before draws the same; exp and exp2 run along each pixel's ray from the start; height fog is the closed-form integral of a density falling by e every thickness, and the Sky takes it to infinity. Branches are on the globals alone (ShaderWebGL2NaNTests). `SetFog` sets linear fog and clears the height; `SetFogLaw(mode, density, base, thickness)` after it gives exp, exp2 or height, refusing a linear height. Both save into the restored lighting. Tests: `Tests/Models/Editor/FogEditModeTests.cs` reads each law's pixels against a numeric integral along the ray.
- **Two modes**: in play mode and players the bridge's camera, sun, ambient and fog replace the scene's (screen cameras and directional lights are switched off, `RenderSettings` saved) until `DisposeAll` restores them. In the edit-mode preview it only adds `DontSave` objects and changes nothing in the open scene, so the scene's own sun lights the models; it makes a sun only when the scene has none.
- **Vertex streams**: glTFast lays a mesh with vertex colours out in four streams, and Unity warns "Skinned mesh attributes use wrong streams" as it builds a skinned one. `ModelImport` clears a skinned mesh's `COLOR_0` once the JSON is parsed, before any mesh exists, wherever ModelLit draws; glTFast's own materials do read them, so they keep them. Any other mesh keeps its colours, and `Load` gives each part that has them a copy of its ModelLit materials with `_VERTEX_COLOR` on (`VertexColored`), one copy a material, freed with the model, so they multiply the base colour as glTF means and a bake reads them. A part without colours keeps the shared material. Tests: `VertexColours_MultiplyTheBaseColour_OnThePartsThatHaveThem` (`painted.glb`).
- **Batching**: actors of one model share its materials and draw through URP's SRP Batcher. Only an actor with a value of its own (a dissolve, or baked light: its atlas rectangle or its probe light) gets a `MaterialPropertyBlock`, which takes that actor's renderers out of the batcher, so a baked scene's actors all draw instanced instead; those values are `_ActorDissolve` and `_ActorLightmapST`, declared in an instancing buffer so the materials (all `enableInstancing`) can still instance them. `receiveShadows: false` is bit 0 of the renderer's user value instead (`SetShaderUserValue`, on `MeshRenderer` and `SkinnedMeshRenderer` since 6000.3), which the SRP Batcher carries in its per-draw data, so a ground that keeps no shadow on itself still batches; ModelLit's and GroundLit's forward pass reads it as `unity_RendererUserValue`, per instance under `instancing_options renderinglayer`, and a scattered copy reads 0. Tests: `OnlyAnActorWithValuesOfItsOwn_CarriesAPropertyBlock`, and `ShadowReceiveEditModeTests`, which draws it. Materials made at runtime do not keep instancing variants in a build, so `Resources/OneJS/ModelLitInstancing.mat` and `GroundLitInstancing.mat` exist only to keep them. `UrpSubShader_StaysSrpBatcherCompatible` fails when a property moves out of `UnityPerMaterial`.
- **Teardown**: the models module calls `DisposeAll` when its scene unmounts, which hot reload and leaving edit mode both do. A load still running then is cancelled and destroys what it made, so nothing outlives the domain reload.

- **An actor's texture** (`ModelBridge.Texture.cs`). `SetTexture(actor, texture)` sets every ModelLit base map. `SetMaterialTexture(actor, texture, material)` sets slots whose original material has that exact name, including vertex-coloured and GPU-skinned variants. Null restores the affected originals. Actors share a material for each original material and supplied picture, keeping SRP batching. Pack textures bind directly with their authored sampling settings. Other pictures share the mipmapped `TakeGroundCopy`, which `RefreshGroundCopy` updates after a redraw. The final wearer releases the material and its picture lease. `ModelTexture(model)` returns the model's first authored base map, or null.
- **Packed models and textures** (`ModelBridge.Packs.cs`). Each ModelLit material can supply a linear `_PaintMask`. The loader activates painting on those materials, and `SetColors` accepts an actor whose model has any such mask. `LoadModelPackAssets` resolves both prefabs and loose Texture2D addresses before registering the resulting handles. The pack is read from a temporary file (in a browser that is outside the game's 2 GB) so no copy of the file is in that memory. Its bundle and the file go together, once its last model, its texture directory and every actor's directly bound texture have let go. `UnloadModelPack` frees a whole pack by any of its handles, or nothing: it answers what still uses the pack (a body, a scatter, a model playing its clips, another body wearing one of its pictures), or "" once it is gone. The scene releases its texture directories during teardown.
- **Parts** (`ModelBridge.Parts.cs`): `Parts(model)` lists the names of a model's nodes that carry a mesh and `ShowPart(actor, part, show)` switches the renderers of that name on one actor, leaving what is attached to it alone. A hidden part is not drawn, casts nothing and is not skinned. Test: `APart_IsHiddenAndShownByItsNodesName_OnOneActorAlone` in `Tests/Models/AttachedActorPlayModeTests.cs`.
- **Attached actors** (`ModelBridge.Attach.cs`): `Attach(actor, to, joint, ...)` makes an actor a child of the named bone of another actor's skin, so the pose carries it and nothing runs each frame; `Detach` puts it back under the scene's root where it stood and returns that place. `Joints(model)` lists a model's bones: the bones of its skins, a bone with no weights included, and no other node, so an empty node in the file that is no bone (a socket parented to a bone) cannot be attached to (`AnActor_HangsOnABoneOfTheSkin_WeightedOrNot_AndOnNoOtherNode`, on `Fixtures~/socket.glb`). `Move`, `SetRotation`, `Place` and `PlaceMany` set an actor from its parent, which is the root (never moved) or the joint. Destroying an actor destroys what is attached to it. An unseen actor's clock (`Seen` in `ModelBridge.Skin.cs`) counts what is attached as part of it, as Unity's clip culling does. Tests: `Tests/Models/AttachedActorPlayModeTests.cs`.
- **Shared clips** (`ModelBridge.Clips.cs`): `TakeClips(model, from)` adds another loaded model's legacy clips to a model's template (the same `AnimationClip` objects, so they are held once), after checking that every joint of the giver's skins is at the same path in the taker, and measures the taker's skin bounds again over them. Refused once the taker has actors. `Unload` keeps a giver while a model plays its clips. Tests: `Tests/Models/TakenClipsPlayModeTests.cs`.
- **Actor light** (`ModelBridge.ActorLight.cs`): `SetActorLight(actor, ambient, colour, intensity, direction)` holds an ambient plus a directional light as the actor's SH, the clamped cosine's first three bands scaled so a surface facing the light takes it whole (`ActorLightProbe`), and `Apply` gives it through the property block the probes use, in place of the probes and the baked light, until `ClearActorLight`. No variant is added. Tests: `Tests/Models/Editor/ActorLightEditModeTests.cs`.
- **Colours** (`ModelBridge.Colors.cs`): `SetTint` and `SetColors` give an actor a row of five texels (its tint, then four colours) in one small sRGB texture, `_OjActorColors`, and put the row's number in its renderers' user value above the shadow bit. `SetColorMask` gives a loaded model a linear copy of a mask picture as `_PaintMask`. ModelLit's lit pass multiplies the tint in, and each colour where the mask's channel says (`Painted` in `ModelLitURP.hlsl`). No property block is involved, so differently coloured actors of one model stay in the SRP Batcher. Row 0 is no colours; a white actor gives its row back, and a destroyed actor's row goes to the next. Rows are uploaded once before a frame draws. URP only. Tests: `Tests/Models/ActorColorsPlayModeTests.cs`.
- **Shine** (`ModelBridge.Shine.cs`): a matcap. `SetShinePictures` holds linear copies of two pictures' bytes as the globals `_OjShineAdd` and `_OjShineMultiply`, with `_OjShineOn` saying which exist. `SetModelShine` and `SetMeshShine` give a model's ModelLit materials `_Shine` (add's strength in x, multiply's in y), and `SetActorShine` keeps an actor's share in the alpha of its colour row's tint texel, so a shining actor stays in the SRP Batcher. The lit pass (`Shone` in `ModelLitForward.hlsl`) reads each picture at the view-space normal's xy, after the normal map, masked by an opaque picture's alpha: it multiplies the lit colour by twice the multiply picture and adds 1.4 times the add picture, before the waterline and fog. A branch on a material value, so no variant and no draw is added. Fragment only, so a skin on the graphics card shines as a CPU one does. URP only. Tests: `Tests/Models/ShinePlayModeTests.cs`.
- **Many at once**: `PlaceMany` (eight floats an actor: id, position, quaternion) and `ScaleMany` (two: id, scale) set every actor a frame moved in one crossing each. onejs-play keeps where an actor is in JS and sends a frame's moves when the frame ends, or before it reads a place back (`PanelPoint`, `Pick`). An id that is not an actor is skipped.
- **Skins** (`ModelBridge.Skin.cs`): glTFast makes a SkinnedMeshRenderer with `updateWhenOffscreen` on, so Unity deformed every skinned actor on the CPU, uploaded its vertices and remeasured its bounds each frame whether it was drawn or not (12 of 16 ms a frame for 1,000 people on an M4 Pro, all of them behind the camera). `Load` turns it off and, since Unity then culls by the bounds a renderer was given, fixes them: each joint's box of the vertices it carries, carried through the rest pose and every clip sampled at 30 Hz, in the root bone's space, plus a tenth on every side for the poses a crossfade passes through and the furthest any blend shape moves a vertex. The parts in one space are measured together, each joint's box round every part's vertices it holds, so a model of many parts on one skeleton costs one reach a pose rather than one a part (a PrimoEden villager is 147 parts: 2.9 s of a load measured a part at a time), and a part's bounds hold the parts beside it as well as itself. A clip added to a model later, or a joint a cart may one day scale, has to measure them again. Clips are culled the same way (`AnimationCullingType.BasedOnRenderers`): unseen, an actor's joints stay where they were. Unity stops an unseen clip's time too, so `RunUnseenClocks` (once a frame, from the render callbacks, only while some actor plays a clip) adds the frame's time to the clip each unseen actor was last told to play; seen again, it is in the pose it would have reached. A shadow a light draws counts as seen. `Play` samples an actor's first clip at once, since an actor spawned this frame has not been seen yet and would be drawn once as its model stands. `Load` also asks glTFast for mipmaps, which it leaves off: a loaded picture shimmered on anything far away. `PrepareSkins` measures the same reach in each renderer's own space as well (`Model.skinSpaces`), which a skin on the graphics card is culled by, gathered in the parent's space a part shares with its siblings and brought into its own unless a clip moves the part's node, which is then measured alone in a second pass, and where each skin is drawn as the model stands (`DrawnBounds`: every vertex through its joints, before any clip is sampled), which `Model.bounds` takes: so `Height`, the box a click hits and the point an actor's probes are read at. A skinned renderer's own transform does not move what it draws, so its mesh's bounds in that space are no measure: Blender writes a rig scaled to size as a skin under an armature scaled to a third with its vertices already at their drawn size, and the old measure counted that scale twice (PrimoEden's wolf, drawn 0.91 m tall, read 0.304; `scaled-root.glb` in the tests is such a file).
- **Turned joints** (`ModelBridge.JointTurns.cs`, for onejs-play's `scene.turnJoints`): `TurnJoints(turns)` takes six floats a turn, the actor, the joint's place in `Joints` and a quaternion in the actor's own frame, for the coming frame only. A component on the scene's root, made at the first turn and enabled only while an actor carries one, makes them in a last LateUpdate: after Unity's Animation, before skinning, `PoseGpuSkins` and drawing, on the joints' Transforms, so skins of both kinds and attached actors follow. Parents go first. A joint keeps its rotation from before its turn and gets it back unless its clip has written it since, because Animation writes only the joints its clips hold and none while unseen: turns never pile up. An actor on the graphics card has its palette written when its turns changed a joint, not when the same turn is asked again on a still clip. An unseen actor is left as last posed. `ReadJoints(asks)` takes the turns off and answers the clips' pose of the last frame, seven floats a joint as `BufferBits` text.
- **Skins on the graphics card** (`ModelBridge.GpuSkin.cs`): on the web player Unity skins a SkinnedMeshRenderer on the CPU and writes every seen vertex to the graphics card each frame, still or not (13 to 16 us a seen 1,600 triangle person on an M4 Pro). In play mode under a scriptable pipeline with float textures, `Spawn` makes each skinned renderer of an actor a MeshRenderer over the same mesh, with a copy of its materials with `_OJ_SKIN` on (`Model.skinMaterials`, following the model's material by `ComputeCRC` once a frame), bounds from `skinSpaces`, and three texels a joint in `_OjSkinPalette`, an RGBAFloat texture 1,024 texels wide: each joint's 3x4 matrix from the renderer's space to that space posed (`renderer.worldToLocal * joint.localToWorld * bindpose`). An actor takes one range of the palette, laid out once a model (`LayOutSkins`, `Model.skinLayout`): a joint that several skins list with the same bind pose, their renderers in the same place under the same parent, is one entry, written once and read by all of them, so a model of many parts on one skeleton costs its skeleton once an actor rather than once a part. Skins listing the most joints are laid out first and keep their own mesh; a skin whose joints land out of order in the range draws from a copy of its mesh with its vertices' joints renumbered (`Renumbered`, one copy a model, freed with it), and a mesh that cannot be read keeps a run of its own. `ModelSkin.hlsl` blends up to four joints a vertex in every URP pass. Where the renderer's first joint sits rides in its user value above the colour row (bit 14 up, so the colour row is masked to 13 bits, `MODEL_COLOR_ROW`), which keeps it in the SRP Batcher, and the depth passes take `instancing_options renderinglayer` so an instanced draw carries it too; the base stays under 130,000 joints, since an instanced draw carries the value as a float's bits. `PoseGpuSkins` (once a frame from `beginContextRendering`) writes a seen actor's palette only when its clips' times, weights or enabled states moved, then sends the texture: moving, turning or scaling an actor leaves the palette as it was, so a still actor costs what a rigid one does. The joints stay Transforms played by the actor's Animation, so `Attach`, clip culling and every joint read are unchanged, except that a carrier seen only through what it carries is switched to `AlwaysAnimate` while that lasts (`CullByWhatItCarries`), which the SkinnedMeshRenderer path had for free. A skin stays a SkinnedMeshRenderer with blend shapes, more than four joints a vertex, a non-ModelLit material, in edit mode, on the built-in pipeline, without float textures, once the palette is full, or while `GpuSkinning` is false, which is its default (read at spawn): it has been measured on the web player only, so the caller that has measured its platform turns it on. `FloatTexturesForTests` lets a test stand in for a device without float textures. Tests: `Tests/Models/GpuSkinPlayModeTests.cs` (the graphics card's pose against the CPU's pixel by pixel, with a bind pose control; the reach bounds; no palette write while still, with a playing control; a joint carrying an attached actor; and on `parts.glb`, 41 parts listing one skeleton three ways, a hundred actors all on the graphics card, each joint written once a pose, and the parts posed where the CPU poses them).

Tests: `Tests/Models/` (EditMode and PlayMode, both gated on glTFast) with the `Fixtures~/cubes.glb` fixture its `cubes.mjs` generates. `reach.glb` (`reach.mjs`) is two boxes on two joints with a clip that carries one 4 units out of the mesh's own box, for `SkinnedActorPlayModeTests`, which draws its frames itself since batch mode draws none.

## Audio (`Audio/` folder)

JS side: `audio` from `onejs-unity/audio`. `AudioBridge` exists so sound works the same on QuickJS and WebGL instead of relying on WebAudio, which only exists in a browser.

- `LoadClip(url)` is a Task (a Promise in JS) resolving to a clip handle; `UnloadClip` frees it.
- `Play` / `PlayLooping(clip, volume, pitch)` are single primitive calls returning a voice id; `Stop`, `SetVoiceVolume`, `SetVoicePitch`, `PauseVoice`, `IsPlaying` act on it.
- 24 pooled `AudioSource` voices. When all are busy the oldest non-looping voice is stolen; a playing looping voice never is. A paused voice reports not playing, so it counts as free and its slot can be reused.
- Master controls go through `AudioListener` (`SetMasterVolume`, `SetPaused`). Static state resets at `SubsystemRegistration`.

## Image Fx (`Fx/` folder)

JS side: `onejs-unity/fx` (wire contract in `src/fx/ops.ts`; change both together). `FxBridge.Execute` / `ExecuteInto` replay a chain that crossed as one flat float buffer (a `Float32Array`, whose bytes cross as PainterBridge's do). Runs of per-pixel ops fuse into one blit through `OneJS/FxOps` (up to `MaxFusedOps`, 16, matching the shader's `MAX_OPS`); spatial and neighbourhood ops take a pass of their own. Author colours are sRGB and converted to the linear working space on the way in. Targets and loaded textures are handles, released by `Release` or, on teardown, `DisposeOwnedBy` for the handles that context made; the pool and materials go with the last context (`DisposeAll`).

## WebSocket (`WebSocketBridge.cs`)

The bootstrap installs a standard `WebSocket` class on native platforms (`onopen`/`onmessage`/`onclose`/`onerror`, `send` of strings or binary, `binaryType = "arraybuffer"`); on WebGL the browser's own is used. Behind it, `WebSocketBridge` runs `ClientWebSocket` I/O on background threads and queues events; each `QuickJSUIBridge` registers a context id so `ProcessEvents` in `Tick` delivers only that context's sockets, and `CloseAll` runs on dispose. Binary frames cross as base64. Tests: `Tests/QuickJSWebSocketTests.cs`.

## Console Severity (`JsLog.cs`)

The native console callback carries only a string, so the bootstrap prefixes a control-character level marker (the native library marks its own error lines the same way, through `log_error`) and `JsLog` routes the line to `Debug.Log`, `LogWarning` or `LogError`. A JS error therefore reaches `LogAssert` and CI gates as an error. `JsLog.ErrorCount` / `LastError` let a test assert that an interaction produced no JS error. Kept out of `QuickJSNative` so it needs no native library. Tests: `Tests/JsLogSeverityPlaymodeTests.cs`.

## VirtualClock (deterministic time)

`VirtualClock` is a stand-in for `Time.realtimeSinceStartupAsDouble`. Inactive by
default, so play mode and edit-mode preview are untouched. While active, time only
moves when `Advance()` is called, which lets an offline renderer step the UI by an
exact frame interval regardless of how long a frame took to draw.

Every time-dependent subsystem reads `VirtualClock.RealtimeSeconds` rather than
Unity's clock directly:

| Reader | What it drives |
|--------|----------------|
| `QuickJSUIBridge.Tick()` | the timestamp handed to `__tick`, and therefore every `requestAnimationFrame` callback, JS timer and React scheduler wake-up |
| `ParticleBridge.TickAll()` | particle `dt` |
| `Physics2DBridge.TickAll()` | physics step `dt` |
| `ShaderEffectBridge.TickAll()` | shader effect and program time |

UI Toolkit's own panel clock (USS transitions, the panel scheduler) is separate and
lives outside OneJS. `Editor/Recording/OffscreenPanelRenderer` redirects it per panel
for the duration of a recording so transitions stay in lockstep.

Callers must pair `Begin()` with `End()` in a `finally`. A leaked active clock
freezes every animation in the editor until the next domain reload, which is hard to
diagnose from the symptom. Shader effects, particles and 2D physics measure their dt
through one `TickClock`, which refuses a second tick in the same frame and, when the
clock is behind the last tick (engine realtime differs between play mode and edit
mode, and the recorder hands back to realtime after running ahead), ticks with dt 0
instead of dropping the tick. The particle and shader effect hitch clamp is skipped
while the clock is virtual (dt is then exactly what the renderer asked for).

## Stability & Monitoring

The runtime includes built-in monitoring to detect potential issues early.

### Buffer Overflow Detection (QuickJSContext)
Eval output is limited by buffer size (default 16KB). If output fills the buffer, a warning is logged:
```
[QuickJSContext] Eval output may have been truncated at 16384 bytes.
```
**Solution**: Increase buffer size in constructor or avoid returning large values from eval.

### Handle Table Monitoring (QuickJSNative)
C# objects referenced from JS use integer handles. The handle table is monitored:

| Threshold | Level | Action |
|-----------|-------|--------|
| 10,000 | Warning | Logs potential memory leak warning |
| 100,000 | Critical | Logs critical error |

```csharp
// Monitoring API
int count = QuickJSNative.GetHandleCount();       // Current handle count
int peak = QuickJSNative.GetPeakHandleCount();    // Peak since last reset
QuickJSNative.ResetHandleMonitoring();            // Reset peak and warnings
QuickJSNative.ClearAllHandles();                  // Clear all (on context dispose)
long calls = QuickJSNative.InteropCallCount;      // JS to C# crossings since the domain loaded
```

`InteropCallCount` counts what a piece of JS costs: read it before and after.
A method call is one crossing: the bootstrap remembers, per type, which
members C# reported as methods, so only the first call asks.

### Task Queue Monitoring (QuickJSNative)
Async C# methods create pending task completions. The queue is monitored:

| Threshold | Action |
|-----------|--------|
| 100 pending | Logs warning about queue growth |
| 50 per tick | Max entries **examined** per frame to prevent blocking |

```csharp
// Monitoring API
int pending = QuickJSNative.GetPendingTaskCount();        // Current queue size, all contexts
int peak = QuickJSNative.GetPeakTaskQueueSize();          // Peak since last reset
int foreign = QuickJSNative.GetForeignCompletionCount();  // Entries left for another context
QuickJSNative.ResetTaskQueueMonitoring();                 // Reset peak, warnings and foreign count
QuickJSNative.DiscardCompletionsForContext(ctx.Id);       // Drop one context's entries
QuickJSNative.ClearPendingTasks();                        // Clear queue (last context going away)
```

#### Completions belong to one context

The queue is process-wide but a completion carries the id of the context that registered it
(`QuickJSContext.Id`), and only that context resolves it. A context that meets somebody else's
completion puts it back rather than consuming it, so two JSRunners ticking against one queue no
longer race: without this, the first runner to tick consumed the second's completion and resolved
it into a context where the task id means nothing, leaving the owning Promise pending with nothing
logged (issue #120).

Two consequences worth knowing:

- The per-tick budget counts entries **examined**, not entries processed. Counting processed
  entries would never terminate once foreign completions are put back, and it is what keeps a
  runner with a large backlog from starving a quiet one: requeued entries go to the back, so each
  pass brings a context's own completions forward.
- `RegisterTask(ctx, task)` names the owner. The dispatch path takes it from the context currently
  dispatching. A task registered with no context at all is unowned and retired by whichever context
  ticks first, which is safe only while task ids are process-global.

### Event Handler Cleanup (QuickJSBootstrap.js)
When C# objects are released (either manually via `releaseObject()` or automatically via garbage collection), event handlers registered for that element are automatically cleaned up:

```javascript
// Event handlers are stored per-handle
__eventHandlers.get(handle)  // Map of eventType -> Set<callback>

// Automatic cleanup when handle is released
__cleanupHandle(handle);     // Called before releasing to C#
```

This prevents memory leaks where stale event handlers could accumulate for destroyed UI elements.

### Delegate Handle Tracking (QuickJSBootstrap.js)
When JS functions are assigned to C# delegate properties (e.g., `element.generateVisualContent = callback`), the bootstrap's `__resolveValue` registers a native callback slot. Without tracking, reassigning the delegate leaks the old slot, eventually filling the fixed-size native callback table (4096 slots).

**Solution**: A `__delegateHandleMap` (Map) tracks callback handles keyed by `"{objectHandle}:{propertyName}"` for instance properties and `"s:{typeName}:{propertyName}"` for static properties. The proxy `set` handler frees the old handle before resolving the new value.

**Cleanup paths:**
- **Reassignment**: Proxy setter frees old handle, stores new handle
- **Object release**: `__cleanupHandle(handle)` iterates the map and frees all delegate handles with matching object handle prefix
- **Context dispose**: Entire map is cleared when the QuickJS context is destroyed

**Functions passed as method arguments:** `__resolveArgs` keeps one slot per function in a `WeakMap`, so passing the same function again reaches C# as the same delegate (`RemoveListener(fn)` finds what `AddListener(fn)` added) and a function passed every frame takes one slot. These slots live until the context goes; a fresh closure per call still takes a fresh slot.

**Native callback table:**
- Fixed 4096-slot array (`QJS_MAX_CALLBACKS`) in `quickjs_unity.c`
- `__registerCallback(fn)` → returns slot index
- `__unregisterCallback(handle)` → frees slot for reuse
- "callback table full" error means all slots are occupied (indicates a leak)

### Double-Free Prevention (QuickJSBootstrap.js)
The `FinalizationRegistry` callback can race with manual `releaseObject()` calls. A tracking Set prevents double-free:

```javascript
// Track manually released handles
const __releasedHandles = new Set();

// Safe manual release
function releaseObject(obj) {
    if (!__releasedHandles.has(handle)) {
        __releasedHandles.add(handle);
        __cleanupHandle(handle);
        __releaseHandle(handle);
    }
}

// FinalizationRegistry skips already-released handles
const __handleRegistry = new FinalizationRegistry((handle) => {
    if (__releasedHandles.has(handle)) {
        __releasedHandles.delete(handle);  // Clean up tracking
        return;
    }
    // ... release handle
});
```

### Events Raised While JS Runs (QuickJSUIBridge)
The bridge counts its JS as running (`JsRunning`) inside its own Tick() and event dispatches
(the `_inEval` flag), and whenever a call from its context into C# is being dispatched
(`QuickJSNative.CurrentContextPtr`), however that JS was entered: Eval, GetJSFunction, or a
C# delegate holding a JS function. An event raised then is one the JS caused, and is
delivered as a browser delivers it:

- Focus, click and the rest run their handler synchronously, nested in the JS that caused
  them, as a browser runs one inside `el.focus()` or `el.click()`.
- Microtasks are drained only by the outermost dispatch or the tick, as a browser's
  microtask checkpoint waits for an empty stack. Draining mid-call ran React's scheduler
  inside a flushSync commit made from C#.
- A `ChangeEvent<string>` on a TextElement, Label or Button is never delivered, from JS or C#,
  since a text changing is not a change. Any other ChangeEvent is: C#'s `value` setter and
  `SendEvent` mean to notify. onejs-react writes a `value` prop with `SetValueWithoutNotify`,
  so a value React sets fires no `onChange`, as in React DOM.

Tick() does not run while the JS is running. `EventReentrancyPlaymodeTests` holds each family.

## Profiling (in `Profiling/` folder)

| File | Purpose |
|------|---------|
| `QuickJSProfilerMinimal.cs` | Minimal fast-path test |
| `QuickJSZeroAllocProfilerTest.cs` | Full zero-allocation verification |

## Key Patterns

### Event Delegation
Events captured at root via TrickleDown, dispatched to JS:
```csharp
_root.RegisterCallback<ClickEvent>(OnClick, TrickleDown.TrickleDown);
// → Eval("__dispatchEvent(handle, 'click', {...})")
```

`__dispatchEvent` returns a flags bitmask. A JS `preventDefault()` comes back as
`StopImmediatePropagation()` on the native event, so the target's own callbacks
(a ScrollView's pan, a TextField's typing) never run; `stopPropagation()` stays
JS-only. Pointerdown and navigation move also change focus in `PostDispatch`,
which ignores propagation, so a prevented one is handed to
`FocusController.IgnoreEvent` as well. Each focus change reaches JS as `focus`/`blur`
(not bubbled) and then `focusin`/`focusout` (bubbled), as in the DOM.

### Scheduling
```javascript
requestAnimationFrame(cb)  // Called each Tick()
setTimeout(cb, ms)         // Timer queue
setImmediate(cb)           // A macrotask, as in Node (below)
```
`setImmediate` runs a callback set from ordinary code once the turn's
microtasks settle (React's scheduler relies on that), and one set while
immediates are running on the next tick, so `function step() { work();
setImmediate(step) }` yields to the frame. Installed only if missing.
Every drain pass is bounded: callbacks scheduled during a pass run on the next
pass (a `setTimeout(fn, 0)` chain cannot spin one tick forever), and an
interval fires at most once per pass, re-basing after a stall instead of
burst-firing its backlog. Guarded by `Tests/QuickJSSchedulerTests.cs`.

Timers due in one frame run one at a time, as a browser runs each timer as a
task of its own: the microtasks one callback queues (its awaits resuming) run
before the next callback starts, and a frame callback's run before the first
timer. On QuickJS the drain asks `TimerDrain.RunPendingJobs` for them between
callbacks, still inside the tick, which is the outermost call; on WebGL each
due timer runs in a task of its own, posted through a `MessageChannel`. Timer
callbacks get `__TIMER_BUDGET_MS` (4 ms) of a frame: past it the rest stay
registered and run next frame in due order, and at least one runs each frame.
Frame callbacks and immediates are not budgeted, and neither is anything while
`VirtualClock` is active. Running every due timer back to back, as the drain
once did, made an await beside an 8 ms callback take 8 ms.

### Fast Path
Pre-registered handlers for hot paths (Time.deltaTime, transform.position):
```csharp
FastPath.StaticProperty<Time, float>("deltaTime", () => Time.deltaTime);
FastPath.Property<Transform, Vector3>("position", t => t.position, (t,v) => t.position = v);
```

Calls that miss the fast path go through reflection, which needs the type and member names as strings. `PtrToNameUtf8` (`QuickJSNative.cs`) decodes each name once and keeps it in a 1024-slot table keyed by the name's UTF-8 bytes, so a name JS sends every frame costs no allocation after its first call. Names over 256 bytes and string *values* are decoded per call as before. `MemberNameDecodingTests` guards it.

## Zero-Allocation Interop (QuickJSNative.ZeroAlloc.cs)

For per-frame calls (e.g. GPU compute uniforms and dispatch), a C# method can be bound once and called from JS with no managed allocation.

1. Register at init: `int id = QuickJSNative.Bind<T0, ..., TResult>(delegate)` (`Action`/`Func` with up to 6 arguments), or `RegisterZeroAllocBinding(ZeroAllocHandler)` for a hand-written handler.
2. Call from JS: `__zaInvokeN(id, arg0, ...)`, where N is the argument count. Arguments travel as a stack-allocated `InteropValue` array.
3. `RegisterZeroAllocMethodBinding(typeName, methodName, argCount)` binds a public static method by reflection (what onejs-unity's `interop.bind()` calls); init time only.

The generic `Bind<>` overloads are boxing-free: `GetArg<T>` and `SetResult<T>` convert through `UnsafeUtility.As`. Primitives, strings (valid during the call), object handles and `Vector3`/`Vector4`/`Color` arguments stay zero-alloc, and so do primitive, vector and `Color` returns; a string, data struct or object *return* allocates its buffer or handle the way the fast path does. Max 8 arguments per call.

`GPUBridge.InitializeZeroAllocBindings()` registers the GPU set (`setFloatById`, `setIntById`, `setVectorById`, `setTextureById`, `dispatch`, `getScreenWidth`/`Height`, `propertyToId`, plus string-named convenience variants); JS reads the ids through `GetZeroAllocBindingIds()`. Uniform names are turned into ids once with `GPUBridge.PropertyToID` and cached JS-side, so per-frame calls pass only numbers. See `GPU/README.md`.

## JS Interop Features

The JS runtime (via `QuickJSBootstrap.js.txt`) provides rich interop with C#.

### CS Proxy
Access any C# type via the `CS` global:
```javascript
CS.UnityEngine.Debug.Log("Hello")
var go = new CS.UnityEngine.GameObject("MyObject")
```

### Generic Types
Create generic types by calling the type as a function with type arguments:
```javascript
var IntList = CS.System.Collections.Generic.List(CS.System.Int32)
var list = new IntList()
list.Add(42)

var Dict = CS.System.Collections.Generic.Dictionary(CS.System.String, CS.System.Int32)
var dict = new Dict()
dict.Add("key", 100)
```

### Indexer Support
Access indexed collections using bracket notation:
```javascript
var list = new (CS.System.Collections.Generic.List(CS.System.Int32))()
list.Add(10)
list.Add(20)

// Get by index
var first = list[0]   // Returns 10

// Set by index
list[0] = 100         // Sets first element to 100

// Loop with indexer
for (var i = 0; i < list.Count; i++) {
    console.log(list[i])
}
```

**Supported types**: Any C# type with `get_Item(int)` / `set_Item(int, T)` methods:
- `List<T>`
- `T[]` (arrays)
- Custom indexed collections

**Note**: String indexers (e.g., `dict["key"]`) require explicit method calls:
```javascript
dict.get_Item("key")      // Get
dict.set_Item("key", 42)  // Set
```

### Property/Method Heuristics
The proxy uses naming conventions to determine access type:
- **Uppercase first letter** → Method call (e.g., `obj.GetComponent(...)`)
- **Lowercase first letter** → Property access (e.g., `obj.name`)
- **Known properties** → Explicit property access (`Count`, `Length`, etc.)
- **Numeric string** → Indexer access (`obj[0]`)
- **`get_`/`set_` prefix** → Method call (e.g., `obj.get_Item(0)`)

### Async/Await Support
C# `Task` and `Task<T>` are automatically converted to JS Promises:
```javascript
// Using .then()
CS.MyClass.GetDataAsync().then(function(result) {
    console.log("Got:", result)
}).catch(function(error) {
    console.error("Failed:", error.message)
})

// Using async/await
async function loadData() {
    try {
        var result = await CS.MyClass.GetDataAsync()
        console.log("Got:", result)
    } catch (error) {
        console.error("Failed:", error.message)
    }
}
```

**How it works**:
1. When a C# async method returns `Task`/`Task<T>`, it's registered with a unique ID
2. JS receives a Promise keyed to that ID
3. When the Task completes, `QuickJSUIBridge.Tick()` resolves/rejects the Promise (on WebGL, `TickSystems()`, since `Tick` never runs there)
4. The Promise result is wrapped as a C# object proxy if needed

**Supported return types**:
- `Task` → Promise resolving to `null`
- `Task<T>` → Promise resolving to the result value
- Primitives (`int`, `string`, `bool`, etc.) are converted directly
- Reference types (`GameObject`, custom classes) become C# object proxies

**Error handling**:
- Faulted tasks reject the Promise with the exception message
- Canceled tasks reject with "Task was canceled"
- A rejection nobody has handled once `ExecutePendingJobs()` drains is logged at error level as `[OneJS] Unhandled promise rejection: <reason>`, as browsers report it. The native library's promise rejection tracker (`qjs_track_rejection` in `quickjs_unity.c`) holds rejections until the drain, so a handler attached a moment late still counts. A native library built before 3.9.5 reports nothing; on WebGL the browser reports them itself

### The `onejs` namespace
Every public OneJS global under one frozen name, so nothing generic has to sit on a WebGL host page's `window`. The older names stay as deprecated aliases.

| `onejs.` | Old name |
|----------|----------|
| `isPlaying`, `root` | `__isPlaying`, `__root` |
| `paths.working`, `.persistentData`, `.streamingAssets`, `.data`, `.temporaryCache` | `__workingDir`, `__persistentDataPath`, `__streamingAssetsPath`, `__dataPath`, `__temporaryCachePath` |
| `fs.readText`, `.writeText`, `.exists`, `.directoryExists`, `.delete`, `.list` | `readTextFile`, `writeTextFile`, `fileExists`, `directoryExists`, `deleteFile`, `listFiles` |
| `styles.load`, `.compile`, `.remove`, `.clear` | `loadStyleSheet`, `compileStyleSheet`, `removeStyleSheet`, `clearStyleSheets` |
| `cs.typeOf`, `.extensions`, `.release` | `$typeof`, `useExtensions`, `releaseObject` |
| `cs.typeExists(T or "Name")` | (new) whether a C# type is loaded; a `CS.` path proxy is never nullish, so this is the existence check |

### Fetch API
The runtime provides a web-compatible `fetch()` API for making HTTP requests:
```javascript
// Simple GET request
const response = await fetch("https://api.example.com/data");
const data = await response.json();

// POST with JSON body
const response = await fetch("https://api.example.com/data", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ name: "test" })
});

// Check response status
if (response.ok) {
    const text = await response.text();
}
```

**Supported features**:
- `fetch(url, options)`: Returns Promise<Response>
- Options: `method`, `headers`, `body`
- Request headers: plain object, `Headers` instance, `Map`, or `[name, value]` pairs
- Response properties: `ok`, `status`, `statusText`, `url`, `headers`
- Response methods: `text()`, `json()`, `clone()`
- Headers class: `get()`, `set()`, `has()`, `append()`, `delete()`, `keys()`, `values()`, `entries()`, `forEach()`; constructor accepts a record, pair array, or another Headers/Map

**Implementation details**:
- Uses `UnityWebRequest` under the hood (works on all platforms)
- Supports GET, POST, PUT, DELETE, HEAD methods
- Auto-stringifies object bodies and sets Content-Type header (unless the caller already set one, any casing)
- Header inits are flattened to a plain object before the C# crossing (`Network.ParseHeadersJson` only reads flat `{"key":"value"}` JSON); libraries like supabase-js pass `Headers` instances, which would otherwise serialize as internal fields and drop every header
- Response body is fetched as text; use `json()` to parse
- A request that gets no response (refused, unreachable, timed out) rejects with `TypeError("Failed to fetch <url>: <reason>")`, as on the web and on WebGL; an HTTP error status still resolves with `ok: false`. `Network.FetchAsync` marks that case with an `error` field in its JSON

### Storage API (localStorage/sessionStorage)
Web-compatible storage API using Unity's PlayerPrefs:
```javascript
// Store and retrieve values
localStorage.setItem("theme", "dark");
const theme = localStorage.getItem("theme"); // "dark"

// Store objects as JSON
localStorage.setItem("user", JSON.stringify({ name: "Alice", level: 5 }));
const user = JSON.parse(localStorage.getItem("user"));

// Remove items
localStorage.removeItem("theme");
localStorage.clear(); // only what localStorage stored
```

**Supported methods**: `getItem`, `setItem`, `removeItem`, `clear`, `key(index)` and `length`.

Keys are stored as PlayerPrefs under an `onejs:` prefix, with an index of them in `onejs:__keys`, which is what gives `key()`, `length` and a `clear()` that leaves the game's own PlayerPrefs alone. A key written by OneJS 3.9.4 or earlier (unprefixed) is read once from its old name and copied under the prefix; `removeItem` deletes both.

**sessionStorage**: Alias to localStorage. Unlike web browsers, data persists across app restarts since Unity has no session concept.

**Implementation details**:
- Uses `PlayerPrefs` under the hood (cross-platform)
- Synchronous API (matches web localStorage)
- Values are automatically converted to strings
- `PlayerPrefs.Save()` runs a second after the last write, and on teardown, rather than on every write
- **WebGL**: the PlayerPrefs shim is not installed, the browser's native `localStorage`/`sessionStorage` are used (the bootstrap shares the embedding page's global scope and must not redirect its storage)

### URL API (URL/URLSearchParams)
Web-compatible URL parsing and query string manipulation:
```javascript
// Parse URLs
const url = new URL("https://example.com:8080/path?query=1#hash");
url.hostname;  // "example.com"
url.port;      // "8080"
url.pathname;  // "/path"
url.search;    // "?query=1"
url.hash;      // "#hash"
url.origin;    // "https://example.com:8080"

// Resolve relative URLs
const abs = new URL("/api/data", "https://example.com");
abs.href;  // "https://example.com/api/data"

// Work with query parameters
url.searchParams.get("query");     // "1"
url.searchParams.set("query", "2");
url.searchParams.append("new", "value");

// Build query strings
const params = new URLSearchParams({ foo: "1", bar: "2" });
params.toString();  // "foo=1&bar=2"
```

**URL properties**: `href`, `protocol`, `hostname`, `port`, `host`, `pathname`, `search`, `searchParams`, `hash`, `origin`, `username`, `password`

**URLSearchParams methods**: `get()`, `getAll()`, `set()`, `append()`, `delete()`, `has()`, `toString()`, `keys()`, `values()`, `entries()`, `forEach()`, `sort()`, `size`

**Implementation details**:
- Pure JavaScript implementation (~250 lines)
- WHATWG URL Standard compliant (common cases)
- Supports relative URL resolution with base URL
- Automatic encoding/decoding of special characters
- **WebGL**: the polyfills are not installed, the browser's spec-complete natives are used (the polyfill `URLSearchParams` is not iterable, so it must never shadow the native on a shared page)

### Base64 Encoding (atob/btoa)
Web-compatible Base64 encoding and decoding:
```javascript
// Encode string to Base64
btoa("Hello, World!")  // "SGVsbG8sIFdvcmxkIQ=="

// Decode Base64 to string
atob("SGVsbG8sIFdvcmxkIQ==")  // "Hello, World!"

// Common use cases
const encoded = btoa(JSON.stringify({ user: "alice", id: 123 }));
const decoded = JSON.parse(atob(encoded));

// JWT-like payload handling
const payload = atob(token.split('.')[1]);
```

**Limitations**:
- Only supports Latin1 characters (0-255). For Unicode, encode to UTF-8 first.
- `btoa()` throws if string contains characters outside Latin1 range.

**WebGL**: the polyfills are not installed, the browser's native `btoa`/`atob` are used.

**Implementation details**:
- Pure JavaScript implementation
- Handles padding correctly (=, ==)
- Validates input characters

### FileSystem API
The runtime provides file system access for loading configuration, themes, and other runtime data. This is particularly useful for modding support, theming, and user preferences.

**Path globals**: Convenience access to Unity application paths:
```javascript
__persistentDataPath    // Application.persistentDataPath (user-writable, persists)
__streamingAssetsPath   // Application.streamingAssetsPath (read-only, bundled with app)
__dataPath              // Application.dataPath (game data folder)
__temporaryCachePath    // Application.temporaryCachePath (temporary cache)
```

**File operations**:
```javascript
// Read a file (async)
const content = await readTextFile(`${__persistentDataPath}/config.json`);
const config = JSON.parse(content);

// Write a file (async, creates directories automatically)
await writeTextFile(`${__persistentDataPath}/prefs.json`, JSON.stringify(prefs));

// Check existence (sync)
if (fileExists(`${__persistentDataPath}/theme.uss`)) {
    const uss = await readTextFile(`${__persistentDataPath}/theme.uss`);
    compileStyleSheet(uss, "user-theme");
}

if (directoryExists(`${__persistentDataPath}/mods`)) {
    // Load mods...
}

// Delete a file
deleteFile(`${__persistentDataPath}/old-cache.json`);

// List files with pattern matching
const themes = listFiles(`${__persistentDataPath}/themes`, "*.uss");
const allFiles = listFiles(`${__persistentDataPath}/mods`, "*", true); // recursive
```

`loadStyleSheet(path)` is the short form of the theme example above for a path relative to the working directory, which is the app's `~/` folder in the Editor and `persistentDataPath` in a build. `~/` is not shipped, so styles the game ships go through `compileStyleSheet()` from the bundle.

**Use cases**:
- **Runtime theming**: Load USS files from user-writable storage
- **User preferences**: Save/load JSON configuration
- **Modding support**: Load user-provided content
- **Caching**: Store computed data for faster subsequent loads

**Implementation details**:
- `readTextFile()` and `writeTextFile()` are async (return Promises)
- `fileExists()`, `directoryExists()`, `deleteFile()`, `listFiles()` are sync
- Paths must be absolute (use the path globals as base)
- `writeTextFile()` automatically creates parent directories
- Works in Editor and standalone builds

### Array Marshaling
JS arrays and TypedArrays are automatically marshaled to C# arrays when calling C# methods:

```javascript
// TypedArrays → typed C# arrays
const floats = new Float32Array([1.5, 2.5, 3.5])
CS.MyClass.TakeFloatArray(floats)  // float[]

const ints = new Int32Array([1, 2, 3])
CS.MyClass.TakeIntArray(ints)  // int[]

// JS arrays of objects → Unity struct arrays
const vectors = [
    { x: 1, y: 2, z: 3 },
    { x: 4, y: 5, z: 6 }
]
CS.MyClass.TakeVector3Array(vectors)  // Vector3[]

// Tuple-style arrays also work
const colors = [
    [1, 0, 0, 1],  // Red (r, g, b, a)
    [0, 1, 0, 1]   // Green
]
CS.MyClass.TakeColorArray(colors)  // Color[]

// Direct mesh creation example
const mesh = new CS.UnityEngine.Mesh()
mesh.vertices = [{ x: 0, y: 0, z: 0 }, { x: 1, y: 0, z: 0 }, ...]  // Vector3[]
mesh.normals = [{ x: 0, y: 1, z: 0 }, ...]  // Vector3[]
mesh.uv = [{ x: 0, y: 0 }, { x: 1, y: 0 }, ...]  // Vector2[]
mesh.triangles = new Int32Array([0, 1, 2, ...])  // int[]
```

**Supported TypedArray mappings**:
| TypedArray | C# Type |
|------------|---------|
| `Float32Array` | `float[]` |
| `Float64Array` | `double[]` |
| `Int32Array` | `int[]` |
| `Int16Array` | `short[]` |
| `Int8Array` | `sbyte[]` |
| `Uint32Array` | `uint[]` |
| `Uint16Array` | `ushort[]` |
| `Uint8Array`, `Uint8ClampedArray` | `byte[]` |
| `BigInt64Array` | `long[]` |
| `BigUint64Array` | `ulong[]` |
| `Float16Array` | `float[]` |

A typed array crosses as its bytes (`InteropType.TypedArray`, 14): native QuickJS
copies them out of the array's buffer (the zero-alloc path points at them in
place), the WebGL jslib copies them into the wasm heap, and C# copies them once
into the managed array. A view (`subarray`) brings only its own elements; a
detached one arrives empty; a `DataView` is not a typed array and crosses as an
object. A typed array a JS callback returns to C# arrives the same way.

A method that only reads the numbers can take a `TypedArrayView` instead of an array:
it points at the bytes where they are, so C# copies nothing, and throws if it is read
after the method returns. Use it for big arrays. A `float[]` is garbage as soon as the
method ends, and in a browser garbage waits for the frame to end and grows a C# heap
that never shrinks. Once one overload of a name takes a view, all its overloads get views.

```csharp
public static void Fill(int id, TypedArrayView positions) {
    ReadOnlySpan<Vector3> at = positions.As<Vector3>(); // a Float32Array, three numbers a Vector3
}
```

**Supported object array mappings**:
| JS Object Shape | C# Type |
|-----------------|---------|
| `{ x, y }` | `Vector2[]` |
| `{ x, y, z }` | `Vector3[]` |
| `{ x, y, z, w }` | `Vector4[]` |
| `{ r, g, b, a }` | `Color[]` |
| `[x, y]` (tuple) | `Vector2[]` |
| `[x, y, z]` (tuple) | `Vector3[]` |
| `[x, y, z, w]` (tuple) | `Vector4[]` / `Color[]` |

**Implementation details**:
- JS arrays are serialized as JSON with a `__csArray` marker and type hint
- Type inference runs on the first element for JS arrays; a number array is
  `int[]` when every element is whole, so pass a `Float32Array` to a `float[]`
- Empty typed arrays (e.g., `new Int32Array(0)`) preserve their type
- Empty JS arrays (`[]`) default to `object[]`
