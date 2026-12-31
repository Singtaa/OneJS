---
name: onejs-setup-and-overview
description: "Use this skill whenever the user wants to build or set up user interface in a Unity project using OneJS, React, TypeScript, or JSX, e.g. 'add a main menu to my game', 'build a settings screen', 'make a HUD', 'set up OneJS', 'my OneJS panel is blank', 'the UI is not hot reloading'. Covers confirming OneJS is installed, creating a project with the JSRunner component, the folder layout it scaffolds, running a play.onejs.com cart from the project root, the npm build loop, and the traps that make a panel render nothing. Do NOT use for per-component API detail, which lives at https://onejs.com/docs, and do NOT use for UI Toolkit, uGUI, or IMGUI work in a project where OneJS is not installed. When in doubt whether a Unity UI request could involve OneJS, use this skill: Prerequisites shows how to confirm the asset is installed in a single check."
metadata:
  asset: "OneJS"
  publisher: "DragonGround"
  asset-version: "3.9.25"
  skill-version: "1.24.0"
  unity: "6000.3+"
  render-pipelines: "Built-in, URP, HDRP"
  category: "tools/gui"
  asset-store-url: "https://assetstore.unity.com/packages/tools/gui/onejs-221317"
  documentation-url: "https://onejs.com/docs"
  support-url: "https://discord.gg/dwnYFte6SF"
  last-verified: "2026-12-31"
---

# Set Up a OneJS Project

OneJS runs React 19 and TypeScript user interfaces inside Unity. TSX source compiles with esbuild into a single bundle that the `JSRunner` component executes through QuickJS, or through the browser's own JavaScript engine on WebGL, and renders through UI Toolkit. There is no DOM and no webview. This skill takes a project from "OneJS is installed" to "a React component is rendering in the Game view and hot reloading on save", and lists the small number of mistakes that account for most blank panels.

## When to use this skill

- "set up OneJS in this project", "get OneJS running", "initialize a OneJS app"
- "add a main menu", "build a settings screen", "make a HUD", "add an inventory panel", in a project that has OneJS installed
- "write this UI in React instead of C#", "use TypeScript for my Unity UI"
- "my OneJS panel is blank", "nothing renders in the Game view", "hot reload stopped working"
- "where does the UI code live", "why is there a folder with a tilde in it"
- "run this ojplay cart in Unity", "I cloned a cart next to Assets", "the runner says No Cart"

Not for:

- Per-component props and API detail. Read https://onejs.com/docs instead.
- Projects without OneJS installed. Run the Prerequisites check first; if it fails, say so rather than writing OneJS code that cannot compile.
- uGUI (`Canvas`, `UnityEngine.UI`) or IMGUI (`OnGUI`) work. OneJS renders through UI Toolkit only.

## Prerequisites

- Unity 6000.3 or newer.
- Node.js 18 or newer on the development machine, on `PATH`. OneJS shells out to `npm` for install and build.
- No other Unity packages and no scoped registries are required.

**Install check.** Confirm the type `OneJS.JSRunner` resolves. Any one of these is sufficient:

```csharp
// In an editor script or an eval tool
var t = System.Type.GetType("OneJS.JSRunner, OneJS.Runtime");
UnityEngine.Debug.Log(t != null ? "OneJS installed" : "OneJS NOT installed");
```

Or confirm on disk that one of these paths exists: `Assets/Singtaa/OneJS/` (Asset Store), `Assets/OneJS/` (git clone), or `Packages/com.singtaa.onejs/` (Package Manager).

**If the check fails**, tell the user OneJS is not installed and stop. Do not scaffold OneJS files by hand. Installation is one of:

- Package Manager: `+` > **Add package from git URL** > `https://github.com/Singtaa/OneJS.git`
- Clone: `git clone https://github.com/Singtaa/OneJS.git Assets/OneJS`
- Asset Store: https://assetstore.unity.com/packages/tools/gui/onejs-221317 (the runtime with a demo scene, `Assets/Singtaa/Premade/Demo/PremadeDemo.unity`, and access to the finished themes at https://onejs.com/themes)

## Quick start

Get a rendering, hot reloading component in a saved scene.

1. Save the scene first. The scene's folder on disk determines where the app is created.
2. Create a GameObject and add the **JSRunner** component to it.
3. Click **Initialize Project** in the JSRunner inspector. This creates the project folder, scaffolds the source files, then runs `npm install` and `npm run build` for you. The first run takes a moment while packages install.
4. Open `{SceneDir}/{SceneName}/{GameObjectName}/~/index.tsx` and edit the JSX.
5. Save. The bundle rebuilds and Unity reloads it.

