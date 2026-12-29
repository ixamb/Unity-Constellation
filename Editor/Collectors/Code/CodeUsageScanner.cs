using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Constellation.Editor.Core;

namespace Constellation.Editor.Collectors.Code
{
    /// <summary>One use of another class found in the compiled code of a class.</summary>
    public readonly struct CodeUsage
    {
        public CodeUsage(Type target, EdgeKind kind, string description)
        {
            Target = target;
            Kind = kind;
            Description = description;
        }

        /// <summary>The class used (outermost declaring class, generic definition).</summary>
        public Type Target { get; }

        /// <summary><see cref="EdgeKind.SingletonAccess"/>, <see cref="EdgeKind.StaticAccess"/> or <see cref="EdgeKind.ComponentLookup"/>.</summary>
        public EdgeKind Kind { get; }

        /// <summary>Where and what, e.g. "Player.Start → GameManager.Instance".</summary>
        public string Description { get; }
    }

    /// <summary>
    /// Reads the IL of a class's methods (with reflection only: read-only, no extra package) and lists what they use
    /// of other classes: singletons (static field or property returning its own class, whatever its name), other
    /// static members, and component lookups (<c>GetComponent&lt;T&gt;</c>, <c>AddComponent</c>, <c>FindObjectOfType</c>…).
    /// Lambdas, iterators and async methods (compiler-generated nested classes) count for the class that declares them.
    /// <see cref="ScanTypeUses"/> lists every other use of a type. Constants and enum values are inlined by the
    /// compiler and are not seen here: see <see cref="CodeMentions"/>.
    /// </summary>
    public static class CodeUsageScanner
    {
        private const BindingFlags AllDeclared =
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        private static readonly HashSet<string> LookupMethods = new(StringComparer.Ordinal)
        {
            "GetComponent", "GetComponents", "TryGetComponent",
            "GetComponentInChildren", "GetComponentsInChildren", "GetComponentInParent", "GetComponentsInParent",
            "AddComponent",
            "FindObjectOfType", "FindObjectsOfType", "FindFirstObjectByType", "FindAnyObjectByType", "FindObjectsByType",
        };

        private static Dictionary<short, OpCode> _opCodes;

        /// <param name="type">Class whose code is read (its nested classes included).</param>
        /// <param name="isProjectClass">Classes worth a link (those of the project's scripts).</param>
        public static List<CodeUsage> Scan(Type type, Func<Type, bool> isProjectClass)
        {
            List<CodeUsage> usages = new List<CodeUsage>();
            HashSet<(Type, EdgeKind, string)> seen = new HashSet<(Type, EdgeKind, string)>();
            foreach (Type declaring in SelfAndNested(type))
            {
                foreach (MethodBase method in declaring.GetMethods(AllDeclared).Cast<MethodBase>().Concat(declaring.GetConstructors(AllDeclared)))
                {
                    foreach ((Type target, EdgeKind kind, string member) in ScanMethod(method))
                    {
                        Type owner = GetOutermost(target);
                        if (owner == null || owner == type || !isProjectClass(owner))
                            continue;
                        string description = $"{type.Name}.{GetMethodName(method)} → {member}";
                        if (seen.Add((owner, kind, description)))
                            usages.Add(new CodeUsage(owner, kind, description));
                    }
                }
            }
            return usages;
        }

        /// <summary>
        /// Usages in the code of <paramref name="type"/> alone: its methods and the code the compiler moved out of them
        /// (lambdas, iterators, async), not the types declared inside it (each is scanned on its own).
        /// </summary>
        /// <param name="projectTypeOf">
        /// The project type to link a used type to (itself, or the type that declares it), or null: not worth a link.
        /// </param>
        public static List<CodeUsage> ScanOwnCode(Type type, Func<Type, Type> projectTypeOf)
        {
            List<CodeUsage> usages = new List<CodeUsage>();
            HashSet<(Type, EdgeKind, string)> seen = new HashSet<(Type, EdgeKind, string)>();
            foreach (Type declaring in SelfAndGenerated(type))
            {
                foreach (MethodBase method in declaring.GetMethods(AllDeclared).Cast<MethodBase>().Concat(declaring.GetConstructors(AllDeclared)))
                {
                    foreach ((Type target, EdgeKind kind, string member) in ScanMethod(method))
                    {
                        Type used = Normalize(target);
                        Type owner = used != null ? projectTypeOf(used) ?? projectTypeOf(GetOutermost(used)) : null;
                        if (owner == null || owner == type)
                            continue;
                        string description = $"{type.Name}.{GetMethodName(method)} → {member}";
                        if (seen.Add((owner, kind, description)))
                            usages.Add(new CodeUsage(owner, kind, description));
                    }
                }
            }
            return usages;
        }

