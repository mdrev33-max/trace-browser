using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;

namespace TraceBrowser
{
    public static class SearchThemeChecks
    {
        public static void Run(Action<string, Action> check)
        {
            check("Search user stylesheet is restricted to actual Lite result markup", delegate
            {
                using (LoadedPage page = Page())
                {
                    Require(SearchTheme.IsApplied(page), "Actual search markup not recognized");
                    page.Url = "https://lite.duckduckgo.com/lite/"; page.FinalRequestMethod = "POST";
                    Require(SearchTheme.IsApplied(page), "POST result URL not recognized");
                    string[] outside = { "https://duckduckgo.com/lite/", "https://lite.duckduckgo.com.evil.test/lite/", "https://lite.duckduckgo.com/other/", "file:///lite/" };
                    foreach (string url in outside) { page.Url = url; Require(!SearchTheme.IsApplied(page), "Theme leaked to " + url); }
                    page.Url = "https://lite.duckduckgo.com/lite/?q=test";
                    page.Document = HtmlParser.Parse("<form action='/lite/'><input class=query name=q></form><p>Complete this challenge</p>");
                    Require(!SearchTheme.IsApplied(page), "Challenge page themed as results");
                    page.Document = HtmlParser.Parse("<a class=result-link href='/'>Result</a><input class=query name=q>");
                    Require(!SearchTheme.IsApplied(page), "Unowned query or non-table link recognized");
                }
            });
            check("Search stylesheet preserves source, nodes, links, provider CSS and POST filters", delegate
            {
                using (LoadedPage page = Page())
                {
                    string source = page.Source, tree = Snapshot(page.Document);
                    Node query = ById(page.Document, "query"), submit = ById(page.Document, "submit");
                    string error; FormSubmission before = FormInteraction.Build(page, submit, out error);
                    IList<CssSource> themed = SearchTheme.Sources(page, 1200);
                    CssEngine.Compute(page.Document, themed, 1200);
                    FormSubmission after = FormInteraction.Build(page, submit, out error);
                    Require(page.Source == source && Snapshot(page.Document) == tree, "Source/DOM changed during theming");
                    Require(themed.Count == 2 && page.Stylesheets.Count == 1 && Object.ReferenceEquals(themed[0], page.Stylesheets[0]), "Provider CSS modified or theme permanently inserted");
                    Require(themed[1].Url == SearchTheme.StylesheetUrl, "User style identity missing");
                    Require(before.Url == after.Url && before.PostData == after.PostData && after.PostData == "q=browser+html+css&kl=ca-en&df=w", "Actual provider form/filter submission changed");
                    Require(query.Attr("value") == "browser html css", "Query changed");
                    page.Url = "https://example.test/";
                    Require(SearchTheme.Sources(page, 1200).Count == 1, "Outside page received theme");
                }
            });
            check("Search result typography, rank hiding and pagination remain correctly scoped", delegate
            {
                using (LoadedPage page = Page())
                {
                    Dictionary<Node, ComputedStyle> styles = CssEngine.Compute(page.Document, SearchTheme.Sources(page, 1200), 1200);
                    Require(styles[ById(page.Document, "rank1")].Get("display") == "none", "Rank visible");
                    Require(styles[ById(page.Document, "previous")].Get("display") != "none", "Previous page control hidden with rank");
                    Require(styles[ById(page.Document, "bottom-nav")].Get("display") != "none", "Colspan pagination inside result table hidden with rank");
                    Require(styles[ById(page.Document, "title1")].FontSize == 20 && styles[ById(page.Document, "title1")].Get("color") == "#1a0dab", "Result title typography incorrect");
                    Require(styles[ById(page.Document, "snippet1")].FontSize == 15, "Snippet size incorrect");
                    Require(styles[ById(page.Document, "url1")].FontSize == 13 && styles[ById(page.Document, "url1")].Get("white-space") == "normal", "URL styling prevents wrapping");
                    Require(styles[ById(page.Document, "query")].Get("border-radius") == "24px", "Query pill not rounded");
                }
            });
            check("Search layout preserves full titles, wraps long URLs and fits wide/narrow viewports", delegate
            {
                using (LoadedPage page = Page()) using (var bitmap = new Bitmap(1, 1)) using (Graphics graphics = Graphics.FromImage(bitmap))
                {
                    foreach (int width in new[] { 1200, 760, 430, 320 })
                    {
                        Dictionary<Node, ComputedStyle> styles = CssEngine.Compute(page.Document, SearchTheme.Sources(page, width), width);
                        LayoutResult layout = LayoutEngine.Layout(page, styles, width, graphics);
                        Require(layout.Width <= width + 1, "Horizontal overflow at " + width + ": " + layout.Width);
                        LayoutBox body = Box(layout, ById(page.Document, "body"));
                        Require(body.Bounds.Width <= 720.5f && body.Bounds.Right <= width + .5f, "Unbounded results column at " + width);
                        Require(Math.Abs(body.Bounds.Left - (width > 900 ? 120 : width > 480 ? 20 : 14)) < .5f, "Responsive gutter incorrect at " + width);
                        LayoutBox query = Box(layout, ById(page.Document, "query"));
                        Require(query.Bounds.Height >= 45.5f && query.Bounds.Right <= body.Bounds.Right + .5f, "Query geometry incorrect at " + width);
                        Require(Box(layout, ById(page.Document, "bottom-button")).Bounds.Width >= 131.5f, "Pagination button collapsed at " + width);
                        foreach (string id in new[] { "title1", "title2", "url1" })
                        {
                            Node node = ById(page.Document, id); var painted = new StringBuilder();
                            foreach (DisplayItem item in layout.Items) if (item.Kind == "text" && DescendantOf(item.Node, node)) painted.Append(item.Text);
                            Require(Compact(painted.ToString()) == Compact(node.TextContent()), "Text omitted/truncated from " + id + " at " + width);
                        }
                        int results = 0;
                        foreach (HitRegion hit in layout.Links) if (hit.Node == ById(page.Document, "title1") || hit.Node == ById(page.Document, "title2"))
                        { results++; Require(hit.Bounds.Right <= width + .5f && hit.Href == hit.Node.Attr("href"), "Real result hit/URL changed"); }
                        Require(results >= 2, "Result links not clickable at " + width);
                        LayoutBox first = Box(layout, ById(page.Document, "title1")), second = Box(layout, ById(page.Document, "title2"));
                        Require(second.Bounds.Top > first.Bounds.Bottom + 26, "Results collapsed into each other at " + width);
                    }
                }
            });
        }

