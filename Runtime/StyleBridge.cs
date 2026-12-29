using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.UIElements;

namespace OneJS {
    /// <summary>
    /// Batched style application: applies a dictionary of style values to a
    /// VisualElement's IStyle in a single JS->C# crossing.
    ///
    /// The React reconciler used to set styles one property at a time, which
    /// became one __cs.invoke per property. On WebGL each crossing is multi-
    /// millisecond (JSON marshal + reflection), so a 30-element subtree with
    /// 10 styles each cost ~300 crossings. ApplyStyles cuts that to one
    /// crossing per element by iterating in C#.
    ///
    /// Called from JS via:
    ///   CS.OneJS.StyleBridge.ApplyStyles(element, { width: ..., height: ... })
    /// </summary>
    public static class StyleBridge {
        static readonly ConcurrentDictionary<string, PropertyInfo> _styleProps = new();
        static readonly Type _iStyleType = typeof(IStyle);

        /// <summary>
        /// A style value of null clears the inline value (StyleKeyword.Null), which
        /// is how onejs-react sends a key React removed. It checks this first: an
        /// older runtime read null as an error.
        /// </summary>
        public static bool ClearsNull => true;

        /// <summary>
        /// This runtime has <see cref="UpdateClasses"/>, so onejs-react sends a
        /// className update as one call. It checks this first: an older runtime
        /// gets a call per class.
        /// </summary>
        public static bool UpdatesClasses => true;

        /// <summary>
        /// This runtime reads transforms as plain data, so onejs-elements sends
        /// them that way instead of building each C# struct with three or four
        /// crossings: <c>scale</c> as a number or <c>{ x, y }</c>, <c>rotate</c>
        /// as degrees, <c>translate</c> and <c>transformOrigin</c> as a pair of
        /// lengths (<c>[{ value, unit }, { value, unit }]</c>). It checks this
        /// first: an older runtime gets the structs.
        /// </summary>
        public static bool TakesPlainTransforms => true;

        public static void ApplyStyles(VisualElement element, object stylesObj) {
            if (element == null || stylesObj == null) return;
            if (stylesObj is not Dictionary<string, object> styles) return;

            // IStyle is implemented by an internal class (InlineStyleAccess)
            // via explicit interface implementation: width/height/etc. are not
            // exposed as public properties on the runtime type, only through
            // the interface. Reflect on IStyle so PropertyInfo.SetValue routes
            // through the interface dispatch.
            var style = element.style;

            foreach (var kvp in styles) {
                if (string.IsNullOrEmpty(kvp.Key)) continue;

                object value = ResolveValue(kvp.Value);

                try {
                    // Fast path: direct typed assignment for the common style
                    // properties. Anything not covered falls back to reflection.
                    if (!TryApplyFast(style, kvp.Key, value)) {
                        ApplyReflective(style, kvp.Key, value);
                    }
                } catch (Exception ex) {
                    // Expected failure: the value is the script's style input, and
                    // the other keys still apply.
                    Debug.LogWarning(
                        $"[StyleBridge] ApplyStyles failed for '{kvp.Key}': {ex.Message}");
                }
            }
        }

        // Values that arrived as top-level args would be detected by the
        // WebGL jslib's marshalValue (Color/Vector hints, handle types). Here
        // they come in nested inside a JSON-stringified dict, so the special
        // shapes survive only as plain Dictionary<string, object>. Reconstruct
        // the live C# value before handing off to ConvertToTargetType, which
        // then handles e.g. Color -> StyleColor and Length -> StyleLength via
        // implicit operators.
        static object ResolveValue(object value) {
            if (value is not Dictionary<string, object> dict) return value;

            if (dict.TryGetValue("__csHandle", out var h) && h != null) {
                int handle = Convert.ToInt32(h);
                if (handle > 0) {
                    var resolved = QuickJSNative.GetObjectByHandle(handle);
                    if (resolved != null) return resolved;
                }
                return value;
            }

