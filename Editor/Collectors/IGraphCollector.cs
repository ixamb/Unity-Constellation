using Constellation.Editor.Core;

namespace Constellation.Editor.Collectors
{
    /// <summary>Called periodically with a description and a 0..1 progress. Return true to cancel.</summary>
    public delegate bool ProgressCallback(string info, float progress);

    /// <summary>
    /// A source of links. Collectors run in sequence on the same graph; each one adds nodes, merges
    /// edge kinds and attaches details. Implementations must be read-only toward the project.
    /// </summary>
    public interface IGraphCollector
    {
        string DisplayName { get; }

        /// <summary>Fills <paramref name="graph"/>. Returns false if the user canceled.</summary>
        bool Collect(DependencyGraph graph, ScanScope scope, ProgressCallback progress);
    }
}
