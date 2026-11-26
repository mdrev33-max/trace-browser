using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TraceBrowser
{
    public static class UrlTools
    {
        public static string Normalize(string input)
        {
            string value = (input ?? "").Trim();
            if (value.Length == 0) return "trace:welcome";
            if (value.StartsWith("//")) value = "https:" + value;
            if (value.Equals("trace:welcome", StringComparison.OrdinalIgnoreCase)) return "trace:welcome";
            if (value.Equals("trace:about", StringComparison.OrdinalIgnoreCase)) return "trace:about";
            if (value.Equals("trace:stress", StringComparison.OrdinalIgnoreCase)) return "trace:stress";
            if (value.Equals("trace:newtab", StringComparison.OrdinalIgnoreCase)) return "trace:newtab";
            if (value.Equals("trace:results", StringComparison.OrdinalIgnoreCase)) return "trace:results";
            if (Path.IsPathRooted(value) && !value.StartsWith("/"))
            {
                try { return new Uri(Path.GetFullPath(value)).AbsoluteUri; } catch { return ""; }
            }
            Uri uri;
            if (Uri.TryCreate(value, UriKind.Absolute, out uri) && Supported(uri)) return uri.AbsoluteUri;
            // A colon in host:port is not necessarily a scheme; browser address bars accept it.
            if (Regex.IsMatch(value, @"^[a-zA-Z][a-zA-Z0-9+.-]*:") &&
                !Regex.IsMatch(value, @"^[^/:]+:\d+([/?#].*)?$")) return "";
            return Uri.TryCreate("https://" + value, UriKind.Absolute, out uri) &&
                (uri.Scheme == "https") && !String.IsNullOrEmpty(uri.Host) ? uri.AbsoluteUri : "";
        }

        public static string Resolve(string baseUrl, string reference)
        {
            string value = (reference ?? "").Trim();
            if (value.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) return value;
            Uri absolute;
            if (!value.StartsWith("//") && Uri.TryCreate(value, UriKind.Absolute, out absolute))
                return Supported(absolute) ? absolute.AbsoluteUri : "";
            Uri basis;
            string resolvedBase = baseUrl;
            if ((baseUrl ?? "").StartsWith("trace:", StringComparison.OrdinalIgnoreCase))
            {
                try { resolvedBase = DemoUri(baseUrl); } catch { return ""; }
            }
            if (!Uri.TryCreate(resolvedBase, UriKind.Absolute, out basis)) return "";
            // Uri.TryCreate can treat //host/path as a file UNC path on Windows.
            // Resolve protocol-relative URLs against the page scheme before absolute parsing.
            if (value.StartsWith("//"))
            {
                Uri protocolRelative;
                return Uri.TryCreate(basis.Scheme + ":" + value, UriKind.Absolute, out protocolRelative) &&
                    Supported(protocolRelative) ? protocolRelative.AbsoluteUri : "";
            }
            return Uri.TryCreate(basis, value, out absolute) && Supported(absolute) ? absolute.AbsoluteUri : "";
        }

        private static bool Supported(Uri uri)
        {
            return uri.Scheme == "http" || uri.Scheme == "https" || uri.Scheme == "file" ||
                (uri.Scheme == "trace" && (uri.OriginalString.Equals("trace:welcome", StringComparison.OrdinalIgnoreCase) ||
                 uri.OriginalString.Equals("trace:about", StringComparison.OrdinalIgnoreCase) ||
                 uri.OriginalString.Equals("trace:stress", StringComparison.OrdinalIgnoreCase) ||
                 uri.OriginalString.Equals("trace:newtab", StringComparison.OrdinalIgnoreCase) ||
                 uri.OriginalString.Equals("trace:results", StringComparison.OrdinalIgnoreCase)));
        }

        public static string DemoUri(string traceUrl)
        {
            string page = traceUrl.Equals("trace:about", StringComparison.OrdinalIgnoreCase) ? "about.html" :
                traceUrl.Equals("trace:stress", StringComparison.OrdinalIgnoreCase) ? "stress.html" :
                traceUrl.Equals("trace:newtab", StringComparison.OrdinalIgnoreCase) ? "newtab.html" :
                traceUrl.Equals("trace:results", StringComparison.OrdinalIgnoreCase) ? "search-results.html" : "index.html";
            DirectoryInfo directory = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            for (int i = 0; directory != null && i < 5; i++, directory = directory.Parent)
            {
                string candidate = Path.Combine(directory.FullName, "demo", page);
                if (File.Exists(candidate)) return new Uri(candidate).AbsoluteUri;
            }
            string local = Path.Combine(Environment.CurrentDirectory, "demo", page);
            if (File.Exists(local)) return new Uri(Path.GetFullPath(local)).AbsoluteUri;
            throw new FileNotFoundException("Bundled demonstration page was not found. Keep the demo folder next to the project.");
        }
    }

    // Transport supplies bytes. DOM construction, styles, layout and painting remain our code.
    public sealed class PageLoader : IDisposable
    {
        private readonly HttpClient client;
        private readonly CookieContainer cookies;
        private readonly PersistentCookies persistedCookies;
        private readonly ResourceCache cache = new ResourceCache();
        private readonly int optionalResourceMilliseconds;
        private const int ResourceConcurrency = 4;
        public PageLoader() : this(6000) { }
        internal PageLoader(int optionalResourceMilliseconds)
        {
            this.optionalResourceMilliseconds = Math.Max(1, optionalResourceMilliseconds);
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var handler = new HttpClientHandler();
            // Framework HttpClient reports the original request method after an
            // automatic POST-to-GET redirect. Follow redirects here so history
            // can distinguish a POST result from a POST/Redirect/GET result.
            handler.AllowAutoRedirect = false;
            handler.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            handler.UseCookies = true;
            cookies = new CookieContainer();
            persistedCookies = new PersistentCookies(cookies);
            handler.CookieContainer = cookies;
            handler.MaxConnectionsPerServer = ResourceConcurrency;
            client = new HttpClient(handler);
            client.Timeout = Timeout.InfiniteTimeSpan;
            client.DefaultRequestHeaders.UserAgent.ParseAdd("TraceBrowser/1.0 (Educational desktop browser)");
            client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-US,en;q=0.8");
        }

        public LoadedPage Load(string input, CancellationToken cancellation)
        {
            return Load(input, cancellation, null);
        }

        // A non-null payload means a URL-encoded form POST, including an empty form.
        // Only the main document receives it; referenced resources always use GET.
        public LoadedPage Load(string input, CancellationToken cancellation, string postData)
        { return Load(input, cancellation, postData, null); }
        public LoadedPage Load(string input, CancellationToken cancellation, string postData, Action<string> progress)
        {return Load(input,cancellation,postData,progress,1000);}
        public LoadedPage Load(string input, CancellationToken cancellation, string postData, Action<string> progress, float viewportWidth)
        {
            var page = new LoadedPage();
            page.Url = UrlTools.Normalize(input);
            if (String.IsNullOrEmpty(page.Url)) page.Url = input ?? "";
            page.BaseUrl = page.Url;
            try
            {
                cancellation.ThrowIfCancellationRequested();
                if (progress != null) progress("Downloading document");
                string target = postData == null && page.Url.StartsWith("trace:", StringComparison.OrdinalIgnoreCase) ? UrlTools.DemoUri(page.Url) : page.Url;
                FetchResult response = Fetch(target, "document", page, cancellation, 4 * 1024 * 1024, null, postData);
                page.Url = response.Url;
                page.BaseUrl = response.Url;
                page.FinalRequestMethod = response.FinalRequestMethod;
                page.Source = Decode(response, true);
                if (!String.IsNullOrEmpty(response.HttpError))
                {
                    // Render the server's explanation/challenge when it supplied actual HTML.
                    // A bare status string still uses our descriptive transport error page.
                    if (!Regex.IsMatch(page.Source, @"<(?:!doctype|html|head|body|title|h[1-6]|p|div)(?:\s|>)", RegexOptions.IgnoreCase))
                        throw new HttpRequestException(response.HttpError);
                    page.Error = response.HttpError + " (server response)";
                }
                page.Document = HtmlParser.Parse(page.Source);
                if (progress != null) progress("Loading stylesheets");
                foreach (Node node in page.Document.Descendants())
                {
                    if (node.Tag == "base" && !String.IsNullOrWhiteSpace(node.Attr("href")))
                    {
                        string candidate = UrlTools.Resolve(page.Url, node.Attr("href"));
                        Uri basis;
                        if (Uri.TryCreate(candidate, UriKind.Absolute, out basis) && basis.Scheme != "trace")
                        { page.BaseUrl = candidate; break; }
                    }
                }
                page.Title = "Untitled page";
                foreach (Node node in page.Document.Descendants())
                    if (node.Tag == "title") { page.Title = Regex.Replace(node.TextContent(), @"\s+", " ").Trim(); break; }
                // One shared budget prevents dozens of optional resources from keeping the
                // successfully retrieved document invisible for minutes.
                using (var resources = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                {
                    resources.CancelAfter(optionalResourceMilliseconds);
                    LoadStyles(page, resources.Token, cancellation);
                    if (progress != null) progress("Loading images");
                    LoadImages(page, resources.Token, cancellation, viewportWidth);
                }
                cancellation.ThrowIfCancellationRequested();
                persistedCookies.Save();
                return page;
            }
            catch (OperationCanceledException) { page.Dispose(); throw; }
            catch (Exception error)
            {
                page.Error = error.Message;
                page.Title = "Page could not be loaded";
                page.Source = "<!doctype html><html><head><title>Page could not be loaded</title></head><body>" +
                    "<h1>Page could not be loaded</h1><p>" + WebUtility.HtmlEncode(error.Message) + "</p>" +
                    "<p>Address: " + WebUtility.HtmlEncode(page.Url) + "</p><p><a href=\"trace:welcome\">Return to the demo</a></p></body></html>";
                page.Document = HtmlParser.Parse(page.Source);
                page.Stylesheets.Add(new CssSource("body { margin: 32px; font-family: Segoe UI; color: #293445; background-color: #f5f7fa; } h1 { color: #a73d35; font-size: 30px; } p { margin-bottom: 18px; }", "trace:error"));
                return page;
            }
        }

        private sealed class StyleJob
        {
            public CssSource Source;
            public string Address, Media;
            public ResourceRecord Record;
        }

        private void LoadStyles(LoadedPage page, CancellationToken resources, CancellationToken navigation)
        {
            int count = 0;
            var ordered = new List<StyleJob>();
            var downloads = new List<StyleJob>();
            foreach (Node node in page.Document.Descendants())
            {
                navigation.ThrowIfCancellationRequested();
                if (node.Tag == "style")
                {
                    var job = new StyleJob { Source = new CssSource(node.TextContent(), page.BaseUrl), Media = node.Attr("media") };
                    ordered.Add(job); downloads.Add(job);
                }
                else if (node.Tag == "link" && HasToken(node.Attr("rel"), "stylesheet") &&
                    !node.Attr("media").Trim().Equals("print",StringComparison.OrdinalIgnoreCase) && !String.IsNullOrWhiteSpace(node.Attr("href")))
                {
                    string address = UrlTools.Resolve(page.BaseUrl, node.Attr("href"));
                    if (++count > 32) { RecordSkipped(page, address, "stylesheet", "Stylesheet limit (32) reached."); continue; }
                    var job = new StyleJob { Address = address, Media = node.Attr("media"), Record = new ResourceRecord { Url = address, Kind = "stylesheet" } };
                    ordered.Add(job); downloads.Add(job); page.Resources.Add(job.Record);
                }
            }
            ParallelResources(downloads.Count, delegate(int index)
            {
                StyleJob job = downloads[index];
                if (resources.IsCancellationRequested) { if (job.Record != null) job.Record.Error = "Optional resource load budget reached."; return; }
                try
                {
                    if (job.Source == null)
                    {
                        FetchResult response = Fetch(job.Address, "stylesheet", page, resources, 2 * 1024 * 1024, job.Record);
                        job.Source = new CssSource(Decode(response, false), response.Url);
                    }
                    var chain = new HashSet<string>(StringComparer.Ordinal) { job.Source.Url };
                    job.Source.Text = ExpandImports(page, job.Source.Text, job.Source.Url, resources, chain, 0, ref count);
                }
                catch (OperationCanceledException) { if (job.Record != null) job.Record.Error = "Optional resource load budget reached."; }
                catch { /* Each resource keeps its error; usable document content survives. */ }
            });
            navigation.ThrowIfCancellationRequested();
            // Completion order must never alter equal-specificity CSS source order.
            foreach (StyleJob job in ordered) if (job.Source != null)
            {
                job.Source.Text = AbsoluteCssUrls(job.Source.Text, job.Source.Url);
                if (!String.IsNullOrWhiteSpace(job.Media)) job.Source.Text = "@media " + job.Media + " {\n" + job.Source.Text + "\n}";
                page.Stylesheets.Add(job.Source);
            }
        }

        private string ExpandImports(LoadedPage page, string text, string basis, CancellationToken cancellation,
            HashSet<string> chain, int depth, ref int count)
        {
            // Imports precede ordinary rules; each imported sheet owns its URL base.
            string remaining = Regex.Replace(text, @"/\*[\s\S]*?\*/", "");
            remaining = Regex.Replace(remaining, @"^\s*@charset\s+[^;]*;", "", RegexOptions.IgnoreCase);
            var before = new StringBuilder();
            while (true)
            {
                Match import = Regex.Match(remaining, @"^\s*@import\s+(?:url\(\s*(?:""([^""]*)""|'([^']*)'|([^)]*))\s*\)|""([^""]*)""|'([^']*)')\s*([^;]*);", RegexOptions.IgnoreCase);
                if (!import.Success) break;
                remaining = remaining.Substring(import.Length);
                string reference = "";
                for (int group = 1; group <= 5; group++) if (import.Groups[group].Success) { reference = import.Groups[group].Value.Trim(); break; }
                string address = UrlTools.Resolve(basis, reference), media = import.Groups[6].Value.Trim();
                if (depth >= 4 || !chain.Add(address)) { RecordSkipped(page, address, "stylesheet", "CSS import depth/cycle limit reached."); continue; }
                if (Interlocked.Increment(ref count) > 32) { RecordSkipped(page, address, "stylesheet", "Stylesheet limit (32) reached."); chain.Remove(address); continue; }
                try
                {
                    FetchResult imported = Fetch(address, "stylesheet", page, cancellation, 2 * 1024 * 1024);
                    string expanded = ExpandImports(page, Decode(imported, false), imported.Url, cancellation, chain, depth + 1, ref count);
                    if (media.Length > 0) before.Append("@media ").Append(media).Append(" {\n").Append(expanded).Append("\n}\n");
                    else before.Append(expanded).Append('\n');
                }
                catch (OperationCanceledException) { throw; }
                catch { /* Preserve the importing rules after a missing resource. */ }
                finally { chain.Remove(address); }
            }
            return before.ToString() + AbsoluteCssUrls(remaining, basis);
        }

        private static string AbsoluteCssUrls(string text, string basis)
        {
            return Regex.Replace(text, @"url\(\s*(?:""([^""]*)""|'([^']*)'|([^)]*))\s*\)", delegate(Match match)
            {
                string reference = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Value.Trim();
                string address = UrlTools.Resolve(basis, reference);
                return address.Length == 0 ? "url(\"\")" : "url(\"" + address.Replace("\\", "%5C").Replace("\"", "%22") + "\")";
            }, RegexOptions.IgnoreCase);
        }

        private sealed class ImageJob
        {
            public ImageResource Image;
            public ResourceRecord Record;
        }

        public void LoadReaderImages(LoadedPage page, CancellationToken cancellation, float viewportWidth=1000)
        {
            // Reader preparation owns a DOM/image metadata snapshot. Never transfer a
            // UI-owned Bitmap to a worker: decode detached images for this page instead.
            foreach(ImageResource image in page.Images.Values)image.Dispose();
            page.Images.Clear();
            using(var resources=CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {resources.CancelAfter(optionalResourceMilliseconds);LoadImages(page,resources.Token,cancellation,viewportWidth);}
            cancellation.ThrowIfCancellationRequested();
        }

        private void LoadImages(LoadedPage page, CancellationToken resources, CancellationToken navigation, float viewportWidth)
        {
            int count = 0;
            long totalPixels = 0;
            object pixelGate = new object();
            var jobs = new List<ImageJob>();
            var skippedAddresses = new HashSet<string>();
            var addresses = new List<string>();
            var primary=new List<string>();var variants=new List<string>();var backgrounds=new List<string>();
            foreach (Node node in page.Document.Descendants())
            {
                navigation.ThrowIfCancellationRequested();
                if (node.Tag != "img") continue;
                bool hidden=DefinitelyInvisibleImage(node);
                if(!hidden){string selected=PageImages.Source(page,node,viewportWidth);if(selected.Length>0)primary.Add(selected);}
                foreach (string address in PageImages.Addresses(page, node))
                {
                    if (hidden) { if (skippedAddresses.Add(address)) RecordSkipped(page, address, "image", "Skipped hidden or one-pixel image."); }
                    else variants.Add(address);
                }
            }
            foreach (CssSource source in page.Stylesheets)
                AddBackgroundAddresses(source.Text, source.Url, backgrounds);
            foreach (Node node in page.Document.Descendants())
                AddBackgroundAddresses(node.Attr("style"), page.BaseUrl, backgrounds);
            // Reserve a few slots for sprites/icons. Pick one actual viewport
            // candidate per image before spending spare capacity on resize variants.
            var priorityBackgrounds=new HashSet<string>(StringComparer.Ordinal);
            foreach(string background in backgrounds)if(priorityBackgrounds.Count<8 && priorityBackgrounds.Add(background))addresses.Add(background);
            addresses.AddRange(primary);
            addresses.AddRange(backgrounds);
            addresses.AddRange(variants);
            foreach (string address in addresses)
            {
                if (address.Length == 0 || page.Images.ContainsKey(address)) continue;
                var image = new ImageResource(); image.Url = address;
                page.Images[address] = image;
                if (++count > 48) { image.Error = "Image limit (48) reached."; RecordSkipped(page, address, "image", image.Error); continue; }
                var record = new ResourceRecord { Url = address, Kind = "image" };
                page.Resources.Add(record); jobs.Add(new ImageJob { Image = image, Record = record });
            }
            ParallelResources(jobs.Count, delegate(int index)
            {
                ImageJob job = jobs[index]; ImageResource image = job.Image;
                if (resources.IsCancellationRequested)
                { image.Error = job.Record.Error = "Optional resource load budget reached."; return; }
                try
                {
                    FetchResult response = Fetch(image.Url, "image", page, resources, 8 * 1024 * 1024, job.Record);
                    using (var decoded = DecodeImage(response))
                    {
                        long pixels = (long)decoded.Width * decoded.Height;
                        lock (pixelGate)
                        {
                            if (pixels > 16000000 || totalPixels + pixels > 32000000)
                                throw new InvalidDataException("Decoded image exceeds the pixel memory limit.");
                            totalPixels += pixels;
                        }
                        resources.ThrowIfCancellationRequested();
                        // Detach from stream lifetime, using the first GIF frame when animated.
                        image.Bitmap = new Bitmap(decoded.Width, decoded.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                        using (Graphics graphics = Graphics.FromImage(image.Bitmap)) graphics.DrawImage(decoded, 0, 0, decoded.Width, decoded.Height);
                        image.IntrinsicWidth = decoded.Width; image.IntrinsicHeight = decoded.Height;
                    }
                }
                catch (OperationCanceledException) { image.Error = job.Record.Error = "Optional resource load budget reached."; }
                catch (Exception error)
                {
                    image.Dispose(); image.Error = job.Record.Error = error.Message;
                }
            });
            navigation.ThrowIfCancellationRequested();
        }

        private static void AddBackgroundAddresses(string text, string basis, List<string> addresses)
        {
            int found=0;
            foreach (Match declaration in Regex.Matches(text, @"\bbackground(?:-image)?\s*:", RegexOptions.IgnoreCase))
            {
                if(++found>256)break;
                int start=declaration.Index+declaration.Length,end=start,depth=0;char quote='\0';
                for(;end<text.Length;end++)
                {
                    char c=text[end];if(quote!='\0'){if(c=='\\'&&end+1<text.Length){end++;continue;}if(c==quote)quote='\0';continue;}
                    if(c=='\''||c=='"'){quote=c;continue;}if(c=='(')depth++;else if(c==')')depth=Math.Max(0,depth-1);else if(depth==0&&(c==';'||c=='}'))break;
                }
                var style = new ComputedStyle(); style.Values["background-image"] = text.Substring(start,end-start);
                string address = PageImages.Background(style); if (address.Length > 0) addresses.Add(UrlTools.Resolve(basis, address));
            }
        }

        private static Bitmap DecodeImage(FetchResult response)
        {
            string prefix = Encoding.UTF8.GetString(response.Bytes, 0, Math.Min(response.Bytes.Length, 512));
            if (response.ContentType.Equals("image/svg+xml", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(prefix, @"<svg(?:\s|>)", RegexOptions.IgnoreCase))
                return SvgImages.Decode(response.Bytes);
            using (var stream = new MemoryStream(response.Bytes, false))
            using (var decoded = Image.FromStream(stream, false, true))
            {
                if ((long)decoded.Width * decoded.Height > 16000000) throw new InvalidDataException("Decoded image exceeds the pixel memory limit.");
                return new Bitmap(decoded);
            }
        }

        private static void ParallelResources(int count, Action<int> action)
        {
            // Synchronous framework HTTP waits must not occupy ThreadPool threads needed
            // by HTTP completion callbacks. Keep at most four dedicated workers instead.
            int cursor = -1;
            var workers = new Task[Math.Min(ResourceConcurrency, count)];
            for (int i = 0; i < workers.Length; i++) workers[i] = Task.Factory.StartNew(delegate
            {
                int index;
                while ((index = Interlocked.Increment(ref cursor)) < count) action(index);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Task.WaitAll(workers);
        }

        private static bool DefinitelyInvisibleImage(Node image)
        {
            // Avoid a guessed viewport: external media queries can change on resize.
            // These hints are independent of viewport width and cover common tracking pixels.
            for (Node node = image; node != null; node = node.Parent)
            {
                if (node.Tag == "head" || node.Tag == "template" || node.Tag == "script" || node.Attributes.ContainsKey("hidden")) return true;
                if (Regex.IsMatch(node.Attr("style"), @"(?:^|;)\s*(?:display\s*:\s*none|visibility\s*:\s*hidden)\s*(?:!important\s*)?(?:;|$)", RegexOptions.IgnoreCase)) return true;
            }
            float width = CssValues.Length(image.Attr("width"), 100, 16, -1);
            float height = CssValues.Length(image.Attr("height"), 100, 16, -1);
            return width >= 0 && width <= 1 && height >= 0 && height <= 1 && String.IsNullOrWhiteSpace(image.Attr("style"));
        }

        private static bool HasToken(string value, string token)
        {
            foreach (string part in Regex.Split(value.Trim(), @"\s+")) if (part.Equals(token, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
        private static void RecordSkipped(LoadedPage page, string address, string kind, string error)
        {
            lock (page.Resources) page.Resources.Add(new ResourceRecord { Url = address, Kind = kind, Error = error });
        }

        private sealed class FetchResult
        {
            public byte[] Bytes;
            public string Url, Charset, ContentType, HttpError;
            public string FinalRequestMethod = "GET";
        }

        private FetchResult Fetch(string address, string kind, LoadedPage page, CancellationToken cancellation, int byteLimit, ResourceRecord suppliedRecord = null, string postData = null)
        {
            var record = suppliedRecord ?? new ResourceRecord { Url = address, Kind = kind };
            if (suppliedRecord == null) lock (page.Resources) page.Resources.Add(record);
            var stopwatch = Stopwatch.StartNew();
            try
            {
                cancellation.ThrowIfCancellationRequested();
                Uri uri;
                if (!Uri.TryCreate(address, UriKind.Absolute, out uri)) throw new InvalidDataException("The resource address is invalid or uses an unsupported scheme.");
                if (postData != null && (kind != "document" || (uri.Scheme != "http" && uri.Scheme != "https")))
                    throw new InvalidDataException("Form POST requires an HTTP or HTTPS document address.");
                var result = new FetchResult { Url = address, Charset = "", ContentType = "" };
                if (uri.Scheme == "data" && kind == "image")
                {
                    int comma = address.IndexOf(',');
                    if (comma < 0 || comma > 200) throw new InvalidDataException("Malformed image data URL.");
                    string header = address.Substring(5, comma - 5);
                    string data = address.Substring(comma + 1);
                    if (data.Length > byteLimit * 3) throw new InvalidDataException("Image data URL exceeds the size limit.");
                    result.Bytes = header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase) ? Convert.FromBase64String(data) : DecodeDataBytes(data);
                    if (result.Bytes.Length > byteLimit) throw new InvalidDataException("Resource exceeds the byte limit.");
                    result.ContentType = header.Split(';')[0];
                    record.Status = 200;
                }
                else if (uri.Scheme == "file")
                {
                    using (var stream = File.OpenRead(uri.LocalPath)) result.Bytes = ReadLimited(stream, byteLimit, cancellation);
                    record.Status = 200;
                }
                else if (uri.Scheme == "http" || uri.Scheme == "https")
                {
                    ResourceCache.Entry cached;
                    if (postData == null && kind != "document" && cache.TryGet(address, out cached))
                    {
                        result.Bytes = cached.Bytes; result.Url = cached.Url; result.Charset = cached.Charset; result.ContentType = cached.ContentType;
                        record.Status = 200; record.Bytes = result.Bytes.Length; return result;
                    }
                    using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                    {
                        deadline.CancelAfter(12000);
                        using (HttpResponseMessage response = SendWithRedirects(uri, kind, postData, deadline.Token))
                        {
                                record.Status = (int)response.StatusCode;
                                result.Url = response.RequestMessage.RequestUri.AbsoluteUri;
                                result.FinalRequestMethod = response.RequestMessage.Method.Method;
                                if (!response.IsSuccessStatusCode)
                                {
                                    result.HttpError = record.Error = "HTTP " + record.Status + " " + response.ReasonPhrase;
                                    if (kind != "document") throw new HttpRequestException(result.HttpError);
                                }
                                if (response.Content.Headers.ContentLength.HasValue && response.Content.Headers.ContentLength.Value > byteLimit)
                                    throw new InvalidDataException("Resource exceeds the byte limit.");
                                if (response.Content.Headers.ContentType != null)
                                {
                                    result.Charset = response.Content.Headers.ContentType.CharSet ?? "";
                                    result.ContentType = response.Content.Headers.ContentType.MediaType ?? "";
                                }
                                using (Stream stream = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                                // Framework HTTP streams can ignore a ReadAsync token after headers.
                                // Disposing the stream also interrupts a server that stalls its body.
                                using (deadline.Token.Register(delegate { try { stream.Dispose(); } catch { } }))
                                {
                                    try { result.Bytes = ReadLimited(stream, byteLimit, deadline.Token); }
                                    catch { deadline.Token.ThrowIfCancellationRequested(); throw; }
                                }
                                if (postData == null && kind != "document" && response.StatusCode == HttpStatusCode.OK && response.Headers.CacheControl != null &&
                                    response.Headers.CacheControl.Public && !response.Headers.CacheControl.NoCache && !response.Headers.CacheControl.NoStore &&
                                    response.Headers.CacheControl.MaxAge.HasValue && response.Headers.Vary.Count == 0 && !response.Headers.Contains("Set-Cookie"))
                                {
                                    TimeSpan age = response.Headers.Age ?? TimeSpan.Zero;
                                    if(response.Headers.Date.HasValue && DateTimeOffset.UtcNow-response.Headers.Date.Value>age)age=DateTimeOffset.UtcNow-response.Headers.Date.Value;
                                    cache.Put(address, new ResourceCache.Entry { Bytes=result.Bytes, Url=result.Url, Charset=result.Charset, ContentType=result.ContentType },
                                        response.Headers.CacheControl.MaxAge.Value-age);
                                }
                        }
                    }
                }
                else throw new InvalidDataException("Unsupported resource scheme: " + uri.Scheme);
                record.Bytes = result.Bytes.Length;
                return result;
            }
            catch (OperationCanceledException)
            {
                record.Error = cancellation.IsCancellationRequested ? "Cancelled." : "Request timed out (12 seconds).";
                if (cancellation.IsCancellationRequested) throw;
                throw new IOException(record.Error);
            }
            catch (Exception error) { record.Error = error.Message; throw; }
            finally { stopwatch.Stop(); record.Milliseconds = stopwatch.ElapsedMilliseconds; }
        }

        private HttpResponseMessage SendWithRedirects(Uri uri, string kind, string postData, CancellationToken cancellation)
        {
            for (int redirects = 0; ; redirects++)
            {
                cancellation.ThrowIfCancellationRequested();
                using (var request = new HttpRequestMessage(postData == null ? HttpMethod.Get : HttpMethod.Post, uri))
                {
                    if (postData != null) request.Content = new StringContent(postData, Encoding.UTF8, "application/x-www-form-urlencoded");
                    request.Headers.Accept.ParseAdd(kind == "document" ? "text/html,application/xhtml+xml;q=0.9,*/*;q=0.5" :
                        kind == "stylesheet" ? "text/css,*/*;q=0.1" : "image/png,image/jpeg,image/gif,image/bmp,*/*;q=0.1");
                    HttpResponseMessage response = client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).GetAwaiter().GetResult();
                    IEnumerable<string> cookieHeaders;
                    if (response.Headers.TryGetValues("Set-Cookie", out cookieHeaders)) persistedCookies.Remember(uri, cookieHeaders);
                    int status = (int)response.StatusCode;
                    bool redirect = status == 301 || status == 302 || status == 303 || status == 307 || status == 308;
                    if (!redirect || response.Headers.Location == null) return response;
                    using (response)
                    {
                        if (redirects >= 10) throw new HttpRequestException("Too many redirects (limit 10).");
                        Uri next = response.Headers.Location.IsAbsoluteUri ? response.Headers.Location : new Uri(uri, response.Headers.Location);
                        if (next.Scheme != "http" && next.Scheme != "https") throw new HttpRequestException("Redirect requires an HTTP or HTTPS address.");
                        // Browser-compatible POST/Redirect/GET for 301/302/303;
                        // 307/308 explicitly preserve both method and payload.
                        if (status == 301 || status == 302 || status == 303) postData = null;
                        uri = next;
                    }
                }
            }
        }

        private static byte[] ReadLimited(Stream stream, int limit, CancellationToken cancellation)
        {
            using (var output = new MemoryStream())
            {
                byte[] buffer = new byte[16384];
                while (true)
                {
                    cancellation.ThrowIfCancellationRequested();
                    int count = stream.ReadAsync(buffer, 0, buffer.Length, cancellation).GetAwaiter().GetResult();
                    if (count == 0) break;
                    if (output.Length + count > limit) throw new InvalidDataException("Resource exceeds the byte limit (" + limit + " bytes).");
                    output.Write(buffer, 0, count);
                }
                return output.ToArray();
            }
        }

        private static byte[] DecodeDataBytes(string data)
        {
            using (var output = new MemoryStream())
            {
                for (int i = 0; i < data.Length; )
                {
                    if (data[i] == '%' && i + 2 < data.Length)
                    {
                        byte value;
                        if (!Byte.TryParse(data.Substring(i + 1, 2), System.Globalization.NumberStyles.HexNumber,
                            System.Globalization.CultureInfo.InvariantCulture, out value))
                        { output.WriteByte((byte)'%'); i++; }
                        else { output.WriteByte(value); i += 3; }
                    }
                    else
                    {
                        int end = data.IndexOf('%', i); if (end < 0) end = data.Length;
                        if (end == i) { output.WriteByte((byte)'%'); i++; continue; }
                        byte[] literal = Encoding.UTF8.GetBytes(data.Substring(i, end - i));
                        output.Write(literal, 0, literal.Length); i = end;
                    }
                }
                return output.ToArray();
            }
        }

        private static string Decode(FetchResult result, bool html)
        {
            byte[] bytes = result.Bytes;
            if (bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            if (bytes.Length >= 2 && bytes[0] == 0xff && bytes[1] == 0xfe) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
            if (bytes.Length >= 2 && bytes[0] == 0xfe && bytes[1] == 0xff) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
            string charset = result.Charset.Trim().Trim('"', '\'');
            if (charset.Length == 0 && html)
            {
                string prefix = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 4096));
                Match match = Regex.Match(prefix, @"<meta\b[^>]*?charset\s*=\s*[""']?\s*([a-zA-Z0-9_-]+)", RegexOptions.IgnoreCase);
                if (match.Success) charset = match.Groups[1].Value;
            }
            if (charset.Length > 0)
            {
                try { return Encoding.GetEncoding(charset).GetString(bytes); } catch (ArgumentException) { }
            }
            return Encoding.UTF8.GetString(bytes);
        }

        public void ClearResourceCache() { cache.Clear(); }
        public void Dispose() { persistedCookies.Save(); client.Dispose(); cache.Clear(); }
    }
}
