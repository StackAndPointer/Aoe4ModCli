using System;

namespace Aoe4ModCli
{
    internal sealed class CommandRunner : IDisposable
    {
        private readonly GameModeQueries modes = new GameModeQueries(EditorHost.Game);
        private EditorHost host;
        private TuningSession session;
        private TuningSession.Pack readPack;

        internal object Run(Command command)
        {
            object result;
            if (GameModeQueries.Handles(command.Name))
                result = modes.Run(command, GetHost);
            else if (command.Name == "build")
            {
                if (command.DryRun) CloseReadPack();
                else ReleaseAttributesForBurn();
                result = PackBuild.RunCommand(command, GetHost());
            }
            else if (command.Name == "install")
            {
                CloseReadPack();
                result = PackInstall.Run(GetHost(), command.InputPath(0), command.InputPath(1), command.DryRun);
            }
            else
            {
                result = TuningCommands.Run(command, () => OpenTuning(command.ReadProjectPath),
                    () => host.CheckNoWindow(), ReadPack);
                if (readPack == null) session.CloseMods();
            }
            host?.CheckNoWindow();
            return result;
        }

        private EditorHost GetHost()
        {
            if (host != null) return host;
            host = new EditorHost();
            host.Start();
            host.CheckNoWindow();
            return host;
        }

        private TuningSession.Pack ReadPack(string manifest)
        {
            if (readPack == null) readPack = session.Open(manifest);
            else session.CheckReadSnapshot(readPack);
            return readPack;
        }

        private TuningSession OpenTuning(string readProject)
        {
            if (session == null) session = new TuningSession(GetHost());
            if (readPack != null && !string.Equals(readPack.Manifest, readProject, StringComparison.Ordinal))
                CloseReadPack();
            return session;
        }

        private void CloseReadPack()
        {
            session?.CloseMods();
            readPack = null;
        }

        private void ReleaseAttributesForBurn()
        {
            if (session == null) return;
            readPack = null;
            session.Dispose();
            session = null;
            // The official burner may load a separate copy of the stock attribute tree.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        public void Dispose()
        {
            try { session?.Dispose(); }
            finally { host?.Dispose(); }
        }
    }
}