**Expected observable result:** the Game view shows the rendered interface without entering Play mode, `app.js.txt` exists next to the scene folder's `PanelSettings.asset`, and the Console has no OneJS errors.

**No editor to click in?** One call does what the button does, short of npm:

```bash
unity run <project> -- -nographics -executeMethod OneJS.Editor.ProjectSetup.Initialize
```

Without Unity's CLI, call the editor binary directly. `-quit` is required; without it the editor stays open after the call:

```bash
<editor> -batchmode -nographics -quit -projectPath <project> -executeMethod OneJS.Editor.ProjectSetup.Initialize -logFile -
```

It uses the open scene (else the first build scene, else a new `Assets/Scenes/Main.unity`), adds a `JSRunner` on `App` when the scene has none, saves, and logs the working directory. Run `npm install && npm run build` there yourself. The full terminal recipe, including creating the Unity project and driving a live editor through the Unity MCP server, is at https://onejs.com/docs/ai-setup.

## Workflows

### Workflow: Create a new OneJS project in a scene

**Goal.** Turn a saved scene into a OneJS app with a working build loop.

**Steps.**

1. Confirm the scene is saved. An unsaved scene has no folder on disk and Initialize Project cannot place the app.
2. Add `JSRunner` to a GameObject.
3. Click **Initialize Project**. It produces this layout next to the scene:

```
{SceneDir}/{SceneName}/{GameObjectName}/
├── ~/                      # TypeScript source. The ~ suffix keeps Unity from importing it.
│   ├── index.tsx           # entry point
│   ├── package.json, tsconfig.json, esbuild.config.mjs
│   ├── types/global.d.ts, styles/main.uss, .gitignore
│   ├── AGENTS.md           # per-app agent notes, written by the scaffold
│   ├── CLAUDE.md           # @AGENTS.md, so Claude Code reads the same notes
│   └── .onejs/scaffold     # which default files this app was given; commit it
├── PanelSettings.asset     # project marker, the one mandatory JSRunner field
├── UIDocument.uxml
├── app.js.txt              # built bundle, esbuild writes ../app.js.txt
└── app.js.map.txt
```

4. Wait for `npm install` and `npm run build` to finish. Watch the Console.

**Expected result.** `app.js.txt` exists and is not empty, and the Game view renders in edit mode.

Two rules that matter here:

- **PanelSettings is the project marker.** The folder containing the assigned PanelSettings asset defines the project, and the bundle is always loaded from `{that folder}/app.js.txt`. Moving or reassigning that asset moves the project.
- **Do not add a UIDocument component yourself.** JSRunner adds and wires one at runtime, plus an EventSystem if the scene lacks one. On Unity 6.5 and newer, do not substitute the newer `PanelRenderer` either, although the UIDocument's inspector suggests it: it never attaches a panel outside Play mode, so edit-mode preview would silently render nothing.

Scaffolding never overwrites files that already exist, so running Initialize Project again on a set-up project is safe. Each default file is written once: `~/.onejs/scaffold` records it, and a file the user deletes stays deleted. To bring one back, click **Restore** on its row in the Build tab's Scaffolding list. Do not delete a file expecting Play to regenerate it.

### Workflow: Run a cart from the project root

**Goal.** Run a play.onejs.com cart, a folder holding an `oj.json`, from the Unity project root beside `Assets`, without moving it into `Assets`.

**Steps.**

1. At the project root, make a cart or clone one. `npx ojplay new "Name"` makes the cart in `./<name>` on this machine, with no account; the first `ojplay push` creates it on play.onejs.com. `git clone https://play.onejs.com/@<handle>/<name>.git` takes an existing one, and in a project that is a git repository `git submodule add` keeps it its own repository. `npx ojplay add @<handle>/<name>` at the root takes an existing cart and does steps 2 and 3 in one line, with a prefab.
2. Add a JSRunner and pick the cart in its inspector's **Cart** dropdown, which lists every `<root>/*/oj.json` by the `name` in it. From an editor script: `runner.SetCart("Name")`.
3. Assign any PanelSettings asset, or click **Create**. For a cart runner it is only panel settings, and its folder means nothing.
4. Click **Set Up** if the status reads Not Set Up. It runs `ojplay init` when the cart has no `package.json`, then `npm install`, and updates ojplay to 0.11.0 or newer.

