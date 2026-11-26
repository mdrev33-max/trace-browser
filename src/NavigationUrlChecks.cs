using System;

namespace TraceBrowser
{
    public static class NavigationUrlChecks
    {
        public static void Run(Action<string, Action> check)
        {
            check("Search result redirects reach the supplied HTTP destination directly", delegate
            {
                string target = "https://example.com/docs?q=browser&mode=full#chapter";
                Equal(NavigationUrls.ResolveLink("https://lite.duckduckgo.com/lite/?q=browser", Wrap(target)), target);
                Equal(NavigationUrls.ResolveLink("https://html.duckduckgo.com/html/", "//duckduckgo.com/l/?uddg=" + Uri.EscapeDataString("http://example.com/a")), "http://example.com/a");
                Equal(NavigationUrls.ResolveLink("https://lite.duckduckgo.com/lite/", "https://www.duckduckgo.com/l/?rut=ignore&uddg=" + Uri.EscapeDataString(target)), target);
            });
            check("Search result decoding preserves nested escapes, plus signs and destination fragments", delegate
            {
                string target = "https://example.com/a%2Fb?q=a%26b&nested=%252F&literal=a+b&escaped=%23tag#section";
                Equal(NavigationUrls.ResolveLink("https://lite.duckduckgo.com/lite/", Wrap(target)), target);
                string doubleEncoded = "https://duckduckgo.com/l/?uddg=" + Uri.EscapeDataString(Uri.EscapeDataString(target));
                Equal(NavigationUrls.ResolveLink("https://lite.duckduckgo.com/lite/", doubleEncoded), UrlTools.Resolve("https://lite.duckduckgo.com/lite/", doubleEncoded));
            });
            check("Ordinary relative links, GET queries and fragment links keep normal URL resolution", delegate
            {
                const string basis = "https://example.com/folder/results?q=old";
                Equal(NavigationUrls.ResolveLink(basis, "../page?query=one%26two&sort=recent#top"), "https://example.com/page?query=one%26two&sort=recent#top");
                Equal(NavigationUrls.ResolveLink(basis, "?q=new+query&lang=en"), "https://example.com/folder/results?q=new+query&lang=en");
                Equal(NavigationUrls.ResolveLink(basis, "#results"), "https://example.com/folder/results?q=old#results");
                Equal(NavigationUrls.ResolveLink(basis, "https://other.example/l/?uddg=https%3A%2F%2Fexample.com%2F"), "https://other.example/l/?uddg=https%3A%2F%2Fexample.com%2F");
            });
            check("Search redirect resolution rejects impostor hosts, other paths and ambiguous parameters", delegate
            {
                string[] wrappers = {
                    "https://duckduckgo.com.evil.example/l/?uddg=https%3A%2F%2Fexample.com%2F",
                    "https://evil.example/duckduckgo.com/l/?uddg=https%3A%2F%2Fexample.com%2F",
                    "https://duckduckgo.com@evil.example/l/?uddg=https%3A%2F%2Fexample.com%2F",
                    "https://user@duckduckgo.com/l/?uddg=https%3A%2F%2Fexample.com%2F",
                    "https://duckduckgo.com/other/?uddg=https%3A%2F%2Fexample.com%2F",
                    "https://duckduckgo.com/l/?uddg=https%3A%2F%2Fexample.com%2F&uddg=https%3A%2F%2Fother.example%2F",
                    "https://duckduckgo.com/l/?uddg=&uddg=https%3A%2F%2Fexample.com%2F",
                    "https://duckduckgo.com/l/?uddg",
                    "https://duckduckgo.com/l/?uddg=",
                    "https://duckduckgo.com/l/?uddg=https%3A%2F%2Fexample.com%2F%GG"
                };
                foreach (string wrapper in wrappers) Equal(NavigationUrls.ResolveLink("https://lite.duckduckgo.com/lite/", wrapper), UrlTools.Resolve("https://lite.duckduckgo.com/lite/", wrapper));
            });
            check("Search redirect targets remain HTTP or HTTPS and reject encoded control characters", delegate
            {
                string[] targets = { "javascript:alert(1)", "file:///C:/private.html", "data:text/html,hello", "trace:welcome", "//example.com/", "/relative", "https:\\example.com\\", " https://example.com/", "https://example.com/\nheader", "" };
                foreach (string target in targets)
                {
                    string wrapper = Wrap(target);
                    Equal(NavigationUrls.ResolveLink("https://lite.duckduckgo.com/lite/", wrapper), UrlTools.Resolve("https://lite.duckduckgo.com/lite/", wrapper));
                }
                Equal(NavigationUrls.ResolveLink("https://example.com/", "javascript:alert(1)"), "");
                Equal(NavigationUrls.ResolveLink("https://example.com/", "mailto:person@example.com"), "");
            });
        }

        private static string Wrap(string target)
        { return "https://duckduckgo.com/l/?uddg=" + Uri.EscapeDataString(target); }
        private static void Equal(string actual, string expected)
        {
            if (actual != expected) throw new InvalidOperationException("Expected '" + expected + "', got '" + actual + "'.");
        }
    }
}
