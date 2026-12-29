using System;
using System.IO;
using System.Linq;

namespace Aoe4ModCli
{
    internal sealed partial class TuningSession
    {
        internal object EditInstance(Pack pack, string operation, string name, string argument, string description)
        {
            CheckWritable(pack, true);
            name = AttributePath.CanonicalInstance(name);
            if (argument != null) argument = AttributePath.CanonicalInstance(argument);
            string result = name;
            bool present = true;
            switch (operation)
            {
                case "instance-new":
                    RequireFreeName(pack, name);
                    string category = name.Split('\\')[0];
                    var template = Call(Root(), "GetTemplateByName", category) ??
                        throw new ArgumentException("Unknown template: " + category);
                    var created = Call(pack.Overlay, "CreateInstance", template, name.Substring(category.Length + 1), description);
                    created.GetType().GetProperty("Dirty").SetValue(created, true);
                    break;
                case "instance-copy":
                    RequireFreeName(pack, argument);
                    Clone(pack, ExactInstance(name, pack), argument, true, description);
                    result = argument;
                    break;
                case "instance-rename":
                    if (Call(Root(), "GetInstanceByName", name) != null)
                        throw new ArgumentException("Renaming a stock override would change its identity.");
                    RequireFreeName(pack, argument);
                    var item = WritableOwned(pack, name);
                    item.GetType().GetProperty("Name").SetValue(item, argument);
                    result = argument;
                    break;
                case "instance-remove":
                    Call(manager, "RemoveInstance", WritableOwned(pack, name));
                    present = false;
                    break;
                default: throw new ArgumentException("Unknown instance operation.");
            }
            VerifyPresence(pack, result, present);
            SaveAndReopen(pack);
            VerifyPresence(pack, result, present);
            if (operation == "instance-rename") VerifyPresence(pack, name, false);
            return new { operation, instance = result, present };
        }

        internal object EditVariant(Pack pack, string operation, string name, string variant, string source)
        {
            CheckWritable(pack, true);
            name = name.Replace('/', '\\');
            if (variant == "default" || !Items(Root(), "VariantGroups").Cast<string>().Contains(variant, StringComparer.Ordinal))
                throw new ArgumentException("Choose a non-default variant group from the installed schema.");
            var item = EditableInstance(pack, name);
            bool present = operation != "variant-remove";
            if (Variants(item).Any(v => VariantName(v) == variant) == present)
                throw new ArgumentException(present ? "Variant already exists." : "Variant does not exist.");
            object action;
            if (operation == "variant-add") action = Call(item, "AddVariant", variant);
            else if (operation == "variant-remove") action = Call(item, "RemoveVariant", variant);
            else
            {
                Variant(item, source);
                action = Call(item, "CloneVariant", source, variant);
            }
            ExecuteAction(action);
            SaveAndReopen(pack);
            if (Variants(WritableOwned(pack, name)).Any(v => VariantName(v) == variant) != present)
                throw new InvalidDataException("Variant change did not persist.");
            return new { operation, instance = name, variant, present };
        }

        internal object EditList(Pack pack, string operation, string name, string variant, string path,
            int index, int to, int expectedCount, bool deferSave = false, string reference = null, object donor = null)
        {
            CheckWritable(pack, !deferSave);
            name = name.Replace('/', '\\');
            path = path.Replace('/', '\\');
            object find(object item) => ListNode(item, variant, path);
            if ((int)Call(find(ExactInstance(name, pack)), "GetVariableCount") != expectedCount)
                throw new ArgumentException($"List length no longer matches expected count {expectedCount}: {name} / {variant} / {path}");
            var list = find(EditableInstance(pack, name));
            if (Get<bool>(list, "ReadOnly")) throw new ArgumentException("List is read-only: " + path);
            var rows = Items(list, "Variables").ToArray();
            bool insert = operation == "list-insert" || operation == "list-copy";
            if (insert ? to > rows.Length : index >= rows.Length)
                throw new ArgumentException("List index is out of range.");
            object action;
            if (insert)
            {
                object member;
                if (donor != null)
                    member = Call(donor, "Clone", NewCloneSettings(true));
                else if (operation == "list-copy")
                {
                    if (index >= rows.Length) throw new ArgumentException("List source index is out of range.");
                    member = Call(rows[index], "Clone", NewCloneSettings(true));
                }
                else
                {
                    var element = Items(ListMemberTemplate(list), "Variables").ToArray();
                    if (element.Length != 1) throw new ArgumentException("This list has no single default element type.");
                    member = Call(element[0], "CreateInstance");
                }
                if (reference != null)
                {
                    if (member.GetType().Name != "InstanceInstanceRef")
                        throw new ArgumentException("An initial reference is only valid on a reference list.");
                    Call(member, "TrySetValue", ExactInstance(reference, pack));
                    if (ReferenceTarget(member) != reference)
                        throw new ArgumentException("The editor rejected the initial reference: " + reference);
                }
                var schema = ListMemberTemplate(member);
                var value = member.GetType().GetMethod("GetValue", Type.EmptyTypes)?.Invoke(member, null);
                if (!(bool)Call(list, "CanAddValue", schema, value))
                    throw new ArgumentException($"The attribute template does not allow adding this element: {name} / {variant} / {path}");
                action = Call(list, "InsertVariable", to, member);
            }
            else if (operation == "list-remove") action = Call(list, "RemoveVariable", rows[index]);
            else
            {
                if (to >= rows.Length || to == index) throw new ArgumentException("Choose a different valid destination index.");
                action = Call(list, "SetVariableIndex", index, to);
            }
            // List insert and remove apply immediately. Moving is applied by its action.
            if (operation == "list-move") ExecuteAction(action);
            else if (action == null)
                throw new ArgumentException($"The official attribute API rejected the list change: {name} / {variant} / {path}");
            int count = rows.Length + (insert ? 1 : operation == "list-remove" ? -1 : 0);
            if ((int)Call(list, "GetVariableCount") != count)
                throw new InvalidDataException("List action did not produce the expected length.");
            if (!deferSave)
            {
                var verify = CaptureListVerification(pack, name, variant, path);
                SaveAndReopen(pack);
                verify();
            }
            return new { operation, instance = name, variant, field = path, count };
        }

