using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OneJS.Utils;
using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.EventSystems;
using UnityEngine.UIElements;

namespace OneJS {
    /// <summary>
    /// Attribute for configuring how pair fields are displayed in the inspector.
    /// </summary>
    [AttributeUsage(AttributeTargets.Field)]
    public class PairDrawerAttribute : PropertyAttribute {
        public string Separator { get; }

        public PairDrawerAttribute(string separator = "→") {
            Separator = separator;
        }
    }

    /// <summary>
    /// Controls which Unity update loop drives the JS tick.
    /// </summary>
    public enum TickMode {
        Update,
        LateUpdate
    }

    /// <summary>
    /// A key-value pair for exposing Unity objects as JavaScript globals.
    /// Key is the global variable name, Value is any UnityEngine.Object.
    /// </summary>
    [Serializable]
    public class GlobalEntry {
        [Tooltip("The global variable name (e.g., 'myTexture' becomes globalThis.myTexture)")]
        public string key;
        [Tooltip("Any Unity object to expose to JavaScript")]
        public UnityEngine.Object value;
    }

    /// <summary>
    /// A key-value pair for default files to scaffold.
    /// Key is the target path (relative to WorkingDir), Value is the TextAsset content.
    /// </summary>
    [Serializable]
    public class DefaultFileEntry {
        [Tooltip("Target path relative to WorkingDir (e.g., 'index.tsx' or 'styles/main.uss')")]
        public string path;
        [Tooltip("TextAsset containing the file content")]
        public TextAsset content;
    }

    /// <summary>
    /// Status of a default file relative to its template. TemplateUpdated is a file nobody
    /// changed since it was written, whose template has changed since.
    /// </summary>
    /// <summary>
    /// A default file on disk against its template. <see cref="Differs"/> is a file that differs
    /// from the template with no record of what it was written with, so OneJS cannot tell whether
    /// the user changed it or the template moved on.
    /// </summary>
    public enum DefaultFileStatus { UpToDate, Modified, Missing, Invalid, TemplateUpdated, Differs }

    /// <summary>
    /// MonoBehaviour that runs JavaScript from an auto-managed working directory.
    /// Automatically creates UIDocument and PanelSettings if not present.
    ///
    /// Features:
    /// - Zero-config: Working directory is auto-created next to the scene file
    /// - Auto-scaffolding: Creates project structure on first run
    /// - Live Reload: Polls entry file for changes and hot-reloads
    /// - Hard Reload: Disposes context and recreates fresh on file change
    /// - Zero-config UI: UIDocument is added at runtime; PanelSettings/VisualTreeAsset assigned then.
    ///
    /// Directory structure (for scene "Level1.unity" with JSRunner on "MainUI"):
    ///   Assets/Scenes/Level1/MainUI/~/  (working dir, ignored by Unity)
    ///   Assets/Scenes/Level1/MainUI/PanelSettings.asset (folder marker)
    ///   Assets/Scenes/Level1/MainUI/app.js.txt (bundle TextAsset)
    ///
    /// Platform behavior:
    /// - Editor: Loads JS from filesystem with live reload support
    /// - Builds: Loads from embedded TextAsset (auto-generated during build)
    /// </summary>
#if UNITY_EDITOR
    [ExecuteAlways]
#endif
    public class JSRunner : MonoBehaviour {
        const string DefaultEntryContent = "console.log(\"OneJS is good to go!\");\n";
        const string DefaultBundleFile = "app.js.txt";

        // Tracks whether initialization has completed (for re-enable handling).
        // Non-serialized: managed explicitly by EnteredPlayMode/ResetPlayModeState.
        bool _initialized;

        [Tooltip("On Play start, give the panel initial keyboard focus and route navigation to it (fixes \"must click the panel once before arrow keys work\"). Disable for multi-panel / hybrid world-UI projects that manage EventSystem selection themselves.")]
        [SerializeField] bool _grabFocusOnStart = true;
        // One-shot guard for the initial focus; reset on reload so it re-grabs after live reload.
        bool _initialFocusDone;

        // UIDocument is added at runtime and assigned from _panelSettings/_visualTreeAsset; not shown in editor.
        UIDocument _uiDocument;

        // True only while the UIDocument on this GameObject is one JSRunner added itself, so the
        // cleanup in OnValidate removes what JSRunner created and never a component the user put
        // there before adding JSRunner. Serialized so it survives domain reloads and scene saves.
        // A project saved before this field existed deserializes false, which leaves a UIDocument
        // behind rather than deleting one the user wanted; that is the safe direction to be wrong in,
        // and the value is deliberately never inferred from the scene.
        [SerializeField, HideInInspector] bool _uiDocumentAddedByRunner;

        [Tooltip("PanelSettings asset for the UI. Assigned to the runtime UIDocument. Auto-created in instance folder on Initialize if not set.")]
        [SerializeField] PanelSettings _panelSettings;

        // The oj.json name of the root cart this runner runs (Runtime/README.md, Root Carts). Empty is an app
        // under Assets anchored by its PanelSettings, exactly as before carts; every cart code path
        // is behind IsCart. A name, never a path: a folder outside Assets has no GUID, and a path
        // string breaks when the folder moves. ojplay finds this declaration to tell whether the
        // installed OneJS has cart runners, so keep its name and type.
        [Tooltip("The oj.json name of a cart at the project root to run. Empty runs the app beside the Panel Settings asset.")]
        [SerializeField] string _cart;

        [Tooltip("VisualTreeAsset (UXML) for the UI. Assigned to the runtime UIDocument. Auto-synced from project folder when Panel Settings is set.")]
        [SerializeField] VisualTreeAsset _visualTreeAsset;

        [SerializeField] ThemeStyleSheet _defaultThemeStylesheet;

        [Tooltip("Automatically reload when the entry file changes (Editor only)")]
        [SerializeField] bool _liveReload = true;
        [Tooltip("On a live reload, components keep their useState, useReducer and useRef values when their hooks are unchanged. " +
            "Anything that is not plain data, such as a C# object, and any component whose hooks changed, starts fresh.")]
        [SerializeField] bool _keepStateOnReload = true;
        [Tooltip("Enable Janitor to clean up GameObjects created by JS on reload")]
        [SerializeField] bool _enableJanitor = true;

        [Tooltip("Include source map in build for better error messages")]
        [SerializeField] bool _includeSourceMap = true;

        [Tooltip("Prepares your styles when you build, so the app starts faster. The build may get a little bigger.\n\n" +
            "Covers Tailwind, CSS modules and imported .uss files. Styles the app writes while it runs are compiled then, as always.")]
        [SerializeField] bool _precompileStyles;

        [Tooltip("Leave this runner's app out of the build. Every JSRunner in a scene or " +
            "a prefab is built unless it opts out here.\n\n" +
            "Turn it on for a runner you keep in the project but never ship: a template prefab, " +
            "or a scene that is not in the build. An excluded runner gets no bundle and no assets, " +
            "its files cannot collide with another app's, and if it does reach a player it runs " +
            "OneJS's default placeholder app instead of yours.")]
        [SerializeField] bool _excludeFromBuild;

        [Tooltip("Which Unity update loop drives the JS tick. LateUpdate runs after all Update calls, useful when reading transform/physics results.")]
        [SerializeField] TickMode _tickMode = TickMode.Update;

        [Tooltip("Mark this GameObject as DontDestroyOnLoad so it persists across scene changes.")]
        [SerializeField] bool _dontDestroyOnLoad;

        [Tooltip("Editor-only: show the JSRunner tabs even when Panel Settings is not assigned (for debugging UI).")]
        [SerializeField, HideInInspector] bool _enableDebugMode;

#if UNITY_EDITOR
        [ContextMenu("Toggle Dev Mode")]
        void ToggleDevMode() {
            _enableDebugMode = !_enableDebugMode;
            UnityEditor.EditorUtility.SetDirty(this);
        }
#endif

        // Auto-generated TextAssets (created during build)
        [SerializeField, HideInInspector] TextAsset _bundleAsset;
        [SerializeField, HideInInspector] TextAsset _sourceMapAsset;

        [Tooltip("Default files to create in WorkingDir if missing. Path is relative to WorkingDir.")]
        [PairDrawer("←")]
        [SerializeField] List<DefaultFileEntry> _defaultFiles = new List<DefaultFileEntry>();

        [Tooltip("C# assemblies to generate TypeScript typings for (e.g., 'Assembly-CSharp').")]
        [SerializeField] List<string> _typingAssemblies = new List<string>();
        [Tooltip("Automatically regenerate typings when C# scripts are recompiled.")]
        [SerializeField] bool _autoGenerateTypings = true;
        [Tooltip("Output path for generated .d.ts file, relative to WorkingDir.")]
        [SerializeField] string _typingsOutputPath = "types/csharp.d.ts";

        [Tooltip("USS stylesheets to apply to the root element on init/reload.")]
        [SerializeField] List<StyleSheet> _stylesheets = new List<StyleSheet>();
        [Tooltip("TextAssets to load and evaluate before the entry file. Useful for polyfills or shared libraries.")]
        [SerializeField] List<TextAsset> _preloads = new List<TextAsset>();
        [Tooltip("Unity objects to expose as JavaScript globals (globalThis[key] = value).")]
        [PairDrawer("→")]
        [SerializeField] List<GlobalEntry> _globals = new List<GlobalEntry>();

        [Tooltip("Packs to load. Files are extracted at build time, accessible via __pack('slug') at runtime.")]
        [FormerlySerializedAs("_cartridges")]
        [SerializeField] List<Pack> _packs = new List<Pack>();

        // Which folder this runner extracts its packs to. A runner saved before packs were renamed
        // from cartridges has no such field and loads the initializer, so it keeps @cartridges for
        // every pack, new ones included, and the imports its app already has keep resolving. Reset,
        // which runs when the component is added in the editor, makes a new runner use @packs.
        [SerializeField, HideInInspector] bool _legacyPackFolder = true;

        // The context, the bundle's onPlay/onStop and the tick, shared with JSPad
        JsHost _host;
        JsHost Host => _host ??= new JsHost("JSRunner", TranslateErrorMessage);
        QuickJSUIBridge _bridge => _host?.Bridge;
        bool _scriptLoaded => _host != null && _host.ScriptLoaded;

        // Live reload state
        DateTime _lastModifiedTime;
        DateTime _lastReloadTime;
#if UNITY_EDITOR
        BundleWatcher _bundleWatcher;
#endif
        int _reloadCount;
        string _lastContentHash;
        Janitor _janitor;

        // Self-healing state: staleness detection + deferred init retry
        float _lastReloadFromStaleness; // Time.realtimeSinceStartup of last staleness-triggered reload
        int _stalenessReloadCount;      // Consecutive staleness-triggered reloads (reset on successful tick)
        const int MaxStalenessReloads = 3;
        const float StalenessReloadCooldown = 2f;

#if UNITY_EDITOR
        static readonly List<JSRunner> _instances = new List<JSRunner>();

        /// <summary>
        /// All enabled JSRunner instances. Avoids FindObjectsByType; register/unregister in OnEnable/OnDisable.
        /// </summary>
        public static IReadOnlyList<JSRunner> Instances => _instances;

        // Edit-mode preview state (non-serialized, rebuilt on enable)
        bool _editModePreviewActive;
        float _nextEditModeTick;
        const float EditModeTickInterval = 1f / 30f; // 30Hz throttle
        // Preview auto-start retry (see SchedulePreviewAutoStart)
        double _previewStartDeadline;
        double _nextPreviewStartAttempt;
        const double PreviewStartRetryWindow = 10.0;
        const double PreviewStartRetryInterval = 0.25;
        // Edit-mode previews only. Play Mode ticks every runner, as a player build does.
        public static Func<JSRunner, bool> EditModeUpdateFilter;
#endif

        // Public API
        public QuickJSUIBridge Bridge => _bridge;
        public bool IsRunning => _scriptLoaded && _bridge != null;
        public bool IsLiveReloadEnabled => _liveReload;

        /// <summary>Whether a live reload keeps component state (onejs-react, #155).</summary>
        public bool KeepStateOnReload {
            get => _keepStateOnReload;
            set => _keepStateOnReload = value;
        }
        /// <summary>Always 0.5, the default it had. Live reload no longer polls the bundle on an interval.</summary>
        [Obsolete("PollInterval no longer does anything: live reload notices a rebuild on its own, within about 0.1 s.")]
        public float PollInterval => 0.5f;
        public int ReloadCount => _reloadCount;
        public DateTime LastModifiedTime => _lastModifiedTime;
        public DateTime LastReloadTime => _lastReloadTime;
        public bool IncludeSourceMap => _includeSourceMap;
        /// <summary>Whether a player build compiles this app's style sheets ahead of time (PrecompiledStyles).</summary>
        public bool PrecompileStyles => _precompileStyles;

