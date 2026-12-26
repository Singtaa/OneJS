using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using ExCSS;
using UnityEngine;
using UnityEngine.TextCore.Text;
using UnityEngine.UIElements;

namespace OneJS.CustomStyleSheets {
    /// <summary>
    /// Compiles USS (Unity Style Sheets) strings into StyleSheet assets at runtime.
    /// Uses ExCSS for parsing and reflection to access Unity's internal StyleSheetBuilder.
    /// </summary>
    public class UssCompiler {
        readonly StyleSheetBuilderWrapper _builder;
        readonly StylesheetParser _parser;
        readonly string _workingDir;

        int _currentLine;
        string _currentProperty;

        /// <summary>
        /// One entry per problem the tolerant parse would otherwise swallow.
        /// Cleared at the start of every Compile; the sheet still compiles,
        /// these only say which declarations UI Toolkit is going to ignore.
        /// </summary>
        public struct UssDiagnostic {
            public int Line;
            public string Property;
            public string Message;
            public override string ToString() => $"line {Line}: '{Property}': {Message}";
        }

        public List<UssDiagnostic> Diagnostics { get; } = new List<UssDiagnostic>();

        // Unity's own USS property table, so the unknown-name check can never
        // disagree with what this editor version actually supports. Internal,
        // hence reflected; if a Unity upgrade renames it the check disables
        // with one warning instead of breaking compilation, and the EditMode
        // diagnostics tests fail loudly because the typo diagnostic stops
        // firing.
        static HashSet<string> _knownProps;
        static bool _knownPropsProbed;

        static HashSet<string> KnownProperties() {
            if (_knownPropsProbed) return _knownProps;
            _knownPropsProbed = true;
            try {
                var util = typeof(StyleSheet).Assembly.GetType(
                    "UnityEngine.UIElements.StyleSheets.StylePropertyUtil");
                const System.Reflection.BindingFlags flags =
                    System.Reflection.BindingFlags.Static |
                    System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.NonPublic;
                object dict =
                    util?.GetProperty("propertyNameToStylePropertyId", flags)?.GetValue(null)
                    ?? util?.GetField("s_NameToId", flags)?.GetValue(null);
                if (dict is System.Collections.IDictionary d) {
                    var set = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var key in d.Keys) {
                        if (key is string s) set.Add(s);
                    }
                    if (set.Count > 0) _knownProps = set;
                }
            } catch { }
            if (_knownProps == null) {
                Debug.LogWarning(
                    "[OneJS] Unknown-property USS diagnostics are unavailable: Unity's " +
                    "style property table was not found by reflection. Sheets still compile.");
            }
            return _knownProps;
        }

        // Unity's USS function names (StyleValueFunctionExtension.FromUssString,
        // internal, hence reflected like the property table): the same lookup its
        // importer uses, so a function a newer Unity adds needs nothing here.
        static System.Reflection.MethodInfo _fromUssString;
        static bool _fromUssStringProbed;

        static bool TryUnityFunction(string name, out StyleFunction function) {
            function = StyleFunction.Unknown;
            if (!TryUnityFunctionValue(name, out var value)) return false;
            function = (StyleFunction)Convert.ToInt32(value);
            return function != StyleFunction.Unknown && function != StyleFunction.Var;
        }