        private object ListMemberTemplate(object variable) =>
            AttributeType("InstanceVar").GetProperty("TemplateVar").GetValue(variable);

        private static object ListNode(object item, string variant, string path)
        {
            var target = Nodes(Variant(item, variant)).SingleOrDefault(n => n.path == path).node;
            if (target == null || target.GetType().Name != "InstanceList")
                throw new ArgumentException("Not a list path: " + path);
            return target;
        }

        internal object Lists(string name, Pack pack, string variant, string match)
        {
            var item = Instance(name.Replace('/', '\\'), pack);
            return new { instance = Get<string>(item, "Name"), variant,
                lists = Nodes(Variant(item, variant)).Where(n => n.node.GetType().Name == "InstanceList" && Matches(n.path, match))
                    .Select(n => new { field = n.path, count = Call(n.node, "GetVariableCount"),
                        entries = Items(n.node, "Variables").Select((row, index) =>
                            new { index, name = Get<string>(row, "Name"), kind = row.GetType().Name }).ToArray() }).ToArray() };
        }

        private static (string path, string kind, object value)[] ListSnapshot(object list)
        {
            var nodes = Nodes(list).ToArray();
            var fields = nodes.Select(n => (n.path, kind: n.node.GetType().Name,
                value: EditType(n.node) != null || n.node.GetType().Name == "InstanceInstanceRef" ? EditValue(n.node) : null));
            // Group field order can change during serialization. List row order cannot.
            var order = nodes.Where(n => n.node.GetType().Name == "InstanceList")
                .Select(n => (n.path, kind: "row-order", value: (object)RowOrder(n.node)))
                .Concat(new[] { (path: "", kind: "row-order", value: (object)RowOrder(list)) });
            return fields.Concat(order)
                .OrderBy(n => n.path, StringComparer.Ordinal).ThenBy(n => n.kind, StringComparer.Ordinal).ToArray();
        }

        private static string RowOrder(object list) =>
            string.Join("\n", Items(list, "Variables").Select(row => Get<string>(row, "Name")));

        private static Action CaptureListVerification(Pack pack, string instance, string variant, string field)
        {
            object find() => ListNode(WritableOwned(pack, instance), variant, field);
            var snapshot = ListSnapshot(find());
            return () =>
            {
                var reopened = ListSnapshot(find());
                if (snapshot.SequenceEqual(reopened)) return;
                var before = snapshot.Except(reopened).Select(n => n.path + " (" + n.kind + ")").FirstOrDefault();
                var after = reopened.Except(snapshot).Select(n => n.path + " (" + n.kind + ")").FirstOrDefault();
                throw new InvalidDataException($"List contents or ordering changed after reload: {instance} / {variant} / {field}; " +
                    $"before: {before ?? "<none>"}; after: {after ?? "<none>"}");
            };
        }

        private void ExecuteAction(object action)
        {
            if (action == null) throw new ArgumentException("The official attribute API rejected the operation.");
            Redo(action);
        }

        private object EditableInstance(Pack pack, string name) =>
            Call(pack.Overlay, "GetInstanceByName", name) ?? Clone(pack, ExactInstance(name, pack), name);

        private static object WritableOwned(Pack pack, string name)
        {
            var item = Call(pack.Overlay, "GetInstanceByName", name);
            if (item == null || Get<string>(item, "Name") != name || Get<bool>(item, "ReadOnly"))
                throw new ArgumentException("Expected an exact writable instance: " + name);
            return item;
        }

        private void RequireFreeName(Pack pack, string name)
        {
            if (Call(Root(), "GetInstanceByName", name) != null || Call(pack.Overlay, "GetInstanceByName", name) != null)
                throw new ArgumentException("Instance name already exists: " + name);
        }

        private static void VerifyPresence(Pack pack, string name, bool present)
        {
            var item = Call(pack.Overlay, "GetInstanceByName", name);
            if (present ? item == null || Get<string>(item, "Name") != name : item != null)
                throw new InvalidDataException("Unexpected writable instance state: " + name);
        }

    }
}
