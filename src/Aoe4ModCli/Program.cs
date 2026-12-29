using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;

namespace Aoe4ModCli
{
    internal static class Program
    {
        private const string Usage = @"Aoe4ModCli (Windows x64)
  probe
  inspect <project.aoe4mod>
  list <substring> [<project.aoe4mod>] [--offset N] [--limit N]
  templates [--match TEXT]
  schema <template> [--match TEXT]
  search <instance-substring|*> [<project.aoe4mod>] [--match FIELD] [--variant NAME|*] [--offset N] [--limit N]
         (--value TEXT | --min NUMBER [--max NUMBER] | --max NUMBER)
  fields <instance> [<project.aoe4mod>] [--variant NAME] [--match TEXT]
  texts <instance> [<project.aoe4mod>] [--variant NAME] [--match TEXT]
  describe <instance> [<project.aoe4mod>]
  references <instance> [<project.aoe4mod>] [--variant NAME] [--match TEXT]
  referrers <instance> [<project.aoe4mod>] [--scope INSTANCE-SUBSTRING] [--match FIELD] [--variant NAME|*] [--offset N] [--limit N]
  lists <instance> [<project.aoe4mod>] [--variant NAME] [--match TEXT]
  diff <instance> <project.aoe4mod> [--variant NAME] [--match TEXT]
  create <output-directory> <name> [--display-name TEXT] [--description TEXT] [--locale NAME]
  clone <project.aoe4mod> <stock-instance> --out <new-directory> [--description TEXT] [--without-parent-settings]
  instance-new|instance-remove <project.aoe4mod> <instance> --out <new-directory>
  instance-copy|instance-rename <project.aoe4mod> <instance> <new-instance> --out <new-directory>
  variant-add|variant-remove <project.aoe4mod> <instance> <variant> --out <new-directory>
  variant-copy <project.aoe4mod> <instance> <new-variant> [--variant SOURCE] --out <new-directory>
  list-insert <project.aoe4mod> <instance> <list-field> --to N --expect-count N --out <new-directory>
  list-remove <project.aoe4mod> <instance> <list-field> --index N --expect-count N --out <new-directory>
  list-copy|list-move <project.aoe4mod> <instance> <list-field> --index N --to N --expect-count N --out <new-directory>
  build <project.aoe4mod> --out <new-directory>
  build <project.aoe4mod> --preview
  install <project.aoe4mod> <archive.sga> [--dry-run]
  scar-api <name-or-substring> [--exact] [--kind function|constant] [--offset N] [--limit N]
  mode-inspect <project.aoe4mod> [--match PATH] [--offset N] [--limit N]
  scar-read <project.aoe4mod> <asset-relative.scar|.lua> [--start-line N] [--line-count N]
  scar-validate <project.aoe4mod> <asset-relative.scar|.lua>
  apply <source.aoe4mod> <plan.json> --out <new-directory>
  apply <source.aoe4mod> <plan.json> --dry-run
  compose <source.aoe4mod> <composition.json> --out <new-directory>
  batch <commands.json>

Put the executable beside the installed EssenceEditor.exe. Relative input paths
are resolved from your shell location. Successful commands write JSON to stdout.";

        internal static void Stage(string name) => Console.Error.WriteLine("[aoe4mod] " + name);
        [STAThread]
        private static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            if (args.Length == 0 || args.SequenceEqual(new[] { "--help" }))
            {
                Console.WriteLine(Usage);
                return 0;
            }
            try
            {
                var cmd = new Command(args);
                var children = cmd.Name == "batch" ? BatchRequest.Read(cmd.InputPath(0)) : null;
                object result = null;
                using (var runner = new CommandRunner())
                {
                    if (children == null) result = runner.Run(cmd);
                    else
                    {
                        for (int i = 0; i < children.Length; i++)
                        {
                            var child = children[i];
                            var row = runner.Run(child);
                            Console.WriteLine(JsonDocument.Serializer.Serialize(new { index = i, command = child.Name, result = row }));
                            Console.Out.Flush();
                        }
                    }
                }
                if (children == null) Console.WriteLine(JsonDocument.Serializer.Serialize(result));
                return 0;
            }
            catch (Exception error)
            {
                while (error is TargetInvocationException && error.InnerException != null) error = error.InnerException;
                Stage(error.GetType().Name + ": " + error.Message);
                if (Environment.GetEnvironmentVariable("AOE4_MOD_TRACE") == "1" ||
                    Environment.GetEnvironmentVariable("AOE4_TUNING_TRACE") == "1") Stage(error.ToString());
                return error is ArgumentException ? 2 : 1;
            }
        }
    }
}
