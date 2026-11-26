using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace TraceBrowser
{
    // Loopback fixtures deliberately stall optional resources and finish CSS out of order.
    public static class NetworkReliabilityChecks
    {
        public static void Run(Action<string, Action> check)
        {
            check("Network shared optional-resource deadline preserves document and embedded CSS", delegate
            {
                using (var server = new Server()) using (var loader = new PageLoader(350))
                {
                    var watch = Stopwatch.StartNew();
                    using (LoadedPage page = loader.Load(server.Root + "budget", CancellationToken.None))
                    {
                        Require(watch.ElapsedMilliseconds < 2500, "Optional resources kept the document waiting beyond its shared budget.");
                        Require(String.IsNullOrEmpty(page.Error) && page.Title == "Budget page", "Optional request failure replaced a valid document.");
                        Require(page.Document.TextContent().Contains("Readable content"), "Document text was lost.");
                        Require(page.Stylesheets.Count == 1 && page.Stylesheets[0].Text.Contains("purple"), "Embedded stylesheet was lost after network deadline.");
                        Require(page.Resources.Count > 8 && ErrorCount(page) >= 8, "Skipped or timed-out optional requests lack diagnostics.");
                        Require(server.Count("/visible.png") == 0, "Images started a new budget after stylesheets exhausted the shared budget.");
                    }
                }
            });
            check("Network concurrent CSS fetch preserves DOM order despite reversed completion", delegate
            {
                using (var server = new Server()) using (var loader = new PageLoader(3000))
                using (LoadedPage page = loader.Load(server.Root + "order", CancellationToken.None))
                {
                    Require(page.Stylesheets.Count == 3, "Expected all ordered stylesheets.");
                    Require(page.Stylesheets[0].Text.Contains("red") && page.Stylesheets[1].Text.Contains("green") && page.Stylesheets[2].Text.Contains("blue"), "Network completion changed CSS cascade order.");
                    Require(server.MaximumActive >= 2, "Optional stylesheet requests were serialized.");
                    Require(server.Finished("/last.css") < server.Finished("/first.css"), "Fixture did not finish stylesheets out of order.");
                }
            });
            check("Network stalled resource body is interrupted after headers", delegate
            {
                using (var server = new Server()) using (var loader = new PageLoader(350))
                {
                    var watch = Stopwatch.StartNew();
                    using (LoadedPage page = loader.Load(server.Root + "body", CancellationToken.None))
                    {
                        Require(watch.ElapsedMilliseconds < 2500, "HTTP response body ignored the resource deadline.");
                        Require(String.IsNullOrEmpty(page.Error) && page.Title == "Body page", "Stalled image discarded the document.");
                        Require(page.Images.ContainsKey(server.Root + "stall.png") && !String.IsNullOrEmpty(page.Images[server.Root + "stall.png"].Error), "Stalled image lacks an error placeholder.");
                    }
                }
            });
            check("Network HTTP error HTML retains server explanation and status", delegate
            {
                using (var server = new Server()) using (var loader = new PageLoader())
                using (LoadedPage page = loader.Load(server.Root + "unavailable", CancellationToken.None))
                {
                    Require(page.Title == "Temporary maintenance", "Server error document title was replaced.");
                    Require(page.Source.Contains("Please try again later") && page.Document.TextContent().Contains("Please try again later"), "Server error explanation was discarded.");
                    Require(page.Error.Contains("503") && page.Resources[0].Status == 503 && page.Resources[0].Bytes > 0, "HTTP status and received bytes were lost.");
                }
            });
            check("Network hidden pixels are skipped while visible duplicates and noscript images load", delegate
            {
                using (var server = new Server()) using (var loader = new PageLoader())
                using (LoadedPage page = loader.Load(server.Root + "images", CancellationToken.None))
                {
                    Require(server.Count("/hidden.png") == 0 && server.Count("/pixel.png") == 0 && server.Count("/template.png") == 0, "Invisible image was requested.");
                    Require(server.Count("/visible.png") == 1 && server.Count("/fallback.png") == 1, "Visible or noscript image was lost or downloaded twice.");
                    Require(page.Images[server.Root + "visible.png"].Bitmap != null && page.Images[server.Root + "fallback.png"].Bitmap != null, "Visible images failed to decode.");
                }
            });
            check("Network caller cancellation during optional fetch remains navigation cancellation", delegate
            {
                using (var server = new Server()) using (var loader = new PageLoader(4000))
                using (var cancellation = new CancellationTokenSource())
                {
                    cancellation.CancelAfter(250); bool cancelled = false;
                    var watch = Stopwatch.StartNew();
                    try { using (LoadedPage page = loader.Load(server.Root + "body", cancellation.Token)) { } }
                    catch (OperationCanceledException) { cancelled = true; }
                    Require(cancelled, "Navigation cancellation was swallowed as a resource failure.");
                    Require(watch.ElapsedMilliseconds < 2500, "Cancellation waited for stalled response body.");
                }
            });
        }

        private static int ErrorCount(LoadedPage page)
        { int count = 0; foreach (ResourceRecord record in page.Resources) if (!String.IsNullOrEmpty(record.Error)) count++; return count; }
        private static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException(message); }

        private sealed class Server : IDisposable
        {
            private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            private readonly Thread accept;
            private readonly ManualResetEvent stopping = new ManualResetEvent(false);
            private readonly Dictionary<string, int> counts = new Dictionary<string, int>();
            private readonly Dictionary<string, long> finished = new Dictionary<string, long>();
            private readonly Stopwatch clock = Stopwatch.StartNew();
            private readonly byte[] png;
            private int active;
            public int MaximumActive;
            public readonly string Root;
            public Server()
            {
                using (var image = new Bitmap(20, 10)) using (var bytes = new MemoryStream())
                { image.Save(bytes, ImageFormat.Png); png = bytes.ToArray(); }
                listener.Start(); Root = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/";
                accept = new Thread(Accept); accept.IsBackground = true; accept.Start();
            }
            public int Count(string path) { lock (counts) { int result; return counts.TryGetValue(path, out result) ? result : 0; } }
            public long Finished(string path) { lock (finished) { long result; return finished.TryGetValue(path, out result) ? result : Int64.MaxValue; } }
            private void Accept()
            {
                while (!stopping.WaitOne(0))
                {
                    try
                    {
                        TcpClient connection = listener.AcceptTcpClient();
                        ThreadPool.QueueUserWorkItem(delegate { Serve(connection); });
                    }
                    catch (SocketException) { return; }
                    catch (ObjectDisposedException) { return; }
                }
            }
            private void Serve(TcpClient connection)
            {
                bool counted = false;
                try
                {
                    using (connection) using (NetworkStream stream = connection.GetStream())
                    using (var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true))
                    {
                        connection.ReceiveTimeout = 2000; connection.SendTimeout = 2000;
                        string first = reader.ReadLine(); if (String.IsNullOrEmpty(first)) return;
                        string[] parts = first.Split(' '); if (parts.Length < 2) return;
                        string path = parts[1]; Uri absolute;
                        if (Uri.TryCreate(path, UriKind.Absolute, out absolute)) path = absolute.PathAndQuery;
                        while (!String.IsNullOrEmpty(reader.ReadLine())) { }
                        lock (counts)
                        { int seen; counts.TryGetValue(path, out seen); counts[path] = seen + 1; active++; counted = true; MaximumActive = Math.Max(MaximumActive, active); }
                        Respond(stream, path);
                        lock (finished) finished[path] = clock.ElapsedMilliseconds;
                    }
                }
                catch (IOException) { }
                catch (SocketException) { }
                catch (ObjectDisposedException) { }
                finally { if (counted) lock (counts) active--; }
            }
            private void Respond(Stream stream, string path)
            {
                string type = "text/html; charset=utf-8"; int status = 200; byte[] body;
                if (path == "/budget")
                {
                    var html = new StringBuilder("<title>Budget page</title>");
                    for (int i = 0; i < 12; i++) html.Append("<link rel=stylesheet href='/slow").Append(i).Append(".css'>");
                    html.Append("<style>p{color:purple}</style><body><p>Readable content</p><img src='/visible.png'></body>");
                    body = Encoding.UTF8.GetBytes(html.ToString());
                }
                else if (path.StartsWith("/slow")) { stopping.WaitOne(3000); type = "text/css"; body = Encoding.UTF8.GetBytes("p{color:red}"); }
                else if (path == "/order") body = Encoding.UTF8.GetBytes("<link rel=stylesheet href='/first.css'><style>p{color:green}</style><link rel=stylesheet href='/last.css'><p>Order</p>");
                else if (path == "/first.css") { stopping.WaitOne(300); type = "text/css"; body = Encoding.UTF8.GetBytes("p{color:red}"); }
                else if (path == "/last.css") { type = "text/css"; body = Encoding.UTF8.GetBytes("p{color:blue}"); }
                else if (path == "/body") body = Encoding.UTF8.GetBytes("<title>Body page</title><p>Readable before images</p><img src='/stall.png'>");
                else if (path == "/stall.png")
                {
                    byte[] header = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: image/png\r\nContent-Length: 100000\r\nConnection: close\r\n\r\n");
                    stream.Write(header, 0, header.Length); stream.Write(png, 0, 10); stream.Flush(); stopping.WaitOne(5000); return;
                }
                else if (path == "/unavailable") { status = 503; body = Encoding.UTF8.GetBytes("<!doctype html><title>Temporary maintenance</title><h1>Please try again later</h1>"); }
                else if (path == "/images") body = Encoding.UTF8.GetBytes("<body><div hidden><img src='/hidden.png'></div><img width=1 height=1 src='/pixel.png'><template><img src='/template.png'></template><div style='display:none'><img src='/visible.png'></div><img src='/visible.png'><img src='/visible.png'><noscript><img src='/fallback.png'></noscript></body>");
                else { type = "image/png"; body = png; }
                byte[] response = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + (status == 200 ? " OK" : " Service Unavailable") + "\r\nContent-Type: " + type + "\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n");
                stream.Write(response, 0, response.Length); stream.Write(body, 0, body.Length); stream.Flush();
            }
            public void Dispose()
            {
                stopping.Set(); listener.Stop(); accept.Join(1000);
                // Workers observe this event immediately; leave it alive until their pending responses finish.
            }
        }
    }
}
