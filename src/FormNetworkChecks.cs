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
    // Wire-level fixtures verify that actual form transport differs from address-bar GET.
    public static class FormNetworkChecks
    {
        public static void Run(Action<string, Action> check)
        {
            check("Form POST body and content type survive 307 then 303 resolves document and GET resources", delegate
            {
                using (var server = new Server()) using (var loader = new PageLoader())
                using (LoadedPage page = loader.Load(server.Root + "submit", CancellationToken.None, "q=caf%C3%A9+%26+tea&choice=two"))
                {
                    Request first = server.Seen("/submit"), redirected = server.Seen("/keep-body");
                    Require(first.Method == "POST" && redirected.Method == "POST", "POST was converted to GET before a method-preserving redirect.");
                    Require(first.Body == "q=caf%C3%A9+%26+tea&choice=two" && first.Body == redirected.Body, "Form body changed or disappeared across 307.");
                    Require(first.ContentType.IndexOf("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) == 0 &&
                        first.ContentType.IndexOf("charset=utf-8", StringComparison.OrdinalIgnoreCase) >= 0, "POST content type/encoding was lost.");
                    Require(server.Seen("/results/index.html").Method == "GET", "303 did not follow HTTP POST/Redirect/GET semantics.");
                    Require(page.FinalRequestMethod == "GET", "POST/Redirect/GET result retained POST metadata and could resubmit on reload.");
                    Require(page.Url == server.Root + "results/index.html" && page.BaseUrl == page.Url && page.Title == "Form results", "Final redirect address/title was lost.");
                    Require(page.Stylesheets.Count == 1 && page.Stylesheets[0].Text.Contains("#123456"), "Relative stylesheet was not resolved from the final URL.");
                    Require(page.Images.ContainsKey(server.Root + "results/result.png") && page.Images[server.Root + "results/result.png"].Bitmap != null, "POST result image did not decode.");
                    Require(server.Seen("/results/result.css").Method == "GET" && server.Seen("/results/result.png").Method == "GET", "Form body/method leaked into subresource requests.");
                    Require(page.Resources.Count == 3 && page.Resources[0].Status == 200 && page.Resources[0].Bytes > 50 &&
                        page.Resources[1].Bytes > 0 && page.Resources[2].Bytes > 0, "Response/resource byte and status diagnostics were lost.");
                }
            });
            check("Empty form body still uses POST while legacy Load remains GET", delegate
            {
                using (var server = new Server()) using (var loader = new PageLoader())
                {
                    using (LoadedPage page = loader.Load(server.Root + "empty", CancellationToken.None, ""))
                        Require(String.IsNullOrEmpty(page.Error) && page.FinalRequestMethod == "POST" && server.Seen("/empty").Method == "POST" && server.Seen("/empty").Body == "", "Empty form silently became GET or lost its final POST metadata.");
                    using (LoadedPage page = loader.Load(server.Root + "ordinary", CancellationToken.None))
                        Require(String.IsNullOrEmpty(page.Error) && page.FinalRequestMethod == "GET" && server.Seen("/ordinary").Method == "GET", "Legacy document loading stopped using GET.");
                }
            });
            check("Form POST final method and body remain POST after 307", delegate
            {
                using (var server = new Server()) using (var loader = new PageLoader())
                using (LoadedPage page = loader.Load(server.Root + "preserve-post", CancellationToken.None, "q=preserved"))
                {
                    Require(page.FinalRequestMethod == "POST" && page.Url == server.Root + "post-result", "Final 307 POST metadata was converted to GET.");
                    Require(server.Seen("/post-result").Method == "POST" && server.Seen("/post-result").Body == "q=preserved", "Final 307 destination did not receive the original POST body.");
                }
            });
            check("Form POST error response preserves server HTML without exposing submitted values", delegate
            {
                using (var server = new Server()) using (var loader = new PageLoader())
                using (LoadedPage page = loader.Load(server.Root + "invalid", CancellationToken.None, "secret=not-for-logs"))
                {
                    Require(page.Title == "Validation failed" && page.Source.Contains("Please check the form"), "POST error HTML was discarded.");
                    Require(page.Resources[0].Status == 422 && page.Resources[0].Bytes > 0 && page.Error.Contains("422"), "POST error diagnostics were lost.");
                    Require(!page.Url.Contains("not-for-logs") && !page.Error.Contains("not-for-logs") && !page.Resources[0].Url.Contains("not-for-logs"), "Submitted values leaked into URL or transport diagnostics.");
                }
            });
            check("Form POST cancellation interrupts stalled document body", delegate
            {
                using (var server = new Server()) using (var loader = new PageLoader())
                using (var cancellation = new CancellationTokenSource())
                {
                    cancellation.CancelAfter(350); bool cancelled = false; var watch = Stopwatch.StartNew();
                    try { using (LoadedPage page = loader.Load(server.Root + "stall", cancellation.Token, "q=cancel")) { } }
                    catch (OperationCanceledException) { cancelled = true; }
                    Require(cancelled && watch.ElapsedMilliseconds < 2500, "POST cancellation was swallowed or waited for stalled bytes.");
                    Require(server.Seen("/stall").Method == "POST", "Cancellation fixture never received a POST request.");
                }
            });
            check("Form POST to unsupported local scheme reports error instead of reading with GET", delegate
            {
                using (var loader = new PageLoader())
                using (LoadedPage page = loader.Load("trace:newtab", CancellationToken.None, "q=test"))
                    Require(page.Error.Contains("Form POST requires an HTTP or HTTPS"), "Unsupported POST silently became a local document read.");
            });
        }

        private static void Require(bool value, string message)
        { if (!value) throw new InvalidOperationException(message); }
        private sealed class Request
        {
            public string Method, Path, ContentType = "", Body;
        }
        private sealed class Server : IDisposable
        {
            private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            private readonly ManualResetEvent stopping = new ManualResetEvent(false);
            private readonly Dictionary<string, Request> requests = new Dictionary<string, Request>();
            private readonly Thread accept;
            private readonly byte[] png;
            public readonly string Root;
            public Server()
            {
                using (var image = new Bitmap(4, 4)) using (var stream = new MemoryStream())
                { image.Save(stream, ImageFormat.Png); png = stream.ToArray(); }
                listener.Start(); Root = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/";
                accept = new Thread(Accept); accept.IsBackground = true; accept.Start();
            }
            public Request Seen(string path)
            {
                lock (requests)
                { Request result; if (!requests.TryGetValue(path, out result)) throw new InvalidOperationException("No request received for " + path); return result; }
            }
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
                try
                {
                    using (connection) using (NetworkStream stream = connection.GetStream())
                    {
                        connection.ReceiveTimeout = 2000; connection.SendTimeout = 2000;
                        var header = new StringBuilder();
                        while (header.Length < 16384)
                        {
                            int next = stream.ReadByte(); if (next < 0) return; header.Append((char)next);
                            int n = header.Length;
                            if (n >= 4 && header[n - 4] == '\r' && header[n - 3] == '\n' && header[n - 2] == '\r' && header[n - 1] == '\n') break;
                        }
                        string[] lines = header.ToString().Split(new string[] { "\r\n" }, StringSplitOptions.None);
                        string[] first = lines[0].Split(' '); if (first.Length < 2) return;
                        var request = new Request { Method = first[0], Path = first[1] };
                        Uri absolute; if (Uri.TryCreate(request.Path, UriKind.Absolute, out absolute)) request.Path = absolute.PathAndQuery;
                        int length = 0; bool expectContinue = false;
                        foreach (string line in lines)
                        {
                            int colon = line.IndexOf(':'); if (colon < 0) continue;
                            string name = line.Substring(0, colon).Trim(), value = line.Substring(colon + 1).Trim();
                            if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) Int32.TryParse(value, out length);
                            if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) request.ContentType = value;
                            if (name.Equals("Expect", StringComparison.OrdinalIgnoreCase) && value == "100-continue") expectContinue = true;
                        }
                        if (expectContinue) Write(stream, Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n"));
                        if (length < 0 || length > 65536) return;
                        byte[] body = new byte[length]; int offset = 0;
                        while (offset < body.Length)
                        { int read = stream.Read(body, offset, body.Length - offset); if (read == 0) return; offset += read; }
                        request.Body = Encoding.UTF8.GetString(body);
                        lock (requests) requests[request.Path] = request;
                        Respond(stream, request.Path);
                    }
                }
                catch (IOException) { }
                catch (SocketException) { }
                catch (ObjectDisposedException) { }
            }
            private void Respond(Stream stream, string path)
            {
                string status = "200 OK", type = "text/html; charset=utf-8", extra = "";
                byte[] body = Encoding.UTF8.GetBytes("<title>Form response</title><p>Received</p>");
                if (path == "/submit") { status = "307 Temporary Redirect"; extra = "Location: /keep-body\r\n"; body = new byte[0]; }
                else if (path == "/preserve-post") { status = "307 Temporary Redirect"; extra = "Location: /post-result\r\n"; body = new byte[0]; }
                else if (path == "/keep-body") { status = "303 See Other"; extra = "Location: /results/index.html\r\n"; body = new byte[0]; }
                else if (path == "/results/index.html") body = Encoding.UTF8.GetBytes("<title>Form results</title><link rel=stylesheet href=result.css><p>Successful form navigation</p><img src=result.png>");
                else if (path == "/results/result.css") { type = "text/css"; body = Encoding.UTF8.GetBytes("p{color:#123456}"); }
                else if (path == "/results/result.png") { type = "image/png"; body = png; }
                else if (path == "/invalid") { status = "422 Unprocessable Entity"; body = Encoding.UTF8.GetBytes("<title>Validation failed</title><h1>Please check the form</h1>"); }
                else if (path == "/stall")
                {
                    Write(stream, Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: 10000\r\nConnection: close\r\n\r\n<title>"));
                    stopping.WaitOne(5000); return;
                }
                Write(stream, Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Type: " + type + "\r\nContent-Length: " + body.Length + "\r\n" + extra + "Connection: close\r\n\r\n"));
                Write(stream, body);
            }
            private static void Write(Stream stream, byte[] bytes) { stream.Write(bytes, 0, bytes.Length); stream.Flush(); }
            public void Dispose() { stopping.Set(); listener.Stop(); accept.Join(1000); }
        }
    }
}