            // {r,g,b,a} -> Color (parseStyleValue returns this for colors).
            if (dict.ContainsKey("r") && dict.ContainsKey("g") && dict.ContainsKey("b")) {
                float r = ToFloat(dict, "r");
                float g = ToFloat(dict, "g");
                float b = ToFloat(dict, "b");
                float a = dict.ContainsKey("a") ? ToFloat(dict, "a") : 1f;
                return new Color(r, g, b, a);
            }

            // {x,y,z,w} -> Vector4; {x,y,z} -> Vector3.
            if (dict.ContainsKey("x") && dict.ContainsKey("y")) {
                float x = ToFloat(dict, "x");
                float y = ToFloat(dict, "y");
                if (dict.ContainsKey("z")) {
                    float z = ToFloat(dict, "z");
                    if (dict.ContainsKey("w")) {
                        return new Vector4(x, y, z, ToFloat(dict, "w"));
                    }
                    return new Vector3(x, y, z);
                }
                return new Vector2(x, y);
            }

            return value;
        }

        static float ToFloat(Dictionary<string, object> dict, string key) {
            return dict.TryGetValue(key, out var v) && v != null
                ? Convert.ToSingle(v)
                : 0f;
        }

        // Batched class-list add. The reconciler used to call AddToClassList
        // once per class: Tailwind classNames like "justify-center items-center
        // absolute h-full" cost 4 __cs.invoke crossings. WebGL builds spend
        // ~3ms per crossing, so heavy className usage was a measurable share of
        // mount latency. One crossing per element here regardless of class
        // count, and UpdateClasses does the same for an update.
        //
        // JS arrays of strings come through the {__csArray, __csArrayType:"string"}
        // marshalling path (typed arrays cross as bytes; these are not) and
        // arrive as string[]. Untyped arrays would arrive
        // as List<object> - handle both for safety.
        public static void AddClassesBatch(VisualElement element, object classesObj) {
            if (element == null) return;
            EachClass(element, classesObj, add: true);
        }

        /// <summary>
        /// A className update in one crossing: the classes it dropped, then the
        /// ones it gained. The arrays arrive as <see cref="AddClassesBatch"/>'s
        /// do, an empty one as an untyped list.
        /// </summary>
        public static void UpdateClasses(VisualElement element, object removedObj, object addedObj) {
            if (element == null) return;
            EachClass(element, removedObj, add: false);
            EachClass(element, addedObj, add: true);
        }

        static void EachClass(VisualElement element, object classesObj, bool add) {
            switch (classesObj) {
                case string[] arr:
                    for (int i = 0; i < arr.Length; i++) Apply(arr[i]);
                    break;
                case System.Collections.IList list:
                    for (int i = 0; i < list.Count; i++) Apply(list[i] as string);
                    break;
            }

            void Apply(string cls) {
                if (string.IsNullOrEmpty(cls)) return;
                if (add) element.AddToClassList(cls);
                else element.RemoveFromClassList(cls);
            }
        }

