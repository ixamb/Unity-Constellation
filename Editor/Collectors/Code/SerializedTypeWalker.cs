using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace Constellation.Editor.Collectors.Code
{
    /// <summary>A type used by a serialized field, with the field path that leads to it.</summary>
    public readonly struct FieldTypeReference
    {
        public FieldTypeReference(string path, Type type)
        {
            Path = path;
            Type = type;
        }

        /// <summary>Field path from the owner class ("data", "items[]", "settings.prefab").</summary>
        public string Path { get; }

        public Type Type { get; }

        public override string ToString() => $"{Path} ({Type.Name})";
    }

    /// <summary>
    /// Lists the types a class references through the fields Unity serializes, following nested
    /// [Serializable] classes. Uses reflection only.
    /// </summary>
    public static class SerializedTypeWalker
    {
        private const BindingFlags DeclaredInstanceFields =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        /// <param name="owner">The class to inspect. Only its own fields are read: inherited ones belong to the base class.</param>
        /// <param name="maxDepth">How deep nested serializable classes are followed.</param>
        public static List<FieldTypeReference> GetReferencedTypes(Type owner, int maxDepth = 4)
        {
            List<FieldTypeReference> result = new List<FieldTypeReference>();
            HashSet<Type> visiting = new HashSet<Type> { owner };
            Walk(owner, string.Empty, 0, maxDepth, visiting, result, declaredOnly: true);
            return result;
        }

        private static void Walk(Type type, string prefix, int depth, int maxDepth, HashSet<Type> visiting,
            List<FieldTypeReference> result, bool declaredOnly)
        {
            for (Type current = type; current != null && !IsFrameworkType(current); current = current.BaseType)
            {
                foreach (FieldInfo field in current.GetFields(DeclaredInstanceFields))
                {
                    if (!IsSerialized(field))
                        continue;

                    Type elementType = GetElementType(field.FieldType, out bool isCollection);
                    string path = prefix + field.Name + (isCollection ? "[]" : string.Empty);

                    if (typeof(UnityEngine.Object).IsAssignableFrom(elementType))
                    {
                        result.Add(new FieldTypeReference(path, elementType));
                        continue;
                    }

                    bool isReference = field.IsDefined(typeof(SerializeReference), true);
                    if (!isReference && !IsSerializableUserType(elementType))
                        continue;
                    if (IsFrameworkType(elementType))
                        continue;

                    result.Add(new FieldTypeReference(path, elementType));
                    if (depth < maxDepth && visiting.Add(elementType))
                    {
                        Walk(elementType, path + ".", depth + 1, maxDepth, visiting, result, declaredOnly: false);
                        visiting.Remove(elementType);
                    }
                }

                if (declaredOnly)
                    break;
            }
        }

        private static bool IsSerialized(FieldInfo field)
        {
            if (field.IsStatic || field.IsInitOnly || field.IsLiteral || field.IsNotSerialized)
                return false;
            if (field.Name.Contains("k__BackingField") && !field.IsDefined(typeof(SerializeField), true))
                return false;
            return field.IsPublic
                || field.IsDefined(typeof(SerializeField), true)
                || field.IsDefined(typeof(SerializeReference), true);
        }

        private static Type GetElementType(Type type, out bool isCollection)
        {
            if (type.IsArray)
            {
                isCollection = true;
                return type.GetElementType();
            }
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
            {
                isCollection = true;
                return type.GetGenericArguments()[0];
            }
            isCollection = false;
            return type;
        }

        private static bool IsSerializableUserType(Type type) =>
            !type.IsPrimitive && !type.IsEnum && type != typeof(string)
            && (type.IsClass || type.IsValueType)
            && type.IsDefined(typeof(SerializableAttribute), false);

        /// <summary>BCL and Unity engine types: never mapped to a project script.</summary>
        public static bool IsFrameworkType(Type type)
        {
            if (type == typeof(object))
                return true;
            return IsFrameworkAssembly(type.Assembly.GetName().Name);
        }

        /// <summary>"System" and "System.Core", but not a project assembly named "Systems".</summary>
        public static bool IsFrameworkAssembly(string name)
        {
            int dot = name.IndexOf('.');
            string root = dot < 0 ? name : name.Substring(0, dot);
            return name == "mscorlib" || name == "netstandard" || root == "System" || root == "UnityEngine" || root == "UnityEditor";
        }
    }
}
