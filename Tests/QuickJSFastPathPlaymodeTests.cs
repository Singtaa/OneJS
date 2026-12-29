using System;
using System.Collections;
using System.Diagnostics;
using NUnit.Framework;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Debug = UnityEngine.Debug;

namespace OneJS.Tests {
    /// <summary>
    /// Playmode tests for QuickJS zero-allocation fast path interop.
    /// Tests correctness, allocation behavior, and performance.
    /// </summary>
    [TestFixture]
    public class QuickJSFastPathPlaymodeTests {
        QuickJSContext _ctx;

        [UnitySetUp]
        public IEnumerator SetUp() {
            _ctx = new QuickJSContext();
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDown() {
            _ctx?.Dispose();
            _ctx = null;
            QuickJSNative.ClearAllHandles();
            yield return null;
        }

        // Correctness Tests

        [UnityTest]
        public IEnumerator FastPath_Count_GreaterThanZero() {
            // Trigger initialization
            _ctx.Eval("CS.UnityEngine.Time.deltaTime");
            Assert.Greater(QuickJSNative.FastPath.Count, 0);
            yield return null;
        }

        [UnityTest]
        public IEnumerator FastPath_TimeDeltaTime_ReturnsNonNegativeFloat() {
            var result = _ctx.Eval("CS.UnityEngine.Time.deltaTime");
            Assert.IsTrue(float.TryParse(result, out var dt) && dt >= 0, $"Expected non-negative float, got: {result}");
            yield return null;
        }

        [UnityTest]
        public IEnumerator FastPath_TimeFrameCount_ReturnsNonNegativeInt() {
            var result = _ctx.Eval("CS.UnityEngine.Time.frameCount");
            Assert.IsTrue(int.TryParse(result, out var fc) && fc >= 0, $"Expected non-negative int, got: {result}");
            yield return null;
        }

        [UnityTest]
        public IEnumerator FastPath_TimeTimeScale_GetSetWorks() {
            float original = Time.timeScale;
            try {
                _ctx.Eval("CS.UnityEngine.Time.timeScale = 0.5");
                Assert.AreEqual(0.5f, Time.timeScale, 0.001f);
            } finally {
                Time.timeScale = original;
            }
            yield return null;
        }

        [UnityTest]
        public IEnumerator FastPath_TransformPosition_SetWorks() {
            _ctx.Eval(@"
                var go = new CS.UnityEngine.GameObject('FastPathPosTest');
                go.transform.position = { x: 11, y: 22, z: 33 };
            ");

            var go = GameObject.Find("FastPathPosTest");
            Assert.IsNotNull(go);

            var pos = go.transform.position;
            Assert.AreEqual(11f, pos.x, 0.01f);
            Assert.AreEqual(22f, pos.y, 0.01f);
            Assert.AreEqual(33f, pos.z, 0.01f);

            UnityEngine.Object.Destroy(go);
            yield return null;
        }

        [UnityTest]
        public IEnumerator FastPath_TransformLocalScale_SetWorks() {
            _ctx.Eval(@"
                var go = new CS.UnityEngine.GameObject('FastPathScaleTest');
                go.transform.localScale = { x: 2, y: 3, z: 4 };
            ");

            var go = GameObject.Find("FastPathScaleTest");
            Assert.IsNotNull(go);

            var scale = go.transform.localScale;
            Assert.AreEqual(2f, scale.x, 0.01f);
            Assert.AreEqual(3f, scale.y, 0.01f);
            Assert.AreEqual(4f, scale.z, 0.01f);

            UnityEngine.Object.Destroy(go);
            yield return null;
        }

        [UnityTest]
        public IEnumerator FastPath_GameObjectName_GetWorks() {
            var result = _ctx.Eval(@"
                var go = new CS.UnityEngine.GameObject('NameTest');
                var name = go.name;
                CS.UnityEngine.Object.Destroy(go);
                name;
            ");
            Assert.AreEqual("NameTest", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator FastPath_GameObjectSetActive_Works() {
            _ctx.Eval(@"
                var go = new CS.UnityEngine.GameObject('ActiveTest');
                go.SetActive(false);
                globalThis.__activeGo = go;
            ");

            var result = _ctx.Eval("globalThis.__activeGo.activeSelf");
            Assert.AreEqual("false", result);

            _ctx.Eval("CS.UnityEngine.Object.Destroy(globalThis.__activeGo)");
            yield return null;
        }

        // Fast Constructor Tests
        // `new CS.UnityEngine.Vector2/3/4/Color/Quaternion(...)` build via the
        // zero-alloc ctor fast path. Returns surface as {x,y,z(,w)} in JS, matching
        // the reflection ctor path exactly.

        [UnityTest]
        public IEnumerator FastCtor_Vector2_ReturnsComponents() {
            var x = _ctx.Eval("new CS.UnityEngine.Vector2(3, 4).x");
            var y = _ctx.Eval("new CS.UnityEngine.Vector2(3, 4).y");
            Assert.IsTrue(float.TryParse(x, out var fx) && Mathf.Approximately(fx, 3f), $"x={x}");
            Assert.IsTrue(float.TryParse(y, out var fy) && Mathf.Approximately(fy, 4f), $"y={y}");
            yield return null;
        }

        [UnityTest]
        public IEnumerator FastCtor_Vector3_TwoArg_ZeroFillsZ() {
            var z = _ctx.Eval("new CS.UnityEngine.Vector3(5, 6).z");
            Assert.IsTrue(float.TryParse(z, out var fz) && Mathf.Approximately(fz, 0f), $"z={z}");
            yield return null;
        }

        /*
         * A Color crosses to JS packed as a Vector4 with a "color" type hint,
         * and the reader names the members r, g, b, a from that hint. No writer
         * set the hint, so every Color read as {x, y, z, w} and `color.r` was
         * undefined; the round trip back into C# still worked, and the tests
         * here asserted `.z` and `.w`, so nothing noticed. From a report.
         *
         * One test per writer: the fast ctor, reflection dispatch (a static
         * property and a static method), a callback argument, and a zero-alloc
         * binding.
         */
        [UnityTest]
        public IEnumerator FastCtor_Color_FourArg_ReadsRGBA() {
            AssertColor("new CS.UnityEngine.Color(0.25, 0.5, 0.75, 0.125)", 0.25f, 0.5f, 0.75f, 0.125f);
            yield return null;
        }

        [UnityTest]
        public IEnumerator FastCtor_Color_ThreeArg_DefaultsAlphaToOne() {
            AssertColor("new CS.UnityEngine.Color(0.1, 0.2, 0.3)", 0.1f, 0.2f, 0.3f, 1f);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Color_StaticProperty_ReadsRGBA() {
            AssertColor("CS.UnityEngine.Color.red", 1f, 0f, 0f, 1f);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Color_StaticMethod_ReadsRGBA() {
            AssertColor("CS.UnityEngine.Color.Lerp(CS.UnityEngine.Color.red, CS.UnityEngine.Color.blue, 0.5)", 0.5f, 0f, 0.5f, 1f);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Color_CallbackArgument_ReadsRGBA() {
            var handle = int.Parse(_ctx.Eval("__registerCallback(function(c) { return [c.r, c.g, c.b, c.a].join(','); });"));
            var result = _ctx.InvokeCallback(handle, new Color(0.25f, 0.5f, 0.75f, 0.125f));
            Assert.AreEqual("0.25,0.5,0.75,0.125", result as string);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Color_ZeroAllocBinding_ReadsRGBA() {
            int id = QuickJSNative.Bind<Color>(() => new Color(0.3f, 0.6f, 0.9f, 0.5f));
            try {
                AssertColor($"__zaInvoke0({id})", 0.3f, 0.6f, 0.9f, 0.5f);
            } finally {
                QuickJSNative.UnregisterZeroAllocBinding(id);
            }
            yield return null;
        }

        /*
         * A zero-alloc result's string and typeHint buffers are C#-allocated and
         * freed by the native route once the value is copied into JS. These pin
         * that the copy happens before the free: a string result reads back whole,
         * and a handle result still resolves its members through __csType, across
         * enough calls that a use-after-free would show.
         */
        [UnityTest]
        public IEnumerator ZeroAllocBinding_StringResult_ReadsWhole() {
            int id = QuickJSNative.Bind<string>(() => "the quick brown fox");
            try {
                var got = _ctx.Eval($"(function() {{ var s = ''; for (var i = 0; i < 2000; i++) s = __zaInvoke0({id}); return s; }})()");
                Assert.AreEqual("the quick brown fox", got);
            } finally {
                QuickJSNative.UnregisterZeroAllocBinding(id);
            }
            yield return null;
        }

        [UnityTest]
        public IEnumerator ZeroAllocBinding_HandleResult_KeepsItsType() {
            var ve = new UnityEngine.UIElements.VisualElement { name = "za-handle" };
            int id = QuickJSNative.Bind<UnityEngine.UIElements.VisualElement>(() => ve);
            try {
                var got = _ctx.Eval($"(function() {{ var o; for (var i = 0; i < 2000; i++) o = __zaInvoke0({id}); return o.__csType + '|' + (typeof o.__csHandle); }})()");
                Assert.AreEqual("UnityEngine.UIElements.VisualElement|number", got);
            } finally {
                QuickJSNative.UnregisterZeroAllocBinding(id);
            }
            yield return null;
        }

        void AssertColor(string expr, float r, float g, float b, float a) {
            var got = _ctx.Eval($"(function() {{ var c = {expr}; return [c.r, c.g, c.b, c.a].join(','); }})()");
            var parts = got.Split(',');
            Assert.AreEqual(4, parts.Length, $"{expr} gave {got}");
            var expected = new[] { r, g, b, a };
            for (int i = 0; i < 4; i++) {
                Assert.IsTrue(float.TryParse(parts[i], out var f) && Mathf.Approximately(f, expected[i]),
                    $"{expr} gave {got}, expected {r},{g},{b},{a}");
            }
        }

        [UnityTest]
        public IEnumerator FastCtor_Quaternion_ReturnsComponents() {
            var w = _ctx.Eval("new CS.UnityEngine.Quaternion(0.1, 0.2, 0.3, 0.4).w");
            Assert.IsTrue(float.TryParse(w, out var fw) && Mathf.Approximately(fw, 0.4f), $"w={w}");
            yield return null;
        }

        [UnityTest]
        public IEnumerator FastCtor_Element_ConstructsUsableElement() {
            // Reference-type element ctor (parameterless) goes through the fast path.
            // The round-trip proves it built a real, usable Button (name set + read back).
            var result = _ctx.Eval(@"
                var el = new CS.UnityEngine.UIElements.Button();
                el.name = 'fastCtorBtn';
                el.name;
            ");
            Assert.AreEqual("fastCtorBtn", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator FastCtor_Element_NonNumericArgFallsThrough() {
            // A string-arg element ctor is not fast-pathed (non-numeric arg); it must
            // still work via the reflection ctor path (Label(string text)).
            var result = _ctx.Eval(@"
                var lbl = new CS.UnityEngine.UIElements.Label('hello');
                lbl.text;
            ");
            Assert.AreEqual("hello", result);
            yield return null;
        }

        // NodeBridge Tests
        // Zero-alloc tree wiring by element handle, type-agnostic across element types.

        [UnityTest]
        public IEnumerator NodeBridge_Add_AttachesChild() {
            var result = _ctx.Eval(@"
                var parent = new CS.UnityEngine.UIElements.VisualElement();
                var child = new CS.UnityEngine.UIElements.Button();
                CS.OneJS.NodeBridge.Add(parent.__csHandle, child.__csHandle);
                parent.childCount;
            ");
            Assert.AreEqual("1", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator NodeBridge_Insert_AttachesAtIndex() {
            var result = _ctx.Eval(@"
                var parent = new CS.UnityEngine.UIElements.VisualElement();
                var a = new CS.UnityEngine.UIElements.VisualElement();
                var b = new CS.UnityEngine.UIElements.VisualElement();
                var c = new CS.UnityEngine.UIElements.VisualElement();
                CS.OneJS.NodeBridge.Add(parent.__csHandle, a.__csHandle);
                CS.OneJS.NodeBridge.Add(parent.__csHandle, b.__csHandle);
                CS.OneJS.NodeBridge.Insert(parent.__csHandle, 1, c.__csHandle);
                parent.IndexOf(c) + ':' + parent.childCount;
            ");
            Assert.AreEqual("1:3", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator NodeBridge_RemoveFromHierarchy_Detaches() {
            var result = _ctx.Eval(@"
                var parent = new CS.UnityEngine.UIElements.VisualElement();
                var child = new CS.UnityEngine.UIElements.VisualElement();
                CS.OneJS.NodeBridge.Add(parent.__csHandle, child.__csHandle);
                var before = parent.childCount;
                CS.OneJS.NodeBridge.RemoveFromHierarchy(child.__csHandle);
                before + ':' + parent.childCount;
            ");
            Assert.AreEqual("1:0", result);
            yield return null;
        }

        // An unresolvable handle must never be swallowed on attach: the element would be
        // fully constructed and styled but never parented, so the subtree silently stops
        // painting with nothing in the console to explain it.
        [UnityTest]
        public IEnumerator NodeBridge_Add_ReportsUnresolvableHandle() {
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex(
                @"NodeBridge\.Add: child handle -?\d+ is not in the handle table"));
            var result = _ctx.Eval(@"
                var parent = new CS.UnityEngine.UIElements.VisualElement();
                CS.OneJS.NodeBridge.Add(parent.__csHandle, 999999);
                parent.childCount;
            ");
            Assert.AreEqual("0", result);
            yield return null;
        }

        // Detach is deliberately tolerant: the reconciler relies on it being a no-op when
        // the root was cleared before React tore the tree down (hot reload).
        [UnityTest]
        public IEnumerator NodeBridge_RemoveFromHierarchy_ToleratesMissingHandle() {
            var result = _ctx.Eval(@"
                CS.OneJS.NodeBridge.RemoveFromHierarchy(999999);
                'ok';
            ");
            Assert.AreEqual("ok", result);
            LogAssert.NoUnexpectedReceived();
            yield return null;
        }

        [UnityTest]
        public IEnumerator NodeBridge_ControlOf_NamesTheControlAPartBelongsTo() {
            var scroll = new ScrollView();
            var content = new VisualElement();
            scroll.Add(content);
            int scrollHandle = QuickJSNative.RegisterObject(scroll);
            Assert.AreEqual(scrollHandle, ControlOf(scroll.contentViewport), "A ScrollView's viewport is its part.");
            Assert.AreEqual(scrollHandle, ControlOf(scroll.contentContainer), "So is its content box.");
            Assert.AreEqual(scrollHandle, ControlOf(scroll.verticalScroller.slider), "So is all of its scroller.");
            Assert.AreEqual(0, ControlOf(content), "What an app put into the box is not.");

            var foldout = new Foldout();
            var folded = new VisualElement();
            foldout.Add(folded);
            int foldoutHandle = QuickJSNative.RegisterObject(foldout);
            Assert.AreEqual(foldoutHandle, ControlOf(foldout.Q<Toggle>()), "A Foldout's header is its part.");
            Assert.AreEqual(0, ControlOf(folded), "What an app folded away is not.");

            var multiline = new TextField { multiline = true };
            int multilineHandle = QuickJSNative.RegisterObject(multiline);
            Assert.AreEqual(multilineHandle, ControlOf(InnerText(multiline)),
                "A field's text is its part, though a multiline field keeps it in a ScrollView.");
            yield return null;
        }

        [UnityTest]
        public IEnumerator NodeBridge_ControlOf_PassesOverAControlJsDoesNotHold() {
            var slider = new Slider { showInputField = true };
            var inner = slider.Q<TextField>();
            Assert.IsNotNull(inner, "Setup: the Slider should have an input field.");
            int sliderHandle = QuickJSNative.RegisterObject(slider);
            Assert.AreEqual(sliderHandle, ControlOf(InnerText(inner)), "JS does not know the inner field, so it is the Slider.");
            int innerHandle = QuickJSNative.RegisterObject(inner);
            Assert.AreEqual(innerHandle, ControlOf(InnerText(inner)), "Once it does, the nearest one is the inner field.");
            Assert.AreEqual(sliderHandle, ControlOf(inner), "And the inner field is a part of the Slider.");
            yield return null;
        }

        [UnityTest]
        public IEnumerator NodeBridge_ControlOf_IsZeroOutsideAControl() {
            var parent = new VisualElement();
            var child = new VisualElement();
            parent.Add(child);
            QuickJSNative.RegisterObject(parent);
            Assert.AreEqual(0, ControlOf(child), "A plain element makes nothing for itself, so nothing is its part.");
            Assert.AreEqual(0, ControlOf(parent), "An element with no parent is no part.");
            Assert.AreEqual("0", _ctx.Eval("CS.OneJS.NodeBridge.ControlOf(999999)"), "Nor is a handle that is gone.");
            LogAssert.NoUnexpectedReceived();
            yield return null;
        }

        static int ControlOf(VisualElement el) => NodeBridge.ControlOf(QuickJSNative.RegisterObject(el));

        static TextElement InnerText(TextField field) {
            var text = field.Q<TextElement>(className: "unity-text-element--inner-input-field-component");
            Assert.IsNotNull(text, "Setup: the TextField's inner text element should be found by its USS class.");
            return text;
        }

        // StyleBridge Tests
        // The batched style application uses direct typed setters for the common
        // properties (fast path) and reflection for the long tail (fallback).

        [UnityTest]
        public IEnumerator StyleBridge_ApplyStyles_FastFloatEnumAndFallback() {
            var result = _ctx.Eval(@"
                var el = new CS.UnityEngine.UIElements.VisualElement();
                CS.OneJS.StyleBridge.ApplyStyles(el, {
                    opacity: 0.25,
                    display: CS.UnityEngine.UIElements.DisplayStyle.None,
                    unitySliceScale: 4
                });
                el.style.opacity.value + ',' + el.style.display.value + ',' + el.style.unitySliceScale.value;
            ");
            // opacity (fast StyleFloat), display=None=1 (fast StyleEnum),
            // unitySliceScale (StyleFloat, not in the fast switch -> reflection).
            Assert.AreEqual("0.25,1,4", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator StyleBridge_LetterSpacing_SwitchesToStandardGenerator() {
            // The Advanced generator wraps a content-sized spaced line; see the
            // letterSpacing case in StyleBridge.
            var result = _ctx.Eval(@"
                var el = new CS.UnityEngine.UIElements.Label();
                el.text = '123';
                CS.OneJS.StyleBridge.ApplyStyles(el, { letterSpacing: 2 });
                var UIE = CS.UnityEngine.UIElements;
                var spaced = el.style.unityTextGenerator.value == UIE.TextGeneratorType.Standard;
                CS.OneJS.StyleBridge.ApplyStyles(el, { letterSpacing: 0 });
                var cleared = el.style.unityTextGenerator.keyword == UIE.StyleKeyword.Null;
                JSON.stringify({ spaced: spaced, cleared: cleared });
            ");
            StringAssert.Contains("\"spaced\":true", result);
            StringAssert.Contains("\"cleared\":true", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator StyleBridge_ApplyStyles_ColorAndLengthDoNotThrow() {
            // Exercises the fast-path AsColor / AsLength setters across several
            // properties. Reading struct-valued styles (StyleColor/StyleLength) back
            // through the proxy is unreliable (the Style_* tests use the same
            // no-throw pattern); visual mapping correctness is covered by rendering.
            Assert.DoesNotThrow(() => {
                _ctx.Eval(@"
                    var el = new CS.UnityEngine.UIElements.VisualElement();
                    CS.OneJS.StyleBridge.ApplyStyles(el, {
                        backgroundColor: { r: 1, g: 0, b: 0, a: 1 },
                        color: { r: 0, g: 1, b: 0, a: 1 },
                        width: new CS.UnityEngine.UIElements.Length(100),
                        height: new CS.UnityEngine.UIElements.Length(50),
                        marginTop: new CS.UnityEngine.UIElements.Length(12),
                        paddingLeft: new CS.UnityEngine.UIElements.Length(8)
                    });
                ");
            });
            yield return null;
        }

        [UnityTest]
        public IEnumerator FastPath_ScreenWidth_ReturnsPositiveInt() {
            var result = _ctx.Eval("CS.UnityEngine.Screen.width");
            Assert.IsTrue(int.TryParse(result, out var w) && w > 0, $"Expected positive int, got: {result}");
            yield return null;
        }

        // Allocation Tests

        /// <summary>
        /// Managed bytes per fast-path call, counted by Unity's "GC Allocated In
        /// Frame". The calls loop inside one Eval and an Eval of the same loop
        /// with an empty body is subtracted, so what is left is the crossings
        /// alone: every Eval allocates its result string, which is what these
        /// tests measured while they made one Eval per call (24 B for "1", 64 B
        /// for a float printed in full). Measured in the 6000.5 editor on 10 Oct
        /// 2026: 0 B per call for each case here; with the fast path switched off
        /// at the dispatch, 114 (get), 238 (set) and 418 (new Vector2).
        ///
        /// Each loop is measured three times and the least kept, since the counter
        /// takes in whatever else the frame allocated: a stray 1180 bytes in one
        /// frame failed CI on 9 Nov 2026 (run 42560189418) where every earlier run
        /// read 314 with and without the calls. A per-call allocation is in every
        /// frame, and a thousand calls at a byte each still fail.
        ///
        /// Before this they called GC.Collect and read GC.GetTotalMemory, which
        /// measures what is still alive, so they read near zero for any path
        /// (audit H5). GC.GetAllocatedBytesForCurrentThread reads 0 on Unity's
        /// Mono, and the heap's size moves in 64 KB blocks, so neither can tell
        /// the paths apart.
        /// </summary>
        IEnumerator AssertAllocatesNothing(string call) {
            const int calls = 1000;
            var loop = $"for (let i = 0; i < {calls}; i++) {{ {call} }}; 0";
            var empty = $"for (let i = 0; i < {calls}; i++) {{ }}; 0";
            // First use registers types, caches and handles: not what is measured
            _ctx.Eval(loop);
            _ctx.Eval(empty);
            yield return null;

            long withCalls = long.MaxValue, withoutCalls = long.MaxValue;
            for (int i = 0; i < 3; i++) {
                yield return AllocatedInFrame(loop, b => withCalls = Math.Min(withCalls, b));
                yield return AllocatedInFrame(empty, b => withoutCalls = Math.Min(withoutCalls, b));
            }
            double perCall = (withCalls - withoutCalls) / (double)calls;
            Debug.Log($"[FastPathAlloc] {call}: {perCall:0.##} bytes per call ({withCalls} with the calls, {withoutCalls} without)");
            Assert.Less(withCalls - withoutCalls, calls, $"{call} allocates {perCall:0.##} bytes per call through the fast path");
        }

        IEnumerator AllocatedInFrame(string code, Action<long> bytes) {
            using var allocated = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
            Assert.IsTrue(allocated.Valid, "This editor does not record GC Allocated In Frame, so nothing can be measured");
            yield return null;
            _ctx.Eval(code);
            yield return null;
            bytes(allocated.LastValue);
        }

        [UnityTest]
        public IEnumerator FastPath_PropertyGet_AllocatesNothing() {
            yield return AssertAllocatesNothing("CS.UnityEngine.Time.deltaTime");
        }

        [UnityTest]
        public IEnumerator FastPath_PropertySet_AllocatesNothing() {
            float original = Time.timeScale;
            try {
                yield return AssertAllocatesNothing("CS.UnityEngine.Time.timeScale = 1.0");
            } finally {
                Time.timeScale = original;
            }
        }

        // The reflection ctor path allocates an object[], boxes each arg, builds
        // ConstructorInfo[]/ParameterInfo[], and boxes the result: per call. The
        // fast ctor path does none of that.
        [UnityTest]
        public IEnumerator FastCtor_Construction_AllocatesNothing() {
            yield return AssertAllocatesNothing("new CS.UnityEngine.Vector2(3, 4)");
        }

        [UnityTest]
        public IEnumerator FastPath_Registry_ContainsExpectedEntries() {
            // Trigger some initialization
            _ctx.Eval("CS.UnityEngine.Time.deltaTime");

            int count = QuickJSNative.FastPath.Count;
            Debug.Log($"Registered fast paths: {count}");

            Assert.GreaterOrEqual(count, 30, "Should have Time, Transform, GameObject, Screen, Mathf entries");
            yield return null;
        }

        [UnityTest]
        public IEnumerator FastPath_RepeatedCalls_ConsistentLowOverhead() {
            // Warm up
            for (int i = 0; i < 100; i++) {
                _ctx.Eval("CS.UnityEngine.Time.deltaTime");
            }

            var times = new long[5];
            for (int batch = 0; batch < 5; batch++) {
                var sw = Stopwatch.StartNew();
                for (int i = 0; i < 1000; i++) {
                    _ctx.Eval("CS.UnityEngine.Time.deltaTime");
                }
                sw.Stop();
                times[batch] = sw.ElapsedMilliseconds;
            }

            long min = times[0], max = times[0];
            foreach (var t in times) {
                if (t < min) min = t;
                if (t > max) max = t;
            }

            Debug.Log($"5 batches of 1000 calls: min={min}ms, max={max}ms, variance={max - min}ms");
            Assert.Less(max - min, 50, "Variance should be low if no GC pressure");
            yield return null;
        }

        // Performance Tests

        [UnityTest]
        public IEnumerator Performance_TransformPropertyAccess_ReasonableTime() {
            _ctx.Eval(@"
                globalThis.__perfGo = new CS.UnityEngine.GameObject('PerfTest');
                globalThis.__perfTr = globalThis.__perfGo.transform;
            ");

            const int iterations = 10000;

            var sw = Stopwatch.StartNew();
            for (int i = 0; i < iterations; i++) {
                _ctx.Eval("globalThis.__perfTr.position");
            }
            sw.Stop();

            Debug.Log($"Transform.position: {sw.ElapsedMilliseconds}ms for {iterations} calls");
            Debug.Log($"{iterations * 1000.0 / Math.Max(1, sw.ElapsedMilliseconds):F0} calls/sec");

            _ctx.Eval("CS.UnityEngine.Object.Destroy(globalThis.__perfGo)");

            Assert.Less(sw.ElapsedMilliseconds, 10000, "Should complete in reasonable time");
            yield return null;
        }

        [UnityTest]
        public IEnumerator Performance_PerFrameSimulation_Works() {
            _ctx.Eval(@"
                globalThis.__simGo = new CS.UnityEngine.GameObject('SimTest');
                globalThis.__simTr = globalThis.__simGo.transform;
                globalThis.__simTr.position = { x: 0, y: 0, z: 0 };
            ");

            var sw = Stopwatch.StartNew();
            for (int i = 0; i < 1000; i++) {
                _ctx.Eval(@"
                    var dt = CS.UnityEngine.Time.deltaTime;
                    var pos = globalThis.__simTr.position;
                    globalThis.__simTr.position = { x: pos.x + dt, y: pos.y, z: pos.z };
                ");
            }
            sw.Stop();

            var go = GameObject.Find("SimTest");
            float finalX = go != null ? go.transform.position.x : 0;
            UnityEngine.Object.Destroy(go);

            Debug.Log($"1000 frame simulation: {sw.ElapsedMilliseconds}ms");
            Debug.Log($"Final X position: {finalX:F4}");

            Assert.Less(sw.ElapsedMilliseconds, 5000);
            Assert.Greater(finalX, 0);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Performance_FastPathVsReflection_Comparison() {
            const int iterations = 10000;

            // Warm up
            for (int i = 0; i < 100; i++) {
                _ctx.Eval("CS.UnityEngine.Time.deltaTime");
                _ctx.Eval("CS.UnityEngine.Application.platform");
            }

            // Fast path (Time.deltaTime is registered)
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < iterations; i++) {
                _ctx.Eval("CS.UnityEngine.Time.deltaTime");
            }
            sw.Stop();
            long fastPathMs = sw.ElapsedMilliseconds;

            // Reflection path (Application.platform is NOT registered)
            sw.Restart();
            for (int i = 0; i < iterations; i++) {
                _ctx.Eval("CS.UnityEngine.Application.platform");
            }
            sw.Stop();
            long reflectionMs = sw.ElapsedMilliseconds;

            Debug.Log($"FastPath: {fastPathMs}ms, Reflection: {reflectionMs}ms for {iterations} calls");

            if (fastPathMs < reflectionMs) {
                Debug.Log($"FastPath is {(double)reflectionMs / Math.Max(1, fastPathMs):F1}x faster");
            } else {
                Debug.Log("Difference within noise margin (both paths are fast when cached)");
            }

            // This is informational: always pass
            Assert.Pass("Performance comparison logged");
            yield return null;
        }
    }
}

