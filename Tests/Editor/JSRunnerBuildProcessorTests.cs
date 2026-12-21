using System;
using System.Collections;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using OneJS.Editor;
using UnityEditor.Build;
using UnityEngine;

namespace OneJS.Tests.Editor {
    /// <summary>
    /// EditMode tests for JSRunnerBuildProcessor's asset-copy logic.
    /// Exercises the private CopyDirectoryRecursive helper via reflection, using temp
    /// directories so the project is never touched. The MethodInfo is resolved (and
    /// asserted) in SetUp, so a future rename surfaces as a clear message here rather
    /// than a cryptic NullReferenceException inside each test.
    /// </summary>
    [TestFixture]
    public class JSRunnerBuildProcessorTests {
        const string TEST_BASE_DIR = "Temp/OneJSBuildProcessorTest";

        string _testBasePath;
        JSRunnerBuildProcessor _processor;
        MethodInfo _copyDirectoryRecursive;
        MethodInfo _commitAssets;
        IList _assetSources;

        [SetUp]
        public void SetUp() {
            _testBasePath = Path.Combine(Path.GetDirectoryName(Application.dataPath), TEST_BASE_DIR);

            // Clean test directory
            if (Directory.Exists(_testBasePath)) {
                Directory.Delete(_testBasePath, true);
            }
            Directory.CreateDirectory(_testBasePath);

            _processor = new JSRunnerBuildProcessor();
            _copyDirectoryRecursive = typeof(JSRunnerBuildProcessor).GetMethod(
                "CopyDirectoryRecursive",
                BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.IsNotNull(_copyDirectoryRecursive,
                "JSRunnerBuildProcessor.CopyDirectoryRecursive(string, string) was not found via reflection - " +
                "these tests are out of sync with the implementation.");

            _commitAssets = typeof(JSRunnerBuildProcessor).GetMethod(
                "CommitAssetsTo", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.IsNotNull(_commitAssets,
                "JSRunnerBuildProcessor.CommitAssetsTo(string) was not found via reflection: " +
                "these tests are out of sync with the implementation.");

            // Static and shared across a whole build, so one test could otherwise
            // leave a source behind that makes the next one fail, or pass for free.
            _assetSources = (IList)typeof(JSRunnerBuildProcessor)
                .GetField("_assetSources", BindingFlags.NonPublic | BindingFlags.Static)
                .GetValue(null);
            Assert.IsNotNull(_assetSources, "JSRunnerBuildProcessor._assetSources was not found via reflection.");
            _assetSources.Clear();
            ShippedBundles().Clear();
        }

        static IDictionary ShippedBundles() {
            var field = typeof(JSRunnerBuildProcessor).GetField("_shippedBundles", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(field, "JSRunnerBuildProcessor._shippedBundles was not found via reflection.");
            return (IDictionary)field.GetValue(null);
        }

        [TearDown]
        public void TearDown() {
            // Static, like _assetSources: a bundle recorded here must not decide another fixture's build.
            ShippedBundles().Clear();
            // Cleanup test directory
            if (Directory.Exists(_testBasePath)) {
                try {
                    Directory.Delete(_testBasePath, true);
                } catch (IOException) {
                    // File might be locked, ignore in teardown
                }
            }
        }

        int InvokeCopyDirectoryRecursive(string src, string dest) {
            return (int)_copyDirectoryRecursive.Invoke(_processor, new object[] { src, dest });
        }

        // Reflection wraps a throw in TargetInvocationException, so unwrap it: a
        // test asserting BuildFailedException should see BuildFailedException.
        void InvokeCommitAssets(string destDir) {
            try {
                _commitAssets.Invoke(_processor, new object[] { destDir });
            } catch (TargetInvocationException e) {
                throw e.InnerException;
            }
        }

        // The processor reads _assetSources, a List of a private tuple type, so the
        // entries are built by reflection rather than named here.
        // fromScene defaults true because every case in this fixture is about apps a
        // build scene reached, where a collision is a hard error. The prefab side,
        // where it is a warning instead, is covered in JSRunnerPrefabAppTests.
        void AddSource(string srcDir, string runnerName, bool fromScene = true) {
            var elem = _assetSources.GetType().GetGenericArguments()[0];
            _assetSources.Add(Activator.CreateInstance(elem, srcDir, runnerName, fromScene));
        }

        static void Write(string dir, string relative, string content) {
            var full = Path.Combine(dir, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, content);
        }

        // CopyDirectoryRecursive Tests (via reflection)

        [Test]
        public void CopyDirectoryRecursive_CopiesFilesRecursively() {
            // Setup: Create source directory with a nested structure
            var srcDir = Path.Combine(_testBasePath, "src");
            var destDir = Path.Combine(_testBasePath, "dest");
            Directory.CreateDirectory(srcDir);

            File.WriteAllText(Path.Combine(srcDir, "file1.txt"), "content1");
            Directory.CreateDirectory(Path.Combine(srcDir, "subdir"));
            File.WriteAllText(Path.Combine(srcDir, "subdir", "file2.txt"), "content2");

            var copied = InvokeCopyDirectoryRecursive(srcDir, destDir);

            Assert.AreEqual(2, copied, "Should copy 2 files");
            Assert.IsTrue(File.Exists(Path.Combine(destDir, "file1.txt")), "file1.txt should be copied");
            Assert.IsTrue(File.Exists(Path.Combine(destDir, "subdir", "file2.txt")), "subdir/file2.txt should be copied");
        }

        [Test]
        public void CopyDirectoryRecursive_PreservesContent() {
            var srcDir = Path.Combine(_testBasePath, "src");
            var destDir = Path.Combine(_testBasePath, "dest");
            Directory.CreateDirectory(srcDir);

            const string testContent = "test content with special chars: @#$%";
            File.WriteAllText(Path.Combine(srcDir, "test.txt"), testContent);

            InvokeCopyDirectoryRecursive(srcDir, destDir);

            var copiedContent = File.ReadAllText(Path.Combine(destDir, "test.txt"));
            Assert.AreEqual(testContent, copiedContent, "File content should be preserved");
        }

        [Test]
        public void CopyDirectoryRecursive_CreatesDestinationDirectory() {
            var srcDir = Path.Combine(_testBasePath, "src");
            var destDir = Path.Combine(_testBasePath, "deep", "nested", "dest");
            Directory.CreateDirectory(srcDir);
            File.WriteAllText(Path.Combine(srcDir, "test.txt"), "content");

            Assert.IsFalse(Directory.Exists(destDir), "Destination should not exist initially");

            InvokeCopyDirectoryRecursive(srcDir, destDir);

            Assert.IsTrue(Directory.Exists(destDir), "Destination directory should be created");
        }

        [Test]
        public void CopyDirectoryRecursive_SkipsMetaFiles() {
            // .meta files are Unity import sidecars and must not be copied into StreamingAssets.
            var srcDir = Path.Combine(_testBasePath, "src");
            var destDir = Path.Combine(_testBasePath, "dest");
            Directory.CreateDirectory(srcDir);

            File.WriteAllText(Path.Combine(srcDir, "keep.png"), "image");
            File.WriteAllText(Path.Combine(srcDir, "keep.png.meta"), "meta");

            var copied = InvokeCopyDirectoryRecursive(srcDir, destDir);

            Assert.AreEqual(1, copied, "Should copy only the non-.meta file");
            Assert.IsTrue(File.Exists(Path.Combine(destDir, "keep.png")), "Asset file should be copied");
            Assert.IsFalse(File.Exists(Path.Combine(destDir, "keep.png.meta")), ".meta sidecar should be skipped");
        }
        // CommitAssets Tests (the multi-app bug, Discord 2026-09-14)

        string Dest => Path.Combine(_testBasePath, "dest");

        /// <summary>
        /// Two apps in one build, both of their assets in the player.
        ///
        /// The copy used to delete the shared destination before every runner, so
        /// with more than one app only the last one's assets survived. Red against
        /// that code: app A's file is gone by the time this asserts.
        /// </summary>
        [Test]
        public void CommitAssets_TwoRunners_BothSurvive() {
            Write(Path.Combine(_testBasePath, "appA"), "a.png", "A");
            Write(Path.Combine(_testBasePath, "appB"), Path.Combine("nested", "b.png"), "B");
            AddSource(Path.Combine(_testBasePath, "appA"), "AppA");
            AddSource(Path.Combine(_testBasePath, "appB"), "AppB");

            InvokeCommitAssets(Dest);

            Assert.IsTrue(File.Exists(Path.Combine(Dest, "a.png")), "AppA's asset was erased by AppB");
            Assert.IsTrue(File.Exists(Path.Combine(Dest, "nested", "b.png")), "AppB's asset is missing");
            Assert.AreEqual("A", File.ReadAllText(Path.Combine(Dest, "a.png")));
        }

        [Test]
        public void CommitAssets_SamePathFromTwoRunners_FailsNamingBoth() {
            Write(Path.Combine(_testBasePath, "appA"), Path.Combine("img", "logo.png"), "A");
            Write(Path.Combine(_testBasePath, "appB"), Path.Combine("img", "logo.png"), "B");
            AddSource(Path.Combine(_testBasePath, "appA"), "AppA");
            AddSource(Path.Combine(_testBasePath, "appB"), "AppB");

            var e = Assert.Throws<BuildFailedException>(() => InvokeCommitAssets(Dest));

            StringAssert.Contains("img/logo.png", e.Message);
            StringAssert.Contains("AppA", e.Message);
            StringAssert.Contains("AppB", e.Message);
        }

        /// <summary>
        /// Windows and macOS both resolve Logo.png and logo.png to one file, so a
        /// case-only difference is a collision there. Detecting it only on Linux
        /// would mean CI passing while every developer machine ships one app's
        /// texture under the other app's name.
        /// </summary>
        [Test]
        public void CommitAssets_CaseOnlyCollision_Fails() {
            Write(Path.Combine(_testBasePath, "appA"), "Logo.png", "A");
            Write(Path.Combine(_testBasePath, "appB"), "logo.png", "B");
            AddSource(Path.Combine(_testBasePath, "appA"), "AppA");
            AddSource(Path.Combine(_testBasePath, "appB"), "AppB");

            var e = Assert.Throws<BuildFailedException>(() => InvokeCommitAssets(Dest));

            StringAssert.Contains("differ only in case", e.Message);
        }

        /// <summary>
        /// An app deleted since the last build must take its files with it. A merge
        /// that never clears would keep shipping them in every build forever, which
        /// is the trap in simply removing the delete.
        /// </summary>
        [Test]
        public void CommitAssets_RunnerRemovedSinceLastBuild_LeavesNoStaleFile() {
            Write(Path.Combine(_testBasePath, "appA"), "a.png", "A");
            Write(Path.Combine(_testBasePath, "appB"), "b.png", "B");
            AddSource(Path.Combine(_testBasePath, "appA"), "AppA");
            AddSource(Path.Combine(_testBasePath, "appB"), "AppB");
            InvokeCommitAssets(Dest);
            Assert.IsTrue(File.Exists(Path.Combine(Dest, "b.png")), "setup failed");

            // AppB is gone from the project; build again.
            _assetSources.Clear();
            AddSource(Path.Combine(_testBasePath, "appA"), "AppA");
            InvokeCommitAssets(Dest);

            Assert.IsTrue(File.Exists(Path.Combine(Dest, "a.png")));
            Assert.IsFalse(File.Exists(Path.Combine(Dest, "b.png")),
                "a removed app's asset is still being shipped");
        }

        /// <summary>
        /// Nothing is deleted until the replacement is complete on disk, so a build
        /// that fails leaves the previous one's folder intact rather than a partial
        /// one that the next build would treat as real.
        /// </summary>
        [Test]
        public void CommitAssets_FailedBuild_LeavesThePreviousFolderIntact() {
            Write(Path.Combine(_testBasePath, "appA"), "a.png", "A");
            AddSource(Path.Combine(_testBasePath, "appA"), "AppA");
            InvokeCommitAssets(Dest);

            // Now a build that collides: it must not touch what is already there.
            Write(Path.Combine(_testBasePath, "appB"), "shared.png", "B");
            Write(Path.Combine(_testBasePath, "appC"), "shared.png", "C");
            _assetSources.Clear();
            AddSource(Path.Combine(_testBasePath, "appB"), "AppB");
            AddSource(Path.Combine(_testBasePath, "appC"), "AppC");
            Assert.Throws<BuildFailedException>(() => InvokeCommitAssets(Dest));

            Assert.IsTrue(File.Exists(Path.Combine(Dest, "a.png")),
                "the failed build destroyed the previous build's assets");
            Assert.AreEqual("A", File.ReadAllText(Path.Combine(Dest, "a.png")));
            Assert.IsFalse(Directory.Exists(Dest + ".staging"), "staging folder was left behind");
        }

        /// <summary>
        /// One app reached twice is not two apps disagreeing: two JSRunners can
        /// share a project folder, and a runner can sit in more than one build
        /// scene. Keying the collision on the runner name alone failed those builds
        /// outright, which would be a worse bug than the one being fixed.
        /// </summary>
        [Test]
        public void CommitAssets_SameSourceTwice_IsNotACollision() {
            Write(Path.Combine(_testBasePath, "app"), "a.png", "A");
            AddSource(Path.Combine(_testBasePath, "app"), "AppInSceneOne");
            AddSource(Path.Combine(_testBasePath, "app"), "AppInSceneTwo");

            Assert.DoesNotThrow(() => InvokeCommitAssets(Dest));
            Assert.IsTrue(File.Exists(Path.Combine(Dest, "a.png")));
        }

        /// <summary>
        /// A runner with no assets folder records no source, so it cannot erase
        /// the apps that do. Under the old code the survivor was "the last runner
        /// that HAS assets", which made the bug look intermittent: adding an
        /// asset-less app changed nothing, adding one with assets lost the others.
        /// </summary>
        [Test]
        public void CommitAssets_RunnerWithoutAssets_ErasesNothing() {
            Write(Path.Combine(_testBasePath, "appA"), "a.png", "A");
            AddSource(Path.Combine(_testBasePath, "appA"), "AppA");
            InvokeCommitAssets(Dest);

            // AppB ships no assets folder at all, so CopyAssets records no source
            // for it. The commit still runs, because the build had runners.
            InvokeCommitAssets(Dest);

            Assert.IsTrue(File.Exists(Path.Combine(Dest, "a.png")),
                "an app with no assets folder erased an app that has one");
        }

        /// <summary>
        /// Anything that goes wrong while replacing the folder has to stop the
        /// build, not just log.
        ///
        /// Unity aborts a build only for BuildFailedException; any other exception
        /// out of OnPreprocessBuild is an error line and the build carries on. On
        /// Windows a read only file in the destination made Directory.Delete throw,
        /// and the build then shipped the PREVIOUS build's assets under a green
        /// result. Found by a real Windows player build.
        ///
        /// The trigger is not portable, which is worth knowing: POSIX ties the
        /// right to delete a file to the DIRECTORY's permissions, so the same read
        /// only file is removed without complaint on macOS and Linux. So this
        /// asserts the thing that was actually changed, that a failure inside the
        /// commit surfaces as BuildFailedException, using a destination that
        /// cannot be created on any platform.
        /// </summary>
        [Test]
        public void CommitAssets_DestinationCannotBeReplaced_FailsTheBuild() {
            Write(Path.Combine(_testBasePath, "appA"), "a.png", "A");
            AddSource(Path.Combine(_testBasePath, "appA"), "AppA");

            // The destination's parent is a regular file, so neither it nor its
            // staging sibling can be made.
            var blocker = Path.Combine(_testBasePath, "blocker");
            File.WriteAllText(blocker, "not a directory");
            var impossible = Path.Combine(blocker, "assets");

            var e = Assert.Throws<BuildFailedException>(() => InvokeCommitAssets(impossible),
                "a destination that cannot be replaced must stop the build, not be logged past");
            StringAssert.Contains("Could not rebuild StreamingAssets/onejs/assets", e.Message);
        }

        /// <summary>
        /// A read only source asset must not leave a read only file in the
        /// destination.
        ///
        /// File.Copy keeps the attribute, and Windows will not delete a read only
        /// file, so the copy poisoned the NEXT build: its delete threw, and the
        /// cleanup in the catch threw too and replaced the BuildFailedException
        /// with something Unity does not abort for. Green build, previous build's
        /// assets, staging folder left under Assets. A Perforce workspace hit it
        /// every second build.
        ///
        /// Asserted on the attribute rather than on the failure, because the
        /// failure is Windows only: POSIX ties the right to delete to the
        /// directory, so a Mac deletes a read only file without complaint and
        /// could never show the bug. The attribute is observable everywhere.
        /// </summary>
        [Test]
        public void CommitAssets_ReadOnlySource_LeavesAWritableDestination() {
            var app = Path.Combine(_testBasePath, "app");
            Write(app, "a.png", "A");
            File.SetAttributes(Path.Combine(app, "a.png"), FileAttributes.ReadOnly);
            AddSource(app, "App");

            try {
                InvokeCommitAssets(Dest);

                var copied = Path.Combine(Dest, "a.png");
                Assert.IsTrue(File.Exists(copied));
                Assert.IsFalse(File.GetAttributes(copied).HasFlag(FileAttributes.ReadOnly),
                    "the destination copy is read only, so the next build cannot replace it on Windows");

                // And the next build must go through rather than throw.
                Assert.DoesNotThrow(() => InvokeCommitAssets(Dest));
            } finally {
                File.SetAttributes(Path.Combine(app, "a.png"), FileAttributes.Normal);
            }
        }

        /// <summary>
        /// A stale staging folder from an earlier failure is cleared even by a
        /// build that then fails on a collision.
        ///
        /// The collision throws while the plan is being built, before the staging
        /// block is reached, so clearing it there left one to outlive every
        /// collision build. It sits under Assets, so Unity imports it and a player
        /// built before anything cleared it would carry a duplicate of those files.
        /// </summary>
        [Test]
        public void CommitAssets_StaleStaging_IsClearedEvenWhenTheBuildCollides() {
            var staging = Dest + ".staging";
            Directory.CreateDirectory(staging);
            File.WriteAllText(Path.Combine(staging, "left-over.png"), "stale");

            Write(Path.Combine(_testBasePath, "appA"), Path.Combine("img", "logo.png"), "A");
            Write(Path.Combine(_testBasePath, "appB"), Path.Combine("img", "logo.png"), "B");
            AddSource(Path.Combine(_testBasePath, "appA"), "AppA");
            AddSource(Path.Combine(_testBasePath, "appB"), "AppB");

            Assert.Throws<BuildFailedException>(() => InvokeCommitAssets(Dest));
            Assert.IsFalse(Directory.Exists(staging),
                "a stale staging folder outlived a collision build and would ship in a later player");
        }

        [Test]
        public void CommitAssets_SkipsMetaFiles() {
            Write(Path.Combine(_testBasePath, "app"), "a.png", "A");
            Write(Path.Combine(_testBasePath, "app"), "a.png.meta", "meta");
            AddSource(Path.Combine(_testBasePath, "app"), "App");

            InvokeCommitAssets(Dest);

            Assert.IsTrue(File.Exists(Path.Combine(Dest, "a.png")));
            Assert.IsFalse(File.Exists(Path.Combine(Dest, "a.png.meta")));
        }

        // Assets in npm packages

        // An app laid out the way a JSRunner project is: its source dir is
        // {workingDir}/assets, and its packages sit in {workingDir}/node_modules.
        string App(string name) => Path.Combine(_testBasePath, name);
        string AppAssets(string name) => Path.Combine(App(name), "assets");
        string Modules(string name) => Path.Combine(App(name), "node_modules");

        void InvokeRecord(string workingDir, string runnerName, bool fromScene = true) {
            var record = typeof(JSRunnerBuildProcessor).GetMethod(
                "RecordAssetSource", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(record, "JSRunnerBuildProcessor.RecordAssetSource(string, string, bool) was not found via reflection.");
            record.Invoke(null, new object[] { workingDir, runnerName, fromScene });
        }

        /// <summary>
        /// A package's assets/@namespace/ folder ships under @namespace/, the
        /// path onejs-unity's loaders read in a build.
        ///
        /// onejs-unity's README has always promised this, and on a stock 3.9.2
        /// scaffold it never happened: only {workingDir}/assets was copied, so a
        /// package's art was missing from every player. Scoped packages count,
        /// and only @-prefixed folders do: the rest of a package's assets folder
        /// is not the convention and does not ship.
        /// </summary>
        [Test]
        public void CommitAssets_PackageNamespaces_ShipUnderTheirNamespace() {
            Write(AppAssets("app"), "logo.png", "app");
            Write(Modules("app"), Path.Combine("hud", "assets", "@hud", "map.jpg"), "map");
            Write(Modules("app"), Path.Combine("hud", "assets", "@hud", "icons", "a.png"), "icon");
            Write(Modules("app"), Path.Combine("hud", "assets", "loose.png"), "not the convention");
            Write(Modules("app"), Path.Combine("hud", "README.md"), "not an asset");
            Write(Modules("app"), Path.Combine("@scope", "kit", "assets", "@kit", "theme.json"), "{}");
            InvokeRecord(App("app"), "App");

            InvokeCommitAssets(Dest);

            Assert.AreEqual("app", File.ReadAllText(Path.Combine(Dest, "logo.png")));
            Assert.AreEqual("map", File.ReadAllText(Path.Combine(Dest, "@hud", "map.jpg")));
            Assert.IsTrue(File.Exists(Path.Combine(Dest, "@hud", "icons", "a.png")), "a nested package asset is missing");
            Assert.IsTrue(File.Exists(Path.Combine(Dest, "@kit", "theme.json")), "a scoped package's asset is missing");
            Assert.IsFalse(File.Exists(Path.Combine(Dest, "loose.png")), "a file outside an @namespace folder shipped");
            Assert.IsFalse(File.Exists(Path.Combine(Dest, "README.md")));
        }

        /// <summary>
        /// An app whose only assets come from a package is still an app that
        /// ships assets. The recorder used to stop at "no assets folder".
        /// </summary>
        [Test]
        public void CommitAssets_AppWithOnlyPackageAssets_IsRecordedAndShips() {
            Directory.CreateDirectory(App("app"));
            Write(Modules("app"), Path.Combine("hud", "assets", "@hud", "map.jpg"), "map");
            InvokeRecord(App("app"), "App");

            InvokeCommitAssets(Dest);

            Assert.IsTrue(File.Exists(Path.Combine(Dest, "@hud", "map.jpg")),
                "an app with package assets and no assets folder of its own shipped nothing");
        }

        /// <summary>
        /// An app that has its own assets/@namespace/ keeps the whole namespace:
        /// it is a copy the app made (fortnite-sample mirrors itself there) or a
        /// customisation, and onejs-unity's Editor resolver reads it first too.
        /// Merging file by file would ship a mix of two versions.
        /// </summary>
        [Test]
        public void CommitAssets_AppsOwnNamespace_WinsOverThePackage() {
            Write(AppAssets("app"), Path.Combine("@hud", "map.jpg"), "app's copy");
            Write(Modules("app"), Path.Combine("hud", "assets", "@hud", "map.jpg"), "package");
            Write(Modules("app"), Path.Combine("hud", "assets", "@hud", "extra.png"), "package only");
            InvokeRecord(App("app"), "App");

            Assert.DoesNotThrow(() => InvokeCommitAssets(Dest), "an app's own copy collided with its own package");

            Assert.AreEqual("app's copy", File.ReadAllText(Path.Combine(Dest, "@hud", "map.jpg")));
            Assert.IsFalse(File.Exists(Path.Combine(Dest, "@hud", "extra.png")),
                "the namespace was merged file by file instead of left to the app");
        }

        /// <summary>
        /// Two apps that install the same package reach the same files, which
        /// is one package twice rather than two apps disagreeing, so it ships
        /// once. The same path with different bytes (two versions) is still a
        /// collision: one app would read the other's file.
        /// </summary>
        [Test]
        public void CommitAssets_SamePackageInTwoApps_SharesOnlyWhenIdentical() {
            Write(Modules("appA"), Path.Combine("hud", "assets", "@hud", "map.jpg"), "v1");
            Write(Modules("appB"), Path.Combine("hud", "assets", "@hud", "map.jpg"), "v1");
            InvokeRecord(App("appA"), "AppA");
            InvokeRecord(App("appB"), "AppB");
            Assert.DoesNotThrow(() => InvokeCommitAssets(Dest), "the same package in two apps failed the build");
            Assert.AreEqual("v1", File.ReadAllText(Path.Combine(Dest, "@hud", "map.jpg")));

            Write(Modules("appB"), Path.Combine("hud", "assets", "@hud", "map.jpg"), "v2");
            var e = Assert.Throws<BuildFailedException>(() => InvokeCommitAssets(Dest));
            StringAssert.Contains("@hud/map.jpg", e.Message);
            StringAssert.Contains("install the same version", e.Message);
        }

        void InvokeRecordBundle(string workingDir, string bundlePath) {
            var record = typeof(JSRunnerBuildProcessor).GetMethod(
                "RecordShippedBundle", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(record, "JSRunnerBuildProcessor.RecordShippedBundle(string, string) was not found via reflection.");
            record.Invoke(null, new object[] { workingDir, bundlePath });
        }

        string Bundle(string name, string text) {
            var path = Path.Combine(_testBasePath, name + ".app.js.txt");
            File.WriteAllText(path, text);
            return path;
        }

        /// <summary>
        /// A package's namespace ships only when the app's bundle names it. The OneJS
        /// template installed ojplay, so every player carried its 6 MB of WebAssembly
        /// whether the app imported oj or not; ojplay fetches it from one literal,
        /// "@ojplay/wasm/", which an app that reaches it has in its bundle.
        /// </summary>
        [Test]
        public void CommitAssets_PackageNamespace_ShipsOnlyWhenTheBundleNamesIt() {
            Write(Modules("app"), Path.Combine("hud", "assets", "@hud", "map.jpg"), "map");
            Write(Modules("app"), Path.Combine("ojplay", "assets", "@ojplay", "wasm", "rapier3d.wasm"), "wasm");
            InvokeRecord(App("app"), "App");
            InvokeRecordBundle(App("app"), Bundle("app", "var a = loadImage(\"@hud/map.jpg\");"));

            InvokeCommitAssets(Dest);

            Assert.IsTrue(File.Exists(Path.Combine(Dest, "@hud", "map.jpg")), "a namespace the bundle names did not ship");
            Assert.IsFalse(Directory.Exists(Path.Combine(Dest, "@ojplay")), "a namespace no bundle names shipped");
        }

        /// <summary>
        /// One app folder can have several runners, each with its own bundle; a
        /// namespace any of them names ships. A runner whose bundle cannot be read
        /// makes the app ship every namespace, since what it loads is unknown.
        /// </summary>
        [Test]
        public void CommitAssets_PackageNamespace_AnyRunnersBundleKeepsIt_AndAnUnreadableOneKeepsAll() {
            Write(Modules("app"), Path.Combine("hud", "assets", "@hud", "map.jpg"), "map");
            Write(Modules("app"), Path.Combine("ojplay", "assets", "@ojplay", "wasm", "rapier3d.wasm"), "wasm");
            InvokeRecord(App("app"), "App");
            InvokeRecordBundle(App("app"), Bundle("a", "no assets here"));
            InvokeRecordBundle(App("app"), Bundle("b", "fetch(`${s}/onejs/assets/@ojplay/wasm/${f}`)"));

            InvokeCommitAssets(Dest);

            Assert.IsTrue(File.Exists(Path.Combine(Dest, "@ojplay", "wasm", "rapier3d.wasm")), "the second runner's namespace did not ship");
            Assert.IsFalse(Directory.Exists(Path.Combine(Dest, "@hud")), "a namespace neither bundle names shipped");

            InvokeRecordBundle(App("app"), Path.Combine(_testBasePath, "missing.app.js.txt"));
            InvokeCommitAssets(Dest);

            Assert.IsTrue(File.Exists(Path.Combine(Dest, "@hud", "map.jpg")), "an unreadable bundle did not make the app ship every namespace");
        }

    }
}
