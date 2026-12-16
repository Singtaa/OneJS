using System;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UIElements;

namespace OneJS.Tests {
    /// <summary>
    /// onejs-react sends lengths, colours and enums to StyleBridge as plain data
    /// ({ value, unit }, { keyword }, { r, g, b, a }, a member name) instead of
    /// building each C# struct with its own crossing. Every key it sends that way
    /// is applied here from JS and read back from IStyle, so a key StyleBridge
    /// cannot read in that shape fails by name.
    /// </summary>
    [TestFixture]
    public class StyleBridgePlainDataTests {
        static readonly string[] LengthKeys = {
            "width", "height", "minWidth", "minHeight", "maxWidth", "maxHeight",
            "top", "right", "bottom", "left",
            "marginTop", "marginRight", "marginBottom", "marginLeft",
            "paddingTop", "paddingRight", "paddingBottom", "paddingLeft",
            "flexBasis",
            "borderTopLeftRadius", "borderTopRightRadius", "borderBottomLeftRadius", "borderBottomRightRadius",
            "fontSize", "letterSpacing", "wordSpacing", "unityParagraphSpacing",
        };

        // Keys that take a keyword in USS: the { keyword } shape is sent for these
        static readonly string[] KeywordKeys = {
            "width", "height", "minWidth", "minHeight", "maxWidth", "maxHeight",
            "top", "right", "bottom", "left",
            "marginTop", "marginRight", "marginBottom", "marginLeft", "flexBasis",
        };

        static readonly string[] ColorKeys = {
            "color", "backgroundColor",
            "borderTopColor", "borderRightColor", "borderBottomColor", "borderLeftColor",
            "unityTextOutlineColor", "unityBackgroundImageTintColor",
        };

        static readonly (string key, string member)[] EnumKeys = {
            ("flexDirection", "RowReverse"), ("flexWrap", "Wrap"),
            ("alignItems", "Center"), ("alignSelf", "FlexEnd"), ("alignContent", "Stretch"),
            ("justifyContent", "SpaceBetween"), ("position", "Absolute"), ("overflow", "Hidden"),
            ("display", "None"), ("visibility", "Hidden"), ("whiteSpace", "NoWrap"),
            ("textOverflow", "Ellipsis"), ("unityFontStyleAndWeight", "Bold"),
            ("unityTextOverflowPosition", "Middle"), ("unityOverflowClipBox", "ContentBox"),
        };

        QuickJSContext _ctx;
        VisualElement _element;

        [SetUp]
        public void SetUp() {
            _ctx = new QuickJSContext();
            _element = new VisualElement();
            var handle = QuickJSNative.RegisterObject(_element);
            _ctx.Eval($"globalThis.el = __csHelpers.wrapObject('UnityEngine.UIElements.VisualElement', {handle})");
        }

        [TearDown]
        public void TearDown() {
            _ctx?.Dispose();
            _ctx = null;
            QuickJSNative.ClearAllHandles();
        }

        void Apply(string key, string valueJs) {
            _ctx.Eval($"CS.OneJS.StyleBridge.ApplyStyles(el, {{ {key}: {valueJs} }})");
        }

        static object Read(IStyle style, string key) {
            var prop = typeof(IStyle).GetProperty(key, BindingFlags.Public | BindingFlags.Instance);
            Assert.IsNotNull(prop, $"IStyle has no '{key}'");
            return prop.GetValue(style);
        }

        [Test]
        public void EveryLengthKey_TakesValueAndUnit() {
            foreach (var key in LengthKeys) {
                Apply(key, "{ value: 12, unit: CS.UnityEngine.UIElements.LengthUnit.Pixel }");
                var length = (StyleLength)Read(_element.style, key);
                Assert.AreEqual(12f, length.value.value, key);
                Assert.AreEqual(LengthUnit.Pixel, length.value.unit, key);

                Apply(key, "{ value: 40, unit: CS.UnityEngine.UIElements.LengthUnit.Percent }");
                length = (StyleLength)Read(_element.style, key);
                Assert.AreEqual(40f, length.value.value, key + " percent");
                Assert.AreEqual(LengthUnit.Percent, length.value.unit, key + " percent");
            }
        }

        [Test]
        public void EveryKeywordKey_TakesAKeyword() {
            foreach (var key in KeywordKeys) {
                Apply(key, "{ value: 12, unit: 0 }");
                Apply(key, "{ keyword: CS.UnityEngine.UIElements.StyleKeyword.Auto }");
                var length = (StyleLength)Read(_element.style, key);
                Assert.AreEqual(StyleKeyword.Auto, length.keyword, key);
            }
            Apply("width", "{ keyword: CS.UnityEngine.UIElements.StyleKeyword.Initial }");
            Assert.AreEqual(StyleKeyword.Initial, _element.style.width.keyword);
        }

