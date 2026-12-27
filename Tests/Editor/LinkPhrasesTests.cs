using System;
using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Core;
using NUnit.Framework;

namespace Constellation.Tests.Tests.Editor
{
    public class LinkPhrasesTests
    {
        [Test]
        public void EveryKind_HasItsOwnWords_DifferentInEachDirection()
        {
            HashSet<string> phrases = new HashSet<string>();
            foreach (EdgeKind kind in Enum.GetValues(typeof(EdgeKind)).Cast<EdgeKind>())
            {
                Assert.IsTrue(phrases.Add(LinkPhrases.Get(kind, LinkDirection.Dependencies)), $"{kind}, uses");
                Assert.IsTrue(phrases.Add(LinkPhrases.Get(kind, LinkDirection.Dependents)), $"{kind}, used by");
            }
            Assert.AreEqual("implements", LinkPhrases.Get(EdgeKind.Inherits, LinkDirection.Dependencies, implements: true));
        }
    }
}