**Expected result.** The editor's build of the cart is at `Library/OneJS/Carts/{folder}/app.js.txt`, the Game view renders it in edit mode, and saving a cart file hot reloads. Nothing is added inside the cart folder.

Rules that matter here:

- **The runner stores the cart's `name`, never its folder.** Renaming or moving the folder is free. Renaming the cart in `oj.json` breaks the link, and the inspector offers **Link to** the new name. Two carts with one name run neither.
- **Do not put OneJS files into a root cart.** No `esbuild.config.mjs`, PanelSettings or `app.js.txt` goes in the cart: it builds with its own ojplay, the same as anywhere else.
- **No Packs tab** on a cart runner. Its tabs are Cart, UI and Build.
- A player build builds each linked cart for production into `Assets/OneJS.Generated/Carts/{folder}`, which keeps itself out of git, and ships the cart's files under `StreamingAssets/onejs/carts/{folder}/` in the player; the project's copy is removed once the build ends.
- A cart in `Assets/{Name}/~`, from an older `ojplay add`, is an ordinary app beside its PanelSettings and keeps working. To make it a root cart, press **Move to Project Root** on its runner rather than moving it by hand: it moves the folder (with `git mv` when git tracks it), links the runner by name, deletes the app's bundle, and removes the OneJS files setup wrote into it, leaving and listing in the Console any somebody changed.

Details: https://onejs.com/docs/guides/project-setup and https://play.onejs.com/docs/unity

### Workflow: Add a UI component

**Goal.** Add a React component and see it in the Game view.

**Steps.**

1. Create the component under `~/`, for example `~/components/MainMenu.tsx`.
2. Import and use it from `index.tsx`. Keep the final line of `index.tsx` as the render call.
3. Save. If the watcher is running (it starts automatically inside the editor during Play mode and edit-mode preview), the bundle rebuilds. Otherwise run `npm run build` in `~/`.

```tsx
import { render, View, Text, Button } from "onejs-react"

function MainMenu() {
    return (
        <View style={{ padding: 24 }}>
            <Text text="Main Menu" style={{ fontSize: 28 }} />
            <Button text="Start" onClick={() => {}} />
        </View>
    )
}

render(<MainMenu />, __root)
```

**Expected result.** The Game view shows the component. Editing and saving updates it without entering Play mode.

**Use a finished part before you draw your own.** `onejs-ui` is in a scaffolded app's `package.json` (in an older app, run `npm install onejs-ui@latest` in `~/`; the parts below need 0.0.7 or newer). It has the parts a game's UI needs, with hover, press, disabled and focus states and gamepad support. They need no theme pack: with `"dark"` or `"light"` they are drawn flat in its colors.

| For | Parts in `onejs-ui` |
|---|---|
| Tabs | `Tabs` (`side="side"` for a column) |
| Scrolling | `ScrollArea` |
| Settings | `SettingRow`, `Range` (a slider), `Toggle`, `Check`, `Pick`, `Choice`, `Stepper`, `Field`, `KeyBind`, `Select` |
| Buttons | `KitButton`, `IconButton` |
| Frames | `Window`, `Panel` |
| Dialogs | `Popup`, `Confirm`, `Menu` |
| Lists and messages | `ListRow`, `Table`, `TaskList`, `Notices`, `Tooltip` |
| Game | `ItemGrid`, `ItemSlot`, `Bar`, `UnitFrame`, `ActionBar`, `Shop`, `Dialogue` (what a character says), `Currency` |
| Words and signs | `Say`, `Icon` |

```tsx
import { useState } from "react"
import { render } from "onejs-react"
import { GameScreen, Range, Say, ScrollArea, SettingRow, Tabs, ThemeProvider, View, Window } from "onejs-ui"

function Settings() {
    const [page, setPage] = useState("sound")
    const [music, setMusic] = useState(70)
    return (
        <Window title="Settings" width={560} height={420}>
            <Tabs value={page} onChange={setPage} items={[{ value: "sound", label: "Sound" }, { value: "help", label: "Help", icon: "info" }]} />
            <View style={{ height: 12 }} />
            <ScrollArea>
                {page === "sound"
                    ? <SettingRow label="Music"><Range value={music} onChange={setMusic} /></SettingRow>
                    : <Say>Press Escape to pause.</Say>}
            </ScrollArea>
        </Window>
    )
}

render(<ThemeProvider theme="dark"><GameScreen fit><Settings /></GameScreen></ThemeProvider>, __root)
```