        /// <summary>
        /// Whether a player build should leave this runner's app out. Default false,
        /// so every runner builds unless it says otherwise.
        /// See the field's tooltip for what excluding one costs.
        /// </summary>
        public bool ExcludeFromBuild => _excludeFromBuild;
        public PanelSettings PanelSettingsAsset => _panelSettings;

        /// <summary>The oj.json name of the root cart this runner runs, or empty for an app under Assets.</summary>
        public string Cart => _cart;

        /// <summary>
        /// Whether this runner runs a root cart rather than the app beside its Panel Settings.
        /// A runner is one kind or the other; with a cart set, the Panel Settings is only settings.
        /// </summary>
        public bool IsCart => !string.IsNullOrWhiteSpace(_cart);
        public TextAsset BundleAsset => _bundleAsset;
        internal IReadOnlyList<TextAsset> Preloads => _preloads;
        public TextAsset SourceMapAsset => _sourceMapAsset;
#if UNITY_EDITOR
        public bool IsEditModePreviewActive => _editModePreviewActive;

        /// <summary>
        /// Fired when edit-mode preview starts successfully. Editor code (e.g., JSRunnerAutoWatch)
        /// subscribes to this to start the esbuild watcher so source changes rebuild the bundle.
        /// </summary>
        public static event Action<JSRunner> EditModePreviewStarted;
#endif

        /// <summary>
        /// Fired after the JS context is rebuilt (fresh context, bundle re-run,
        /// onPlay re-invoked in play mode): a hot reload, the component re-enabled,
        /// or its panel rebuilt. Re-enabling rebuilds in player builds too. C# code
        /// that caches anything JS-side, like raw callback handles from
        /// __registerCallback, should re-acquire it here; delegates from
        /// GetJSFunction re-resolve themselves and don't need this.
        /// </summary>
        public event Action<JSRunner> Reloaded;

        Dictionary<(string, Type), Delegate> _jsFunctionCache;

        /// <summary>
        /// Returns a typed delegate that calls a JS function by name ("showToast",
        /// or a dotted path from globalThis like "game.ui.showToast"). The
        /// delegate always targets this runner's current JS context, resolving
        /// lazily and re-resolving after hot reload, so it stays valid for the
        /// lifetime of the runner. Cached per (name, delegate type). Action
        /// delegates support up to 4 parameters; Func delegates additionally
        /// marshal the JS return value. Invoking the delegate throws if the
        /// runner isn't running or the JS global is missing or not a function.
        /// </summary>
        public TDelegate GetJSFunction<TDelegate>(string globalName) where TDelegate : Delegate {
            if (string.IsNullOrEmpty(globalName))
                throw new ArgumentException("globalName must be a non-empty JS global name", nameof(globalName));

            _jsFunctionCache ??= new Dictionary<(string, Type), Delegate>();
            var key = (globalName, typeof(TDelegate));
            if (_jsFunctionCache.TryGetValue(key, out var cached)) return (TDelegate)cached;

            var del = JsFunctionBinding.CreateDelegate<TDelegate>(() => _bridge?.Context, globalName);
            _jsFunctionCache[key] = del;
            return del;
        }

        /// <summary>
        /// Set PanelSettings at runtime and sync to the runtime UIDocument. Use this instead of assigning the field when changing from script.
        /// </summary>
        public void SetPanelSettings(PanelSettings panelSettings) {
            _panelSettings = panelSettings;
            if (_uiDocument != null) _uiDocument.panelSettings = _panelSettings;
        }

        /// <summary>
        /// Set VisualTreeAsset at runtime and sync to the runtime UIDocument. Use this instead of assigning the field when changing from script.
        /// </summary>
        public void SetVisualTreeAsset(VisualTreeAsset visualTreeAsset) {
            _visualTreeAsset = visualTreeAsset;
            if (_uiDocument != null) _uiDocument.visualTreeAsset = _visualTreeAsset;
        }

        /// <summary>
        /// Set the bundle TextAsset at runtime. Useful for sharing a single bundle across multiple JSRunner instances.
        /// </summary>
        public void SetBundleAsset(TextAsset asset) {
            _bundleAsset = asset;
#if UNITY_EDITOR
            UnityEditor.EditorUtility.SetDirty(this);
#endif
        }

        /// <summary>
        /// Run a JavaScript code string. Initializes the bridge if needed, evaluates the code,
        /// processes pending jobs, and caches lifecycle callbacks (onPlay/onStop).
        /// </summary>
        public void RunScript(string code) {
            if (_bridge == null) {
                if (!EnsureUIDocument()) {
                    Debug.LogError("[JSRunner] Cannot RunScript: UIDocument not ready. Assign PanelSettings first.");
                    return;
                }
                InitializeBridge();
            }
            RunScript(code, "runtime.js");
        }

        /// <summary>
        /// Project root path (Assets folder parent in Editor, dataPath in builds).
        /// </summary>
        public string ProjectRoot {
            get {
#if UNITY_EDITOR
                return Path.GetDirectoryName(Application.dataPath);
#else
                return Application.dataPath;
#endif
            }
        }

#if UNITY_EDITOR
        /// <summary>
        /// Scene folder path: {SceneDirectory}/{SceneName}/
        /// Returns null if scene is not saved.
        /// </summary>
        public string SceneFolder {
            get {
                var scenePath = gameObject.scene.path;
                if (string.IsNullOrEmpty(scenePath)) return null;

                var sceneDir = Path.GetDirectoryName(scenePath);
                var sceneName = Path.GetFileNameWithoutExtension(scenePath);
                return Path.Combine(sceneDir, sceneName);
            }
        }

        /// <summary>
        /// Instance folder path (full filesystem path). Derived from PanelSettings asset path; null when no PanelSettings or when Panel Settings is invalid (so we behave as if not attached).
        /// </summary>
        public string InstanceFolder {
            get {
#if UNITY_EDITOR
                // A cart has no folder under Assets: its files are at the root and its builds in Library.
                if (IsCart) return null;
                if (_panelSettings == null) return null;
                if (!IsPanelSettingsInValidProjectFolder()) return null;
                var assetPath = UnityEditor.AssetDatabase.GetAssetPath(_panelSettings);
                if (string.IsNullOrEmpty(assetPath) || !assetPath.StartsWith("Assets", StringComparison.OrdinalIgnoreCase)) return null;
                var dir = Path.GetDirectoryName(assetPath);
                if (string.IsNullOrEmpty(dir)) return null;
                var normalized = dir.Replace('/', Path.DirectorySeparatorChar);
                return Path.Combine(ProjectRoot, normalized);
#else
                return null;
#endif
            }
        }

#if UNITY_EDITOR
        /// <summary>
        /// Instance folder as Unity asset path (relative, forward slashes) for AssetDatabase APIs. Null when Panel Settings is invalid.
        /// </summary>
        public string InstanceFolderAssetPath {
            get {
                if (IsCart) return null;
                if (_panelSettings == null) return null;
                if (!IsPanelSettingsInValidProjectFolder()) return null;
                var assetPath = UnityEditor.AssetDatabase.GetAssetPath(_panelSettings);
                if (string.IsNullOrEmpty(assetPath)) return null;
                return Path.GetDirectoryName(assetPath);
            }
        }

        /// <summary>
        /// Default instance folder path for new projects. Used when creating folder and assets.
        /// Uses clean counter-based naming: "App", "App_1", "App_2", etc.
        /// When useSceneNameAsRootFolder is true (default), folder is created under {SceneDirectory}/{SceneName}/.
        /// When false, folder is created directly under {SceneDirectory}/ (next to the scene file).
        /// When this runner is a prefab in the Project (not in a scene), returns a folder next to the prefab asset.
        /// </summary>
        string GetDefaultInstanceFolderPath(bool useSceneNameAsRootFolder) {
            var scenePath = gameObject.scene.path;
            if (!string.IsNullOrEmpty(scenePath)) {
                var sceneDir = Path.GetDirectoryName(scenePath);
                if (string.IsNullOrEmpty(sceneDir)) return null;

                var root = useSceneNameAsRootFolder
                    ? Path.Combine(sceneDir, Path.GetFileNameWithoutExtension(scenePath))
                    : sceneDir;

                var parentDir = Path.GetFullPath(Path.Combine(ProjectRoot, root.Replace('/', Path.DirectorySeparatorChar)));
                return FindAvailableFolderPath(parentDir, gameObject.name);
            }

            // Prefab in Project (not in a scene): create project folder next to the prefab asset
            var prefabPath = GetPrefabAssetPath();
            if (string.IsNullOrEmpty(prefabPath) || !prefabPath.StartsWith("Assets", StringComparison.OrdinalIgnoreCase)) return null;

            var prefabDir = Path.GetDirectoryName(prefabPath);
            if (string.IsNullOrEmpty(prefabDir)) return null;

            var prefabName = Path.GetFileNameWithoutExtension(prefabPath);
            var parentDir2 = Path.GetFullPath(Path.Combine(ProjectRoot, prefabDir.Replace('/', Path.DirectorySeparatorChar)));
            return FindAvailableFolderPath(parentDir2, prefabName);
        }

        /// <summary>
        /// Finds the next available folder path using counter-based naming.
        /// Tries "{baseName}", then "{baseName}_1", "{baseName}_2", etc.
        /// </summary>
        static string FindAvailableFolderPath(string parentDir, string baseName) {
            var candidate = Path.Combine(parentDir, baseName);
            if (!Directory.Exists(candidate)) return candidate;

            for (int i = 1; i <= 1000; i++) {
                candidate = Path.Combine(parentDir, $"{baseName}_{i}");
                if (!Directory.Exists(candidate)) return candidate;
            }

            // Fallback for the (impossible) 1000+ case
            return Path.Combine(parentDir, $"{baseName}_{Guid.NewGuid():N}");
        }

        /// <summary>
        /// Returns the asset path of the prefab when this runner is a prefab in the Project (not in a scene). Null otherwise.
        /// </summary>
        string GetPrefabAssetPath() {
            var stage = UnityEditor.SceneManagement.PrefabStageUtility.GetPrefabStage(gameObject);
            if (stage != null && !string.IsNullOrEmpty(stage.assetPath)) return stage.assetPath;
            var path = UnityEditor.AssetDatabase.GetAssetPath(transform.root.gameObject);
            return !string.IsNullOrEmpty(path) && path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) ? path : null;
        }
#endif

        /// <summary>
        /// Working directory path (ignored by Unity due to ~ suffix): {InstanceFolder}/~/
        /// </summary>
        public string WorkingDirFullPath {
            get {
                if (IsCart) return CartFolder?.FullPath;
                var instanceFolder = InstanceFolder;
                if (string.IsNullOrEmpty(instanceFolder)) return null;
                return Path.Combine(instanceFolder, "~");
            }
        }

        /// <summary>
        /// Full path to the bundle file: {InstanceFolder}/app.js.txt
        /// This is the same location as the TextAsset used in builds.
        /// </summary>
        public string EntryFileFullPath {
            get {
                if (IsCart) {
                    var cart = CartFolder;
                    return cart == null ? null : Path.Combine(RootCarts.EditorBuildDir(cart), DefaultBundleFile);
                }
                var instanceFolder = InstanceFolder;
                if (string.IsNullOrEmpty(instanceFolder)) return null;
                return Path.Combine(instanceFolder, DefaultBundleFile);
            }
        }

        /// <summary>
        /// Full path to the source map file: {InstanceFolder}/app.js.map.txt
        /// </summary>
        public string SourceMapFilePath {
            get {
                var entryFile = EntryFileFullPath;
                if (string.IsNullOrEmpty(entryFile)) return null;
                // app.js.txt -> app.js.map.txt
                return entryFile.Replace(".js.txt", ".js.map.txt");
            }
        }

        /// <summary>
        /// Asset path for the bundle TextAsset: {InstanceFolder}/app.js.txt
        /// Same as EntryFileFullPath since esbuild outputs directly here.
        /// </summary>
        public string BundleAssetPath => EntryFileFullPath;

