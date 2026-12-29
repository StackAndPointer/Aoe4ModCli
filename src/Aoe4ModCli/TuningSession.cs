using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;

namespace Aoe4ModCli
{
    internal sealed partial class TuningSession : IDisposable
    {
        private readonly EditorHost host;
        private readonly object manager;
        private readonly object progress;
        private object root;
        private readonly Type modType;
        private static readonly Action<string, TraceEventType> Log =
            (message, level) => { if (level != TraceEventType.Verbose) Program.Stage(level + " " + message); };

        internal TuningSession(EditorHost host)
        {
            this.host = host;
            manager = Activator.CreateInstance(AttributeType("AttributeManager"));
            progress = Activator.CreateInstance(AttributeType("NoOpProgressContext"), true);
            modType = host.Modding.GetType("Essence.Editor.Modding.Mod", true);
        }

        private Type AttributeType(string name) => host.Attributes.GetType("Essence.Editor.Attributes." + name, true);
        private static MethodInfo Method(Type type, string name, int arity) =>
            type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public)
                .Single(m => m.Name == name && !m.IsGenericMethod && m.GetParameters().Length == arity);
        private static object Call(object target, string name, params object[] args) =>
            Method(target.GetType(), name, args.Length).Invoke(target, args);
        private static T Get<T>(object target, string name) => (T)target.GetType().GetProperty(name).GetValue(target);
        private static IEnumerable<object> Items(object target, string name) => Get<IEnumerable>(target, name).Cast<object>();

        private object Root()
        {
            if (root != null) return root;
            Program.Stage("load stock attributes");
            string file = Path.Combine(EditorHost.Game, @"cardinal\attrib\attributes.xml");
            if (!((Task<bool>)Call(manager, "LoadRoot", file, progress, CancellationToken.None)).GetAwaiter().GetResult())
                throw new InvalidDataException("Official AttributeManager could not load " + file);
            root = Get<object>(manager, "Root");
            if (!Get<bool>(root, "ReadOnly"))
                throw new InvalidOperationException("Stock attribute layer is not read-only.");
            return root;
        }

        internal int StockCount() => Items(Root(), "Instances").Count();

        internal sealed class Pack
        {
            internal string Manifest;
            internal string OverlayFile;
            internal Guid Id;
            internal Guid ManifestId;
            internal object Overlay;
        }

        internal Pack Open(string manifest)
        {
            ProjectOutput.ReadManifest(manifest);
            var mod = Method(modType, "Load", 1).Invoke(null, new object[] { manifest });
            if (Get<object>(mod, "Type").ToString() != "Extension")
                throw new InvalidDataException("This project is not an Extension mod.");
            string folder = Path.GetDirectoryName(manifest);
            string assets = ProjectOutput.ResolveLocal(folder, Get<string>(mod, "DataGenericPath"));
            ProjectOutput.ResolveLocal(folder, Get<string>(mod, "DataIntermediatePath"));
            string locdb = Get<string>(mod, "LocDBPath");
            if (!string.IsNullOrEmpty(locdb)) ProjectOutput.ResolveLocal(assets, locdb);
            string attribDir = Path.Combine(assets, "attrib");
            ProjectOutput.CheckPath(attribDir);
            if (!Directory.Exists(attribDir)) throw new InvalidDataException("Project has no attribute overlay directory.");
            var candidates = Directory.EnumerateFiles(attribDir, "*.xml").Where(IsOverrideDescriptor).ToArray();
            if (candidates.Length != 1)
                throw new InvalidDataException("Expected exactly one override_instances tuning overlay; found " + candidates.Length + ".");
            var pack = new Pack { Manifest = manifest, ManifestId = Get<Guid>(mod, "ID"), OverlayFile = candidates[0] };
            Load(pack);
            return pack;
        }

