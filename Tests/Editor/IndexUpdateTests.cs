using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Constellation.Editor.Core;
using Constellation.Editor.Index;
using NUnit.Framework;
using UnityEditor;

namespace Constellation.Tests.Tests.Editor
{
    /// <summary>The real collectors on the open project: full scan, update, saving. The index of the user is left alone.</summary>
    public class IndexUpdateTests
    {
        private const string CachePath = "Temp/ConstellationTestIndex.bin";

        [SetUp]
        public void LeaveUserIndex() => ConstellationIndex.UseCacheFile(CachePath);

        [TearDown]
        public void RestoreIndex()
        {
            ConstellationIndex.UseCacheFile(null);
            File.Delete(CachePath);
        }

        [Test]
        public void Update_OfEveryAsset_GivesTheGraphOfAFullScan_AndIsWrittenLater()
        {
            Assert.IsTrue(ConstellationIndex.Rebuild(ScanScope.Assets));
            List<string> scanned = Describe(ConstellationIndex.Graph);
            byte[] file = File.ReadAllBytes(CachePath);

            foreach (bool scripts in new[] { false, true }) // apart: reading the scripts again would hide errors on the other assets
            {
                ReportAsChanged(scripts);
                Assert.IsTrue(ConstellationIndex.ApplyPendingChanges());
                CollectionAssert.AreEqual(scanned, Describe(ConstellationIndex.Graph), scripts ? "scripts" : "other assets");
            }
            CollectionAssert.AreEqual(file, File.ReadAllBytes(CachePath), "not written at each update");

            ConstellationIndex.Graph.AddOrGetNode("added", "Assets/Added.mat", NodeKind.Material, null, true);
            ConstellationIndex.Flush();
            ConstellationIndex.UseCacheFile(CachePath);
            Assert.IsTrue(ConstellationIndex.Graph.TryGetNode("added", out _), "written before a reload");
        }

        [Test]
        public void FailedUpdate_AsksForARescan_AndKeepsTheLastValidFile()
        {
            Assert.IsTrue(ConstellationIndex.Rebuild(ScanScope.Assets));
            List<string> scanned = Describe(ConstellationIndex.Graph);
            ConstellationIndex.Graph.AddOrGetNode("broken", null, NodeKind.Other, null, true); // a node without path breaks the update

            ReportAsChanged(scripts: false);
            Assert.Catch<Exception>(() => ConstellationIndex.ApplyPendingChanges());
            Assert.IsNotNull(ConstellationIndex.RescanReason);
            Assert.IsFalse(ConstellationIndex.ApplyPendingChanges());

            ConstellationIndex.UseCacheFile(CachePath); // as after a domain reload
            CollectionAssert.AreEqual(scanned, Describe(ConstellationIndex.Graph));
        }

        private static void ReportAsChanged(bool scripts) => ConstellationIndex.OnAssetsChanged(
            AssetDatabase.GetAllAssetPaths().Where(p => p.StartsWith("Assets/", StringComparison.Ordinal) && !AssetDatabase.IsValidFolder(p)
                    && ConstellationIndex.IsCodeFile(p) == scripts)
                .Take(ConstellationIndex.MaxIncrementalChanges), Array.Empty<string>());

        private static List<string> Describe(DependencyGraph graph) => graph.Nodes.Where(n => n.InScope)
            .Select(n => $"{n.Id}|{n.Path}|{n.Kind}|{n.TypeName}|{n.ClassName}|{n.CodeType}|{n.CodeTraits}|{n.FileTypeCount}|{n.Summary}")
            .Concat(graph.Edges.Select(e => $"{e.SourceId}>{e.TargetId}|{e.Kinds}|" + string.Join(";", e.Details.Select(d => d.ToString()).OrderBy(d => d, StringComparer.Ordinal))))
            .OrderBy(line => line, StringComparer.Ordinal).ToList();
    }
}
