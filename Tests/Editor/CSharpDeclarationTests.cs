using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Core;
using NUnit.Framework;

namespace Constellation.Tests.Tests.Editor
{
    public class CSharpDeclarationTests
    {
        private static string Describe(string source) =>
            string.Join(" | ", CSharpDeclarationReader.Read(source).Select(t => $"{t.Kind} {t.FullName} ({t.DisplayName})"
                + (t.Traits != CodeTypeTraits.None ? " " + t.Traits : string.Empty) + (t.IsPartial ? " partial" : string.Empty)));

        [Test]
        public void Mentions_FindWhatTheCompilerErases()
        {
            const string source = @"
using Game.Data;
using static Game.Tools.Maths;
namespace Game.Play
{
    class Weapon
    {
        enum State { Idle }
        int Health;
        int A = Limits.Max;
        string B = nameof(Element);
        string C = $""{Texts.Title}!"";
        State D = State.Idle;
        object E = this.Hidden.X;
        // Comment.Only
        string F = ""Quoted.Name"";
        bool G() => Health is 3;
#if NEVER
        void H(Platform p) { }
#endif
    }
}";
            CodeMentions mentions = new();
            CSharpDeclarationReader.Read(source, mentions);
            ILookup<string, string> declared = CodeMentions.Index(new[]
            {
                "Game.Data.Limits", "Game.Element", "Game.Data.Texts", "Game.Play.Weapon+State", "Game.Tools.Maths", "Game.Platform",
                "Game.Health", "Game.Hidden", "Game.Comment", "Game.Quoted", "Other.Limits",
            });
            CollectionAssert.AreEquivalent(
                new[] { "Game.Data.Limits", "Game.Element", "Game.Data.Texts", "Game.Play.Weapon+State", "Game.Tools.Maths", "Game.Platform" },
                mentions.Names.Select(m => mentions.Resolve(m, declared)).Where(n => n != null).Distinct());
        }

        [Test]
        public void ReadsEveryKindAndTheNamespace()
        {
            const string source = @"
using System;
namespace Game.Core
{
    public interface IDamageable { void Hit(int amount); }
    [Serializable] public struct HitInfo { public int Amount; }
    public enum State : byte { Idle, Run }
    public delegate void Hit<in T>(T target);
    public record Score(int Value);
    public record struct Point(int X, int Y);
    public abstract class Unit<TData, TView> where TData : class, new() where TView : struct
    {
        public enum Mode { A }
        private class Cache { }
        void Update() { var record = 1; Action a = delegate { }; class_like(); }
    }
    public static partial class Tools { }
}";
            Assert.AreEqual(
                "Interface Game.Core.IDamageable (IDamageable) | Struct Game.Core.HitInfo (HitInfo) | Enum Game.Core.State (State)"
                + " | Delegate Game.Core.Hit`1 (Hit<T>) | Record Game.Core.Score (Score) | Record Game.Core.Point (Point)"
                + " | Class Game.Core.Unit`2 (Unit<TData, TView>) Abstract | Enum Game.Core.Unit`2+Mode (Unit<TData, TView>.Mode)"
                + " | Class Game.Core.Unit`2+Cache (Unit<TData, TView>.Cache) | Class Game.Core.Tools (Tools) Static partial",
                Describe(source));
        }

        [Test]
        public void FileScopedAndNestedNamespaces()
        {
            Assert.AreEqual("Class A.B.C.Player (Player)", Describe("namespace A.B { namespace C { class Player {} } }"));
            Assert.AreEqual("Class Game.Player (Player) | Enum Game.Mode (Mode)", Describe("namespace Game;\nclass Player { }\nenum Mode { A }"));
            Assert.AreEqual("Class Player (Player)", Describe("class Player { }"));
        }

        [Test]
        public void IgnoresCommentsStringsAndDirectives()
        {
            const string source = @"
// class NotInComment {}
/* struct NotInBlock {} */
#if UNITY_EDITOR
class Real { string a = ""class NotInString {}""; string b = @""enum NotInVerbatim {}""; string c = $""{x} class NotInterpolated {{}}""; char d = '{'; }
#endif
class Other { }";
            Assert.AreEqual("Class Real (Real) | Class Other (Other)", Describe(source));
        }

        [Test]
        public void PartialTypesAndDuplicatesAreMerged()
        {
            const string source = "#if A\npartial class P { }\n#else\npartial class P { }\n#endif\nabstract partial class P { }";
            Assert.AreEqual("Class P (P) Abstract partial", Describe(source));
        }

        [Test]
        public void GenericDelegateReturnTypes()
        {
            Assert.AreEqual("Delegate Make`1 (Make<T>)", Describe("public delegate List<Dictionary<int, T>> Make<T>(int n);"));
            Assert.AreEqual("Class Holder (Holder)", Describe("class Holder { unsafe delegate*<int, void> ptr; }"));
        }
    
        [Test]
        public void ReadsTheSummaryOfEachType()
        {
            const string source = @"
namespace Game
{
    /// <summary>
    /// Hit points, see <see cref=""T:Game.Health""/> and <see cref=""Game.Health.TakeDamage(int)""/>;
    /// holds a <c>List&lt;int&gt;</c> of <paramref name=""x""/>.
    /// </summary>
    /// <remarks>Not shown.</remarks>
    [RequireComponent(typeof(Rigidbody))]
    [Serializable]
    public sealed partial class Health
    {
        /// <summary>Nested state.</summary>
        public enum State { Alive }

        // Plain comment.
        public class NoDoc { }
    }

    /// <summary>Old doc.</summary>
    // Unrelated comment.
    public struct Cut { }

    /// <summary>A score.</summary>
    public record Score(int Value);

    /// <summary>On a delegate.</summary>
    public delegate void Changed(int value);
}";
            Dictionary<string, DeclaredCodeType> types = CSharpDeclarationReader.Read(source).ToDictionary(t => t.Name);
            Assert.AreEqual("Hit points, see Health and TakeDamage; holds a List<int> of x.", types["Health"].Summary);
            Assert.AreEqual("Nested state.", types["State"].Summary);
            Assert.IsNull(types["NoDoc"].Summary);
            Assert.IsNull(types["Cut"].Summary, "a plain comment between the doc and the type breaks the link");
            Assert.AreEqual("A score.", types["Score"].Summary);
            Assert.AreEqual("On a delegate.", types["Changed"].Summary);
        }
}
}
