using System;

namespace TraceBrowser
{
    // Search result URLs sometimes route through DuckDuckGo's tracking redirect.
    // The destination is already supplied by the result page, so resolve it once
    // rather than depending on an extra remote service to reach the actual page.
    public static class NavigationUrls
    {
        public static string ResolveLink(string baseUrl, string href)
        {
            string resolved = UrlTools.Resolve(baseUrl, href);
            // Uri canonicalization escapes a literal malformed percent sign.
            // Check the original reference before that can hide bad encoding.
            if (!ValidPercentEscapes(href ?? "")) return resolved;
            Uri redirect;
            if (!Uri.TryCreate(resolved, UriKind.Absolute, out redirect) ||
                (redirect.Scheme != "http" && redirect.Scheme != "https") ||
                !KnownSearchHost(redirect.DnsSafeHost) || redirect.AbsolutePath != "/l/" ||
                !String.IsNullOrEmpty(redirect.UserInfo)) return resolved;

            string encoded = null;
            foreach (string parameter in redirect.Query.TrimStart('?').Split('&'))
            {
                int equals = parameter.IndexOf('=');
                string name = equals < 0 ? parameter : parameter.Substring(0, equals);
                if (!name.Equals("uddg", StringComparison.OrdinalIgnoreCase)) continue;
                // Ambiguous duplicate destinations stay ordinary remote links.
                if (encoded != null) return resolved;
                encoded = equals < 0 ? "" : parameter.Substring(equals + 1);
            }
            if (String.IsNullOrEmpty(encoded) || !ValidPercentEscapes(encoded)) return resolved;

            string decoded;
            try { decoded = Uri.UnescapeDataString(encoded.Replace('+', ' ')); }
            catch (UriFormatException) { return resolved; }
            // Exactly one decode preserves the destination's own percent-escaped
            // query/path. Never turn a supplied file/script/relative URL into a
            // different kind of navigation or accept hidden control characters.
            if (decoded != decoded.Trim() || ContainsControl(decoded) || !ValidPercentEscapes(decoded) ||
                !(decoded.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                  decoded.StartsWith("https://", StringComparison.OrdinalIgnoreCase))) return resolved;
            Uri destination;
            if (!Uri.TryCreate(decoded, UriKind.Absolute, out destination) ||
                (destination.Scheme != "http" && destination.Scheme != "https") ||
                String.IsNullOrEmpty(destination.Host)) return resolved;
            // Framework Uri can unescape a %2F path under older URI settings.
            // Validation uses Uri, while the actual supplied URL remains intact.
            return decoded;
        }

        private static bool KnownSearchHost(string host)
        {
            return host.Equals("duckduckgo.com", StringComparison.OrdinalIgnoreCase) ||
                host.Equals("www.duckduckgo.com", StringComparison.OrdinalIgnoreCase) ||
                host.Equals("lite.duckduckgo.com", StringComparison.OrdinalIgnoreCase) ||
                host.Equals("html.duckduckgo.com", StringComparison.OrdinalIgnoreCase);
        }

        private static bool ContainsControl(string value)
        {
            foreach (char character in value) if (Char.IsControl(character)) return true;
            return false;
        }

        private static bool ValidPercentEscapes(string value)
        {
            for (int index = 0; index < value.Length; index++)
                if (value[index] == '%')
                {
                    if (index + 2 >= value.Length || !Uri.IsHexDigit(value[index + 1]) || !Uri.IsHexDigit(value[index + 2])) return false;
                    index += 2;
                }
            return true;
        }
    }
}