        /// <summary>
        /// Every type that <paramref name="type"/> names in its declaration, its members and their code: parameters,
        /// return types, fields, local variables, creations, casts, calls, type arguments, constraints, attributes.
        /// </summary>
        /// <param name="projectTypeOf">See <see cref="ScanOwnCode"/>.</param>
        public static List<CodeUsage> ScanTypeUses(Type type, Func<Type, Type> projectTypeOf)
        {
            List<CodeUsage> usages = new List<CodeUsage>();
            HashSet<(Type, string)> seen = new HashSet<(Type, string)>();

            Add(type.BaseType, "base type");
            foreach (Type implemented in type.GetInterfaces())
                Add(implemented, "interface");
            AddConstraints(type.GetGenericArguments(), "constraint");
            AddAttributes(type, "attribute");

            foreach (Type declaring in SelfAndGenerated(type))
            {
                bool generated = declaring != type;
                foreach (FieldInfo field in declaring.GetFields(AllDeclared))
                {
                    if (generated)
                    {
                        Add(field.FieldType, "local variable");
                        continue;
                    }
                    Add(field.FieldType, field.Name);
                    AddAttributes(field, field.Name);
                }
                foreach (MemberInfo member in declaring.GetProperties(AllDeclared).Cast<MemberInfo>().Concat(declaring.GetEvents(AllDeclared)))
                    AddAttributes(member, member.Name);

                foreach (MethodBase method in declaring.GetMethods(AllDeclared).Cast<MethodBase>().Concat(declaring.GetConstructors(AllDeclared)))
                {
                    string name = GetMethodName(method);
                    AddAttributes(method, name);
                    foreach (ParameterInfo parameter in method.GetParameters())
                    {
                        Add(parameter.ParameterType, $"{name} (parameter {parameter.Name})");
                        AddAttributes(parameter, name);
                    }
                    if (method is MethodInfo returning)
                    {
                        Add(returning.ReturnType, $"{name} (return type)");
                        foreach (Type modifier in returning.ReturnParameter.GetRequiredCustomModifiers()) // init accessors
                            Add(modifier, name);
                    }
                    if (method.IsGenericMethodDefinition)
                        AddConstraints(method.GetGenericArguments(), $"{name} (constraint)");
                    foreach (Type used in ReadBodyTypes(method))
                        Add(used, name);
                }
            }
            return usages;

            void Add(Type used, string place)
            {
                foreach (Type named in Expand(used))
                {
                    Type target = projectTypeOf(named);
                    if (target != null && target != type && seen.Add((target, place)))
                        usages.Add(new CodeUsage(target, EdgeKind.TypeUse, $"{type.Name}: {place}"));
                }
            }

            void AddConstraints(Type[] arguments, string place)
            {
                foreach (Type constraint in arguments.Where(a => a.IsGenericParameter).SelectMany(a => a.GetGenericParameterConstraints()))
                    Add(constraint, place);
            }

            void AddAttributes(object member, string place)
            {
                foreach (CustomAttributeData attribute in ReadAttributes(member))
                {
                    Add(attribute.AttributeType, $"{place} ([{attribute.AttributeType.Name}])");
                    foreach (CustomAttributeTypedArgument argument in attribute.ConstructorArguments.Concat(attribute.NamedArguments.Select(n => n.TypedValue)))
                    {
                        Add(argument.ArgumentType, place);
                        Add(argument.Value as Type, place);
                    }
                }
            }
        }

        private static readonly HashSet<string> EntryPointAttributes = new(StringComparer.Ordinal)
        {
            "RuntimeInitializeOnLoadMethodAttribute", "InitializeOnLoadAttribute", "InitializeOnLoadMethodAttribute", "MenuItem",
            "DidReloadScripts", "PostProcessBuildAttribute", "SettingsProviderAttribute", "CustomEditor", "CustomPropertyDrawer",
            "PreserveAttribute", "TestAttribute", "UnityTestAttribute",
        };

        /// <summary>Unity calls this type by itself, without any reference to it: [RuntimeInitializeOnLoadMethod], [MenuItem]…</summary>
        public static bool IsEntryPoint(Type type)
        {
            for (Type current = type.BaseType; current != null; current = current.BaseType)
            {
                if (current.FullName == "UnityEditor.AssetPostprocessor")
                    return true;
            }
            return type.GetMethods(AllDeclared).Cast<MemberInfo>().Append(type)
                .SelectMany(ReadAttributes).Any(a => EntryPointAttributes.Contains(a.AttributeType.Name));
        }