        /// <summary>
        /// Unity's StyleValueFunction for a USS function name, boxed since the enum is
        /// internal. Shared with UssFilter, so an inline filter and a sheet know the
        /// same functions.
        /// </summary>
        /// <summary>Whether reflection found Unity's USS function table (it warns once if not).</summary>
        internal static bool HasUnityFunctionTable {
            get {
                if (!_fromUssStringProbed) {
                    _fromUssStringProbed = true;
                    _fromUssString = typeof(StyleSheet).Assembly
                        .GetType("UnityEngine.UIElements.StyleValueFunctionExtension")
                        ?.GetMethod("FromUssString", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                    if (_fromUssString == null) {
                        Debug.LogWarning("[OneJS] USS functions such as filter's blur() cannot compile: Unity's function table was not found by reflection.");
                    }
                }
                return _fromUssString != null;
            }
        }

        internal static bool TryUnityFunctionValue(string name, out object function) {
            function = null;
            if (!HasUnityFunctionTable) return false;
            try {
                function = _fromUssString.Invoke(null, new object[] { name });
                return true;
            } catch (System.Reflection.TargetInvocationException) {
                return false;
            }
        }

        // Unit name to DimensionUnit mapping
        static readonly Dictionary<string, DimensionUnit> UnitMap = new Dictionary<string, DimensionUnit>(StringComparer.OrdinalIgnoreCase) {
            { "px", DimensionUnit.Pixel },
            { "%", DimensionUnit.Percent },
            { "s", DimensionUnit.Second },
            { "ms", DimensionUnit.Millisecond },
            { "deg", DimensionUnit.Degree },
            { "grad", DimensionUnit.Gradian },
            { "rad", DimensionUnit.Radian },
            { "turn", DimensionUnit.Turn },
        };

        // Keyword string to StyleKeyword mapping
        static readonly Dictionary<string, StyleKeyword> KeywordMap = new Dictionary<string, StyleKeyword>(StringComparer.OrdinalIgnoreCase) {
            { "auto", StyleKeyword.Auto },
            { "none", StyleKeyword.None },
            { "initial", StyleKeyword.Initial },
        };

        public UssCompiler(string workingDir = null) {
            _builder = new StyleSheetBuilderWrapper();
            _parser = new StylesheetParser(
                includeUnknownDeclarations: true,
                tolerateInvalidValues: true
            );
            _workingDir = workingDir ?? "";
        }

        /// <summary>
        /// Compiles a USS string into a StyleSheet asset.
        /// </summary>
        public void Compile(StyleSheet asset, string ussContent) {
            // Start every compile from a pristine builder so a prior compile that
            // failed part-way (e.g. a malformed value in another sheet) cannot leak
            // half-built selector/property state into this one.
            _builder.Reset();
            Diagnostics.Clear();

            var stylesheet = _parser.Parse(ussContent);

            foreach (var rule in stylesheet.StyleRules) {
                _currentLine = GetRuleLine(rule);
                _builder.BeginRule(_currentLine);

                // Compile selector
                CompileSelector(rule.Selector);

                // Compile properties
                foreach (var declaration in rule.Style) {
                    if (declaration is Property property) {
                        CompileProperty(property);
                    }
                }

                _builder.EndRule();
            }

            _builder.BuildTo(asset);

            asset.contentHash = HashOf(ussContent).GetHashCode();
        }

        /// <summary>What a sheet compiled ahead of time is found by: the hash of the text it was compiled from.</summary>
        public static string KeyOf(string ussContent) => HashOf(ussContent).ToString();

        static Hash128 HashOf(string ussContent) {
            var hash = new Hash128();
            var bytes = Encoding.UTF8.GetBytes(ussContent);
            if (bytes.Length > 0) {
                HashUtilities.ComputeHash128(bytes, ref hash);
            }
            return hash;
        }

        int GetRuleLine(IStyleRule rule) {
            try {
                var text = rule.StylesheetText;
                if (text != null) {
                    return text.Range.Start.Line;
                }
            } catch { }
            return 1;
        }

        #region Selector Compilation

        void CompileSelector(ISelector selector) {
            switch (selector) {
                case ListSelector listSelector:
                    foreach (var sub in listSelector) {
                        CompileSelector(sub);
                    }
                    break;

                case ComplexSelector complexSelector:
                    CompileComplexSelector(complexSelector);
                    break;

                case CompoundSelector compoundSelector:
                    CompileSimpleSelector(compoundSelector);
                    break;

                default:
                    CompileSingleSelector(selector);
                    break;
            }
        }

        void CompileComplexSelector(ComplexSelector complexSelector) {
            int specificity = CalculateSpecificity(complexSelector);

            using (_builder.BeginComplexSelector(specificity)) {
                var relationship = SelectorRelationship.None;
                int index = 0;
                int count = complexSelector.Length;

                foreach (var combinator in complexSelector) {
                    var parts = ExtractSelectorParts(combinator.Selector);
                    if (parts.Length > 0) {
                        _builder.AddSimpleSelector(parts, relationship);
                    }

                    index++;
                    if (index < count) {
                        if (combinator.Delimiter == Combinators.Child) {
                            relationship = SelectorRelationship.Child;
                        } else if (combinator.Delimiter == Combinators.Descendent) {
                            relationship = SelectorRelationship.Descendent;
                        } else {
                            relationship = SelectorRelationship.None;
                        }
                    }
                }
            }
        }

        void CompileSimpleSelector(ISelector selector) {
            var parts = ExtractSelectorParts(selector);
            if (parts.Length == 0) return;

            int specificity = CalculateSpecificity(parts);
            using (_builder.BeginComplexSelector(specificity)) {
                _builder.AddSimpleSelector(parts, SelectorRelationship.None);
            }
        }

        void CompileSingleSelector(ISelector selector) {
            var parts = ExtractSelectorParts(selector);
            if (parts.Length == 0) return;

            int specificity = CalculateSpecificity(parts);
            using (_builder.BeginComplexSelector(specificity)) {
                _builder.AddSimpleSelector(parts, SelectorRelationship.None);
            }
        }

        SelectorPart[] ExtractSelectorParts(ISelector selector) {
            var parts = new List<SelectorPart>();

            switch (selector) {
                case AllSelector:
                    parts.Add(SelectorPart.Wildcard());
                    break;

                case ClassSelector classSelector:
                    parts.Add(SelectorPart.Class(classSelector.Class));
                    break;

                case IdSelector idSelector:
                    parts.Add(SelectorPart.Id(idSelector.Id));
                    break;

                case TypeSelector typeSelector:
                    parts.Add(SelectorPart.TypeName(typeSelector.Name));
                    break;

                case PseudoClassSelector pseudoClassSelector:
                    parts.Add(SelectorPart.PseudoClass(pseudoClassSelector.Class));
                    break;

                case CompoundSelector compoundSelector:
                    foreach (var sub in compoundSelector) {
                        parts.AddRange(ExtractSelectorParts(sub));
                    }
                    break;

                default:
                    var textParts = ParseSelectorText(selector.Text);
                    parts.AddRange(textParts);
                    break;
            }

            return parts.ToArray();
        }

        static readonly Regex SelectorRegex = new Regex(
            @"(?<id>#[\w-]+)|(?<class>\.[\w-]+)|(?<pseudo>:[\w-]+)|(?<type>\w+)|(?<wildcard>\*)",
            RegexOptions.Compiled
        );

        SelectorPart[] ParseSelectorText(string text) {
            if (string.IsNullOrEmpty(text)) return Array.Empty<SelectorPart>();

            var parts = new List<SelectorPart>();
            var matches = SelectorRegex.Matches(text);

            foreach (Match match in matches) {
                if (match.Groups["id"].Success) {
                    parts.Add(SelectorPart.Id(match.Groups["id"].Value.Substring(1)));
                } else if (match.Groups["class"].Success) {
                    parts.Add(SelectorPart.Class(match.Groups["class"].Value.Substring(1)));
                } else if (match.Groups["pseudo"].Success) {
                    parts.Add(SelectorPart.PseudoClass(match.Groups["pseudo"].Value.Substring(1)));
                } else if (match.Groups["type"].Success) {
                    parts.Add(SelectorPart.TypeName(match.Groups["type"].Value));
                } else if (match.Groups["wildcard"].Success) {
                    parts.Add(SelectorPart.Wildcard());
                }
            }

            return parts.ToArray();
        }

        int CalculateSpecificity(ComplexSelector selector) {
            int specificity = 1;
            foreach (var combinator in selector) {
                var parts = ExtractSelectorParts(combinator.Selector);
                specificity += CalculateSpecificityForParts(parts);
            }
            return specificity;
        }

        int CalculateSpecificity(SelectorPart[] parts) {
            return 1 + CalculateSpecificityForParts(parts);
        }

        int CalculateSpecificityForParts(SelectorPart[] parts) {
            int specificity = 0;
            foreach (var part in parts) {
                switch (part.Type) {
                    case SelectorType.ID:
                        specificity += 100;
                        break;
                    case SelectorType.Class:
                    case SelectorType.PseudoClass:
                        specificity += 10;
                        break;
                    case SelectorType.Type:
                        specificity += 1;
                        break;
                }
            }
            return specificity;
        }

        #endregion

        #region Property Compilation

        void CompileProperty(Property property) {
            string name = property.Name;
            string value = property.Value;

            // The parser runs with includeUnknownDeclarations and
            // tolerateInvalidValues, which is right (one bad line must not
            // abort the sheet) but means a typo'd property or a swallowed
            // value arrives here looking healthy and UI Toolkit ignores it
            // at apply time. Record what is about to be ignored.
            if (!name.StartsWith("--", StringComparison.Ordinal)) {
                var known = KnownProperties();
                if (known != null && !known.Contains(name)) {
                    Diagnostics.Add(new UssDiagnostic {
                        Line = _currentLine, Property = name,
                        Message = "not a USS property in this Unity version; UI Toolkit will ignore it",
                    });
                }
            }
            if (string.IsNullOrWhiteSpace(value)) {
                Diagnostics.Add(new UssDiagnostic {
                    Line = _currentLine, Property = name,
                    Message = "value is empty or was unparseable",
                });
            }

            _currentProperty = name;
            _builder.BeginProperty(name, _currentLine);
            ParseAndAddValue(value);
            _builder.EndProperty();
        }

        // Regex patterns for parsing CSS values
        static readonly Regex ColorHexRegex = new Regex(@"^#([0-9a-fA-F]{3,8})$", RegexOptions.Compiled);
        static readonly Regex RgbRegex = new Regex(@"^rgba?\s*\(\s*([\d.]+)\s*,\s*([\d.]+)\s*,\s*([\d.]+)\s*(?:,\s*([\d.]+))?\s*\)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex NumberWithUnitRegex = new Regex(@"^(-?[\d.]+)(px|%|s|ms|deg|grad|rad|turn)?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex FunctionRegex = new Regex(@"^([A-Za-z][A-Za-z0-9-]*)\s*\((.*)\)$", RegexOptions.Compiled | RegexOptions.Singleline);
        static readonly Regex UrlRegex = new Regex(@"^url\s*\(\s*['""]?(.+?)['""]?\s*\)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex ResourceRegex = new Regex(@"^resource\s*\(\s*['""]?(.+?)['""]?\s*\)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex VarRegex = new Regex(@"^var\s*\(\s*(.+)\s*\)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        void ParseAndAddValue(string value) {
            if (string.IsNullOrWhiteSpace(value)) return;
            AddTokens(value.Trim());
        }

        // Each top-level comma separates groups (font-family fallbacks, transitions)
        // and each group is space-separated values (margin: 10px 20px; a filter
        // list), as Unity's importer tokenizes them. Commas and spaces inside
        // parentheses belong to the function they are in.
        void AddTokens(string value) {
            var groups = SplitCssValue(value);
            for (int i = 0; i < groups.Count; i++) {
                if (i > 0) _builder.AddCommaSeparator();
                foreach (var part in SplitSpaceSeparated(groups[i])) ParseSingleValue(part);
            }
        }

        // How many tokens Unity's importer would count for this text: each value,
        // and each top-level comma. A function value records it ahead of its arguments.
        int CountTokens(string value) {
            var groups = SplitCssValue(value);
            int count = groups.Count - 1;
            foreach (var group in groups) count += SplitSpaceSeparated(group).Count;
            return count;
        }

        internal static List<string> SplitCssValue(string value) {
            var result = new List<string>();
            int depth = 0;
            int start = 0;

            for (int i = 0; i < value.Length; i++) {
                char c = value[i];
                if (c == '(' || c == '[') depth++;
                else if (c == ')' || c == ']') depth--;
                else if (c == ',' && depth == 0) {
                    result.Add(value.Substring(start, i - start));
                    start = i + 1;
                }
            }
            result.Add(value.Substring(start));
            return result;
        }

        internal static List<string> SplitSpaceSeparated(string value) {
            var result = new List<string>();
            int depth = 0;
            int start = 0;
            bool inQuotes = false;
            char quoteChar = '\0';

            for (int i = 0; i < value.Length; i++) {
                char c = value[i];

                if ((c == '"' || c == '\'') && (i == 0 || value[i - 1] != '\\')) {
                    if (!inQuotes) {
                        inQuotes = true;
                        quoteChar = c;
                    } else if (c == quoteChar) {
                        inQuotes = false;
                    }
                } else if (!inQuotes) {
                    if (c == '(' || c == '[') depth++;
                    else if (c == ')' || c == ']') depth--;
                    else if (char.IsWhiteSpace(c) && depth == 0) {
                        if (i > start) {
                            result.Add(value.Substring(start, i - start));
                        }
                        start = i + 1;
                    }
                }
            }

            if (start < value.Length) {
                result.Add(value.Substring(start));
            }

            return result.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        }

        void ParseSingleValue(string value) {
            if (string.IsNullOrWhiteSpace(value)) return;
            value = value.Trim();

            // Most values are a number, a colour or a word. A pattern is tried only on a value that holds the bracket
            // or begins with the character it needs: every try costs microseconds in a WebGL build.
            bool isCall = value.IndexOf('(') >= 0;

            // Try var() function
            var varMatch = isCall ? VarRegex.Match(value) : Match.Empty;
            if (varMatch.Success) {
                CompileVarFunction(varMatch.Groups[1].Value.Trim());
                return;
            }

            // Try hex color, then rgb/rgba
            if (TryParseColorFunctionOrHex(value, out var color)) {
                _builder.AddValue(color);
                return;
            }

            // Try url()
            var urlMatch = isCall ? UrlRegex.Match(value) : Match.Empty;
            if (urlMatch.Success) {
                LoadAndAddAsset(urlMatch.Groups[1].Value);
                return;
            }

            // Try resource()
            var resourceMatch = isCall ? ResourceRegex.Match(value) : Match.Empty;
            if (resourceMatch.Success) {
                _builder.AddResourcePath(resourceMatch.Groups[1].Value);
                return;
            }

            // Try any other function Unity's USS knows: filter functions (blur(),
            // hue-rotate(), drop-shadow() from 6.6...), written the way Unity's
            // importer writes them, function then argument count then arguments.
            // Which names exist is Unity's own table for this editor, not a list here.
            var fnMatch = isCall ? FunctionRegex.Match(value) : Match.Empty;
            if (fnMatch.Success && !RgbRegex.IsMatch(value)) {
                string fnName = fnMatch.Groups[1].Value;
                string inner = fnMatch.Groups[2].Value.Trim();
                if (TryUnityFunction(fnName, out var function)) {
                    _builder.AddValue(function);
                    _builder.AddValue((float)CountTokens(inner));
                    AddTokens(inner);
                } else {
                    Diagnostics.Add(new UssDiagnostic {
                        Line = _currentLine, Property = _currentProperty,
                        Message = $"'{fnName}()' is not a USS function in this Unity version; it was left out",
                    });
                }
                return;
            }

            // Try number with unit. The numeric group permits multiple dots, so use
            // TryParse and fall through to keyword/enum handling on a malformed number.
            // (\d is any Unicode digit, as char.IsDigit is.)
            bool mayBeNumber = value[0] == '-' || value[0] == '.' || char.IsDigit(value[0]);
            var numMatch = mayBeNumber ? NumberWithUnitRegex.Match(value) : Match.Empty;
            if (numMatch.Success && TryParseFloat(numMatch.Groups[1].Value, out float num)) {
                string unit = numMatch.Groups[2].Value;

                if (string.IsNullOrEmpty(unit)) {
                    _builder.AddValue(num);
                } else if (UnitMap.TryGetValue(unit, out var dimensionUnit)) {
                    _builder.AddValue(num, dimensionUnit);
                } else {
                    _builder.AddValue(num, DimensionUnit.Pixel);
                }
                return;
            }

            // Try keyword
            if (KeywordMap.TryGetValue(value, out var keyword)) {
                _builder.AddValue(keyword);
                return;
            }

            // Try named color
            if (TryParseNamedColor(value, out var namedColor)) {
                _builder.AddValue(namedColor);
                return;
            }

            // Default: treat as enum or string
            _builder.AddValue(value, StyleValueType.Enum);
        }

        /// <summary>A hex colour or rgb()/rgba(), as this compiler reads them. Shared with UssFilter.</summary>
        internal static bool TryParseColorFunctionOrHex(string value, out UnityEngine.Color color) {
            color = default;
            if (string.IsNullOrEmpty(value)) return false;
            if (value[0] == '#' && ColorHexRegex.IsMatch(value) && ColorUtility.TryParseHtmlString(value, out color)) return true;

            // The numeric groups permit multiple dots (e.g. "1.2.3"), so guard every
            // parse and fall through on a malformed number rather than throwing (an
            // uncaught throw aborts the whole sheet).
            var rgbMatch = value.IndexOf('(') >= 0 ? RgbRegex.Match(value) : Match.Empty;
            if (rgbMatch.Success
                && TryParseFloat(rgbMatch.Groups[1].Value, out float r)
                && TryParseFloat(rgbMatch.Groups[2].Value, out float g)
                && TryParseFloat(rgbMatch.Groups[3].Value, out float b)) {
                float a = 1f;
                if (!rgbMatch.Groups[4].Success || TryParseFloat(rgbMatch.Groups[4].Value, out a)) {
                    // If values are > 1, assume 0-255 range
                    if (r > 1 || g > 1 || b > 1) {
                        r /= 255f;
                        g /= 255f;
                        b /= 255f;
                    }
                    color = new UnityEngine.Color(r, g, b, a);
                    return true;
                }
            }
            return false;
        }

        /// <summary>A number with an optional unit, as this compiler reads it. Shared with UssFilter.</summary>
        internal static bool TryParseNumber(string value, out float number, out DimensionUnit? unit) {
            unit = null;
            number = 0;
            var m = NumberWithUnitRegex.Match(value);
            if (!m.Success || !TryParseFloat(m.Groups[1].Value, out number)) return false;
            string u = m.Groups[2].Value;
            if (u.Length > 0) unit = UnitMap.TryGetValue(u, out var d) ? d : DimensionUnit.Pixel;
            return true;
        }

        internal static bool IsFunction(string value, out string name, out string inner) {
            var m = FunctionRegex.Match(value);
            name = m.Success ? m.Groups[1].Value : null;
            inner = m.Success ? m.Groups[2].Value.Trim() : null;
            return m.Success;
        }

        // Culture-invariant float parse that never throws. Returns false for malformed
        // input (e.g. regex-permitted "1.2.3" or out-of-range values) so callers can
        // fall through gracefully instead of aborting the whole stylesheet.
        static bool TryParseFloat(string s, out float result) =>
            float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out result);

        void CompileVarFunction(string inner) {
            // Split into variable name and optional fallback at the first top-level comma
            string varName;
            string fallback = null;

            int depth = 0;
            int commaIndex = -1;
            for (int i = 0; i < inner.Length; i++) {
                char c = inner[i];
                if (c == '(' || c == '[') depth++;
                else if (c == ')' || c == ']') depth--;
                else if (c == ',' && depth == 0) {
                    commaIndex = i;
                    break;
                }
            }

            if (commaIndex >= 0) {
                varName = inner.Substring(0, commaIndex).Trim();
                fallback = inner.Substring(commaIndex + 1).Trim();
            } else {
                varName = inner;
            }

            // Calculate arg count to match Unity's token counting:
            // variable name (1) + comma (1) + fallback value count
            int argCount = 1;
            List<string> fallbackParts = null;
            if (fallback != null) {
                argCount++; // comma token
                fallbackParts = SplitSpaceSeparated(fallback);
                argCount += fallbackParts.Count;
            }

            _builder.AddValue(StyleFunction.Var);
            _builder.AddValue((float)argCount);
            _builder.AddValue(varName, StyleValueType.Variable);

            if (fallbackParts != null) {
                _builder.AddCommaSeparator();
                foreach (var part in fallbackParts) {
                    ParseSingleValue(part);
                }
            }
        }

        internal static bool TryParseNamedColor(string name, out UnityEngine.Color color) {
            switch (name.ToLowerInvariant()) {
                case "black": color = UnityEngine.Color.black; return true;
                case "white": color = UnityEngine.Color.white; return true;
                case "red": color = UnityEngine.Color.red; return true;
                case "green": color = UnityEngine.Color.green; return true;
                case "blue": color = UnityEngine.Color.blue; return true;
                case "yellow": color = UnityEngine.Color.yellow; return true;
                case "cyan": color = UnityEngine.Color.cyan; return true;
                case "magenta": color = UnityEngine.Color.magenta; return true;
                case "gray": case "grey": color = UnityEngine.Color.gray; return true;
                case "clear": color = UnityEngine.Color.clear; return true;
                case "transparent": color = new UnityEngine.Color(0, 0, 0, 0); return true;
                default:
                    color = default;
                    return false;
            }
        }

        void LoadAndAddAsset(string path) {
            string fullPath = string.IsNullOrEmpty(_workingDir)
                ? path
                : Path.Combine(_workingDir, path);

            if (!File.Exists(fullPath)) return;

            string ext = Path.GetExtension(path).ToLowerInvariant();

            switch (ext) {
                case ".png":
                case ".jpg":
                case ".jpeg":
                    var texture = new Texture2D(2, 2);
                    texture.LoadImage(File.ReadAllBytes(fullPath));
                    texture.filterMode = FilterMode.Bilinear;
                    _builder.AddValue(texture);
                    break;

                case ".ttf":
                case ".otf":
                    var legacyFont = new Font(fullPath);
                    var fontAsset = FontAsset.CreateFontAsset(legacyFont);
                    _builder.AddValue(fontAsset);
                    break;
            }
        }

        #endregion
    }
}
