using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Constellation.Editor.Core;
using Constellation.Editor.UI;
using NUnit.Framework;

namespace Constellation.Tests.Tests.Editor
{
    /// <summary>The tests compare English texts, whatever language the editor is set to.</summary>
    [SetUpFixture]
    public class EnglishTexts
    {
        private string _before;

        [OneTimeSetUp]
        public void Set()
        {
            _before = Localization.Current;
            Localization.Current = Localization.English;
        }

        [OneTimeTearDown]
        public void Restore() => Localization.Current = _before;
    }

    public class LocalizationTests
    {
        private static readonly Type[] NamedEnums =
        {
            typeof(NodeKind), typeof(EdgeKind), typeof(CodeTypeKind), typeof(ArchitectureCriterion), typeof(LinkGroup), typeof(NodeStyle), typeof(HighlightTrigger), typeof(MapTheme), typeof(ProjectPart),
        };

        [Test]
        public void Texts_FollowTheLanguage_AndKeepTheirValues()
        {
            Assert.AreEqual("3 files", Localization.Tr("count.files", 3));
            Localization.Current = "fr";
            try
            {
                Assert.AreEqual("3 fichiers", Localization.Tr("count.files", 3));
                Assert.AreEqual("3 files", string.Format(Localization.TrEnglish("count.files"), 3));
                Assert.AreEqual("Scène", Localization.TrEnum(NodeKind.Scene));
                Assert.AreEqual("no.such_key", Localization.Tr("no.such_key"));
                Assert.AreEqual("Links", MapModelBuilder.TranslateName("Links"), "a folder of the project keeps its name");
                Assert.AreEqual("(racine)", MapModelBuilder.TranslateName(ProjectMap.RootFolder));

                Localization.Current = "no such language";
                Assert.AreEqual("3 files", Localization.Tr("count.files", 3));
            }
            finally
            {
                Localization.Current = Localization.English;
            }
        }

        [Test]
        public void Csv_ReadsQuotesCommasAndLineBreaks()
        {
            Dictionary<string, string> texts = Localization.ParseCsv("key,value\r\na,plain\r\nb,\"one, \"\"two\"\"\r\nthree\"\r\nempty,\r\nlast,end");
            CollectionAssert.AreEquivalent(new[] { "a", "b", "last" }, texts.Keys);
            Assert.AreEqual("plain", texts["a"]);
            Assert.AreEqual("one, \"two\"\nthree", texts["b"]);
            Assert.AreEqual("end", texts["last"]);
        }

        [Test]
        public void Languages_HaveTheSameKeysAndValues()
        {
            List<string> languages = Localization.GetLanguages();
            Assert.AreEqual(Localization.English, languages[0]);
            CollectionAssert.Contains(languages, "fr");
            Dictionary<string, string> english = Localization.Load(Localization.English);
            foreach (string language in languages)
            {
                Dictionary<string, string> texts = Localization.Load(language);
                Assert.AreEqual(string.Empty, string.Join(" ¦ ", english.Keys.Except(texts.Keys)), $"{language}: not translated");
                Assert.AreEqual(string.Empty, string.Join(" ¦ ", texts.Keys.Except(english.Keys)), $"{language}: unknown keys");
                foreach (string key in english.Keys)
                    CollectionAssert.AreEquivalent(Values(english[key]), Values(texts[key]), $"{language}: {key}");
            }

            static List<string> Values(string text) => Regex.Matches(text, @"\{\d+[^}]*\}").Cast<Match>().Select(m => m.Value).Distinct().ToList();
        }

        /// <summary>Reads the keys in the source: a misspelled key, or a text no longer used, fails here.</summary>
        [Test]
        public void Keys_OfTheCodeAndOfTheFiles_AreTheSame()
        {
            HashSet<string> keys = new(Localization.Load(Localization.English).Keys);
            HashSet<string> used = new() { "language.name" };
            foreach (Type type in NamedEnums)
                used.UnionWith(Enum.GetNames(type).Select(name => $"{type.Name}.{name}"));
            used.ExceptWith(new[] { "EdgeKind.None", "LinkGroup.None", "LinkGroup.All" }); // never shown
            foreach (string file in Directory.GetFiles(Path.Combine(GetPackageFolder(), "Editor"), "*.cs", SearchOption.AllDirectories))
            {
                string source = File.ReadAllText(file);
                used.UnionWith(Regex.Matches(source, @"\bTr(English)?\(""([^""]+)""").Cast<Match>().Select(m => m.Groups[2].Value));
                // Keys kept in tables and translated when shown.
                used.UnionWith(Regex.Matches(source, @"""((view|help|build|detail|scan_step)\.[a-z_.]+)""").Cast<Match>().Select(m => m.Groups[1].Value));
            }
            Assert.AreEqual(string.Empty, string.Join(" ¦ ", used.Except(keys)), "keys without a text");
            Assert.AreEqual(string.Empty, string.Join(" ¦ ", keys.Except(used)), "texts no longer used");
        }

        private static string GetPackageFolder([CallerFilePath] string path = null) =>
            Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path), "..", ".."));
    }
}