        private static IList<CustomAttributeData> ReadAttributes(object member)
        {
            try
            {
                return member is ParameterInfo parameter
                    ? CustomAttributeData.GetCustomAttributes(parameter)
                    : CustomAttributeData.GetCustomAttributes((MemberInfo)member);
            }
            catch (Exception)
            {
                return Array.Empty<CustomAttributeData>(); // attribute of a missing assembly: skipped
            }
        }

        /// <summary>The type (see <see cref="Normalize"/>) and its type arguments, at any depth.</summary>
        private static IEnumerable<Type> Expand(Type type)
        {
            while (type != null && type.HasElementType)
                type = type.GetElementType();
            Type normalized = Normalize(type);
            if (normalized == null)
                yield break;
            yield return normalized;
            if (!type.IsGenericType)
                yield break;
            foreach (Type argument in type.GetGenericArguments().SelectMany(Expand))
                yield return argument;
        }

        /// <summary>Types of the local variables of a method and of everything its code creates, casts, calls or reads.</summary>
        private static IEnumerable<Type> ReadBodyTypes(MethodBase method)
        {
            MethodBody body = GetBody(method);
            if (body == null)
                yield break;
            foreach (LocalVariableInfo local in body.LocalVariables)
                yield return local.LocalType;
            foreach (ExceptionHandlingClause clause in body.ExceptionHandlingClauses)
            {
                if (clause.Flags == ExceptionHandlingClauseOptions.Clause)
                    yield return clause.CatchType;
            }
            foreach ((OpCode _, MemberInfo member) in ReadMembers(method, body))
            {
                yield return member as Type ?? member?.DeclaringType;
                if (member is MethodInfo { IsGenericMethod: true } called)
                {
                    foreach (Type argument in called.GetGenericArguments())
                        yield return argument;
                }
            }
        }

        /// <summary>The type itself and the compiler-generated types inside it (closures, iterators, async state machines).</summary>
        private static IEnumerable<Type> SelfAndGenerated(Type type)
        {
            yield return type;
            foreach (Type nested in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (!nested.Name.StartsWith("<", StringComparison.Ordinal))
                    continue;
                foreach (Type inner in SelfAndGenerated(nested))
                    yield return inner;
            }
        }

        /// <summary>Element type of arrays and pointers, generic definition of constructed types; null for generic parameters.</summary>
        public static Type Normalize(Type type)
        {
            while (type != null && (type.IsArray || type.IsByRef || type.IsPointer))
                type = type.GetElementType();
            if (type == null || type.IsGenericParameter)
                return null;
            return type.IsGenericType && !type.IsGenericTypeDefinition ? type.GetGenericTypeDefinition() : type;
        }

