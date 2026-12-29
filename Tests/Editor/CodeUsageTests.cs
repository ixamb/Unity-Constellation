using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Collectors.Code;
using NUnit.Framework;

namespace Constellation.Tests.Tests.Editor
{
    public class Manager
    {
        public static Manager Current;
        public static int Count;
        public static Manager Instance { get; private set; }
        public static event Action Changed;
        public static void Reset() => Count = 0;
        public static Manager GetInstance() => Instance;
        public static void Notify() => Changed?.Invoke();
    }

    public class Singleton<T> where T : class
    {
        private static T _instance;
        public static T Instance => _instance;
    }

    public class Audio : Singleton<Audio>
    {
    }

    public static class Utils
    {
        public const int Max = 3;
        public static int Twice(int value) => value * 2;
    }

    public class Health : UnityEngine.MonoBehaviour
    {
    }

    public class Player : UnityEngine.MonoBehaviour
    {
        private void Start()
        {
            Manager.Instance.ToString();
            Audio audio = Audio.Instance;
            Utils.Twice(Utils.Max);
            GetComponent<Health>();
            Manager.Changed += OnChanged;
        }

        private void Find() => GetComponent(typeof(Health));

        private void OnChanged()
        {
        }

        private IEnumerator Routine()
        {
            yield return null;
            Manager current = Manager.Current;
        }

        private void Lambda()
        {
            Action action = () => Manager.Reset();
            action();
        }

        private void Factory() => Manager.GetInstance();
    }

    public enum Element { Fire, Ice }

    public struct Hit { }

    public class Tracker { public void Ping() { } }

    public class Marker : Attribute { }

    public interface ITarget { }

    public class Bag<T> { }

    public class Exotic : Exception { }

    public class Consumer
    {
        private Bag<Tracker> _bag;
        public void Take(Element element) { }
        private Hit[] Give() => null;
        [Marker] private void Constrained<T>() where T : ITarget { }

        private void Body(object value)
        {
            try
            {
                Action later = () => ((Audio)value).ToString();
                later();
            }
            catch (Exotic)
            {
            }
        }
    }

    public static class Bootstrap
    {
        [UnityEngine.RuntimeInitializeOnLoadMethod]
        private static void Run() { }
    }

    public class CodeUsageTests
    {
        private static bool IsSample(Type type) => type.Namespace == typeof(Manager).Namespace;

        private static string[] Describe(Type type) =>
            CodeUsageScanner.ScanOwnCode(type, t => IsSample(t) && !t.Name.StartsWith("<", StringComparison.Ordinal) ? t : null)
                .Select(u => $"{u.Kind} {u.Target.Name}: {u.Description}")
                .OrderBy(s => s, StringComparer.Ordinal)
                .ToArray();

        [Test]
        public void Scan_FindsSingletonsStaticAccessesAndLookups()
        {
            CollectionAssert.AreEquivalent(new[]
            {
                "SingletonAccess Manager: Player.Start → Manager.Instance",
                "SingletonAccess Audio: Player.Start → Singleton<Audio>.Instance",
                "StaticAccess Utils: Player.Start → Utils.Twice()",
                "ComponentLookup Health: Player.Start → GetComponent<Health>",
                "StaticAccess Manager: Player.Start → Manager.Changed",
                "ComponentLookup Health: Player.Find → GetComponent<Health>",
                "SingletonAccess Manager: Player.Routine → Manager.Current",
                "StaticAccess Manager: Player.Lambda (lambda) → Manager.Reset()",
                "SingletonAccess Manager: Player.Factory → Manager.GetInstance()",
            }, Describe(typeof(Player)));
        }

        [Test]
        public void ScanTypeUses_FindsEveryTypeNamedInTheCode()
        {
            List<CodeUsage> uses = CodeUsageScanner.ScanTypeUses(typeof(Consumer), t => IsSample(t) ? t : null);
            CollectionAssert.AreEquivalent(
                new[] { typeof(Element), typeof(Hit), typeof(Tracker), typeof(Marker), typeof(ITarget), typeof(Bag<>), typeof(Exotic), typeof(Audio) },
                uses.Select(u => u.Target).Where(t => !t.Name.StartsWith("<")).Distinct());
            Assert.IsTrue(uses.Any(u => u.Description == "Consumer: Take (parameter element)"));
        }

        [Test]
        public void EntryPoints_AreTypesUnityCalls()
        {
            Assert.IsTrue(CodeUsageScanner.IsEntryPoint(typeof(Bootstrap)));
            Assert.IsFalse(CodeUsageScanner.IsEntryPoint(typeof(Consumer)));
        }

        private static class NoState { public const int Max = 3; public static readonly string Name = "a"; public static int Twice(int value) => value * 2; }
        private static class Property { public static int Count { get; set; } }
        private static class ReadonlyList { public static readonly List<int> All = new(); }

        [TestCase(typeof(NoState), false)]
        [TestCase(typeof(Property), true)]
        [TestCase(typeof(ReadonlyList), true)]
        public void KeepsStaticState_SeesFieldsThatCanChange(System.Type type, bool expected) =>
            Assert.AreEqual(expected, CodeUsageScanner.KeepsStaticState(type));

        [Test]
        public void Scan_IgnoresTheClassItselfAndFrameworkClasses()
        {
            // Manager only uses its own statics; Singleton<T> returns a generic parameter.
            CollectionAssert.IsEmpty(Describe(typeof(Manager)));
            CollectionAssert.IsEmpty(Describe(typeof(Singleton<>)));
            CollectionAssert.IsEmpty(CodeUsageScanner.ScanOwnCode(typeof(Player), _ => null));
        }

        [TestCase(typeof(Manager), typeof(Manager), true)]
        [TestCase(typeof(Singleton<Audio>), typeof(Audio), true)]
        [TestCase(typeof(Manager), typeof(int), false)]
        [TestCase(typeof(Utils), typeof(Manager), false)]
        public void IsSingleton(Type declaring, Type returned, bool expected)
        {
            Assert.AreEqual(expected, CodeUsageScanner.IsSingleton(declaring, returned));
        }

        [Test]
        public void Outermost_IsTheTopLevelGenericDefinition()
        {
            Assert.AreEqual(typeof(Singleton<>), CodeUsageScanner.GetOutermost(typeof(Singleton<Audio>)));
            Assert.AreEqual(typeof(CodeUsageTests), CodeUsageScanner.GetOutermost(typeof(Nested)));
            Assert.AreEqual(typeof(Manager), CodeUsageScanner.GetOutermost(typeof(Manager[])));
            Assert.IsNull(CodeUsageScanner.GetOutermost(typeof(Singleton<>).GetGenericArguments()[0]));
        }

        [Test]
        public void Pretty_HandlesClassesNestedInGenericClasses()
        {
            // Generic (it has the outer class's argument), but no "`1" in its name.
            Type enumerator = typeof(System.Collections.Generic.List<int>.Enumerator);
            Assert.IsTrue(enumerator.IsGenericType);
            Assert.AreEqual("Enumerator<Int32>", CodeUsageScanner.Pretty(enumerator));
            Assert.AreEqual("Singleton<Audio>", CodeUsageScanner.Pretty(typeof(Singleton<Audio>)));
            Assert.AreEqual("Manager", CodeUsageScanner.Pretty(typeof(Manager)));
        }

        private class Nested
        {
        }
    }
}