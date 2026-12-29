using System;
using System.IO;
using System.Linq;

namespace Aoe4ModCli
{
    internal static class TuningCommands
    {
        internal static object Run(Command cmd, Func<TuningSession> openSession, Action checkNoWindow,
            Func<string, TuningSession.Pack> readPack)
        {
            string path(int i) => cmd.InputPath(i);
            var plan = cmd.Name == "apply" ? EditPlan.Parse(path(1)) : null;
            var composition = cmd.Name == "compose" ? CompositionPlan.Parse(path(1)) : null;
            var session = openSession();
            TuningSession.Pack read(int i) => readPack(path(i));
            TuningSession.Pack optional() => cmd.Args.Length == 2 ? read(1) : null;
            switch (cmd.Name)
            {
                case "probe":
                    return new { ok = true, game = EditorHost.Game, stock_instances = session.StockCount(), process_id = System.Diagnostics.Process.GetCurrentProcess().Id, window_count = 0 };
                case "inspect":
                    return session.Inspect(read(0));
                case "list":
                    return session.List(cmd.Args[0], optional(), cmd.Offset, cmd.Limit);
                case "templates":
                    return session.Templates(cmd.Match);
                case "schema":
                    return session.Schema(cmd.Args[0], cmd.Match);
                case "search":
                case "referrers":
                    return session.Search(cmd, optional());
                case "fields":
                    return session.Fields(cmd.Args[0], optional(), cmd.Variant, cmd.Match);
                case "texts":
                    return session.LocalizedFields(cmd.Args[0], optional(), cmd.Variant, cmd.Match);
                case "describe":
                    return session.Describe(cmd.Args[0], optional());
                case "references":
                    return session.References(cmd.Args[0], optional(), cmd.Variant, cmd.Match);
                case "lists":
                    return session.Lists(cmd.Args[0], optional(), cmd.Variant, cmd.Match);
                case "diff":
                    return session.Diff(cmd.Args[0], read(1), cmd.Variant, cmd.Match);
                case "clone":
                    return SaveCopy(cmd, session, checkNoWindow,
                        pack => session.CloneOverride(pack, cmd.Args[1], cmd.CopyParent, cmd.Description));
                case "instance-new": case "instance-copy": case "instance-rename": case "instance-remove":
                    return SaveCopy(cmd, session, checkNoWindow,
                        pack => session.EditInstance(pack, cmd.Name, cmd.Args[1], cmd.Args.ElementAtOrDefault(2), cmd.Description));
                case "variant-add": case "variant-copy": case "variant-remove":
                    return SaveCopy(cmd, session, checkNoWindow,
                        pack => session.EditVariant(pack, cmd.Name, cmd.Args[1], cmd.Args[2], cmd.Variant));
                case "list-insert": case "list-remove": case "list-copy": case "list-move":
                    return SaveCopy(cmd, session, checkNoWindow,
                        pack => session.EditList(pack, cmd.Name, cmd.Args[1], cmd.Variant, cmd.Args[2], cmd.Index, cmd.To, cmd.ExpectedCount));
                case "create":
                    return ProjectOutput.Publish(path(0), null, stage =>
                    {
                        var pack = session.Create(stage, cmd.Args[1], cmd.DisplayName, cmd.Description, cmd.Locale);
                        session.SaveAndReopen(pack);
                        session.CloseMods();
                        checkNoWindow();
                        return new { project = Path.Combine(path(0), Path.GetFileName(pack.Manifest)), overlay_id = pack.Id };
                    });
                case "apply":
                    if (cmd.DryRun)
                        return new { dry_run = true, changes = session.Apply(read(0), plan, true) };
                    return EditCopy(cmd, session, checkNoWindow, pack => session.Apply(pack, plan, false),
                        (project, changes) => new { dry_run = false, project, changes });
                case "compose":
                    return SaveCopy(cmd, session, checkNoWindow, pack => session.Compose(pack, composition));
                default:
                    throw new ArgumentException("Unknown command.");
            }
        }

        private static object SaveCopy(Command cmd, TuningSession session, Action checkNoWindow,
            Func<TuningSession.Pack, object> edit) =>
            EditCopy(cmd, session, checkNoWindow, edit, (project, change) => new { project, change });

        private static object EditCopy(Command cmd, TuningSession session, Action checkNoWindow,
            Func<TuningSession.Pack, object> edit, Func<string, object, object> result)
        {
            var source = ProjectOutput.ReadManifest(cmd.InputPath(0));
            var name = Path.GetFileName(source);
            return ProjectOutput.Publish(cmd.Output, Path.GetDirectoryName(source), stage =>
            {
                var change = edit(session.Open(Path.Combine(stage, name)));
                session.CloseMods();
                checkNoWindow();
                return result(Path.Combine(cmd.Output, name), change);
            });
        }
    }
}
