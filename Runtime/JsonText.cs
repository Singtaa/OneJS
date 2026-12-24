using System.Text;

namespace OneJS {
    /// <summary>
    /// Text on its way into JSON that JS parses: events, structs and fetch answers.
    /// </summary>
    static class JsonText {
        const string HexDigits = "0123456789abcdef";

        /// <summary>
        /// The inside of a JSON string, without its quotes. Null reads as empty.
        /// </summary>
        /// <remarks>
        /// Half of a surrogate pair goes as \uXXXX. C# holds one happily (an emoji is typed as two
        /// key events, a half each), but UTF-8 cannot, so written raw it reached JS as broken bytes
        /// and the whole event was lost to a parse error. A whole pair goes as it is.
        /// </remarks>
        internal static string Escape(string s) {
            if (string.IsNullOrEmpty(s)) return "";
            int first = 0;
            while (first < s.Length && !NeedsEscape(s, first)) first++;
            if (first == s.Length) return s;

            var sb = new StringBuilder(s.Length + 8);
            sb.Append(s, 0, first);
            for (int i = first; i < s.Length; i++) {
                char c = s[i];
                if (!NeedsEscape(s, i)) {
                    sb.Append(c);
                    continue;
                }
                switch (c) {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        sb.Append("\\u");
                        for (int shift = 12; shift >= 0; shift -= 4) sb.Append(HexDigits[(c >> shift) & 15]);
                        break;
                }
            }
            return sb.ToString();
        }

        /// <summary>Whether the text holds half of a surrogate pair, as a field does between an emoji's two key events.</summary>
        internal static bool HasHalfCharacter(string s) {
            if (s == null) return false;
            for (int i = 0; i < s.Length; i++) {
                if (IsHalf(s, i)) return true;
            }
            return false;
        }

        static bool NeedsEscape(string s, int i) => s[i] < 32 || s[i] == '\\' || s[i] == '"' || IsHalf(s, i);

        static bool IsHalf(string s, int i) =>
            char.IsHighSurrogate(s[i]) ? i + 1 == s.Length || !char.IsLowSurrogate(s[i + 1])
            : char.IsLowSurrogate(s[i]) && (i == 0 || !char.IsHighSurrogate(s[i - 1]));
    }
}
