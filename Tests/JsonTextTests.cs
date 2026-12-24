using System.Collections.Generic;
using NUnit.Framework;

namespace OneJS.Tests {
    /// <summary>
    /// Text that C# puts into JSON for JS: what JSON.parse gives back is what went in, whatever the
    /// characters, and nothing in it is lost on the way through UTF-8.
    /// </summary>
    public class JsonTextTests {
        // From a method rather than [TestCase]: an attribute's strings are kept as UTF-8, which has no half characters.
        static IEnumerable<TestCaseData> Texts() {
            yield return new TestCaseData("plain", "plain").SetName("Escape: plain text goes as it is");
            yield return new TestCaseData("", "").SetName("Escape: empty stays empty");
            yield return new TestCaseData(null, "").SetName("Escape: null reads as empty");
            yield return new TestCaseData("a\"b\\c", "a\\\"b\\\\c").SetName("Escape: quote and backslash");
            yield return new TestCaseData("1\n2\r3\t4", "1\\n2\\r3\\t4").SetName("Escape: line ends and tab");
            yield return new TestCaseData("\b\f\u0001", "\\u0008\\u000c\\u0001").SetName("Escape: other control characters");
            yield return new TestCaseData("caf\u00e9 \u4f60", "caf\u00e9 \u4f60").SetName("Escape: letters past ASCII go as they are");
            yield return new TestCaseData("\ud83d\ude00!", "\ud83d\ude00!").SetName("Escape: a whole emoji goes as it is");
            yield return new TestCaseData("\ud83d", "\\ud83d").SetName("Escape: the first half of an emoji is written out");
            yield return new TestCaseData("\ude00", "\\ude00").SetName("Escape: the second half of an emoji is written out");
            yield return new TestCaseData("\ud83d\ud83d\ude00", "\\ud83d\ud83d\ude00").SetName("Escape: a half before a whole emoji is written out alone");
        }

        [TestCaseSource(nameof(Texts))]
        public void Escape_WritesWhatJsonAndUtf8Take(string text, string expected) {
            Assert.IsTrue(expected == JsonText.Escape(text));
        }

        [Test]
        public void HasHalfCharacter_FindsAPairWithOneSideMissing() {
            Assert.IsFalse(JsonText.HasHalfCharacter(null));
            Assert.IsFalse(JsonText.HasHalfCharacter("a\ud83d\ude00b"));
            Assert.IsTrue(JsonText.HasHalfCharacter("a\ud83d"));
            Assert.IsTrue(JsonText.HasHalfCharacter("\ude00b"));
        }
    }
}
