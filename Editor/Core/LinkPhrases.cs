using static Constellation.Editor.Core.Localization;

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
                case EdgeKind.References: return uses ? Tr("phrase.reference.uses") : Tr("phrase.reference.used_by");
                case EdgeKind.UsesScript: return uses ? Tr("phrase.script.uses") : Tr("phrase.script.used_by");
                case EdgeKind.PrefabInstance: return uses ? Tr("phrase.prefab_instance.uses") : Tr("phrase.prefab_instance.used_by");
                case EdgeKind.PrefabVariant: return uses ? Tr("phrase.prefab_variant.uses") : Tr("phrase.prefab_variant.used_by");
                case EdgeKind.Inherits when implements: return uses ? Tr("phrase.implements.uses") : Tr("phrase.implements.used_by");
                case EdgeKind.Inherits: return uses ? Tr("phrase.inherits.uses") : Tr("phrase.inherits.used_by");
                case EdgeKind.FieldType: return uses ? Tr("phrase.field_type.uses") : Tr("phrase.field_type.used_by");
                case EdgeKind.RequiresComponent: return uses ? Tr("phrase.requires.uses") : Tr("phrase.requires.used_by");
                case EdgeKind.EditorFor: return uses ? Tr("phrase.editor.uses") : Tr("phrase.editor.used_by");
                case EdgeKind.SoftReference: return uses ? Tr("phrase.soft_reference.uses") : Tr("phrase.soft_reference.used_by");
                case EdgeKind.SingletonAccess: return uses ? Tr("phrase.singleton.uses") : Tr("phrase.singleton.used_by");
                case EdgeKind.StaticAccess: return uses ? Tr("phrase.static_access.uses") : Tr("phrase.static_access.used_by");
                case EdgeKind.ComponentLookup: return uses ? Tr("phrase.component_lookup.uses") : Tr("phrase.component_lookup.used_by");
                case EdgeKind.DeclaredIn: return uses ? Tr("phrase.declared_in.uses") : Tr("phrase.declared_in.used_by");
                case EdgeKind.TypeUse: return uses ? Tr("phrase.type_use.uses") : Tr("phrase.type_use.used_by");
                default: return uses ? Tr("phrase.other.uses") : Tr("phrase.other.used_by");
            }
        }
    }
}
