using System;
using System.IO;

namespace TraceBrowser
{
    public static class AddressInputChecks
    {
        public static void Run(Action<string, Action> check)
        {
            check("Address bar plain text and single keywords become Google searches", delegate
            {
                Equal(AddressInput.Resolve(" how do browsers work "), Search("how do browsers work"));
                Equal(AddressInput.Resolve("google"), Search("google"));
                Equal(AddressInput.Resolve("cats"), Search("cats"));
                Equal(AddressInput.Resolve("2026"), Search("2026"));
                Equal(AddressInput.Resolve("123"), Search("123"));
                Equal(AddressInput.Resolve("css: grid"), Search("css: grid"));
                Equal(AddressInput.Resolve("site:example.com browser"), Search("site:example.com browser"));
            });
            check("Address bar preserves Unicode and punctuation in Google query", delegate
            {
                Equal(AddressInput.Resolve("café & 猫 + C#"), Search("café & 猫 + C#"));
                Equal(AddressInput.Resolve("? example.com"), Search("example.com"));
                Equal(AddressInput.Resolve("?site:example.com"), Search("site:example.com"));
                Equal(AddressInput.Resolve(""), "trace:newtab");
                Equal(AddressInput.Resolve(null), "trace:newtab");
                Equal(AddressInput.Resolve("?"), "trace:newtab");
            });
            check("Address bar recognizes web addresses and escapes URL path spaces", delegate
            {
                Equal(AddressInput.Resolve("google.com"), "https://google.com/");
                Equal(AddressInput.Resolve("example.com/docs?q=cat#section"), "https://example.com/docs?q=cat#section");
                Equal(AddressInput.Resolve("HTTP://example.com/a b"), "http://example.com/a%20b");
                Equal(AddressInput.Resolve("example.com/a b"), "https://example.com/a%20b");
                Equal(AddressInput.Resolve("//example.com/path"), "https://example.com/path");
                Uri unicode = new Uri(AddressInput.Resolve("bücher.example/path"));
                Equal(unicode.IdnHost, "xn--bcher-kva.example");
            });
            check("Address bar recognizes loopback IP and host ports without misreading a scheme", delegate
            {
                Equal(AddressInput.Resolve("localhost:8123/path"), "http://localhost:8123/path");
                Equal(AddressInput.Resolve("127.0.0.1:8123/path"), "http://127.0.0.1:8123/path");
                EqualUri(AddressInput.Resolve("[::1]:8123/path"), "http://[::1]:8123/path");
                EqualUri(AddressInput.Resolve("::1"), "http://[::1]/");
                EqualUri(AddressInput.Resolve("fe80::1/path"), "http://[fe80::1]/path");
                Equal(AddressInput.Resolve("example.com:8443/path"), "https://example.com:8443/path");
                Equal(AddressInput.Resolve("localhost"), "http://localhost/");
            });
            check("Address bar supports explicit local files and relative file paths", delegate
            {
                Equal(AddressInput.Resolve("trace:welcome"), "trace:welcome");
                Equal(AddressInput.Resolve("./demo/index.html"), new Uri(Path.GetFullPath("./demo/index.html")).AbsoluteUri);
                Equal(AddressInput.Resolve(@"C:\demo\some page.html"), "file:///C:/demo/some%20page.html");
                Equal(AddressInput.Resolve("file:///C:/demo/index.html"), "file:///C:/demo/index.html");
            });
            check("Address bar rejects unsupported explicit protocols instead of executing them", delegate
            {
                Equal(AddressInput.Resolve("javascript:alert(1)"), "");
                Equal(AddressInput.Resolve("javascript: alert(1)"), "");
                Equal(AddressInput.Resolve("data:text/html,<p>hi</p>"), "");
                Equal(AddressInput.Resolve("ftp://example.com"), "");
                Equal(AddressInput.Resolve("mailto:person@example.com"), "");
                Equal(AddressInput.Resolve("custom:thing"), "");
                Equal(AddressInput.Resolve("trace:not-a-real-page"), "");
            });
            check("HTML search provider preserves encoded query, numeric words and forced searches", delegate
            {
                const string endpoint = "https://lite.duckduckgo.com/lite/?q=";
                const string query = "caf\u00e9 & \u732b + C#";
                Equal(AddressInput.Resolve(query, SearchEngine.DuckDuckGoLite), endpoint + Uri.EscapeDataString(query));
                Equal(AddressInput.Resolve("2026", SearchEngine.DuckDuckGoLite), endpoint + "2026");
                Equal(AddressInput.Resolve("? example.com", SearchEngine.DuckDuckGoLite), endpoint + "example.com");
                Equal(AddressInput.Resolve("site:example.com browser", SearchEngine.DuckDuckGoLite),
                    endpoint + Uri.EscapeDataString("site:example.com browser"));
                Equal(AddressInput.SearchQuery(" cats & dogs ", SearchEngine.DuckDuckGoLite),
                    endpoint + "cats%20%26%20dogs");
                Equal(AddressInput.SearchQuery(null, SearchEngine.DuckDuckGoLite), "trace:newtab");
            });
            check("Search provider selection does not rewrite addresses and still permits Google", delegate
            {
                foreach (SearchEngine engine in new SearchEngine[] { SearchEngine.DuckDuckGoLite, SearchEngine.Google })
                {
                    Equal(AddressInput.Resolve("https://example.com/page?q=existing#anchor", engine),
                        "https://example.com/page?q=existing#anchor");
                    Equal(AddressInput.Resolve("example.com/path", engine), "https://example.com/path");
                    Equal(AddressInput.Resolve("trace:welcome", engine), "trace:welcome");
                    Equal(AddressInput.Resolve("localhost:8123/path", engine), "http://localhost:8123/path");
                    Equal(AddressInput.Resolve("javascript:alert(1)", engine), "");
                }
                Equal(AddressInput.Resolve("cats and dogs", SearchEngine.Google), Search("cats and dogs"));
                Equal(AddressInput.SearchQuery("C# & C++", SearchEngine.Google), Search("C# & C++"));
                Equal(AddressInput.Resolve("cats and dogs"), Search("cats and dogs"));
            });
        }

        private static string Search(string text)
        { return "https://www.google.com/search?q=" + Uri.EscapeDataString(text); }
        private static void EqualUri(string actual, string expected)
        {
            // .NET Framework expands IPv6 groups while newer runtimes compress them.
            // Normalize both operands with the active Uri implementation before
            // comparing the complete destination, including port, path and fragment.
            Equal(new Uri(actual).AbsoluteUri, new Uri(expected).AbsoluteUri);
        }
        private static void Equal(string actual, string expected)
        {
            if (actual != expected)
                throw new InvalidOperationException("Expected '" + expected + "', got '" + actual + "'.");
        }
    }
}