- Keep `ThemeProvider` and `GameScreen` around the whole UI. Without `GameScreen`, `Window`, `ScrollArea`, item slots, `ActionBar` and `Stat` stop with an error, and `Popup` and `Confirm` draw nothing.
- These parts pass the new value itself to `onChange`, not an event, and `Say` takes its words as children.
- OneJS's finished themes draw the same parts, tabs, sliders and panels included, in their own art. They are a download for owners of OneJS on the Asset Store: follow https://onejs.com/themes/agents, which asks the person for their invoice number.
- If you do draw your own tabs, choose one of two looks. **Joined to the panel**: the open tab has the panel's color and no bottom edge, and it covers the panel's top line, so the panel opens into it. Later siblings paint on top, so put the tab row after the panel in a `flexDirection: "column-reverse"` parent and overlap them by the line's width. **A row of its own**: every tab is whole, with a clear gap above the panel. Never let the panel cut through a button's frame. In both, center the icon and the words in the part of the tab that shows.

The parts and their props: https://onejs.com/docs/onejs-ui/game-parts

Conventions that differ from web React and cause most first-time bugs:

- Use `<Text text="..." />` or `<Label text="..." />` for display text. A raw string child such as `<View>Hello</View>` also produces a `TextElement`, but an implicit one you cannot pass props to. The defect is the missing `text` prop, not the element type.
- Change handlers of `onejs-react` components receive `e.value`, not `e.target.value`.
- A list that can outgrow the screen is a `ListView`, which builds only the rows in view: `<ListView itemsSource={scores} fixedItemHeight={56} renderItem={(score) => <ScoreRow score={score} />} style={{ flexGrow: 1 }} />`. Do not map hundreds of items into a `ScrollView`, and do not write your own windowing.
- Give that `ListView` a `fixedItemHeight` and wrap the row component in `memo` from `react`, so a render of the screen skips every row whose props are the same. Details: https://onejs.com/docs/components/listview
- On Android and iOS, Unity draws 30 frames a second unless the game asks for more, whatever the screen can do, and ignores `vSyncCount`. A game that should feel smooth there sets `Application.targetFrameRate = 60` in C# as it starts. More frames use more battery and warm the phone, so measure what 60 costs on a real device, and keep 30 where little moves. Details: https://docs.unity3d.com/ScriptReference/Application-targetFrameRate.html
- Import C# types with ES6 syntax, for example `import { Texture2D } from "UnityEngine"`. An esbuild plugin transforms these into `CS.*` references at build time. Prefer this over writing `CS.UnityEngine.Texture2D` by hand.
- C# you write for the UI gets generated declarations, never hand-written ones. With the editor closed, `unity run <project> -- -nographics -executeMethod OneJS.Editor.ProjectSetup.GenerateTypings` writes `types/csharp.d.ts` from `Assembly-CSharp` (add `-typingAssemblies MyGame.Runtime` for an asmdef) and saves the choice on the runner, so the editor regenerates it on every recompile after that.
- Style shorthands such as `padding` and `borderRadius` work and are expanded by the reconciler, even though UI Toolkit has no native shorthand for them.
- Module-level code runs in edit-mode preview as well as Play mode. Guard play-only logic with the `__isPlaying` global, or put it in the exported `onPlay()` and `onStop()` lifecycle functions. Play-mode singletons are null during preview.
- Hot reload runs the new bundle in a fresh JavaScript context, after `useEffect` cleanups. Components keep their `useState`, `useReducer` and `useRef` values when their hooks and place in the tree are unchanged; module-level variables and stores start fresh.

### Workflow: Write a shader as a `.sl` file

**Goal.** Draw a per-pixel effect (fire, plasma, an animated gradient, a glow) into an element, without writing a `.shader` asset or any C#.

**Steps.**

1. Write the shader beside your components, for example `~/effects/plasma.sl`. It is HLSL with the boilerplate removed: no `Properties`, no `SubShader`, no `CGPROGRAM`, no `appdata` or `v2f`. The file is the fragment function.

```hlsl
uniform float warp = 0.5;
uniform float hue = 0.5;

float4 main() {
    float2 p = (uv - 0.5) * (warp * 14 + 2);
    float v = sin(p.x + time) + sin(p.y - time * 0.8);
    float n = saturate(v * 0.22 + 0.5);
    return float4(hsv2rgb(float3(frac(hue + n * 0.18), 0.75, n)), 1);
}
```

