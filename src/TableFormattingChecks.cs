using System;
using System.Collections.Generic;
using System.Drawing;

namespace TraceBrowser
{
    // Geometry checks use only our parser, cascade and layout output. They do not
    // rely on a prepared screenshot or an existing browser's table renderer.
    public static class TableFormattingChecks
    {
        private const string BaseCss = "body{margin:0;font-size:16px}p{margin:0}" +
            "table{border-spacing:0}td,th{padding:3px 6px;vertical-align:top;font-weight:normal}";

        public static void Run(Action<string, Action> check)
        {
            check("Table search results keep rank/title in shared row and snippet/URL below", delegate
            {
                foreach (float width in new float[] { 1000, 480, 320 })
                using (LoadedPage page = SearchPage())
                {
                    LayoutResult layout = Layout(page, "#results{width:100%}", width);
                    LayoutBox rank = Box(layout, Id(page, "rank")), title = Box(layout, Id(page, "titlecell"));
                    LayoutBox snippet = Box(layout, Id(page, "snippet")), url = Box(layout, Id(page, "url")), next = Box(layout, Id(page, "next"));
                    Require(rank.Bounds.Width < 80, "Rank column consumed excessive width at " + width + ": " + rank.Bounds.Width);
                    Require(title.Content.Width > width * .65f, "Result column did not receive available width at " + width);
                    Near(rank.Bounds.Top, title.Bounds.Top, 1, "Rank and title cells occupy different rows");
                    Require(title.Bounds.Left >= rank.Bounds.Right - 1, "Rank/title cells overlap horizontally.");
                    DisplayItem number = FirstText(layout, Id(page, "rank")), heading = FirstText(layout, Id(page, "title"));
                    Near(number.Bounds.Top, heading.Bounds.Top, 3, "Rank and title text are not on the same first line");
                    Require(snippet.Bounds.Top >= title.Bounds.Bottom - 1, "Snippet row overlaps title row at " + width);
                    Require(url.Bounds.Top >= snippet.Bounds.Bottom - 1, "URL row overlaps snippet row at " + width);
                    Require(next.Bounds.Top >= url.Bounds.Bottom - 1, "Next result overlaps preceding URL row at " + width);
                    Near(snippet.Content.Left, title.Content.Left, 1, "Snippet is not aligned to result column");
                    Near(url.Content.Left, title.Content.Left, 1, "URL is not aligned to result column");
                    AssertTextInside(layout, Id(page, "title"), title.Content);
                    AssertTextInside(layout, Id(page, "snippet"), snippet.Content);
                    AssertTextInside(layout, Id(page, "url"), url.Content);
                }
            });

            check("Table wrapped result links retain only their own cell hit fragments", delegate
            {
                foreach (float width in new float[] { 480, 320 })
                using (LoadedPage page = SearchPage())
                {
                    LayoutResult layout = Layout(page, "#results{width:100%}", width);
                    LayoutBox cell = Box(layout, Id(page, "titlecell")); var lines = new HashSet<int>(); int hits = 0;
                    foreach (HitRegion hit in layout.Links) if (hit.Href == "/result-one")
                    {
                        hits++; Require(Contains(cell.Content, hit.Bounds, 1.5f), "Title hit region escaped its result cell.");
                        HitRegion found = layout.HitTest(hit.Bounds.Left + hit.Bounds.Width / 2, hit.Bounds.Top + hit.Bounds.Height / 2);
                        Require(found != null && found.Href == "/result-one", "Wrapped link fragment is not clickable.");
                        lines.Add((int)Math.Round(hit.Bounds.Top));
                    }
                    Require(hits >= 2 && lines.Count >= 2, "Long title did not wrap into multiple clickable lines at " + width);
                    LayoutBox rank = Box(layout, Id(page, "rank"));
                    Require(layout.HitTest(rank.Content.Left + 1, rank.Content.Top + 5) == null, "Rank cell became a title link target.");
                    LayoutBox snippet = Box(layout, Id(page, "snippet"));
                    Require(layout.HitTest(snippet.Content.Left + 4, snippet.Content.Top + 5) == null, "Unlinked snippet became a title link target.");
                }
            });

            check("Table colspan spans both columns while following cells share a row", delegate
            {
                using (LoadedPage page = Page("<table id=t><tr><td id=span colspan=2>Spanning heading</td></tr>" +
                    "<tr><td id=left>1.</td><td id=right>A longer result column with useful content</td></tr></table>"))
                {
                    LayoutResult layout = Layout(page, "#t{width:360px}", 600);
                    LayoutBox span = Box(layout, Id(page, "span")), left = Box(layout, Id(page, "left")), right = Box(layout, Id(page, "right"));
                    Require(span.Bounds.Left <= left.Bounds.Left + 1 && span.Bounds.Right >= right.Bounds.Right - 1, "Colspan does not cover both columns.");
                    Require(span.Content.Width > right.Content.Width, "Spanning cell was assigned one column's width.");
                    Near(left.Bounds.Top, right.Bounds.Top, 1, "Two non-spanning cells are not in one row");
                    Require(left.Bounds.Left < right.Bounds.Left && left.Bounds.Right <= right.Bounds.Left + 1, "Normal columns overlap.");
                    Require(left.Bounds.Top >= span.Bounds.Bottom - 1, "Second row overlaps spanning heading.");
                    AssertTextInside(layout, Id(page, "span"), span.Content);
                }
            });

            check("Table nested layout contributes actual height before following block", delegate
            {
                using (LoadedPage page = Page("<table id=outer><tr><td id=outercell><p id=heading>Nested data</p>" +
                    "<table id=inner><tr><td>key</td><td>A long value wrapping over several lines inside the narrower nested table</td></tr>" +
                    "<tr><td>last</td><td id=lastvalue>final nested row</td></tr></table></td><td>side</td></tr></table><p id=after>Following block</p>"))
                {
                    LayoutResult layout = Layout(page, "#outer{width:360px}#inner{width:100%}", 480);
                    LayoutBox outer = Box(layout, Id(page, "outer")), cell = Box(layout, Id(page, "outercell")), inner = Box(layout, Id(page, "inner"));
                    LayoutBox heading = Box(layout, Id(page, "heading")), after = Box(layout, Id(page, "after"));
                    Require(inner.Bounds.Top >= heading.Bounds.Bottom - 1, "Nested table overlaps preceding cell paragraph.");
                    Require(Contains(cell.Content, inner.Bounds, 1.5f), "Nested table escaped its containing cell.");
                    Require(after.Bounds.Top >= outer.Bounds.Bottom - 1, "Following block overlaps table's actual height.");
                    Require(inner.Bounds.Height > 40 && outer.Bounds.Height >= inner.Bounds.Height, "Nested row content did not contribute height.");
                    AssertTextInside(layout, Id(page, "lastvalue"), Box(layout, Id(page, "lastvalue")).Content);
                    Require(layout.Height >= after.Bounds.Bottom - 1, "Document extent excludes following content.");
                }
            });

            check("Table empty rows/columns and malformed colspan remain bounded", delegate
            {
                using (LoadedPage page = Page("<table id=t><colgroup><col><col></colgroup><tr></tr>" +
                    "<tr><td id=blank></td><td id=filled>filled</td></tr><tr><td colspan=0></td><td colspan=-4></td></tr>" +
                    "<tr><td colspan=9999>bounded</td></tr></table><p id=after>still usable</p>"))
                {
                    LayoutResult layout = Layout(page, "#t{width:100%}", 320);
                    Require(Finite(layout.Width) && Finite(layout.Height) && layout.Width < 10000 && layout.Height < 10000, "Empty/malformed table produced unbounded extent.");
                    foreach (LayoutBox box in layout.Boxes)
                        Require(Finite(box.Bounds.X) && Finite(box.Bounds.Y) && Finite(box.Bounds.Width) && Finite(box.Bounds.Height) &&
                            box.Bounds.Width >= 0 && box.Bounds.Height >= 0 && box.Bounds.Right < 10000 && box.Bounds.Bottom < 10000, "Invalid table geometry.");
                    Require(FirstText(layout, Id(page, "filled")).Text == "filled", "Cell after empty column disappeared.");
                    LayoutBox table = Box(layout, Id(page, "t")), after = Box(layout, Id(page, "after"));
                    Require(after.Bounds.Top >= table.Bounds.Bottom - 1, "Following block overlaps empty/malformed table.");
                    Require(FirstText(layout, Id(page, "after")).Text == "still", "Layout did not continue after table.");
                }
            });
        }

