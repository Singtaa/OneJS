using System;
using System.Diagnostics;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UIElements;

namespace OneJS.Tests.Editor {
    /// <summary>
    /// A style value in its CSS spelling ("middle-left") reaches C# as a string. It used to be
    /// parsed as written first, so every one with a hyphen threw and was caught on each render.
    /// </summary>
    public class EnumNameConversionTests {
        [TestCase("middle-left", TextAnchor.MiddleLeft)]
        [TestCase("MiddleLeft", TextAnchor.MiddleLeft)]
        [TestCase("middleleft", TextAnchor.MiddleLeft)]
        [TestCase("lower-center", TextAnchor.LowerCenter)]
        public void AStyleTakesBothSpellings(string name, TextAnchor expected) {
            var style = (StyleEnum<TextAnchor>)QuickJSNative.ConvertToTargetType(name, typeof(StyleEnum<TextAnchor>));
            Assert.AreEqual(expected, style.value);
        }

        [TestCase("flex-start", Align.FlexStart)]
        [TestCase("stretch", Align.Stretch)]
        public void APlainEnumTakesBothSpellings(string name, Align expected) {
            Assert.AreEqual(expected, QuickJSNative.ConvertToTargetType(name, typeof(Align)));
        }

        [Test]
        public void ANameTheEnumDoesNotHaveIsRefused() {
            Assert.IsFalse(QuickJSNative.TryParseEnum(typeof(Align), "no-such-name", out _));
            Assert.IsFalse(QuickJSNative.TryParseEnum(typeof(Align), "", out _));
        }

        /// <summary>The best of a few rounds, so a garbage collection in one does not count.</summary>
        static double Cost(string name) {
            var best = double.MaxValue;
            for (var round = 0; round < 7; round++) {
                var watch = Stopwatch.StartNew();
                for (var i = 0; i < 500; i++) QuickJSNative.ConvertToTargetType(name, typeof(StyleEnum<Align>));
                best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
            }
            return best;
        }

        /// <summary>
        /// Mono does not report an exception that is caught, so this looks at what one costs: many times
        /// the parse. A second look at the name costs less than twice it.
        /// </summary>
        [Test]
        public void AHyphenCostsNoException() {
            Assert.Less(Cost("flex-start"), Cost("stretch") * 6);
        }
    }
}