        [Test]
        public void EveryColorKey_TakesRGBA() {
            foreach (var key in ColorKeys) {
                Apply(key, "{ r: 0.25, g: 0.5, b: 0.75, a: 0.5 }");
                var color = (StyleColor)Read(_element.style, key);
                Assert.AreEqual(new Color(0.25f, 0.5f, 0.75f, 0.5f), color.value, key);
            }
        }

        [Test]
        public void EveryEnumKey_TakesTheMemberName() {
            foreach (var (key, member) in EnumKeys) {
                Apply(key, $"'{member}'");
                var styleEnum = Read(_element.style, key);
                var value = styleEnum.GetType().GetProperty("value").GetValue(styleEnum);
                Assert.AreEqual(member, value.ToString(), key);
            }
        }

        [Test]
        public void ManyKeysInOneBatch_AllApply() {
            _ctx.Eval(@"CS.OneJS.StyleBridge.ApplyStyles(el, {
                width: { value: 30, unit: 0 }, color: { r: 1, g: 0, b: 0, a: 1 },
                flexDirection: 'Row', opacity: 0.5 })");
            Assert.AreEqual(30f, _element.style.width.value.value);
            Assert.AreEqual(Color.red, _element.style.color.value);
            Assert.AreEqual(FlexDirection.Row, _element.style.flexDirection.value);
            Assert.AreEqual(0.5f, _element.style.opacity.value);
        }

        [Test]
        public void TheRuntimeSaysItTakesPlainTransforms() {
            Assert.AreEqual("true", _ctx.Eval("CS.OneJS.StyleBridge.TakesPlainTransforms === true"));
        }

        [Test]
        public void Transforms_TakePlainData() {
            _ctx.Eval(@"CS.OneJS.StyleBridge.ApplyStyles(el, {
                scale: 1.3, rotate: 45,
                translate: [{ value: 10, unit: 0 }, { value: 50, unit: CS.UnityEngine.UIElements.LengthUnit.Percent }],
                transformOrigin: [{ value: 0, unit: 0 }, { value: 100, unit: CS.UnityEngine.UIElements.LengthUnit.Percent }] })");
            var style = _element.style;
            Assert.AreEqual(new Vector3(1.3f, 1.3f, 1f), style.scale.value.value);
            Assert.AreEqual(45f, style.rotate.value.angle.ToDegrees(), 1e-4f);
            Assert.AreEqual(new Length(10f, LengthUnit.Pixel), style.translate.value.x);
            Assert.AreEqual(new Length(50f, LengthUnit.Percent), style.translate.value.y);
            Assert.AreEqual(new Length(0f, LengthUnit.Pixel), style.transformOrigin.value.x);
            Assert.AreEqual(new Length(100f, LengthUnit.Percent), style.transformOrigin.value.y);

            Apply("scale", "{ x: 2, y: 0.5 }");
            Assert.AreEqual(new Vector3(2f, 0.5f, 1f), style.scale.value.value);

            _ctx.Eval("CS.OneJS.StyleBridge.ApplyStyles(el, { scale: null, rotate: null, translate: null, transformOrigin: null })");
            Assert.AreEqual(StyleKeyword.Null, style.scale.keyword);
            Assert.AreEqual(StyleKeyword.Null, style.rotate.keyword);
            Assert.AreEqual(StyleKeyword.Null, style.translate.keyword);
            Assert.AreEqual(StyleKeyword.Null, style.transformOrigin.keyword);
        }

        // What an onejs-elements older than TakesPlainTransforms sends: the structs, built in JS
        [Test]
        public void Transforms_StillTakeTheStructs() {
            _ctx.Eval(@"const UI = CS.UnityEngine.UIElements;
                CS.OneJS.StyleBridge.ApplyStyles(el, {
                    scale: new UI.StyleScale(new UI.Scale(new CS.UnityEngine.Vector3(2, 3, 1))),
                    translate: new UI.StyleTranslate(new UI.Translate(new UI.Length(4, UI.LengthUnit.Pixel), new UI.Length(5, UI.LengthUnit.Pixel))) })");
            Assert.AreEqual(new Vector3(2f, 3f, 1f), _element.style.scale.value.value);
            Assert.AreEqual(new Length(4f, LengthUnit.Pixel), _element.style.translate.value.x);
            Assert.AreEqual(new Length(5f, LengthUnit.Pixel), _element.style.translate.value.y);
        }
    }
}
