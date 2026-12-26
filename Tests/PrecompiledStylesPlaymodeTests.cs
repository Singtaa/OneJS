using System.Collections;
using NUnit.Framework;
using OneJS.CustomStyleSheets;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace OneJS.Tests {
    /// <summary>
    /// A player whose build compiled a sheet ahead of time puts that sheet on the
    /// panel, and everything else about compileStyleSheet() stays as it was. The
    /// sheets belong to the build's asset, so no path may destroy one: the app
    /// would lose its styles the next time it asks for them.
    /// </summary>
    [TestFixture]
    public class PrecompiledStylesPlaymodeTests {
        const string Red = ".box { width: 40px; background-color: rgb(255, 0, 0); }";
        const string Blue = ".box { width: 70px; background-color: rgb(0, 0, 255); }";

        PanelHost _host;
        QuickJSUIBridge _bridge;
        PrecompiledStyles _shipped;
        StyleSheet _red;

        [UnitySetUp]
        public IEnumerator SetUp() {
            _host = PanelHost.Create(100, 100, "PrecompiledStylesHost");
            _host.root.Add(new VisualElement());
            _host.root[0].AddToClassList("box");
            yield return null;
            _red = ScriptableObject.CreateInstance<StyleSheet>();
            new UssCompiler().Compile(_red, Red);
            _shipped = ScriptableObject.CreateInstance<PrecompiledStyles>();
            _shipped.SetEntries(new[] { new PrecompiledStyles.Entry { key = UssCompiler.KeyOf(Red), sheet = _red } });
            PrecompiledStyles.Shipped = _shipped;
            _bridge = new QuickJSUIBridge(_host.root);
        }

        [UnityTearDown]
        public IEnumerator TearDown() {
            PrecompiledStyles.Shipped = null;
            _bridge?.Dispose();
            _host?.Destroy();
            Object.DestroyImmediate(_shipped);
            if (_red != null) Object.DestroyImmediate(_red);
            QuickJSNative.ClearAllHandles();
            yield return null;
        }

        bool OnRoot(StyleSheet sheet) => _host.root.styleSheets.Contains(sheet);

        [UnityTest]
        public IEnumerator ATextTheBuildCompiledUsesItsSheet_AndStylesThePanel() {
            // The way an app asks for it, through the global JsHost sets up.
            var handle = QuickJSNative.RegisterObject(_bridge);
            _bridge.Eval($"globalThis.__bridge = __csHelpers.wrapObject('QuickJSUIBridge', {handle})");
            Assert.IsTrue(_bridge.Eval("compileStyleSheet(" + Quote(Red) + ", 'app.uss')") == "true");
            Assert.IsTrue(OnRoot(_red));
            yield return null;
            yield return null;
            Assert.AreEqual(40f, _host.root[0].resolvedStyle.width, 0.5f);
        }

        [UnityTest]
        public IEnumerator ATextTheBuildDidNotCompileIsCompiled() {
            Assert.IsTrue(_bridge.CompileStyleSheet(Blue, "app.uss"));
            Assert.IsFalse(OnRoot(_red));
            yield return null;
            yield return null;
            Assert.AreEqual(70f, _host.root[0].resolvedStyle.width, 0.5f);
        }

        [Test]
        public void ReplacingRemovingAndClearingNeverDestroyTheBuildsSheet() {
            _bridge.CompileStyleSheet(Red, "app.uss");
            _bridge.CompileStyleSheet(Blue, "app.uss");
            Assert.IsFalse(OnRoot(_red));
            Assert.IsTrue(_red != null, "replaced");

            _bridge.CompileStyleSheet(Red, "app.uss");
            Assert.IsTrue(OnRoot(_red), "the sheet has to come back after it was replaced");
            Assert.AreEqual(1, _host.root.styleSheets.count);
            Assert.IsTrue(_bridge.RemoveStyleSheet("app.uss"));
            Assert.IsTrue(_red != null, "removed");

            _bridge.CompileStyleSheet(Red, "app.uss");
            Assert.AreEqual(1, _bridge.ClearStyleSheets());
            Assert.IsTrue(_red != null, "cleared");
            Assert.AreEqual(0, _host.root.styleSheets.count);
        }

        [Test]
        public void TheSameTextUnderTwoNamesIsTwoSheets() {
            _bridge.CompileStyleSheet(Red, "a.uss");
            _bridge.CompileStyleSheet(Red, "b.uss");
            Assert.AreEqual(2, _host.root.styleSheets.count);
            _bridge.RemoveStyleSheet("a.uss");
            Assert.AreEqual(1, _host.root.styleSheets.count);
            _bridge.RemoveStyleSheet("b.uss");
            Assert.AreEqual(0, _host.root.styleSheets.count);
            Assert.IsTrue(_red != null);
        }

        static string Quote(string text) => "'" + text.Replace("'", "\\'") + "'";
    }
}
