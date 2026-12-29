using System;
using System.IO;

namespace Aoe4ModCli
{
    internal static class ProjectOutput
    {
        internal static string ReadManifest(string path)
        {
            if (!Path.GetExtension(path).Equals(".aoe4mod", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
                throw new ArgumentException("Expected an existing .aoe4mod file: " + path);
            CheckPath(path);
            return path;
        }

        internal static bool Within(string path, string root) =>
            path.StartsWith(root.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        internal static string ResolveLocal(string root, string relative, string boundary = null)
        {
            if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.IndexOf(':') >= 0)
                throw new InvalidDataException("Invalid project-relative path: " + relative);
            string path = Path.GetFullPath(Path.Combine(root, relative));
            if (!Within(path, boundary ?? root))
                throw new InvalidDataException("Project path escapes its root: " + relative);
            CheckPath(path);
            return path;
        }

        internal static void CheckPath(string path)
        {
            for (string p = path; !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
            {
                FileAttributes attrs;
                try { attrs = File.GetAttributes(p); }
                catch (FileNotFoundException) { continue; }
                catch (DirectoryNotFoundException) { continue; }
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Reparse points are not supported in project paths: " + p);
            }
        }

        internal static void CheckTree(string path)
        {
            CheckPath(path);
            foreach (var item in new DirectoryInfo(path).EnumerateFileSystemInfos())
            {
                if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Refusing to traverse a project link: " + item.FullName);
                if (item is DirectoryInfo) CheckTree(item.FullName);
            }
        }

        internal static object Publish(string destination, string source, Func<string, object> operation, string separateFrom = null)
        {
            destination = destination.TrimEnd('\\', '/');
            if (destination.EndsWith(":", StringComparison.Ordinal) || string.IsNullOrEmpty(destination) ||
                File.Exists(destination) || Directory.Exists(destination))
                throw new ArgumentException("Output directory must not exist: " + destination);
            string parent = Path.GetDirectoryName(destination);
            if (!Directory.Exists(parent)) throw new ArgumentException("Output parent directory does not exist: " + parent);
            CheckPath(destination);
            var game = EditorHost.Game;
            var input = source ?? separateFrom;
            if (Within(destination, game) || input != null &&
                (Within(destination, input) || Within(input, destination) || string.Equals(input, destination, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("Output must be outside the game and separate from the input project.");
            string stage = Path.Combine(parent, ".aoe4-tuning-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            try
            {
                if (source != null) Copy(source, stage);
                var result = operation(stage);
                Directory.Move(stage, destination);
                return result;
            }
            catch
            {
                Program.Stage("Output was not published; staged files (if any): " + stage);
                throw;
            }
        }

        private static void Copy(string source, string destination)
        {
            foreach (var item in new DirectoryInfo(source).EnumerateFileSystemInfos())
            {
                if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Refusing to copy a project link: " + item.FullName);
                var target = Path.Combine(destination, item.Name);
                if (item is DirectoryInfo)
                {
                    if (item.Name.Equals(".git", StringComparison.OrdinalIgnoreCase)) continue;
                    Directory.CreateDirectory(target);
                    Copy(item.FullName, target);
                }
                else File.Copy(item.FullName, target);
            }
        }
    }
}
