using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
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

        /// <summary>How a name was read before its answer was remembered: as written, then without its hyphens.</summary>
        static object ReadAnew(Type type, string name) {
            try { return Enum.Parse(type, name, true); } catch { }
            var joined = string.Concat(name.Split('-', '_').Select(p => p.Length == 0 ? p : char.ToUpperInvariant(p[0]) + p.Substring(1)));
            if (joined == name) return null;
            try { return Enum.Parse(type, joined, true); } catch { return null; }
        }

        /// <summary>Every enum a style takes, every name it has, in every spelling, asked twice: the second answer is a remembered one.</summary>
        [Test]
        public void EveryStyleEnumReadsEverySpellingAsBefore() {
            var enums = typeof(IStyle).GetProperties().Select(p => p.PropertyType)
                .Where(t => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(StyleEnum<>)).Select(t => t.GetGenericArguments()[0]).Distinct().ToArray();
            Assert.Greater(enums.Length, 10);
            foreach (var type in enums) {
                var style = typeof(StyleEnum<>).MakeGenericType(type);
                foreach (var name in Enum.GetNames(type)) {
                    var hyphened = Regex.Replace(name, "(?<!^)([A-Z])", "-$1").ToLowerInvariant();
                    foreach (var spelling in new[] { name, name.ToLowerInvariant(), name.ToUpperInvariant(), hyphened, hyphened.Replace('-', '_'), $" {name} ", Convert.ToInt32(Enum.Parse(type, name)).ToString() }) {
                        var expected = ReadAnew(type, spelling);
                        Assert.IsNotNull(expected, $"{type.Name} {spelling}");
                        for (var i = 0; i < 2; i++) {
                            Assert.AreEqual(expected, QuickJSNative.ConvertToTargetType(spelling, type), $"{type.Name} {spelling}");
                            Assert.AreEqual(Activator.CreateInstance(style, expected), QuickJSNative.ConvertToTargetType(spelling, style), $"{style.Name} {spelling}");
                        }
                    }
                }
                foreach (var wrong in new[] { "no-such-name", "nosuchname", "", "-", "row row" }) {
                    Assert.IsNull(ReadAnew(type, wrong), $"{type.Name} {wrong}");
                    for (var i = 0; i < 2; i++) {
                        Assert.IsFalse(QuickJSNative.TryParseEnum(type, wrong, out var none));
                        Assert.IsNull(none);
                        Assert.AreEqual(wrong, QuickJSNative.ConvertToTargetType(wrong, type));
                    }
                }
            }
        }

        [Test]
        public void AStyleSetFromJsTakesItsWordAndWarnsOfAWrongOne() {
            var element = new VisualElement();
            var styles = new Dictionary<string, object> { ["unityTextAlign"] = "middle-left", ["flexDirection"] = "row-reverse", ["alignItems"] = null };
            StyleBridge.ApplyStyles(element, styles);
            Assert.AreEqual(TextAnchor.MiddleLeft, element.style.unityTextAlign.value);
            Assert.AreEqual(FlexDirection.RowReverse, element.style.flexDirection.value);
            Assert.AreEqual(StyleKeyword.Null, element.style.alignItems.keyword);
            LogAssert.Expect(LogType.Warning, new Regex("ApplyStyles failed for 'flexDirection'"));
            StyleBridge.ApplyStyles(element, new Dictionary<string, object> { ["flexDirection"] = "sideways" });
            Assert.AreEqual(FlexDirection.RowReverse, element.style.flexDirection.value);
        }

        /// <summary>Names made up as an app runs stop being remembered, and are still read right.</summary>
        [Test]
        public void EndlessNamesAreReadWithoutBeingKept() {
            for (var i = 0; i < QuickJSNative.EnumNamesKept + 10; i++) Assert.IsFalse(QuickJSNative.TryParseEnum(typeof(Align), "made-up-" + i, out _));
            Assert.IsTrue(QuickJSNative.TryParseEnum(typeof(Align), "fLeX-eNd", out var end));
            Assert.AreEqual(Align.FlexEnd, end);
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
