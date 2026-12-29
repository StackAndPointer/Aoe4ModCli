using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Aoe4ModCli
{
    internal sealed partial class TuningSession
    {
        internal object Compose(Pack pack, CompositionPlan plan)
        {
            CheckWritable(pack, true);
            var checks = new List<Action>();
            foreach (var copy in plan.Copies)
            {
                RequireFreeName(pack, copy.instance);
                var source = ExactInstance(copy.source, pack);
                if (Get<string>(Get<object>(source, "Template"), "Name") != copy.instance.Split('\\')[0])
                    throw new ArgumentException("The copied instance must keep its template: " + copy.instance);
                Clone(pack, source, copy.instance, true, copy.description);
            }
            foreach (var row in plan.Lists)
            {
                var donor = row.Donor == null ? null :
                    Items(ListNode(ExactInstance(row.Donor, pack), row.Variant, row.DonorField), "Variables")
                    .ElementAtOrDefault(row.DonorIndex) ?? throw new ArgumentException("Donor list index is out of range.");
                EditList(pack, row.Operation, row.Instance, row.Variant, row.Field, row.Index, row.ExpectedCount,
                    row.ExpectedCount, deferSave: true, reference: row.Reference, donor: donor);
            }
            var applied = Apply(pack, plan.Changes, false, checks);
            foreach (var item in plan.Texts)
                checks.Add(SetLocalizedText(pack, item.instance, item.variant, item.field, item.text));
            // Capture each list after field and text edits, not immediately after changing its rows.
            foreach (var key in plan.Lists.Select(r => (r.Instance, r.Variant, r.Field)).Distinct())
                checks.Add(CaptureListVerification(pack, key.Instance, key.Variant, key.Field));
            SaveAndReopen(pack);
            foreach (var copy in plan.Copies) VerifyPresence(pack, copy.instance, true);
            foreach (var check in checks) check();
            return new { copies = plan.Copies.Select(c => c.instance).ToArray(), list_edits = plan.Lists.Length, changes = applied, texts = plan.Texts.Length };
        }

        private Action SetLocalizedText(Pack pack, string instance, string variant, string field, string text)
        {
            var node = LocalizedField(EditableInstance(pack, instance), variant, field);
            if (Get<bool>(node, "ReadOnly") || !ReferenceEquals(Get<object>(node, "Overlay"), pack.Overlay))
                throw new InvalidOperationException("Localized field is read-only: " + field);
            EnableLeafOverride(node, field);
            var locdb = OverlayLocDB(pack);
            var oldId = Call(node, "GetValue");
            if (Get<Guid>(oldId, "Guid") == Get<Guid>(locdb, "Id") && (bool)Call(node, "HasMultipleReferences"))
                throw new InvalidOperationException("Refusing to change a shared local text binding: " + field);
            Call(node, "SetLocalizedStringValue", text, instance + " / " + field);
            var id = VerifyLocalized(node, locdb, text, field);
            return () =>
            {
                var reopened = LocalizedField(WritableOwned(pack, instance), variant, field);
                if (!Equals(id, VerifyLocalized(reopened, OverlayLocDB(pack), text, field)))
                    throw new InvalidDataException("Text binding changed after reopening: " + field);
            };
        }

        private object OverlayLocDB(Pack pack) =>
            AttributeType("AttributeOverlay").GetProperty("LocDB", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(pack.Overlay);

        private static object LocalizedField(object instance, string variant, string field)
        {
            var node = Nodes(Variant(instance, variant)).SingleOrDefault(n => n.path == field).node;
            if (node == null || node.GetType().Name != "InstanceLocString")
                throw new ArgumentException("Not a localized field: " + field);
            return node;
        }

        private object VerifyLocalized(object node, object db, string text, string field)
        {
            var id = Call(node, "GetValue");
            var args = new object[] { Get<int>(id, "Key"), null, null };
            if (Get<Guid>(id, "Guid") != Get<Guid>(db, "Id") ||
                !(bool)AttributeType("ILocDBInterface").GetMethod("Get").Invoke(db, args) || !Equals(args[1], text))
                throw new InvalidDataException("Could not verify the local text binding: " + field);
            return id;
        }

        internal object LocalizedFields(string name, Pack pack, string variant, string match)
        {
            var item = ExactInstance(name.Replace('/', '\\'), pack);
            return new
            {
                instance = Get<string>(item, "Name"), variant,
                texts = Nodes(Variant(item, variant)).Where(n => n.node.GetType().Name == "InstanceLocString" && Matches(n.path, match)).Select(n =>
                {
                    var id = Call(n.node, "GetValue");
                    return new { field = n.path, key = Get<int>(id, "Key"), database = Get<Guid>(id, "Guid"),
                        text = Get<string>(n.node, "ValueAsString") };
                }).ToArray()
            };
        }

    }
}
