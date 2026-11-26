using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace TraceBrowser
{
    public sealed class StoredPage
    {
        public string Url = "", Title = "";
        public DateTime VisitedUtc = DateTime.UtcNow;
    }

    // A restored tab is always a GET. POST bodies are deliberately never stored.
    public sealed class StoredTab
    {
        public string Url = "trace:newtab", Title = "New tab";
        public float ScrollY;
    }

    public sealed class BrowserState
    {
        public readonly List<StoredPage> Bookmarks = new List<StoredPage>();
        public readonly List<StoredPage> History = new List<StoredPage>();
        public readonly List<StoredTab> OpenTabs = new List<StoredTab>();
        public int ActiveTabIndex;
        public float Zoom = 1;
        public string SearchProvider = "duckduckgo";
        public bool RestoreSession;
    }

    // A small, versioned UTF-8 file. Base64 fields keep titles/newlines separate from records.
    // Atomic replacement leaves the previous complete file intact if writing fails.
    public sealed class BrowserStorage
    {
        public const int MaximumHistory = 1000, MaximumBookmarks = 500, MaximumTabs = 64;
        private const long MaximumFileBytes = 24 * 1024 * 1024;
        private readonly object gate = new object();
        public BrowserState State { get; private set; }
        public string StatePath { get; private set; }
        public string LastError { get; private set; }

        public BrowserStorage(string directory = null)
        {
            directory = directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TraceBrowser");
            StatePath = Path.Combine(Path.GetFullPath(directory), "state.tsv");
            State = new BrowserState();
            LastError = "";
        }

        public bool Load()
        {
            lock (gate)
            {
                LastError = "";
                if (!File.Exists(StatePath)) return true;
                try
                {
                    if (new FileInfo(StatePath).Length > MaximumFileBytes) throw new InvalidDataException("Saved browser state is too large.");
                    string[] lines = File.ReadAllLines(StatePath, Encoding.UTF8);
                    if (lines.Length == 0 || lines[0] != "TRACEBROWSER_STATE_1") throw new InvalidDataException("Unrecognized saved browser state.");
                    var state = new BrowserState();
                    foreach (string line in lines)
                    {
                        string[] values = line.Split('\t');
                        try
                        {
                            if (values.Length == 5 && values[0] == "S")
                            {
                                int index; float zoom;
                                if (Int32.TryParse(values[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out index)) state.ActiveTabIndex = index;
                                if (Single.TryParse(values[2], NumberStyles.Float, CultureInfo.InvariantCulture, out zoom)) state.Zoom = SafeZoom(zoom);
                                state.SearchProvider = SafeProvider(Decode(values[3])); state.RestoreSession = values[4] == "1";
                            }
                            else if (values.Length == 4 && (values[0] == "B" || values[0] == "H"))
                            {
                                string url = SafeUrl(Decode(values[1])); long ticks;
                                if (url.Length == 0 || !Int64.TryParse(values[3], out ticks) || ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks) continue;
                                var page = new StoredPage { Url = url, Title = SafeTitle(Decode(values[2])), VisitedUtc = new DateTime(ticks, DateTimeKind.Utc) };
                                List<StoredPage> list = values[0] == "B" ? state.Bookmarks : state.History;
                                int maximum = values[0] == "B" ? MaximumBookmarks : MaximumHistory;
                                if (list.Count < maximum && !Contains(list, url)) list.Add(page);
                            }
                            else if (values.Length == 4 && values[0] == "T" && state.OpenTabs.Count < MaximumTabs)
                            {
                                string url = SafeUrl(Decode(values[1])); float scroll;
                                if (url.Length == 0) continue;
                                Single.TryParse(values[3], NumberStyles.Float, CultureInfo.InvariantCulture, out scroll);
                                state.OpenTabs.Add(new StoredTab { Url = url, Title = SafeTitle(Decode(values[2])), ScrollY = SafeScroll(scroll) });
                            }
                        }
                        catch (FormatException) { /* One malformed record does not erase other bookmarks. */ }
                    }
                    state.ActiveTabIndex = Math.Max(0, Math.Min(state.ActiveTabIndex, state.OpenTabs.Count - 1));
                    State = state;
                    return true;
                }
                catch (Exception ex) { LastError = ex.Message; return false; }
            }
        }

        public bool Save()
        {
            lock (gate)
            {
                string temporary = StatePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                LastError = "";
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(StatePath));
                    var text = new StringBuilder("TRACEBROWSER_STATE_1\n");
                    text.Append("S\t").Append(Math.Max(0, Math.Min(State.ActiveTabIndex, State.OpenTabs.Count - 1))).Append('\t')
                        .Append(SafeZoom(State.Zoom).ToString("R", CultureInfo.InvariantCulture)).Append('\t')
                        .Append(Encode(SafeProvider(State.SearchProvider))).Append('\t').Append(State.RestoreSession ? "1" : "0").Append('\n');
                    AppendPages(text, "B", State.Bookmarks, MaximumBookmarks);
                    AppendPages(text, "H", State.History, MaximumHistory);
                    for (int i = 0; i < State.OpenTabs.Count && i < MaximumTabs; i++)
                    {
                        StoredTab tab = State.OpenTabs[i]; if (tab == null) continue;
                        string url = SafeUrl(tab.Url); if (url.Length == 0) continue;
                        text.Append("T\t").Append(Encode(url)).Append('\t').Append(Encode(SafeTitle(tab.Title))).Append('\t')
                            .Append(SafeScroll(tab.ScrollY).ToString("R", CultureInfo.InvariantCulture)).Append('\n');
                    }
                    byte[] bytes = Encoding.UTF8.GetBytes(text.ToString());
                    if (bytes.LongLength > MaximumFileBytes) throw new InvalidDataException("Saved browser state exceeds its size limit.");
                    using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
                    if (File.Exists(StatePath)) File.Replace(temporary, StatePath, null);
                    else File.Move(temporary, StatePath);
                    return true;
                }
                catch (Exception ex) { LastError = ex.Message; return false; }
                finally { try { if (File.Exists(temporary)) File.Delete(temporary); } catch { } }
            }
        }

        public bool IsBookmarked(string url) { lock (gate) { return Contains(State.Bookmarks, SafeUrl(url)); } }

        public bool AddBookmark(string url, string title)
        {
            lock (gate)
            {
                url = SafeUrl(url); if (url.Length == 0) return false;
                foreach (StoredPage page in State.Bookmarks) if (page.Url == url) { page.Title = SafeTitle(title); return false; }
                if (State.Bookmarks.Count >= MaximumBookmarks) return false;
                State.Bookmarks.Add(new StoredPage { Url = url, Title = SafeTitle(title) }); return true;
            }
        }

        public bool RemoveBookmark(string url)
        {
            lock (gate)
            {
                url = SafeUrl(url);
                return State.Bookmarks.RemoveAll(delegate(StoredPage page) { return page != null && page.Url == url; }) > 0;
            }
        }

        public void RecordVisit(string url, string title)
        {
            lock (gate)
            {
                url = SafeUrl(url); if (url.Length == 0) return;
                State.History.RemoveAll(delegate(StoredPage page) { return page != null && page.Url == url; });
                State.History.Insert(0, new StoredPage { Url = url, Title = SafeTitle(title), VisitedUtc = DateTime.UtcNow });
                if (State.History.Count > MaximumHistory) State.History.RemoveRange(MaximumHistory, State.History.Count - MaximumHistory);
            }
        }

        private static void AppendPages(StringBuilder text, string kind, List<StoredPage> pages, int maximum)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            int count = 0;
            foreach (StoredPage page in pages)
            {
                if (page == null) continue;
                string url = SafeUrl(page.Url); if (url.Length == 0 || !seen.Add(url)) continue;
                text.Append(kind).Append('\t').Append(Encode(url)).Append('\t').Append(Encode(SafeTitle(page.Title))).Append('\t')
                    .Append(page.VisitedUtc.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture)).Append('\n');
                if (++count >= maximum) break;
            }
        }

        private static bool Contains(List<StoredPage> pages, string url)
        { if (url.Length == 0) return false; foreach (StoredPage page in pages) if (page != null && page.Url == url) return true; return false; }
        private static string Encode(string value) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(value)); }
        private static string Decode(string value) { return Encoding.UTF8.GetString(Convert.FromBase64String(value)); }
        private static string SafeTitle(string value) { value = value ?? ""; return value.Length > 512 ? value.Substring(0, 512) : value; }
        private static string SafeProvider(string value) { return (value ?? "").Equals("google", StringComparison.OrdinalIgnoreCase) ? "google" : "duckduckgo"; }
        private static float SafeZoom(float value) { return Single.IsNaN(value) || Single.IsInfinity(value) ? 1 : Math.Max(.5f, Math.Min(2, value)); }
        private static float SafeScroll(float value) { return Single.IsNaN(value) || Single.IsInfinity(value) ? 0 : Math.Max(0, Math.Min(10000000, value)); }
        private static string SafeUrl(string value)
        {
            value = (value ?? "").Trim(); if (value.Length == 0 || value.Length > 8192) return "";
            if (value.StartsWith("trace:", StringComparison.OrdinalIgnoreCase))
            {
                string[] accepted = { "trace:newtab", "trace:welcome", "trace:about", "trace:stress", "trace:results" };
                foreach (string item in accepted) if (value.Equals(item, StringComparison.OrdinalIgnoreCase)) return item;
                return "";
            }
            Uri uri;
            return Uri.TryCreate(value, UriKind.Absolute, out uri) && (uri.Scheme == "http" || uri.Scheme == "https" || uri.Scheme == "file") && uri.AbsoluteUri.Length <= 8192 ? uri.AbsoluteUri : "";
        }
    }
}