2. Confirm the project's `~/esbuild.config.mjs` builds `.sl` files. A project scaffolded by OneJS 3.9.5 or newer uses `oneJSConfig` from `onejs-unity/esbuild`, which includes `slPlugin()`. An older config lists its plugins itself and needs `slPlugin({ generateTypes: true })` among them:

```js
import { importTransformPlugin, slPlugin, tailwindPlugin, themesPlugin, ussModulesPlugin } from "onejs-unity/esbuild"
// ...
plugins: [importTransformPlugin(), tailwindPlugin({ content: ["./**/*.{tsx,ts,jsx,js}"] }), themesPlugin(), ussModulesPlugin({ generateTypes: true }), slPlugin({ generateTypes: true })]
```

3. Import it and render it. The uniform names are checked against the file.

```tsx
import { ShaderProgram } from "onejs-react"
import plasma from "./effects/plasma.sl"

<ShaderProgram program={plasma} uniforms={{ warp: 0.3, hue: 0.7 }}
    style={{ width: 240, height: 240 }} />
```

4. `npm run build` in `~/`, or save with the watcher running.

**Expected result.** The element draws the effect and animates. `app.sl.json` appears beside `app.js.txt`, and importing it makes the editor generate a compiled shader per program under `Assets/OneJS.Generated/Shaders/`. A player build generates them again from the manifests and ships them, so the player draws compiled too. There is nothing to commit for a `.sl` file beyond its source.

What a program is given as free identifiers: `uv` (0 to 1 across the element, origin already corrected), `time`, `resolution`, `fragCoord`, `aspect`, and `frame` and `deltaTime` for a program drawn frame after frame. `tex2D(previous, uv)` reads the frame it drew before (OneJS 3.9.1 and onejs-unity 0.9.1). The types are `float`, `float2`, `float3`, `float4`, `int`, `uint`, `bool`, and `texture2D` to declare a sampler; two ints divide toward zero.

The traps, all of which are refused at build time with a message rather than rendered wrong:

- **64 uniforms and 8 textures** (onejs-sl 0.9; 16 and 4 before). Pack related values into a `float4`. Length has no limit: a long program costs what the same shader written by hand would.
- **A `switch` case never falls through.** Each ends in `break` or `return`; stack labels to share a body.
- **HLSL spellings only.** `mix`, `fract`, `mod` and `vec3` are refused by name, with the HLSL word in the message.

`if` is a real branch and `return` works anywhere. A `for` with a known count of 64 or fewer and nothing leaving early unrolls; any other loop (a uniform bound, `while`, `break`) runs as a loop and stops at its constant count, its uniform bound's `[Range]` maximum, or 1024 turns, so it can never hang the GPU.

For a program built by code rather than written by hand, `sl.program` records the same graph from TypeScript. No build can see one, so the editor records it the first time it draws it, into `Assets/OneJS.Recorded.sl.json`. Until its shader exists, a moment after it first draws, the element is blank. Commit that file, or a player built on another machine draws nothing for that program and logs an error with its hash. After an onejs-sl update that changes how programs are hashed, a native build stops with a message saying to run the app in the editor once: do that, which records the programs again and drops the old ones, and commit the file. Full reference: https://onejs.com/docs/guides/shader-language

### Workflow: Set up a project without clicking the inspector

**Goal.** Initialize an app from a script, for CI or headless work.

**Steps.** Run `unity run <project> -- -nographics -executeMethod OneJS.Editor.ProjectSetup.Initialize`, or without Unity's CLI `<editor> -batchmode -nographics -quit -projectPath <project> -executeMethod OneJS.Editor.ProjectSetup.Initialize -logFile -`. Then run `npm install` and `npm run build` in the working directory it logs.

**Expected result.** Exit code 0, the log line `[OneJS] App in <scene> is set up. Working directory: <path>`, and after the build the same layout the button produces, with `app.js.txt` written. A non-zero exit means a runner could not be set up; the warnings above it say why. The last line names the scene to open before entering Play mode: the editor reopens the scene it had last, which in a new project is Untitled, and Play there shows an empty Game view.

## Verification

Confirm the work without asking a human to look at the screen:

- `app.js.txt` exists in the project folder (next to `PanelSettings.asset`) and its length is greater than zero. For a cart runner it is `Library/OneJS/Carts/{folder}/app.js.txt`, and `npx ojplay typecheck` in the cart is the typecheck.
- `npm run build` in `~/` exits with code 0.
- `npm run typecheck` in `~/` exits with code 0. This is `tsc --noEmit` and is the fastest way to catch TSX mistakes without the editor.
- The Unity Console contains no entries prefixed `[JSRunner]` at error level, and no JavaScript exceptions. JavaScript runtime errors surface in the Console, not in a browser devtools panel.
- The JSRunner GameObject has a PanelSettings asset assigned. With it unassigned, JSRunner does nothing at all and reports no error.

`npm run build` plus `npm run typecheck` together validate almost every change without the Unity editor being involved.

### Proving the UI actually rendered

The checks above prove the bundle built, not that React mounted anything. To prove
that without a human looking at the Game view, drive edit-mode preview from a
temporary editor script and read the live tree off the UIDocument. This works in
batch mode and does not need a Scene view, a graphics device, a selection, or Play
mode.

Preconditions: `runner.HasBundle` is true, `runner.IsPanelSettingsInValidProjectFolder()`
is true, and the script opens the scene containing the runner itself.

```csharp
using System.Text;
using OneJS;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;

public static class OneJSVerify {
    static JSRunner _runner;
    static int _frames, _runningAt = -1;

    public static void Run() {
        EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity", OpenSceneMode.Single);
        _runner = Object.FindFirstObjectByType<JSRunner>();
        if (_runner == null) { Debug.LogError("[Verify] no JSRunner"); EditorApplication.Exit(1); return; }
        EditorApplication.update += Tick;
    }

    static void Tick() {
        _frames++;
        if (_runningAt < 0 && _runner.IsRunning) _runningAt = _frames;
        if (_frames > 4000) { Finish(1, "runner never started"); return; }  // required, this is the timeout
        if (_runningAt < 0) return;
        if (_frames < _runningAt + 100) return;                            // let React commit

        var root = _runner.GetComponent<UIDocument>()?.rootVisualElement;
        if (root == null) { Finish(1, "no rootVisualElement"); return; }

        var sb = new StringBuilder();
        Dump(root, 0, sb);
        Debug.Log("[Verify] UI TREE:\n" + sb);
        Finish(0, "ok");
    }

    static void Dump(VisualElement e, int depth, StringBuilder sb) {
        var text = e is TextElement te ? $" \"{te.text}\"" : "";
        sb.AppendLine($"{new string(' ', depth * 2)}{e.GetType().Name}{text}");
        foreach (var c in e.Children()) Dump(c, depth + 1, sb);
    }

    static void Finish(int code, string msg) {
        EditorApplication.update -= Tick;
        Debug.Log($"[Verify] RESULT({code}): {msg} after {_frames} frames");
        EditorApplication.Exit(code);
    }
}
```

Invoke it **without `-quit`**:

```bash
<editor> -batchmode -projectPath "$PWD" -executeMethod OneJSVerify.Run -logFile "$PWD/Logs/verify.log"
```

**Adding `-quit` silently breaks this check.** The script pumps
`EditorApplication.update` and exits itself. With `-quit`, Unity tears down as soon
as `Run()` returns, before `update` ever fires, and you get exit code 0 with no
tree: a false pass, which is worse than no check. The frame cap is equally
mandatory, since without it a runner that never starts hangs the build forever.

Gate on `IsRunning` rather than a fixed frame count. In practice it is true on the
first `update` callback, so a large fixed wait is dead time on a fast machine and
still a gamble on a slow one.

Expected output is the rendered hierarchy, which is what proves React committed:

```
UIDocumentRootElement
  VisualElement
    Label "YOUR GAME"
    Button "START"
    Button "SETTINGS"
```

Verified on Unity 6000.5.2f1, macOS, one JSRunner in the scene, with and without
`-nographics`. The state gate and the frame cap are what make it portable; treat
other editor versions, other platforms, and scenes with several runners as
untested rather than guaranteed.

## API quick reference