        /// <summary>
        /// Asset path for the source map TextAsset: {InstanceFolder}/app.js.map.txt
        /// </summary>
        public string SourceMapAssetPath => SourceMapFilePath;

        /// <summary>
        /// Asset path for the PanelSettings (Unity relative path for AssetDatabase).
        /// </summary>
        public string PanelSettingsAssetPath {
            get {
#if UNITY_EDITOR
                var folder = InstanceFolderAssetPath;
                if (string.IsNullOrEmpty(folder)) return null;
                return folder + "/PanelSettings.asset";
#else
                return null;
#endif
            }
        }

        /// <summary>
        /// Asset path for the VisualTreeAsset (Unity relative path for AssetDatabase).
        /// </summary>
        public string VisualTreeAssetPath {
            get {
#if UNITY_EDITOR
                var folder = InstanceFolderAssetPath;
                if (string.IsNullOrEmpty(folder)) return null;
                return folder + "/UIDocument.uxml";
#else
                return null;
#endif
            }
        }

        /// <summary>
        /// True when this runner is in a saved scene; false when it is a prefab in the Project (not placed in a scene).
        /// </summary>
        public bool IsSceneSaved => !string.IsNullOrEmpty(gameObject.scene.path);

        /// <summary>
        /// Set the source map TextAsset (called by build processor).
        /// </summary>
        public void SetSourceMapAsset(TextAsset asset) {
            _sourceMapAsset = asset;
            UnityEditor.EditorUtility.SetDirty(this);
        }

        /// <summary>
        /// Clear the generated assets.
        /// </summary>
        public void ClearGeneratedAssets() {
            _bundleAsset = null;
            _sourceMapAsset = null;
            UnityEditor.EditorUtility.SetDirty(this);
        }


        /// <summary>
        /// Ensures project folder and PanelSettings/VisualTreeAsset exist. Creates folder and assets when PanelSettings not set.
        /// PanelSettings is the single marker for the project folder (no separate ProjectConfig).
        /// </summary>
        public void EnsureProjectFolderAndAssets(bool useSceneNameAsRootFolder = true) {
            if (_panelSettings != null) {
                if (IsPanelSettingsInValidProjectFolder()) return;
                // Assigned, but the folder is not a project folder. Say so rather than reporting success:
                // the folder is not repaired here on purpose, because one PanelSettings is often shared
                // with other UIDocuments and scaffolding into its folder would be a surprise.
                Debug.LogWarning($"[JSRunner] Panel Settings is assigned but {GetInvalidProjectFolderReason()}. " +
                    "Nothing was created. Clear the field with Remove Settings, then Initialize Project.", this);
                return;
            }

            var instanceFolder = GetDefaultInstanceFolderPath(useSceneNameAsRootFolder);
            if (string.IsNullOrEmpty(instanceFolder)) return;

            if (!Directory.Exists(instanceFolder)) {
                Directory.CreateDirectory(instanceFolder);
                var workingDir = Path.Combine(instanceFolder, "~");
                Directory.CreateDirectory(workingDir);
                Debug.Log($"[JSRunner] Created working directory: {workingDir}");
            } else {
                var oldWorkingDir = Path.Combine(instanceFolder, $"{gameObject.name}~");
                var newWorkingDir = Path.Combine(instanceFolder, "~");
                if (Directory.Exists(oldWorkingDir) && !string.Equals(oldWorkingDir, newWorkingDir, StringComparison.OrdinalIgnoreCase)) {
                    try {
                        Directory.Move(oldWorkingDir, newWorkingDir);
                        Debug.Log($"[JSRunner] Migrated working directory to ~");
                    } catch (Exception ex) {
                        // Expected failure: the folder is locked or the target exists;
                        // the message says which, and the old name keeps working.
                        Debug.LogWarning($"[JSRunner] Could not rename {gameObject.name}~ to ~: {ex.Message}");
                    }
                } else if (!Directory.Exists(newWorkingDir)) {
                    Directory.CreateDirectory(newWorkingDir);
                }
            }

            var relativeDir = Path.GetRelativePath(ProjectRoot, instanceFolder).Replace(Path.DirectorySeparatorChar, '/');
            var psAssetPath = relativeDir + "/PanelSettings.asset";
            var existingPS = UnityEditor.AssetDatabase.LoadAssetAtPath<PanelSettings>(psAssetPath);
            if (existingPS != null) {
                _panelSettings = existingPS;
                UnityEditor.EditorUtility.SetDirty(this);
                SyncVisualTreeAssetFromPanelSettingsFolder();
                EnsureUIDocumentInEditor();
                return;
            }

            var ps = NewPanelSettings();
            UnityEditor.AssetDatabase.CreateAsset(ps, psAssetPath);
            _panelSettings = ps;

            var uxmlPath = Path.Combine(instanceFolder, "UIDocument.uxml");
            var uxmlContent = @"<ui:UXML xmlns:ui=""UnityEngine.UIElements"">
    </ui:UXML>";
            File.WriteAllText(uxmlPath, uxmlContent);
            var vtaAssetPath = relativeDir + "/UIDocument.uxml";
            UnityEditor.AssetDatabase.ImportAsset(vtaAssetPath);
            _visualTreeAsset = UnityEditor.AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(vtaAssetPath);

            UnityEditor.EditorUtility.SetDirty(this);
            UnityEditor.AssetDatabase.SaveAssets();
            EnsureUIDocumentInEditor();
            Debug.Log($"[JSRunner] Created project folder and PanelSettings: {psAssetPath}");
        }

        /// <summary>The Panel Settings a new runner gets: scaled with the screen from 1920x1080, with the default theme.</summary>
        PanelSettings NewPanelSettings() {
            var ps = ScriptableObject.CreateInstance<PanelSettings>();
            ps.scaleMode = PanelScaleMode.ScaleWithScreenSize;
            ps.referenceResolution = new Vector2Int(1920, 1080);
            ps.screenMatchMode = PanelScreenMatchMode.MatchWidthOrHeight;
            ps.match = 0.5f;
            if (_defaultThemeStylesheet != null) ps.themeStyleSheet = _defaultThemeStylesheet;
            return ps;
        }

        /// <summary>
        /// Gives a cart runner a Panel Settings at Assets/{folder}/PanelSettings.asset, the cart's
        /// folder name, where `ojplay add` writes one; an asset already there is assigned rather
        /// than replaced. Returns it, or null when this runner runs no cart that resolves.
        /// </summary>
        public PanelSettings CreateCartPanelSettings() {
            var cart = CartFolder;
            if (cart == null) return null;
            var folder = "Assets/" + cart.Folder;
            var psAssetPath = folder + "/PanelSettings.asset";
            var ps = UnityEditor.AssetDatabase.LoadAssetAtPath<PanelSettings>(psAssetPath);
            if (ps == null) {
                Directory.CreateDirectory(Path.Combine(ProjectRoot, folder));
                ps = NewPanelSettings();
                UnityEditor.AssetDatabase.CreateAsset(ps, psAssetPath);
                UnityEditor.AssetDatabase.SaveAssets();
                Debug.Log($"[JSRunner] Created {psAssetPath} for the cart {cart.Name}.");
            }
            UnityEditor.Undo.RecordObject(this, "Create Panel Settings");
            _panelSettings = ps;
            UnityEditor.EditorUtility.SetDirty(this);
            EnsureUIDocumentInEditor();
            SchedulePreviewAutoStart();
            return ps;
        }

        /// <summary>
        /// Creates a default VisualTreeAsset (UXML) in the instance folder.
        /// Called automatically on first Play mode if no VisualTreeAsset is assigned.
        /// </summary>
        public void CreateDefaultVisualTreeAsset() {
            var instanceFolder = InstanceFolder;
            if (string.IsNullOrEmpty(instanceFolder)) return;

            // Ensure instance folder exists
            if (!Directory.Exists(instanceFolder)) {
                Directory.CreateDirectory(instanceFolder);
            }

            // Create minimal UXML content
            var uxmlContent = @"<ui:UXML xmlns:ui=""UnityEngine.UIElements"">
    </ui:UXML>";

            // Write UXML file (full path for filesystem)
            var uxmlFullPath = Path.Combine(instanceFolder, "UIDocument.uxml");
            File.WriteAllText(uxmlFullPath, uxmlContent);

            var assetPath = VisualTreeAssetPath;
            UnityEditor.AssetDatabase.ImportAsset(assetPath);

            // Load and assign the VisualTreeAsset
            _visualTreeAsset = UnityEditor.AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(assetPath);
            UnityEditor.EditorUtility.SetDirty(this);

            Debug.Log($"[JSRunner] Created VisualTreeAsset: {assetPath}");
        }

        /// <summary>
        /// Ensures the project is set up: the working directory exists, its default files have
        /// been written once (<see cref="ScaffoldDefaultFiles"/>), and packs are extracted.
        /// Called before entering Play mode. Returns true if it created anything.
        ///
        /// A default file is written once and never again, so one the user deletes stays
        /// deleted; Restore in the inspector brings it back on purpose.
        /// </summary>
        public bool EnsureProjectSetup() {
            var workingDir = WorkingDirFullPath;
            var instanceFolder = InstanceFolder;

            if (string.IsNullOrEmpty(workingDir) || string.IsNullOrEmpty(instanceFolder)) return false;

            bool didScaffold = false;

            // Ensure instance folder exists
            if (!Directory.Exists(instanceFolder)) {
                Directory.CreateDirectory(instanceFolder);
            }

            // Ensure working directory exists
            if (!Directory.Exists(workingDir)) {
                Directory.CreateDirectory(workingDir);
                Debug.Log($"[JSRunner] Created working directory: {workingDir}");
                didScaffold = true;
            }

            if (ScaffoldDefaultFiles()) didScaffold = true;

            // Extract packs (skip existing, generates .d.ts)
            if (_packs != null && _packs.Count > 0) {
                var created = PackUtils.ExtractPacks(workingDir, PackFolder, _packs, overwriteExisting: false, "[JSRunner]");
                if (created.Count > 0) didScaffold = true;
            }

            return didScaffold;
        }

        /// <summary>
        /// Whether the bundle file exists (app.js.txt).
        /// </summary>
        public bool HasBundle => File.Exists(EntryFileFullPath);

        /// <summary>
        /// Whether node_modules exists in the working directory.
        /// </summary>
        public bool HasNodeModules {
            get {
                var workingDir = WorkingDirFullPath;
                if (string.IsNullOrEmpty(workingDir)) return false;
                return Directory.Exists(Path.Combine(workingDir, "node_modules"));
            }
        }

        /// <summary>
        /// Whether package.json exists in the working directory.
        /// </summary>
        public bool HasPackageJson {
            get {
                var workingDir = WorkingDirFullPath;
                if (string.IsNullOrEmpty(workingDir)) return false;
                return File.Exists(Path.Combine(workingDir, "package.json"));
            }
        }

        /// <summary>
        /// True when PanelSettings is assigned and its folder is a valid project folder:
        /// the folder contains a "~" subfolder or an "app.js" / "app.js.txt" file.
        /// When false, we behave as if Panel Settings is not attached (no paths, no file creation).
        /// </summary>
        public bool IsPanelSettingsInValidProjectFolder() {
            if (_panelSettings == null) return false;
            var assetPath = UnityEditor.AssetDatabase.GetAssetPath(_panelSettings);
            if (string.IsNullOrEmpty(assetPath) || !assetPath.StartsWith("Assets", StringComparison.OrdinalIgnoreCase)) return false;
            var dir = Path.GetDirectoryName(assetPath);
            if (string.IsNullOrEmpty(dir)) return false;
            var normalized = dir.Replace('/', Path.DirectorySeparatorChar);
            var instanceFolder = Path.Combine(ProjectRoot, normalized);
            if (string.IsNullOrEmpty(instanceFolder) || !Directory.Exists(instanceFolder)) return false;
            var tildeDir = Path.Combine(instanceFolder, "~");
            var appJs = Path.Combine(instanceFolder, "app.js");
            var appJsTxt = Path.Combine(instanceFolder, "app.js.txt");
            return Directory.Exists(tildeDir) || File.Exists(appJs) || File.Exists(appJsTxt);
        }

