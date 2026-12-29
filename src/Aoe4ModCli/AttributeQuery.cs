using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Aoe4ModCli
{
    internal sealed partial class TuningSession
    {
        internal object List(string query, Pack pack, int offset, int limit)
        {
            var rows = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            void collect(object overlay, string source)
            {
                foreach (object item in Items(overlay, "Instances"))
                {
                    string name = Get<string>(item, "Name");
                    if (name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                        rows[name] = source;
                }
            }
            collect(Root(), "stock");
            if (pack != null) collect(pack.Overlay, "mod");
            var results = rows.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase).Skip(offset).Take(limit)
                .Select(pair => new { instance = pair.Key, source = pair.Value }).ToArray();
            bool more = (long)offset + results.Length < rows.Count;
            return new { total = rows.Count, offset, next_offset = more ? (int?)(offset + results.Length) : null, has_more = more, instances = results };
        }

        internal object Fields(string instance, Pack pack, string variantName, string match)
        {
            instance = instance.Replace('/', '\\');
            var source = Instance(instance, pack);
            var variant = Variant(source, variantName);
            var fields = Leaves(variant).Where(f => match == null || f.path.IndexOf(match, StringComparison.OrdinalIgnoreCase) >= 0)
                .Select(f => new { field = f.path, type = f.type.Name, value = EditValue(f.node),
                    kind = f.node.GetType().Name, choices = EnumChoices(f.node), read_only = Get<bool>(f.node, "ReadOnly") }).ToArray();
            return new { instance, variant = variantName, source = ReferenceEquals(Get<object>(source, "Overlay"), root) ? "stock" : "mod", fields };
        }

        private static IEnumerable<object> Variants(object instance) =>
            Items(instance, "Variables").Where(v => v.GetType().Name == "Variant");

        private static string VariantName(object variant) =>
            Get<bool>(variant, "IsDefaultVariant") ? "default" : Get<string>(variant, "VariantGroup");

        private static int? PbgId(object variant) =>
            Items(variant, "Variables").FirstOrDefault(v =>
                v.GetType().Name == "InstanceUniqueID" && Get<string>(v, "Name") == "pbgid") is object id
                ? (int?)Get<int>(id, "Value") : null;

        private static string[] EnumChoices(object node)
        {
            if (node.GetType().Name != "InstanceEnum" && node.GetType().Name != "TemplateEnum") return null;
            var values = Get<object>(node, "Enum");
            return values == null ? Array.Empty<string>() : Enumerable.Range(0, (int)Call(values, "GetEntryCount"))
                .Select(i => (string)Call(values, "GetEntry", i)).ToArray();
        }

        internal object Describe(string name, Pack pack)
        {
            var item = Instance(name.Replace('/', '\\'), pack);
            return new
            {
                instance = Get<string>(item, "Name"),
                template = Get<string>(Get<object>(item, "Template"), "Name"),
                description = Get<string>(item, "Description"),
                pbg_id = PbgId(Variant(item, "default")),
                source = ReferenceEquals(Get<object>(item, "Overlay"), Root()) ? "stock" : "mod",
                available_variant_groups = Items(Root(), "VariantGroups").Cast<string>().ToArray(),
                variants = Variants(item).Select(VariantName).OrderBy(v => v, StringComparer.Ordinal).ToArray()
            };
        }

        internal object References(string name, Pack pack, string variantName, string match)
        {
            var item = Instance(name.Replace('/', '\\'), pack);
            var variant = Variant(item, variantName);
            return new
            {
                instance = Get<string>(item, "Name"), variant = variantName,
                references = Nodes(variant).Where(n => n.node.GetType().Name == "InstanceInstanceRef" && Matches(n.path, match))
                    .Select(n => new
                    {
                        field = n.path, target = ReferenceTarget(n.node), stored_name = Get<string>(n.node, "ValueAsString"),
                        inheritance = Get<bool>(n.node, "IsInheritanceVariable"), overridden = Get<bool>(n.node, "OverrideParent")
                    }).ToArray()
            };
        }

        private static bool Matches(string path, string match) =>
            match == null || path.IndexOf(match, StringComparison.OrdinalIgnoreCase) >= 0;

        internal object Templates(string match) => new
        {
            templates = Items(Root(), "Templates").Select(t => Get<string>(t, "Name"))
                .Where(n => Matches(n, match)).OrderBy(n => n, StringComparer.Ordinal).ToArray()
        };

        internal object Schema(string name, string match)
        {
            var template = Call(Root(), "GetTemplateByName", name);
            if (template == null || Get<string>(template, "Name") != name)
                throw new ArgumentException("Use an exact template name from templates: " + name);
            var fields = Nodes(template).Where(n => Matches(n.path, match)).Select(n =>
            {
                var kind = n.node.GetType().Name;
                var def = n.node.GetType().GetProperty("Default")?.GetValue(n.node);
                if (!(def is string || def is bool || def is int || def is float)) def = null;
                return new
                {
                    field = n.path, kind, default_value = def, choices = EnumChoices(n.node),
                    target_templates = kind == "TemplateInstanceRef"
                        ? Items(n.node, "Templates").Select(t => Get<string>(t, "Name")).ToArray() : null
                };
            }).ToArray();
            return new { template = name, schema_paths = true, fields };
        }

        // Project overrides shadow the corresponding stock instance during a search.
        private IEnumerable<object> EffectiveInstances(Pack pack, string scope)
        {
            var instances = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            void collect(object overlay)
            {
                foreach (var item in Items(overlay, "Instances"))
                {
                    var name = Get<string>(item, "Name");
                    if (scope == "*" || Matches(name, scope)) instances[name] = item;
                }
            }
            if (Items(Root(), "FailedLoadingFiles").Any() || pack != null && Items(pack.Overlay, "FailedLoadingFiles").Any())
                throw new InvalidDataException("Cannot search a partially loaded attribute layer.");
            collect(Root());
            if (pack != null) collect(pack.Overlay);
            return instances.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(p => p.Value);
        }

        private sealed class SearchHit
        {
            public string instance { get; set; }
            public string source { get; set; }
            public string variant { get; set; }
            public string field { get; set; }
            public string kind { get; set; }
            public object value { get; set; }
        }

        internal object Search(Command cmd, Pack pack)
        {
            bool reverse = cmd.Name == "referrers";
            bool numeric = cmd.Min.HasValue || cmd.Max.HasValue;
            string target = reverse ? Get<string>(ExactInstance(cmd.Args[0].Replace('/', '\\'), pack), "Name") : null;
            string scope = (reverse ? cmd.Scope : cmd.Args[0])?.Replace('/', '\\');
            if (cmd.Variant != "*" && cmd.Variant != "default" &&
                !Items(Root(), "VariantGroups").Cast<string>().Contains(cmd.Variant, StringComparer.Ordinal))
                throw new ArgumentException("Unknown variant group: " + cmd.Variant);

            IEnumerable<SearchHit> scan()
            {
                foreach (var item in EffectiveInstances(pack, scope))
                foreach (var variant in Variants(item).OrderBy(VariantName, StringComparer.Ordinal))
                {
                    string variantName = VariantName(variant);
                    if (cmd.Variant != "*" && cmd.Variant != variantName) continue;
                    foreach (var entry in Nodes(variant))
                    {
                        if (!Matches(entry.path, cmd.Match)) continue;
                        string kind = entry.node.GetType().Name;
                        bool reference = kind == "InstanceInstanceRef";
                        Type type = EditType(entry.node);
                        if (reverse && !reference || numeric && type != typeof(float) && type != typeof(int) ||
                            !reverse && !numeric && type == null && !reference) continue;
                        object value = EditValue(entry.node);
                        bool match;
                        if (reverse) match = string.Equals(value as string, target, StringComparison.Ordinal);
                        else if (numeric)
                        {
                            // Compare floats in their round-trip decimal representation.
                            double number = value is float f ? double.Parse(f.ToString("R", CultureInfo.InvariantCulture),
                                CultureInfo.InvariantCulture) : Convert.ToDouble(value, CultureInfo.InvariantCulture);
                            match = !double.IsNaN(number) && !double.IsInfinity(number) &&
                                number >= (cmd.Min ?? double.NegativeInfinity) && number <= (cmd.Max ?? double.PositiveInfinity);
                        }
                        else match = value != null && Matches(Convert.ToString(value, CultureInfo.InvariantCulture), cmd.Value);
                        if (match)
                            yield return new SearchHit { instance = Get<string>(item, "Name"),
                                source = ReferenceEquals(Get<object>(item, "Overlay"), root) ? "stock" : "mod",
                                variant = variantName, field = entry.path, kind = kind, value = value };
                    }
                }
            }

            Program.Stage(reverse ? "scan reverse attribute references" : "search attribute values");
            var page = scan().Skip(cmd.Offset).Take(cmd.Limit + 1).ToArray();
            bool more = page.Length > cmd.Limit;
            return new { target, offset = cmd.Offset, returned = Math.Min(page.Length, cmd.Limit),
                next_offset = more ? (int?)(cmd.Offset + cmd.Limit) : null, has_more = more,
                matches = page.Take(cmd.Limit).ToArray() };
        }

        private static Dictionary<string, object> ComparableFields(object variant) =>
            Nodes(variant).Where(n => EditType(n.node) != null || n.node.GetType().Name == "InstanceInstanceRef")
                .ToDictionary(n => n.path, n => n.node.GetType().Name == "InstanceInstanceRef"
                    ? Get<string>(n.node, "ValueAsString") : Call(n.node, "GetValue"), StringComparer.Ordinal);

        internal object Diff(string name, Pack pack, string variantName, string match)
        {
            var item = Instance(name.Replace('/', '\\'), pack);
            name = Get<string>(item, "Name");
            var stock = Call(Root(), "GetInstanceByName", name);
            var stockVariant = stock == null ? null : Variants(stock).FirstOrDefault(v => VariantName(v) == variantName);
            var before = stockVariant == null ? new Dictionary<string, object>(StringComparer.Ordinal) : ComparableFields(stockVariant);
            var after = ComparableFields(Variant(item, variantName));
            var changes = before.Keys.Union(after.Keys, StringComparer.Ordinal).Where(p => Matches(p, match))
                .OrderBy(p => p, StringComparer.Ordinal).Select(p =>
                {
                    bool had = before.TryGetValue(p, out object oldValue);
                    bool has = after.TryGetValue(p, out object newValue);
                    return new { field = p, kind = !had ? "added" : !has ? "removed" : "modified",
                        before = oldValue, after = newValue, changed = had != has || !Equals(oldValue, newValue) };
                }).Where(c => c.changed).ToArray();
            return new { instance = name, variant = variantName, stock_variant_exists = stockVariant != null, changes };
        }
    }
}
