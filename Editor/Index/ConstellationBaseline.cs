using System;
using System.IO;
using Constellation.Editor.Core;
using UnityEngine;

namespace Constellation.Editor.Index
{
    /// <summary>
    /// The <see cref="AcceptedState"/> of the project, in a file to commit. Written only when the user accepts the current state.
    /// </summary>
    public static class ConstellationBaseline
    {
        public const string FilePath = "ProjectSettings/ConstellationBaseline.json";

        /// <summary>Null when no state was accepted.</summary>
        /// <exception cref="InvalidOperationException">The file is unreadable: a merge conflict, for example.</exception>
        public static AcceptedState Read()
        {
            if (!File.Exists(FilePath))
                return null;
            try
            {
                return JsonUtility.FromJson<AcceptedState>(File.ReadAllText(FilePath)) ?? throw new ArgumentException("the file is empty");
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is ArgumentException)
            {
                throw new InvalidOperationException($"{FilePath} cannot be read: {exception.Message}", exception);
            }
        }

        public static bool Save(AcceptedState state)
        {
            try
            {
                File.WriteAllText(FilePath, JsonUtility.ToJson(state, prettyPrint: true) + "\n");
                return true;
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                Debug.LogError($"[Constellation] Could not save {FilePath}: {exception.Message}");
                return false;
            }
        }
    }
}
