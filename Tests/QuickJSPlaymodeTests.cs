using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace OneJS.Tests {
    // Async Test Helpers
    public static class AsyncTestHelper {
        /// <summary>
        /// Simple async method that completes immediately with an int result.
        /// </summary>
        public static Task<int> GetValueAsync(int value) {
            return Task.FromResult(value);
        }

        /// <summary>
        /// Async method that delays for specified milliseconds then returns a string.
        /// </summary>
        public static async Task<string> DelayedMessageAsync(string message, int delayMs) {
            await Task.Delay(delayMs);
            return message;
        }

        /// <summary>
        /// Async method with no return value (Task, not Task<T>).
        /// </summary>
        public static async Task DoWorkAsync(int delayMs) {
            await Task.Delay(delayMs);
        }

        /// <summary>
        /// Async method that throws an exception.
        /// </summary>
        public static async Task<int> FailingAsync(string errorMessage) {
            await Task.Delay(10);
            throw new System.Exception(errorMessage);
        }

        /// <summary>
        /// A Task that has already faulted when it is returned.
        /// </summary>
        public static Task<int> AlreadyFaulted(string errorMessage) {
            return Task.FromException<int>(new System.InvalidOperationException(errorMessage));
        }

        /// <summary>
        /// A Task that has already been canceled when it is returned.
        /// </summary>
        public static Task<int> AlreadyCanceled() {
            return Task.FromCanceled<int>(new System.Threading.CancellationToken(true));
        }

        /// <summary>
        /// An async method that throws before its first real await, the common
        /// way a C# method hands JS an already-faulted Task.
        /// </summary>
        public static async Task<int> ThrowsBeforeAwait(string errorMessage) {
            if (errorMessage != null) throw new System.ArgumentException(errorMessage);
            await Task.Yield();
            return 0;
        }

        /// <summary>
        /// Async method that returns a complex object.
        /// </summary>
        public static Task<GameObject> CreateGameObjectAsync(string name) {
            var go = new GameObject(name);
            return Task.FromResult(go);
        }
    }

    // Custom Structs for Tests
    public struct TestCustomPoint {
        public float x;
        public float y;
        public string label;
    }

    public struct TestCustomSerializerPoint {
        public float x;
        public float y;
        public string label;
    }

    public struct TestNestedStruct {
        public Vector3 position;
        public Color color;
        public int id;
    }

    public struct TestPropertyStruct {
        public float X { get; set; }
        public float Y { get; set; }
    }

    public struct TestHistoryEntry {
        public int day;
        public float value;
    }

    // Struct with array and List fields, exercising collection round-trip across the bridge.
    public struct TestStructWithArrays {
        public string name;
        public int[] streak;
        public TestHistoryEntry[] history;
        public System.Collections.Generic.List<string> tags;
    }

    public class TestRefPayload {
        public string name;
    }

    // A struct holding a plain class instance, as FillGradient holds a Gradient.
    public struct TestStructWithClassField {
        public float weight;
        public TestRefPayload payload;
    }

    public static class StructClassFieldHelper {
        public static TestStructWithClassField Stored;
        public static TestStructWithClassField Make(string name) =>
            new TestStructWithClassField { weight = 2f, payload = new TestRefPayload { name = name } };
    }

    /// <summary>
    /// Playmode tests for QuickJS core functionality.
    /// Tests basic eval, static calls, GameObject interop, callbacks, and struct serialization.
    /// </summary>
    [TestFixture]
    public class QuickJSPlaymodeTests {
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

        // Basic Eval Tests

        [UnityTest]
        public IEnumerator Eval_SimpleArithmetic_ReturnsCorrectResult() {
            var result = _ctx.Eval("1 + 2");
            Assert.AreEqual("3", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Eval_FunctionDefinitionAndCall_Works() {
            var result = _ctx.Eval("function add(a, b) { return a + b; } add(10, 32);");
            Assert.AreEqual("42", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Eval_ConsoleLog_DoesNotThrow() {
            Assert.DoesNotThrow(() => _ctx.Eval("console.log('hello from JS');"));
            yield return null;
        }

        // Static Call Tests

        [UnityTest]
        public IEnumerator Static_DebugLogViaCallStatic_Works() {
            Assert.DoesNotThrow(() => {
                _ctx.Eval("__csHelpers.callStatic('UnityEngine.Debug', 'Log', 'via callStatic');");
            });
            yield return null;
        }

        [UnityTest]
        public IEnumerator Static_DebugLogViaCSProxy_Works() {
            Assert.DoesNotThrow(() => {
                _ctx.Eval("CS.UnityEngine.Debug.Log('via CS proxy');");
            });
            yield return null;
        }

        [UnityTest]
        public IEnumerator Static_TimeDeltaTime_ReturnsFloat() {
            var result = _ctx.Eval("CS.UnityEngine.Time.deltaTime");
            Assert.IsTrue(float.TryParse(result, out _), $"Expected float, got: {result}");
            yield return null;
        }

        [UnityTest]
        public IEnumerator Static_TimeFrameCount_ReturnsNonNegativeInt() {
            var result = _ctx.Eval("CS.UnityEngine.Time.frameCount");
            Assert.IsTrue(int.TryParse(result, out var fc) && fc >= 0, $"Expected non-negative int, got: {result}");
            yield return null;
        }

        // GameObject Interop Tests

        [UnityTest]
        public IEnumerator Interop_CreateGameObjectFromJS_Works() {
            Assert.DoesNotThrow(() => {
                _ctx.Eval(@"
                    var testGo = new CS.UnityEngine.GameObject('QuickJSTestObject');
                    testGo.SetActive(false);
                    CS.UnityEngine.Object.Destroy(testGo);
                    testGo.release();
                ");
            });
            yield return null;
        }

        [UnityTest]
        public IEnumerator Interop_CreateAndManipulateVector3_Works() {
            Assert.DoesNotThrow(() => {
                _ctx.Eval(@"
                    var v = new CS.UnityEngine.Vector3(1, 2, 3);
                    console.log('Vector3:', v);
                ");
            });
            yield return null;
        }

        [UnityTest]
        public IEnumerator Interop_SetTransformPosition_UpdatesPosition() {
            _ctx.Eval(@"
                var go = new CS.UnityEngine.GameObject('PositionTest');
                var pos = new CS.UnityEngine.Vector3(10, 20, 30);
                go.transform.position = pos;
            ");

            var go = GameObject.Find("PositionTest");
            Assert.IsNotNull(go, "GameObject not found");

            var pos = go.transform.position;
            Assert.AreEqual(10f, pos.x, 0.001f);
            Assert.AreEqual(20f, pos.y, 0.001f);
            Assert.AreEqual(30f, pos.z, 0.001f);

            _ctx.Eval("CS.UnityEngine.Object.Destroy(CS.UnityEngine.GameObject.Find('PositionTest'));");
            yield return null;
        }

        [UnityTest]
        public IEnumerator Interop_AddComponentGetComponent_Works() {
            Assert.DoesNotThrow(() => {
                _ctx.Eval(@"
                    var go = new CS.UnityEngine.GameObject('ComponentTest');
                    var collider = go.AddComponent(CS.UnityEngine.BoxCollider);
                    console.log('Added: ' + collider);
                    var retrieved = go.GetComponent(CS.UnityEngine.BoxCollider);
                    console.log('Retrieved: ' + retrieved);
                    CS.UnityEngine.Object.Destroy(go);
                    go.release();
                ");
            });
            yield return null;
        }

        // Callback Tests

        [UnityTest]
        public IEnumerator Callback_NumericCallback_ReturnsSum() {
            var handle = int.Parse(_ctx.Eval(@"
                __registerCallback(function(x, y) { return x + y; });
            "));

            var result = _ctx.InvokeCallback(handle, 10, 20);
            Assert.IsInstanceOf<int>(result);
            Assert.AreEqual(30, result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Callback_StringCallback_ReturnsConcatenation() {
            var handle = int.Parse(_ctx.Eval(@"
                __registerCallback(function(name) { return 'Hello, ' + name + '!'; });
            "));

            var result = _ctx.InvokeCallback(handle, "World");
            Assert.IsInstanceOf<string>(result);
            Assert.AreEqual("Hello, World!", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Callback_ObjectReturn_ReturnsJSON() {
            var handle = int.Parse(_ctx.Eval(@"
                __registerCallback(function(multiplier) {
                    return JSON.stringify({ value: 42 * multiplier, label: 'computed' });
                });
            "));

            var result = _ctx.InvokeCallback(handle, 2);
            Assert.IsInstanceOf<string>(result);
            StringAssert.Contains("84", (string)result);
            yield return null;
        }

        // Struct Serialization Tests

        [UnityTest]
        public IEnumerator Struct_Vector3FromPlainObject_Works() {
            _ctx.Eval(@"
                var go = new CS.UnityEngine.GameObject('V3PlainTest');
                go.transform.position = { x: 5, y: 10, z: 15 };
            ");

            var go = GameObject.Find("V3PlainTest");
            Assert.IsNotNull(go, "GameObject not found");

            var pos = go.transform.position;
            Assert.AreEqual(5f, pos.x, 0.001f);
            Assert.AreEqual(10f, pos.y, 0.001f);
            Assert.AreEqual(15f, pos.z, 0.001f);

            Object.Destroy(go);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Struct_Vector2Constructor_Works() {
            var result = _ctx.Eval(@"
                var v2 = new CS.UnityEngine.Vector2(3.5, 7.25);
                v2.x + ',' + v2.y;
            ");
            Assert.AreEqual("3.5,7.25", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Struct_ColorFromPlainObject_Works() {
            _ctx.Eval(@"
                var go = new CS.UnityEngine.GameObject('ColorTest');
                var light = go.AddComponent(CS.UnityEngine.Light);
                light.color = { r: 0.5, g: 0.25, b: 0.75, a: 1.0 };
            ");

            var go = GameObject.Find("ColorTest");
            Assert.IsNotNull(go, "GameObject not found");

            var light = go.GetComponent<Light>();
            Assert.IsNotNull(light, "Light not found");

            var c = light.color;
            Assert.AreEqual(0.5f, c.r, 0.01f);
            Assert.AreEqual(0.25f, c.g, 0.01f);
            Assert.AreEqual(0.75f, c.b, 0.01f);

            Object.Destroy(go);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Struct_QuaternionFromPlainObject_Works() {
            _ctx.Eval(@"
                var go = new CS.UnityEngine.GameObject('QuatTest');
                go.transform.rotation = { x: 0, y: 0.7071, z: 0, w: 0.7071 };
            ");

            var go = GameObject.Find("QuatTest");
            Assert.IsNotNull(go, "GameObject not found");

            var rot = go.transform.rotation;
            Assert.AreEqual(0.7071f, rot.y, 0.01f);
            Assert.AreEqual(0.7071f, rot.w, 0.01f);

            Object.Destroy(go);
            yield return null;
        }

        // A Quaternion C# returned, passed on to a method (#178)

        [UnityTest]
        public IEnumerator Quaternion_FromCSharp_ToStaticMethod_Works() {
            var result = _ctx.Eval(@"
                var Q = CS.UnityEngine.Quaternion;
                var turned = Q.Euler(0, 90, 0);
                var made = new Q(0, 0, 0, 1);
                [Q.Angle(turned, turned), Q.Angle(Q.identity, turned), Q.Angle(made, made), Q.Angle(made, turned)].map(Math.round).join(',');
            ");
            Assert.AreEqual("0,90,0,90", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Quaternion_FromTransform_ToInstanceMethod_Works() {
            var result = _ctx.Eval(@"
                var go = new CS.UnityEngine.GameObject('QuatMethodTest');
                go.transform.rotation = CS.UnityEngine.Quaternion.Euler(0, 90, 0);
                go.transform.SetPositionAndRotation({ x: 1, y: 2, z: 3 }, go.transform.rotation);
                Math.round(go.transform.eulerAngles.y) + ',' + go.transform.position.x;
            ");
            Object.Destroy(GameObject.Find("QuatMethodTest"));
            Assert.AreEqual("90,1", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Quaternion_OverloadedWithVector4_FourFloatsKeepTheVector4() {
            // The Quaternion overload is declared first, so taking the first that fits would pick it
            var result = _ctx.Eval(@"
                CS.OneJS.Tests.QuaternionTestHelper.Which({ x: 0, y: 0, z: 0, w: 1 });
            ");
            Assert.AreEqual("vector4", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Struct_RectConstructor_Works() {
            var result = _ctx.Eval(@"
                var r = new CS.UnityEngine.Rect(0, 0, 100, 50);
                r.x + ',' + r.y + ',' + r.width + ',' + r.height;
            ");
            Assert.AreEqual("0,0,100,50", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Struct_Vector3RoundTrip_Works() {
            _ctx.Eval(@"
                var go = new CS.UnityEngine.GameObject('RoundTripTest');
                go.transform.position = { x: 100, y: 200, z: 300 };
            ");

            var result = _ctx.Eval(@"
                var go = CS.UnityEngine.GameObject.Find('RoundTripTest');
                var p = go.transform.position;
                p.x + ',' + p.y + ',' + p.z;
            ");

            Assert.AreEqual("100,200,300", result);

            var go = GameObject.Find("RoundTripTest");
            Object.Destroy(go);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Struct_CustomStructAutoRegistration_Works() {
            var point = new TestCustomPoint { x = 1.5f, y = 2.5f, label = "test" };
            var json = QuickJSNative.SerializeStruct(point);

            Assert.IsNotNull(json);
            StringAssert.Contains("\"x\":1.5", json);
            StringAssert.Contains("\"y\":2.5", json);
            StringAssert.Contains("\"label\":\"test\"", json);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Struct_CustomStructDeserialization_Works() {
            var dict = new System.Collections.Generic.Dictionary<string, object> {
                ["x"] = 3.14,
                ["y"] = 2.71,
                ["label"] = "pi-e"
            };

            var result = QuickJSNative.DeserializeFromDict(dict, typeof(TestCustomPoint));
            Assert.IsInstanceOf<TestCustomPoint>(result);

            var cp = (TestCustomPoint)result;
            Assert.AreEqual(3.14f, cp.x, 0.01f);
            Assert.AreEqual(2.71f, cp.y, 0.01f);
            Assert.AreEqual("pi-e", cp.label);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Struct_NestedStructSerialization_Works() {
            var nested = new TestNestedStruct {
                position = new Vector3(1, 2, 3),
                color = new Color(0.5f, 0.5f, 0.5f, 1f),
                id = 42
            };

            var json = QuickJSNative.SerializeStruct(nested);
            Assert.IsNotNull(json);
            StringAssert.Contains("\"position\":", json);
            StringAssert.Contains("\"color\":", json);
            StringAssert.Contains("\"id\":42", json);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Struct_PropertyOnlyStruct_Works() {
            var ps = new TestPropertyStruct { X = 10, Y = 20 };
            var json = QuickJSNative.SerializeStruct(ps);

            Assert.IsNotNull(json);
            StringAssert.Contains("10", json);
            StringAssert.Contains("20", json);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Struct_PartialPlainObjectFillsDefaults_Works() {
            _ctx.Eval(@"
                var go = new CS.UnityEngine.GameObject('PartialTest');
                go.transform.position = { x: 99 };
            ");

            var go = GameObject.Find("PartialTest");
            Assert.IsNotNull(go, "GameObject not found");

            var pos = go.transform.position;
            Assert.AreEqual(99f, pos.x, 0.001f);
            Assert.AreEqual(0f, pos.y, 0.001f);
            Assert.AreEqual(0f, pos.z, 0.001f);

            Object.Destroy(go);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Struct_CustomSerializerRegistration_Works() {
            QuickJSNative.RegisterStructType<TestCustomSerializerPoint>(
                cp => $"{{\"__type\":\"TestCustomSerializerPoint\",\"coords\":\"{cp.x},{cp.y}\",\"name\":\"{cp.label}\"}}",
                dict => {
                    var coords = dict.TryGetValue("coords", out var c) ? (string)c : "0,0";
                    var parts = coords.Split(',');
                    return new TestCustomSerializerPoint {
                        x = float.Parse(parts[0]),
                        y = float.Parse(parts[1]),
                        label = dict.TryGetValue("name", out var n) ? (string)n : ""
                    };
                }
            );

            var point = new TestCustomSerializerPoint { x = 7, y = 8, label = "custom" };
            var json = QuickJSNative.SerializeStruct(point);

            StringAssert.Contains("coords", json);
            StringAssert.Contains("7,8", json);
            yield return null;
        }

        // Struct Class Member Tests

        /// <summary>
        /// A struct with a class member crosses as a handle, so the reference
        /// survives. Serialized, the member was written with ToString(), and
        /// handing the struct back failed converting a type name to the class.
        /// </summary>
        [UnityTest]
        public IEnumerator Struct_WithAClassField_KeepsTheReference() {
            var result = _ctx.Eval(@"
                var H = CS.OneJS.Tests.StructClassFieldHelper;
                var s = H.Make('kept');
                H.Stored = s;
                typeof s.payload + ',' + s.payload.name + ',' + s.weight;
            ");
            Assert.AreEqual("object,kept,2", result);
            Assert.AreEqual("kept", StructClassFieldHelper.Stored.payload?.name);
            yield return null;
        }

        /// <summary>
        /// The documented gradient fill: FillGradient holds a Gradient, and
        /// assigning one to Painter2D.fillGradient threw on 3.9.2.
        /// </summary>
        [UnityTest]
        public IEnumerator Struct_FillGradient_AssignsToPainter2D() {
            var result = _ctx.Eval(@"
                var UIE = CS.UnityEngine.UIElements;
                var g = UIE.FillGradient.MakeLinearGradient(
                    new CS.UnityEngine.Color(1, 0, 0, 1), new CS.UnityEngine.Color(0, 0, 1, 1),
                    new CS.UnityEngine.Vector2(0, 0), new CS.UnityEngine.Vector2(10, 0));
                var p = new UIE.Painter2D();
                p.fillGradient = g;
                p.Dispose();
                typeof g.gradient;
            ");
            Assert.AreEqual("object", result);
            yield return null;
        }

        // Struct Array/List Field Tests

        [UnityTest]
        public IEnumerator Struct_ArrayFields_SerializeAsJsonArrays() {
            var data = new TestStructWithArrays {
                name = "Exercise",
                streak = new[] { 1, 2, 3 },
                history = new[] {
                    new TestHistoryEntry { day = 1, value = 0.5f },
                    new TestHistoryEntry { day = 2, value = 1.5f }
                },
                tags = new System.Collections.Generic.List<string> { "health", "daily" }
            };

            var json = QuickJSNative.SerializeStruct(data);
            Assert.IsNotNull(json);

            // Arrays/Lists must serialize as real JSON arrays, not ToString'd type names.
            StringAssert.Contains("\"streak\":[1,2,3]", json);
            StringAssert.Contains("\"tags\":[\"health\",\"daily\"]", json);
            StringAssert.Contains("\"history\":[{", json);
            StringAssert.DoesNotContain("Int32[]", json);
            StringAssert.DoesNotContain("TestHistoryEntry[]", json);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Struct_ArrayFields_RoundTripFromJson() {
            var data = new TestStructWithArrays {
                name = "Exercise",
                streak = new[] { 1, 2, 3 },
                history = new[] {
                    new TestHistoryEntry { day = 1, value = 0.5f },
                    new TestHistoryEntry { day = 2, value = 1.5f }
                },
                tags = new System.Collections.Generic.List<string> { "health", "daily" }
            };

            var json = QuickJSNative.SerializeStruct(data);
            var result = QuickJSNative.DeserializeStruct(json, typeof(TestStructWithArrays));

            Assert.IsInstanceOf<TestStructWithArrays>(result);
            var rt = (TestStructWithArrays)result;

            Assert.AreEqual("Exercise", rt.name);
            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, rt.streak);

            Assert.IsNotNull(rt.history, "history array was not restored");
            Assert.AreEqual(2, rt.history.Length);
            Assert.AreEqual(1, rt.history[0].day);
            Assert.AreEqual(0.5f, rt.history[0].value, 0.001f);
            Assert.AreEqual(2, rt.history[1].day);
            Assert.AreEqual(1.5f, rt.history[1].value, 0.001f);

            CollectionAssert.AreEqual(new[] { "health", "daily" }, rt.tags);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Struct_ArrayFields_RoundTripFromPlainDict() {
            // Mirrors how JS passes a struct to C#: a Dictionary whose array/List fields
            // arrive as List<object>. This is the path that previously threw ArgumentException.
            var dict = new System.Collections.Generic.Dictionary<string, object> {
                ["name"] = "Reading",
                ["streak"] = new System.Collections.Generic.List<object> { 5, 6 },
                ["history"] = new System.Collections.Generic.List<object> {
                    new System.Collections.Generic.Dictionary<string, object> { ["day"] = 1, ["value"] = 2.0 }
                },
                ["tags"] = new System.Collections.Generic.List<object> { "books" }
            };

            object result = null;
            Assert.DoesNotThrow(() => {
                result = QuickJSNative.DeserializeFromDict(dict, typeof(TestStructWithArrays));
            });

            Assert.IsInstanceOf<TestStructWithArrays>(result);
            var rt = (TestStructWithArrays)result;
            Assert.AreEqual("Reading", rt.name);
            CollectionAssert.AreEqual(new[] { 5, 6 }, rt.streak);
            Assert.AreEqual(1, rt.history.Length);
            Assert.AreEqual(1, rt.history[0].day);
            Assert.AreEqual(2.0f, rt.history[0].value, 0.001f);
            CollectionAssert.AreEqual(new[] { "books" }, rt.tags);
            yield return null;
        }

        // Generic Type Tests

        [UnityTest]
        public IEnumerator Generics_ListInt_CreateAndAdd_Works() {
            var result = _ctx.Eval(@"
                var IntList = CS.System.Collections.Generic.List(CS.System.Int32);
                var list = new IntList();
                list.Add(10);
                list.Add(20);
                list.Add(30);
                list.Count;
            ");
            Assert.AreEqual("3", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Generics_ListString_CreateAndAdd_Works() {
            var result = _ctx.Eval(@"
                var StringList = CS.System.Collections.Generic.List(CS.System.String);
                var list = new StringList();
                list.Add('hello');
                list.Add('world');
                list.get_Item(0) + ' ' + list.get_Item(1);
            ");
            Assert.AreEqual("hello world", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Generics_Dictionary_CreateAndAdd_Works() {
            var result = _ctx.Eval(@"
                var StringIntDict = CS.System.Collections.Generic.Dictionary(CS.System.String, CS.System.Int32);
                var dict = new StringIntDict();
                dict.Add('one', 1);
                dict.Add('two', 2);
                dict.get_Item('one') + dict.get_Item('two');
            ");
            Assert.AreEqual("3", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Generics_ListVector3_Works() {
            _ctx.Eval(@"
                var Vector3List = CS.System.Collections.Generic.List(CS.UnityEngine.Vector3);
                var list = new Vector3List();
                list.Add(new CS.UnityEngine.Vector3(1, 2, 3));
                list.Add(new CS.UnityEngine.Vector3(4, 5, 6));
            ");

            var result = _ctx.Eval("list.Count");
            Assert.AreEqual("2", result);

            var first = _ctx.Eval("list.get_Item(0).x");
            Assert.AreEqual("1", first);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Generics_BoundTypeIsCallable_Works() {
            var result = _ctx.Eval(@"
                var IntList = CS.System.Collections.Generic.List(CS.System.Int32);
                var list = new IntList();
                list.Add(42);
                list.get_Item(0);
            ");
            Assert.AreEqual("42", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Generics_HashSet_Works() {
            var result = _ctx.Eval(@"
                var IntSet = CS.System.Collections.Generic.HashSet(CS.System.Int32);
                var set = new IntSet();
                set.Add(1);
                set.Add(2);
                set.Add(1);  // duplicate
                set.Count;
            ");
            Assert.AreEqual("2", result);
            yield return null;
        }

        // Indexer Tests

        [UnityTest]
        public IEnumerator Indexer_ListInt_GetByIndex_Works() {
            var result = _ctx.Eval(@"
                var IntList = CS.System.Collections.Generic.List(CS.System.Int32);
                var list = new IntList();
                list.Add(100);
                list.Add(200);
                list.Add(300);
                list[0] + ',' + list[1] + ',' + list[2];
            ");
            Assert.AreEqual("100,200,300", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Indexer_ListInt_SetByIndex_Works() {
            var result = _ctx.Eval(@"
                var IntList = CS.System.Collections.Generic.List(CS.System.Int32);
                var list = new IntList();
                list.Add(0);
                list.Add(0);
                list.Add(0);
                list[0] = 111;
                list[1] = 222;
                list[2] = 333;
                list[0] + ',' + list[1] + ',' + list[2];
            ");
            Assert.AreEqual("111,222,333", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Indexer_ListString_GetSetByIndex_Works() {
            var result = _ctx.Eval(@"
                var StringList = CS.System.Collections.Generic.List(CS.System.String);
                var list = new StringList();
                list.Add('a');
                list.Add('b');
                list[0] = 'hello';
                list[1] = 'world';
                list[0] + ' ' + list[1];
            ");
            Assert.AreEqual("hello world", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Indexer_ListGameObject_Works() {
            _ctx.Eval(@"
                var GOList = CS.System.Collections.Generic.List(CS.UnityEngine.GameObject);
                var list = new GOList();
                var go1 = new CS.UnityEngine.GameObject('IndexerTestGO1');
                var go2 = new CS.UnityEngine.GameObject('IndexerTestGO2');
                list.Add(go1);
                list.Add(go2);
            ");

            var result = _ctx.Eval("list[0].name + ',' + list[1].name");
            Assert.AreEqual("IndexerTestGO1,IndexerTestGO2", result);

            // Cleanup
            _ctx.Eval(@"
                CS.UnityEngine.Object.Destroy(list[0]);
                CS.UnityEngine.Object.Destroy(list[1]);
            ");
            yield return null;
        }

        [UnityTest]
        public IEnumerator Indexer_ListVector3_Works() {
            var result = _ctx.Eval(@"
                var V3List = CS.System.Collections.Generic.List(CS.UnityEngine.Vector3);
                var list = new V3List();
                list.Add(new CS.UnityEngine.Vector3(1, 2, 3));
                list.Add(new CS.UnityEngine.Vector3(4, 5, 6));
                var first = list[0];
                var second = list[1];
                first.x + ',' + first.y + ',' + second.z;
            ");
            Assert.AreEqual("1,2,6", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Indexer_WithLoop_Works() {
            var result = _ctx.Eval(@"
                var IntList = CS.System.Collections.Generic.List(CS.System.Int32);
                var list = new IntList();
                for (var i = 0; i < 5; i++) {
                    list.Add(i * 10);
                }
                var sum = 0;
                for (var i = 0; i < list.Count; i++) {
                    sum += list[i];
                }
                sum;
            ");
            Assert.AreEqual("100", result); // 0 + 10 + 20 + 30 + 40 = 100
            yield return null;
        }

        [UnityTest]
        public IEnumerator Indexer_CountAndLengthStillWork_Works() {
            // Ensure that Count property still works alongside indexer
            var result = _ctx.Eval(@"
                var IntList = CS.System.Collections.Generic.List(CS.System.Int32);
                var list = new IntList();
                list.Add(1);
                list.Add(2);
                list.Add(3);
                'count=' + list.Count + ',first=' + list[0] + ',last=' + list[list.Count - 1];
            ");
            Assert.AreEqual("count=3,first=1,last=3", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Indexer_ModifyInPlace_Works() {
            var result = _ctx.Eval(@"
                var IntList = CS.System.Collections.Generic.List(CS.System.Int32);
                var list = new IntList();
                list.Add(10);
                list[0] = list[0] * 2;  // Double the value
                list[0];
            ");
            Assert.AreEqual("20", result);
            yield return null;
        }

        // Async/Await Tests (C# Task to JS Promise)

        [UnityTest]
        public IEnumerator Async_ImmediateTaskInt_ReturnsDirectly() {
            // Task.FromResult returns an already-completed task
            // For already-completed tasks, we return the result directly (not a Promise)
            var result = _ctx.Eval(@"
                CS.OneJS.Tests.AsyncTestHelper.GetValueAsync(42);
            ");
            Assert.AreEqual("42", result, "Result should be 42");

            yield return null;
        }

        [UnityTest]
        public IEnumerator Async_DelayedTaskString_ResolvesAfterDelay() {
            // Call a C# async method that completes after a delay
            _ctx.Eval(@"
                var __asyncResult = null;
                var __asyncDone = false;
                var promise = CS.OneJS.Tests.AsyncTestHelper.DelayedMessageAsync('Hello Async', 50);
                promise.then(function(result) {
                    __asyncResult = result;
                    __asyncDone = true;
                });
            ");
            _ctx.ExecutePendingJobs();

            // Wait for the Task to complete
            yield return new WaitForSeconds(0.1f);

            // Process completed tasks
            QuickJSNative.ProcessCompletedTasks(_ctx);
            _ctx.ExecutePendingJobs();

            var done = _ctx.Eval("__asyncDone");
            Assert.AreEqual("true", done, "Promise should have resolved");

            var result = _ctx.Eval("__asyncResult");
            Assert.AreEqual("Hello Async", result, "Result should match the message");

            yield return null;
        }

        [UnityTest]
        public IEnumerator Async_TaskVoid_ResolvesWithNull() {
            // Call a C# async method with no return value
            _ctx.Eval(@"
                var __asyncResult = 'not_set';
                var __asyncDone = false;
                var promise = CS.OneJS.Tests.AsyncTestHelper.DoWorkAsync(50);
                promise.then(function(result) {
                    __asyncResult = result;
                    __asyncDone = true;
                });
            ");
            _ctx.ExecutePendingJobs();

            // Wait for the Task to complete
            yield return new WaitForSeconds(0.1f);

            // Process completed tasks
            QuickJSNative.ProcessCompletedTasks(_ctx);
            _ctx.ExecutePendingJobs();

            var done = _ctx.Eval("__asyncDone");
            Assert.AreEqual("true", done, "Promise should have resolved");

            var result = _ctx.Eval("__asyncResult");
            Assert.AreEqual("null", result, "Task without return value should resolve to null");

            yield return null;
        }

        [UnityTest]
        public IEnumerator Async_FailingTask_Rejects() {
            // Call a C# async method that throws an exception
            _ctx.Eval(@"
                var __asyncError = null;
                var __asyncDone = false;
                var promise = CS.OneJS.Tests.AsyncTestHelper.FailingAsync('Test error message');
                promise.then(function(result) {
                    __asyncDone = true;
                }).catch(function(error) {
                    __asyncError = error.message;
                    __asyncDone = true;
                });
            ");
            _ctx.ExecutePendingJobs();

            // Wait for the Task to fail
            yield return new WaitForSeconds(0.1f);

            // Process completed tasks
            QuickJSNative.ProcessCompletedTasks(_ctx);
            _ctx.ExecutePendingJobs();

            var done = _ctx.Eval("__asyncDone");
            Assert.AreEqual("true", done, "Promise should have settled");

            var error = _ctx.Eval("__asyncError");
            Assert.IsTrue(error.Contains("Test error message"), $"Error should contain the message, got: {error}");

            yield return null;
        }

        // An already-faulted or canceled Task used to come back as the string
        // {"__csError":...}, which await took as a success value, so catch never ran.
        const string AwaitAndRecord = @"
            var __settledValue = null;
            var __settledError = null;
            var __settled = false;
            (async function() {
                try { __settledValue = String(await CALL); }
                catch (e) { __settledError = e.message; }
                __settled = true;
            })();
        ";

        IEnumerator AwaitCall(string call) {
            _ctx.Eval(AwaitAndRecord.Replace("CALL", call));
            _ctx.ExecutePendingJobs();
            yield return null;
            QuickJSNative.ProcessCompletedTasks(_ctx);
            _ctx.ExecutePendingJobs();
        }

        [UnityTest]
        public IEnumerator Async_AlreadyFaultedTask_Rejects() {
            yield return AwaitCall("CS.OneJS.Tests.AsyncTestHelper.AlreadyFaulted('faulted early')");
            Assert.AreEqual("true", _ctx.Eval("__settled"), "The await should have settled");
            Assert.AreEqual("faulted early", _ctx.Eval("__settledError"), $"Expected a rejection, got value {_ctx.Eval("__settledValue")}");
        }

        [UnityTest]
        public IEnumerator Async_AlreadyCanceledTask_Rejects() {
            yield return AwaitCall("CS.OneJS.Tests.AsyncTestHelper.AlreadyCanceled()");
            Assert.AreEqual("true", _ctx.Eval("__settled"), "The await should have settled");
            Assert.AreEqual("Task was canceled", _ctx.Eval("__settledError"), $"Expected a rejection, got value {_ctx.Eval("__settledValue")}");
        }

        [UnityTest]
        public IEnumerator Async_ThrowBeforeFirstAwait_Rejects() {
            yield return AwaitCall("CS.OneJS.Tests.AsyncTestHelper.ThrowsBeforeAwait('bad argument')");
            Assert.AreEqual("true", _ctx.Eval("__settled"), "The await should have settled");
            Assert.AreEqual("bad argument", _ctx.Eval("__settledError"), $"Expected a rejection, got value {_ctx.Eval("__settledValue")}");
        }

        [UnityTest]
        public IEnumerator Async_TaskReturnsGameObject_WrapsAsHandle() {
            // Task.FromResult returns an already-completed task
            // For already-completed tasks, we return the result directly (not a Promise)
            // This is more efficient and matches synchronous behavior
            _ctx.Eval(@"
                var result = CS.OneJS.Tests.AsyncTestHelper.CreateGameObjectAsync('AsyncTestGO');
            ");
            _ctx.ExecutePendingJobs();

            var name = _ctx.Eval("result.name");
            Assert.AreEqual("AsyncTestGO", name, "Should be able to access GameObject properties directly");

            // Cleanup
            _ctx.Eval("CS.UnityEngine.Object.Destroy(result)");
            yield return null;
        }

        [UnityTest]
        public IEnumerator Async_AwaitSyntax_Works() {
            // Test using async/await syntax in JS (wrapped in async IIFE)
            _ctx.Eval(@"
                var __asyncResult = null;
                var __asyncDone = false;
                (async function() {
                    try {
                        var result = await CS.OneJS.Tests.AsyncTestHelper.GetValueAsync(100);
                        __asyncResult = result;
                        __asyncDone = true;
                    } catch (e) {
                        __asyncResult = 'error: ' + e.message;
                        __asyncDone = true;
                    }
                })();
            ");
            _ctx.ExecutePendingJobs();

            // Process completed tasks
            QuickJSNative.ProcessCompletedTasks(_ctx);
            _ctx.ExecutePendingJobs();

            var done = _ctx.Eval("__asyncDone");
            Assert.AreEqual("true", done, "Async function should have completed");

            var result = _ctx.Eval("__asyncResult");
            Assert.AreEqual("100", result, "Result should be 100");

            yield return null;
        }

        [UnityTest]
        public IEnumerator Async_MultipleAwaits_Work() {
            // Test chaining multiple async calls
            _ctx.Eval(@"
                var __asyncResult = null;
                var __asyncDone = false;
                (async function() {
                    var a = await CS.OneJS.Tests.AsyncTestHelper.GetValueAsync(10);
                    var b = await CS.OneJS.Tests.AsyncTestHelper.GetValueAsync(20);
                    var c = await CS.OneJS.Tests.AsyncTestHelper.GetValueAsync(30);
                    __asyncResult = a + b + c;
                    __asyncDone = true;
                })();
            ");
            _ctx.ExecutePendingJobs();

            // Process tasks multiple times (one per await)
            for (int i = 0; i < 5; i++) {
                QuickJSNative.ProcessCompletedTasks(_ctx);
                _ctx.ExecutePendingJobs();
            }

            var done = _ctx.Eval("__asyncDone");
            Assert.AreEqual("true", done, "Async function should have completed");

            var result = _ctx.Eval("__asyncResult");
            Assert.AreEqual("60", result, "Sum should be 60");

            yield return null;
        }

        // Array Marshaling Tests

        [UnityTest]
        public IEnumerator Array_Float32Array_ToFloatArray_Works() {
            // Test passing Float32Array to a C# method expecting float[]
            var result = _ctx.Eval(@"
                var arr = new Float32Array([1.5, 2.5, 3.5, 4.5]);
                CS.OneJS.Tests.ArrayTestHelper.SumFloatArray(arr);
            ");
            Assert.AreEqual("12", result); // 1.5 + 2.5 + 3.5 + 4.5 = 12
            yield return null;
        }

        [UnityTest]
        public IEnumerator Array_Int32Array_ToIntArray_Works() {
            // Test passing Int32Array to a C# method expecting int[]
            var result = _ctx.Eval(@"
                var arr = new Int32Array([10, 20, 30, 40]);
                CS.OneJS.Tests.ArrayTestHelper.SumIntArray(arr);
            ");
            Assert.AreEqual("100", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Array_JsArray_ToIntArray_Works() {
            // Test passing JS array to a C# method expecting int[]
            var result = _ctx.Eval(@"
                var arr = [1, 2, 3, 4, 5];
                CS.OneJS.Tests.ArrayTestHelper.SumIntArray(arr);
            ");
            Assert.AreEqual("15", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Array_JsArray_ToFloatArray_Works() {
            // Test passing JS array with floats to a C# method
            var result = _ctx.Eval(@"
                var arr = [0.5, 1.5, 2.5];
                CS.OneJS.Tests.ArrayTestHelper.SumFloatArray(arr);
            ");
            Assert.AreEqual("4.5", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Array_JsObjectArray_ToVector3Array_Works() {
            // Test passing JS array of {x,y,z} objects to Vector3[]
            var result = _ctx.Eval(@"
                var arr = [
                    { x: 1, y: 2, z: 3 },
                    { x: 4, y: 5, z: 6 }
                ];
                var sum = CS.OneJS.Tests.ArrayTestHelper.SumVector3Array(arr);
                sum.x + ',' + sum.y + ',' + sum.z;
            ");
            Assert.AreEqual("5,7,9", result); // (1+4, 2+5, 3+6)
            yield return null;
        }

        [UnityTest]
        public IEnumerator Array_JsTupleArray_ToVector3Array_Works() {
            // Test passing JS array of [x,y,z] tuples to Vector3[]
            var result = _ctx.Eval(@"
                var arr = [
                    [1, 0, 0],
                    [0, 1, 0],
                    [0, 0, 1]
                ];
                var sum = CS.OneJS.Tests.ArrayTestHelper.SumVector3Array(arr);
                sum.x + ',' + sum.y + ',' + sum.z;
            ");
            Assert.AreEqual("1,1,1", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Array_EmptyTypedArray_Works() {
            // Test passing empty typed array (TypedArrays have explicit type info)
            var result = _ctx.Eval(@"
                var arr = new Int32Array(0);
                CS.OneJS.Tests.ArrayTestHelper.SumIntArray(arr);
            ");
            Assert.AreEqual("0", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Array_JsColorArray_ToColorArray_Works() {
            // Test passing JS array of {r,g,b,a} objects to Color[]
            var result = _ctx.Eval(@"
                var colors = [
                    { r: 1, g: 0, b: 0, a: 1 },
                    { r: 0, g: 1, b: 0, a: 1 }
                ];
                var avg = CS.OneJS.Tests.ArrayTestHelper.AverageColors(colors);
                avg.r + ',' + avg.g + ',' + avg.b;
            ");
            Assert.AreEqual("0.5,0.5,0", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Array_StringArray_Works() {
            // Test passing JS string array
            var result = _ctx.Eval(@"
                var arr = ['Hello', ' ', 'World'];
                CS.OneJS.Tests.ArrayTestHelper.JoinStrings(arr);
            ");
            Assert.AreEqual("Hello World", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Array_LargeArray_Works() {
            // Test with a larger array to ensure no performance/memory issues
            var result = _ctx.Eval(@"
                var arr = new Float32Array(1000);
                for (var i = 0; i < 1000; i++) arr[i] = 1;
                CS.OneJS.Tests.ArrayTestHelper.SumFloatArray(arr);
            ");
            Assert.AreEqual("1000", result);
            yield return null;
        }

        // A JS array into a List<T> parameter, constructor or property (#151)

        [UnityTest]
        public IEnumerator List_JsArray_ToIntList_Works() {
            var result = _ctx.Eval("CS.OneJS.Tests.ArrayTestHelper.CountIntList([1, 2, 3])");
            Assert.AreEqual("3", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator List_Float32Array_ToFloatList_Works() {
            var result = _ctx.Eval("CS.OneJS.Tests.ArrayTestHelper.SumFloatList(new Float32Array([0.5, 1.5]))");
            Assert.AreEqual("2", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator List_JsIntegers_ToFloatList_ConvertEachElement() {
            var result = _ctx.Eval("CS.OneJS.Tests.ArrayTestHelper.SumFloatList([1, 2])");
            Assert.AreEqual("3", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator List_JsObjectArray_ToVector3List_Works() {
            var result = _ctx.Eval(@"
                var sum = CS.OneJS.Tests.ArrayTestHelper.SumVector3List([{ x: 1, y: 2, z: 3 }, { x: 4, y: 5, z: 6 }]);
                sum.x + ',' + sum.y + ',' + sum.z;
            ");
            Assert.AreEqual("5,7,9", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator List_EmptyJsArray_ToIntList_Works() {
            var result = _ctx.Eval("CS.OneJS.Tests.ArrayTestHelper.CountIntList([])");
            Assert.AreEqual("0", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator List_OverloadedOnArrayAndList_AJsArrayKeepsTheArray() {
            // Mesh.SetVertices is overloaded the same way. The List<T> overload is declared first,
            // so taking the first overload a JS array can reach would pick it.
            var result = _ctx.Eval(@"
                var list = new (CS.System.Collections.Generic.List(CS.System.Int32))();
                CS.OneJS.Tests.ArrayTestHelper.Which([1, 2]) + ',' + CS.OneJS.Tests.ArrayTestHelper.Which(list);
            ");
            Assert.AreEqual("array,list", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator List_JsArray_ToConstructorAndSetter_Works() {
            var result = _ctx.Eval(@"
                var holder = new CS.OneJS.Tests.ListHolder([1, 2, 3]);
                var counted = holder.Items.Count;
                holder.Items = [4, 5];
                counted + ',' + holder.Items.Count + ',' + new CS.OneJS.Tests.ListOrArray([1]).From;
            ");
            Assert.AreEqual("3,2,array", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator List_JsArrayOfTheWrongElements_IsStillRefused() {
            var result = _ctx.Eval(@"
                try { CS.OneJS.Tests.ArrayTestHelper.CountIntList(['a', 'b']); 'called' } catch (e) { 'refused' }
            ");
            Assert.AreEqual("refused", result);
            yield return null;
        }

        // Int64/UInt64 Tests

        [UnityTest]
        public IEnumerator Long_ReturnZero_Works() {
            var result = _ctx.Eval("CS.OneJS.Tests.Int64TestHelper.GetLongZero()");
            Assert.AreEqual("0", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Long_ReturnSmallValue_Works() {
            var result = _ctx.Eval("CS.OneJS.Tests.Int64TestHelper.GetLongSmall()");
            Assert.AreEqual("42", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Long_ReturnNegative_Works() {
            var result = _ctx.Eval("CS.OneJS.Tests.Int64TestHelper.GetLongNegative()");
            Assert.AreEqual("-12345", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Long_ReturnMaxSafeInteger_Works() {
            var result = _ctx.Eval("CS.OneJS.Tests.Int64TestHelper.GetLongMaxSafe()");
            Assert.AreEqual("9007199254740991", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Long_ReturnMinSafeInteger_Works() {
            var result = _ctx.Eval("CS.OneJS.Tests.Int64TestHelper.GetLongMinSafe()");
            Assert.AreEqual("-9007199254740991", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator ULong_ReturnZero_Works() {
            var result = _ctx.Eval("CS.OneJS.Tests.Int64TestHelper.GetULongZero()");
            Assert.AreEqual("0", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator ULong_ReturnSmallValue_Works() {
            var result = _ctx.Eval("CS.OneJS.Tests.Int64TestHelper.GetULongSmall()");
            Assert.AreEqual("42", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator ULong_ReturnLargeValue_Works() {
            var result = _ctx.Eval("CS.OneJS.Tests.Int64TestHelper.GetULongLarge()");
            Assert.AreEqual("9007199254740991", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Long_RoundTrip_Works() {
            // Pass a value from JS to C# and back
            var result = _ctx.Eval("CS.OneJS.Tests.Int64TestHelper.EchoLong(12345)");
            Assert.AreEqual("12345", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator ULong_RoundTrip_Works() {
            var result = _ctx.Eval("CS.OneJS.Tests.Int64TestHelper.EchoULong(67890)");
            Assert.AreEqual("67890", result);
            yield return null;
        }

        [UnityTest]
        public IEnumerator ULong_IsNumeric_NotObjectHandle() {
            // Verify ulong arrives as a number, not a C# object proxy
            var result = _ctx.Eval("typeof CS.OneJS.Tests.Int64TestHelper.GetULongSmall()");
            Assert.AreEqual("number", result);
            yield return null;
        }
    }

    // Array Test Helper
    public static class ArrayTestHelper {
        public static float SumFloatArray(float[] arr) {
            if (arr == null || arr.Length == 0) return 0;
            float sum = 0;
            for (int i = 0; i < arr.Length; i++) sum += arr[i];
            return sum;
        }

        public static int SumIntArray(int[] arr) {
            if (arr == null || arr.Length == 0) return 0;
            int sum = 0;
            for (int i = 0; i < arr.Length; i++) sum += arr[i];
            return sum;
        }

        public static Vector3 SumVector3Array(Vector3[] arr) {
            if (arr == null || arr.Length == 0) return Vector3.zero;
            Vector3 sum = Vector3.zero;
            for (int i = 0; i < arr.Length; i++) sum += arr[i];
            return sum;
        }

        public static Color AverageColors(Color[] arr) {
            if (arr == null || arr.Length == 0) return Color.black;
            float r = 0, g = 0, b = 0, a = 0;
            for (int i = 0; i < arr.Length; i++) {
                r += arr[i].r;
                g += arr[i].g;
                b += arr[i].b;
                a += arr[i].a;
            }
            int n = arr.Length;
            return new Color(r / n, g / n, b / n, a / n);
        }

        public static string JoinStrings(string[] arr) {
            if (arr == null || arr.Length == 0) return "";
            return string.Join("", arr);
        }

        public static int CountIntList(List<int> list) => list == null ? -1 : list.Count;

        public static float SumFloatList(List<float> list) {
            float sum = 0;
            foreach (var x in list) sum += x;
            return sum;
        }

        public static Vector3 SumVector3List(List<Vector3> list) {
            Vector3 sum = Vector3.zero;
            foreach (var v in list) sum += v;
            return sum;
        }

        // Declared before the array overload on purpose: see List_OverloadedOnArrayAndList_AJsArrayKeepsTheArray.
        public static string Which(List<int> list) => "list";
        public static string Which(int[] arr) => "array";
    }

    public class ListHolder {
        public List<int> Items { get; set; }
        public ListHolder(List<int> items) { Items = items; }
    }

    public class ListOrArray {
        public string From;
        public ListOrArray(List<int> items) { From = "list"; }
        public ListOrArray(int[] items) { From = "array"; }
    }

    // Overloaded on the two types four packed floats can stand for
    public static class QuaternionTestHelper {
        public static string Which(Quaternion value) => "quaternion";
        public static string Which(Vector4 value) => "vector4";
    }

    // Int64/UInt64 Test Helper
    public static class Int64TestHelper {
        public static long GetLongZero() => 0L;
        public static long GetLongSmall() => 42L;
        public static long GetLongNegative() => -12345L;
        public static long GetLongMaxSafe() => 9007199254740991L; // 2^53 - 1 (Number.MAX_SAFE_INTEGER)
        public static long GetLongMinSafe() => -9007199254740991L;
        public static ulong GetULongZero() => 0UL;
        public static ulong GetULongSmall() => 42UL;
        public static ulong GetULongLarge() => 9007199254740991UL; // 2^53 - 1
        public static long EchoLong(long value) => value;
        public static ulong EchoULong(ulong value) => value;
    }
}

