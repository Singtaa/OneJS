using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NUnit.Framework;
using OneJS.Editor;

namespace OneJS.Tests.Editor {
    /// <summary>
    /// Every Unity type Runtime/Styling looks up by name is kept by Plugins/link.xml.
    /// The linker cannot see such a lookup, so a type missing there works in the
    /// editor and is gone from a player: resource() threw in every stripped Unity 6.5
    /// build because ResolvedResourcePath was not listed.
    /// </summary>
    public class LinkXmlTests {
        // Unity's property table only feeds the unknown-property diagnostic, which
        // turns itself off with one warning when the table is not there.
        static readonly string[] Optional = { "UnityEngine.UIElements.StyleSheets.StylePropertyUtil" };

        static readonly Regex Lookup = new Regex(@"(?:GetType|RequireType)\((?:assembly,)?\s*""(UnityEngine\.[\w.]+)""");

        [Test]
        public void EveryUnityTypeStylingLooksUpByName_IsKept() {
            var root = OneJSPackage.Root();
            Assert.IsNotNull(root, "Could not find the OneJS package root.");
            var lookedUp = Directory.GetFiles(Path.Combine(root, "Runtime/Styling"), "*.cs")
                .SelectMany(f => Lookup.Matches(File.ReadAllText(f)).Cast<Match>())
                .Select(m => m.Groups[1].Value).Distinct().ToList();
            Assert.That(lookedUp, Has.Member("UnityEngine.UIElements.StyleSheets.ResolvedResourcePath")
                .And.Member("UnityEngine.UIElements.StyleSheets.StyleSheetBuilder"), "precondition: the lookups are still written the way this test reads them");

            var kept = new HashSet<string>(XDocument.Load(Path.Combine(root, "Plugins/link.xml"))
                .Descendants("type").Select(t => (string)t.Attribute("fullname")));
            CollectionAssert.IsEmpty(lookedUp.Except(kept).Except(Optional).ToList(), "looked up by name but not kept in Plugins/link.xml");
        }
    }
}
