using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Constellation.Editor.Core
{
    /// <summary>
    /// Texts of the interface in the chosen language, by technical key ("menu.show_links"). Each language is a file of
    /// <see cref="Folder"/>, "fr.csv": adding one adds the language. Exports, logs and command lines stay in English.
    /// </summary>
    public static class Localization
    {
        /// <summary>Shown by default, and where a text is not translated.</summary>
        public const string English = "en";

        private const string Folder = "Packages/com.ixamb.unity-constellation/Editor/Localization";

        private static string _current = English;
        private static Dictionary<string, string> _texts;
        private static Dictionary<string, string> _englishTexts;

        /// <summary>Code of the language, "fr". Set from the settings when the editor loads, and by the settings window.</summary>
        public static string Current
        {
            get => _current;
            set
            {
                _current = value;
                _texts = null;
            }
        }

        /// <summary>Codes of the languages that have a file, English first.</summary>
        public static List<string> GetLanguages() =>
            Directory.GetFiles(Path.GetFullPath(Folder), "*.csv")
                .Select(Path.GetFileNameWithoutExtension)
                .OrderBy(code => code != English)
                .ThenBy(code => code, StringComparer.Ordinal)
                .ToList();

        /// <summary>Name of a language in that language: "Français".</summary>
        public static string GetLanguageName(string code) => Load(code).GetValueOrDefault("language.name", code);

        public static string Tr(string key) =>
            (_texts ??= Load(_current)).TryGetValue(key, out string text) ? text : TrEnglish(key);

        /// <summary>A text with values: "{0} files".</summary>
        public static string Tr(string key, params object[] values) => string.Format(Tr(key), values);

        /// <summary>Name of a value of an enum: its key is "NodeKind.Scene".</summary>
        public static string TrEnum<TEnum>(TEnum value) where TEnum : struct, Enum => Tr($"{typeof(TEnum).Name}.{value}");

        /// <summary>The text in English whatever the language, or the key itself when it is unknown.</summary>
        public static string TrEnglish(string key) =>
            (_englishTexts ??= Load(English)).GetValueOrDefault(key, key);

        internal static Dictionary<string, string> Load(string code)
        {
            string path = Path.GetFullPath($"{Folder}/{code}.csv");
            return File.Exists(path) ? ParseCsv(File.ReadAllText(path)) : new Dictionary<string, string>();
        }

        /// <summary>
        /// Reads "key,value" lines, the first being the header. A value with a comma, a quote or a line break is quoted,
        /// its quotes doubled, as spreadsheets write it.
        /// </summary>
        internal static Dictionary<string, string> ParseCsv(string csv)
        {
            csv = csv.Replace("\r\n", "\n");
            Dictionary<string, string> texts = new(StringComparer.Ordinal);
            List<string> fields = new();
            StringBuilder field = new();
            bool quoted = false, isHeader = true;
            for (int i = 0; i <= csv.Length; i++)
            {
                char c = i < csv.Length ? csv[i] : '\n';
                if (quoted && i < csv.Length)
                {
                    if (c != '"')
                        field.Append(c);
                    else if (i + 1 < csv.Length && csv[i + 1] == '"')
                        field.Append(csv[++i]);
                    else
                        quoted = false;
                }
                else if (c == '"')
                    quoted = true;
                else if (c is ',' or '\n')
                {
                    fields.Add(field.ToString());
                    field.Clear();
                    if (c == ',')
                        continue;
                    if (!isHeader && fields.Count > 1 && fields[1].Length > 0) // an empty value: not translated yet
                        texts[fields[0]] = fields[1];
                    fields.Clear();
                    isHeader = false;
                }
                else
                    field.Append(c);
            }
            return texts;
        }
    }
}
