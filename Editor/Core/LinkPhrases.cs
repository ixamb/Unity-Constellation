namespace Constellation.Editor.Core
{
    /// <summary>A kind of link in words, so that a list says who uses whom. Pure C#.</summary>
    public static class LinkPhrases
    {
        /// <summary>
        /// Words between an element and the one listed under it: "contains an instance of" when the listed one is used
        /// (<see cref="LinkDirection.Dependencies"/>), "is instantiated in" when it is the user.
        /// </summary>
        /// <param name="kind">A single kind.</param>
        /// <param name="implements">The link goes from a class or struct to an interface.</param>
        public static string Get(EdgeKind kind, LinkDirection direction, bool implements = false)
        {
            bool uses = direction == LinkDirection.Dependencies;
            switch (kind)
            {
                case EdgeKind.References: return uses ? "references" : "is referenced by";
                case EdgeKind.UsesScript: return uses ? "uses the script" : "is a script on";
                case EdgeKind.PrefabInstance: return uses ? "contains an instance of" : "is instantiated in";
                case EdgeKind.PrefabVariant: return uses ? "is a variant of" : "has the variant";
                case EdgeKind.Inherits when implements: return uses ? "implements" : "is implemented by";
                case EdgeKind.Inherits: return uses ? "inherits from" : "is inherited by";
                case EdgeKind.FieldType: return uses ? "has a field of type" : "is a field type in";
                case EdgeKind.RequiresComponent: return uses ? "requires the component" : "is required by";
                case EdgeKind.EditorFor: return uses ? "is the editor of" : "has the editor";
                case EdgeKind.SoftReference: return uses ? "loads by name" : "is loaded by name in";
                case EdgeKind.SingletonAccess: return uses ? "uses the singleton" : "is a singleton used by";
                case EdgeKind.StaticAccess: return uses ? "uses static members of" : "has static members used by";
                case EdgeKind.ComponentLookup: return uses ? "looks up" : "is looked up by";
                case EdgeKind.DeclaredIn: return uses ? "is declared in" : "declares";
                case EdgeKind.TypeUse: return uses ? "uses the type" : "is a type used by";
                default: return uses ? "uses" : "is used by";
            }
        }
    }
}
