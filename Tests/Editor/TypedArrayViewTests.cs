using System;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace OneJS.Tests {
    /// <summary>The C# side the scripts below call.</summary>
    public static class TypedArrayViewReader {
        public static TypedArrayView kept;

        public static string Sum(TypedArrayView numbers) {
            if (numbers == null) return "null";
            float sum = 0;
            foreach (float n in numbers.As<float>()) sum += n;
            return $"{numbers.ElementType.Name} {numbers.Length} {sum}";
        }

        public static string Kind(int before, TypedArrayView a, string between, TypedArrayView b) => $"{before} {a.ElementType.Name} {between} {b.ElementType.Name} {b.Length}";

        public static float LastY(TypedArrayView points) => points.As<Vector3>()[^1].y;

        public static void Keep(TypedArrayView numbers) => kept = numbers;

        public static void KeepAndThrow(TypedArrayView numbers) {
            kept = numbers;
            throw new Exception("on purpose");
        }

        // One name, a view in one overload and none in the other.
        public static string Either(TypedArrayView numbers) => "view";
        public static string Either(string text) => text;
    }

    /// <summary>What a method that takes a TypedArrayView is given from JavaScript, and until when.</summary>
    public class TypedArrayViewTests {
        const string R = "CS.OneJS.Tests.TypedArrayViewReader";

        QuickJSContext _ctx;

        [SetUp]
        public void SetUp() {
            _ctx = new QuickJSContext();
            TypedArrayViewReader.kept = null;
        }

        [TearDown]
        public void TearDown() {
            _ctx.Dispose();
            QuickJSNative.ClearAllHandles();
        }

        [TestCase("new Float32Array([1, 2, 3.5])", "Single 3 6.5")]
        [TestCase("new Float32Array([1, 2, 3, 4]).subarray(1, 3)", "Single 2 5")]
        [TestCase("new Float32Array(0)", "Single 0 0")]
        [TestCase("null", "null")]
        public void ItReadsTheNumbersTheScriptHas(string script, string expected) {
            Assert.That(_ctx.Eval($"{R}.Sum({script})"), Is.EqualTo(expected));
        }

        [TestCase("Uint8Array", "Byte")]
        [TestCase("Uint16Array", "UInt16")]
        [TestCase("Int32Array", "Int32")]
        [TestCase("Uint32Array", "UInt32")]
        [TestCase("Float64Array", "Double")]
        public void ItKnowsItsKind_AmongOtherArguments(string kind, string element) {
            Assert.That(_ctx.Eval($"{R}.Kind(7, new Float32Array(2), 'and', new {kind}(5))"), Is.EqualTo($"7 Single and {element} 5"));
        }

        [Test]
        public void ItsBytesReadAsVectors() {
            Assert.That(_ctx.Eval($"'' + {R}.LastY(new Float32Array([1, 2, 3, 4, 5, 6]))"), Is.EqualTo("5"));
        }

        [Test]
        public void ItIsOverWhenTheCallReturns_OrThrows() {
            _ctx.Eval($"{R}.Keep(new Float32Array(4))");
            Assert.That(TypedArrayViewReader.kept.Length, Is.EqualTo(4));
            Assert.Throws<InvalidOperationException>(() => TypedArrayViewReader.kept.As<float>());

            _ctx.Eval($"try {{ {R}.KeepAndThrow(new Float32Array(5)) }} catch (e) {{}}");
            Assert.That(TypedArrayViewReader.kept.Length, Is.EqualTo(5));
            Assert.Throws<InvalidOperationException>(() => TypedArrayViewReader.kept.As<float>());
        }

        [Test]
        public void AnotherOverloadStillAnswers() {
            Assert.That(_ctx.Eval($"{R}.Either(new Float32Array(1)) + {R}.Either(' text')"), Is.EqualTo("view text"));
        }

        [Test]
        public void ACSharpArrayPassesAsOne_AndStaysReadable() {
            Assert.That(TypedArrayViewReader.Sum(new[] { 1f, 2f }), Is.EqualTo("Single 2 3"));
            TypedArrayViewReader.Keep(new uint[] { 1, 2, 3 });
            Assert.That(TypedArrayViewReader.kept.As<uint>().ToArray(), Is.EqualTo(new uint[] { 1, 2, 3 }));
            TypedArrayViewReader.Keep(new[] { -1 });
            Assert.That(TypedArrayViewReader.kept.As<int>()[0], Is.EqualTo(-1));
            TypedArrayViewReader.Keep(new ushort[] { 9 });
            Assert.That(TypedArrayViewReader.kept.As<ushort>()[0], Is.EqualTo(9));
            TypedArrayViewReader.Keep(new byte[] { 0, 0, 128, 63 });
            Assert.That(TypedArrayViewReader.kept.As<byte>()[2], Is.EqualTo(128));
            Assert.That(TypedArrayViewReader.kept.As<float>()[0], Is.EqualTo(1f));
            TypedArrayViewReader.Keep((float[])null);
            Assert.That(TypedArrayViewReader.kept, Is.Null);
        }
    }
}
