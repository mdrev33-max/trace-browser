using System.Threading;

namespace TraceBrowser
{
    // A tab owns navigation state and fetched resources. Only its displayed
    // geometry is recreated when it becomes the shared viewport's active page.
    public sealed class BrowserTab
    {
        public readonly NavigationHistory History = new NavigationHistory();
        public BrowserTab Opener;
        public long LastActivated;
        public LoadedPage Page;
        public PreparedPage Prepared;
        public System.DateTime LoadStartedUtc;
        public bool PendingAddHistory;
        public float PendingRestoreScroll;
        public string PendingPostData;
        public string LoadingStage = "Connecting";
        public HistoryEntry DisplayedEntry;
        public CancellationTokenSource Cancellation;
        public int Generation;
        public bool Loading, Closed;
        public float Scroll;
        public string Address = "", Query = "", SearchDraft = "", PendingUrl = "", Failure = "";
        public string RestoredTitle = "";
        public string Title
        {
            get
            {
                if (Page == null) return Loading ? "Loading..." : System.String.IsNullOrEmpty(RestoredTitle) ? "New Tab" : RestoredTitle;
                if ((Page.Url ?? "").EndsWith("/newtab.html", System.StringComparison.OrdinalIgnoreCase)) return "New Tab";
                return System.String.IsNullOrEmpty(Page.Title) ? "Untitled" : Page.Title;
            }
        }
    }
}