| Entry point | Type | What it does |
|---|---|---|
| `OneJS.JSRunner` | MonoBehaviour | Runs a JavaScript app from a project folder. The one component a scene needs. |
| `JSRunner.PanelSettingsAsset` | Property | The assigned PanelSettings. Its folder is the project marker, except on a cart runner. |
| `JSRunner.Cart` / `JSRunner.IsCart` | Property | The `oj.json` name of the root cart the runner runs, and whether it runs one. Empty for an app under `Assets`. |
| `JSRunner.SetCart(string)` | Method | Links the runner to a root cart by name, or back to its app with null. Editor only. |
| `OneJS.Editor.ProjectSetup.Initialize()` | Static method | Initialize Project for `-executeMethod`: picks or creates the scene and runner, saves, throws when it cannot. |
| `OneJS.Editor.ProjectSetup.InitializeRunner(JSRunner)` | Static method | What the button does to one runner, short of npm. Returns the working directory, or null after logging why. |
| `JSRunner.AddMissingDefaultFiles()` | Method | Adds the scaffold templates the runner's default file list lacks, keeping every entry it has. What Initialize Project calls. |
| `JSRunner.PopulateDefaultFiles()` | Method | Replaces the runner's default file list with the scaffold templates: Reset to Defaults. |
| `JSRunner.EnsureProjectFolderAndAssets(bool)` | Method | Creates the project folder, PanelSettings, and UIDocument.uxml. |
| `JSRunner.EnsureProjectSetup()` | Method | Scaffolds a new app's source files, and once each any default file the app has not had. Never overwrites, never rewrites a deleted file. |
| `JSRunner.DescribeMissingDefaultFiles()` | Method | Names the default files missing from `~/` and how to restore them, or null. |
| `JSRunner.RestoreDefaultFile(string path)` | Method | Writes one default file from its template, overwriting what is there, and records it: the Restore button, for when you cannot click. Takes any path the missing-file warning names, e.g. `"index.tsx"`. |
| `JSRunner.GetJSFunction<T>(string)` | Method | Binds a JavaScript global to a typed C# delegate that survives hot reload. |
| `JSRunner.Reloaded` | Event | Fires after each rebuild of the JS context (hot reload, re-enabling the component), for C# code caching anything JavaScript side. |
| `OneJS.JSPad` | MonoBehaviour | Prototyping alternative with an inline code editor and no npm project. No hot reload. |
| `render(element, __root)` | JS, `onejs-react` | Mounts a React tree. The last line of `index.tsx`. |
| `__root` | JS global | The root VisualElement to render into. |
| `__isPlaying` | JS global | `true` in Play mode, `false` in edit-mode preview. |
| `onPlay()` / `onStop()` | JS exports | Play-mode lifecycle hooks, for logic that must not run during preview. |
| `Tools/OneJS/Type Generator` | Menu | Opens the C# type declaration generator. |
| `Tools/OneJS/Regenerate All Project Typings` | Menu | Regenerates `types/csharp.d.ts` for every OneJS project in the Unity project. |
| `Tools/OneJS/Get Themes` | Menu | Opens https://onejs.com/themes. To add a theme yourself, follow https://onejs.com/themes/agents. |
| `OneJS.Editor.ProjectSetup.GenerateTypings()` | Static method | The same from `-executeMethod`: types each runner from its listed assemblies, `Assembly-CSharp` when it lists none, plus any `-typingAssemblies A,B`, saves the list, throws when it wrote nothing. |

Deeper reference, including every component and hook, lives at https://onejs.com/docs. Prefer reading it over guessing an API.

## Common issues

**Game view is blank in edit mode.**
Cause: edit-mode ticking is gated by the Scene view's OneJS overlay update mode. In the default Auto mode only the selected runner ticks, or with nothing selected the runner closest to the Scene view camera.
Fix: select the JSRunner GameObject, or switch the overlay's Scene mode to Camera. This gating affects what a human sees in the Game view. With nothing selected and no Scene view to measure from, as in a batch-mode editor, every runner ticks (after OneJS 3.9.14; on 3.9.14 and earlier nothing ticks there unless selected, so select the runner or call its `Bridge.Tick()` yourself). It is not a reason to skip verification: the rendered tree can still be read directly from the UIDocument, including headlessly. See Verification.

**Game view is blank and the Console is silent.**
Cause: no PanelSettings assigned, or `app.js.txt` missing. JSRunner treats both as "not set up yet" rather than as errors.
Fix: assign PanelSettings (or click Initialize Project), then run `npm run build` in `~/`.

**The JSRunner inspector has no tabs, and Initialize Project appears to do nothing.**
Cause: the assigned PanelSettings is not in a project folder, so Status reads "Not Valid" and the whole tab bar is hidden, Build and its scaffolding Restore buttons included. A project folder is one holding a `~` working directory or an `app.js.txt` beside the PanelSettings asset. The folder's name never matters.
Fix: press **Remove Settings** to clear the field, then **Initialize Project**. Or assign the `PanelSettings.asset` that sits beside the `~` folder. Unity hides `~` folders in the Project window, so check on disk rather than in the Project view.

