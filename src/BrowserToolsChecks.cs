using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace TraceBrowser
{
    public static class BrowserToolsChecks
    {
        public static void Run(Action<string, Action> check)
        {
            check("Persistent bookmarks, history, GET tabs and settings round trip UTF-8", delegate
            {
                WithDirectory(delegate(string directory)
                {
                    var store = new BrowserStorage(directory); Require(store.Load(), "Empty storage did not load");
                    store.AddBookmark("https://example.test/Case#one", "Greek α\tTab\nLine");
                    store.RecordVisit("https://example.test/Case", "Case"); store.RecordVisit("https://example.test/case", "case");
                    store.State.OpenTabs.Add(new StoredTab { Url = "trace:newtab", Title = "New", ScrollY = 123 });
                    store.State.OpenTabs.Add(new StoredTab { Url = "https://example.test/", Title = "Home", ScrollY = 500 });
                    store.State.ActiveTabIndex = 1; store.State.Zoom = 1.5f; store.State.RestoreSession = true;
                    Require(store.Save(), "Save failed: " + store.LastError);
                    var loaded = new BrowserStorage(directory); Require(loaded.Load(), "Reload failed: " + loaded.LastError);
                    Require(loaded.State.Bookmarks.Count == 1 && loaded.State.Bookmarks[0].Title == "Greek α\tTab\nLine", "Title was not preserved");
                    Require(loaded.State.History.Count == 2 && loaded.State.History[0].Url.EndsWith("/case"), "URL path case or newest-first ordering lost");
                    Require(loaded.State.OpenTabs.Count == 2 && loaded.State.OpenTabs[1].ScrollY == 500 && loaded.State.ActiveTabIndex == 1, "Tab session lost");
                    Require(loaded.State.Zoom == 1.5f && loaded.State.RestoreSession, "Settings lost");
                    Require(File.ReadAllText(store.StatePath).IndexOf("PostData", StringComparison.Ordinal) < 0, "POST body persistence introduced");
                    Require(loaded.RemoveBookmark("https://example.test/Case#one") && !loaded.IsBookmarked("https://example.test/Case#one"), "Bookmark removal failed");
                });
            });
            check("History/bookmarks are bounded, reject script URLs and deduplicate visits", delegate
            {
                WithDirectory(delegate(string directory)
                {
                    var store = new BrowserStorage(directory);
                    Require(!store.AddBookmark("javascript:alert(1)", "Bad"), "Unsafe bookmark accepted");
                    for (int i = 0; i < BrowserStorage.MaximumHistory + 12; i++) store.RecordVisit("https://example.test/" + i, "Page " + i);
                    store.RecordVisit("https://example.test/1011", "Newest");
                    Require(store.State.History.Count == BrowserStorage.MaximumHistory && store.State.History[0].Title == "Newest", "History bound/dedup failed");
                    for (int i = 0; i < BrowserStorage.MaximumBookmarks + 12; i++) store.AddBookmark("https://example.test/" + i, "Page " + i);
                    Require(store.State.Bookmarks.Count == BrowserStorage.MaximumBookmarks, "Bookmarks were not bounded");
                    store.State.Zoom = Single.NaN; store.State.ActiveTabIndex = 999;
                    Require(store.Save(), "Bounded storage failed"); var other = new BrowserStorage(directory); Require(other.Load(), "Bounded storage reload failed");
                    Require(other.State.Zoom == 1 && other.State.ActiveTabIndex == 0 && other.State.History.Count == BrowserStorage.MaximumHistory, "Invalid settings not normalized");
                });
            });
            check("Malformed saved records recover without overwriting a good in-memory state", delegate
            {
                WithDirectory(delegate(string directory)
                {
                    var store = new BrowserStorage(directory); store.AddBookmark("https://example.test/", "Keep"); Require(store.Save(), "Initial save failed");
                    File.AppendAllText(store.StatePath, "B\t%%%bad%%%\t%%%\t1\nT\t%%%\t%%%\t0\n");
                    var loaded = new BrowserStorage(directory); Require(loaded.Load() && loaded.State.Bookmarks.Count == 1, "Bad record erased valid bookmarks");
                    File.WriteAllText(store.StatePath, "FUTURE_STATE_VERSION\n");
                    Require(!loaded.Load() && loaded.LastError.Length > 0 && loaded.State.Bookmarks.Count == 1, "Corrupt file erased current state");
                });
            });
            check("Atomic saves preserve the previous state on replacement failure", delegate
            {
                WithDirectory(delegate(string directory)
                {
                    var store = new BrowserStorage(directory); store.AddBookmark("https://example.test/", "Before"); Require(store.Save(), "First save failed");
                    string before = File.ReadAllText(store.StatePath); store.AddBookmark("https://example.test/after", "After");
                    using (var locked = new FileStream(store.StatePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                        Require(!store.Save(), "Replacement unexpectedly succeeded while target denied delete access");
                    Require(File.ReadAllText(store.StatePath) == before && Directory.GetFiles(directory, "*.tmp").Length == 0, "Failed save damaged original or left temp files");
                    Require(store.Save(), "Replacement did not recover after unlocking");
                });
            });
            check("Download filenames handle traversal, reserved names and UTF-8 disposition", delegate
            {
                Require(DownloadManager.SuggestedFileName("https://example.test/a/b%20c.txt") == "b c.txt", "URL filename decoding failed");
                Require(DownloadManager.SuggestedFileName("https://example.test/", "attachment; filename=\"../../CON.txt\"") == "_CON.txt", "Reserved/path filename unsafe");
                Require(DownloadManager.SuggestedFileName("https://example.test/", "attachment; filename*=UTF-8''caf%C3%A9.txt") == "café.txt", "UTF-8 disposition lost");
                Require(DownloadManager.SuggestedFileName("https://example.test/") == "download.bin", "Empty path did not get fallback");
            });
            check("Downloads follow relative redirects and atomically replace chosen file", delegate
            {
                WithDirectory(delegate(string directory)
                {
                    using (var server = new DownloadFixture()) using (var manager = new DownloadManager())
                    {
                        string path = Path.Combine(directory, "chosen.txt"); File.WriteAllText(path, "OLD");
                        var progress = new CaptureProgress();
                        DownloadResult result = manager.DownloadAsync(server.Url + "redirect", path, progress, CancellationToken.None).GetAwaiter().GetResult();
                        Require(File.ReadAllText(path) == "download content" && result.BytesReceived == 16 && result.Url.EndsWith("/payload"), "Redirect/content download failed");
                        Require(result.SuggestedFileName == "payload.txt" && progress.Bytes == 16 && progress.Total == 16, "Metadata/progress incorrect");
                        Require(Directory.GetFiles(directory, "*.part").Length == 0, "Download left partial files");
                    }
                });
            });
            check("Downloads enforce declared/streamed limits and preserve existing destination", delegate
            {
                WithDirectory(delegate(string directory)
                {
                    using (var server = new DownloadFixture()) using (var manager = new DownloadManager(128))
                    {
                        string path = Path.Combine(directory, "chosen.txt"); File.WriteAllText(path, "KEEP");
                        foreach (string route in new[] { "large", "stream" })
                        {
                            bool failed = false; try { manager.DownloadAsync(server.Url + route, path, null, CancellationToken.None).GetAwaiter().GetResult(); } catch (InvalidDataException) { failed = true; }
                            Require(failed && File.ReadAllText(path) == "KEEP", "Oversize download replaced destination: " + route);
                        }
                        Require(Directory.GetFiles(directory, "*.part").Length == 0, "Oversize download left partials");
                    }
                });
            });
            check("Download cancellation and redirect loops clean partial data", delegate
            {
                WithDirectory(delegate(string directory)
                {
                    using (var server = new DownloadFixture()) using (var manager = new DownloadManager()) using (var cancel = new CancellationTokenSource())
                    {
                        string path = Path.Combine(directory, "chosen.txt"); File.WriteAllText(path, "KEEP"); cancel.Cancel();
                        bool canceled = false; try { manager.DownloadAsync(server.Url + "payload", path, null, cancel.Token).GetAwaiter().GetResult(); } catch (OperationCanceledException) { canceled = true; }
                        Require(canceled && File.ReadAllText(path) == "KEEP", "Canceled download changed destination");
                        bool failed = false; try { manager.DownloadAsync(server.Url + "loop", path, null, CancellationToken.None).GetAwaiter().GetResult(); } catch (System.Net.Http.HttpRequestException) { failed = true; }
                        Require(failed && File.ReadAllText(path) == "KEEP" && Directory.GetFiles(directory, "*.part").Length == 0, "Redirect loop was unbounded or damaged file");
                    }
                });
            });
            check("In-progress downloads cancel stalled reads and reject truncated responses", delegate
            {
                WithDirectory(delegate(string directory)
                {
                    using (var server = new DownloadFixture()) using (var manager = new DownloadManager()) using (var cancel = new CancellationTokenSource())
                    {
                        string path = Path.Combine(directory, "chosen.txt"); File.WriteAllText(path, "KEEP");
                        var progress = new CancelAfterHeaders(cancel);
                        bool canceled = false;
                        try { manager.DownloadAsync(server.Url + "slow", path, progress, cancel.Token).GetAwaiter().GetResult(); } catch (OperationCanceledException) { canceled = true; }
                        Require(canceled && progress.Started && File.ReadAllText(path) == "KEEP", "Active stalled download did not cancel safely");
                        bool failed = false;
                        try { manager.DownloadAsync(server.Url + "short", path, null, CancellationToken.None).GetAwaiter().GetResult(); } catch (Exception) { failed = true; }
                        Require(failed && File.ReadAllText(path) == "KEEP" && Directory.GetFiles(directory, "*.part").Length == 0, "Truncated response replaced destination");
                    }
                });
            });
        }

        private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        private static void WithDirectory(Action<string> action)
        {
            string directory = Path.Combine(Path.GetTempPath(), "TraceBrowserTools-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try { action(directory); }
            finally { try { Directory.Delete(directory, true); } catch { } }
        }
        private sealed class CaptureProgress : IProgress<DownloadProgress>
        {
            public long Bytes; public long? Total;
            public void Report(DownloadProgress value) { Bytes = value.BytesReceived; Total = value.TotalBytes; }
        }
        private sealed class CancelAfterHeaders : IProgress<DownloadProgress>
        {
            private readonly CancellationTokenSource cancellation;
            public bool Started;
            public CancelAfterHeaders(CancellationTokenSource cancellation) { this.cancellation = cancellation; }
            public void Report(DownloadProgress value) { if (!Started) { Started = true; cancellation.CancelAfter(75); } }
        }
        private sealed class DownloadFixture : IDisposable
        {
            private readonly TcpListener listener;
            private readonly Thread worker;
            public readonly string Url;
            public DownloadFixture()
            {
                listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
                Url = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/";
                worker = new Thread(Serve) { IsBackground = true }; worker.Start();
            }
            private void Serve()
            {
                while (true)
                {
                    try
                    {
                        using (TcpClient connection = listener.AcceptTcpClient())
                        using (NetworkStream stream = connection.GetStream())
                        {
                            connection.ReceiveTimeout = 3000;
                            var header = new StringBuilder(); byte[] one = new byte[1];
                            while (header.Length < 16384 && stream.Read(one, 0, 1) == 1)
                            { header.Append((char)one[0]); if (header.ToString().EndsWith("\r\n\r\n")) break; }
                            string route = header.ToString().Split(' ')[1];
                            string response;
                            if (route == "/redirect" || route == "/loop") response = "HTTP/1.1 302 Found\r\nLocation: " + (route == "/loop" ? "/loop" : "/payload") + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
                            else if (route == "/large") response = "HTTP/1.1 200 OK\r\nContent-Length: 4096\r\nConnection: close\r\n\r\n" + new string('x', 4096);
                            else if (route == "/stream") response = "HTTP/1.1 200 OK\r\nConnection: close\r\n\r\n" + new string('x', 4096);
                            else if (route == "/short") response = "HTTP/1.1 200 OK\r\nContent-Length: 4096\r\nConnection: close\r\n\r\nshort";
                            else if (route == "/slow")
                            {
                                byte[] initial = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 4096\r\nConnection: close\r\n\r\n");
                                stream.Write(initial, 0, initial.Length); stream.Flush(); Thread.Sleep(250);
                                continue;
                            }
                            else response = "HTTP/1.1 200 OK\r\nContent-Length: 16\r\nContent-Disposition: attachment; filename=payload.txt\r\nConnection: close\r\n\r\ndownload content";
                            byte[] bytes = Encoding.ASCII.GetBytes(response); stream.Write(bytes, 0, bytes.Length);
                        }
                    }
                    catch (SocketException) { return; }
                    catch (ObjectDisposedException) { return; }
                    catch (IOException) { }
                }
            }
            public void Dispose() { listener.Stop(); worker.Join(1000); }
        }
    }
}
