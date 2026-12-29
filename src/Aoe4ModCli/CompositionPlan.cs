using System;
using System.Collections.Generic;
using System.Linq;

namespace Aoe4ModCli
{
    internal sealed class CompositionPlan
    {
        internal (string source, string instance, string description)[] Copies { get; }
        internal ListEdit[] Lists { get; }
        internal EditPlan[] Changes { get; }
        internal (string instance, string variant, string field, string text)[] Texts { get; }

        private CompositionPlan(Dictionary<string, object> document)
        {
            if (document.Count == 0 || document.Keys.Except(new[] { "copies", "lists", "changes", "texts" }).Any())
                throw new ArgumentException("Expected a composition with copies, lists, changes and/or texts arrays.");

            Copies = Entries(document, "copies").Select(entry =>
            {
                var item = Item(entry, "source instance", "description");
                return (InstancePath(item, "source"), InstancePath(item, "instance"), OptionalText(item, "description"));
            }).ToArray();
            Lists = Entries(document, "lists").Select(ParseListEdit).ToArray();
            Changes = EditPlan.ParseChanges(Entries(document, "changes"));
            Texts = Entries(document, "texts").Select(entry =>
            {
                var item = Item(entry, "instance field text", "variant");
                return (InstancePath(item, "instance"), Variant(item), Field(item, "field"), Text(item, "text"));
            }).ToArray();
            if (Copies.Length + Lists.Length + Changes.Length + Texts.Length == 0)
                throw new ArgumentException("Composition is empty.");
            if (Texts.Select(t => (t.instance, t.variant, t.field)).Distinct().Count() != Texts.Length)
                throw new ArgumentException("Duplicate localized edit.");
        }

        internal static CompositionPlan Parse(string path) => new CompositionPlan(JsonDocument.ReadObject(path, "Composition"));

        private static ListEdit ParseListEdit(object entry)
        {
            var item = Item(entry, "instance field expect_count", "variant copy_index reference remove_index donor_instance donor_field donor_index");
            int? copy = item.ContainsKey("copy_index") ? Index(item, "copy_index") : (int?)null;
            int? remove = item.ContainsKey("remove_index") ? Index(item, "remove_index") : (int?)null;
            var reference = item.ContainsKey("reference") ? InstancePath(item, "reference") : null;
            var donor = item.ContainsKey("donor_instance") ? InstancePath(item, "donor_instance") : null;
            if (item.ContainsKey("donor_field") != (donor != null) || item.ContainsKey("donor_index") != (donor != null))
                throw new ArgumentException("A donor requires donor_instance, donor_field and donor_index.");
            int choices = (remove.HasValue ? 1 : 0) + (copy.HasValue ? 1 : 0) + (reference != null ? 1 : 0) + (donor != null ? 1 : 0);
            if (choices > 1) throw new ArgumentException("Choose only one list operation.");
            return new ListEdit
            {
                Instance = InstancePath(item, "instance"), Variant = Variant(item), Field = Field(item, "field"),
                ExpectedCount = Index(item, "expect_count"),
                Operation = remove.HasValue ? "list-remove" : copy.HasValue ? "list-copy" : "list-insert",
                Index = remove ?? copy ?? -1,
                Reference = reference, Donor = donor,
                DonorField = donor == null ? null : Field(item, "donor_field"),
                DonorIndex = donor == null ? -1 : Index(item, "donor_index")
            };
        }

        private static object[] Entries(Dictionary<string, object> document, string key) =>
            !document.TryGetValue(key, out var raw) ? Array.Empty<object>() :
                raw is object[] entries && entries.Length <= 1000 ? entries : throw new ArgumentException("Invalid array: " + key);

        private static Dictionary<string, object> Item(object entry, string required, string optional)
        {
            var keys = required.Split(' ');
            if (!(entry is Dictionary<string, object> item) ||
                keys.Any(key => !item.ContainsKey(key)) || item.Keys.Except(keys.Concat(optional.Split(' '))).Any())
                throw new ArgumentException("Invalid composition item; required: " + required + "; optional: " + optional);
            return item;
        }

        private static string Text(Dictionary<string, object> item, string key) =>
            item.TryGetValue(key, out var raw) && raw is string s && !string.IsNullOrWhiteSpace(s) && s.IndexOf('\0') < 0
                ? s : throw new ArgumentException("Invalid composition value: " + key);
        private static string OptionalText(Dictionary<string, object> item, string key) => item.ContainsKey(key) ? Text(item, key) : null;
        private static string InstancePath(Dictionary<string, object> item, string key) => AttributePath.CanonicalInstance(Text(item, key));
        private static string Field(Dictionary<string, object> item, string key) => Text(item, key).Replace('/', '\\');
        private static string Variant(Dictionary<string, object> item) => OptionalText(item, "variant") ?? "default";
        private static int Index(Dictionary<string, object> item, string key) =>
            item[key] is int n && n >= 0 ? n : throw new ArgumentException("Expected a nonnegative integer: " + key);

        internal sealed class ListEdit
        {
            internal string Instance, Variant, Field, Operation, Reference, Donor, DonorField;
            internal int ExpectedCount, Index, DonorIndex;
        }
    }
}
