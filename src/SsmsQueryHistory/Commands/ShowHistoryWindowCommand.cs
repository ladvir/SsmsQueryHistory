using System;
using System.ComponentModel.Design;
using Microsoft.VisualStudio.Shell;
using SsmsQueryHistory.UI;
using Task = System.Threading.Tasks.Task;

namespace SsmsQueryHistory.Commands
{
    /// <summary>Tools → Historie dotazů (a View → Other Windows → Historie dotazů).</summary>
    internal static class ShowHistoryWindowCommand
    {
        public static async Task InitializeAsync(AsyncPackage package)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(package.DisposalToken);

            var commandService = await package.GetServiceAsync(typeof(IMenuCommandService)) as OleMenuCommandService;
            if (commandService == null)
            {
                Log.Warning("IMenuCommandService není k dispozici – příkaz menu nebude zaregistrován.");
                return;
            }

            var commandId = new CommandID(PackageIds.CommandSet, PackageIds.ShowHistoryWindowCommandId);
            commandService.AddCommand(new MenuCommand((s, e) => Execute(package), commandId));
        }

        private static void Execute(AsyncPackage package)
        {
            _ = package.JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    var window = await package.ShowToolWindowAsync(typeof(HistoryToolWindow), 0, true, package.DisposalToken);
                    if (window?.Frame == null)
                        throw new NotSupportedException("Okno historie nelze vytvořit.");
                }
                catch (Exception ex)
                {
                    Log.Error("Otevření okna historie selhalo.", ex);
                }
            });
        }
    }
}