        // Direct typed setters for the common style properties. Reuses the same
        // ConvertToTargetType the reflection path uses (so values convert
        // identically), but assigns through the typed IStyle setter instead of
        // PropertyInfo.SetValue: no reflection invoke, no per-call object[].
        // Returns false for properties not covered here (long-tail props like
        // transforms, transitions, fonts, slices), which take the reflection path.
        static bool TryApplyFast(IStyle style, string key, object value) {
            switch (key) {
                // Lengths
                case "width": style.width = AsLength(value); return true;
                case "height": style.height = AsLength(value); return true;
                case "minWidth": style.minWidth = AsLength(value); return true;
                case "minHeight": style.minHeight = AsLength(value); return true;
                case "maxWidth": style.maxWidth = AsLength(value); return true;
                case "maxHeight": style.maxHeight = AsLength(value); return true;
                case "top": style.top = AsLength(value); return true;
                case "right": style.right = AsLength(value); return true;
                case "bottom": style.bottom = AsLength(value); return true;
                case "left": style.left = AsLength(value); return true;
                case "marginTop": style.marginTop = AsLength(value); return true;
                case "marginRight": style.marginRight = AsLength(value); return true;
                case "marginBottom": style.marginBottom = AsLength(value); return true;
                case "marginLeft": style.marginLeft = AsLength(value); return true;
                case "paddingTop": style.paddingTop = AsLength(value); return true;
                case "paddingRight": style.paddingRight = AsLength(value); return true;
                case "paddingBottom": style.paddingBottom = AsLength(value); return true;
                case "paddingLeft": style.paddingLeft = AsLength(value); return true;
                case "borderTopLeftRadius": style.borderTopLeftRadius = AsLength(value); return true;
                case "borderTopRightRadius": style.borderTopRightRadius = AsLength(value); return true;
                case "borderBottomLeftRadius": style.borderBottomLeftRadius = AsLength(value); return true;
                case "borderBottomRightRadius": style.borderBottomRightRadius = AsLength(value); return true;
                case "flexBasis": style.flexBasis = AsLength(value); return true;
                case "fontSize": style.fontSize = AsLength(value); return true;
                case "letterSpacing": {
                    // The Advanced text generator, the default since Unity 6,
                    // measures a spaced line narrower than it lays it out, so
                    // any non-zero spacing on a content-sized element wraps its
                    // last glyph onto a second line ("12" over "3"). The
                    // Standard generator measures and lays out with the same
                    // arithmetic, so a spaced element is switched to it, and
                    // switched back when the spacing is cleared.
                    var spacing = AsLength(value);
                    style.letterSpacing = spacing;
                    style.unityTextGenerator = spacing.keyword == StyleKeyword.Undefined && spacing.value.value != 0f
                        ? TextGeneratorType.Standard
                        : StyleKeyword.Null;
                    return true;
                }
                case "wordSpacing": style.wordSpacing = AsLength(value); return true;

                // Floats
                case "flexGrow": style.flexGrow = AsFloat(value); return true;
                case "flexShrink": style.flexShrink = AsFloat(value); return true;
                case "opacity": style.opacity = AsFloat(value); return true;
                case "borderTopWidth": style.borderTopWidth = AsFloat(value); return true;
                case "borderRightWidth": style.borderRightWidth = AsFloat(value); return true;
                case "borderBottomWidth": style.borderBottomWidth = AsFloat(value); return true;
                case "borderLeftWidth": style.borderLeftWidth = AsFloat(value); return true;
                case "unityTextOutlineWidth": style.unityTextOutlineWidth = AsFloat(value); return true;

                // Colors
                case "color": style.color = AsColor(value); return true;
                case "backgroundColor": style.backgroundColor = AsColor(value); return true;
                case "borderTopColor": style.borderTopColor = AsColor(value); return true;
                case "borderRightColor": style.borderRightColor = AsColor(value); return true;
                case "borderBottomColor": style.borderBottomColor = AsColor(value); return true;
                case "borderLeftColor": style.borderLeftColor = AsColor(value); return true;
                case "unityBackgroundImageTintColor": style.unityBackgroundImageTintColor = AsColor(value); return true;
                case "unityTextOutlineColor": style.unityTextOutlineColor = AsColor(value); return true;

                // Enums
                case "display": style.display = AsEnum<DisplayStyle>(value); return true;
                case "position": style.position = AsEnum<Position>(value); return true;
                case "flexDirection": style.flexDirection = AsEnum<FlexDirection>(value); return true;
                case "flexWrap": style.flexWrap = AsEnum<Wrap>(value); return true;
                case "alignItems": style.alignItems = AsEnum<Align>(value); return true;
                case "alignContent": style.alignContent = AsEnum<Align>(value); return true;
                case "alignSelf": style.alignSelf = AsEnum<Align>(value); return true;
                case "justifyContent": style.justifyContent = AsEnum<Justify>(value); return true;
                case "overflow": style.overflow = AsEnum<Overflow>(value); return true;
                case "visibility": style.visibility = AsEnum<Visibility>(value); return true;
                case "whiteSpace": style.whiteSpace = AsEnum<WhiteSpace>(value); return true;
                case "textOverflow": style.textOverflow = AsEnum<TextOverflow>(value); return true;
                case "unityTextAlign": style.unityTextAlign = AsEnum<TextAnchor>(value); return true;
                case "unityFontStyleAndWeight": style.unityFontStyleAndWeight = AsEnum<FontStyle>(value); return true;

                // A font: the web's name for it, and UI Toolkit's
                case "fontFamily":
                case "unityFontDefinition": style.unityFontDefinition = AsFont(key, value); return true;

                // Transforms in the plain shapes TakesPlainTransforms names. Any other
                // shape (a struct an older onejs-elements built) takes the reflection path.
                case "scale":
                    if (value == null) { style.scale = StyleKeyword.Null; return true; }
                    if (!TryPlainScale(value, out var scale)) return false;
                    style.scale = scale;
                    return true;
                case "rotate":
                    if (value == null) { style.rotate = StyleKeyword.Null; return true; }
                    if (!TryNumber(value, out var degrees)) return false;
                    style.rotate = new Rotate(new Angle(degrees, AngleUnit.Degree));
                    return true;
                case "translate":
                    if (value == null) { style.translate = StyleKeyword.Null; return true; }
                    if (!TryLengthPair(value, out var tx, out var ty)) return false;
                    style.translate = new Translate(tx, ty);
                    return true;
                case "transformOrigin":
                    if (value == null) { style.transformOrigin = StyleKeyword.Null; return true; }
                    if (!TryLengthPair(value, out var ox, out var oy)) return false;
                    style.transformOrigin = new TransformOrigin(ox, oy);
                    return true;

                default: return false;
            }
        }