        /// <summary>
        /// Says why the assigned PanelSettings is not in a valid project folder, phrased for a log line
        /// or an inspector message. Null when nothing is assigned or when the folder is already valid.
        /// </summary>
        public string GetInvalidProjectFolderReason() {
            if (_panelSettings == null || IsPanelSettingsInValidProjectFolder()) return null;
            var assetPath = UnityEditor.AssetDatabase.GetAssetPath(_panelSettings);
            if (string.IsNullOrEmpty(assetPath))
                return $"'{_panelSettings.name}' has not been saved as an asset";
            if (!assetPath.StartsWith("Assets", StringComparison.OrdinalIgnoreCase))
                return $"'{assetPath}' is outside the Assets folder";
            var dir = Path.GetDirectoryName(assetPath);
            if (string.IsNullOrEmpty(dir)) return $"'{assetPath}' has no containing folder";
            return $"its folder '{dir.Replace('\\', '/')}' holds no ~ working directory and no app.js.txt";
        }

        // Root carts

        /// <summary>The root cart this runner's name resolves to, or null: no cart set, none by that name, or two.</summary>
        public RootCarts.Cart CartFolder => IsCart ? RootCarts.Resolve(_cart).Cart : null;

        /// <summary>The cart name looked up in the current scan. Only meaningful when <see cref="IsCart"/>.</summary>
        public RootCarts.Resolution ResolveCart() => RootCarts.Resolve(_cart ?? "");

        /// <summary>
        /// Whether this runner has what it needs to run: an app under Assets in a valid project
        /// folder, or a Panel Settings and a cart name that resolves to exactly one cart.
        /// </summary>
        bool CanRun => IsCart
            ? _panelSettings != null && CartFolder != null
            : _panelSettings != null && IsPanelSettingsInValidProjectFolder();

        /// <summary>
        /// Whether the UIDocument should carry this runner's Panel Settings. For a cart any
        /// assigned Panel Settings does, since its folder means nothing there.
        /// </summary>
        bool UsesPanelSettings => IsCart
            ? _panelSettings != null
            : _panelSettings != null && IsPanelSettingsInValidProjectFolder();

        /// <summary>
        /// Links this runner to the root cart with this oj.json name, or back to the app beside
        /// its Panel Settings with null or empty. Recorded for undo.
        /// </summary>
        public void SetCart(string name) {
            UnityEditor.Undo.RecordObject(this, "Set Cart");
            _cart = string.IsNullOrWhiteSpace(name) ? "" : name.Trim();
            UnityEditor.EditorUtility.SetDirty(this);
            RestartEditModePreview();
        }

        /// <summary>
        /// Stops the edit-mode preview and starts it again from what the runner names now. For
        /// editor tooling that changed the runner some way other than SetCart, such as a prefab
        /// whose runner was linked to a cart and whose instances follow it.
        /// </summary>
        public void RestartEditModePreview() {
            if (Application.isPlaying) return;
            StopEditModePreview();
            SchedulePreviewAutoStart();
        }

        /// <summary>
        /// Starts the edit-mode preview if it is not running and the runner is ready. For editor
        /// tooling that has just produced the bundle, such as a cart's first build, which can
        /// land after the preview's own retry window has closed.
        /// </summary>
        public void StartEditModePreviewIfReady() {
            if (!Application.isPlaying && !_editModePreviewActive) TryStartEditModePreview();
        }
#endif

        // Type Generation properties
        public IReadOnlyList<string> TypingAssemblies => _typingAssemblies;
        public bool AutoGenerateTypings => _autoGenerateTypings;
        public string TypingsOutputPath => _typingsOutputPath;
#if UNITY_EDITOR
        public string TypingsFullPath => !IsCart && WorkingDirFullPath != null ? Path.Combine(WorkingDirFullPath, _typingsOutputPath) : null;
#endif

        /// <summary>The Globals list: each object is injected as globalThis[key].</summary>
        public IReadOnlyList<GlobalEntry> Globals => _globals;

        // Pack API
        public IReadOnlyList<Pack> Packs => _packs;

        /// <summary>
        /// The folder below the working directory this runner extracts its packs to:
        /// <see cref="PackUtils.Folder"/>, or <see cref="PackUtils.LegacyFolder"/> for a runner made
        /// before packs were renamed from cartridges.
        /// </summary>
        public string PackFolder => _legacyPackFolder ? PackUtils.LegacyFolder : PackUtils.Folder;

        [Obsolete("Cartridges is now Packs.")]
        public IReadOnlyList<Pack> Cartridges => _packs;

#if UNITY_EDITOR
        public string GetPackPath(Pack pack) {
            return PackUtils.GetPackPath(WorkingDirFullPath, PackFolder, pack);
        }

        [Obsolete("GetCartridgePath is now GetPackPath.")]
        public string GetCartridgePath(UICartridge cartridge) => GetPackPath(cartridge as Pack);
#endif

        /// <summary>
        /// Gets or adds UIDocument at runtime and assigns PanelSettings/VisualTreeAsset. No UIDocument in editor.
        /// </summary>
        bool EnsureUIDocument() {
            if (_uiDocument == null) {
                _uiDocument = GetComponent<UIDocument>();
                if (_uiDocument == null) {
                    _uiDocument = gameObject.AddComponent<UIDocument>();
                }
            }
#if UNITY_EDITOR
            bool valid = UsesPanelSettings;
            if (!valid) return false;
            if (_uiDocument.panelSettings != _panelSettings)
                _uiDocument.panelSettings = _panelSettings;
            if (_visualTreeAsset != null && _uiDocument.visualTreeAsset != _visualTreeAsset)
                _uiDocument.visualTreeAsset = _visualTreeAsset;
#else
            if (_panelSettings != null && _uiDocument.panelSettings != _panelSettings)
                _uiDocument.panelSettings = _panelSettings;
            if (_visualTreeAsset != null && _uiDocument.visualTreeAsset != _visualTreeAsset)
                _uiDocument.visualTreeAsset = _visualTreeAsset;
#endif
            return _uiDocument != null && _uiDocument.rootVisualElement != null;
        }

        void Start() {
            if (!Application.isPlaying) return; // [ExecuteAlways] guard
            if (_dontDestroyOnLoad) DontDestroyOnLoad(gameObject);
            try { TryInitializePlayMode(); }
            catch (Exception ex) { OneJSLog.Exception("[JSRunner] Start() exception", ex, this, TranslateErrorMessage); }
        }

        void OnEnable() {
#if UNITY_EDITOR
            if (!_instances.Contains(this))
                _instances.Add(this);
            // Subscribe in both edit and play mode so we catch all transitions.
            // Critical for "Enter Play Mode Settings" with domain reload disabled:
            // without this, we miss ExitingEditMode/EnteredPlayMode events.
            UnityEditor.EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            UnityEditor.EditorApplication.playModeStateChanged += OnPlayModeStateChanged;

            if (!Application.isPlaying) {
                // Deferred with retries: the UIDocument panel may not have settled yet
                // after a domain reload, and EditorApplication.delayCall can starve
                // indefinitely in an unfocused editor (it only drains with GUI activity).
                SchedulePreviewAutoStart();
                return;
            }
#endif
            if (!_initialized) {
                // First enable: Start() or EnteredPlayMode handler will initialize
                return;
            }

            // Re-enable: reload to reconnect to new rootVisualElement
            ReloadOnEnable();
        }

        void OnDisable() {
#if UNITY_EDITOR
            _instances.Remove(this);
            UnityEditor.EditorApplication.update -= PreviewAutoStartTick;
            if (!Application.isPlaying) {
                StopEditModePreview();
                return;
            }
            // Don't unsubscribe playModeStateChanged: it must persist across play
            // mode transitions for the no-domain-reload case. OnDestroy handles final cleanup.
            StopWatchingBundle();
#endif
        }

        /// <summary>
        /// Rebuilds a running app on the current root: re-enabling the
        /// component, a rebuilt panel. The bundle comes from disk in the Editor
        /// and from the embedded asset in a player.
        /// </summary>
        void ReloadOnEnable() {
            // rootVisualElement may be transiently null (panel rebuilding).
            // If so, bail out: the deferred init retry in TickIfReady will pick it up.
            if (_uiDocument == null || _uiDocument.rootVisualElement == null) {
                Host.Stop(afterOnStop: CleanUpAfterApp);
                ResetPlayModeState();
                return;
            }

            try {
#if UNITY_EDITOR
                var entryFile = EntryFileFullPath;
                if (!File.Exists(entryFile)) {
                    Host.Stop(afterOnStop: CleanUpAfterApp);
                    return;
                }
                RecreateContext(ReadBundleForEditor(entryFile), Path.GetFileName(entryFile));
#else
                if (_bundleAsset == null) {
                    Host.Stop(afterOnStop: CleanUpAfterApp);
                    return;
                }
                RecreateContext(_bundleAsset.text, "app.js");
#endif
            } catch (Exception ex) {
                OneJSLog.Exception("[JSRunner] ReloadOnEnable failed", ex, this, TranslateErrorMessage);
                _host?.Dispose();
                ResetPlayModeState();
            }
        }

        /// <summary>
        /// Every rebuild of a running app comes through here (hot reload,
        /// re-enabling the component, a rebuilt panel): onStop, the janitor,
        /// a fresh context with its globals, the bundle, onPlay, then Reloaded.
        /// </summary>
        void RecreateContext(string code, string filename, bool keepState = false) {
            _initialFocusDone = false; // re-grab keyboard focus after the rebuild
            Host.Recreate(_uiDocument.rootVisualElement, BridgeWorkingDir, code, filename,
                afterOnStop: CleanUpAfterApp, configure: ConfigureBridge, keepState: keepState);
            _reloadCount++;
            try {
                Reloaded?.Invoke(this);
            } catch (Exception ex) {
                OneJSLog.Exception("[JSRunner] Reloaded event handler threw", ex, this);
            }
        }

        /// <summary>
        /// What an app leaves behind once its onStop has run: the GameObjects
        /// it made (when the Janitor is on), and its UI and stylesheets.
        /// </summary>
        void CleanUpAfterApp() {
            if (_enableJanitor && _janitor != null) _janitor.Clean();
            if (_uiDocument != null && _uiDocument.rootVisualElement != null) {
                _uiDocument.rootVisualElement.Clear();
                _uiDocument.rootVisualElement.styleSheets.Clear();
            }
        }

        void Initialize() {
            EnsureEventSystem();
#if UNITY_EDITOR
            InitializeEditor();
#else
            InitializeBuild();
#endif
        }

        /// <summary>
        /// Ensures a UI Toolkit-compatible EventSystem exists at runtime so the panel
        /// emits navigation events (NavigationMove/Submit/Cancel) for gamepad/keyboard
        /// focus movement. Without an EventSystem + input module, runtime panels still
        /// receive pointer input but never navigation input.
        ///
        /// No-op in edit mode (edit-mode preview is pointer-only), when an EventSystem
        /// already exists, or when the project supplies its own. Created before the
        /// Janitor spawns so live reload does not destroy it.
        /// </summary>
        void EnsureEventSystem() {
            if (!Application.isPlaying) return;
            if (EventSystem.current != null || FindAnyObjectByType<EventSystem>() != null) return;

#if !ENABLE_LEGACY_INPUT_MANAGER
            if (AddInputSystemModule == null) {
                Debug.LogWarning("[JSRunner] Keyboard and gamepad navigation are unavailable: Player Settings " +
                    "select the Input System, but the com.unity.inputsystem package is not installed. " +
                    "Install it from the Package Manager.");
                return;
            }
#endif
            var go = new GameObject("EventSystem (OneJS)");
            go.AddComponent<EventSystem>();
            if (AddInputSystemModule != null) AddInputSystemModule(go);
            else go.AddComponent<StandaloneInputModule>();
            Debug.Log("[JSRunner] Created EventSystem for UI Toolkit navigation (gamepad/keyboard focus).");
        }

        /// <summary>
        /// Adds an InputSystemUIInputModule to the EventSystem above. Set by the
        /// OneJS.Runtime.InputSystem assembly, which compiles only where the Input System
        /// package is installed and active, so this assembly never references the package.
        /// Null everywhere else, where the legacy StandaloneInputModule is used instead.
        /// </summary>
        internal static Action<GameObject> AddInputSystemModule;

