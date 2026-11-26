using System;
using System.Collections.Generic;
using System.Drawing;

namespace TraceBrowser
{
    // These expectations follow observable layout geometry rather than the
    // implementation's intermediate flex item representation.
    public static class FlexLayoutChecks
    {
        public static void Run(Action<string, Action> check)
        {
            check("Nested percentage widths and selects do not inflate intrinsic flex bases",delegate
            {
                using(var scene=new Scene("<div id='row'><div id='logo'><a id='logo-link'><span id='mark'></span><span>ca</span></a></div><div id='search'>Search</div><div id='filter'><select><option>All</option><option>A very long country listing never displayed</option><option>Another region that must not inflate intrinsic width</option></select></div></div>",
                    "#row{display:flex;width:600px}#logo,#logo-link{display:flex;flex-shrink:0}#logo-link{width:100%}#mark{width:80px;height:25px}#search{flex:1;min-width:0}#filter{display:flex}",700))
                {
                    RectangleF logo=scene.Box("logo").Bounds,search=scene.Box("search").Bounds,filter=scene.Box("filter").Bounds;
                    Require(logo.Width>=80 && logo.Width<150,"Percentage child made intrinsic logo consume the container");
                    Require(filter.Width<120,"Nonselected options inflated the select intrinsic width");
                    Require(search.Width>300,"Intrinsic inflation starved the flexible field");
                    Require(logo.Right<=search.Left+.1f && search.Right<=filter.Left+.1f,"Nested flex siblings overlap");
                }
            });
            check("Flex rows distribute remaining width using unequal grow factors", delegate
            {
                using (var scene = new Scene("<div id='row'><div id='a'>A</div><div id='b'>B</div></div>",
                    "#row{display:flex;width:500px;gap:20px}#a{flex:1 1 100px}#b{flex:3 1 100px}", 650))
                {
                    RectangleF row = scene.Box("row").Content, a = scene.Box("a").Bounds, b = scene.Box("b").Bounds;
                    Near(a.Width, 170, "First grow share"); Near(b.Width, 310, "Second grow share");
                    Near(a.Left, row.Left, "First child origin"); Near(b.Left - a.Right, 20, "Column gap");
                    Near(a.Top, b.Top, "Items must occupy a shared row"); Near(b.Right, row.Right, "Available width was not consumed");
                }
            });
            check("Flex nowrap shrinks proportionally to bases without overlapping siblings", delegate
            {
                using (var scene = new Scene("<div id='row'><div id='a'>Alpha</div><div id='b'>Beta</div></div>",
                    "#row{display:flex;width:240px}#a{flex:0 1 200px;min-width:0}#b{flex:0 1 100px;min-width:0}", 400))
                {
                    RectangleF row = scene.Box("row").Content, a = scene.Box("a").Bounds, b = scene.Box("b").Bounds;
                    Near(a.Width, 160, "Larger item proportional shrink"); Near(b.Width, 80, "Smaller item proportional shrink");
                    Near(b.Left, a.Right, "Shrunk siblings overlap or leave unrequested space");
                    Near(b.Right, row.Right, "Shrunk row overflowed its content width"); Near(a.Top, b.Top, "Nowrap introduced a second line");
                }
            });
            check("Flex wrapping uses the tallest item and row gap before the next line", delegate
            {
                using (var scene = new Scene("<div id='row'><div id='a'>A</div><div id='b'>B</div><div id='c'>C</div></div><div id='after'>After</div>",
                    "#row{display:flex;flex-wrap:wrap;align-items:flex-start;width:220px;gap:10px 20px}#row>div{flex:0 0 100px}#a{height:30px}#b{height:50px}#c{height:40px}", 400))
                {
                    RectangleF row = scene.Box("row").Content, a = scene.Box("a").Bounds, b = scene.Box("b").Bounds, c = scene.Box("c").Bounds;
                    Near(a.Top, b.Top, "First two items should share the first row");
                    Near(b.Left - a.Right, 20, "Wrapping changed horizontal gap");
                    Near(c.Top - b.Bottom, 10, "Second line ignores tallest item or vertical gap");
                    Near(c.Left, a.Left, "Second line starts in the wrong column"); Near(row.Height, 100, "Wrapped container height");
                    Require(scene.Box("after").Bounds.Top >= c.Bottom - .6f, "Following block overlaps the wrapped row");
                }
            });
            check("Flex column direction uses vertical main sizes and gaps", delegate
            {
                using (var scene = new Scene("<div id='column'><div id='a'>A</div><div id='b'>B</div></div>",
                    "#column{display:flex;flex-direction:column;align-items:flex-start;width:200px;height:180px;gap:12px}#a{flex:none;width:60px;height:30px}#b{flex:none;width:80px;height:40px}", 360))
                {
                    RectangleF column = scene.Box("column").Content, a = scene.Box("a").Bounds, b = scene.Box("b").Bounds;
                    Near(a.Top, column.Top, "Column first item origin"); Near(b.Top - a.Bottom, 12, "Column main-axis gap");
                    Near(a.Left, b.Left, "Column cross-axis position"); Near(a.Width, 60, "First explicit column width");
                    Near(b.Width, 80, "Second explicit column width"); Near(a.Height, 30, "First column height"); Near(b.Height, 40, "Second column height");
                }
            });
            check("Flex justify-content positions spare space at end, center and between", delegate
            {
                string[] modes = { "flex-end", "center", "space-between" };
                float[] first = { 200, 100, 0 }, second = { 250, 150, 250 };
                for (int index = 0; index < modes.Length; index++)
                using (var scene = new Scene("<div id='row'><div id='a'>A</div><div id='b'>B</div></div>",
                    "#row{display:flex;width:300px;justify-content:" + modes[index] + "}#row>div{flex:none;width:50px;height:20px}", 450))
                {
                    RectangleF row = scene.Box("row").Content;
                    Near(scene.Box("a").Bounds.Left - row.Left, first[index], modes[index] + " first position");
                    Near(scene.Box("b").Bounds.Left - row.Left, second[index], modes[index] + " second position");
                }
            });
            check("Flex alignment centers fixed heights and stretches automatic heights", delegate
            {
                using (var scene = new Scene("<div id='row'><div id='a'>A</div><div id='b'>B</div></div>",
                    "#row{display:flex;align-items:center;width:240px;height:100px}#row>div{flex:none;width:70px}#a{height:20px}#b{align-self:stretch}", 400))
                {
                    RectangleF row = scene.Box("row").Content, a = scene.Box("a").Bounds, b = scene.Box("b").Bounds;
                    Near(a.Top - row.Top, 40, "Centered fixed-height item"); Near(a.Height, 20, "Center alignment changed explicit height");
                    Near(b.Top, row.Top, "Stretch origin"); Near(b.Height, 100, "Automatic height did not stretch");
                }
                using (var scene = new Scene("<div id='row'><div id='a'>A</div><div id='b'>B</div></div>",
                    "#row{display:flex;align-items:stretch;width:240px;height:100px}#row>div{flex:none;width:70px}#b{height:20px;align-self:flex-end}", 400))
                {
                    RectangleF row = scene.Box("row").Content;
                    Near(scene.Box("a").Bounds.Height, 100, "Default auto cross size stretch");
                    Near(scene.Box("b").Bounds.Bottom, row.Bottom, "align-self did not override parent stretch");
                }
            });
            check("Nested flex placement preserves wrapped link paint and hit coordinates", delegate
            {
                using (var scene = new Scene("<div id='outer'><div id='left'>Side</div><div id='card'><div id='heading'>Result</div>" +
                    "<a id='result' href='/result'>A meaningful result title wraps across several clickable lines</a></div></div><div id='after'>After</div>",
                    "#outer{display:flex;width:300px;gap:20px;align-items:flex-start}#left{flex:none;width:100px}" +
                    "#card{display:flex;flex-direction:column;flex:none;width:180px;gap:8px}#heading{height:24px}", 440))
                {
                    RectangleF left = scene.Box("left").Bounds, card = scene.Box("card").Bounds, title = scene.Box("result").Bounds;
                    Near(card.Left - left.Right, 20, "Nested container translation");
                    Require(title.Top >= scene.Box("heading").Bounds.Bottom + 7.4f, "Nested vertical gap lost");
                    var lines = new HashSet<int>(); int hits = 0;
                    foreach (HitRegion hit in scene.Layout.Links) if (hit.Href == "/result")
                    {
                        hits++; Require(Contains(title, hit.Bounds), "Nested link hit escaped its translated box");
                        HitRegion found = scene.Layout.HitTest(hit.Bounds.Left + hit.Bounds.Width / 2, hit.Bounds.Top + hit.Bounds.Height / 2);
                        Require(found != null && found.Href == "/result", "Nested linked text is not clickable");
                    }
                    foreach (DisplayItem item in scene.Layout.Items) if (item.Kind == "text" && IsWithin(item.Node, scene.Node("result")))
                    { Require(Contains(title, item.Bounds), "Nested painted title escaped its flex item"); lines.Add((int)Math.Round(item.Bounds.Top)); }
                    Require(hits > 0 && lines.Count >= 2, "Long linked title failed to wrap into multiple painted lines");
                    Require(scene.Box("after").Bounds.Top >= card.Bottom - .6f, "Following content overlaps nested flex height");
                }
            });
            check("Flex order changes visual placement while ties preserve DOM order", delegate
            {
                using (var scene = new Scene("<div id='row'><div id='a'>A</div><div id='b'>B</div><div id='c'>C</div><div id='d'>D</div></div>",
                    "#row{display:flex;width:300px;gap:5px}#row>div{flex:none;width:40px}#a{order:2}#b{order:-1}#c{order:1}#d{order:1}", 440))
                {
                    RectangleF a = scene.Box("a").Bounds, b = scene.Box("b").Bounds, c = scene.Box("c").Bounds, d = scene.Box("d").Bounds;
                    Require(b.Left < c.Left && c.Left < d.Left && d.Left < a.Left, "Visual order or stable same-order placement is wrong");
                    Near(c.Left - b.Right, 5, "First ordered gap"); Near(d.Left - c.Right, 5, "Tied ordered gap");
                    Require(scene.Node("row").Children[0].Attr("id") == "a", "Visual ordering mutated the DOM");
                }
            });
            check("CSS flex, flex-flow and gap shorthands obey declaration source order", delegate
            {
                using (var scene = new Scene("<div id='row'><div id='a'>A</div><div id='b'>B</div></div>",
                    "#row{display:flex;flex-direction:column;flex-flow:row wrap;flex-wrap:nowrap;row-gap:3px;gap:7px 11px;column-gap:13px}" +
                    "#a{flex-grow:7;flex:2 0 30px;flex-shrink:4}#b{flex:3 2 40px;flex-grow:5;flex:none}", 420))
                {
                    ComputedStyle row = scene.Style("row"), a = scene.Style("a"), b = scene.Style("b");
                    Equal(row.Get("flex-direction"), "row", "flex-flow direction override");
                    Equal(row.Get("flex-wrap"), "nowrap", "Later flex-wrap override");
                    Equal(row.Get("row-gap"), "7px", "gap resets earlier row-gap");
                    Equal(row.Get("column-gap"), "13px", "Later column-gap override");
                    Equal(a.Get("flex-grow"), "2", "flex resets earlier grow"); Equal(a.Get("flex-shrink"), "4", "Later shrink override");
                    Equal(a.Get("flex-basis"), "30px", "flex basis expansion");
                    Equal(b.Get("flex-grow"), "0", "flex:none resets grow"); Equal(b.Get("flex-shrink"), "0", "flex:none resets shrink");
                    Equal(b.Get("flex-basis"), "auto", "flex:none resets basis");
                }
            });
        }
        private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        private static void Near(float actual, float expected, string message)
        { if (Math.Abs(actual - expected) > .6f) throw new InvalidOperationException(message + ": expected " + expected + ", got " + actual); }
        private static void Equal(string actual, string expected, string message)
        { if (actual != expected) throw new InvalidOperationException(message + ": expected " + expected + ", got " + actual); }
        private static bool Contains(RectangleF outer, RectangleF inner)
        { return inner.Left >= outer.Left - .6f && inner.Top >= outer.Top - .6f && inner.Right <= outer.Right + .6f && inner.Bottom <= outer.Bottom + .6f; }
        private static bool IsWithin(Node node, Node ancestor)
        { while (node != null) { if (node == ancestor) return true; node = node.Parent; } return false; }
        private sealed class Scene : IDisposable
        {
            private readonly Bitmap bitmap = new Bitmap(1, 1);
            private readonly Graphics graphics;
            private readonly LoadedPage page;
            private readonly Dictionary<Node, ComputedStyle> styles;
            public readonly LayoutResult Layout;
            public Scene(string html, string css, float width)
            {
                page = new LoadedPage { Document = HtmlParser.Parse("<body>" + html + "</body>"), BaseUrl = "https://example.test/flex" };
                graphics = Graphics.FromImage(bitmap);
                graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                styles = CssEngine.Compute(page.Document, new List<CssSource> { new CssSource("body{margin:0;font:16px Arial}div,a{box-sizing:content-box}" + css, page.BaseUrl) }, width);
                Layout = LayoutEngine.Layout(page, styles, width, graphics);
            }
            public Node Node(string id)
            { foreach (Node node in page.Document.Descendants()) if (node.Attr("id") == id) return node; throw new InvalidOperationException("Missing node #" + id); }
            public LayoutBox Box(string id)
            { Node node = Node(id); foreach (LayoutBox box in Layout.Boxes) if (box.Node == node) return box; throw new InvalidOperationException("Missing box #" + id); }
            public ComputedStyle Style(string id) { return styles[Node(id)]; }
            public void Dispose() { graphics.Dispose(); bitmap.Dispose(); page.Dispose(); }
        }
    }
}