        // null is a key React removed from the style: StyleKeyword.Null clears the
        // inline value, so the sheet's shows again. The plain shapes onejs-elements
        // sends are read directly: ConvertToTargetType would find each one's
        // implicit operator by reflection and Invoke it, an object[] and a box
        // per value, which for an animated style is per frame.
        static StyleLength AsLength(object v) {
            if (v == null) return StyleKeyword.Null;
            if (v is Dictionary<string, object> d && TryPlainLength(d, out var length)) return length;
            if (TryNumber(v, out var px)) return new Length(px, LengthUnit.Pixel);
            return (StyleLength)QuickJSNative.ConvertToTargetType(v, typeof(StyleLength));
        }
        static StyleFloat AsFloat(object v) {
            if (v == null) return StyleKeyword.Null;
            if (TryNumber(v, out var f)) return f;
            return (StyleFloat)QuickJSNative.ConvertToTargetType(v, typeof(StyleFloat));
        }
        static StyleColor AsColor(object v) {
            if (v == null) return StyleKeyword.Null;
            if (v is Color c) return c;
            return (StyleColor)QuickJSNative.ConvertToTargetType(v, typeof(StyleColor));
        }

        // A number as JSON brings it: an int when it fits, else a long or a double
        static bool TryNumber(object v, out float f) {
            switch (v) {
                case double d: f = (float)d; return true;
                case int i: f = i; return true;
                case long l: f = l; return true;
                case float s: f = s; return true;
                default: f = 0f; return false;
            }
        }

        // { value, unit } or { keyword }, as parseLength writes them
        static bool TryPlainLength(Dictionary<string, object> d, out StyleLength length) {
            if (d.TryGetValue("keyword", out var kw) && kw != null && Convert.ToInt32(kw) != 0) {
                length = new StyleLength((StyleKeyword)Convert.ToInt32(kw));
                return true;
            }
            if (d.TryGetValue("value", out var value) && TryNumber(value, out var f) && !d.ContainsKey("__type")) {
                var unit = d.TryGetValue("unit", out var u) && u != null ? (LengthUnit)Convert.ToInt32(u) : LengthUnit.Pixel;
                length = new Length(f, unit);
                return true;
            }
            length = default;
            return false;
        }

        // A uniform number, or { x, y } (which ResolveValue has made a Vector2)
        static bool TryPlainScale(object v, out Scale scale) {
            if (TryNumber(v, out var s)) { scale = new Scale(new Vector3(s, s, 1f)); return true; }
            if (v is Vector2 v2) { scale = new Scale(new Vector3(v2.x, v2.y, 1f)); return true; }
            scale = default;
            return false;
        }

