using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace OneJS.Tests {
    /// <summary>
    /// ScrollViews under a wheel and a trackpad: how far they go, how a notch glides, and who gives way to whom.
    /// Events are read as a web page's, one tick for 4 px, so the numbers are the same on every machine.
    /// </summary>
    [TestFixture]
    [Category("RequiresGraphics")]
    public class WheelScrollPlaymodeTests {
        const float Notch = 4f;

        GameObject _go;
        PanelSettings _panelSettings;
        QuickJSUIBridge _bridge;
        VisualElement _root;

        [UnitySetUp]
        public IEnumerator SetUp() {
            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            _panelSettings.themeStyleSheet = AssetDatabase.LoadAssetAtPath<ThemeStyleSheet>(
                "Assets/UI Toolkit/UnityThemes/UnityDefaultRuntimeTheme.tss");
            _panelSettings.scaleMode = PanelScaleMode.ConstantPixelSize;
            _go = new GameObject("WheelScrollTestHost");
            var document = _go.AddComponent<UIDocument>();
            document.panelSettings = _panelSettings;
            yield return null;
            _root = document.rootVisualElement;
            _bridge = new QuickJSUIBridge(_root);
            WheelScroll.Reader = new WheelReader();
            Page(0f, true);
        }

        [UnityTearDown]
        public IEnumerator TearDown() {
            WheelScroll.Enabled = true;
            WheelScroll.Reader = new WheelReader();
            _bridge?.Dispose();
            Object.Destroy(_go);
            Object.Destroy(_panelSettings);
            QuickJSNative.ClearAllHandles();
            yield return null;
        }

        static void Page(float owedY, bool notched) => WheelScroll.ReportPage(0f, owedY, Notch, 1f, notched);

        // Sends what the page's listener does for this many pixels, whole notches of them.
        void Wheel(VisualElement target, float pixels, float pixelsX = 0f, EventModifiers modifiers = EventModifiers.None) {
            var delta = new Vector2(pixelsX, pixels) / Notch * WheelEvent.scrollDeltaPerTick;
            using var e = WheelEvent.GetPooled(new Event { type = EventType.ScrollWheel, delta = delta, modifiers = modifiers });
            e.target = target;
            _root.SendEvent(e);
        }

        static VisualElement Block(float width, float height) =>
            new VisualElement { style = { width = width, height = height, flexShrink = 0 } };

        static ScrollView View(float width, float height, ScrollViewMode mode = ScrollViewMode.Vertical) =>
            new ScrollView(mode) { style = { width = width, height = height, flexGrow = 0, flexShrink = 0 } };

        static IEnumerator Laid(params Scroller[] scrollers) {
            for (int i = 0; i < 120 && scrollers.Any(s => !(s.highValue > 0f && s.highValue < 1e6f)); i++) yield return null;
            if (scrollers.Any(s => !(s.highValue > 0f && s.highValue < 1e6f)))
                Assert.Ignore("Panel never resolved layout (headless, no graphics device).");
        }

        static IEnumerator Frames(int count) {
            for (int i = 0; i < count; i++) yield return null;
        }

        static IEnumerator Settle(ScrollView view) {
            double end = Time.realtimeSinceStartupAsDouble + 1.0;
            float last = float.NaN;
            for (int still = 0; still < 10 && Time.realtimeSinceStartupAsDouble < end;) {
                yield return null;
                still = view.scrollOffset.y == last ? still + 1 : 0;
                last = view.scrollOffset.y;
            }
        }

        [UnityTest]
        public IEnumerator Trackpad_MovesThePixelsAsked_AtOnce_AtAnyPanelScale([Values(1f, 2f)] float scale) {
            _panelSettings.scale = scale;
            var view = View(200, 100);
            var content = Block(100, 2000);
            view.Add(content);
            _root.Add(view);
            yield return Laid(view.verticalScroller);

            Page(-3f, false); // one pixel, sent as a notch
            Wheel(content, 4f);
            Assert.AreEqual(1f / scale, view.scrollOffset.y, 0.01f, "the view's first event");
            Page(-1f, false); // 42 more, sent as 10 notches
            Wheel(content, 40f);
            Assert.AreEqual(43f / scale, view.scrollOffset.y, 0.01f);
        }

        [UnityTest]
        public IEnumerator Trackpad_TravelBetweenNotches_ArrivesTheNextFrame() {
            var view = View(200, 100);
            var content = Block(100, 2000);
            view.Add(content);
            _root.Add(view);
            yield return Laid(view.verticalScroller);

            Page(-3f, false);
            Wheel(content, 8f);
            Page(-1f, false); // 2 px more, inside the notch already sent, so no event follows
            yield return Frames(2);
            Assert.AreEqual(7f, view.scrollOffset.y, 0.01f);
        }

        [UnityTest]
        public IEnumerator Notch_GlidesToAHundredPixels_AndTheNextAddsToIt() {
            var view = View(200, 100);
            var content = Block(100, 2000);
            view.Add(content);
            _root.Add(view);
            yield return Laid(view.verticalScroller);

            Wheel(content, 100f);
            Assert.AreEqual(0f, view.scrollOffset.y, "a notch does not jump");
            yield return null;
            yield return null;
            Assert.That(view.scrollOffset.y, Is.GreaterThan(0f).And.LessThanOrEqualTo(100f));
            Wheel(content, 100f);
            yield return Settle(view);
            Assert.AreEqual(200f, view.scrollOffset.y, 0.01f);
        }

        [UnityTest]
        public IEnumerator Glide_GivesWay_ToAScrollFromAnywhereElse() {
            var view = View(200, 100);
            var content = Block(100, 2000);
            view.Add(content);
            _root.Add(view);
            yield return Laid(view.verticalScroller);

            Wheel(content, 100f);
            view.scrollOffset = new Vector2(0f, 500f);
            yield return Settle(view);
            Assert.AreEqual(500f, view.scrollOffset.y, 0.01f);

            Wheel(content, 100f);
            view.verticalScroller.value = 900f; // as a drag of the scrollbar sets it
            yield return Settle(view);
            Assert.AreEqual(900f, view.scrollOffset.y, 0.01f);
        }

        [UnityTest]
        public IEnumerator OwnSize_AndEnabledFalse_KeepUnitysStep() {
            var view = View(200, 100);
            var content = Block(100, 2000);
            view.Add(content);
            _root.Add(view);
            yield return Laid(view.verticalScroller);

            view.mouseWheelScrollSize = 6f;
            Wheel(content, Notch);
            Assert.AreEqual(18f, view.scrollOffset.y, 0.01f, "one tick of 3 at size 6");
            Assert.AreEqual(6f, view.mouseWheelScrollSize);

            view.scrollOffset = Vector2.zero;
            view.mouseWheelScrollSize = 18f;
            WheelScroll.Enabled = false;
            Wheel(content, Notch);
            Assert.AreEqual(54f, view.scrollOffset.y, 0.01f, "one tick of 3 at size 18");
        }

        [UnityTest]
        public IEnumerator NestedView_AtItsEnd_HandsOverToItsParent() {
            var outer = View(200, 100);
            var inner = View(150, 80);
            var content = Block(100, 400);
            inner.Add(content);
            outer.Add(inner);
            outer.Add(Block(100, 1000));
            _root.Add(outer);
            yield return Laid(outer.verticalScroller, inner.verticalScroller);

            Page(0f, false);
            Wheel(content, 40f);
            Assert.AreEqual(40f, inner.scrollOffset.y, 0.01f);
            Assert.AreEqual(0f, outer.scrollOffset.y);

            inner.scrollOffset = new Vector2(0f, inner.verticalScroller.highValue);
            Wheel(content, 40f);
            Assert.AreEqual(40f, outer.scrollOffset.y, 0.01f);
            Assert.AreEqual(18f, inner.mouseWheelScrollSize, "handing over leaves the view as it was");
        }

        [UnityTest]
        public IEnumerator SidewaysView_InAPage_LeavesTheUprightWheelToThePage() {
            var page = View(200, 100);
            var row = View(150, 60, ScrollViewMode.Horizontal);
            var content = Block(1000, 40);
            row.Add(content);
            page.Add(row);
            page.Add(Block(100, 1000));
            _root.Add(page);
            yield return Laid(page.verticalScroller, row.horizontalScroller);

            Page(0f, false);
            Wheel(content, 40f);
            Assert.AreEqual(0f, row.scrollOffset.x);
            Assert.AreEqual(40f, page.scrollOffset.y, 0.01f);

            Wheel(content, 0f, 40f);
            Assert.AreEqual(40f, row.scrollOffset.x, 0.01f, "a sideways move is the row's");
            Wheel(content, 40f, 0f, EventModifiers.Shift);
            Assert.AreEqual(80f, row.scrollOffset.x, 0.01f, "and so is a wheel with Shift held");
            Assert.AreEqual(40f, page.scrollOffset.y, 0.01f);
        }

        [UnityTest]
        public IEnumerator DiagonalMove_ScrollsBothWays() {
            var view = View(200, 100, ScrollViewMode.VerticalAndHorizontal);
            var content = Block(1000, 1000);
            view.Add(content);
            _root.Add(view);
            yield return Laid(view.verticalScroller, view.horizontalScroller);

            Page(0f, false);
            Wheel(content, 40f, 20f);
            yield return Frames(2);
            Assert.AreEqual(20f, view.scrollOffset.x, 0.01f);
            Assert.AreEqual(40f, view.scrollOffset.y, 0.01f);
        }

        [UnityTest]
        public IEnumerator ListView_ScrollsThePixelsAsked_AndBindsTheRowsItReaches() {
            int highest = -1;
            var list = new ListView(Enumerable.Range(0, 1000).ToList(), 20f, () => new Label(), (_, i) => highest = Mathf.Max(highest, i));
            list.style.width = 200;
            list.style.height = 100;
            _root.Add(list);
            var view = list.Q<ScrollView>();
            yield return Laid(view.verticalScroller);

            Wheel(view.contentContainer, 1000f);
            yield return Settle(view);
            Assert.AreEqual(1000f, view.scrollOffset.y, 0.01f);
            Assert.That(highest, Is.GreaterThanOrEqualTo(54));
        }

        [UnityTest]
        public IEnumerator ElementInside_ThatStopsTheEvent_KeepsIt() {
            var view = View(200, 100);
            var content = Block(100, 2000);
            view.Add(content);
            _root.Add(view);
            int seen = 0;
            content.RegisterCallback<WheelEvent>(e => {
                seen++;
                e.StopPropagation();
            });
            yield return Laid(view.verticalScroller);

            Page(0f, false);
            Wheel(content, 40f);
            yield return Frames(2);
            Assert.AreEqual(1, seen, "the view's first event is sent twice but heard once");
            Assert.AreEqual(0f, view.scrollOffset.y);
        }

        [UnityTest]
        public IEnumerator ThePagesListener_ReachesReportPage() {
            _bridge.Eval("CS.OneJS.WheelScroll.ReportPage(1.5, -2, 4, 2, true)");
            var pixels = WheelScroll.Reader.Read(new Vector2(0f, 1f), out bool notched);
            Assert.AreEqual(new Vector2(3f, 4f), pixels);
            Assert.IsTrue(notched);
            yield return null;
        }
    }
}
