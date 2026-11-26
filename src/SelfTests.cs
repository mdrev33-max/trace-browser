using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace TraceBrowser
{
    // Deterministic tests exercise contracts between stages, including real loopback HTTP.
    // No reference browser, HTML renderer, or screenshots from another engine are used.
    public static class SelfTests
    {
        private sealed class Suite
        {
            public readonly List<string> Lines = new List<string>();
            public int Passed, Failed, Skipped;
            public void Check(string name, Action action)
            {
                try { action(); Passed++; Lines.Add("PASS " + name); }
                catch (SkipException ex) { Skipped++; Lines.Add("SKIP " + name + ": " + ex.Message); }
                catch (Exception ex) { Failed++; Lines.Add("FAIL " + name + ": " + ex.GetType().Name + " - " + ex.Message); }
            }
        }
        private sealed class SkipException : Exception { public SkipException(string message) : base(message) { } }

        public static int Run(string reportPath)
        {
            var suite = new Suite();
            suite.Lines.Add("Trace Browser deterministic self-tests");
            suite.Lines.Add("UTC: " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss"));
            suite.Lines.Add("Checks use the browser's own parser, styles, layout, painter, history and transport.");
            HtmlTests(suite); CssTests(suite); LayoutTests(suite); HistoryTests(suite); NetworkTests(suite);
            AddressInputChecks.Run(suite.Check);
            SearchFormattingChecks.Run(suite.Check);
            TableFormattingChecks.Run(suite.Check);
            ClippingChecks.Run(suite.Check);
            NetworkReliabilityChecks.Run(suite.Check);
            FlexLayoutChecks.Run(suite.Check);
            PositionedLayoutChecks.Run(suite.Check);
            CssMathChecks.Run(suite.Check);
            PercentageHeightChecks.Run(suite.Check);
            FormInteractionChecks.Run(suite.Check);
            FormNetworkChecks.Run(suite.Check);
            NavigationUrlChecks.Run(suite.Check);
            CssPerformanceChecks.Run(suite.Check);
            SearchThemeChecks.Run(suite.Check);
            LinkInteractionChecks.Run(suite.Check);
            AuditCssChecks.Run(suite.Check);
            LayoutRegressionChecks.Run(suite.Check);
            GridLayoutChecks.Run(suite.Check);
            FloatLayoutChecks.Run(suite.Check);
            BrowserToolsChecks.Run(suite.Check);
            ViewportFeatureChecks.Run(suite.Check);
            BrowserFeatureChecks.Run(suite.Check);
            ExtendedNetworkChecks.Run(suite.Check);
            suite.Check("Rounded CSS backgrounds and uniform borders preserve corner transparency",delegate
            {
                Node document=HtmlParser.Parse("<body><div id='rounded'></div></body>");
                var styles=Style(document,"body {margin:0;background-color:white;} #rounded {width:100px;height:60px;background-color:red;border:4px solid blue;border-radius:20px;}",240);
                using(var bitmap=new Bitmap(240,120))using(var g=Graphics.FromImage(bitmap))
                {
                    var page=new LoadedPage {Document=document,BaseUrl="https://example.test/"};var layout=LayoutEngine.Layout(page,styles,240,g);var box=Box(layout,ById(document,"rounded"));bool found=false;
                    foreach(var item in layout.Items)if(item.Kind=="roundborder" && item.Node==box.Node){Near(item.Radius,20,"Radius");Near(item.Thickness,4,"Uniform border width");found=true;}
                    Require(found,"No rounded border drawing command");g.Clear(Color.White);Painter.Paint(g,layout,page,new RectangleF(0,0,240,120));
                    Require(bitmap.GetPixel((int)box.Bounds.Left,(int)box.Bounds.Top).ToArgb()==Color.White.ToArgb(),"Rounded corner filled outside curve");
                    Require(bitmap.GetPixel((int)(box.Bounds.Left+box.Bounds.Width/2),(int)(box.Bounds.Top+box.Bounds.Height/2)).ToArgb()==Color.Red.ToArgb(),"Rounded box center lost background");
                }
            });
            suite.Check("Scripting disabled: noscript fallback remains visible and scripts remain hidden",delegate
            {
                Node document=HtmlParser.Parse("<body><noscript><p id='fallback'>JavaScript is unavailable</p></noscript><script>hidden script</script></body>");
                var styles=CssEngine.Compute(document,new List<CssSource>(),800);
                using(var bitmap=new Bitmap(1,1))using(var g=Graphics.FromImage(bitmap))
                {var layout=LayoutEngine.Layout(new LoadedPage {Document=document,BaseUrl="https://example.test/"},styles,800,g);var text=new StringBuilder();foreach(var item in layout.Items)if(item.Kind=="text")text.Append(item.Text);Require(text.ToString().Contains("JavaScript is unavailable"),"noscript fallback was hidden");Require(!text.ToString().Contains("hidden script"),"Script source was rendered");}
            });
            suite.Lines.Add("");
            suite.Lines.Add("RESULT: " + suite.Passed + " passed, " + suite.Failed + " failed, " + suite.Skipped + " skipped.");
            suite.Lines.Add("Scope: automated geometry and transport checks; GUI keyboard/mouse behavior and live HTTPS also require the documented manual checks.");
            string path = Path.GetFullPath(reportPath);
            string directory = Path.GetDirectoryName(path);
            if (!String.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllLines(path, suite.Lines.ToArray(), new UTF8Encoding(false));
            return suite.Failed == 0 ? 0 : 1;
        }

        private static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException(message); }
        private static void Near(float actual, float expected, string message)
        { Require(Math.Abs(actual - expected) < .6f, message + " (expected " + expected + ", got " + actual + ")"); }
        private static Node ById(Node root, string id)
        {
            foreach (Node n in root.Descendants()) if (n.Attr("id") == id) return n;
            throw new InvalidOperationException("Missing element #" + id);
        }
        private static Node First(Node root, string tag)
        {
            foreach (Node n in root.Descendants()) if (n.Tag == tag) return n;
            throw new InvalidOperationException("Missing element " + tag);
        }
        private static int CountTag(Node root, string tag)
        { int count = 0; foreach (Node n in root.Descendants()) if (n.Tag == tag) count++; return count; }
        private static Dictionary<Node, ComputedStyle> Style(Node doc, string css, float width)
        { return CssEngine.Compute(doc, new List<CssSource> { new CssSource(css, "https://example.test/page") }, width); }
        private static void ColorIs(ComputedStyle style, string property, Color expected)
        {
            Color actual = CssValues.ColorValue(style.Get(property), Color.Empty);
            Require(actual.ToArgb() == expected.ToArgb(), property + " expected " + expected + ", got " + style.Get(property));
        }

        private static void HtmlTests(Suite s)
        {
            s.Check("HTML quoted delimiter, entities, boolean attrs, void image", delegate
            {
                Node doc = HtmlParser.Parse("<p id='a' title='1 > 0 &amp; 2' hidden>Hello &amp; &#65;<img src='pic.png'>tail</p>");
                Node p = ById(doc, "a"), image = First(p, "img");
                Require(p.Attr("title") == "1 > 0 & 2", "Quoted attribute/entity was damaged.");
                Require(p.Attributes.ContainsKey("hidden"), "Boolean attribute missing.");
                Require(p.TextContent() == "Hello & Atail", "Text entity decoding or void element failed.");
                Require(image.Children.Count == 0 && image.Parent == p && p.Children[p.Children.Count - 1].IsText, "Image swallowed trailing text.");
            });
            s.Check("HTML raw script/style and RCDATA title", delegate
            {
                Node doc = HtmlParser.Parse("<title>A &amp; B</title><style>p::before { content:'<div>'; }</style><script>if (a < b) x = '<p>'; &amp;</script><p>safe</p>");
                Require(First(doc, "title").TextContent() == "A & B", "Title entity decoding failed.");
                Require(First(doc, "style").TextContent().Contains("'<div>'"), "Style raw text became elements.");
                Require(First(doc, "script").TextContent().Contains("&amp;"), "Script must preserve raw entities.");
                Require(CountTag(doc, "p") == 1 && CountTag(doc, "div") == 0, "Raw text generated markup.");
            });
            s.Check("HTML implicit paragraph/list closure and parent integrity", delegate
            {
                Node doc = HtmlParser.Parse("<p id=a>one<p id=b>two<ul><li id=c>three<li id=d>four</ul>");
                Require(ById(doc, "a").Parent == ById(doc, "b").Parent, "Optional paragraph ends did not create siblings.");
                Require(ById(doc, "c").Parent == ById(doc, "d").Parent, "Optional list ends did not create siblings.");
                foreach (Node n in doc.Descendants()) foreach (Node child in n.Children) Require(child.Parent == n, "Parent/child relationship inconsistent.");
                Require(CountTag(doc, "html") == 1 && CountTag(doc, "head") == 1 && CountTag(doc, "body") == 1, "Document normalization failed.");
            });
            s.Check("HTML comments and malformed input recover without losing later text", delegate
            {
                Node doc = HtmlParser.Parse("<!doctype html><!-- <h1>not visible</h1> --><div>2 < 3 &lt; 4</div><p>last");
                Require(CountTag(doc, "h1") == 0, "Comment content was parsed.");
                Require(doc.TextContent().Contains("2 < 3 < 4") && doc.TextContent().Contains("last"), "Recoverable text was lost.");
            });
        }

        private static void CssTests(Suite s)
        {
            s.Check("CSS tag/class/ID specificity and equal-specificity source order", delegate
            {
                Node doc = HtmlParser.Parse("<p id=x class=note>A</p><p id=y class=note>B</p>");
                var styles = Style(doc, "#x { color:red } .note {color:green} p {color:black} .note {color:blue}", 400);
                ColorIs(styles[ById(doc, "x")], "color", Color.Red);
                ColorIs(styles[ById(doc, "y")], "color", Color.Blue);
            });
            s.Check("CSS inline styles and important declarations", delegate
            {
                Node doc = HtmlParser.Parse("<p id=x style='color:green'>A</p><p id=y style='color:green !important'>B</p>");
                var styles = Style(doc, "p {color:red !important} #y {color:blue !important}", 400);
                ColorIs(styles[ById(doc, "x")], "color", Color.Red);
                ColorIs(styles[ById(doc, "y")], "color", Color.Green);
            });
            s.Check("CSS shorthand order, inheritance and relative font size", delegate
            {
                Node doc = HtmlParser.Parse("<div id=p><span id=c>child</span></div>");
                var styles = Style(doc, "#p {color:purple;font-size:20px;background-color:yellow;margin:8px;margin-left:3px} #c{font-size:150%}", 400);
                ComputedStyle parent = styles[ById(doc, "p")], child = styles[ById(doc, "c")];
                Near(CssValues.Length(parent.Get("margin-left"), 400, 20, -1), 3, "Later longhand failed");
                Near(CssValues.Length(parent.Get("margin-top"), 400, 20, -1), 8, "Shorthand expansion failed");
                ColorIs(child, "color", Color.Purple); Near(child.FontSize, 30, "Inherited relative font size");
                Require(CssValues.ColorValue(child.Get("background-color"), Color.Transparent).A == 0, "Background incorrectly inherited.");
                Require(styles.ContainsKey(First(ById(doc, "c"), "#text")), "Text node style missing.");
            });
            s.Check("CSS compound and descendant selectors", delegate
            {
                Node doc = HtmlParser.Parse("<div class=outer><span id=a class='one two'>A</span></div><span id=b class=two>B</span>");
                var styles = Style(doc, ".one.two{font-weight:bold}.outer .two{color:red}", 400);
                string weight = styles[ById(doc, "a")].Get("font-weight");
                Require(weight == "bold" || weight == "700", "Compound selector failed.");
                ColorIs(styles[ById(doc, "a")], "color", Color.Red);
                Require(CssValues.ColorValue(styles[ById(doc, "b")].Get("color"), Color.Black).ToArgb() != Color.Red.ToArgb(), "Descendant leaked outside ancestor.");
            });
            s.Check("CSS unsupported selectors do not accidentally match prefixes", delegate
            {
                Node doc = HtmlParser.Parse("<p id=x>safe</p>");
                var styles = Style(doc, "p {color:black} p::before {color:red} p:unimplemented {color:blue}", 400);
                ColorIs(styles[ById(doc, "x")], "color", Color.Black);
            });
            s.Check("CSS screen media width re-evaluates at resize", delegate
            {
                Node doc = HtmlParser.Parse("<p id=x>A</p>");
                string css = "p{color:black}@media screen and (min-width:500px){p{color:red}}@media print{p{color:blue}}";
                ColorIs(Style(doc, css, 700)[ById(doc, "x")], "color", Color.Red);
                ColorIs(Style(doc, css, 300)[ById(doc, "x")], "color", Color.Black);
            });
        }

        private static LoadedPage Page(string html)
        { return new LoadedPage { Url = "https://example.test/nested/page", BaseUrl = "https://example.test/nested/page", Source = html, Document = HtmlParser.Parse(html) }; }
        private static LayoutResult Layout(LoadedPage page, string css, float width)
        {
            using (var bitmap = new Bitmap(1, 1)) using (Graphics g = Graphics.FromImage(bitmap))
            {
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                return LayoutEngine.Layout(page, Style(page.Document, "body{margin:0} " + css, width), width, g);
            }
        }
        private static LayoutBox Box(LayoutResult result, Node node)
        { foreach (LayoutBox box in result.Boxes) if (box.Node == node) return box; throw new InvalidOperationException("Missing layout box for " + node); }

        private static void LayoutTests(Suite s)
        {
            s.Check("Layout content-box dimensions, margins and following sibling", delegate
            {
                using (LoadedPage page = Page("<div id=x>x</div><div id=y>next</div>"))
                {
                    LayoutResult result = Layout(page, "#x{width:120px;height:40px;padding:10px;border:2px solid black;margin:5px} #y{margin:0}", 400);
                    LayoutBox x = Box(result, ById(page.Document, "x")), y = Box(result, ById(page.Document, "y"));
                    Near(x.Bounds.X, 5, "Margin left"); Near(x.Bounds.Y, 5, "Margin top"); Near(x.Bounds.Width, 144, "Border width"); Near(x.Bounds.Height, 64, "Border height");
                    Near(x.Content.X, 17, "Content origin"); Near(x.Content.Width, 120, "Content width"); Near(y.Bounds.Y, 74, "Following block/margin flow");
                }
            });
            s.Check("Layout border-box and percentage widths", delegate
            {
                using (LoadedPage page = Page("<div id=x><div id=y>inner</div></div>"))
                {
                    LayoutResult result = Layout(page, "#x{width:200px;height:80px;box-sizing:border-box;padding:10px;border:2px solid black} #y{width:50%}", 400);
                    LayoutBox x = Box(result, ById(page.Document, "x")), y = Box(result, ById(page.Document, "y"));
                    Near(x.Bounds.Width, 200, "Border-box width"); Near(x.Bounds.Height, 80, "Border-box height"); Near(x.Content.Width, 176, "Border-box content width"); Near(y.Content.Width, 88, "Percentage against containing content");
                }
            });
            s.Check("Layout hidden subtree produces no boxes, text or link targets", delegate
            {
                using (LoadedPage page = Page("<div id=x><a href='/bad'>HIDDEN</a></div><p id=y>visible</p>"))
                {
                    LayoutResult result = Layout(page, "#x{display:none}p{margin:0}", 300);
                    foreach (DisplayItem item in result.Items) Require(item.Text == null || !item.Text.Contains("HIDDEN"), "Hidden text was painted.");
                    foreach (LayoutBox box in result.Boxes) Require(box.Node != ById(page.Document, "x"), "Hidden box survived.");
                    Require(result.Links.Count == 0, "Hidden link was clickable."); Near(Box(result, ById(page.Document, "y")).Bounds.Y, 0, "Hidden subtree occupied height");
                }
            });
            s.Check("Layout wrapped nested hyperlink retains fragment hit targets", delegate
            {
                using (LoadedPage page = Page("<div style='height:250px'></div><p id=p><a href='../target'><strong>alpha beta gamma delta epsilon zeta</strong></a></p>"))
                {
                    LayoutResult result = Layout(page, "p{margin:0;font-size:18px}", 110); var tops = new HashSet<int>();
                    Require(result.Links.Count >= 4, "Expected separate linked text fragments.");
                    foreach (HitRegion hit in result.Links)
                    {
                        Require(hit.Href == "../target", "Nested anchor href was lost.");
                        Require(result.HitTest(hit.Bounds.X + hit.Bounds.Width / 2, hit.Bounds.Y + hit.Bounds.Height / 2) != null, "Document-space hit test failed.");
                        tops.Add((int)Math.Round(hit.Bounds.Y));
                        // UI converts viewport y to document y by adding its scroll offset.
                        float viewportY = hit.Bounds.Y + hit.Bounds.Height / 2 - 240;
                        Require(result.HitTest(hit.Bounds.X + hit.Bounds.Width / 2, viewportY + 240) != null, "Scrolled coordinate conversion failed.");
                    }
                    Require(tops.Count >= 2, "Link did not wrap onto multiple lines.");
                    Require(result.HitTest(109, 248) == null, "Blank gap became clickable.");
                }
            });
            s.Check("Layout emergency wrapping preserves all long-token text", delegate
            {
                string token = new string('W', 120);
                using (LoadedPage page = Page("<p>" + token + "</p>"))
                {
                    LayoutResult result = Layout(page, "p{margin:0;font-size:16px}", 55); var reconstructed = new StringBuilder(); int fragments = 0;
                    foreach (DisplayItem item in result.Items) if (item.Kind == "text")
                    { reconstructed.Append(item.Text); fragments++; Require(item.Bounds.Right <= 56, "Long token overflowed narrow viewport."); }
                    Require(reconstructed.ToString() == token && fragments > 1, "Emergency wrapping lost/repeated text.");
                    Require(result.Height > 50 && result.Height < 10000, "Long token did not make bounded progress.");
                }
            });
            s.Check("Layout intrinsic image aspect ratio and linked image hit testing", delegate
            {
                using (LoadedPage page = Page("<a href='/image'><img id=x src='picture.png' style='width:80px'></a>"))
                {
                    string address = UrlTools.Resolve(page.BaseUrl, "picture.png");
                    page.Images[address] = new ImageResource { Url = address, Bitmap = new Bitmap(40, 20) };
                    LayoutResult result = Layout(page, "", 300); LayoutBox box = Box(result, ById(page.Document, "x"));
                    Near(box.Content.Width, 80, "Image CSS width"); Near(box.Content.Height, 40, "Image intrinsic aspect ratio");
                    HitRegion hit = result.HitTest(box.Content.X + 20, box.Content.Y + 20);
                    Require(hit != null && hit.Href == "/image", "Linked image not clickable.");
                }
            });
            s.Check("Layout collapsed whitespace across inline node boundaries", delegate
            {
                using (LoadedPage page = Page("<p>alpha <span>  beta</span>   gamma</p>"))
                {
                    LayoutResult result = Layout(page, "p{margin:0}", 500); var visible = new StringBuilder();
                    foreach (DisplayItem item in result.Items) if (item.Kind == "text") visible.Append(item.Text);
                    Require(visible.ToString() == "alpha beta gamma", "Expected collapsed inline whitespace, got [" + visible + "].");
                }
            });
            s.Check("Layout emoji tokens make progress at one-pixel width", delegate
            {
                string token = "\ud83d\ude00\ud83d\ude00\ud83d\ude00";
                using (LoadedPage page = Page("<p>" + token + "</p>"))
                {
                    LayoutResult result = Layout(page, "p{margin:0}", 1); var text = new StringBuilder(); int pieces = 0;
                    foreach (DisplayItem item in result.Items) if (item.Kind == "text")
                    {
                        text.Append(item.Text); pieces++;
                        Require(item.Text.Length == 2 && Char.IsSurrogatePair(item.Text, 0), "Emergency wrapping split a surrogate pair.");
                    }
                    Require(text.ToString() == token && pieces == 3 && result.Height < 1000, "Emoji wrapping lost text or failed to progress.");
                }
            });
            s.Check("Layout explicit inline-block occupies its own width", delegate
            {
                using (LoadedPage page = Page("<p><span id=x>one</span>tail</p>"))
                {
                    LayoutResult result = Layout(page, "p{margin:0}#x{display:inline-block;width:120px}", 500);
                    LayoutBox box = Box(result, ById(page.Document, "x")); Near(box.Content.Width, 120, "Inline-block content width");
                    DisplayItem tail = null; foreach (DisplayItem item in result.Items) if (item.Kind == "text" && item.Text == "tail") tail = item;
                    Require(tail != null, "Following inline text missing."); Near(tail.Bounds.X, 120, "Inline-block reserved containing width rather than its own width");
                    Require(tail.Bounds.Y < box.Bounds.Bottom + 1, "Following inline content unexpectedly wrapped.");
                }
            });
            s.Check("Layout block image percentage resolves once", delegate
            {
                using (LoadedPage page = Page("<img id=x src='picture.png'>"))
                {
                    string address = UrlTools.Resolve(page.BaseUrl, "picture.png");
                    page.Images[address] = new ImageResource { Url = address, Bitmap = new Bitmap(400, 200) };
                    LayoutResult result = Layout(page, "#x{display:block;width:50%}", 400); DisplayItem image = null;
                    foreach (DisplayItem item in result.Items) if (item.Kind == "image") image = item;
                    Require(image != null, "Block image missing."); Near(image.Bounds.Width, 200, "Image percentage width resolved twice"); Near(image.Bounds.Height, 100, "Block image aspect ratio");
                }
            });
            s.Check("Layout zero-size image emits no drawing or click target", delegate
            {
                using (LoadedPage page = Page("<a href='/target'><img id=x src='picture.png'></a>"))
                {
                    string address = UrlTools.Resolve(page.BaseUrl, "picture.png");
                    page.Images[address] = new ImageResource { Url = address, Bitmap = new Bitmap(40, 20) };
                    LayoutResult result = Layout(page, "#x{width:0;height:0}", 300);
                    foreach (DisplayItem item in result.Items) Require(item.Kind != "image", "Zero-size image would be passed to graphics drawing.");
                    Require(result.Links.Count == 0, "Zero-size image created a click target.");
                }
            });
            s.Check("Painting own display list yields backgrounds and borders", delegate
            {
                using (LoadedPage page = Page("<div id=x></div>"))
                using (var bitmap = new Bitmap(180, 100)) using (Graphics graphics = Graphics.FromImage(bitmap))
                {
                    LayoutResult result = Layout(page, "#x{width:100px;height:50px;background-color:#f04030;border:2px solid black}", 180);
                    graphics.Clear(Color.White); Painter.Paint(graphics, result, page, new RectangleF(0, 0, 180, 100));
                    Require(bitmap.GetPixel(20, 20).ToArgb() == Color.FromArgb(240, 64, 48).ToArgb(), "Background missing/incorrect draw order.");
                    Require(bitmap.GetPixel(0, 0).ToArgb() == Color.Black.ToArgb(), "Border missing.");
                    Require(bitmap.GetPixel(150, 80).ToArgb() == Color.White.ToArgb(), "Painting escaped box.");
                }
            });
        }

        private static void HistoryTests(Suite s)
        {
            s.Check("History commit/back/forward preserve scroll and truncate future", delegate
            {
                var history = new NavigationHistory(); Require(history.Current == null && !history.CanBack && !history.CanForward, "Empty history invalid.");
                history.Commit("https://example.test/a"); history.SaveScroll(120);
                history.Commit("https://example.test/b"); history.SaveScroll(240);
                Require(history.Back().Url.EndsWith("/a") && history.Current.Scroll == 120, "Back lost entry/scroll.");
                Require(history.Forward().Url.EndsWith("/b") && history.Current.Scroll == 240, "Forward lost entry/scroll.");
                history.Back(); history.Commit("https://example.test/c");
                Require(history.Entries.Count == 2 && !history.CanForward && history.Current.Url.EndsWith("/c") && history.Current.Scroll == 0, "New navigation did not truncate future/reset scroll.");
                Require(history.Back() != null && history.Back() == null && history.Current.Url.EndsWith("/a"), "Back boundary moved history.");
            });
        }

        private static void NetworkTests(Suite s)
        {
            s.Check("URL resolution, normalization, fragments and unsupported schemes", delegate
            {
                Require(UrlTools.Resolve("https://example.test/a/b", "../c?q=1#x") == "https://example.test/c?q=1#x", "Relative URL failed.");
                Require(UrlTools.Resolve("https://example.test/a/b", "//cdn.test/x") == "https://cdn.test/x", "Protocol-relative URL failed.");
                Require(UrlTools.Resolve("https://example.test/a/b", "#section") == "https://example.test/a/b#section", "Fragment URL failed.");
                Require(UrlTools.Resolve("https://example.test/a/b", "javascript:alert(1)") == "", "Unsupported scheme accepted.");
                Require(UrlTools.Normalize("example.test") == "https://example.test/", "Bare host failed.");
            });
            s.Check("Networking redirect final URL, base element, CSS order and image errors", delegate
            {
                using (var server = new TestServer()) using (var loader = new PageLoader())
                using (LoadedPage page = loader.Load(server.Root + "redirect", CancellationToken.None))
                {
                    Require(String.IsNullOrEmpty(page.Error), "Document failed: " + page.Error);
                    Require(page.Url == server.Root + "nested/page", "Final redirect URL was not retained.");
                    Require(page.BaseUrl == server.Root + "nested/assets/", "Base element not resolved after redirect.");
                    Require(page.Title == "Loopback & resources", "Title/entity failed.");
                    Require(page.Stylesheets.Count == 3, "Expected linked/embedded/linked source order.");
                    Require(page.Stylesheets[0].Text.Contains("red") && page.Stylesheets[1].Text.Contains("green") && page.Stylesheets[2].Text.Contains("blue"), "Stylesheet DOM order was lost.");
                    ColorIs(CssEngine.Compute(page.Document, page.Stylesheets, 600)[ById(page.Document, "x")], "color", Color.Blue);
                    string ok = server.Root + "nested/assets/picture.png";
                    Require(page.Images.ContainsKey(ok) && page.Images[ok].Bitmap != null, "Relative image failed.");
                    Near(page.Images[ok].Width, 20, "Decoded image width"); Near(page.Images[ok].Height, 10, "Decoded image height");
                    Require(server.Count("/nested/assets/picture.png") == 1, "Duplicate image was fetched twice.");
                    Require(page.Images[server.Root + "nested/assets/broken.png"].Bitmap == null && !String.IsNullOrEmpty(page.Images[server.Root + "nested/assets/broken.png"].Error), "Corrupt image error missing.");
                    Require(page.Images[server.Root + "nested/assets/missing.png"].Bitmap == null, "Missing image unexpectedly decoded.");
                    Require(server.Count("/nested/assets/print.css") == 0, "Print-only stylesheet fetched for screen.");
                    bool missingRecorded = false; foreach (ResourceRecord record in page.Resources) if (record.Url.EndsWith("missing.png") && record.Status == 404 && !String.IsNullOrEmpty(record.Error)) missingRecorded = true;
                    Require(missingRecorded, "Resource 404 was not recorded.");
                    LayoutResult result = LayoutEngineWithPageCss(page, 600); Require(result.Items.Count > 0, "Resource failure stopped rendering.");
                }
            });
            s.Check("Networking HTTP document failure becomes usable error tree", delegate
            {
                using (var server = new TestServer()) using (var loader = new PageLoader())
                using (LoadedPage page = loader.Load(server.Root + "absent", CancellationToken.None))
                {
                    Require(!String.IsNullOrEmpty(page.Error) && page.Error.Contains("404"), "HTTP failure not surfaced.");
                    Require(page.Document != null && page.Document.TextContent().Contains("Page could not be loaded"), "Error page tree missing.");
                    Require(LayoutEngineWithPageCss(page, 500).Items.Count > 0, "Error page could not be painted.");
                }
            });
            s.Check("Networking caller cancellation is propagated", delegate
            {
                using (var loader = new PageLoader()) using (var cancellation = new CancellationTokenSource())
                {
                    cancellation.Cancel(); bool cancelled = false;
                    try { using (LoadedPage page = loader.Load("https://example.test/", cancellation.Token)) { } }
                    catch (OperationCanceledException) { cancelled = true; }
                    Require(cancelled, "Cancellation was converted to error page.");
                }
            });
        }
        private static LayoutResult LayoutEngineWithPageCss(LoadedPage page, float width)
        {
            using (var bitmap = new Bitmap(1, 1)) using (Graphics graphics = Graphics.FromImage(bitmap))
                return LayoutEngine.Layout(page, CssEngine.Compute(page.Document, page.Stylesheets, width), width, graphics);
        }

        // A minimal test-only HTTP server avoids HttpListener URL reservation/admin requirements.
        // Every response closes its connection and supplies Content-Length.
        private sealed class TestServer : IDisposable
        {
            private readonly TcpListener listener;
            private readonly Thread worker;
            private readonly Dictionary<string, int> requests = new Dictionary<string, int>();
            private readonly byte[] png;
            private volatile bool stopping;
            public readonly string Root;
            public TestServer()
            {
                using (var bitmap = new Bitmap(20, 10)) using (Graphics graphics = Graphics.FromImage(bitmap))
                using (var bytes = new MemoryStream()) { graphics.Clear(Color.DarkOrange); bitmap.Save(bytes, ImageFormat.Png); png = bytes.ToArray(); }
                listener = new TcpListener(IPAddress.Loopback, 0);
                try { listener.Start(); }
                catch (SocketException ex)
                {
                    if (ex.SocketErrorCode == SocketError.AccessDenied) throw new SkipException("Platform forbids loopback binding: " + ex.Message);
                    throw;
                }
                Root = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/";
                worker = new Thread(Serve); worker.IsBackground = true; worker.Start();
            }
            public int Count(string path) { lock (requests) { int value; return requests.TryGetValue(path, out value) ? value : 0; } }
            private void Serve()
            {
                while (!stopping)
                {
                    TcpClient connection = null;
                    try
                    {
                        connection = listener.AcceptTcpClient(); connection.ReceiveTimeout = 3000; connection.SendTimeout = 3000;
                        using (connection) using (NetworkStream stream = connection.GetStream())
                        using (var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true))
                        {
                            string line = reader.ReadLine(); if (line == null) continue;
                            string[] parts = line.Split(' '); if (parts.Length < 2) continue;
                            string path = parts[1]; Uri address; if (Uri.TryCreate(path, UriKind.Absolute, out address)) path = address.PathAndQuery;
                            while (!String.IsNullOrEmpty(reader.ReadLine())) { }
                            lock (requests) { int count; requests.TryGetValue(path, out count); requests[path] = count + 1; }
                            Respond(stream, path);
                        }
                    }
                    catch (SocketException) { if (stopping) return; }
                    catch (IOException) { }
                    catch (ObjectDisposedException) { if (stopping) return; }
                    finally { if (connection != null) connection.Close(); }
                }
            }
            private void Respond(Stream stream, string path)
            {
                int status = 200; string type = "text/html; charset=utf-8", extra = ""; byte[] body;
                if (path == "/redirect") { status = 302; extra = "Location: /nested/page\r\n"; body = new byte[0]; }
                else if (path == "/nested/page") body = Encoding.UTF8.GetBytes("<!doctype html><html><head><title>Loopback &amp; resources</title><base href='assets/'><link rel='stylesheet' href='first.css'><style>p{color:green}</style><link rel=stylesheet href='last.css'><link rel=stylesheet href='print.css' media=print></head><body><p id=x>network works</p><img src='picture.png'><img src='picture.png'><img src='broken.png' alt='bad'><img src='missing.png' alt='missing'><a href='../target'>relative link</a></body></html>");
                else if (path == "/nested/assets/first.css") { type = "text/css"; body = Encoding.UTF8.GetBytes("p { color:red }"); }
                else if (path == "/nested/assets/last.css") { type = "text/css"; body = Encoding.UTF8.GetBytes("p { color:blue }"); }
                else if (path == "/nested/assets/picture.png") { type = "image/png"; body = png; }
                else if (path == "/nested/assets/broken.png") { type = "image/png"; body = Encoding.ASCII.GetBytes("not a png"); }
                else { status = 404; body = Encoding.UTF8.GetBytes("missing"); }
                string reason = status == 200 ? "OK" : status == 302 ? "Found" : "Not Found";
                byte[] header = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + " " + reason + "\r\nContent-Type: " + type + "\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n" + extra + "\r\n");
                stream.Write(header, 0, header.Length); stream.Write(body, 0, body.Length); stream.Flush();
            }
            public void Dispose()
            { stopping = true; listener.Stop(); worker.Join(1000); }
        }
    }
}