        // [x, y], each a number of pixels or { value, unit }
        static bool TryLengthPair(object v, out Length x, out Length y) {
            x = y = default;
            if (v is not System.Collections.IList list || list.Count != 2) return false;
            return TryTransformLength(list[0], out x) && TryTransformLength(list[1], out y);
        }

        static bool TryTransformLength(object v, out Length length) {
            if (TryNumber(v, out var px)) { length = new Length(px, LengthUnit.Pixel); return true; }
            if (v is Dictionary<string, object> d && TryPlainLength(d, out var sl) && sl.keyword == StyleKeyword.Undefined) {
                length = sl.value;
                return true;
            }
            length = default;
            return false;
        }
        static StyleEnum<T> AsEnum<T>(object v) where T : struct, IConvertible {
            if (v == null) return StyleKeyword.Null;
            if (v is string name && QuickJSNative.TryParseEnum(typeof(T), name, out var known)) return (T)known;
            return (StyleEnum<T>)QuickJSNative.ConvertToTargetType(v, typeof(StyleEnum<T>));
        }

        // A font a game loaded (FontAsset, Font or FontDefinition). A family's
        // name, as on the web, is not one: no font is installed by name here.
        static StyleFontDefinition AsFont(string key, object v) {
            if (v == null) return StyleKeyword.Null;
            var definition = Fonts.DefinitionOf(v);
            if (definition.HasValue) return definition.Value;
            if (_warnedUnknownKeys.TryAdd(key + ":font", true)) {
                Debug.LogWarning($"[StyleBridge] {key} takes a font a game loaded (loadFont), not {(v is string s ? $"the name \"{s}\"" : v.GetType().Name)}. The value was dropped. Warning once per property.");
            }
            return StyleKeyword.Null;
        }

        // Styles reapply on every React commit, so an always-on warning for a
        // bad key would repeat 30 times a second; once per key is enough to
        // surface the typo without drowning the console.
        static readonly ConcurrentDictionary<string, bool> _warnedUnknownKeys = new();

        static void ApplyReflective(IStyle style, string key, object value) {
            var prop = FindStyleProperty(key);
            if (prop == null) {
                if (_warnedUnknownKeys.TryAdd(key, true)) {
                    Debug.LogWarning(
                        $"[StyleBridge] Unknown style property '{key}'. IStyle has no property by that name, so the value was dropped. Warning once per key.");
                }
                return;
            }
            if (value == null) {
                prop.SetValue(style, Cleared(prop.PropertyType));
                return;
            }
            // A filter list (filter from Unity 6.3, backdropFilter from 6.6) written as
            // USS text: found by type, so a property a newer Unity adds needs no case here.
            if (prop.PropertyType == typeof(StyleList<FilterFunction>) && value is string filterText) {
                if (CustomStyleSheets.UssFilter.TryParse(filterText, out var filters, out var error)) {
                    prop.SetValue(style, filters);
                } else if (_warnedUnknownKeys.TryAdd(key + ":value", true)) {
                    // Once per property: an animated value is a new string every frame
                    Debug.LogWarning($"[StyleBridge] {key}: {error}. The value was dropped. Warning once per property.");
                }
                return;
            }
            var converted = QuickJSNative.ConvertToTargetType(value, prop.PropertyType);
            prop.SetValue(style, converted);
        }

        // Every IStyle property is a Style* struct constructed from a StyleKeyword;
        // its Null form clears the inline value. Boxed once per type.
        static readonly ConcurrentDictionary<Type, object> _cleared = new();

        static object Cleared(Type styleType) =>
            _cleared.GetOrAdd(styleType, t => Activator.CreateInstance(t, StyleKeyword.Null));

        // Misses are cached too (as null): an unknown key, or one this Unity lacks
        // such as backdropFilter before 6.6, is sent on every commit.
        static PropertyInfo FindStyleProperty(string name) =>
            _styleProps.GetOrAdd(name, n => _iStyleType.GetProperty(n, BindingFlags.Instance | BindingFlags.Public));
    }
}