        /// <summary>
        /// One-shot (runs each tick until it succeeds): once the app has rendered a
        /// focusable control, give the panel initial keyboard focus and route navigation
        /// to it, so arrow keys/D-pad work without clicking the panel first.
        ///
        /// Gated by <c>_grabFocusOnStart</c>; only claims the EventSystem selection when
        /// nothing is selected yet, so multi-panel / hybrid world-UI projects that manage
        /// their own selection are unaffected.
        /// </summary>
        void TryInitialFocus() {
            if (!_grabFocusOnStart || _initialFocusDone) return;
            var root = _uiDocument?.rootVisualElement;
            if (root == null) return;

            // Wait until the app has produced a real focus target. Per #108, only native
            // UI Toolkit controls are nav targets, so this resolves to a Button/Toggle/etc.
            var target = root.Query<VisualElement>().Where(e => e.canGrabFocus).First();
            if (target == null) return; // not rendered yet; retry next tick

            target.Focus();

            // Route navigation to this panel, but only if nothing else owns the selection.
            var es = EventSystem.current;
            if (es != null && es.currentSelectedGameObject == null) {
                var handler = FindPanelEventHandler(root.panel);
                if (handler != null) es.SetSelectedGameObject(handler.gameObject);
            }

            _initialFocusDone = true;
        }

        static PanelEventHandler FindPanelEventHandler(IPanel panel) {
            if (panel == null) return null;
            var handlers = FindCompat.FindObjectsByType<PanelEventHandler>();
            foreach (var h in handlers) {
                if (h.panel == panel) return h;
            }
            return null;
        }

#if UNITY_EDITOR
        /// <summary>
        /// Raised in the editor with the bundle's path just before it is read
        /// from disk and run, on first load and on every reload.
        ///
        /// For editor tooling that has to catch up with what the build wrote
        /// beside the bundle before the app sees it. The shader language uses
        /// it: the build writes app.sl.json there, Unity has not imported it
        /// when a watcher rebuild triggers a reload, and a program whose shader
        /// was not generated first would draw nothing on the frames until then.
        /// </summary>
        public static event Action<string> EditorLoadingBundle;

        string ReadBundleForEditor(string entryFile) {
            try {
                EditorLoadingBundle?.Invoke(entryFile);
            } catch (Exception ex) {
                OneJSLog.Exception("[JSRunner] An EditorLoadingBundle handler threw", ex, this);
            }
            return File.ReadAllText(entryFile);
        }

        void InitializeEditor() {
            // A cart is found by name, not from the scene's folder, so it needs no saved scene.
            if (IsCart) {
                InitializeCartEditor();
                return;
            }

            if (!IsSceneSaved) {
                Debug.LogError("[JSRunner] Scene must be saved before JSRunner can initialize. Save the scene and enter Play mode again.");
                return;
            }

            // Only run when project was initialized (PanelSettings marks the folder)
            if (_panelSettings == null) {
                return;
            }

            // When Panel Settings is not valid (folder has no ~ or app.js), do nothing in Play mode
            if (!IsPanelSettingsInValidProjectFolder()) {
                return;
            }

            // Sync VisualTreeAsset from PanelSettings folder if not already set
            if (_visualTreeAsset == null) {
                var vtaPath = VisualTreeAssetPath;
                if (!string.IsNullOrEmpty(vtaPath)) {
                    var existingVTA = UnityEditor.AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(vtaPath);
                    if (existingVTA != null) {
                        _visualTreeAsset = existingVTA;
                        UnityEditor.EditorUtility.SetDirty(this);
                    } else {
                        CreateDefaultVisualTreeAsset();
                    }
                }
            }

            // UIDocument is added at runtime and assigned from _panelSettings/_visualTreeAsset
            EnsureUIDocument();

            var workingDir = WorkingDirFullPath;
            var entryFile = EntryFileFullPath;

            if (string.IsNullOrEmpty(workingDir) || string.IsNullOrEmpty(entryFile)) {
                Debug.LogError("[JSRunner] Invalid paths. Ensure scene is saved.");
                return;
            }

            // Ensure working directory exists
            if (!Directory.Exists(workingDir)) {
                Directory.CreateDirectory(workingDir);
                Debug.Log($"[JSRunner] Created working directory: {workingDir}");
            }

            // Skip scaffolding/npm when already initialized (e.g. via Initialize button); just load and run
            bool alreadyInitialized = HasPackageJson && HasNodeModules && File.Exists(entryFile);
            if (!alreadyInitialized) {
                ScaffoldDefaultFiles();
                ExtractPacks();
                EnsureEntryFile();
                UnityEditor.AssetDatabase.Refresh();
            }

            // Initialize bridge and run script
            InitializeBridge();

            // Spawn Janitor if enabled (only on first initialization)
            if (_enableJanitor && _janitor == null) {
                var janitorGO = new GameObject("Janitor");
                _janitor = janitorGO.AddComponent<Janitor>();
            }

            var code = ReadBundleForEditor(entryFile);
            RunScript(code, Path.GetFileName(entryFile));
            if (Application.isPlaying) InvokeOnPlay();

            // Initialize file watching
            if (_liveReload) {
                _lastModifiedTime = File.GetLastWriteTime(entryFile);
                _lastContentHash = ComputeFileHash(entryFile);
                WatchBundle(entryFile);
            }
        }

        /// <summary>
        /// Play mode for a cart runner. Nothing is written into the cart or beside the Panel
        /// Settings: the bundle is the editor build in Library, which the cart's own ojplay
        /// writes. When that build is not there yet the bridge starts empty, and the build that
        /// Play starts (CartRunners in the editor assembly) reloads the runner when it lands.
        /// </summary>
        void InitializeCartEditor() {
            EnsureUIDocument();
            var entryFile = EntryFileFullPath;
            if (string.IsNullOrEmpty(entryFile)) return;

            InitializeBridge();

            if (_enableJanitor && _janitor == null) {
                var janitorGO = new GameObject("Janitor");
                _janitor = janitorGO.AddComponent<Janitor>();
            }

            if (!File.Exists(entryFile)) {
                Debug.Log($"[JSRunner] {name}: {_cart} has not been built yet, so it runs once its build lands.", this);
                return;
            }

            RunScript(ReadBundleForEditor(entryFile), Path.GetFileName(entryFile));
            if (Application.isPlaying) InvokeOnPlay();

            if (_liveReload) {
                _lastModifiedTime = File.GetLastWriteTime(entryFile);
                _lastContentHash = ComputeFileHash(entryFile);
                WatchBundle(entryFile);
            }
        }

        /// <summary>
        /// Writes each default file once. The working directory's <see cref="ScaffoldRecord"/>
        /// lists every default path it has been given, and a recorded path is never written
        /// again, so a file the user deletes stays deleted. Existing files are never overwritten.
        ///
        /// Without a record, the app is new when it has no package.json, and gets every default
        /// file. Otherwise it predates the record, which is seeded with every default path that
        /// is on disk or in this runner's list, so nothing the user deleted comes back. Then any
        /// default path the record still lacks, one a newer OneJS added or this runner never
        /// listed, is written once if nothing is there. With a record, a deleted package.json
        /// does not make the app new again.
        ///
        /// Returns true if it wrote a file.
        /// </summary>
        bool ScaffoldDefaultFiles() {
            // Nothing is written into a cart: its files are the cart's, and its tooling is ojplay's.
            if (IsCart) return false;
            var workingDir = WorkingDirFullPath;
            if (string.IsNullOrEmpty(workingDir)) return false;

            var defaults = DefaultFilesToGive();
            var record = RecordFor(workingDir, defaults, out var isNew);

            bool wrote = false;
            // CLAUDE.md last, so it sees an AGENTS.md written in this same pass.
            foreach (var entry in defaults.OrderBy(e => IsClaudeMd(e.path))) {
                if (record.Has(entry.path)) continue;
                var fullPath = Path.Combine(workingDir, entry.path);
                if (File.Exists(fullPath)) {
                    // Something is there already. Recorded, so it is never replaced or recreated.
                    record.Add(entry.path, HashIfTemplate(fullPath, entry));
                    continue;
                }
                // CLAUDE.md is the line `@AGENTS.md`, which imports nothing without an AGENTS.md.
                // Left unrecorded, so it is written once AGENTS.md is back.
                if (IsClaudeMd(entry.path) && !File.Exists(Path.Combine(workingDir, "AGENTS.md"))) continue;
                var dir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                var text = entry.content.text;
                File.WriteAllText(fullPath, text);
                record.Add(entry.path, ScaffoldRecord.Hash(text));
                wrote = true;
                Debug.Log(isNew
                    ? $"[JSRunner] Created default file: {entry.path}"
                    : $"[JSRunner] Created {entry.path}, a default file this project did not have yet. It is written once: delete it and it stays deleted.");
            }

            if (record.Changed) {
                if (!Directory.Exists(workingDir)) Directory.CreateDirectory(workingDir);
                record.Write(workingDir);
            }
            return wrote;
        }

        /// <summary>
        /// The working directory's record, or the one it starts with when it has none: empty
        /// for a new app (`isNew`, no package.json), and for an app from before the record,
        /// every default path on disk or in this runner's list, so nothing the user deleted
        /// comes back.
        ///
        /// A path recorded without a hash is given one when its file is the template's
        /// content, which is then known to be what it started as. That is what lets the
        /// Status column tell a template that moved on from a file the user changed, for
        /// the files an app had before OneJS kept hashes.
        /// </summary>
        ScaffoldRecord RecordFor(string workingDir, List<DefaultFileEntry> defaults, out bool isNew) {
            isNew = false;
            var record = ScaffoldRecord.Read(workingDir);
            if (record == null) {
                record = new ScaffoldRecord();
                isNew = !File.Exists(Path.Combine(workingDir, "package.json"));
                if (isNew) return record;
                foreach (var entry in defaults) {
                    var fullPath = Path.Combine(workingDir, entry.path);
                    if (File.Exists(fullPath)) record.Add(entry.path, HashIfTemplate(fullPath, entry));
                    else if (ListsDefaultFile(entry.path)) record.Add(entry.path, null);
                }
                return record;
            }
            foreach (var entry in defaults) {
                if (!record.Has(entry.path) || record.HashOf(entry.path) != null) continue;
                var hash = HashIfTemplate(Path.Combine(workingDir, entry.path), entry);
                if (hash != null) record.Set(entry.path, hash);
            }
            return record;
        }

        static bool IsClaudeMd(string path) => path.Replace('\\', '/') == "CLAUDE.md";

        /// <summary>The template's hash when the file at `fullPath` is the template's content, line endings aside; otherwise null.</summary>
        static string HashIfTemplate(string fullPath, DefaultFileEntry entry) {
            if (!File.Exists(fullPath)) return null;
            var template = ScaffoldRecord.Hash(entry.content.text);
            return ScaffoldRecord.Hash(File.ReadAllText(fullPath)) == template ? template : null;
        }

        /// <summary>
        /// The default files this runner gives a working directory: its own list, then every
        /// OneJS template its list does not cover. The list decides a path's content where it
        /// has one (the Premade demo ships its own index.tsx that way); the templates are what
        /// a newer OneJS adds, since a serialized list never grows by itself.
        /// </summary>
        List<DefaultFileEntry> DefaultFilesToGive() {
            var result = new List<DefaultFileEntry>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            void Take(DefaultFileEntry entry) {
                if (entry == null || string.IsNullOrEmpty(entry.path) || entry.content == null) return;
                if (seen.Add(entry.path.Replace('\\', '/'))) result.Add(entry);
            }
            if (_defaultFiles != null) foreach (var entry in _defaultFiles) Take(entry);
            foreach (var entry in PackageDefaultFiles()) Take(entry);
            return result;
        }

        /// <summary>
        /// Names the default files missing from the working directory and says how to get one
        /// back, or returns null when none is missing. For a build that failed or could not
        /// start: default files are written once, so a deleted one never reappears by itself.
        /// </summary>
        public string DescribeMissingDefaultFiles() {
            if (IsCart) return null;
            var workingDir = WorkingDirFullPath;
            if (string.IsNullOrEmpty(workingDir)) return null;
            var missing = DefaultFilesToGive()
                .Select(e => e.path)
                .Where(p => !File.Exists(Path.Combine(workingDir, p)))
                .ToList();
            if (missing.Count == 0) return null;
            return $"[JSRunner] {name}: {string.Join(", ", missing)} {(missing.Count == 1 ? "is" : "are")} missing from {workingDir}. " +
                   "Default files are written once, so a deleted one stays deleted. If the build needs it, " +
                   "Restore it in JSRunner's Build tab, under Scaffolding.";
        }

