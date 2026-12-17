using System;
using System.Collections;
using NUnit.Framework;
using Unity.Profiling;
using UnityEngine.TestTools;
using Debug = UnityEngine.Debug;

namespace OneJS.Tests {
    /// <summary>
    /// Two members of one type that differ only in the length of their names, read
    /// through the reflection path (neither has a fast path).
    /// </summary>
    public static class MemberNameProbe {
        public static int A => 1;

        public static int AMemberWhoseNameIsLongEnoughThatDecodingItOnEveryCallWouldShowUpClearlyInTheAllocationCount => 1;
    }

    /// <summary>
    /// Every call from JS names its type and member as UTF-8, and a HUD that reads a
    /// dozen properties each frame sends the same names every frame. Decoding them
    /// into new strings per call made garbage in proportion to the names' length; a
    /// repeated name has to cost nothing.
    /// </summary>
    [TestFixture]
    public class MemberNameDecodingTests {
        const string ShortGet = "CS.OneJS.Tests.MemberNameProbe.A";
        const string LongGet = "CS.OneJS.Tests.MemberNameProbe.AMemberWhoseNameIsLongEnoughThatDecodingItOnEveryCallWouldShowUpClearlyInTheAllocationCount";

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

        [UnityTest]
        public IEnumerator BothProbesRead() {
            Assert.AreEqual("1", _ctx.Eval(ShortGet));
            Assert.AreEqual("1", _ctx.Eval(LongGet));
            yield return null;
        }

        /// <summary>
        /// The long name is 90 characters longer, so a call that decodes it into a
        /// new string allocates about 180 bytes more than one reading A. Measured the
        /// way the fast-path allocation tests measure (least of three frames, in one
        /// Eval of a thousand calls), the two must cost the same to within a byte
        /// a call.
        /// </summary>
        [UnityTest]
        public IEnumerator ARepeatedMemberNameIsNotDecodedAgain() {
            const int calls = 1000;
            long shortBytes = 0, longBytes = 0;
            yield return LeastAllocated(ShortGet, calls, b => shortBytes = b);
            yield return LeastAllocated(LongGet, calls, b => longBytes = b);
            double perCall = (longBytes - shortBytes) / (double)calls;
            Debug.Log($"[MemberNameAlloc] long name costs {perCall:0.##} bytes a call more than a short one ({longBytes} against {shortBytes} for {calls} calls)");
            Assert.Less(longBytes - shortBytes, calls, $"Reading a member with a long name allocates {perCall:0.##} bytes a call more than one with a short name, so the name is decoded on every call");
        }

        IEnumerator LeastAllocated(string call, int calls, Action<long> bytes) {
            var loop = $"for (let i = 0; i < {calls}; i++) {{ {call} }}; 0";
            // First use resolves the type and caches the property: not what is measured
            _ctx.Eval(loop);
            yield return null;
            long least = long.MaxValue;
            for (int i = 0; i < 3; i++) {
                using var allocated = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
                Assert.IsTrue(allocated.Valid, "This editor does not record GC Allocated In Frame, so nothing can be measured");
                yield return null;
                _ctx.Eval(loop);
                yield return null;
                least = Math.Min(least, allocated.LastValue);
            }
            bytes(least);
        }
    }
}