        private static LoadedPage SearchPage()
        {
            return Page("<table id=results><tbody><tr><td id=rank>1.</td><td id=titlecell><a id=title href='/result-one'>" +
                "How browser engines turn document trees into styled text and carefully measured page layouts</a></td></tr>" +
                "<tr><td></td><td id=snippet>This explanatory result contains a longer description, so the row must grow when the viewport narrows and the text wraps.</td></tr>" +
                "<tr><td></td><td id=url>example.test/browser-engine</td></tr>" +
                "<tr><td id=next>2.</td><td><a href='/result-two'>Another result</a></td></tr></tbody></table>");
        }
        private static LoadedPage Page(string html)
        { return new LoadedPage { Url = "https://example.test/search?q=browser", BaseUrl = "https://example.test/search?q=browser", Source = html, Document = HtmlParser.Parse(html) }; }
        private static LayoutResult Layout(LoadedPage page, string css, float width)
        {
            var sources = new List<CssSource> { new CssSource(BaseCss + css, page.BaseUrl) };
            using (var bitmap = new Bitmap(1, 1)) using (Graphics graphics = Graphics.FromImage(bitmap))
            {
                graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                return LayoutEngine.Layout(page, CssEngine.Compute(page.Document, sources, width), width, graphics);
            }
        }
        private static Node Id(LoadedPage page, string id)
        { foreach (Node node in page.Document.Descendants()) if (node.Attr("id") == id) return node; throw new InvalidOperationException("Missing DOM element #" + id); }
        private static LayoutBox Box(LayoutResult layout, Node node)
        { foreach (LayoutBox box in layout.Boxes) if (box.Node == node) return box; throw new InvalidOperationException("Missing table layout box for " + node); }
        private static bool InsideNode(Node node, Node ancestor)
        { while (node != null) { if (node == ancestor) return true; node = node.Parent; } return false; }
        private static DisplayItem FirstText(LayoutResult layout, Node ancestor)
        {
            foreach (DisplayItem item in layout.Items) if (item.Kind == "text" && !String.IsNullOrWhiteSpace(item.Text) && InsideNode(item.Node, ancestor)) return item;
            throw new InvalidOperationException("Missing visible text for " + ancestor);
        }
        private static void AssertTextInside(LayoutResult layout, Node ancestor, RectangleF rectangle)
        {
            int count = 0;
            foreach (DisplayItem item in layout.Items) if (item.Kind == "text" && InsideNode(item.Node, ancestor))
            { count++; Require(Contains(rectangle, item.Bounds, 1.5f), "Text escaped its table cell: " + item.Text); }
            Require(count > 0, "No text fragments inside " + ancestor);
        }
        private static bool Contains(RectangleF outer, RectangleF inner, float tolerance)
        { return inner.Left >= outer.Left - tolerance && inner.Top >= outer.Top - tolerance && inner.Right <= outer.Right + tolerance && inner.Bottom <= outer.Bottom + tolerance; }
        private static bool Finite(float value) { return !Single.IsNaN(value) && !Single.IsInfinity(value); }
        private static void Near(float actual, float expected, float tolerance, string message)
        { Require(Math.Abs(actual - expected) <= tolerance, message + " (" + actual + " vs " + expected + ")"); }
        private static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException(message); }
    }
}
