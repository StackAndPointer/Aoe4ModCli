using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Aoe4ModCli
{
    internal sealed class Command
    {
        private readonly string callerDirectory = Directory.GetCurrentDirectory();
        internal string Name { get; }
        internal string[] Args { get; }
        internal int Offset { get; } = 0;
        internal int Limit { get; } = 100;
        internal string Variant { get; } = "default";
        internal string Match { get; }
        internal string Scope { get; }
        internal string Value { get; }
        internal double? Min { get; }
        internal double? Max { get; }
        internal string DisplayName { get; }
        internal string Description { get; }
        internal string Locale { get; } = "en-US";
        internal bool CopyParent { get; } = true;
        internal int Index { get; } = -1;
        internal int To { get; } = -1;
        internal int ExpectedCount { get; } = -1;
        internal bool DryRun { get; }
        internal string Output { get; }
        internal bool Exact { get; }
        internal string Kind { get; }
        internal int StartLine { get; } = 1;
        internal int LineCount { get; } = 80;
        internal string InputPath(int i) => Absolute(Args[i]);
        private string Absolute(string path) => Path.GetFullPath(Path.Combine(callerDirectory, path));

        // Only these commands can retain an open overlay between batch rows.
        internal string ReadProjectPath
        {
            get
            {
                switch (Name)
                {
                    case "inspect": return InputPath(0);
                    case "apply": return DryRun ? InputPath(0) : null;
                    case "list": case "search": case "referrers": case "fields": case "texts":
                    case "describe": case "references": case "lists": case "diff":
                        return Args.Length == 2 ? InputPath(1) : null;
                    default: return null;
                }
            }
        }

        internal Command(string[] args)
        {
            Name = args[0];
            Args = args.Skip(1).TakeWhile(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
            int min, max;
            switch (Name)
            {
                case "probe": case "templates": min = max = 0; break;
                case "batch": min = max = 1; break;
                case "inspect": case "build": case "schema": case "mode-inspect": case "scar-api": min = max = 1; break;
                case "list": case "fields": case "texts": case "describe": case "references": case "lists":
                case "search": case "referrers": min = 1; max = 2; break;
                case "create": case "apply": case "compose": case "diff": case "clone": case "install":
                case "instance-new": case "instance-remove": case "scar-read": case "scar-validate": min = max = 2; break;
                case "instance-copy": case "instance-rename": case "variant-add": case "variant-copy": case "variant-remove":
                case "list-insert": case "list-remove": case "list-copy": case "list-move": min = max = 3; break;
                default: throw new ArgumentException($"Unknown command '{Name}'. See --help.");
            }
            if (Args.Length < min || Args.Length > max || Args.Any(string.IsNullOrWhiteSpace))
                throw new ArgumentException($"Invalid positional arguments for '{Name}'. See --help.");
            bool listEdit = Name.StartsWith("list-", StringComparison.Ordinal);
            bool structuralEdit = listEdit || Name.StartsWith("variant-", StringComparison.Ordinal) || Name.StartsWith("instance-", StringComparison.Ordinal);
            bool scan = Name == "search" || Name == "referrers";
            bool paged = Name == "list" || scan || Name == "scar-api" || Name == "mode-inspect";
            bool query = Name == "fields" || Name == "texts" || Name == "references" || Name == "diff" || Name == "lists" || scan;
            if (scan) Variant = "*";
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 1 + Args.Length; i < args.Length; i++)
            {
                var option = args[i];
                if (!seen.Add(option)) throw new ArgumentException("Repeated option: " + option);
                if (Name == "scar-api" && option == "--exact") { Exact = true; continue; }
                if ((Name == "apply" || Name == "install") && option == "--dry-run" || Name == "build" && option == "--preview")
                { DryRun = true; continue; }
                if (Name == "clone" && option == "--without-parent-settings") { CopyParent = false; continue; }
                if (++i >= args.Length || args[i].StartsWith("--", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(args[i]))
                    throw new ArgumentException("Missing value for " + option);
                string value = args[i];
                if (paged && option == "--offset") Offset = Number(value, 0, int.MaxValue - 500);
                else if (paged && option == "--limit") Limit = Number(value, 1, 500);
                else if (Name == "scar-api" && option == "--kind" && (value == "function" || value == "constant")) Kind = value;
                else if (Name == "scar-read" && option == "--start-line") StartLine = Number(value, 1, int.MaxValue - 200);
                else if (Name == "scar-read" && option == "--line-count") LineCount = Number(value, 1, 200);
                else if ((query || listEdit || Name == "variant-copy") && option == "--variant") Variant = value;
                else if ((query || Name == "schema" || Name == "templates" || Name == "mode-inspect") && option == "--match") Match = value;
                else if (Name == "referrers" && option == "--scope") Scope = value;
                else if (Name == "search" && option == "--value") Value = value;
                else if (Name == "search" && option == "--min") Min = Finite(value);
                else if (Name == "search" && option == "--max") Max = Finite(value);
                else if (listEdit && option == "--index" && Name != "list-insert") Index = Number(value, 0, int.MaxValue);
                else if (listEdit && option == "--to" && Name != "list-remove") To = Number(value, 0, int.MaxValue);
                else if (listEdit && option == "--expect-count") ExpectedCount = Number(value, 0, int.MaxValue);
                else if (Name == "create" && option == "--display-name") DisplayName = value;
                else if ((Name == "create" || Name == "clone" || Name == "instance-new" || Name == "instance-copy") && option == "--description") Description = value;
                else if (Name == "create" && option == "--locale") Locale = value;
                else if ((Name == "apply" || Name == "compose" || Name == "build" || Name == "clone" || structuralEdit) && option == "--out") Output = Absolute(value);
                else throw new ArgumentException($"Unknown option for '{Name}': {option}");
            }
            if (Name == "apply" && DryRun == (Output != null))
                throw new ArgumentException("Choose exactly one of --out or --dry-run.");
            if (Name == "build" && DryRun == (Output != null))
                throw new ArgumentException("Choose exactly one of --out or --preview.");
            if ((Name == "clone" || Name == "compose" || structuralEdit) && Output == null)
                throw new ArgumentException(Name + " requires --out.");
            if (listEdit && (ExpectedCount < 0 || Name != "list-insert" && Index < 0 || Name != "list-remove" && To < 0))
                throw new ArgumentException(Name + " requires --expect-count and the indices listed in --help.");
            if (Name == "search" && ((Value != null) == (Min.HasValue || Max.HasValue) || Min > Max))
                throw new ArgumentException("Choose --value or an ordered range using --min and/or --max.");
        }

        private static double Finite(string value)
        {
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) ||
                double.IsNaN(n) || double.IsInfinity(n))
                throw new ArgumentException("Expected a finite number: " + value);
            return n;
        }

        private static int Number(string text, int min, int max)
        {
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int result) || result < min || result > max)
                throw new ArgumentException($"Expected an integer between {min} and {max}: {text}");
            return result;
        }
    }
}
