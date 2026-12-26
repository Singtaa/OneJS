using System.IO;
using System.Linq;
using NUnit.Framework;
using OneJS.CustomStyleSheets;
using OneJS.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace OneJS.Tests.Editor {
    /// <summary>
    /// What a player build writes for its apps' style sheets. That the player finds
    /// and applies them is PrecompiledStylesPlaymodeTests; that a real build passes
    /// the texts on is the container's Tools/precompiled-styles.
    /// </summary>
    [TestFixture]
    public class PrecompiledStylesBuilderTests {
        const string Card = ".card { width: 40px; color: rgb(255, 0, 0); }\n.card:hover > .title { font-size: 20px; }";
        const string Token = ":root { --gap: 4px; }\n.row { padding: var(--gap); }";

        const string Generated = "Assets/OneJS.Generated";

        string[] _before;

        [SetUp]
        public void SetUp() {
            PrecompiledStylesBuilder.Remove();
            _before = Tree();
        }

        [TearDown]
        public void TearDown() {
            PrecompiledStylesBuilder.Remove();
            CollectionAssert.AreEqual(_before, Tree(), "a build has to leave the project as it found it");
        }

        /// <summary>Every file and folder of OneJS.Generated, the .meta files and its own included.</summary>
        static string[] Tree() => Directory.GetFileSystemEntries("Assets", "OneJS.Generated*")
            .Concat(Directory.Exists(Generated)
                ? Directory.GetFileSystemEntries(Generated, "*", SearchOption.AllDirectories)
                : new string[0])
            .Select(p => p.Replace('\\', '/')).OrderBy(p => p, System.StringComparer.Ordinal).ToArray();

        static PrecompiledStyles Written() {
            // Read back from disk, since that is what a build packs.
            Resources.UnloadUnusedAssets();
            AssetDatabase.ImportAsset(PrecompiledStylesBuilder.AssetPath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            return AssetDatabase.LoadAssetAtPath<PrecompiledStyles>(PrecompiledStylesBuilder.AssetPath);
        }

        [Test]
        public void EachTextIsOneSheet_FoundByItsText_AndTheSameAsCompilingIt() {
            Assert.AreEqual(2, PrecompiledStylesBuilder.Write(new[] { Card, Token, Card }));
            var styles = Written();
            foreach (var text in new[] { Card, Token }) {
                var sheet = styles.Find(text);
                Assert.IsNotNull(sheet, text);
                var fresh = ScriptableObject.CreateInstance<StyleSheet>();
                new UssCompiler().Compile(fresh, text);
                fresh.name = sheet.name;
                Assert.AreEqual(EditorJsonUtility.ToJson(fresh), EditorJsonUtility.ToJson(sheet));
                Object.DestroyImmediate(fresh);
            }
            Assert.IsNull(styles.Find(Card + " "), "a text that differs by a space is another sheet");
        }

        [Test]
        public void ASheetThatLoadsAFileIsLeftToThePlayer() {
            const string withFile = ".a { background-image: url(\"art/a.png\"); }";
            Assert.AreEqual(1, PrecompiledStylesBuilder.Write(new[] { Card, withFile }));
            Assert.IsNull(Written().Find(withFile));
        }

        [Test]
        public void ABuildWithNothingToCompileLeavesNoAsset_NotEvenTheLastOnes() {
            PrecompiledStylesBuilder.Write(new[] { Card });
            Assert.IsTrue(File.Exists(PrecompiledStylesBuilder.AssetPath));
            Assert.AreEqual(0, PrecompiledStylesBuilder.Write(new string[0]));
            Assert.IsFalse(File.Exists(PrecompiledStylesBuilder.AssetPath));
        }

        // A project can keep the folder's .meta in git and not the folder: Unity then
        // makes the folder, empty, on every fresh checkout.
        [Test]
        public void AnEmptyFolderTheProjectHadStays() {
            const string resources = Generated + "/Resources";
            var made = new[] { Generated, resources }.Where(d => !AssetDatabase.IsValidFolder(d)).ToArray();
            foreach (var dir in made) AssetDatabase.CreateFolder(Path.GetDirectoryName(dir).Replace('\\', '/'), Path.GetFileName(dir));
            try {
                var before = Tree();
                PrecompiledStylesBuilder.Write(new[] { Card });
                PrecompiledStylesBuilder.Remove();
                CollectionAssert.AreEqual(before, Tree());
            } finally {
                if (made.Length > 0) AssetDatabase.DeleteAsset(made[0]);
            }
        }

        [Test]
        public void ReadsTheTextsAnAppsBuildListed() {
            var file = Path.GetTempFileName();
            try {
                File.WriteAllText(file, "{\"uss\":\".a {\\r\\n  color: red;\\n}\"}\n{\"uss\":\".b { content: \\\"\\\\u00e9\\\\\\\\\\\"; }\"}\n");
                CollectionAssert.AreEqual(new[] { ".a {\r\n  color: red;\n}", ".b { content: \"\\u00e9\\\\\"; }" },
                    PrecompiledStylesBuilder.ReadManifest(file));
                File.Delete(file);
                Assert.IsFalse(PrecompiledStylesBuilder.ReadManifest(file).Any(), "an older onejs-unity lists nothing");
            } finally {
                File.Delete(file);
            }
        }
    }
}
