using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TraceBrowser
{
    public sealed class DownloadProgress
    {
        public long BytesReceived;
        public long? TotalBytes;
        public string Url = "";
    }

    public sealed class DownloadResult
    {
        public string Url = "", Path = "", SuggestedFileName = "";
        public long BytesReceived;
    }

    // Streams an explicitly chosen HTTP(S) resource to an explicitly chosen file.
    // No execution, automatic file opening, or renderer is involved.
    public sealed class DownloadManager : IDisposable
    {
        public const long DefaultMaximumBytes = 256L * 1024 * 1024;
        private readonly HttpClient client;
        private readonly long maximumBytes;

        public DownloadManager(long maximumBytes = DefaultMaximumBytes)
        {
            if (maximumBytes <= 0) throw new ArgumentOutOfRangeException("maximumBytes");
            this.maximumBytes = maximumBytes;
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate };
            client = new HttpClient(handler);
            client.Timeout = Timeout.InfiniteTimeSpan;
            client.DefaultRequestHeaders.UserAgent.ParseAdd("TraceBrowser/1.0 (Educational desktop browser)");
        }

        public async Task<DownloadResult> DownloadAsync(string url, string path, IProgress<DownloadProgress> progress, CancellationToken cancellationToken)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
                throw new ArgumentException("Downloads require an HTTP or HTTPS URL.", "url");
            if (String.IsNullOrWhiteSpace(path)) throw new ArgumentException("Choose a destination file.", "path");
            path = System.IO.Path.GetFullPath(path);
            string temporary = path + ".trace-" + Guid.NewGuid().ToString("N") + ".part";
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeout.CancelAfter(TimeSpan.FromMinutes(5));
                CancellationToken token = timeout.Token;
                try
                {
                    for (int redirects = 0; ; redirects++)
                    {
                        token.ThrowIfCancellationRequested();
                        using (var request = new HttpRequestMessage(HttpMethod.Get, uri))
                        using (HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
                        {
                            int status = (int)response.StatusCode;
                            if (status == 301 || status == 302 || status == 303 || status == 307 || status == 308)
                            {
                                if (redirects >= 10) throw new HttpRequestException("Download exceeded 10 redirects.");
                                Uri location = response.Headers.Location;
                                if (location == null) throw new HttpRequestException("Download redirect has no destination.");
                                Uri destination = location.IsAbsoluteUri ? location : new Uri(uri, location);
                                if (destination.Scheme != "http" && destination.Scheme != "https") throw new HttpRequestException("Download redirect uses an unsupported protocol.");
                                uri = destination; continue;
                            }
                            response.EnsureSuccessStatusCode();
                            // Framework network streams do not reliably interrupt an outstanding
                            // read for a token alone. Closing the response interrupts stalled I/O.
                            using (token.Register(delegate { response.Dispose(); }))
                            {
                            long? total = response.Content.Headers.ContentLength;
                            if (total.HasValue && total.Value > maximumBytes) throw new InvalidDataException("Download exceeds the " + maximumBytes + " byte limit.");
                            string disposition = response.Content.Headers.ContentDisposition == null ? null : response.Content.Headers.ContentDisposition.ToString();
                            long received = 0;
                            Report(progress, uri.AbsoluteUri, received, total);
                            using (Stream source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                            using (var target = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                            {
                                byte[] buffer = new byte[65536];
                                while (true)
                                {
                                    int count = await source.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false);
                                    if (count == 0) break;
                                    if (received > maximumBytes - count) throw new InvalidDataException("Download exceeds the " + maximumBytes + " byte limit.");
                                    await target.WriteAsync(buffer, 0, count, token).ConfigureAwait(false);
                                    received += count; Report(progress, uri.AbsoluteUri, received, total);
                                }
                                await target.FlushAsync(token).ConfigureAwait(false); target.Flush(true);
                            }
                            // A short response must never replace an existing destination file.
                            if (total.HasValue && received != total.Value) throw new InvalidDataException("Download ended before its declared length.");
                            token.ThrowIfCancellationRequested();
                            if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
                            return new DownloadResult { Url = uri.AbsoluteUri, Path = path, SuggestedFileName = SuggestedFileName(uri.AbsoluteUri, disposition), BytesReceived = received };
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    if (!cancellationToken.IsCancellationRequested) throw new TimeoutException("Download exceeded the five-minute time limit.");
                    throw;
                }
                catch (Exception ex)
                {
                    if (cancellationToken.IsCancellationRequested) throw new OperationCanceledException("Download was canceled.", ex, cancellationToken);
                    if (timeout.IsCancellationRequested) throw new TimeoutException("Download exceeded the five-minute time limit.", ex);
                    throw;
                }
                finally { try { if (File.Exists(temporary)) File.Delete(temporary); } catch { } }
            }
        }

        private static void Report(IProgress<DownloadProgress> progress, string url, long received, long? total)
        { if (progress != null) progress.Report(new DownloadProgress { Url = url, BytesReceived = received, TotalBytes = total }); }

        public static string SuggestedFileName(string url, string contentDisposition = null)
        {
            string value = ""; ContentDispositionHeaderValue disposition;
            if (!String.IsNullOrEmpty(contentDisposition) && ContentDispositionHeaderValue.TryParse(contentDisposition, out disposition))
                value = String.IsNullOrEmpty(disposition.FileNameStar) ? disposition.FileName : disposition.FileNameStar;
            if (String.IsNullOrWhiteSpace(value))
            {
                Uri uri; if (Uri.TryCreate(url, UriKind.Absolute, out uri)) value = uri.AbsolutePath;
            }
            value = (value ?? "").Trim('"', '\'', ' ');
            try { value = Uri.UnescapeDataString(value); } catch { }
            value = value.Replace('\\', '/'); int slash = value.LastIndexOf('/'); if (slash >= 0) value = value.Substring(slash + 1);
            var clean = new StringBuilder();
            foreach (char character in value)
            {
                if (character < 32 || Array.IndexOf(System.IO.Path.GetInvalidFileNameChars(), character) >= 0) clean.Append('_');
                else clean.Append(character);
            }
            value = clean.ToString().Trim('.', ' ');
            if (value.Length > 120) value = value.Substring(0, 120).TrimEnd('.', ' ');
            if (value.Length == 0) value = "download.bin";
            string stem = value.Split('.')[0].ToUpperInvariant();
            if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL" ||
                (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && stem[3] >= '1' && stem[3] <= '9')) value = "_" + value;
            return value;
        }

        public void Dispose() { client.Dispose(); }
    }
}