        /// <summary>
        /// Ensure entry file exists. Creates a minimal fallback if missing.
        /// </summary>
        void EnsureEntryFile() {
            if (File.Exists(EntryFileFullPath)) return;

            // Ensure directory exists
            var entryDir = Path.GetDirectoryName(EntryFileFullPath);
            if (!string.IsNullOrEmpty(entryDir) && !Directory.Exists(entryDir)) {
                Directory.CreateDirectory(entryDir);
            }

            // Create minimal bundle file
            File.WriteAllText(EntryFileFullPath, DefaultEntryContent);
            Debug.Log($"[JSRunner] Created default bundle file: {DefaultBundleFile}");
        }

        /// <summary>
        /// Extract pack files to WorkingDir/{PackFolder}/{slug}/.
        /// Only extracts if the pack folder doesn't already exist.
        /// </summary>
        void ExtractPacks() {
            PackUtils.ExtractPacks(WorkingDirFullPath, PackFolder, _packs, overwriteExisting: false, "[JSRunner]");
        }
#endif // UNITY_EDITOR

        void InitializeBridge() {
            Host.Create(_uiDocument.rootVisualElement, BridgeWorkingDir, ConfigureBridge);
        }

#if UNITY_EDITOR
        string BridgeWorkingDir => WorkingDirFullPath;
#else
        // In builds, use persistent data path (bundle is self-contained)
        string BridgeWorkingDir => Application.persistentDataPath;
#endif

        /// <summary>This runner's own globals, after the ones every app gets.</summary>
        void ConfigureBridge(QuickJSUIBridge bridge) {
            ApplyStylesheets();
            RegisterUIDebugUtilities();
            InjectGlobals();
            RunPreloads();
        }

        /// <summary>
        /// Apply configured USS stylesheets to the root element.
        /// </summary>
        void ApplyStylesheets() {
            RunnerUtils.ApplyStylesheets(_uiDocument.rootVisualElement, _stylesheets);
        }

