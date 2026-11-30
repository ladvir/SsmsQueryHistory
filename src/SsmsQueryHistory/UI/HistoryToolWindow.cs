using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Shell;

namespace SsmsQueryHistory.UI
{
    [Guid(WindowGuidString)]
    public sealed class HistoryToolWindow : ToolWindowPane
    {
        public const string WindowGuidString = "7D284537-FA8C-4CDE-9C6B-FB3B7D198AD3";
        public const string Title = "Historie dotazů";

        public HistoryToolWindow() : this(SsmsQueryHistoryPackage.Instance)
        {
        }

        public HistoryToolWindow(SsmsQueryHistoryPackage package) : base(null)
        {
            Caption = Title;
            BitmapImageMoniker = KnownMonikers.History;
            Content = new HistoryToolWindowControl(package ?? SsmsQueryHistoryPackage.Instance);
        }
    }
}
