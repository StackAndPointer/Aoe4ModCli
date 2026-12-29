using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Xml;

namespace Aoe4ModCli
{
    internal sealed class PackBuild
    {
        private readonly EditorHost host;
        private readonly Assembly bridge;
        private readonly Type projectType;
        private readonly Type archiveType;

        internal PackBuild(EditorHost host)
        {
            this.host = host;
            bridge = host.Load("Essence.Editor.Bridge.dll");
            projectType = Core("BurnProject");
            archiveType = Bridge("Burning.ArchiveParameters");
        }

        internal static object RunCommand(Command command, EditorHost host)
        {
            var manifest = ProjectOutput.ReadManifest(command.InputPath(0));
            var builder = new PackBuild(host);
            if (command.DryRun)
                return builder.Run(manifest, Path.GetTempPath(), true);
            return ProjectOutput.Publish(command.Output, null, stage =>
            {
                var archives = (BuiltArchive[])builder.Run(manifest, stage, false);
                host.CheckNoWindow();
                return new { project = manifest, archives = archives.Select(a =>
                    new { path = Path.Combine(command.Output, a.Relative), bytes = a.Bytes }).ToArray() };
            }, Path.GetDirectoryName(manifest));
        }

        private Type Core(string name) => host.Core.GetType("Essence.Editor.Core.Burning." + name, true);
        private Type Bridge(string name) => bridge.GetType("Essence.Editor.Bridge." + name, true);
        private object Flag(string type, string name) => Enum.Parse(Core(type), name);
        private static object Get(object target, string property) => target.GetType().GetProperty(property).GetValue(target);
        private static IEnumerable<object> Items(object target, string property) => ((IEnumerable)Get(target, property)).Cast<object>();

        internal void CreateProject(string assets, string name, Guid id)
        {
            var fs = Bridge("FileSystem.FileSystemProxy");
            var setAlias = fs.GetMethod("SetAlias", new[] { typeof(string), typeof(string) });
            string template = (string)setAlias.Invoke(null, new object[] { @"wizards\new_mod\Extension.burnproj", "toolsdata" });
            using (var stream = (Stream)Activator.CreateInstance(Bridge("FileSystem.FileStreamProxy"),
                template, Enum.Parse(Bridge("FileSystem.StreamModeProxy"), "Read")))
            {
                var project = projectType.GetMethod("Load", new[] { typeof(Stream) }).Invoke(null, new object[] { stream });
                foreach (var archive in Items(project, "NamedPackagerParameters").Select(p => Get(p, "Parameters")).Where(archiveType.IsInstanceOfType))
                {
                    archiveType.GetProperty("Name").SetValue(archive, name);
                    archiveType.GetProperty("NiceName").SetValue(archive, id.ToString("N"));
                }
                projectType.GetMethod("Save", new[] { typeof(string) }).Invoke(project, new object[] { Path.Combine(assets, "_default.burnproj") });
            }
            string icon = (string)setAlias.Invoke(null, new object[] { @"wizards\new_mod\Extension\mod.png", "toolsdata" });
            if ((bool)fs.GetMethod("FileExists", new[] { typeof(string) }).Invoke(null, new object[] { icon }))
            {
                using (var from = (Stream)Activator.CreateInstance(Bridge("FileSystem.FileStreamProxy"),
                    icon, Enum.Parse(Bridge("FileSystem.StreamModeProxy"), "Read")))
                using (var to = File.Open(Path.Combine(assets, "mod.png"), FileMode.CreateNew, FileAccess.Write))
                    from.CopyTo(to);
            }
        }