        /// <summary>
        /// Register UI debugging utilities as global JavaScript functions.
        /// Provides __dumpUI(), __findByClass(), __findByType() for debugging USS selectors.
        /// </summary>
        void RegisterUIDebugUtilities() {
            _bridge.Eval(@"
                globalThis.__dumpUI = function(element, maxDepth, includeStyles) {
                    element = element || __root;
                    maxDepth = maxDepth || 10;
                    includeStyles = includeStyles || false;
                    return CS.OneJS.Utils.UIDebugger.DumpTree(element, maxDepth, includeStyles);
                };
                globalThis.__findByClass = function(className, element) {
                    element = element || __root;
                    return CS.OneJS.Utils.UIDebugger.FindByClass(element, className);
                };
                globalThis.__findByType = function(typeName, element) {
                    element = element || __root;
                    return CS.OneJS.Utils.UIDebugger.FindByType(element, typeName);
                };
            ");
        }

        /// <summary>
        /// Inject custom Unity objects as JavaScript globals.
        /// </summary>
        void InjectGlobals() {
            // Inject user-defined globals
            if (_globals != null && _globals.Count > 0) {
                foreach (var entry in _globals) {
                    if (string.IsNullOrEmpty(entry.key) || entry.value == null) continue;

                    var handle = QuickJSNative.RegisterObject(entry.value);
                    var typeName = entry.value.GetType().FullName;
                    _bridge.Eval($"globalThis['{RunnerUtils.EscapeJsString(entry.key)}'] = __csHelpers.wrapObject('{typeName}', {handle})");
                }
            }

            // Inject pack objects. Packs are not offered to a cart.
            if (!IsCart) PackUtils.InjectPackGlobals(_bridge, _packs);
        }

        /// <summary>
        /// Execute preload scripts before the main entry file.
        /// </summary>
        void RunPreloads() {
            if (_preloads == null || _preloads.Count == 0) return;

            foreach (var preload in _preloads) {
                if (preload == null) continue;

                try {
                    _bridge.Eval(preload.text, preload.name);
                    _bridge.Context.ExecutePendingJobs();
                } catch (Exception ex) {
                    OneJSLog.Exception($"[JSRunner] Preload '{preload.name}' failed", ex, this, TranslateErrorMessage);
                }
            }
        }

        /// <summary>
        /// Compute MD5 hash of a file for change detection.
        /// Uses streaming to avoid loading entire file into memory.
        /// </summary>
        static string ComputeFileHash(string filePath) {
            using var md5 = System.Security.Cryptography.MD5.Create();
            // Use FileShare.ReadWrite so we can read even when another process (esbuild, Unity
            // asset importer) has the file open for writing. File.OpenRead uses FileShare.Read
            // which fails on Windows when a write handle is held by another process.
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var hash = md5.ComputeHash(stream);
            return BitConverter.ToString(hash);
        }

        void RunScript(string code, string filename) {
            Host.Run(code, filename);
        }

        void InvokeOnPlay() => _host?.InvokeOnPlay();

        void InvokeOnStop() => _host?.InvokeOnStop();

        /// <summary>
        /// Force a reload of the JavaScript context.
        /// Disposes the current context, clears UI, and recreates everything.
        /// Only works in Editor.
        /// </summary>
        public void ForceReload() {
#if UNITY_EDITOR
            Reload();
#else
            Debug.LogWarning("[JSRunner] Live reload is only supported in the Editor");
#endif
        }

#if UNITY_EDITOR
        bool _warnedNoPanelSettings;
        string _warnedCart;

        /// <summary>
        /// Whether a cart runner can start in Play mode: a name that resolves to one cart, and a
        /// Panel Settings. Says what is wrong once, in the inspector's own words and in its
        /// order, the cart before the Panel Settings, rather than every frame of the retry.
        /// </summary>
        bool CartReadyForPlay() {
            string problem = null;
            var resolution = ResolveCart();
            if (resolution.Outcome != RootCarts.Outcome.Found) {
                problem = $"[JSRunner] '{name}': {resolution.Problem}";
            } else if (_panelSettings == null) {
                problem = $"[JSRunner] '{name}' runs the cart {_cart} but has no Panel Settings, so it runs nothing. " +
                    "Assign one in its UI tab, or press Create there.";
            }
            if (problem == null) return true;
            if (_warnedCart != problem) {
                _warnedCart = problem;
                Debug.LogError(problem, this);
            }
            return false;
        }
#endif

        bool TryInitializePlayMode(bool silent = false) {
            if (_initialized) return true;
#if UNITY_EDITOR
            if (IsCart && !CartReadyForPlay()) return false;
            // In the editor Panel Settings is the project, and entering Play mode does
            // not make one: say so once, rather than retrying silently every frame
            if (!IsCart && _panelSettings == null) {
                if (!_warnedNoPanelSettings) {
                    _warnedNoPanelSettings = true;
                    Debug.LogWarning($"[JSRunner] '{name}' has no Panel Settings, so it runs nothing. " +
                        "Click Initialize Project in its inspector to create its project.", this);
                }
                return false;
            }
            if (!IsCart && _panelSettings != null && !IsPanelSettingsInValidProjectFolder()) {
                if (!silent)
                    Debug.LogError("[JSRunner] Panel Settings is not valid: its folder must contain a '~' subfolder or an 'app.js' file.");
                return false;
            }
#endif
            if (!EnsureUIDocument()) {
                // Silently return false during deferred retry (rootVisualElement not ready yet)
                return false;
            }
            Initialize();
            _initialized = true;
            return true;
        }

        void ResetPlayModeState() {
            _initialized = false;
#if UNITY_EDITOR
            _warnedNoPanelSettings = false;
            _warnedCart = null;
            StopWatchingBundle();
#endif
            _initialFocusDone = false;
        }

#if UNITY_EDITOR
        void Reload() {
            if (!File.Exists(EntryFileFullPath)) {
                Debug.LogWarning($"[JSRunner] Entry file not found: {EntryFileFullPath}");
                return;
            }

            if (_uiDocument == null || _uiDocument.rootVisualElement == null) {
                Debug.LogWarning("[JSRunner] Reload skipped: UIDocument or rootVisualElement is null");
                return;
            }

            try {
                RecreateContext(ReadBundleForEditor(EntryFileFullPath), Path.GetFileName(EntryFileFullPath), keepState: _keepStateOnReload);

                _lastModifiedTime = File.GetLastWriteTime(EntryFileFullPath);
                _lastContentHash = ComputeFileHash(EntryFileFullPath);
                _lastReloadTime = DateTime.Now;
                var kept = Host.LastReloadReport;
                Debug.Log(string.IsNullOrEmpty(kept) ? $"[JSRunner] Reloaded ({_reloadCount})" : $"[JSRunner] Reloaded ({_reloadCount}): {kept}");

                // Force UI Toolkit to process layout so the Game view reflects
                // the new content when the editor regains focus.
                if (_editModePreviewActive)
                    UnityEditor.EditorApplication.QueuePlayerLoopUpdate();
            } catch (Exception ex) {
                OneJSLog.Exception("[JSRunner] Reload failed", ex, this, TranslateErrorMessage);
                // If edit-mode preview is active, stop it to avoid a broken state
                // (bridge may be disposed but EditModeTick still firing)
                if (_editModePreviewActive)
                    StopEditModePreview();
            }
        }

        /// <summary>
        /// Starts watching the bundle for live reload (BundleWatcher). A change it sees also wakes
        /// an unfocused editor, where EditorApplication.update otherwise throttles to almost
        /// nothing, so a rebuild still shows while focus is in the code editor.
        /// </summary>
        void WatchBundle(string entryFile) {
            StopWatchingBundle();
            if (!_liveReload || string.IsNullOrEmpty(entryFile)) return;
            _bundleWatcher = new BundleWatcher(entryFile, UnityEditor.EditorApplication.QueuePlayerLoopUpdate);
        }

        void StopWatchingBundle() {
            _bundleWatcher?.Dispose();
            _bundleWatcher = null;
        }

        void CheckForFileChanges() {
            if (!_liveReload || !_scriptLoaded) return;
            var entryFile = EntryFileFullPath;
            if (_bundleWatcher == null || _bundleWatcher.Path != entryFile) WatchBundle(entryFile);
            if (_bundleWatcher == null || !_bundleWatcher.ShouldCheck()) return;

            try {
                if (!File.Exists(EntryFileFullPath)) return;

                // Content hash is the source of truth for detecting changes.
                // mtime is unreliable on Windows (NTFS tunneling can return stale timestamps
                // when files are deleted and recreated, which is how esbuild writes output).
                var currentHash = ComputeFileHash(EntryFileFullPath);
                if (currentHash == _lastContentHash) return;

                _lastContentHash = currentHash;
                Reload();
            } catch (IOException) {
                // File might be locked by build process, skip this poll
            } catch (Exception ex) {
                OneJSLog.Exception("[JSRunner] Error checking file", ex, this);
            }
        }

        // Edit-Mode Preview

        void OnPlayModeStateChanged(UnityEditor.PlayModeStateChange state) {
            switch (state) {
                case UnityEditor.PlayModeStateChange.ExitingEditMode:
                    // About to enter play mode. Stop edit-mode preview and reset state
                    // so the play-mode path initializes fresh. Critical when domain
                    // reload is disabled and Start() won't be called again.
                    if (_editModePreviewActive)
                        StopEditModePreview();
                    ResetPlayModeState();
                    break;

                case UnityEditor.PlayModeStateChange.EnteredPlayMode:
                    // Initialize if Start() won't run. This handles the case where
                    // domain reload is disabled: Start() was already consumed during
                    // edit mode (returned early) and Unity won't call it again.
                    // With domain reload enabled, Start() runs after this and the
                    // _initialized guard in TryInitializePlayMode() prevents double init.
                    if (!_initialized) {
                        try { TryInitializePlayMode(); }
                        catch (Exception ex) { OneJSLog.Exception("[JSRunner] Play mode init error", ex, this, TranslateErrorMessage); }
                    }
                    break;

                case UnityEditor.PlayModeStateChange.ExitingPlayMode:
                    InvokeOnStop();
                    break;

                case UnityEditor.PlayModeStateChange.EnteredEditMode:
                    // Play mode ended. Dispose bridge and reset state so edit-mode
                    // preview (started via OnEnable → SchedulePreviewAutoStart) gets
                    // a clean slate. Without this, the play-mode bridge leaks when
                    // domain/scene reload is disabled.
                    // onStop already ran at ExitingPlayMode, so this only cleans up.
                    Host.Stop(afterOnStop: CleanUpAfterApp);
                    ResetPlayModeState();
                    break;
            }
        }

        /// <summary>
        /// Schedules edit-mode preview auto-start via EditorApplication.update with a
        /// bounded retry window. EditorApplication.delayCall is deliberately NOT used:
        /// in an unfocused/idle editor the delayCall queue can starve indefinitely (it
        /// only drains with inspector/GUI activity), which left the preview off after
        /// externally-triggered domain reloads (MCP agents, scripted recompiles).
        /// EditorApplication.update ticks regardless of focus, and retrying also covers
        /// UIDocument.rootVisualElement being transiently null right after a reload.
        /// </summary>
        void SchedulePreviewAutoStart() {
            _previewStartDeadline = UnityEditor.EditorApplication.timeSinceStartup + PreviewStartRetryWindow;
            _nextPreviewStartAttempt = 0;
            UnityEditor.EditorApplication.update -= PreviewAutoStartTick;
            UnityEditor.EditorApplication.update += PreviewAutoStartTick;
        }

        void PreviewAutoStartTick() {
            if (this == null || Application.isPlaying || _editModePreviewActive
                || UnityEditor.EditorApplication.timeSinceStartup > _previewStartDeadline) {
                UnityEditor.EditorApplication.update -= PreviewAutoStartTick;
                return;
            }
            if (UnityEditor.EditorApplication.timeSinceStartup < _nextPreviewStartAttempt) return;
            _nextPreviewStartAttempt = UnityEditor.EditorApplication.timeSinceStartup + PreviewStartRetryInterval;
            TryStartEditModePreview();
            if (_editModePreviewActive)
                UnityEditor.EditorApplication.update -= PreviewAutoStartTick;
        }

        void TryStartEditModePreview() {
            if (this == null || Application.isPlaying) return;
            if (_editModePreviewActive) return;
            if (!CanRun) return;

            // Need a built bundle to preview
            var entryFile = EntryFileFullPath;
            if (string.IsNullOrEmpty(entryFile) || !File.Exists(entryFile)) return;

            // Ensure UIDocument exists and has a valid rootVisualElement. OnValidate adds it through
            // delayCall, which an unfocused, idle editor may not run inside the retry window; every
            // caller of this runs from update, where adding a component is allowed (#141).
            _uiDocument = GetComponent<UIDocument>();
            if (_uiDocument == null && UsesPanelSettings) {
                EnsureUIDocumentInEditor();
                _uiDocument = GetComponent<UIDocument>();
            }
            if (_uiDocument == null || _uiDocument.rootVisualElement == null) return;

            try {
                // Reuse existing init infrastructure
                _uiDocument.rootVisualElement.Clear();
                _uiDocument.rootVisualElement.styleSheets.Clear();
                InitializeBridge();

                var code = ReadBundleForEditor(entryFile);
                RunScript(code, Path.GetFileName(entryFile));

                // Set up file watching for live reload in edit-mode
                _lastModifiedTime = File.GetLastWriteTime(entryFile);
                _lastContentHash = ComputeFileHash(entryFile);

                _editModePreviewActive = true;
                UnityEditor.EditorApplication.update += EditModeTick;
                WatchBundle(entryFile);

                // Force initial repaint so the Game view shows the UI
                UnityEditor.EditorApplication.QueuePlayerLoopUpdate();

                EditModePreviewStarted?.Invoke(this);
            } catch (Exception ex) {
                OneJSLog.Exception("[JSRunner] Edit-mode preview failed", ex, this, TranslateErrorMessage);
                // Clean up partial init
                _host?.Dispose();
                // A native ABI mismatch cannot heal until the editor restarts:
                // cancel the auto-start retry window instead of repeating the
                // same error every quarter second. (Other failures keep retrying:
                // e.g. a bundle mid-rebuild becomes readable a moment later.)
                if (ex is InvalidOperationException && ex.Message.Contains("ABI")) {
                    _previewStartDeadline = 0;
                }
            }
        }

        void StopEditModePreview() {
            if (!_editModePreviewActive) return;

            UnityEditor.EditorApplication.update -= EditModeTick;
            StopWatchingBundle();
            _editModePreviewActive = false;

            if (_uiDocument != null && _uiDocument.rootVisualElement != null) {
                _uiDocument.rootVisualElement.Clear();
                _uiDocument.rootVisualElement.styleSheets.Clear();
            }

            _host?.Dispose();
        }

        void EditModeTick() {
            if (this == null || !_editModePreviewActive || _bridge == null) return;
            if (Application.isPlaying) {
                // PlayMode started: stop edit-mode preview, Start() will take over
                StopEditModePreview();
                return;
            }

            // Detect stale root: rootVisualElement identity changed (panel rebuilt).
            // Cooldown prevents infinite reload loops.
            if (_uiDocument != null && _uiDocument.rootVisualElement != null
                && _uiDocument.rootVisualElement != _bridge.Root
                && _stalenessReloadCount < MaxStalenessReloads
                && Time.realtimeSinceStartup - _lastReloadFromStaleness > StalenessReloadCooldown) {
                _stalenessReloadCount++;
                _lastReloadFromStaleness = Time.realtimeSinceStartup;
                Debug.Log($"[JSRunner] rootVisualElement changed, reloading edit-mode preview ({_stalenessReloadCount}/{MaxStalenessReloads})");
                StopEditModePreview();
                TryStartEditModePreview();
                return;
            }

            // Always check for file changes so TSX edits apply even when overlay filter disables ticking
            CheckForFileChanges();
            if (EditModeUpdateFilter != null && !EditModeUpdateFilter(this)) {
                return;
            }

            // Throttle tick rate to ~30Hz
            if (Time.realtimeSinceStartup < _nextEditModeTick) return;
            _nextEditModeTick = Time.realtimeSinceStartup + EditModeTickInterval;

            _bridge.Tick();
        }

        [ContextMenu("Link Local Packages")]
        void LinkLocalPackagesContextMenu() {
            var workingDir = WorkingDirFullPath;
            if (string.IsNullOrEmpty(workingDir) || !Directory.Exists(workingDir)) {
                Debug.LogError("[JSRunner] Working directory not found. Save the scene first.");
                return;
            }

            Debug.Log("[JSRunner] Running npm link onejs-react onejs-unity unity-types...");

            var npmPath = FindNpmPath();
            var nodeBinDir = Path.GetDirectoryName(npmPath);

            var startInfo = new System.Diagnostics.ProcessStartInfo {
                FileName = npmPath,
                Arguments = "link onejs-react onejs-unity unity-types",
                WorkingDirectory = workingDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            var existingPath = Environment.GetEnvironmentVariable("PATH") ?? "";
            if (!string.IsNullOrEmpty(nodeBinDir)) {
                startInfo.EnvironmentVariables["PATH"] = nodeBinDir + Path.PathSeparator + existingPath;
            }

            var process = new System.Diagnostics.Process { StartInfo = startInfo, EnableRaisingEvents = true };

            process.OutputDataReceived += (_, args) => {
                if (!string.IsNullOrEmpty(args.Data)) Debug.Log($"[npm] {args.Data}");
            };
            process.ErrorDataReceived += (_, args) => {
                if (!string.IsNullOrEmpty(args.Data)) Debug.Log($"[npm] {args.Data}");
            };
            process.Exited += (_, _) => {
                UnityEditor.EditorApplication.delayCall += () => {
                    if (process.ExitCode == 0) {
                        Debug.Log("[JSRunner] Local packages linked successfully!");
                    } else {
                        Debug.LogError($"[JSRunner] npm link failed with exit code {process.ExitCode}");
                    }
                };
            };

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }

        static string FindNpmPath() {
#if UNITY_EDITOR_WIN
            return "npm.cmd";
#else
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            string[] searchPaths = {
                "/usr/local/bin/npm",
                "/opt/homebrew/bin/npm",
                "/usr/bin/npm",
                Path.Combine(home, "n/bin/npm"),
            };

            foreach (var path in searchPaths) {
                if (File.Exists(path)) return path;
            }

            // Check nvm
            var nvmDir = Path.Combine(home, ".nvm/versions/node");
            if (Directory.Exists(nvmDir)) {
                try {
                    foreach (var nodeDir in Directory.GetDirectories(nvmDir)) {
                        var npmPath = Path.Combine(nodeDir, "bin", "npm");
                        if (File.Exists(npmPath)) return npmPath;
                    }
                } catch { }
            }

            return "npm";
#endif
        }
#endif // UNITY_EDITOR

        void Update() {
            if (_tickMode == TickMode.Update) TickIfReady();
        }

        void LateUpdate() {
            if (_tickMode == TickMode.LateUpdate) TickIfReady();
        }

        void TickIfReady() {
            if (!Application.isPlaying) return; // [ExecuteAlways] guard - edit-mode uses EditorApplication.update

            // Deferred init retry: if initialization failed (rootVisualElement wasn't ready),
            // keep trying each frame until it succeeds (silent: no log spam).
            if (!_initialized) {
                try { TryInitializePlayMode(silent: true); }
                catch (Exception ex) { OneJSLog.Exception("[JSRunner] Deferred init error", ex, this, TranslateErrorMessage); }
                return;
            }

            // Detect stale root: rootVisualElement changed, or bridge root detached from panel.
            // Cooldown prevents infinite reload loops (e.g., panel rebuilt every frame).
            if (_bridge != null && _uiDocument != null
                && _stalenessReloadCount < MaxStalenessReloads) {
                var currentRoot = _uiDocument.rootVisualElement;
                if (currentRoot != null && currentRoot != _bridge.Root) {
                    if (Time.realtimeSinceStartup - _lastReloadFromStaleness > StalenessReloadCooldown) {
                        _stalenessReloadCount++;
                        _lastReloadFromStaleness = Time.realtimeSinceStartup;
                        Debug.Log($"[JSRunner] rootVisualElement changed, reloading ({_stalenessReloadCount}/{MaxStalenessReloads})");
                        ReloadOnEnable();
                        return;
                    }
                }
            }

            // Reset staleness counter on a successful tick
            _stalenessReloadCount = 0;

#if UNITY_EDITOR
            if (_scriptLoaded) {
                _bridge?.Tick();
                TryInitialFocus();
                CheckForFileChanges();
            }
#else
            // On WebGL the browser's requestAnimationFrame drives the JS half and
            // this drives only the C# systems (particles, physics); JsHost.Tick
            // picks which.
            if (_scriptLoaded) {
                _host.Tick();
                TryInitialFocus();
            }
#endif
        }

        // Build-specific code (non-Editor)
#if !UNITY_EDITOR
        void InitializeBuild() {
            InitializeBridge();

            // Use the auto-generated bundle TextAsset
            if (_bundleAsset != null) {
                RunScript(_bundleAsset.text, "app.js");
                InvokeOnPlay();
                return;
            }

            Debug.LogError("[JSRunner] No bundle asset found. Ensure project was built correctly.");
            RunScript(DefaultEntryContent, "default.js");
        }

#endif // !UNITY_EDITOR

        string TranslateErrorMessage(string message) {
            if (string.IsNullOrEmpty(message)) return message;

#if UNITY_EDITOR
            var parser = SourceMapParser.Load(SourceMapFilePath);
#else
            var parser = _sourceMapAsset != null ? SourceMapParser.Parse(_sourceMapAsset.text) : null;
#endif
            if (parser == null) return message;

            return parser.TranslateStackTrace(message);
        }

        void OnDestroy() {
#if UNITY_EDITOR
            if (_editModePreviewActive) {
                StopEditModePreview();
            }
            UnityEditor.EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            StopWatchingBundle();
#endif
            if (Application.isPlaying) InvokeOnStop();
            _host?.Dispose();
            _initialized = false;
        }

#if UNITY_EDITOR
        /// <summary>
        /// Called when the component is first added or Reset from context menu.
        /// Auto-creates PanelSettings, configures UIDocument, and populates default files.
        /// </summary>
        void Reset() {
            // UIDocument is added at runtime only. Project folder and PanelSettings are created when user clicks Initialize.
            _legacyPackFolder = false;
            PopulateDefaultFiles();
        }

        /// <summary>
        /// When PanelSettings is assigned or cleared, sync VisualTreeAsset from the same folder.
        /// In editor: add UIDocument with populated Panel Settings and Visual Tree when assigned; remove UIDocument when cleared.
        /// In Play mode: push to UIDocument so both use the same assets.
        /// </summary>
        void OnValidate() {
            bool shouldUsePanelSettings = UsesPanelSettings;
            if (_panelSettings == null || !shouldUsePanelSettings) {
                if (_panelSettings == null && _visualTreeAsset != null) {
                    _visualTreeAsset = null;
                    UnityEditor.EditorUtility.SetDirty(this);
                }
                // Deferred so the removal isn't ignored during OnValidate. Whether anything is
                // actually removed is decided by RemoveUIDocumentIfOwned, which is the one place
                // that policy lives.
                if (!Application.isPlaying)
                    UnityEditor.EditorApplication.delayCall += RemoveUIDocumentIfOwned;
                if (!shouldUsePanelSettings) return;
            }
            SyncVisualTreeAssetFromPanelSettingsFolder();
            var udoc = GetComponent<UIDocument>();
            if (Application.isPlaying) {
                if (udoc != null && shouldUsePanelSettings) {
                    udoc.panelSettings = _panelSettings;
                    udoc.visualTreeAsset = _visualTreeAsset;
                }
            } else {
                // Defer so we never AddComponent during OnValidate (SendMessage not allowed there)
                UnityEditor.EditorApplication.delayCall += () => {
                    if (this == null) return;
                    if (UsesPanelSettings)
                        EnsureUIDocumentInEditor();
                };
                // Also try to start edit-mode preview when PanelSettings changes
                if (!_editModePreviewActive) {
                    SchedulePreviewAutoStart();
                }
            }
        }

        /// <summary>
        /// Removes the UIDocument when Panel Settings is cleared or points outside a project folder,
        /// but only when it is one JSRunner added itself. A UIDocument the user put on the GameObject
        /// before adding JSRunner is theirs: removing it here would be a deferred, silent delete they
        /// cannot trace back to the field they just changed.
        /// Called from OnValidate through delayCall, and directly by tests, so the decision does not
        /// depend on the editor scheduler running.
        /// </summary>
        void RemoveUIDocumentIfOwned() {
            if (this == null || Application.isPlaying) return;
            if (!_uiDocumentAddedByRunner) return;
            if (UsesPanelSettings) return;
            var toRemove = GetComponent<UIDocument>();
            if (toRemove == null) {
                _uiDocumentAddedByRunner = false;
                return;
            }
            var group = UnityEditor.Undo.GetCurrentGroup();
            // Release the claim in the same undo step, so undoing the removal restores both the
            // component and JSRunner's ownership of it.
            UnityEditor.Undo.RecordObject(this, "Remove UIDocument");
            _uiDocumentAddedByRunner = false;
            UnityEditor.EditorUtility.SetDirty(this);
            UnityEditor.Undo.DestroyObjectImmediate(toRemove);
            UnityEditor.Undo.CollapseUndoOperations(group);
        }

        /// <summary>Adds UIDocument if missing and syncs Panel Settings / Visual Tree. Call after assigning _panelSettings (e.g. from Initialize). Only runs when Panel Settings is in a valid project folder.</summary>
        void EnsureUIDocumentInEditor() {
            if (!UsesPanelSettings) return;
            SyncVisualTreeAssetFromPanelSettingsFolder();
            var udoc = GetComponent<UIDocument>();
            if (udoc == null) {
                udoc = UnityEditor.Undo.AddComponent<UIDocument>(gameObject);
                // Claim it, so the cleanup in OnValidate knows this one is ours to remove.
                UnityEditor.Undo.RecordObject(this, "Add UIDocument");
                _uiDocumentAddedByRunner = true;
                UnityEditor.EditorUtility.SetDirty(this);
            }
            if (udoc != null && (udoc.panelSettings != _panelSettings || udoc.visualTreeAsset != _visualTreeAsset)) {
                UnityEditor.Undo.RecordObject(udoc, "Sync UIDocument to Panel Settings");
                udoc.panelSettings = _panelSettings;
                udoc.visualTreeAsset = _visualTreeAsset;
                UnityEditor.EditorUtility.SetDirty(udoc);
            }
        }

        void SyncVisualTreeAssetFromPanelSettingsFolder() {
            // A cart's Panel Settings folder means nothing, so no UXML is read from beside it.
            if (IsCart) return;
            if (_panelSettings == null) return;
            var assetPath = UnityEditor.AssetDatabase.GetAssetPath(_panelSettings);
            if (string.IsNullOrEmpty(assetPath)) return;
            var folder = Path.GetDirectoryName(assetPath).Replace('\\', '/');
            if (string.IsNullOrEmpty(folder)) return;
            var vtaPath = folder + "/UIDocument.uxml";
            var vta = UnityEditor.AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(vtaPath);
            if (_visualTreeAsset != vta) {
                _visualTreeAsset = vta;
                UnityEditor.EditorUtility.SetDirty(this);
            }
        }

        /// <summary>
        /// Finds and loads default template files from the OneJS Editor/Templates folder.
        /// Uses PackageInfo to robustly locate the package regardless of installation method.
        /// </summary>
        public void PopulateDefaultFiles() {
            _defaultFiles.Clear();
            _defaultFiles.AddRange(PackageDefaultFiles());
            Debug.Log($"[JSRunner] Populated {_defaultFiles.Count} default files from templates");
        }

        /// <summary>
        /// Adds every OneJS template this runner's list does not cover, and keeps every entry it
        /// has, including one whose content replaces a template's. What Initialize Project uses,
        /// so initializing never throws away a customized list (the Premade demo's, say); Reset to
        /// Defaults is the way to replace the list.
        /// </summary>
        public void AddMissingDefaultFiles() {
            foreach (var entry in PackageDefaultFiles()) {
                if (!ListsDefaultFile(entry.path)) _defaultFiles.Add(entry);
            }
        }

        /// <summary>The OneJS templates, each with the path it is written to in the working directory.</summary>
        static List<DefaultFileEntry> PackageDefaultFiles() {
            var result = new List<DefaultFileEntry>();
            // Template mapping: source file name → target path in WorkingDir
            // Note: esbuild outputs directly to ../app.js.txt (outside working dir)
            var templateMapping = new (string templateName, string targetPath)[] {
                ("package.json.txt", "package.json"),
                ("tsconfig.json.txt", "tsconfig.json"),
                ("esbuild.config.mjs.txt", "esbuild.config.mjs"),
                ("index.tsx.txt", "index.tsx"),
                ("global.d.ts.txt", "types/global.d.ts"),
                ("main.uss.txt", "styles/main.uss"),
                ("gitignore.txt", ".gitignore"),
                ("AGENTS.md.txt", "AGENTS.md"),
                ("CLAUDE.md.txt", "CLAUDE.md"),
            };

            // Find the OneJS package using the assembly that contains JSRunner
            var packageInfo = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(JSRunner).Assembly);
            string templatesFolder;

            if (packageInfo != null) {
                // Installed as a package (Packages/com.singtaa.onejs)
                templatesFolder = Path.Combine(packageInfo.assetPath, "Editor/Templates").Replace("\\", "/");
            } else {
                // Fallback: might be in Assets folder (e.g., as submodule)
                // Search for the templates folder
                var guids = UnityEditor.AssetDatabase.FindAssets("package.json t:TextAsset");
                templatesFolder = null;

                foreach (var guid in guids) {
                    var path = UnityEditor.AssetDatabase.GUIDToAssetPath(guid);
                    if (path.ToLowerInvariant().Contains("onejs") && path.Contains("Editor/Templates")) {
                        templatesFolder = Path.GetDirectoryName(path);
                        break;
                    }
                }

                if (string.IsNullOrEmpty(templatesFolder)) {
                    Debug.LogWarning("[JSRunner] Could not find OneJS Editor/Templates folder");
                    return result;
                }
            }

            foreach (var (templateName, targetPath) in templateMapping) {
                var templatePath = Path.Combine(templatesFolder, templateName).Replace("\\", "/");
                var textAsset = UnityEditor.AssetDatabase.LoadAssetAtPath<TextAsset>(templatePath);

                if (textAsset != null) {
                    result.Add(new DefaultFileEntry {
                        path = targetPath,
                        content = textAsset
                    });
                } else {
                    Debug.LogWarning($"[JSRunner] Template not found: {templatePath}");
                }
            }
            return result;
        }

        /// <summary>
        /// The paths the inspector's Scaffolding list shows, each with a status and a Restore:
        /// every default file this runner gives its working directory, its own list first, then
        /// the OneJS templates the list does not cover. The same set the missing-file warning
        /// names, so every file it tells you to Restore has a row.
        /// </summary>
        public IReadOnlyList<string> ScaffoldingPaths => DefaultFilesToGive().Select(e => e.path).ToList();

        /// <summary>Whether `path` is in this runner's own list, rather than a OneJS template it lacks.</summary>
        public bool ListsDefaultFile(string path) =>
            _defaultFiles != null && _defaultFiles.Any(e => e != null && e.path != null &&
                e.path.Replace('\\', '/') == path.Replace('\\', '/'));

        /// <summary>The default file the Scaffolding list's row for `path` stands for, or null.</summary>
        DefaultFileEntry ScaffoldingEntry(string path) {
            if (string.IsNullOrEmpty(path)) return null;
            var wanted = path.Replace('\\', '/');
            return DefaultFilesToGive().FirstOrDefault(e => e.path.Replace('\\', '/') == wanted);
        }

        /// <summary>
        /// The status of the default file at `index` in this runner's own list. Kept for scripts;
        /// the inspector goes by path, which reaches the templates the list lacks as well.
        /// </summary>
        public DefaultFileStatus GetDefaultFileStatus(int index) {
            if (index < 0 || index >= _defaultFiles.Count) return DefaultFileStatus.Invalid;
            return GetDefaultFileStatus(_defaultFiles[index]?.path);
        }

        /// <summary>
        /// The status of the default file at `path` in the working directory, against its
        /// template, with line endings ignored. When it differs, the record's hash of what it was
        /// written with says who moved: the template (<see cref="DefaultFileStatus.TemplateUpdated"/>)
        /// or the user (<see cref="DefaultFileStatus.Modified"/>). Without a hash nobody knows,
        /// and it is <see cref="DefaultFileStatus.Differs"/>.
        /// </summary>
        public DefaultFileStatus GetDefaultFileStatus(string path) {
            if (IsCart) return DefaultFileStatus.Invalid;
            var entry = ScaffoldingEntry(path);
            if (entry == null) return DefaultFileStatus.Invalid;
            var workingDir = WorkingDirFullPath;
            if (string.IsNullOrEmpty(workingDir)) return DefaultFileStatus.Invalid;

            var fullPath = Path.Combine(workingDir, entry.path);
            if (!File.Exists(fullPath)) return DefaultFileStatus.Missing;

            var onDisk = ScaffoldRecord.Hash(File.ReadAllText(fullPath));
            if (onDisk == ScaffoldRecord.Hash(entry.content.text)) return DefaultFileStatus.UpToDate;
            var written = ScaffoldRecord.Read(workingDir)?.HashOf(entry.path);
            if (written == null) return DefaultFileStatus.Differs;
            return written == onDisk ? DefaultFileStatus.TemplateUpdated : DefaultFileStatus.Modified;
        }

        /// <summary>
        /// Restores the default file at `index` in this runner's own list. Kept for scripts; the
        /// inspector goes by path, which reaches the templates the list lacks as well.
        /// </summary>
        public bool RestoreDefaultFile(int index) {
            if (index < 0 || index >= _defaultFiles.Count) return false;
            return RestoreDefaultFile(_defaultFiles[index]?.path);
        }

        /// <summary>
        /// Overwrites (or creates) the default file at `path` with its template content, and
        /// records what it wrote, so the Status column can later tell a template change from
        /// the user's. Any default file the Scaffolding list shows can be restored, the OneJS
        /// templates this runner's list lacks included.
        /// </summary>
        public bool RestoreDefaultFile(string path) {
            if (IsCart) return false;
            var entry = ScaffoldingEntry(path);
            if (entry == null) return false;
            var workingDir = WorkingDirFullPath;
            if (string.IsNullOrEmpty(workingDir)) return false;

            // Read before writing: an app from before the record is seeded from what is on disk now.
            var record = RecordFor(workingDir, DefaultFilesToGive(), out _);

            var fullPath = Path.Combine(workingDir, entry.path);
            var dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            var text = entry.content.text;
            File.WriteAllText(fullPath, text);
            record.Set(entry.path, ScaffoldRecord.Hash(text));
            record.Write(workingDir);
            return true;
        }
#endif
    }
}
