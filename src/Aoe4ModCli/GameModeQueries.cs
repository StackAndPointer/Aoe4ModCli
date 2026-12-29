using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Aoe4ModCli
{
    internal sealed class GameModeQueries
    {
        private const int ScriptLimit = 1024 * 1024;
        private readonly string game;
        private ScarCatalog catalog;

        internal GameModeQueries(string gameDirectory) { game = gameDirectory; }

        internal static bool Handles(string name) =>
            name == "scar-api" || name == "mode-inspect" || name == "scar-read" || name == "scar-validate";

        internal object Run(Command cmd, Func<EditorHost> getHost)
        {
            if (cmd.Name == "scar-api")
            {
                if (catalog == null) catalog = new ScarCatalog(game);
                return catalog.Query(cmd);
            }

            string manifest = ProjectOutput.ReadManifest(cmd.InputPath(0));
            var mod = LoadXml(manifest, ScriptLimit).Root;
            XNamespace ns = "http://schemas.datacontract.org/2004/07/Essence.Editor.Modding";
            if (mod?.Name != ns + "Mod" || !Guid.TryParse((string)mod.Element(ns + "ID"), out var id) || id == Guid.Empty)
                throw new InvalidDataException("Expected an official .aoe4mod manifest with a mod ID.");
            string assets = ProjectOutput.ResolveLocal(Path.GetDirectoryName(manifest), (string)mod.Element(ns + "DataGenericPath"));
            if (!Directory.Exists(assets)) throw new DirectoryNotFoundException(assets);
            if (cmd.Name == "mode-inspect")
                return Inspect(cmd, manifest, assets, id, (string)mod.Element(ns + "Type"));

            string relative = RelativePath(cmd.Args[1]);
            if (!IsScript(relative)) throw new ArgumentException("Expected a project-relative .scar or .lua path.");
            string file = ProjectOutput.ResolveLocal(assets, relative);
            string text = ReadText(file, ScriptLimit);
            if (cmd.Name == "scar-validate")
            {
                var parser = getHost().Load("Essence.Editor.Bridge.dll").GetType("Essence.Editor.Bridge.Lua.LuaParser", true);
                var method = parser.GetMethod("Validate", new[] { typeof(string), typeof(string), typeof(string).MakeByRefType() });
                if (method == null) throw new NotSupportedException("The installed LuaParser.Validate API is unavailable.");
                object[] args = { "@" + Path.GetFileName(file), text, null };
                bool valid = (bool)method.Invoke(null, args);
                string error = (string)args[2];
                var match = Regex.Match(error ?? "", @"^[^:\r\n]+:(\d+):");
                int? line = match.Success && int.TryParse(match.Groups[1].Value, out int n) ? (int?)n : null;
                return new { project = manifest, path = relative, validator = "LuaParser.Validate", valid, error, line };
            }

            var lines = new List<object>();
            int total = 0;
            using (var reader = new StringReader(text))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    total++;
                    if (total >= cmd.StartLine && lines.Count < cmd.LineCount)
                        lines.Add(new { line = total, text = line });
                }
            }
            int next = cmd.StartLine + lines.Count;
            return new { project = manifest, path = relative, start_line = cmd.StartLine, total_lines = total,
                next_start_line = next <= total ? (int?)next : null, lines };
        }

        private static object Inspect(Command cmd, string manifest, string assets, Guid id, string type)
        {
            var found = Walk(ProjectOutput.ResolveLocal(assets, "scar"))
                .Where(p => IsScript(p) || p.EndsWith(".rdo", StringComparison.OrdinalIgnoreCase) &&
                    ProjectOutput.Within(p, Path.Combine(assets, "scar", "winconditions")))
                .Select(p => new { full = p, path = p.Substring(assets.Length + 1).Replace('\\', '/') })
                .Where(p => cmd.Match == null || p.path.IndexOf(cmd.Match.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(p => p.path, StringComparer.OrdinalIgnoreCase).ToArray();
            var entries = found.Skip(cmd.Offset).Take(cmd.Limit).Select(p => IsScript(p.path)
                ? (object)new { kind = "script", p.path }
                : DescribeRdo(assets, p.full, p.path)).ToArray();
            int next = cmd.Offset + entries.Length;
            return new { project = manifest, assets, mod_id = id, mod_type = type, total = found.Length,
                offset = cmd.Offset, has_more = next < found.Length, next_offset = next < found.Length ? (int?)next : null, entries };
        }

        private static object DescribeRdo(string assets, string file, string path)
        {
            var root = LoadXml(file, ScriptLimit).Root;
            if (root?.Name != "DataWarehouse") throw new InvalidDataException("Expected a DataWarehouse in " + file);
            var entries = root.Elements("DataObject").Where(x => (string)x.Attribute("Type") == "WinCondition").Select(x =>
            {
                string key = Value(Prop(x, "m_scarWinConditionFile"));
                var candidates = new List<object>();
                if (!string.IsNullOrWhiteSpace(key))
                {
                    try
                    {
                        var relative = RelativePath(key);
                        if (!relative.EndsWith(".scar", StringComparison.OrdinalIgnoreCase)) relative += ".scar";
                        var paths = relative.StartsWith("scar/", StringComparison.OrdinalIgnoreCase)
                            ? new[] { relative }
                            : new[] { "scar/" + relative, path.Substring(0, path.LastIndexOf('/') + 1) + relative };
                        foreach (var script in paths.Distinct(StringComparer.OrdinalIgnoreCase))
                            candidates.Add(new { path = script, exists = File.Exists(ProjectOutput.ResolveLocal(assets, script)) });
                    }
                    catch (ArgumentException) { /* Not an ordinary project-local script path. */ }
                }
                var options = Prop(x, "m_optionsUIDescriptor");
                var nodes = (options?.Descendants("DataObject") ?? Enumerable.Empty<XElement>()).Take(201).ToArray();
                return new { id = (string)x.Attribute("Id"), internal_name = Value(Prop(x, "m_name")),
                    scar_win_condition_file = key, tuning_mod_guid = Value(Prop(x, "m_tuningModGUID")),
                    display_name = Loc(Prop(x, "m_feName")), description = Loc(Prop(x, "m_feDescriptionTooltip")),
                    script_candidates = candidates, options_truncated = nodes.Length > 200,
                    option_objects = nodes.Take(200).Select(o => new
                    {
                        type = (string)o.Attribute("Type"), id = (string)o.Attribute("Id"), owner_id = (string)o.Attribute("OwnerId"),
                        fields = o.Elements("DataProperty").Select(p => new { name = (string)p.Attribute("Name"), value = Value(p) }).ToArray()
                    }).ToArray() };
            }).ToArray();
            return new { kind = "rdo", path, win_conditions = entries };
        }

        private static XElement Prop(XElement obj, string name) =>
            obj?.Elements("DataProperty").SingleOrDefault(x => (string)x.Attribute("Name") == name);

        private static string Value(XElement prop) => (string)prop?.Attribute("Value") ?? (string)prop?.Element("DataValue");

        private static object Loc(XElement prop)
        {
            var obj = prop?.Elements("DataObject").SingleOrDefault(x => (string)x.Attribute("Type") == "util::ReflectLocString");
            if (obj == null || !int.TryParse(Value(Prop(obj, "m_locStringKey")), out int key)) return null;
            var bytes = new byte[16];
            for (int i = 0; i < 4; i++)
            {
                if (!uint.TryParse(Value(Prop(obj, "m_modPart" + i)), out uint part))
                    return new { key, database = (Guid?)null };
                Buffer.BlockCopy(BitConverter.GetBytes(part), 0, bytes, i * 4, 4);
            }
            return new { key, database = (Guid?)new Guid(bytes) };
        }

        internal static IEnumerable<string> Walk(string directory)
        {
            if (!Directory.Exists(directory)) yield break;
            var pending = new Stack<DirectoryInfo>();
            pending.Push(new DirectoryInfo(directory));
            while (pending.Count > 0)
                foreach (var item in pending.Pop().EnumerateFileSystemInfos())
                {
                    if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Refusing to traverse a link: " + item.FullName);
                    if (item is DirectoryInfo child) pending.Push(child);
                    else yield return item.FullName;
                }
        }

        private static bool IsScript(string path) => path.EndsWith(".scar", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".lua", StringComparison.OrdinalIgnoreCase);

        private static string RelativePath(string path)
        {
            var normalized = path.Replace('\\', '/');
            if (normalized.Split('/').Any(p => p.Length == 0 || p == "." || p == ".." || p != p.TrimEnd(' ', '.') ||
                    p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                throw new ArgumentException("Expected a contained asset-relative path, without traversal: " + path);
            return normalized;
        }

        internal static string ReadText(string file, int limit)
        {
            using (var stream = File.OpenRead(file))
            {
                if (stream.Length > limit) throw new InvalidDataException("File exceeds the read size limit: " + file);
                using (var reader = new StreamReader(stream, new UTF8Encoding(false, true), true))
                    return reader.ReadToEnd();
            }
        }

        private static XDocument LoadXml(string file, int limit)
        {
            using (var data = new StringReader(ReadText(file, limit)))
            using (var reader = XmlReader.Create(data, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = limit }))
                return XDocument.Load(reader);
        }
    }
}
