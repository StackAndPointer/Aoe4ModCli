using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace Aoe4ModCli
{
    internal static class PackInstall
    {
        internal static object Run(EditorHost host, string manifest, string archive, bool dryRun)
        {
            ProjectOutput.ReadManifest(manifest);
            ProjectOutput.CheckPath(archive);
            var modType = host.Modding.GetType("Essence.Editor.Modding.Mod", true);
            var mod = modType.GetMethod("Load", new[] { typeof(string) }).Invoke(null, new object[] { manifest });
            var kind = modType.GetProperty("Type").GetValue(mod);
            if (kind.ToString() != "Extension") throw new ArgumentException("Install requires an Extension project.");
            var name = Path.GetFileNameWithoutExtension(manifest);
            if (string.IsNullOrEmpty(name) || name == "." || name == "..")
                throw new ArgumentException("Invalid project name.");
            var folder = Path.GetFullPath((string)modType.GetMethod("GetUserInstallPath",
                BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new[] { kind, name }));
            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrEmpty(docs) || !ProjectOutput.Within(folder, Path.Combine(docs, "My Games")))
                throw new IOException("The editor returned an unexpected local install directory: " + folder);
            var destination = Path.Combine(folder, Path.GetFileName(archive));
            ProjectOutput.CheckPath(destination);
            if (File.Exists(destination) || Directory.Exists(destination))
                throw new IOException("Refusing to replace an existing install: " + destination);
            if (!Path.GetExtension(archive).Equals(".sga", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Expected an existing .sga archive.");
            using (var source = File.OpenRead(archive))
            {
                var magic = new byte[8];
                if (source.Read(magic, 0, magic.Length) != magic.Length ||
                    !magic.SequenceEqual(Encoding.ASCII.GetBytes("_ARCHIVE")))
                    throw new InvalidDataException("Not an SGA archive: " + archive);
                source.Position = 0;
                if (!dryRun)
                {
                    Directory.CreateDirectory(folder);
                    string stage = Path.Combine(folder, "." + Guid.NewGuid().ToString("N") + ".tmp");
                    bool created = false;
                    try
                    {
                        using (var copy = File.Open(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            created = true;
                            source.CopyTo(copy);
                        }
                        File.Move(stage, destination);
                    }
                    finally
                    {
                        if (created && File.Exists(stage)) File.Delete(stage);
                    }
                }
                return new { dry_run = dryRun, archive, destination, bytes = source.Length };
            }
        }
    }
}