        /// <summary>The class itself and every class nested in it, compiler-generated ones included.</summary>
        private static IEnumerable<Type> SelfAndNested(Type type)
        {
            yield return type;
            foreach (Type nested in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
            {
                foreach (Type inner in SelfAndNested(nested))
                    yield return inner;
            }
        }

        /// <summary>The top-level class declaring <paramref name="type"/>, as a generic definition; null for generic parameters.</summary>
        public static Type GetOutermost(Type type)
        {
            while (type != null && (type.IsArray || type.IsByRef || type.IsPointer))
                type = type.GetElementType();
            if (type == null || type.IsGenericParameter)
                return null;
            while (type.DeclaringType != null)
                type = type.DeclaringType;
            return type.IsGenericType && !type.IsGenericTypeDefinition ? type.GetGenericTypeDefinition() : type;
        }

        /// <summary>"Start", or "Start (lambda)" for code the compiler moved out of a method.</summary>
        private static string GetMethodName(MethodBase method)
        {
            string name = method.Name;
            if (name.StartsWith("<", StringComparison.Ordinal))
            {
                int end = name.IndexOf('>');
                return end > 1 ? name.Substring(1, end - 1) + " (lambda)" : name;
            }
            Type declaring = method.DeclaringType;
            if (declaring != null && declaring.Name.StartsWith("<", StringComparison.Ordinal))
            {
                // Iterator or async state machine: "<Load>d__4".
                int end = declaring.Name.IndexOf('>');
                if (end > 1)
                    return declaring.Name.Substring(1, end - 1);
            }
            return name == ".ctor" ? "constructor" : name == ".cctor" ? "static constructor" : name;
        }

        private static IEnumerable<(Type target, EdgeKind kind, string member)> ScanMethod(MethodBase method)
        {
            Type lastToken = null; // typeof(X) just before a call: GetComponent(typeof(X))
            foreach ((OpCode opCode, MemberInfo member) in ReadMembers(method, GetBody(method)))
            {
                if (opCode.OperandType == OperandType.InlineType)
                    continue;
                foreach ((Type, EdgeKind, string) usage in Classify(opCode, member, ref lastToken))
                    yield return usage;
            }
        }

        private static MethodBody GetBody(MethodBase method)
        {
            try
            {
                return method.GetMethodBody();
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>The members (types included) named by the instructions of a method; null for one that cannot be resolved.</summary>
        private static IEnumerable<(OpCode opCode, MemberInfo member)> ReadMembers(MethodBase method, MethodBody body)
        {
            byte[] il = body?.GetILAsByteArray();
            if (il == null || il.Length == 0)
                yield break;

            Type[] typeArguments = method.DeclaringType != null && method.DeclaringType.IsGenericType
                ? method.DeclaringType.GetGenericArguments()
                : null;
            Type[] methodArguments = method.IsGenericMethod ? method.GetGenericArguments() : null;

            int position = 0;
            while (position < il.Length)
            {
                if (!TryReadOpCode(il, ref position, out OpCode opCode))
                    yield break;
                int operandSize = GetOperandSize(opCode.OperandType, il, position);
                if (operandSize < 0 || position + operandSize > il.Length)
                    yield break;

                if (opCode.OperandType == OperandType.InlineField || opCode.OperandType == OperandType.InlineMethod
                    || opCode.OperandType == OperandType.InlineTok || opCode.OperandType == OperandType.InlineType)
                    yield return (opCode, Resolve(method.Module, BitConverter.ToInt32(il, position), typeArguments, methodArguments));
                position += operandSize;
            }
        }

        private static IEnumerable<(Type, EdgeKind, string)> Classify(OpCode opCode, MemberInfo member, ref Type lastToken)
        {
            List<(Type, EdgeKind, string)> found = new List<(Type, EdgeKind, string)>();
            switch (member)
            {
                case Type token when opCode == OpCodes.Ldtoken:
                    lastToken = token;
                    return found;

                case FieldInfo field when field.IsStatic && !field.IsLiteral
                                          && (opCode == OpCodes.Ldsfld || opCode == OpCodes.Ldsflda || opCode == OpCodes.Stsfld):
                {
                    Type declaring = field.DeclaringType;
                    string name = $"{Pretty(declaring)}.{field.Name}";
                    if (opCode != OpCodes.Stsfld && IsSingleton(declaring, field.FieldType))
                        found.Add((field.FieldType, EdgeKind.SingletonAccess, name));
                    else
                        found.Add((declaring, EdgeKind.StaticAccess, name));
                    break;
                }

                case MethodInfo typeOf when typeOf.DeclaringType == typeof(Type) && typeOf.Name == nameof(Type.GetTypeFromHandle):
                    return found; // typeof(X): X stays the last token for the call that follows

                case MethodBase called when opCode == OpCodes.Call || opCode == OpCodes.Callvirt || opCode == OpCodes.Ldftn:
                {
                    if (TryGetLookup(called, lastToken, out Type looked))
                    {
                        found.Add((looked, EdgeKind.ComponentLookup, $"{called.Name}<{Pretty(looked)}>"));
                    }
                    else if (called.IsStatic && called is MethodInfo staticMethod)
                    {
                        Type declaring = called.DeclaringType;
                        bool getter = staticMethod.IsSpecialName && called.Name.StartsWith("get_", StringComparison.Ordinal);
                        bool accessor = staticMethod.IsSpecialName && (getter || called.Name.StartsWith("set_", StringComparison.Ordinal)
                                                                                 || called.Name.StartsWith("add_", StringComparison.Ordinal)
                                                                                 || called.Name.StartsWith("remove_", StringComparison.Ordinal));
                        string memberName = accessor ? called.Name.Substring(called.Name.IndexOf('_') + 1) : called.Name + "()";
                        string name = $"{Pretty(declaring)}.{memberName}";
                        bool looksLikeGetter = getter || (called.Name.StartsWith("Get", StringComparison.Ordinal) && staticMethod.GetParameters().Length == 0);
                        if (looksLikeGetter && IsSingleton(declaring, staticMethod.ReturnType))
                            found.Add((staticMethod.ReturnType, EdgeKind.SingletonAccess, name));
                        else
                            found.Add((declaring, EdgeKind.StaticAccess, name));
                    }
                    break;
                }
            }
            lastToken = null;
            return found;
        }

        /// <summary>
        /// A static member of <paramref name="declaring"/> returning <paramref name="returned"/> gives access to a
        /// singleton when it returns the class itself (or a subclass), or the class argument of a generic singleton
        /// base (<c>Singleton&lt;GameManager&gt;.Instance</c>).
        /// </summary>
        public static bool IsSingleton(Type declaring, Type returned)
        {
            if (declaring == null || returned == null || returned == typeof(void) || returned.IsPrimitive || returned == typeof(string))
                return false;
            if (declaring.IsAssignableFrom(returned))
                return true;
            return declaring.IsGenericType && declaring.GetGenericArguments().Contains(returned);
        }

        /// <summary>
        /// Whether a type has a static field that can change: not const, and not readonly unless it is a collection.
        /// Without one, its static members are plain functions (extension methods, helpers).
        /// </summary>
        public static bool KeepsStaticState(Type type) => !type.IsEnum
            && type.GetFields(AllDeclared).Any(f => f.IsStatic && !f.IsLiteral && (!f.IsInitOnly || IsCollection(f.FieldType)));

        private static bool IsCollection(Type type) => typeof(System.Collections.ICollection).IsAssignableFrom(type)
            || type.GetInterfaces().Append(type).Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ICollection<>));

        /// <summary>GetComponent&lt;T&gt;(), GetComponent(typeof(T)), AddComponent, FindObjectOfType… of UnityEngine.</summary>
        private static bool TryGetLookup(MethodBase called, Type lastToken, out Type looked)
        {
            looked = null;
            if (!LookupMethods.Contains(called.Name) || called.DeclaringType?.Namespace != "UnityEngine")
                return false;
            if (called.IsGenericMethod)
                looked = called.GetGenericArguments()[0];
            else if (lastToken != null && called.GetParameters().Any(p => p.ParameterType == typeof(Type)))
                looked = lastToken;
            return looked != null && !looked.IsGenericParameter;
        }

        private static MemberInfo Resolve(Module module, int token, Type[] typeArguments, Type[] methodArguments)
        {
            try
            {
                return module.ResolveMember(token, typeArguments, methodArguments);
            }
            catch (Exception)
            {
                return null; // missing reference, unsupported token: skipped
            }
        }

        /// <summary>
        /// C#-like name of a type: "Singleton&lt;Audio&gt;". A class nested in a generic class is generic too, but its
        /// name has no "`n" suffix (List&lt;int&gt;.Enumerator).
        /// </summary>
        internal static string Pretty(Type type)
        {
            if (type == null)
                return "?";
            if (!type.IsGenericType)
                return type.Name;
            int tick = type.Name.IndexOf('`');
            string name = tick >= 0 ? type.Name.Substring(0, tick) : type.Name;
            return $"{name}<{string.Join(", ", type.GetGenericArguments().Select(Pretty))}>";
        }

        // ---------- IL decoding ----------

        private static bool TryReadOpCode(byte[] il, ref int position, out OpCode opCode)
        {
            EnsureOpCodes();
            short value = il[position++];
            if (value == 0xFE)
            {
                if (position >= il.Length)
                {
                    opCode = default;
                    return false;
                }
                value = (short)(0xFE00 | il[position++]);
            }
            return _opCodes.TryGetValue(value, out opCode);
        }

        private static int GetOperandSize(OperandType type, byte[] il, int position)
        {
            switch (type)
            {
                case OperandType.InlineNone:
                    return 0;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar:
                    return 1;
                case OperandType.InlineVar:
                    return 2;
                case OperandType.InlineI8:
                case OperandType.InlineR:
                    return 8;
                case OperandType.InlineSwitch:
                    if (position + 4 > il.Length)
                        return -1;
                    return 4 + 4 * BitConverter.ToInt32(il, position);
                default:
                    return 4; // branch targets, tokens, 32-bit values
            }
        }

        private static void EnsureOpCodes()
        {
            if (_opCodes != null)
                return;
            Dictionary<short, OpCode> opCodes = new Dictionary<short, OpCode>();
            foreach (FieldInfo field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (field.GetValue(null) is OpCode opCode)
                    opCodes[opCode.Value] = opCode;
            }
            _opCodes = opCodes;
        }
    }
}
