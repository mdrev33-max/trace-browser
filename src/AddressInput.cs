using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;

namespace TraceBrowser
{
    public enum SearchEngine { DuckDuckGoLite, Google }

    // The address field accepts both destinations and queries. Link navigation bypasses
    // this class: a broken href must never silently become a Google search.
    public static class AddressInput
    {
        public static string Resolve(string input)
        { return Resolve(input, SearchEngine.Google); }

        public static string Resolve(string input, SearchEngine engine)
        {
            string value = (input ?? "").Trim();
            if (value.Length == 0) return "trace:newtab";
            if (value.StartsWith("?")) return SearchQuery(value.Substring(1).Trim(), engine);

            if (IsFilePath(value))
            {
                try { return new Uri(Path.GetFullPath(value)).AbsoluteUri; }
                catch { return ""; }
            }

            // Brackets are required in a URL authority, but users may type a bare
            // IPv6 literal. Identify it before its first colon resembles a scheme.
            int rawHostEnd = value.IndexOfAny(new char[] { '/', '?', '#' });
            string rawHost = rawHostEnd < 0 ? value : value.Substring(0, rawHostEnd);
            IPAddress rawAddress;
            if (!rawHost.StartsWith("[") && rawHost.IndexOf(':') >= 0 &&
                IPAddress.TryParse(rawHost, out rawAddress) &&
                rawAddress.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
                return UrlTools.Normalize("http://[" + rawHost + "]" +
                    (rawHostEnd < 0 ? "" : value.Substring(rawHostEnd)));

            Match scheme = Regex.Match(value, @"^([a-zA-Z][a-zA-Z0-9+.-]*):");
            if (scheme.Success)
            {
                string name = scheme.Groups[1].Value.ToLowerInvariant();
                if (name == "http" || name == "https" || name == "file" || name == "trace")
                    return UrlTools.Normalize(value);

                // Search operators use a colon too; they are query text, not protocols.
                if (name == "site" || name == "filetype" || name == "intitle" ||
                    name == "inurl" || name == "intext" || name == "related" || name == "cache")
                    return SearchQuery(value, engine);

                if (name == "javascript" || name == "data" || name == "vbscript" ||
                    name == "ftp" || name == "mailto" || name == "about" || name == "chrome")
                    return "";

                // Preserve prose such as "css: grid" and host:port addresses. A compact
                // unknown scheme, e.g. custom:thing, is deliberately rejected.
                string rest = value.Substring(scheme.Length);
                if (!Regex.IsMatch(rest, @"^\d+([/?#].*)?$") && !ContainsWhitespace(rest))
                    return "";
            }

            if (value.StartsWith("//")) return UrlTools.Normalize(value);
            string destination;
            if (TryHostAddress(value, out destination)) return destination;
            return SearchQuery(value, engine);
        }

        public static string SearchQuery(string query, SearchEngine engine)
        {
            query = (query ?? "").Trim();
            if (query.Length == 0) return "trace:newtab";
            string endpoint = engine == SearchEngine.DuckDuckGoLite ?
                "https://lite.duckduckgo.com/lite/?q=" : "https://www.google.com/search?q=";
            return endpoint + Uri.EscapeDataString(query);
        }

        private static bool IsFilePath(string value)
        {
            // Require an explicit path form or an existing relative file. A single
            // keyword such as "cats" belongs in search, not on the filesystem or DNS.
            return Regex.IsMatch(value, @"^[a-zA-Z]:[\\/]") || value.StartsWith(@"\\") ||
                value.StartsWith("./") || value.StartsWith("../") ||
                value.StartsWith(@".\") || value.StartsWith(@"..\") ||
                value.StartsWith("/") && !value.StartsWith("//") || File.Exists(value);
        }

        private static bool TryHostAddress(string value, out string destination)
        {
            destination = "";
            int end = value.IndexOfAny(new char[] { '/', '?', '#' });
            string authority = end < 0 ? value : value.Substring(0, end);
            if (authority.Length == 0 || ContainsWhitespace(authority) || authority.IndexOf('@') >= 0)
                return false;

            Match match = Regex.Match(authority, @"^(\[[^\]]+\]|[^:]+)(?::(\d+))?$");
            if (!match.Success) return false;
            string host = match.Groups[1].Value;
            bool hasPort = match.Groups[2].Success;
            IPAddress address;
            // IPAddress also accepts a bare integer as a legacy IPv4 address.
            // An address field should search a numeric keyword such as "2026".
            bool ip = (host.IndexOf('.') >= 0 || host.IndexOf(':') >= 0) &&
                IPAddress.TryParse(host.Trim('[', ']'), out address);
            bool local = host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
            bool domain = false;
            try
            {
                string ascii = new IdnMapping().GetAscii(host).TrimEnd('.');
                // CheckHostName alone accepts a bare word; requiring a dot (or a
                // deliberate port) prevents "google" becoming https://google/.
                domain = Uri.CheckHostName(ascii) == UriHostNameType.Dns &&
                    (ascii.IndexOf('.') >= 0 || hasPort);
            }
            catch (ArgumentException) { }
            if (!ip && !local && !domain) return false;

            string scheme = ip || local ? "http://" : "https://";
            // Uri performs escaping in the URL path/query, so known hosts with spaces
            // in their path are still addresses rather than being treated as queries.
            destination = UrlTools.Normalize(scheme + value);
            return true;
        }

        private static bool ContainsWhitespace(string value)
        {
            foreach (char c in value) if (Char.IsWhiteSpace(c)) return true;
            return false;
        }
    }
}