        // Only classify and check paths here. The official overlay loader parses all actual mod data.
        internal static bool IsOverrideDescriptor(string file)
        {
            ProjectOutput.CheckPath(file);
            using (var xml = XmlReader.Create(file, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
            {
                xml.MoveToContent();
                if (xml.Name != "mod" || !bool.TryParse(xml.GetAttribute("override_instances"), out bool overrides) || !overrides)
                    return false;
                var loc = xml.GetAttribute("locdb_path");
                if (!string.IsNullOrWhiteSpace(loc))
                {
                    var directory = Path.GetDirectoryName(file);
                    ProjectOutput.ResolveLocal(directory, loc, Path.GetDirectoryName(directory));
                }
                ProjectOutput.CheckPath(Path.Combine(Path.GetDirectoryName(file), "instances"));
                return true;
            }
        }

        private void Load(Pack pack)
        {
            Root();
            Program.Stage("load tuning overlay");
            if (!(bool)Call(manager, "LoadMod", pack.OverlayFile, progress, CancellationToken.None))
                throw new InvalidDataException("Official AttributeManager could not load " + pack.OverlayFile);
            pack.Overlay = Items(manager, "Mods").Single();
            var id = Get<Guid>(pack.Overlay, "Id");
            if (pack.Id != Guid.Empty && id != pack.Id)
                throw new InvalidDataException("Overlay identity changed after reloading.");
            pack.Id = id;
        }

        internal Pack Create(string folder, string name, string displayName, string description, string locale)
        {
            if (!Regex.IsMatch(name, @"\A[A-Za-z0-9][A-Za-z0-9_-]{0,63}\z") ||
                Regex.IsMatch(name, @"\A(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])\z", RegexOptions.IgnoreCase))
                throw new ArgumentException("Use 1-64 ASCII letters, digits, underscores or hyphens for the project name.");
            Root();
            var type = host.Modding.GetType("Essence.Editor.Modding.ModType", true);
            var mod = Activator.CreateInstance(modType, Enum.Parse(type, "Extension"));
            string locDBRelative = Path.Combine("locdb", name + ".locdb");
            modType.GetProperty("LocDBPath").SetValue(mod, locDBRelative);
            string assets = ProjectOutput.ResolveLocal(folder, Get<string>(mod, "DataGenericPath"));
            var id = Get<Guid>(mod, "ID");
            var pack = new Pack
            {
                Manifest = Path.Combine(folder, name + ".aoe4mod"),
                OverlayFile = Path.Combine(assets, "attrib", name + ".xml"),
                ManifestId = id,
                Id = id
            };
            Directory.CreateDirectory(Path.GetDirectoryName(pack.OverlayFile));
            Call(mod, "Save", pack.Manifest);
            Program.Stage("create official burn project and mod metadata");
            new PackBuild(host).CreateProject(assets, name, pack.ManifestId);
            PackMetadata.Create(host, mod, assets, Path.Combine(assets, locDBRelative), name, displayName, description, locale);
            Call(manager, "NewMod", pack.OverlayFile, pack.Id, Path.Combine("..", locDBRelative), true);
            pack.Overlay = Call(manager, "FindOverlay", pack.Id);
            return pack;
        }

        internal object Inspect(Pack pack) => new
        {
            project = pack.Manifest, manifest_id = pack.ManifestId, overlay = pack.OverlayFile, overlay_id = pack.Id,
            instances = Items(pack.Overlay, "Instances").Count(), read_only = Get<bool>(pack.Overlay, "ReadOnly"),
            dirty = Get<bool>(pack.Overlay, "Dirty"), external_modification = Get<bool>(manager, "ExternalModification"),
            failed_files = Items(pack.Overlay, "FailedLoadingFiles").Count()
        };

        private object Instance(string name, Pack pack) =>
            (pack == null ? null : Call(pack.Overlay, "GetInstanceByName", name)) ??
            Call(Root(), "GetInstanceByName", name) ?? throw new ArgumentException("Instance not found: " + name);

        private void CheckWritable(Pack pack, bool requireClean)
        {
            if (pack.Overlay == null || Get<bool>(pack.Overlay, "ReadOnly") ||
                Get<bool>(manager, "ExternalModification") || Items(pack.Overlay, "FailedLoadingFiles").Any() ||
                requireClean && Get<bool>(pack.Overlay, "Dirty"))
                throw new InvalidOperationException("Tuning overlay is unavailable, read-only, dirty, partially loaded, or externally modified.");
        }

        internal void CheckReadSnapshot(Pack pack)
        {
            if (Get<bool>(pack.Overlay, "Dirty") || Get<bool>(manager, "ExternalModification"))
                throw new InvalidOperationException("The tuning overlay changed during the read batch: " + pack.Manifest);
        }

        private object NewCloneSettings(bool copyParent, bool preservePbgId = false)
        {
            var settings = Activator.CreateInstance(AttributeType("CloneSettings"));
            var flags = settings.GetType().GetProperty("CloneFlags");
            flags.SetValue(settings, Enum.Parse(flags.PropertyType, "LocStringIDs" +
                (copyParent ? ",OverrideParentSetting" : "") + (preservePbgId ? ",PBGIDs" : "")));
            return settings;
        }

        private object Clone(Pack pack, object source, string name, bool copyParent = true, string description = null)
        {
            // Stock references use PBG IDs. Only same-name overrides keep them.
            bool sameNameOverride = ReferenceEquals(Get<object>(source, "Overlay"), Root()) &&
                Get<string>(source, "Name") == name;
            var settings = NewCloneSettings(copyParent, sameNameOverride);
            var clone = Method(pack.Overlay.GetType(), "CloneInstance", 5);
            clone.Invoke(pack.Overlay, new[] { source, settings, name, description, Enum.Parse(clone.GetParameters()[4].ParameterType, "Normal") });
            return Call(pack.Overlay, "GetInstanceByName", name) ??
                throw new InvalidOperationException("Cloned instance missing from the writable overlay: " + name);
        }

        internal object CloneOverride(Pack pack, string name, bool copyParent, string description)
        {
            CheckWritable(pack, true);
            name = name.Replace('/', '\\');
            var source = Call(Root(), "GetInstanceByName", name);
            if (source == null || Get<string>(source, "Name") != name)
                throw new ArgumentException("Use an exact stock instance name: " + name);
            if (Call(pack.Overlay, "GetInstanceByName", name) != null)
                throw new ArgumentException("An override already exists: " + name);
            Clone(pack, source, name, copyParent, description);
            SaveAndReopen(pack);
            var persisted = Call(pack.Overlay, "GetInstanceByName", name) ??
                throw new InvalidDataException("Cloned override missing after reload: " + name);
            if (description != null && Get<string>(persisted, "Description") != description)
                throw new InvalidDataException("Override description did not persist: " + name);
            return new { instance = name, copied_parent_settings = copyParent, description = Get<string>(persisted, "Description") };
        }

        private object ExactInstance(string name, Pack pack)
        {
            var item = Instance(name, pack);
            if (Get<string>(item, "Name") != name)
                throw new ArgumentException("Use the exact instance name: " + Get<string>(item, "Name"));
            return item;
        }

        private void Redo(object action)
        {
            var hash = Activator.CreateInstance(typeof(HashSet<>).MakeGenericType(AttributeType("BaseVar")));
            AttributeType("IAttributeAction").GetMethod("Redo").Invoke(action, new[] { hash });
        }

        internal void SaveAndReopen(Pack pack)
        {
            CheckWritable(pack, false);
            Program.Stage("save tuning overlay");
            if (!(bool)Call(manager, "Save", progress, Log, CancellationToken.None))
                throw new IOException("Official attribute save failed.");
            Call(manager, "CloseAllMods");
            Load(pack);
            if (Items(pack.Overlay, "FailedLoadingFiles").Any())
                throw new InvalidDataException("Saved tuning overlay reported file load failures.");
            foreach (var item in Items(pack.Overlay, "Instances"))
            {
                string name = Get<string>(item, "Name");
                var stock = Call(Root(), "GetInstanceByName", name);
                if (stock == null) continue;
                var stockIds = Variants(stock).ToDictionary(VariantName, PbgId, StringComparer.Ordinal);
                foreach (var variant in Variants(item))
                {
                    string group = VariantName(variant);
                    if (stockIds.TryGetValue(group, out var expected) && PbgId(variant) != expected)
                        throw new InvalidDataException($"Stock PBG ID differs for {name} / {group} (expected {expected}). Replay edits on a clean source with this CLI.");
                }
            }
        }

        internal void CloseMods()
        {
            if (Items(manager, "Mods").Any()) Call(manager, "CloseAllMods");
        }

        public void Dispose()
        {
            Call(manager, "CloseRoot");
            root = null;
        }
    }
}
