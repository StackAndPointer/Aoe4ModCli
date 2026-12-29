using System;
using System.Collections.Generic;
using System.Globalization;

namespace Aoe4ModCli
{
    internal sealed class EditPlan
    {
        internal string Instance { get; private set; }
        internal string Variant { get; private set; }
        internal string Field { get; private set; }
        internal object Expected { get; private set; }
        internal object Value { get; private set; }

        internal static EditPlan[] Parse(string path)
        {
            var plan = JsonDocument.ReadObject(path, "Edit plan");
            if (plan.Count != 1 ||
                !plan.TryGetValue("changes", out var raw) || !(raw is object[] entries) || entries.Length < 1 || entries.Length > 1000)
                throw new ArgumentException("Expected {\"changes\":[...]} with 1 to 1000 entries.");
            return ParseChanges(entries);
        }

        internal static EditPlan[] ParseChanges(object[] entries)
        {
            if (entries.Length > 1000) throw new ArgumentException("Too many field edits.");
            var changes = new List<EditPlan>();
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                if (!(entry is Dictionary<string, object> item) || item.Count < 4 || item.Count > 5)
                    throw new ArgumentException("Expected instance, field, expected, value, and optional variant for every change.");
                string get(string key) => item.TryGetValue(key, out var v) && v is string text &&
                    !string.IsNullOrWhiteSpace(text) && text.IndexOf('\0') < 0
                    ? text : throw new ArgumentException("Invalid or missing plan property: " + key);
                var change = new EditPlan
                {
                    Instance = get("instance").Replace('/', '\\'),
                    Variant = item.ContainsKey("variant") ? get("variant") : "default",
                    Field = get("field").Replace('/', '\\')
                };
                if (item.Count != (item.ContainsKey("variant") ? 5 : 4) ||
                    !item.TryGetValue("expected", out var expected) || !item.TryGetValue("value", out var value))
                    throw new ArgumentException("Expected instance, field, expected, value, and optional variant for every change.");
                change.Expected = expected;
                change.Value = value;
                if (!keys.Add(change.Instance + "\0" + change.Variant + "\0" + change.Field))
                    throw new ArgumentException("Duplicate edit: " + change.Instance + " / " + change.Variant + " / " + change.Field);
                changes.Add(change);
            }
            return changes.ToArray();
        }

        internal static object ConvertValue(object value, Type target)
        {
            if (target == typeof(bool) && value is bool b) return b;
            if (target == typeof(int) && value is int i) return i;
            if (target == typeof(string) && value is string s && s.IndexOf('\0') < 0) return s;
            if (target == typeof(float) && (value is int || value is long || value is decimal || value is double))
            {
                float result = Convert.ToSingle(value, CultureInfo.InvariantCulture);
                if (!float.IsNaN(result) && !float.IsInfinity(result)) return result;
            }
            throw new ArgumentException("Expected a JSON " + (target == typeof(string) ? "string" : target == typeof(bool) ? "boolean" :
                target == typeof(int) ? "32-bit integer" : "finite number") + ".");
        }
    }
}
