using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Constellation.Editor.Core;
using UnityEngine;
using static Constellation.Editor.Core.Localization;

namespace Constellation.Editor.Index
{
    /// <summary>
    /// The architecture rules of the project, in ProjectSettings/ConstellationRules.json: a file to commit, shared by
    /// the team. Written only when the user edits the rules.
    /// </summary>
    public static class ConstellationRules
    {
        public const string FilePath = "ProjectSettings/ConstellationRules.json";

        [Serializable]
        private sealed class Content
        {
            public List<ArchitectureRule> rules = new();
        }

        private static List<ArchitectureRule> _rules;
        private static DateTime _readTime;

        /// <summary>Raised after the rules were edited here.</summary>
        public static event Action Changed;

        /// <summary>Why the file could not be read (merge conflict, typo…), or null.</summary>
        public static string Error => _readError == null ? null : Tr("rules.unreadable", FilePath, _readError);

        private static string _readError;

        /// <summary>Current rules; the file is read again when it changed. The same list as long as it did not.</summary>
        public static IReadOnlyList<ArchitectureRule> Get()
        {
            DateTime time = File.Exists(FilePath) ? File.GetLastWriteTimeUtc(FilePath) : default;
            if (_rules != null && time == _readTime)
                return _rules;
            _readTime = time;
            _rules = new List<ArchitectureRule>();
            _readError = null;
            if (time == default)
                return _rules;
            try
            {
                _rules = JsonUtility.FromJson<Content>(File.ReadAllText(FilePath))?.rules ?? _rules;
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is ArgumentException)
            {
                _readError = exception.Message;
            }
            return _rules;
        }

        /// <summary>Writes the complete rules. Does nothing when the file is unreadable: it is not ours to overwrite.</summary>
        public static void Save(IEnumerable<ArchitectureRule> rules)
        {
            IReadOnlyList<ArchitectureRule> current = Get();
            Content content = new() { rules = rules.Where(r => r.IsComplete).ToList() };
            if (Error != null || content.rules.Select(r => r.ToString()).SequenceEqual(current.Select(r => r.ToString())))
                return;
            try
            {
                File.WriteAllText(FilePath, JsonUtility.ToJson(content, prettyPrint: true) + "\n");
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                Debug.LogError($"[Constellation] Could not save the architecture rules: {exception.Message}");
                return;
            }
            _rules = null;
            Changed?.Invoke();
        }
    }
}
