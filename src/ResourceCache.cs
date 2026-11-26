using System;
using System.Collections.Generic;

namespace TraceBrowser
{
    // Fresh, explicitly public GET resource responses only. Documents and POSTs
    // always hit the network; this is a bounded session cache, not a disk cache.
    internal sealed class ResourceCache
    {
        internal sealed class Entry
        {
            public byte[] Bytes;
            public string Url, Charset, ContentType;
            internal DateTime Expires, Used;
        }
        private const int ByteLimit = 16 * 1024 * 1024, EntryLimit = 128;
        private readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        private long bytes;
        public bool TryGet(string address, out Entry entry)
        {
            lock(entries)
            {
                if(!entries.TryGetValue(address,out entry))return false;
                if(entry.Expires<=DateTime.UtcNow){bytes-=entry.Bytes.Length;entries.Remove(address);entry=null;return false;}
                entry.Used=DateTime.UtcNow;return true;
            }
        }
        public void Put(string address, Entry entry, TimeSpan lifetime)
        {
            if(entry.Bytes==null||entry.Bytes.Length>ByteLimit||lifetime<=TimeSpan.Zero)return;
            lock(entries)
            {
                Entry old;if(entries.TryGetValue(address,out old)){bytes-=old.Bytes.Length;entries.Remove(address);}
                while(entries.Count>=EntryLimit||bytes+entry.Bytes.Length>ByteLimit)
                {
                    string key=null;DateTime oldest=DateTime.MaxValue;
                    foreach(var pair in entries)if(pair.Value.Used<oldest){oldest=pair.Value.Used;key=pair.Key;}
                    if(key==null)break;bytes-=entries[key].Bytes.Length;entries.Remove(key);
                }
                entry.Used=DateTime.UtcNow;entry.Expires=entry.Used.AddSeconds(Math.Min(86400,lifetime.TotalSeconds));entries[address]=entry;bytes+=entry.Bytes.Length;
            }
        }
        public void Clear(){lock(entries){entries.Clear();bytes=0;}}
    }
}
