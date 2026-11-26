using System;
using System.Collections.Generic;
using System.Drawing;

namespace TraceBrowser
{
    public static class PercentageHeightChecks
    {
        public static void Run(Action<string, Action> check)
        {
            check("Percentage child height resolves against definite parent content height", delegate
            {
                using (var scene = new Scene("<div id='parent'><div id='child'>Child</div><div id='following'>Following</div></div>",
                    "#parent{width:300px;height:200px;padding:10px;border:2px solid black}" +
                    "#child{height:50%;padding:3px;border:1px solid blue}#following{height:20px}", false))
                {
                    LayoutBox parent = scene.Box("parent"), child = scene.Box("child");
                    Near(parent.Content.Height, 200, "Definite parent content height");
                    Near(parent.Bounds.Height, 224, "Parent padding and border extent");
                    Near(child.Content.Height, 100, "Percentage height included ancestor padding or border");
                    Near(child.Bounds.Height, 108, "Child box model around percentage content height");
                    Near(child.Bounds.Top, parent.Content.Top, "Child content flow origin");
                    Near(scene.Box("following").Bounds.Top, child.Bounds.Bottom, "Following block ignored resolved height");
                }
            });
            check("Percentage inline-block heights are equal despite content and propagate nested bases", delegate
            {
                using (var scene = new Scene("<div id='parent'><div id='first'><div id='half'><div id='quarter'>Short</div></div></div>" +
                    "<div id='second'><div>One line</div><div>Another line</div><div>A third line</div></div></div>",
                    "#parent{width:420px;height:200px}#first,#second{display:inline-block;width:180px;height:100%;vertical-align:top}" +
                    "#half,#quarter{height:50%}", false))
                {
                    LayoutBox parent = scene.Box("parent"), first = scene.Box("first"), second = scene.Box("second");
                    Near(first.Content.Height, 200, "First inline-block resolved height");
                    Near(second.Content.Height, 200, "Second inline-block incorrectly used natural text height");
                    Near(first.Bounds.Top, second.Bounds.Top, "Equal-height inline siblings are not on the same line");
                    Require(first.Bounds.Right <= second.Bounds.Left + .6f, "Inline percentage-height siblings overlap horizontally");
                    Near(first.Bounds.Top, parent.Content.Top, "Inline group lost parent origin");
                    Near(scene.Box("half").Content.Height, 100, "Nested percentage failed to receive definite inline-block height");
                    Near(scene.Box("quarter").Content.Height, 50, "Second nested percentage reused outer height");
                }
            });
            check("Percentage height under an automatic-height parent preserves natural content", delegate
            {
                using (var scene = new Scene("<div id='parent'><div id='child'><div id='natural'>Natural content</div></div></div><div id='following'>Following</div>",
                    "#parent{width:240px}#child{height:50%}#natural{height:40px}#following{height:20px}", false))
                {
                    LayoutBox parent = scene.Box("parent"), child = scene.Box("child"), natural = scene.Box("natural");
                    Near(natural.Content.Height, 40, "Natural descendant size");
                    Near(child.Content.Height, 40, "Indefinite percentage collapsed or used an unrelated containing height");
                    Near(parent.Content.Height, 40, "Automatic parent percentage created a cyclic height");
                    Near(scene.Box("following").Bounds.Top, parent.Bounds.Bottom, "Following content displaced by indefinite percentage");
                    Require(scene.Layout.Height >= 60 && scene.Layout.Height < 100, "Indefinite percentages produced an incorrect document extent");
                }
            });
            check("Stretched flex item content height becomes definite for nested percentage image", delegate
            {
                using (var scene = new Scene("<div id='row'><div id='item'><div id='fill'><img id='image' src='/ratio.png'></div></div></div>",
                    "#row{display:flex;width:300px;height:120px;padding:10px;border:2px solid black;align-items:stretch}" +
                    "#item{flex:1;min-width:0;padding:6px;border:4px solid blue}#fill{height:100%}#image{height:100%;width:auto}", true))
                {
                    LayoutBox row = scene.Box("row"), item = scene.Box("item"), fill = scene.Box("fill"), image = scene.Box("image");
                    Near(row.Content.Height, 120, "Flex container content height");
                    Near(item.Bounds.Height, 120, "Flex stretch border-box height");
                    Near(item.Content.Height, 100, "Stretched content height must exclude its padding and border");
                    Near(fill.Content.Height, 100, "Nested percentage did not see the stretched content height");
                    Near(image.Content.Height, 100, "Percentage image used natural or outer container height");
                    Near(image.Content.Width, 200, "Percentage image lost its intrinsic two-to-one aspect ratio");
                    DisplayItem painted = null;
                    foreach (DisplayItem display in scene.Layout.Items) if (display.Kind == "image" && display.Node.Attr("id") == "image") painted = display;
                    Require(painted != null, "Loaded percentage-height image was not painted");
                    Near(painted.Bounds.Height, 100, "Painted image height disagrees with resolved layout");
                    Require(Contains(fill.Content, painted.Bounds), "Percentage image escaped its stretched containing content box");
                }
            });
        }
        private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        private static void Near(float actual, float expected, string message)
        { if (Math.Abs(actual - expected) > .6f) throw new InvalidOperationException(message + ": expected " + expected + ", got " + actual); }
        private static bool Contains(RectangleF outer, RectangleF inner)
        { return inner.Left >= outer.Left - .6f && inner.Top >= outer.Top - .6f && inner.Right <= outer.Right + .6f && inner.Bottom <= outer.Bottom + .6f; }
        private sealed class Scene : IDisposable
        {
            private readonly Bitmap bitmap = new Bitmap(1, 1);
            private readonly Graphics graphics;
            private readonly LoadedPage page;
            public readonly LayoutResult Layout;
            public Scene(string html, string css, bool image)
            {
                page = new LoadedPage { Document = HtmlParser.Parse("<body>" + html + "</body>"), BaseUrl = "https://example.test/heights" };
                if (image) page.Images.Add("https://example.test/ratio.png", new ImageResource { Url = "https://example.test/ratio.png", Bitmap = new Bitmap(80, 40) });
                graphics = Graphics.FromImage(bitmap);
                graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                var styles = CssEngine.Compute(page.Document, new List<CssSource> { new CssSource("body{margin:0;font:16px Arial}div,img{box-sizing:content-box}" + css, page.BaseUrl) }, 500);
                Layout = LayoutEngine.Layout(page, styles, 500, graphics);
            }
            public LayoutBox Box(string id)
            { foreach (LayoutBox box in Layout.Boxes) if (box.Node.Attr("id") == id) return box; throw new InvalidOperationException("Missing box #" + id); }
            public void Dispose() { graphics.Dispose(); bitmap.Dispose(); page.Dispose(); }
        }
    }
}