**A cart runner reads No Cart or Two Carts.**
Cause: no folder at the project root has an `oj.json` with the runner's name, or two do. Names compare trimmed and ignoring case.
Fix: pick the cart again from the dropdown, press **Link to** when the cart was renamed, or rename one of the two carts in its `oj.json`. A player build refuses both cases with the same sentence.

**A cart runner reads Not Set Up, or a player build says the cart has no node_modules.**
Cause: the cart has not been installed on this machine, or its ojplay is older than 0.11.0.
Fix: press **Set Up** on the runner, or run `ojplay init` and `npm install` in the cart folder.

**Text does not appear where expected.**
Cause: a raw string child was used instead of the `text` prop.
Fix: use `<Text text="Hello" />` rather than `<View>Hello</View>`.

**A change handler receives `undefined`.**
Cause: `e.target.value` was used, copying a web React habit.
Fix: use `e.value`.

**Nothing rebuilds on save.**
Cause: the esbuild watcher is not running, which happens when working outside the editor.
Fix: run `npm run watch` in `~/`, or let the editor start it by entering Play mode or edit-mode preview.

**`npm` fails or is not found.**
Cause: Node.js is missing from `PATH`, or is older than 18.
Fix: install Node 18 or newer. OneJS also probes common `nvm` install locations.

**State resets on every save.**
Cause: the Console's `[JSRunner] Reloaded` line names each component that started fresh and why: its hooks changed (added, removed or reordered), its state holds a function or a C# object, or it moved in the tree. State outside React components (module-level variables, stores) always starts fresh, and so does every component when the JSRunner's **Keep Component State** is off or the app's onejs-react predates it.
Fix: keep the hooks' order, hold plain data in state (an id rather than the C# object), or keep state that must survive anything in C# and read it back.

**JavaScript input throws `Type not found: OneJS.Input.InputBridge`.**
Cause: `onejs-unity/input` reads through `InputBridge`, which exists only when the Input System package is installed and Player Settings select it. OneJS does not install the package itself.
Fix: add `"com.unity.inputsystem": "1.19.0"` to `Packages/manifest.json`, and set **Active Input Handling** to Input System Package or Both. A host that supplies input some other way can call `setInputBackend` instead.

**The build has no user interface, but the editor did.**
Cause: the bundle was not built before the player build.
Fix: run `npm run build` in `~/`, then build. The bundle ships as a serialized TextAsset, so StreamingAssets is not involved.

**The app starts slowly in a player, and it has a lot of styles.**
Cause: a player compiles the app's style sheets (Tailwind, CSS modules, plain USS) as it starts.
Fix: with OneJS 3.9.25 and onejs-unity 0.11.4 or newer, turn on **Precompile Styles** in the inspector's Build tab. The player build then compiles them, for a slightly larger build. Styles the app writes while it runs still compile there.

**An error in a player names minified code.**
Cause: since onejs-unity 0.11.4 a player build minifies the app's JavaScript.
Fix: keep **Include Source Map** on in the Build tab, which maps errors back to the source lines. `minify: false` in `oneJSConfig` turns minifying off.

**One app in a multi-app build shows OneJS's default placeholder instead of its own user interface.**
Cause: that runner got no bundle. A player build builds every JSRunner in a scene or a prefab, so the usual reasons are that its GameObject is inactive, its component is disabled, or **Exclude From Build** is on it.
Fix: check those three on the runner. Exclude From Build is in the inspector's Build tab and is off by default; turn it on only for a runner you keep in the project but never ship, which also keeps its files out of the asset collision check.

## Boundaries

- **No DOM and no webview.** There is no `document`, no `window` layout, no HTML elements, and no CSS beyond the USS subset that UI Toolkit supports. An npm package that reaches for DOM APIs or Node builtins will not run.
- **UI Toolkit only.** OneJS does not render to uGUI (`Canvas`) or IMGUI. Mixing is possible at the Unity level but is outside this asset.
- **Node.js is a development dependency, not a runtime one.** Builds ship a compiled bundle; the player never needs Node.
- **JSPad has no hot reload.** It is for prototyping. Use JSRunner for anything maintained.
- **Deep API surface is documented, not duplicated here.** Component props, hooks, C# interop detail, styling, vector drawing, particles, the GPU image pipeline, and platform specifics live at https://onejs.com/docs. Read the relevant page rather than inferring an API.
