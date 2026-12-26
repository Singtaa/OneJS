using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OneJS;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace OneJS.Editor {
    /// <summary>
    /// Build processor that automatically creates TextAsset bundles for JSRunner components.
    /// Scans the scenes this build is shipping, and every prefab, and generates
    /// TextAssets for each JSRunner.
    ///
    /// Directory structure:
    ///   {SceneDir}/{SceneName}/{GameObjectName}/app.js.txt
    ///   {SceneDir}/{SceneName}/{GameObjectName}/app.js.txt.map (optional)
    /// </summary>
    public class JSRunnerBuildProcessor : IPreprocessBuildWithReport, IPostprocessBuildWithReport {
        public int callbackOrder => 0;

        static List<string> _createdAssets = new List<string>();
        static HashSet<string> _processedRunners = new HashSet<string>();
        static int _copiedAssetCount = 0;

        /// <summary>
        /// Every app's asset folder, in the order the build met them, gathered
        /// during the scene walk and committed once afterwards.
        ///
        /// Gathered rather than copied on the spot because the destination is
        /// shared: copying per runner meant the delete that cleared stale files
        /// ran per runner too, so each app erased the one before it and only the
        /// last app's assets reached the player. Committing once also means a
        /// collision is found BEFORE anything is deleted, so a failed build leaves
        /// the previous build's folder intact instead of a half written one.
        /// </summary>
        /// <summary>
        /// Runners met in the scene walk, however they turned out.
        ///
        /// Counted separately from _processedRunners, which only gains an entry
        /// when a bundle is actually created: a runner with a pre-assigned bundle
        /// never lands there, so gating on it meant a build where every runner had
        /// one and none shipped assets skipped the commit entirely, which is the
        /// exact case the commit exists to cover.
        /// </summary>
        static int _runnersSeen = 0;

        /// <summary>Bundles already built for this player, so an app reached twice builds once.</summary>
        static HashSet<string> _playerBundlesBuilt = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The style sheets each rebuilt app's bundle holds, by the bundle's full path.</summary>
        static Dictionary<string, List<string>> _bundleSheets = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The bundles a runner with Precompile Styles on ships.</summary>
        static HashSet<string> _precompiledBundles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Root carts already built for this player, by folder, so two runners of one cart build it once.</summary>
        static HashSet<string> _cartsBuilt = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Every root cart file the player ships, from each cart's files.json: the source under
        /// the cart, and its path under StreamingAssets (onejs/carts/{folder}/...). Committed
        /// with the apps' assets, in CommitAssets.
        /// </summary>
        static List<(string source, string destination, string cart)> _cartFiles =
            new List<(string source, string destination, string cart)>();

        /// <summary>
        /// fromScene says whether a build scene reached this app. It decides how
        /// loudly a path collision is reported: two scene apps colliding is a hard
        /// error as it has been since 3.4.3, because both certainly ship, while an
        /// app that only a prefab reached may not ship at all and must not be able
        /// to fail somebody's build on a guess.
        /// </summary>
        static List<(string srcDir, string runnerName, bool fromScene)> _assetSources =
            new List<(string srcDir, string runnerName, bool fromScene)>();

        /// <summary>
        /// The bundle and preloads each recorded app's runners ship, by the app's assets folder (full
        /// path, as in _assetSources). One folder can have several runners and so several
        /// bundles. An app with none recorded ships every package namespace, as before.
        /// </summary>
        static Dictionary<string, List<string>> _shippedBundles =
            new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Set by PrepareForBuild, which runs FIRST and has already cleared the
        /// statics and walked the prefabs by the time OnPreprocessBuild starts.
        /// Without this, OnPreprocessBuild's own reset would erase the prefab walk.
        /// </summary>
        static bool _preparedThisBuild;

        /// <summary>
        /// Where PrepareForBuild leaves the scene list for OnPreprocessBuild.
        ///
        /// SessionState rather than a static like _preparedThisBuild, because the
        /// two fail differently. A build that switches the active target reloads the
        /// domain between the two hooks; losing the flag there costs the prefab walk
        /// and is at least visible in the build log, while losing this list silently
        /// reinstates a shipped bug, on the one build path least likely to be
        /// watched. SessionState survives the reload.
        /// </summary>
        const string RequestedScenesKey = "OneJS.JSRunnerBuildProcessor.RequestedScenes";

        /// <summary>
        /// Records the scene list this build was actually given.
        ///
        /// Written with a leading newline so that a build which passed NO scenes
        /// still records a non-empty value. "Passed an empty list" and "never asked"
        /// mean different things here and the two must stay tellable apart; see
        /// ResolveBuildScenes.
        /// </summary>
        static void RecordRequestedScenes(string[] scenes) {
            SessionState.SetString(RequestedScenesKey,
                "\n" + string.Join("\n", scenes ?? new string[0]));
        }

        /// <summary>
        /// The scenes this build ships, which is not the same list as Build Settings.
        ///
        /// A build that passes BuildPlayerOptions.scenes, which is the documented
        /// command line way and what CI does, ships those scenes and ignores Build
        /// Settings entirely. Reading EditorBuildSettings here meant the processor
        /// built bundles and gathered assets for one set of apps while the player
        /// shipped another: assets belonging to scenes that are not in the player,
        /// and no bundle at all for the scenes that are, which at runtime is
        /// indistinguishable from the app being broken. Watched on a real
        /// StandaloneWindows64 player, not reasoned about.
        ///
        /// BuildReport does not carry the list, which is what made this look like it
        /// needed a different shape. Asked what it holds at OnPreprocessBuild time,
        /// it answers with files (which throws), packedAssets and scenesUsingAssets
        /// (both empty until after the build), steps, strippingInfo, name, hideFlags
        /// and summary, and BuildSummary has no scenes either. BuildPlayerContext
        /// does carry it, which is why the record happens in PrefabAppBaker.
        ///
        /// A build that passes an EMPTY list is a third case, and not the same as
        /// one that passes nothing at all. Unity builds the open scene for it, so
        /// this returns nothing and lets OnPreprocessBuild walk the open scene too.
        /// Reading Build Settings there was the same bug wearing a different face:
        /// a build of the open SceneB shipped SceneA's asset, also watched.
        ///
        /// Build Settings is the fallback only when PrepareForBuild never ran at
        /// all, which leaves a build path that somehow skips it behaving as before.
        /// </summary>
        static string[] ResolveBuildScenes() {
            return ResolveBuildScenes(EditorBuildSettings.scenes);
        }

        /// <summary>
        /// ResolveBuildScenes against a given Build Settings list. Split out so the
        /// tests can drive the real resolve and the real fallback without rewriting
        /// the project's own EditorBuildSettings, the same reason CommitAssetsTo
        /// takes its destination.
        /// </summary>
        static string[] ResolveBuildScenes(EditorBuildSettingsScene[] buildSettingsScenes) {
            var recorded = SessionState.GetString(RequestedScenesKey, "");
            // Read once. A list left behind by a build that was abandoned after
            // PrepareForBuild must not become the list some later build walks.
            SessionState.EraseString(RequestedScenesKey);

            // Non-empty means PrepareForBuild ran, because RecordRequestedScenes
            // always writes at least its leading newline. Whatever it recorded is
            // then the answer, an empty list included.
            if (!string.IsNullOrEmpty(recorded)) {
                return recorded.Split('\n').Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
            }

            return (buildSettingsScenes ?? new EditorBuildSettingsScene[0])
                .Where(s => s != null && s.enabled && !string.IsNullOrEmpty(s.path))
                .Select(s => s.path)
                .ToArray();
        }

        /// <summary>
        /// Persists a scene the walk changed, which means the bundle TextAsset it
        /// just assigned to a runner.
        ///
        /// A player is built from the scene on disk, and OnPreprocessBuild restores
        /// the originally open scene afterwards, which reloads from disk as well. So
        /// an assignment left unsaved is not merely at risk of being lost, it is
        /// discarded twice over. The open-scene branch used to skip this, and a
        /// build that passed no scene list duly shipped a player whose app had no
        /// bundle at all, which at runtime looks like the app being broken.
        ///
        /// An untitled scene has nowhere to be saved to, and asking would open a
        /// dialog that a batch mode build would hang on.
        /// </summary>
        static void SaveIfDirty(Scene scene) {
            if (!scene.isDirty || string.IsNullOrEmpty(scene.path)) return;
            EditorSceneManager.SaveScene(scene);
        }

        static void ResetForBuild() {
            // A build that failed or was killed may have left the last one's copy behind.
            RemoveCartFilesFromProject();
            _createdAssets.Clear();
            _processedRunners.Clear();
            _copiedAssetCount = 0;
            _assetSources.Clear();
            _shippedBundles.Clear();
            _runnersSeen = 0;
            _playerBundlesBuilt.Clear();
            _bundleSheets.Clear();
            _precompiledBundles.Clear();
            _cartsBuilt.Clear();
            _cartFiles.Clear();
            RootCarts.Invalidate();
        }

        public void OnPreprocessBuild(BuildReport report) {
            // PrepareForBuild already reset and walked the prefabs. Resetting again
            // here would throw that away, and the prefab apps would lose both their
            // place in the asset commit and their claim in the collision check.
            if (!_preparedThisBuild) ResetForBuild();
            _preparedThisBuild = false;
            // OnPostprocessBuild removes the carts' copy and the precompiled styles after a
            // build that succeeds; this covers one that fails, once Unity is done with it.
            ScheduleCartFilesRemoval();

            Debug.Log("[JSRunner] Processing JSRunner components in build scenes...");

            var originalScenePath = SceneManager.GetActiveScene().path;
            var buildScenes = ResolveBuildScenes();

            // No scene list at all means a build of whatever happens to be open.
            if (buildScenes.Length == 0) {
                var openScene = SceneManager.GetActiveScene();
                ProcessScene(openScene);
                SaveIfDirty(openScene);
            } else {
                foreach (var scenePath in buildScenes) {
                    var scene = EditorSceneManager.OpenScene(scenePath);
                    ProcessScene(scene);
                    SaveIfDirty(scene);
                }
            }

            // Every scene has been walked, so the full set of apps is known and
            // the shared asset folder can be resolved in one pass.
            CommitAssets(_runnersSeen > 0);

            PrecompiledStylesBuilder.Write(_precompiledBundles
                .Where(b => _bundleSheets.ContainsKey(b)).SelectMany(b => _bundleSheets[b]));

            // Refresh asset database to pick up new TextAssets
            if (_createdAssets.Count > 0) {
                AssetDatabase.Refresh();
            }

            // Restore original scene
            if (!string.IsNullOrWhiteSpace(originalScenePath)) {
                EditorSceneManager.OpenScene(originalScenePath);
            }

            var assetMsg = _copiedAssetCount > 0 ? $", copied {_copiedAssetCount} asset file(s) to StreamingAssets" : "";
            if (_cartsBuilt.Count > 0) assetMsg += $", built {_cartsBuilt.Count} root cart(s)";
            Debug.Log($"[JSRunner] Build preprocessing complete. Processed {_processedRunners.Count} runner(s), created {_createdAssets.Count} asset(s){assetMsg}.");
        }

        void ProcessScene(Scene scene) {
            foreach (var rootObj in scene.GetRootGameObjects()) {
                var runners = rootObj.GetComponentsInChildren<JSRunner>(true);
                foreach (var runner in runners) {
                    // Only process enabled runners on active GameObjects. Said out
                    // loud, because the result of skipping one is a build whose app
                    // has no bundle and no assets, which is indistinguishable at
                    // runtime from the app being broken.
                    if (!runner.enabled || !runner.gameObject.activeInHierarchy) {
                        Debug.Log($"[JSRunner] Skipped {runner.gameObject.name} in {scene.name}: " +
                            $"{(runner.enabled ? "its GameObject is inactive" : "the component is disabled")}. " +
                            $"No bundle or assets will be built for it.");
                        continue;
                    }

                    if (runner.ExcludeFromBuild) {
                        Debug.Log($"[JSRunner] Skipped {runner.gameObject.name} in {scene.name}: " +
                            $"Exclude From Build is on. No bundle or assets will be built for it, and " +
                            $"its files cannot collide with another app's.");
                        continue;
                    }

                    _runnersSeen++;
                    if (runner.IsCart) {
                        BuildCart(runner);
                        continue;
                    }
                    BuildPlayerBundle(runner);
                    ProcessJSRunner(runner);
                    ExtractPacks(runner);
                    CopyAssets(runner, fromScene: true);
                }
            }
        }

        /// <summary>
        /// Walks every prefab under Assets for JSRunners, so an app ships whether a
        /// scene holds it or a prefab does.
        ///
        /// A JSRunner can ship without appearing in any build scene: an Addressable
        /// group, a Resources folder, an AssetBundle, or a prefab a script
        /// instantiates. The scene walk sees none of those, so the app shipped with
        /// no bundle and no assets and the player ran OneJS's default placeholder
        /// app in its place. JSRunner has supported the setup since
        /// GetDefaultInstanceFolderPath grew a "Prefab in Project" branch; only the
        /// build did not.
        ///
        /// Every prefab, rather than only the Addressable ones, because prefabs do
        /// not declare where they ship: reading Addressables groups would need the
        /// package and would still miss Resources and plain references. The rule is
        /// one sentence instead: every JSRunner in a scene or a prefab is built
        /// unless it opts out with Exclude From Build.
        ///
        /// Runs from PrepareForBuild, not OnPreprocessBuild, and that is not a
        /// detail. Addressables builds its content from a BuildPlayerProcessor, and
        /// every BuildPlayerProcessor runs before every IPreprocessBuildWithReport
        /// (measured on 6000.5.2f1: PrepareForBuild at 03:41:43.093, OnPreprocessBuild
        /// at 03:41:44.379). A bundle baked in OnPreprocessBuild is therefore already
        /// too late for the Addressable content that carries the prefab.
        /// </summary>
        void ProcessPrefabs() {
            var guids = AssetDatabase.FindAssets("t:Prefab", new[] { "Assets" });
            var scanned = 0;
            var withRunners = 0;

            foreach (var guid in guids) {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path)) continue;

                var root = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                scanned++;
                if (root == null) continue;

                var runners = root.GetComponentsInChildren<JSRunner>(true);
                if (runners.Length == 0) continue;
                withRunners++;

                var dirty = false;
                foreach (var runner in runners) {
                    // activeInHierarchy is meaningless on a prefab asset, which is in
                    // no loaded scene, so activeSelf is walked to the root instead.
                    // Reading activeInHierarchy here would skip every prefab runner
                    // and quietly restore the bug this method exists to fix.
                    if (!runner.enabled || !IsActiveWithinPrefab(runner.gameObject, root)) {
                        Debug.Log($"[JSRunner] Skipped {runner.gameObject.name} in prefab {path}: " +
                            $"{(runner.enabled ? "its GameObject is inactive" : "the component is disabled")}. " +
                            $"No bundle or assets will be built for it.");
                        continue;
                    }

                    if (runner.ExcludeFromBuild) {
                        Debug.Log($"[JSRunner] Skipped {runner.gameObject.name} in prefab {path}: " +
                            $"Exclude From Build is on. No bundle or assets will be built for it, and " +
                            $"its files cannot collide with another app's.");
                        continue;
                    }

                    _runnersSeen++;
                    if (runner.IsCart) {
                        if (BuildCart(runner)) dirty = true;
                        continue;
                    }
                    BuildPlayerBundle(runner);
                    if (ProcessJSRunner(runner)) dirty = true;
                    ExtractPacks(runner);
                    CopyAssets(runner, fromScene: false);
                }

                // Saved because the bundle reference lives on the component, and a
                // prefab asset only keeps what is written back to it. Skipped when
                // nothing changed, so a build does not rewrite every prefab it reads.
                if (dirty) PrefabUtility.SavePrefabAsset(root);
            }

            Debug.Log($"[JSRunner] Scanned {scanned} prefab(s) under Assets, " +
                $"{withRunners} carrying a JSRunner.");
        }

        /// <summary>
        /// activeSelf walked from a prefab's node up to its root.
        ///
        /// A prefab asset belongs to no loaded scene, so activeInHierarchy on it
        /// does not answer the question the scene walk asks. This does, and it does
        /// it the same way for every prefab regardless of how Unity happens to
        /// report activeInHierarchy for assets.
        /// </summary>
        static bool IsActiveWithinPrefab(GameObject go, GameObject root) {
            for (var t = go.transform; t != null; t = t.parent) {
                if (!t.gameObject.activeSelf) return false;
                if (t.gameObject == root) break;
            }
            return true;
        }

        /// <summary>
        /// Rebuilds an app's bundle for the player before it is baked: npm run
        /// build with NODE_ENV=production, so the player gets React's production
        /// build and a bundle made from the source as it is now. See PlayerBundle.
        ///
        /// Only the runner's own app.js.txt. A bundle assigned by hand from
        /// anywhere else is the project's to build, and ships as it is.
        /// </summary>
        void BuildPlayerBundle(JSRunner runner) {
            var bundlePath = runner.EntryFileFullPath;
            var folder = runner.InstanceFolderAssetPath?.Replace('\\', '/');
            if (string.IsNullOrEmpty(bundlePath) || string.IsNullOrEmpty(folder)) return;
            var bundleAsset = folder + "/" + Path.GetFileName(bundlePath);

            if (runner.BundleAsset != null &&
                !string.Equals(AssetDatabase.GetAssetPath(runner.BundleAsset), bundleAsset, StringComparison.OrdinalIgnoreCase)) {
                return;
            }
            // Per runner, ahead of the once-per-bundle check: of two runners that
            // share an app, either one can ask for its styles.
            if (runner.PrecompileStyles) _precompiledBundles.Add(Path.GetFullPath(bundlePath));
            if (!_playerBundlesBuilt.Add(Path.GetFullPath(bundlePath))) return;

            var name = runner.gameObject.name;
            var manifest = Path.Combine(Path.GetTempPath(), $"onejs-styles-{Guid.NewGuid():N}.jsonl");
            PlayerBundle.Result result;
            try {
                result = PlayerBundle.BuildForPlayer(runner.WorkingDirFullPath, bundlePath, name, manifest);
                _bundleSheets[Path.GetFullPath(bundlePath)] = PrecompiledStylesBuilder.ReadManifest(manifest);
                if (runner.PrecompileStyles && !File.Exists(manifest)) {
                    Debug.LogWarning($"[JSRunner] {name} has Precompile Styles on, and its build listed no style sheets, " +
                        "so its styles are compiled when the app starts. Listing them needs onejs-unity 0.11.4 or later, " +
                        $"and a build with oneJSConfig (npm update onejs-unity in {runner.WorkingDirFullPath}).", runner);
                }
            } finally {
                if (File.Exists(manifest)) File.Delete(manifest);
            }
            if (result.Outcome == PlayerBundle.Outcome.Built) {
                Debug.Log($"[JSRunner] Built {name} for the player with NODE_ENV=production: {bundleAsset}");
                // The player packs the imported asset, not the file, so the new
                // bundle has to be imported before the build reads it.
                AssetDatabase.ImportAsset(bundleAsset, ImportAssetOptions.ForceSynchronousImport);
                var mapAsset = folder + "/" + Path.GetFileName(runner.SourceMapFilePath ?? "");
                if (File.Exists(runner.SourceMapFilePath ?? "")) AssetDatabase.ImportAsset(mapAsset, ImportAssetOptions.ForceSynchronousImport);
            } else {
                Debug.Log($"[JSRunner] {name} ships the bundle on disk, not rebuilt for the player: {result.Reason}.");
            }
            if (result.DevelopmentReact) Debug.LogWarning(PlayerBundle.DevelopmentReactAdvice(name), runner);
        }

        bool ProcessJSRunner(JSRunner runner) {
            // Skip if already has a bundle asset assigned
            if (runner.BundleAsset != null) {
                Debug.Log($"[JSRunner] Bundle already assigned for {runner.gameObject.name}");
                return false;
            }

            var entryFilePath = runner.EntryFileFullPath;
            var instanceFolder = runner.InstanceFolder;
            var bundleDir = !string.IsNullOrEmpty(instanceFolder) ? instanceFolder : Path.GetDirectoryName(entryFilePath);
            var instanceFolderAssetPath = runner.InstanceFolderAssetPath;

            // Normalize to forward slashes for AssetDatabase consistency
            if (instanceFolderAssetPath != null)
                instanceFolderAssetPath = instanceFolderAssetPath.Replace('\\', '/');

            var bundleAssetPathUnity = instanceFolderAssetPath != null ? instanceFolderAssetPath + "/app.js.txt" : null;
            var sourceMapAssetPathUnity = instanceFolderAssetPath != null ? instanceFolderAssetPath + "/app.js.map.txt" : null;

            if (string.IsNullOrEmpty(entryFilePath) || string.IsNullOrEmpty(bundleAssetPathUnity)) {
                Debug.LogWarning($"[JSRunner] Invalid paths for {runner.gameObject.name}. " +
                    $"InstanceFolderAssetPath={instanceFolderAssetPath ?? "null"}, " +
                    $"InstanceFolder={instanceFolder ?? "null"}, EntryFile={entryFilePath ?? "null"}");
                return false;
            }

            if (!File.Exists(entryFilePath)) {
                Debug.LogWarning($"[JSRunner] Entry file not found for {runner.gameObject.name}: {entryFilePath}");
                return false;
            }

            if (_processedRunners.Contains(bundleAssetPathUnity)) {
                // The FILE is written once per app, but the reference to it is
                // serialized on each COMPONENT, so this runner still needs its own
                // assignment. Returning here without one shipped it with a null
                // bundle, and a runner with a null bundle runs OneJS's default
                // placeholder app in the player: the app looks built and is not.
                //
                // Two runners land here whenever they resolve to one app folder,
                // which is keyed off the PanelSettings asset. The everyday way in
                // is one prefab dropped into several build scenes, since every
                // instance carries the same PanelSettings; assigning one
                // PanelSettings to two runners by hand does it too. The first
                // runner reached got a bundle and the rest did not, so which scene
                // worked depended on Build Settings order.
                Debug.Log($"[JSRunner] Bundle already written, assigning it to " +
                    $"{runner.gameObject.name}: {bundleAssetPathUnity}");
                return AssignBundle(runner, bundleAssetPathUnity, sourceMapAssetPathUnity);
            }
            _processedRunners.Add(bundleAssetPathUnity);

            if (!string.IsNullOrEmpty(bundleDir) && !Directory.Exists(bundleDir)) {
                Directory.CreateDirectory(bundleDir);
            }

            var bundleContent = File.ReadAllText(entryFilePath);
            var bundleFullPath = Path.Combine(bundleDir ?? "", "app.js.txt");
            File.WriteAllText(bundleFullPath, bundleContent);
            _createdAssets.Add(bundleFullPath);
            Debug.Log($"[JSRunner] Created bundle: {bundleAssetPathUnity}");

            if (runner.IncludeSourceMap) {
                var sourceMapFilePath = runner.SourceMapFilePath;
                if (!string.IsNullOrEmpty(sourceMapFilePath) && File.Exists(sourceMapFilePath)) {
                    var sourceMapContent = File.ReadAllText(sourceMapFilePath);
                    var sourceMapFullPath = Path.Combine(bundleDir ?? "", "app.js.map.txt");
                    File.WriteAllText(sourceMapFullPath, sourceMapContent);
                    _createdAssets.Add(sourceMapFullPath);
                    Debug.Log($"[JSRunner] Created source map: {sourceMapAssetPathUnity}");
                }
            }

            // Imported here, where the file was just written, rather than inside
            // AssignBundle: the import is per FILE and belongs with the write, and
            // re-running it per runner reloads the asset, handing each runner a
            // different managed wrapper for the same file.
            // ImportAsset rather than Refresh, which can be asynchronous on Windows.
            AssetDatabase.ImportAsset(bundleAssetPathUnity, ImportAssetOptions.ForceSynchronousImport);
            if (runner.IncludeSourceMap && !string.IsNullOrEmpty(sourceMapAssetPathUnity))
                AssetDatabase.ImportAsset(sourceMapAssetPathUnity, ImportAssetOptions.ForceSynchronousImport);

            return AssignBundle(runner, bundleAssetPathUnity, sourceMapAssetPathUnity);
        }

        /// <summary>
        /// Points one runner at the bundle TextAsset on disk.
        ///
        /// Split out from writing the file because the two do not happen the same
        /// number of times: the file is written once per app, the reference is
        /// serialized once per runner. Every path that reaches a runner with no
        /// bundle has to end here, including the one where another runner already
        /// wrote and imported the file.
        /// </summary>
        bool AssignBundle(JSRunner runner, string bundleAssetPathUnity, string sourceMapAssetPathUnity) {
            var bundleAsset = AssetDatabase.LoadAssetAtPath<TextAsset>(bundleAssetPathUnity);
            if (bundleAsset == null) {
                // Fallback: try a full Refresh and retry once
                Debug.LogWarning($"[JSRunner] Bundle is not in the asset database, retrying with full Refresh: {bundleAssetPathUnity}");
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                bundleAsset = AssetDatabase.LoadAssetAtPath<TextAsset>(bundleAssetPathUnity);
            }

            if (bundleAsset == null) {
                Debug.LogError($"[JSRunner] Failed to load bundle asset after retry: {bundleAssetPathUnity}. " +
                    $"File exists on disk: {File.Exists(runner.EntryFileFullPath ?? "")}");
                return false;
            }

            runner.SetBundleAsset(bundleAsset);

            if (runner.IncludeSourceMap && !string.IsNullOrEmpty(sourceMapAssetPathUnity)) {
                var sourceMapAsset = AssetDatabase.LoadAssetAtPath<TextAsset>(sourceMapAssetPathUnity);
                if (sourceMapAsset != null) {
                    runner.SetSourceMapAsset(sourceMapAsset);
                }
            }

            return true;
        }

        /// <summary>
        /// A cart runner's part of a player build: the name resolved
        /// by the scan, the cart built once with its own ojplay into
        /// Assets/OneJS.Generated/Carts/{folder}, the bundle assigned to the runner as an app's is,
        /// and the cart's files recorded for StreamingAssets/onejs/carts/{folder}. A name that
        /// resolves to no cart or to two fails the build in the inspector's words. Returns whether
        /// the runner's bundle reference changed.
        ///
        /// No packs and no app assets: packs are not offered to a cart, and its files go under
        /// its own folder, so two carts can both ship a glow.png.
        /// </summary>
        bool BuildCart(JSRunner runner) {
            var resolution = runner.ResolveCart();
            if (resolution.Outcome != RootCarts.Outcome.Found) {
                throw new BuildFailedException($"[JSRunner] '{runner.gameObject.name}': {resolution.Problem}");
            }
            var cart = resolution.Cart;
            var dir = RootCarts.PlayerBuildAssetDir(cart);
            var bundleAsset = dir + "/app.js.txt";
            var mapAsset = dir + "/app.js.map.txt";

            if (_cartsBuilt.Add(cart.FullPath)) {
                var fullDir = Path.Combine(Path.GetDirectoryName(Application.dataPath), dir);
                CartRunners.BuildForPlayer(cart, fullDir);
                IgnoreGeneratedCarts();
                // The player packs the imported assets, not the files, so the build imports them
                // before it reads them, as an app's production bundle is.
                AssetDatabase.ImportAsset(bundleAsset, ImportAssetOptions.ForceSynchronousImport);
                if (File.Exists(Path.Combine(fullDir, "app.js.map.txt"))) {
                    PlayerBundle.TrimSourceMapFile(Path.Combine(fullDir, "app.js.map.txt"));
                    AssetDatabase.ImportAsset(mapAsset, ImportAssetOptions.ForceSynchronousImport);
                }
                // The shader step that follows finds app.sl.json by scanning Assets.
                if (File.Exists(Path.Combine(fullDir, "app.sl.json"))) AssetDatabase.ImportAsset(dir + "/app.sl.json", ImportAssetOptions.ForceSynchronousImport);
                foreach (var (source, destination) in CartRunners.ReadFiles(cart, Path.Combine(fullDir, "files.json"))) {
                    _cartFiles.Add((source, destination, cart.Name));
                }
                Debug.Log($"[JSRunner] Built the cart {cart.Name} for the player: {bundleAsset}");
            }

            var bundle = AssetDatabase.LoadAssetAtPath<TextAsset>(bundleAsset);
            var map = AssetDatabase.LoadAssetAtPath<TextAsset>(mapAsset);
            // Assigned again only when it changed, so a build does not rewrite every scene it reads.
            if (bundle != null && runner.BundleAsset == bundle && (!runner.IncludeSourceMap || map == null || runner.SourceMapAsset == map)) return false;
            return AssignBundle(runner, bundleAsset, mapAsset);
        }

        /// <summary>
        /// The player builds of carts are derived, so the folder carries a .gitignore that keeps
        /// all of it out of the project's repository. Unity does not import dot files.
        /// </summary>
        static void IgnoreGeneratedCarts() {
            var file = Path.Combine(Path.GetDirectoryName(Application.dataPath), RootCarts.PlayerBuildRoot, ".gitignore");
            if (File.Exists(file)) return;
            File.WriteAllText(file, "# Player builds of root carts, written by every player build. Derived: never committed.\n*\n");
        }

        void ExtractPacks(JSRunner runner) {
            var packs = runner.Packs;
            if (packs == null || packs.Count == 0) return;

            var created = PackUtils.ExtractPacks(
                runner.WorkingDirFullPath, runner.PackFolder, packs, overwriteExisting: true, "[JSRunner]");

            foreach (var path in created) {
                _createdAssets.Add(path);
            }
        }

        /// <summary>Records an app's asset sources. The copying happens in CommitAssets.</summary>
        void CopyAssets(JSRunner runner, bool fromScene) {
            var workingDir = runner.WorkingDirFullPath;
            if (string.IsNullOrEmpty(workingDir)) return;
            RecordAssetSource(workingDir, runner.gameObject.name, fromScene);
            RecordShippedBundle(workingDir, ShippedBundlePath(runner));
            // A preload runs in the player before the bundle, so a namespace it names ships
            // too. One with no file in the project records null: its text cannot be read.
            if (runner.Preloads != null) {
                foreach (var preload in runner.Preloads) {
                    if (preload != null) RecordShippedBundle(workingDir, ProjectFilePath(preload));
                }
            }
        }

        /// <summary>
        /// The bundle file a runner's player reads: the one assigned to it, which
        /// BuildPlayerBundle has just rebuilt when it is the runner's own app.js.txt and
        /// leaves alone when it was assigned by hand, or its app.js.txt when none is.
        /// </summary>
        static string ShippedBundlePath(JSRunner runner) {
            if (runner.BundleAsset != null) {
                var path = ProjectFilePath(runner.BundleAsset);
                if (path != null) return path;
            }
            return runner.EntryFileFullPath;
        }

        /// <summary>The full path of an asset's file in the project, or null when it has none.</summary>
        static string ProjectFilePath(UnityEngine.Object asset) {
            var assetPath = AssetDatabase.GetAssetPath(asset);
            if (string.IsNullOrEmpty(assetPath)) return null;
            return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Application.dataPath), assetPath));
        }

        /// <summary>
        /// Records a bundle an app ships, which decides the package namespaces it ships
        /// (BundleNamesNamespace). A runner with no bundle path records null, which makes
        /// its app ship every namespace: what it loads cannot be read.
        /// </summary>
        static void RecordShippedBundle(string workingDir, string bundlePath) {
            var assetsDir = Path.GetFullPath(Path.Combine(workingDir, "assets"));
            if (!_shippedBundles.TryGetValue(assetsDir, out var bundles)) {
                bundles = new List<string>();
                _shippedBundles[assetsDir] = bundles;
            }
            bundles.Add(bundlePath);
        }

        /// <summary>
        /// Records an app by its assets folder, which also names the app's
        /// packages: CommitAssets reads node_modules beside it. Every app is
        /// recorded, folder or not, because a package can give an app assets
        /// it has no folder for; one with neither simply contributes nothing.
        /// </summary>
        static void RecordAssetSource(string workingDir, string runnerName, bool fromScene) {
            var assetsDir = Path.Combine(workingDir, "assets");

            // The same folder twice is one app reached twice, not two apps: two
            // JSRunners can share a project, and a runner can sit in more than one
            // build scene. Recording it once keeps it out of the collision check.
            for (var i = 0; i < _assetSources.Count; i++) {
                if (!PathsEqual(_assetSources[i].srcDir, assetsDir)) continue;

                // One app reached by a prefab AND by a scene is a scene app: the
                // scene proves it ships, so its collisions stay hard errors. The
                // prefab walk runs first, so this upgrade is the usual direction.
                if (fromScene && !_assetSources[i].fromScene) {
                    _assetSources[i] = (_assetSources[i].srcDir, _assetSources[i].runnerName, true);
                }
                return;
            }
            _assetSources.Add((assetsDir, runnerName, fromScene));
        }

        /// <summary>
        /// Builds StreamingAssets/onejs/assets from every app in the build, once.
        ///
        /// Order matters and is the whole point: resolve what the folder should
        /// contain and reject collisions first, stage it beside the destination
        /// second, and only then replace the destination. Nothing is deleted until
        /// the new folder is complete on disk, so a collision or a failed copy
        /// leaves the previous contents where they were.
        ///
        /// Runs even when no app ships assets, as long as the build had runners:
        /// that is what removes files belonging to an app that has since been
        /// deleted, which a merge on its own would leave in every future build.
        ///
        /// StreamingAssets/onejs/assets belongs wholly to this processor and is
        /// rebuilt from the apps on every build, so anything hand placed there is
        /// removed. That is deliberate and is what the old code did too, one
        /// runner at a time. The alternative, keeping files it did not write,
        /// needs a manifest of what it wrote last time and still cannot tell a
        /// stale asset from a deliberate one. Hand placed files belong anywhere
        /// else under StreamingAssets, which this never touches.
        ///
        /// In practice what is found in there is the previous build's output
        /// rather than anything a person put there, which is the point: those
        /// leftovers are what used to ship in every later build.
        /// </summary>
        void CommitAssets(bool hadRunners) {
            if (!hadRunners) return;
            CommitAssetsTo(Path.Combine(Application.dataPath, "StreamingAssets", "onejs", "assets"));
            CommitCartsTo(Path.Combine(Application.dataPath, "StreamingAssets", RootCarts.PlayerFilesRoot.Replace('/', Path.DirectorySeparatorChar)));
        }

        /// <summary>
        /// Builds StreamingAssets/onejs/carts from every root cart in the build, once, the way
        /// CommitAssetsTo builds onejs/assets: staged beside the destination and swapped in
        /// whole, rebuilt on every build so a cart no longer in it leaves nothing behind. A
        /// build with no cart and no folder from an earlier one touches nothing. Unlike
        /// onejs/assets, the folder is in the project only while a build runs: see
        /// RemoveCartFilesFromProject.
        /// </summary>
        void CommitCartsTo(string destDir) {
            if (_cartFiles.Count == 0 && !Directory.Exists(destDir)) return;

            var staging = destDir + ".staging";
            try { DeleteTree(staging); } catch { }

            var plan = new Dictionary<string, (string source, string destination, string cart)>();
            foreach (var file in _cartFiles) {
                // Each cart has its own folder, so a clash can only come from one cart's own
                // files.json naming a path twice, case aside, which a case insensitive disk
                // would turn into one file.
                var key = file.destination.Normalize(NormalizationForm.FormC).ToLowerInvariant();
                if (plan.TryGetValue(key, out var owner)) {
                    if (PathsEqual(owner.source, file.source)) continue;
                    throw new BuildFailedException($"[JSRunner] The cart {file.cart} ships two files at " +
                        $"\"{file.destination}\": {owner.source} and {file.source}.");
                }
                plan[key] = file;
            }

            try {
                foreach (var entry in plan.Values) {
                    // destination is under StreamingAssets and starts with onejs/carts/.
                    var relative = entry.destination.Substring(RootCarts.PlayerFilesRoot.Length + 1);
                    var destFile = Path.Combine(staging, relative.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(destFile));
                    File.Copy(entry.source, destFile, true);
                    File.SetAttributes(destFile, FileAttributes.Normal);
                }

                DeleteTree(destDir);
                if (plan.Count > 0) {
                    var streamingAssets = Path.GetDirectoryName(Path.GetDirectoryName(destDir));
                    if (!Directory.Exists(streamingAssets)) _madeStreamingAssets = true;
                    Directory.CreateDirectory(Path.GetDirectoryName(destDir));
                    Directory.Move(staging, destDir);
                }
                if (File.Exists(destDir + ".meta") && !Directory.Exists(destDir)) File.Delete(destDir + ".meta");
            } catch (Exception e) {
                try { DeleteTree(staging); } catch { }
                if (e is BuildFailedException) throw;
                throw new BuildFailedException(
                    $"[JSRunner] Could not rebuild StreamingAssets/{RootCarts.PlayerFilesRoot}: {e.Message} " +
                    $"The destination may be partly deleted, so delete it and build again.");
            }

            Debug.Log(plan.Count > 0
                ? $"[JSRunner] StreamingAssets/{RootCarts.PlayerFilesRoot} now holds {plan.Count} file(s) from " +
                  $"{plan.Values.Select(e => e.cart).Distinct().Count()} cart(s)."
                : $"[JSRunner] No root cart in this build; StreamingAssets/{RootCarts.PlayerFilesRoot} removed.");
            AssetDatabase.Refresh();
        }

        // The carts' copy is the build's alone

        /// <summary>Whether this session's cart commit made Assets/StreamingAssets, so its removal may take it too.</summary>
        static bool _madeStreamingAssets;

        static bool _cartFilesRemovalScheduled;

        /// <summary>
        /// Removes Assets/StreamingAssets/onejs/carts, the copy of the carts' files a player
        /// build packs. The files belong to the carts' own folders, and are not in the project
        /// at all as far as the player is concerned, so the copy lasts only as long as the
        /// build that needs it: removed when a build ends, pass or fail, and again when one
        /// starts, for a build that never got to end. onejs/assets is left as it always was.
        /// </summary>
        static void RemoveCartFilesFromProject() {
            var streamingAssets = Path.Combine(Application.dataPath, "StreamingAssets");
            if (!RemoveCartFiles(streamingAssets, _madeStreamingAssets)) return;
            _madeStreamingAssets = false;
            Debug.Log($"[JSRunner] Removed StreamingAssets/{RootCarts.PlayerFilesRoot} from the project: the player has its own copy.");
            AssetDatabase.Refresh();
        }

        /// <summary>
        /// The removal itself, against a given StreamingAssets folder so the tests can drive it
        /// outside the project: the carts folder, its staging folder and their .meta files, then
        /// onejs/ when that left it empty, then StreamingAssets itself when it is empty and the
        /// commit made it. Returns whether anything was removed.
        /// </summary>
        internal static bool RemoveCartFiles(string streamingAssets, bool madeStreamingAssets) {
            var carts = Path.Combine(streamingAssets, RootCarts.PlayerFilesRoot.Replace('/', Path.DirectorySeparatorChar));
            var removed = false;
            foreach (var path in new[] { carts, carts + ".staging" }) {
                if (Directory.Exists(path)) {
                    DeleteTree(path);
                    removed = true;
                }
                if (File.Exists(path + ".meta")) {
                    File.Delete(path + ".meta");
                    removed = true;
                }
            }
            if (!removed) return false;
            var onejs = Path.GetDirectoryName(carts);
            if (IsEmptyFolder(onejs)) DeleteFolderAndMeta(onejs);
            if (madeStreamingAssets && IsEmptyFolder(streamingAssets)) DeleteFolderAndMeta(streamingAssets);
            return true;
        }

        static bool IsEmptyFolder(string dir) => Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any();

        static void DeleteFolderAndMeta(string dir) {
            Directory.Delete(dir);
            if (File.Exists(dir + ".meta")) File.Delete(dir + ".meta");
        }

        /// <summary>
        /// Removes the carts' copy once Unity has finished the build in progress, however it
        /// ended. A batch mode build that fails quits before this runs; the next build's start
        /// removes it instead.
        /// </summary>
        static void ScheduleCartFilesRemoval() {
            if (_cartFilesRemovalScheduled) return;
            _cartFilesRemovalScheduled = true;
            EditorApplication.update += RemoveCartFilesAfterBuild;
        }

        static void RemoveCartFilesAfterBuild() {
            if (BuildPipeline.isBuildingPlayer) return;
            EditorApplication.update -= RemoveCartFilesAfterBuild;
            _cartFilesRemovalScheduled = false;
            RemoveCartFilesFromProject();
            PrecompiledStylesBuilder.Remove();
        }

        /// <summary>
        /// CommitAssets against a given destination. Split out so the tests can
        /// drive the real resolve, collide, stage and swap against a temp folder
        /// rather than the project's own StreamingAssets.
        /// </summary>
        void CommitAssetsTo(string destDir) {

            // Cleared before the plan is built, not inside the try below, because
            // a collision throws while planning and would leave a stale staging
            // folder from an earlier failure untouched. It sits under Assets, so
            // Unity imports it and a player built before anything clears it would
            // carry a duplicate of those files.
            var staging = destDir + ".staging";
            try { DeleteTree(staging); } catch { }

            // relative path (lowercased) -> what to copy and who owns it.
            var plan = new Dictionary<string,
                (string file, string relative, string runner, string src, bool fromScene, bool fromPackage)>();

            // Scene apps first, so that when a scene app and a prefab app want the
            // same path the scene app is always the one already holding it. That
            // makes the resolution below a property of the ORDER rather than a
            // comparison, and it makes which app wins independent of the order the
            // walks happened to run in.
            var ordered = _assetSources
                .OrderByDescending(s => s.fromScene)
                .ToList();

            foreach (var (srcDir, runnerName, fromScene) in ordered) {
                foreach (var (file, relative, fromPackage) in AppAssetFiles(srcDir)) {
                    // Case folded, because Windows and macOS both resolve
                    // Logo.png and logo.png to one file. Detecting this only on
                    // Linux would mean a build that passes CI and ships one app's
                    // texture under the other app's name on every developer machine.
                    // FormC before the fold: a composed and a decomposed accent
                    // are different keys but the same file on APFS, so two apps
                    // could pass on Windows and collide on a colleague's Mac.
                    var key = relative.Normalize(NormalizationForm.FormC).ToLowerInvariant();

                    if (plan.TryGetValue(key, out var owner)) {
                        // The same folder twice is one app reached twice, not two
                        // apps disagreeing. CopyAssets already skips a repeat, but
                        // this step does not rely on that: a caller that forgets
                        // would otherwise fail a perfectly good build.
                        if (PathsEqual(owner.src, srcDir)) continue;

                        // Two apps that install the same package reach the same
                        // file, which is one package twice. Unlike an app's own
                        // file, the path belongs to the package rather than to
                        // either app, so neither can rename it, and identical
                        // bytes are the same asset. Different bytes (two versions
                        // of the package) fall through to the collision below.
                        if (owner.fromPackage && fromPackage && SameBytes(owner.file, file)) continue;

                        // Identical bytes are refused too, deliberately. Sharing one
                        // copy happens to work today and silently stops working the
                        // day the two files diverge, and the build would then start
                        // failing somewhere unrelated to the change that broke it.
                        // The fix is the same either way: rename, or give each app
                        // a folder of its own.
                        var same = string.Equals(owner.relative, relative, StringComparison.Ordinal)
                            ? ""
                            : $" (as \"{owner.relative}\" and \"{relative}\", which differ only in case)";
                        var shared =
                            $"Every OneJS app in a build copies into the same StreamingAssets/onejs/assets " +
                            $"folder, which is the one place the runtime resolves assets from, so two apps " +
                            $"cannot ship the same relative path. Rename one of them, put each app's files " +
                            $"under a folder of their own, or turn on Exclude From Build on the runner that " +
                            $"does not ship.";

                        // A package's path is not either app's to rename, so the
                        // useful advice is to make the two copies the same.
                        if (owner.fromPackage || fromPackage) {
                            shared += $" A path under an @ namespace from an npm package belongs to that " +
                                $"package: install the same version of it in both apps.";
                        }

                        // Both apps came from build scenes, so both certainly ship and
                        // one of them would silently get the other's file. Hard error,
                        // as it has been since 3.4.3.
                        if (owner.fromScene && fromScene) {
                            throw new BuildFailedException(
                                $"[JSRunner] Asset path collision: \"{relative}\" is shipped by both " +
                                $"\"{owner.runner}\" and \"{runnerName}\"{same}. {shared}");
                        }

                        // At least one side only a prefab reached, and a prefab does
                        // not say whether it ships. Failing the build on that would
                        // let a template prefab nobody ships stop a release, so this
                        // warns instead. Scene sources were ordered first, so the
                        // holder is always the stronger claim: the scene app when
                        // there is one, otherwise the prefab app seen first.
                        var why = owner.fromScene
                            ? $"\"{owner.runner}\" is in a build scene and keeps the path, and " +
                              $"\"{runnerName}\" was reached only through a prefab"
                            : $"both were reached only through prefabs, so \"{owner.runner}\" keeps the path";
                        Debug.LogWarning(
                            $"[JSRunner] Asset path collision: \"{relative}\" is shipped by both " +
                            $"\"{owner.runner}\" and \"{runnerName}\"{same}. {why}. This is a warning rather " +
                            $"than a failed build because a prefab does not say whether it ships. If it does " +
                            $"ship, the file it reads will be the other app's. {shared}");
                        continue;
                    }
                    plan[key] = (file, relative, runnerName, srcDir, fromScene, fromPackage);
                }
            }

            try {
                Directory.CreateDirectory(staging);

                foreach (var entry in plan.Values) {
                    var destFile = Path.Combine(staging, entry.relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(destFile));
                    File.Copy(entry.file, destFile, true);
                    // File.Copy keeps the read only attribute, and Windows will
                    // not delete a read only file, so a read only source asset
                    // (Perforce, a restored archive) would make the NEXT build's
                    // delete throw. Cleared here so the destination this build
                    // writes is always one the next build can replace.
                    File.SetAttributes(destFile, FileAttributes.Normal);
                }

                DeleteTree(destDir);
                Directory.CreateDirectory(Path.GetDirectoryName(destDir));
                Directory.Move(staging, destDir);
            } catch (Exception e) {
                // Catches everything, deliberately. IOException alone let an
                // UnauthorizedAccessException out of the cleanup REPLACE the
                // BuildFailedException below, and Unity does not abort for that,
                // so the build went green with the previous build's assets and a
                // staging folder left under Assets. The two are siblings, not
                // parent and child.
                try { DeleteTree(staging); } catch { }
                // Rethrown as BuildFailedException because Unity only ABORTS a
                // build for that type: anything else out of OnPreprocessBuild is
                // an error line and the build carries on, which here meant
                // shipping the previous build's assets under a green result. A
                // read only file in the destination (Perforce, a restored
                // archive, or a read only source asset, since File.Copy keeps the
                // attribute) is enough to reach this.
                if (e is BuildFailedException) throw;
                throw new BuildFailedException(
                    $"[JSRunner] Could not rebuild StreamingAssets/onejs/assets: {e.Message} " +
                    $"The destination may be partly deleted, so delete it and build again. " +
                    $"A read only file in it will do this, and File.Copy keeps the read only " +
                    $"attribute, so a read only source asset causes it on the NEXT build.");
            }

            // Counted off the destination rather than off the copies performed,
            // because those two disagreed in exactly the case this fix is about:
            // the old code logged "Copied 1 ... Copied 1 ... copied 2 asset
            // file(s)" for a build that shipped one file.
            var present = Directory.Exists(destDir)
                ? Directory.GetFiles(destDir, "*", SearchOption.AllDirectories)
                    .Where(f => !f.EndsWith(".meta")).ToArray()
                : new string[0];
            _copiedAssetCount = present.Length;

            if (present.Length > 0) {
                var list = string.Join("\n  ", present
                    .Select(f => f.Substring(destDir.Length).TrimStart(Path.DirectorySeparatorChar, '/').Replace('\\', '/'))
                    .OrderBy(x => x, StringComparer.Ordinal));
                var apps = plan.Values.Select(e => e.runner).Distinct().Count();
                Debug.Log($"[JSRunner] StreamingAssets/onejs/assets now holds {present.Length} file(s) " +
                    $"from {apps} app(s):\n  {list}");
            } else {
                Debug.Log("[JSRunner] No app in this build ships assets, from its own folder or a " +
                    "package's; StreamingAssets/onejs/assets is empty.");
            }

            // The destination is under Assets, so Unity has to be told: without
            // this the new files have no .meta and the old ones' metas linger.
            AssetDatabase.Refresh();
        }

        /// <summary>
        /// Deletes a tree, clearing read only as it goes.
        ///
        /// Windows refuses to delete a read only file, and POSIX does not care
        /// because it ties the right to delete to the DIRECTORY. So this is a
        /// Windows failure that cannot be reproduced on a Mac, which is how it
        /// reached a release: a Perforce workspace, or a restored archive, leaves
        /// exactly this state.
        /// </summary>
        static void DeleteTree(string dir) {
            if (!Directory.Exists(dir)) return;
            foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories)) {
                try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
            }
            Directory.Delete(dir, true);
        }

        /// <summary>
        /// Every file one app ships, as (file, path under StreamingAssets/onejs/assets,
        /// whether a package supplied it): the app's own assets folder, then each
        /// package namespace the app does not already have a folder for and its
        /// bundle names (see BundleNamesNamespace).
        /// </summary>
        static IEnumerable<(string file, string relative, bool fromPackage)> AppAssetFiles(string assetsDir) {
            if (Directory.Exists(assetsDir)) {
                foreach (var file in Directory.GetFiles(assetsDir, "*", SearchOption.AllDirectories)) {
                    if (file.EndsWith(".meta")) continue;
                    yield return (file, RelativeTo(assetsDir, file), false);
                }
            }

            var workingDir = Path.GetDirectoryName(assetsDir);
            var bundles = ReadShippedBundles(assetsDir);
            foreach (var (ns, dir) in PackageAssetNamespaces(workingDir)) {
                // The app's own folder for a namespace keeps all of it: it is a
                // copy the app made or a customisation, and onejs-unity's Editor
                // resolver reads it first. Merging file by file would ship a mix
                // of two versions.
                if (Directory.Exists(Path.Combine(assetsDir, ns))) continue;
                if (bundles != null && !bundles.Any(b => BundleNamesNamespace(b, ns))) {
                    Debug.Log($"[JSRunner] {ns} from {dir} is not shipped: the app's bundle never names \"{ns}/\", " +
                        $"so nothing in the app can load it.");
                    continue;
                }
                foreach (var file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories)) {
                    if (file.EndsWith(".meta")) continue;
                    yield return (file, ns + "/" + RelativeTo(dir, file), true);
                }
            }
        }

        /// <summary>
        /// The text of every bundle recorded for an app, or null when any of them cannot be
        /// read (or none was recorded): an app whose bundles are not all known ships every
        /// namespace rather than guess.
        /// </summary>
        static List<string> ReadShippedBundles(string assetsDir) {
            if (!_shippedBundles.TryGetValue(Path.GetFullPath(assetsDir), out var paths) || paths.Count == 0) return null;
            var texts = new List<string>();
            foreach (var path in paths) {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                texts.Add(File.ReadAllText(path));
            }
            return texts;
        }

        /// <summary>
        /// Whether a bundle names a package's asset namespace, as "@ns/" anywhere in its
        /// text. Code reaches a package's asset only by that path (loadImage("@my-ui-kit/icons/check.png"),
        /// or ojplay's "@ojplay/wasm/" in the one place it fetches its WebAssembly), and a
        /// bundle keeps string literals, so a bundle without it cannot load the namespace and
        /// shipping it only adds size: the template's ojplay put 6 MB of physics, navigation
        /// and lightmap modules in every player, imported or not. A namespace ships when any
        /// of the app's runners' bundles names it.
        /// </summary>
        internal static bool BundleNamesNamespace(string bundle, string ns) {
            return bundle.IndexOf(ns + "/", StringComparison.Ordinal) >= 0;
        }

        /// <summary>
        /// The asset namespaces an app's packages carry: every
        /// node_modules/{pkg}/assets/@{ns}/ and node_modules/@{scope}/{pkg}/assets/@{ns}/.
        /// This is the folder convention onejs-unity's copyAssetsPlugin scans and its
        /// README documents, so a package needs no configuration to ship assets.
        /// Top level packages only, as in copyAssetsPlugin. When two packages claim
        /// one namespace the first in ordinal path order keeps it, and the build
        /// says which.
        /// </summary>
        static List<(string ns, string dir)> PackageAssetNamespaces(string workingDir) {
            var found = new List<(string ns, string dir)>();
            var modules = Path.Combine(workingDir, "node_modules");
            if (!Directory.Exists(modules)) return found;

            var packages = new List<string>();
            foreach (var entry in Directory.GetDirectories(modules).OrderBy(d => d, StringComparer.Ordinal)) {
                if (Path.GetFileName(entry).StartsWith("@")) {
                    packages.AddRange(Directory.GetDirectories(entry).OrderBy(d => d, StringComparer.Ordinal));
                } else {
                    packages.Add(entry);
                }
            }

            foreach (var pkg in packages) {
                var assets = Path.Combine(pkg, "assets");
                if (!Directory.Exists(assets)) continue;
                foreach (var dir in Directory.GetDirectories(assets).OrderBy(d => d, StringComparer.Ordinal)) {
                    var ns = Path.GetFileName(dir);
                    if (!ns.StartsWith("@")) continue;
                    var taken = found.FindIndex(f => f.ns == ns);
                    if (taken >= 0) {
                        Debug.LogWarning($"[JSRunner] Two packages ship the asset namespace {ns}: " +
                            $"{found[taken].dir} keeps it and {dir} is not copied.");
                        continue;
                    }
                    found.Add((ns, dir));
                }
            }
            return found;
        }

        static string RelativeTo(string root, string file) {
            return file.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, '/').Replace('\\', '/');
        }

        static bool SameBytes(string a, string b) {
            var fa = new FileInfo(a);
            var fb = new FileInfo(b);
            if (fa.Length != fb.Length) return false;
            return File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));
        }

        /// <summary>Same folder on disk, whatever the separators and case say.</summary>
        static bool PathsEqual(string a, string b) {
            return string.Equals(
                Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar, '/').Replace('\\', '/'),
                Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar, '/').Replace('\\', '/'),
                StringComparison.OrdinalIgnoreCase);
        }

        int CopyDirectoryRecursive(string src, string dest) {
            int count = 0;

            if (!Directory.Exists(dest)) {
                Directory.CreateDirectory(dest);
            }

            foreach (var file in Directory.GetFiles(src)) {
                if (file.EndsWith(".meta")) continue;
                var destFile = Path.Combine(dest, Path.GetFileName(file));
                File.Copy(file, destFile, true);
                count++;
            }

            foreach (var dir in Directory.GetDirectories(src)) {
                var destSubDir = Path.Combine(dest, Path.GetFileName(dir));
                count += CopyDirectoryRecursive(dir, destSubDir);
            }

            return count;
        }

        public void OnPostprocessBuild(BuildReport report) {
            // Second place the flag is consumed. OnPreprocessBuild is the first and
            // the usual one; this covers a build that ran PrepareForBuild and then
            // stopped before the preprocess, which would otherwise leave the flag set
            // and make some later build skip its reset.
            _preparedThisBuild = false;

            // The player has its production bundles; the editor gets its own back.
            PlayerBundle.RestoreEditorBundles();

            // The player has the carts' files too, so the project's copy goes.
            RemoveCartFilesFromProject();
            PrecompiledStylesBuilder.Remove();

            if (_createdAssets.Count > 0) {
                Debug.Log($"[JSRunner] Build complete. {_createdAssets.Count} asset(s) created/updated.");
            }
        }

        /// <summary>
        /// Bakes prefab borne apps before anything that packs prefabs gets to see
        /// them, and records which scenes this build was given.
        ///
        /// The second job rides along because this is the only hook that is handed a
        /// BuildPlayerContext, and so the only place BuildPlayerOptions.scenes can
        /// be read. See ResolveBuildScenes.
        ///
        /// This exists as a separate hook because of WHEN it has to run, not what it
        /// does. Addressables builds its content from
        /// AddressablesPlayerBuildProcessor.PrepareForBuild, a BuildPlayerProcessor
        /// at callbackOrder 1, and every BuildPlayerProcessor runs before every
        /// IPreprocessBuildWithReport. Measured on 6000.5.2f1 with a real player
        /// build: PrepareForBuild at 03:41:43.093, OnPreprocessBuild 1.3 seconds
        /// later at 03:41:44.379. So a bundle baked in OnPreprocessBuild, where
        /// OneJS has always baked them, is already too late for the Addressable
        /// content that carries the prefab: Addressables packed the prefab while its
        /// bundle reference was still null.
        ///
        /// Sitting at callbackOrder 0 puts this ahead of Addressables' 1, and
        /// BuildPlayerProcessors do run in ascending order (measured in the same
        /// build: 0 at 03:41:43.093, 1 at 03:41:43.099). Scene runners stay in
        /// OnPreprocessBuild, which runs later: a scene is packed by the player
        /// build itself, long after both hooks.
        /// </summary>
        public class PrefabAppBaker : BuildPlayerProcessor {
            // Must stay below AddressablesPlayerBuildProcessor's 1. A number equal to
            // it would leave the two in an order Unity does not promise.
            public override int callbackOrder => 0;

            public override void PrepareForBuild(BuildPlayerContext buildPlayerContext) {
                // First, and deliberately before anything that can throw. This is
                // the only hook that sees BuildPlayerOptions, so it is the only
                // chance to learn which scenes the build is actually shipping;
                // BuildReport, which OnPreprocessBuild gets, carries no scene list.
                RecordRequestedScenes(buildPlayerContext.BuildPlayerOptions.scenes);

                ResetForBuild();
                _preparedThisBuild = true;
                new JSRunnerBuildProcessor().ProcessPrefabs();
            }
        }
    }
}
