using System.Collections;
using NUnit.Framework;
using OneJS.CustomStyleSheets;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace OneJS.Tests {
    /// <summary>
    /// A sheet the runtime UssCompiler built, on a real panel. Unity 6.7 checks a
    /// sheet's serialization layout stamp the first time a panel matches against it
    /// and logs "imported with an older serialization layout (stamp 0)" for one that
    /// has none, so every Tailwind, CSS module and compileStyleSheet sheet logged an
    /// error on load (Singtaa/OneJS#166). Earlier versions have no check, and the
    /// test holds there too.
    /// </summary>
    public class RuntimeSheetLayoutPlaymodeTests {
        GameObject _go;
        PanelSettings _panelSettings;
        StyleSheet _sheet;
        VisualElement _root;

        [UnitySetUp]
        public IEnumerator SetUp() {
            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            _go = new GameObject("RuntimeSheetLayoutHost");
            var doc = _go.AddComponent<UIDocument>();
            doc.panelSettings = _panelSettings;
            yield return null;
            _root = doc.rootVisualElement;
        }

        [UnityTearDown]
        public IEnumerator TearDown() {
            Object.Destroy(_go);
            Object.Destroy(_panelSettings);
            if (_sheet != null) Object.Destroy(_sheet);
            yield return null;
        }

        [UnityTest]
        public IEnumerator CompiledSheet_AppliesAndLogsNothing() {
            _sheet = ScriptableObject.CreateInstance<StyleSheet>();
            _sheet.name = "runtime-layout-probe";
            new UssCompiler().Compile(_sheet, ".probe { width: 37px; height: 11px; }");
            _root.styleSheets.Add(_sheet);

            var el = new VisualElement();
            el.AddToClassList("probe");
            _root.Add(el);
            yield return null;
            yield return null;

            LogAssert.NoUnexpectedReceived();
            // Within a pixel: the panel snaps to physical pixels at its scale.
            Assert.AreEqual(37f, el.resolvedStyle.width, 1f, "the sheet's rule did not apply");
            Assert.AreEqual(11f, el.resolvedStyle.height, 1f, "the sheet's rule did not apply");
        }
    }
}
