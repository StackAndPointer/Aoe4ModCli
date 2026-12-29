using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Aoe4ModCli
{
    internal sealed partial class TuningSession
    {
        private static object Variant(object instance, string name)
        {
            bool isDefault = name == "default";
            object variant = isDefault ? Call(instance, "GetDefaultVariant") : Call(instance, "GetVariant", name);
            if (variant == null || (isDefault ? !Get<bool>(variant, "IsDefaultVariant") : Get<string>(variant, "VariantGroup") != name))
                throw new ArgumentException("Variant not found: " + name);
            return variant;
        }

        private static IEnumerable<(string path, object node)> Nodes(object node, string prefix = "")
        {
            var children = Items(node, "Variables").Select(child => (name: Get<string>(child, "Name"), child)).ToArray();
            var counts = children.GroupBy(c => c.name, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
            var indices = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var entry in children)
            {
                indices.TryGetValue(entry.name, out int index);
                indices[entry.name] = index + 1;
                var path = prefix + entry.name + (counts[entry.name] > 1 || node.GetType().Name == "InstanceList" ? "[" + index + "]" : "");
                yield return (path, entry.child);
                foreach (var descendant in Nodes(entry.child, path + "\\")) yield return descendant;
            }
        }

        private static Type EditType(object child)
        {
            switch (child.GetType().Name)
            {
                case "InstanceFloat": return typeof(float);
                case "InstanceInt": return typeof(int);
                case "InstanceBool": return typeof(bool);
                case "InstanceString":
                case "InstanceFile":
                case "InstanceStateTreeNode":
                case "InstanceEnum": return typeof(string);
                default: return null;
            }
        }

        private static IEnumerable<(string path, object node, Type type)> Leaves(object node) =>
            Nodes(node).Select(n => (n.path, n.node, type: EditType(n.node))).Where(n => n.type != null);

        private static (object node, Type type) Leaf(object instance, EditPlan change)
        {
            var f = Nodes(Variant(instance, change.Variant)).Select(n =>
                (n.path, n.node, type: EditType(n.node) ?? (n.node.GetType().Name == "InstanceInstanceRef" ? typeof(string) : null)))
                .SingleOrDefault(l => l.type != null && l.path == change.Field);
            if (f.node == null)
                throw new ArgumentException($"Field not found: {change.Instance} / {change.Variant} / {change.Field}. Use fields to discover the exact path.");
            return (f.node, f.type);
        }

        internal object Apply(Pack pack, EditPlan[] plan, bool dryRun, List<Action> verifyAfterSave = null)
        {
            CheckWritable(pack, verifyAfterSave == null);
            var pending = plan.Select(change =>
            {
                object instance = Instance(change.Instance, pack);
                var canonical = Get<string>(instance, "Name");
                if (!string.Equals(change.Instance, canonical, StringComparison.Ordinal))
                    throw new ArgumentException("Use the exact instance name: " + canonical);
                var leaf = Leaf(instance, change);
                bool reference = leaf.node.GetType().Name == "InstanceInstanceRef";
                var before = EditValue(leaf.node);
                bool enumField = leaf.node.GetType().Name == "InstanceEnum";
                var expected = reference ? ReferenceName(change.Expected) :
                    enumField && change.Expected == null ? null : EditPlan.ConvertValue(change.Expected, leaf.type);
                var next = reference ? ReferenceName(change.Value) : EditPlan.ConvertValue(change.Value, leaf.type);
                var nextValue = reference && next != null ? ExactInstance((string)next, pack) : next;
                if (!Equals(expected, before))
                    throw new InvalidOperationException($"Old value mismatch: {canonical} / {change.Variant} / {change.Field}: expected {expected}, found {before}.");
                var parent = Get<object>(leaf.node, "Parent");
                if (enumField && !Equals(before, next) &&
                    !EnumChoices(leaf.node).Contains((string)next, StringComparer.Ordinal))
                    throw new ArgumentException("Unknown enum choice: " + next);
                if (!Equals(before, next) && !(bool)Call(parent, "CanSetValue", leaf.node, nextValue))
                    throw new ArgumentException("Change is not permitted by the template: " + change.Field);
                return new { change, instance, before, next, reference };
            }).ToArray();
            var modifications = pending.Where(p => !Equals(p.before, p.next)).ToArray();
            if (!dryRun && modifications.Length != 0)
            {
                foreach (var p in modifications)
                {
                    var target = Call(pack.Overlay, "GetInstanceByName", p.change.Instance) ??
                        Clone(pack, p.instance, p.change.Instance);
                    var leaf = Leaf(target, p.change);
                    var overlay = Get<object>(leaf.node, "Overlay");
                    if (!ReferenceEquals(overlay, pack.Overlay) || Get<bool>(leaf.node, "ReadOnly") ||
                        !Equals(EditValue(leaf.node), p.before))
                        throw new InvalidOperationException($"Writable clone does not match the validated field: {p.change.Instance} / {p.change.Variant} / {p.change.Field}");
                    var value = p.reference && p.next != null ? ExactInstance((string)p.next, pack) : p.next;
                    // Enabling an inherited leaf's local override initializes it from the parent.
                    EnableLeafOverride(leaf.node, p.change.Field);
                    // The official setters apply immediately and return the action for undo history.
                    Call(leaf.node, "TrySetValue", value);
                    if (!Equals(EditValue(leaf.node), p.next))
                        throw new InvalidOperationException($"Attribute API did not set the effective value: {p.change.Instance} / {p.change.Variant} / {p.change.Field}");
                }
                void verify()
                {
                    foreach (var p in modifications)
                    {
                        var target = Call(pack.Overlay, "GetInstanceByName", p.change.Instance) ??
                            throw new InvalidDataException("Override missing after reload: " + p.change.Instance);
                        if (!Equals(EditValue(Leaf(target, p.change).node), p.next))
                            throw new InvalidDataException($"Value did not persist: {p.change.Instance} / {p.change.Variant} / {p.change.Field}");
                    }
                }
                if (verifyAfterSave == null) { SaveAndReopen(pack); verify(); }
                else verifyAfterSave.Add(verify);
            }
            return pending.Select(p => new { instance = p.change.Instance, variant = p.change.Variant, field = p.change.Field,
                before = p.before, after = p.next, changed = !Equals(p.before, p.next) }).ToArray();
        }

        private void EnableLeafOverride(object node, string field)
        {
            if (AttributeType("InstanceVar").GetProperty("InheritingInstanceVar").GetValue(node) == null ||
                (bool)Call(node, "IsSelfOverrideParent")) return;
            Call(node, "SetOverrideParent", true);
            if (!(bool)Call(node, "IsSelfOverrideParent"))
                throw new InvalidOperationException("Could not enable the inherited field override: " + field);
        }

        private static object EditValue(object node)
        {
            if (node.GetType().Name == "InstanceInstanceRef") return ReferenceTarget(node);
            var value = Call(node, "GetValue");
            // A new enum list entry can be empty, even though its final value must be an enum choice.
            return node.GetType().Name == "InstanceEnum" &&
                value?.GetType().FullName == "Essence.Editor.Attributes.NullValue" ? null : value;
        }

        private static string ReferenceTarget(object node)
        {
            // GetValue returns the editor's NullValue sentinel for an empty reference.
            string name = Get<string>(node, "ValueAsString");
            return string.IsNullOrEmpty(name) ? null : name;
        }

        private static string ReferenceName(object value) => value == null ? null :
            value is string name && !string.IsNullOrWhiteSpace(name) && name.IndexOf('\0') < 0 ? name.Replace('/', '\\') :
            throw new ArgumentException("Expected an exact instance name or null for a reference field.");
    }
}