        // Structure follows the actual provider response: pagination table, empty
        // table, then title/snippet/URL/spacer rows with separate rank cells.
        private static LoadedPage Page()
        {
            string html = @"<!doctype html><html><head><title>browser html css at DuckDuckGo</title></head><body id='body'>
<p class='extra'>&nbsp;</p><div class='header'>DuckDuckGo</div><p class='extra'>&nbsp;</p>
<form action='/lite/' method='post'><input id='query' class='query' type='text' name='q' value='browser html css'><input id='submit' class='submit' type='submit' value='Search'>
<div class='filters'><select class='submit' name='kl'><option value=''>All Regions</option><option value='ca-en' selected>Canada (en)</option></select><select class='submit' name='df'><option value=''>Any Time</option><option value='w' selected>Past Week</option></select></div></form>
<table><tr><td id='previous'><form class='prev_form' action='/lite/' method='post'><input class='navbutton' type='submit' value='Previous Page'><input type='hidden' name='q' value='browser html css'></form></td><td><form class='next_form' action='/lite/' method='post'><input class='navbutton' type='submit' value='Next Page'><input type='hidden' name='q' value='browser html css'></form></td></tr></table>
<table></table><table id='results'>
<tr><td id='rank1' valign='top'>1.&nbsp;</td><td><a id='title1' class='result-link' href='//duckduckgo.com/l/?uddg=https%3A%2F%2Fexample.test%2Fone'>An authentic long search result title that must remain complete when the window becomes narrow</a></td></tr>
<tr><td>&nbsp;&nbsp;&nbsp;</td><td id='snippet1' class='result-snippet'>Learn about <b>browser HTML</b> and CSS with a realistic description that wraps without overlapping the next result.</td></tr>
<tr><td>&nbsp;&nbsp;&nbsp;</td><td><span id='url1' class='link-text'>example.test/really-long-unbroken-resource-path-with-many-characters-abcdefghijklmnopqrstuvwxyz-abcdefghijklmnopqrstuvwxyz-abcdefghijklmnopqrstuvwxyz</span></td></tr>
<tr><td>&nbsp;</td><td>&nbsp;</td></tr>
<tr><td>2.&nbsp;</td><td><a id='title2' class='result-link' href='https://example.test/two'>Second result keeps its original destination</a></td></tr>
<tr><td>&nbsp;&nbsp;&nbsp;</td><td class='result-snippet'>A second independent description.</td></tr><tr><td>&nbsp;&nbsp;&nbsp;</td><td><span class='link-text'>example.test/two</span></td></tr><tr><td>&nbsp;</td><td>&nbsp;</td></tr>
<tr><td id='bottom-nav' colspan='2'><form class='next_form' action='/lite/' method='post'><input id='bottom-button' class='navbutton' type='submit' value='Next Page'><input type='hidden' name='q' value='browser html css'></form></td></tr>
</table></body></html>";
            var page = new LoadedPage { Url = "https://lite.duckduckgo.com/lite/?q=browser+html+css", BaseUrl = "https://lite.duckduckgo.com/lite/?q=browser+html+css", Source = html, Document = HtmlParser.Parse(html) };
            page.Stylesheets.Add(new CssSource("body{font-size:16px;text-align:center;width:100%}.query{width:440px}.result-link{font-size:16px;text-decoration:underline}.link-text{white-space:nowrap}", "https://duckduckgo.com/dist/lite.css"));
            return page;
        }
        private static bool DescendantOf(Node node, Node ancestor)
        { for (Node n = node; n != null; n = n.Parent) if (n == ancestor) return true; return false; }
        private static Node ById(Node document, string id)
        { foreach (Node node in document.Descendants()) if (node.Attr("id") == id) return node; throw new InvalidOperationException("Missing #" + id); }
        private static LayoutBox Box(LayoutResult layout, Node node)
        { foreach (LayoutBox box in layout.Boxes) if (box.Node == node && box.Display != "inline") return box; throw new InvalidOperationException("No block box for " + node); }
        private static string Compact(string text)
        { var result = new StringBuilder(); foreach (char ch in text) if (!Char.IsWhiteSpace(ch)) result.Append(ch); return result.ToString(); }
        private static string Snapshot(Node document)
        {
            var result = new StringBuilder();
            foreach (Node node in document.Descendants())
            {
                result.Append(node.Id).Append('/').Append(node.Parent == null ? 0 : node.Parent.Id).Append('/').Append(node.Tag).Append('/').Append(node.Text).Append('/');
                foreach (var pair in node.Attributes) result.Append(pair.Key).Append('=').Append(pair.Value).Append(';');
                result.Append('\n');
            }
            return result.ToString();
        }
        private static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException(message); }
    }
}
