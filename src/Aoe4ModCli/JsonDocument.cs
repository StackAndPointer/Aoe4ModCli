using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace Aoe4ModCli
{
    internal static class JsonDocument
    {
        internal static readonly JavaScriptSerializer Serializer =
            new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024, RecursionLimit = 32 };

        internal static Dictionary<string, object> ReadObject(string path, string label)
        {
            using (var stream = File.OpenRead(path))
            {
                if (stream.Length > 1024 * 1024)
                    throw new ArgumentException(label + " exceeds 1 MiB.");
                using (var reader = new StreamReader(stream, new UTF8Encoding(false, true)))
                {
                    object value;
                    try { value = Serializer.DeserializeObject(reader.ReadToEnd()); }
                    catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException)
                    {
                        throw new ArgumentException("Invalid JSON in " + label + ".", ex);
                    }
                    return value as Dictionary<string, object> ??
                        throw new ArgumentException("Expected a JSON object for " + label + ".");
                }
            }
        }
    }

    internal static class BatchRequest
    {
        internal static Command[] Read(string path)
        {
            var document = JsonDocument.ReadObject(path, "Batch command file");
            if (document.Count != 1 || !document.TryGetValue("commands", out var raw) ||
                !(raw is object[] rows) || rows.Length < 1 || rows.Length > 50)
                throw new ArgumentException("Expected {\"commands\":[[\"list\",\"spearman\"], ...]} with 1 to 50 commands.");
            return rows.Select((row, index) =>
            {
                if (!(row is object[] args) || args.Length < 1 || args.Length > 64 ||
                    args.Any(arg => !(arg is string text) || string.IsNullOrWhiteSpace(text) || text.IndexOf('\0') >= 0))
                    throw new ArgumentException("Each batch command must be an array of 1 to 64 non-empty strings (item " + index + ").");
                var command = new Command(args.Cast<string>().ToArray());
                if (command.Name == "batch") throw new ArgumentException("Nested batch commands are not supported.");
                return command;
            }).ToArray();
        }
    }
}
