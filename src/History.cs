using System;
using System.Collections.Generic;

namespace TraceBrowser
{
    public sealed class HistoryEntry
    {
        public string Url;
        public float Scroll;
        public string PostData;
        public HistoryEntry(string url, float scroll) { Url = url; Scroll = scroll; }
    }
    public sealed class NavigationHistory
    {
        public readonly List<HistoryEntry> Entries = new List<HistoryEntry>();
        public int Index { get; private set; }
        public NavigationHistory() { Index = -1; }
        public bool CanBack { get { return Index > 0; } }
        public bool CanForward { get { return Index >= 0 && Index < Entries.Count - 1; } }
        public HistoryEntry Current { get { return Index < 0 ? null : Entries[Index]; } }
        public void SaveScroll(float scroll) { if (Current != null) Current.Scroll = scroll; }
        public void Commit(string url)
        { Commit(url,null); }
        public void Commit(string url,string postData)
        {
            if (Index + 1 < Entries.Count) Entries.RemoveRange(Index + 1, Entries.Count - Index - 1);
            Entries.Add(new HistoryEntry(url, 0) { PostData=postData }); Index = Entries.Count - 1;
        }
        public HistoryEntry Back() { if (!CanBack) return null; return Entries[--Index]; }
        public HistoryEntry Forward() { if (!CanForward) return null; return Entries[++Index]; }
        public void Select(HistoryEntry entry) { int position=Entries.IndexOf(entry); if (position>=0) Index=position; }
    }
}