        private object Run(string manifest, string output, bool preview)
        {
            var modType = host.Modding.GetType("Essence.Editor.Modding.Mod", true);
            var mod = modType.GetMethod("Load", new[] { typeof(string) }).Invoke(null, new object[] { manifest });
            if (Get(mod, "Type").ToString() != "Extension")
                throw new InvalidDataException("Build requires an Extension project.");
            string folder = Path.GetDirectoryName(manifest);
            string assets = ProjectOutput.ResolveLocal(folder, (string)Get(mod, "DataGenericPath"));
            ProjectOutput.ResolveLocal(folder, (string)Get(mod, "DataIntermediatePath"));
            var loc = (string)Get(mod, "LocDBPath");
            if (!string.IsNullOrWhiteSpace(loc)) ProjectOutput.ResolveLocal(assets, loc);
            ProjectOutput.CheckTree(assets);
            var modId = (Guid)Get(mod, "ID");
            string attrib = Path.Combine(assets, "attrib");
            if (Directory.Exists(attrib))
            {
                foreach (string file in Directory.EnumerateFiles(attrib, "*.xml").Where(TuningSession.IsOverrideDescriptor))
                {
                    using (var xml = XmlReader.Create(file, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                    {
                        xml.MoveToContent();
                        if (!Guid.TryParse(xml.GetAttribute("guid"), out var overlayId) || overlayId != modId || modId == Guid.Empty)
                            throw new InvalidDataException("Tuning overlay GUID must match the mod manifest ID. Replay the edits on a matching clean template: " + file);
                    }
                }
            }
            string config = Path.Combine(assets, "_default.burnproj");
            if (!File.Exists(config))
                throw new InvalidDataException("No official burn project found: " + config);
            var project = projectType.GetMethod("Load", new[] { typeof(string) }).Invoke(null, new object[] { config });
            var targets = Get(project, "Targets");
            var archives = Items(project, "Targets").Select(target =>
            {
                var named = Get(target, "NamedParameters") ?? throw new InvalidDataException("Missing archive parameters.");
                var parameters = Get(named, "Parameters");
                if ((string)Get(Get(target, "Packager"), "Name") != "Archive" || !archiveType.IsInstanceOfType(parameters))
                    throw new InvalidDataException("Only the official Archive packager is supported.");
                return parameters;
            }).ToArray();
            if (archives.Length == 0) throw new InvalidDataException("Burn project has no archive targets.");
            foreach (var rule in Items(project, "Rules"))
            {
                if (!(bool)Get(rule, "IsEnabled")) continue;
                var burner = Get(rule, "Burner");
                if (burner == null || !KnownBurners.Contains((string)Get(burner, "Name")))
                    throw new InvalidDataException("Burn project uses an unavailable or nonstandard burner for " + Get(rule, "Includes"));
                foreach (var property in new[] { "Includes", "Excludes", "PathOverride" })
                    CheckRelativePattern((string)Get(rule, property));
            }
            CheckRelativePattern((string)Get(project, "Excludes"));
            var archiveStream = Bridge("Burning.ArchivePackagerStream");
            var archivePath = archiveStream.GetMethod("GetDestinationFileName", new[] { typeof(string), archiveType });
            var expected = archives.Select(a =>
            {
                if (!Guid.TryParse((string)Get(a, "NiceName"), out var archiveId) || archiveId != modId || modId == Guid.Empty)
                    throw new InvalidDataException("Archive NiceName must match the mod manifest ID.");
                string name = (string)Get(a, "Name");
                if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    name == "." || name == ".." || name.TrimEnd('.', ' ') != name)
                    throw new InvalidDataException("Invalid archive name: " + name);
                var path = Path.GetFullPath((string)archivePath.Invoke(null, new[] { output, a }));
                if (!ProjectOutput.Within(path, output) || !Path.GetExtension(path).Equals(".sga", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Invalid SGA output: " + path);
                ProjectOutput.CheckPath(path);
                return path;
            }).ToArray();
            if (expected.Distinct(StringComparer.OrdinalIgnoreCase).Count() != expected.Length)
                throw new InvalidDataException("Archive targets conflict.");

            var pipeline = host.Export(host.Core.GetType("Essence.Editor.Core.IPipeline", true));
            var pipelineType = host.Modding.GetType("Essence.Editor.Modding.ModPipeline", true);
            if (!pipelineType.IsInstanceOfType(pipeline)) throw new InvalidOperationException("Missing official ModPipeline export.");
            using (var log = (IDisposable)Activator.CreateInstance(Core("Logging.MemoryBurnLog")))
            using (var cache = (IDisposable)Activator.CreateInstance(Core("TemporaryBurnCache"), new object[] { null }))
            {
                const BindingFlags pipelineFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                pipelineType.GetMethod("SetPipeline", pipelineFlags).Invoke(pipeline, new[] { manifest, mod });
                try
                {
                    var plan = Activator.CreateInstance(Core("BurnPlan"));
                    var platform = Flag("BurnPlatforms", "PC");
                    var parms = Activator.CreateInstance(Core("BurnOptionParameters"), platform, Flag("BurnQuality", "Normal"));
                    Program.Stage("plan official PC archive");
                    var prepare = plan.GetType().GetMethods().Single(m => m.Name == "Plan" && m.GetParameters().Length == 12);
                    if (!(bool)prepare.Invoke(plan, new object[] { project, log, assets, new[] { "" }, Flag("BurnPlanOptions", "Recurse"),
                        Flag("BurnConfigurations", "RTM"), null, platform, null, targets, output, cache }))
                        throw new InvalidDataException("Official burn planning failed.");
                    if (preview)
                    {
                        var previewer = plan.GetType().GetMethod("PreviewOutputs");
                        var outputs = previewer.Invoke(plan, new object[] { log, parms, (Action<double>)(_ => { }), CancellationToken.None });
                        if (outputs == null || Items(log, "BurnErrors").Any())
                            throw new InvalidDataException("Official archive preview failed.");
                        var warnings = Items(log, "Log").Where(row => Get(row, "Severity").ToString() == "Warning")
                            .Select(row => (string)Get(row, "Message")).ToArray();
                        return new { preview = true, project = manifest, outputs, warnings,
                            includes_attribute_outputs = false };
                    }
                    Program.Stage("execute official PC archive build");
                    if (!(bool)plan.GetType().GetMethod("Execute").Invoke(plan, new object[] { log, parms, Flag("BurnOptions", "None"), 0,
                        (Action<double, double>)((_, __) => { }), CancellationToken.None }))
                        throw new InvalidDataException("Official archive build failed.");
                    return expected.Select(path =>
                    {
                        var entry = new FileInfo(path);
                        if (!entry.Exists || entry.Length == 0) throw new InvalidDataException("Archive missing or empty: " + path);
                        return new BuiltArchive { Relative = path.Substring(output.TrimEnd('\\', '/').Length + 1), Bytes = entry.Length };
                    }).ToArray();
                }
                finally
                {
                    foreach (var row in Items(log, "Log"))
                    {
                        var type = row.GetType();
                        var message = type.GetProperty("Message")?.GetValue(row) ?? type.GetField("Message")?.GetValue(row);
                        if (message != null) Program.Stage(message.ToString());
                    }
                    pipelineType.GetMethod("ResetPipeline", pipelineFlags).Invoke(pipeline, null);
                }
            }
        }

        private static readonly HashSet<string> KnownBurners = new HashSet<string>(StringComparer.Ordinal)
        {
            "Mod Attributes", "UCS", "ReflectBurner", "RRTextureBurner", "Lua", "Chunky"
        };

        private static void CheckRelativePattern(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            foreach (var raw in text.Split(';'))
            {
                string pattern = raw.Trim();
                if (Path.IsPathRooted(pattern) || pattern.IndexOf(':') >= 0 ||
                    pattern.Split('\\', '/').Any(p => p.TrimEnd(' ') == ".."))
                    throw new InvalidDataException("Burn pattern escapes the asset directory: " + pattern);
            }
        }

        internal sealed class BuiltArchive
        {
            internal string Relative;
            internal long Bytes;
        }
    }
}
