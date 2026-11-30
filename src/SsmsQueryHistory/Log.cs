using System;
using System.Diagnostics;
using Microsoft.VisualStudio.Shell;

namespace SsmsQueryHistory
{
    /// <summary>
    /// Zápis do ActivityLogu SSMS (spuštění se /log) a do Debug výstupu.
    /// Chyby rozšíření nesmí nikdy shodit SSMS, proto se jen logují.
    /// </summary>
    internal static class Log
    {
        private const string Source = "SsmsQueryHistory";

        public static void Warning(string message)
        {
            Debug.WriteLine(Source + ": " + message);
            ActivityLog.TryLogWarning(Source, message);
        }

        public static void Error(string message, Exception ex)
        {
            var text = message + (ex != null ? Environment.NewLine + ex : string.Empty);
            Debug.WriteLine(Source + ": " + text);
            ActivityLog.TryLogError(Source, text);
        }
    }
}
