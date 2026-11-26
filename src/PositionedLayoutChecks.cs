using System;
using System.Collections.Generic;
using System.Drawing;

namespace TraceBrowser
{
    // Only the engine's own document geometry, display items, hit tests and paint
    // are inspected; no system browser is involved in these positioning checks.
    public static class PositionedLayoutChecks
    {
        public static void Run(Action<string, Action> check)
        {
            check("Offscreen fixed drawers cannot shrink header rows or use a positioned ancestor as origin",delegate
            {
                using(var scene=new Scene("<div id='header'><div id='primary'>Primary</div><div id='secondary'>Secondary</div><aside id='drawer'>Drawer</aside></div>",
                    "#header{position:relative;display:flex;flex-direction:column;width:200px;height:100px;margin-left:30px}#primary{height:60px}#secondary{height:40px}#drawer{position:fixed;right:-40px;top:0;width:20px;height:100%}",400))
                {
                    RectangleF primary=scene.Box("primary").Bounds,secondary=scene.Box("secondary").Bounds,drawer=scene.Box("drawer").Bounds;
                    Near(primary.Height,60,"Fixed drawer shrank the main toolbar");
                    Near(secondary.Height,40,"Fixed drawer shrank the secondary toolbar");
                    Near(secondary.Top,primary.Bottom,"Header rows overlap");
                    Near(drawer.Left,420,"Fixed origin incorrectly used the positioned 200px parent");
                    Near(drawer.Top,0,"Fixed top ignored initial containing block");
                }
            });
            check("Absolute boxes do not consume normal-flow height or displace following siblings", delegate
            {
                using (var scene = new Scene("<div id='host'><div id='before'></div><div id='absolute'></div><div id='after'></div></div><div id='following'></div>",
                    "#host{position:relative;width:300px}#before{height:20px}#absolute{position:absolute;left:0;top:0;width:60px;height:200px}#after{height:25px}#following{height:10px}", 400))
                {
                    RectangleF host = scene.Box("host").Bounds, before = scene.Box("before").Bounds, after = scene.Box("after").Bounds;
                    Near(host.Height, 45, "Absolute content increased parent flow height");
                    Near(after.Top, before.Bottom, "Absolute box inserted normal-flow space");
                    Near(scene.Box("following").Bounds.Top, host.Bottom, "Following sibling displaced by absolute content");
                    Near(scene.Box("absolute").Bounds.Top, host.Top, "Explicit absolute top ignored");
                    Near(scene.Box("absolute").Bounds.Height, 200, "Explicit absolute height lost");
                }
            });
            check("Absolute left and right use nearest positioned ancestor padding box through static wrappers", delegate
            {
                using (var scene = new Scene("<div id='host'><div id='static'><div id='absolute'></div></div></div>",
                    "#host{position:relative;width:200px;height:120px;padding:10px;border:2px solid black;margin-left:20px}" +
                    "#static{margin-left:30px;margin-top:40px;height:60px}#absolute{position:absolute;left:15px;right:25px;top:12px;height:20px;padding:4px;border:3px solid blue}", 420))
                {
                    RectangleF host = scene.Box("host").Bounds, absolute = scene.Box("absolute").Bounds;
                    float paddingLeft = host.Left + 2, paddingRight = host.Right - 2;
                    Near(absolute.Left, paddingLeft + 15, "Static wrapper became containing block or padding origin is wrong");
                    Near(absolute.Top, host.Top + 2 + 12, "Top offset must use the ancestor padding edge");
                    Near(absolute.Right, paddingRight - 25, "Right offset did not constrain automatic width");
                    Near(absolute.Width, 180, "Opposing offsets must reserve the border-box width");
                    Near(scene.Box("absolute").Content.Width, 166, "Opposing offsets ignored child padding/borders");
                }
            });
            check("Absolute right and bottom anchor known border-box dimensions", delegate
            {
                using (var scene = new Scene("<div id='host'><div id='absolute'></div></div>",
                    "#host{position:relative;width:240px;height:160px;padding:12px;border:2px solid black;margin:15px}" +
                    "#absolute{position:absolute;right:17px;bottom:19px;width:50px;height:30px;padding:4px;border:3px solid blue}", 440))
                {
                    RectangleF host = scene.Box("host").Bounds, absolute = scene.Box("absolute").Bounds;
                    Near(absolute.Right, host.Right - 2 - 17, "Right anchor excludes parent border");
                    Near(absolute.Bottom, host.Bottom - 2 - 19, "Bottom anchor excludes parent border");
                    Near(absolute.Width, 64, "Right positioning changed the explicit content width");
                    Near(absolute.Height, 44, "Bottom positioning changed the explicit content height");
                }
            });
            check("Absolute percentage offsets and translate center own border box and real images", delegate
            {
                using (var scene = new Scene("<div id='host'><div id='absolute'></div></div>",
                    "#host{position:relative;width:300px;height:200px;padding:10px;border:2px solid black}" +
                    "#absolute{position:absolute;left:50%;top:50%;width:80px;height:40px;padding:5px;border:2px solid blue;transform:translate(-50%,-50%)}", 420))
                {
                    RectangleF host = scene.Box("host").Bounds, absolute = scene.Box("absolute").Bounds;
                    Near(absolute.Left + absolute.Width / 2, host.Left + host.Width / 2, "Horizontal transform used containing width instead of own border box");
                    Near(absolute.Top + absolute.Height / 2, host.Top + host.Height / 2, "Vertical transform used containing height instead of own border box");
                    Near(absolute.Width, 94, "Centered element border width"); Near(absolute.Height, 54, "Centered element border height");
                }
                using (var scene = new Scene("<div id='column'><div id='ratio'><img id='product' src='/product.png'></div></div>",
                    "#column{width:200px}#ratio{position:relative;width:100%;height:0;padding-top:100%;overflow:hidden}" +
                    "#product{position:absolute;top:50%;left:50%;width:80px;height:120px;transform:translate(-50%,-50%)}", 400, true))
                {
                    RectangleF wrapper = scene.Box("ratio").Bounds, product = scene.Box("product").Bounds;
                    Near(wrapper.Height, 200, "Percentage padding must preserve the square image wrapper");
                    Near(product.Left, wrapper.Left + 60, "Product image horizontal center");
                    Near(product.Top, wrapper.Top + 40, "Product image vertical center");
                    DisplayItem image = null;
                    foreach (DisplayItem item in scene.Layout.Items) if (item.Kind == "image" && item.Node.Attr("id") == "product") image = item;
                    Require(image != null, "Loaded product image was not painted");
                    Near(image.Bounds.Width, 80, "Painted product image width"); Near(image.Bounds.Height, 120, "Painted product image height");
                    Require(Contains(wrapper, image.Bounds), "Absolute image was clipped after incorrect placement");
                }
            });
            check("Nested absolute children resolve against the final positioned parent geometry", delegate
            {
                using (var scene = new Scene("<div id='host'><div id='parent'><div id='child'></div></div></div>",
                    "#host{position:relative;width:300px;height:200px;padding:10px;border:2px solid black;margin-left:25px}" +
                    "#parent{position:absolute;left:30px;top:20px;width:120px;height:80px;padding:8px;border:2px solid blue}" +
                    "#child{position:absolute;right:5px;bottom:7px;width:20px;height:10px;background:red}", 460))
                {
                    RectangleF host = scene.Box("host").Bounds, parent = scene.Box("parent").Bounds, child = scene.Box("child").Bounds;
                    Near(parent.Left, host.Left + 2 + 30, "Absolute parent x"); Near(parent.Top, host.Top + 2 + 20, "Absolute parent y");
                    Near(child.Right, parent.Right - 2 - 5, "Nested child used stale or outer containing width");
                    Near(child.Bottom, parent.Bottom - 2 - 7, "Nested child used stale or outer containing height");
                    Require(Contains(parent, child), "Nested positioned child escaped the expected parent");
                }
            });
            check("Positioned overflow clips paint and clickable regions after translation", delegate
            {
                using (var scene = new Scene("<div id='host'><a id='absolute' href='/visible'>Clickable words extend outside the box</a></div>",
                    "#host{position:relative;width:120px;height:60px;overflow:hidden;margin-left:30px;margin-top:20px}" +
                    "#absolute{position:absolute;left:100px;top:10px;width:100px;height:30px;background:red;color:white;white-space:nowrap}", 400))
                {
                    RectangleF host = scene.Box("host").Bounds, absolute = scene.Box("absolute").Bounds;
                    Near(absolute.Left, host.Left + 100, "Positioned link translation");
                    Require(scene.Layout.Links.Count > 0, "Visible portion of positioned link disappeared");
                    foreach (HitRegion hit in scene.Layout.Links)
                    {
                        Require(Contains(host, hit.Bounds), "Positioned hit region escaped its ancestor clip");
                        Require(hit.Bounds.Left >= absolute.Left - .6f, "Positioned link left hit at its old origin");
                    }
                    HitRegion visible = scene.Layout.HitTest(absolute.Left + 5, absolute.Top + 5);
                    Require(visible != null && visible.Href == "/visible", "Visible translated link is not clickable");
                    Require(scene.Layout.HitTest(host.Right + 5, absolute.Top + 5) == null, "Invisible positioned overflow is clickable");
                    foreach (DisplayItem item in scene.Layout.Items) if (item.Node == scene.Node("absolute"))
                        Require(item.Clip.HasValue && Contains(host, item.Clip.Value), "Positioned paint clip stayed at its original coordinates");
                    scene.Paint();
                    Color ink = scene.Bitmap.GetPixel((int)absolute.Left + 5, (int)absolute.Bottom - 3);
                    Require(ink.R > 200 && ink.G < 40 && ink.B < 40, "Visible part of translated red link background did not paint");
                    for (int x = (int)host.Right + 1; x < (int)host.Right + 30; x++)
                        Require(scene.Bitmap.GetPixel(x, (int)absolute.Top + 8).ToArgb() == Color.White.ToArgb(), "Positioned ink leaked outside overflow clip");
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
            public readonly Bitmap Bitmap = new Bitmap(700, 500);
            private readonly Graphics graphics;
            private readonly LoadedPage page;
            public readonly LayoutResult Layout;
            public Scene(string html, string css, float width) : this(html, css, width, false) { }
            public Scene(string html, string css, float width, bool image)
            {
                page = new LoadedPage { Document = HtmlParser.Parse("<body>" + html + "</body>"), BaseUrl = "https://example.test/position" };
                if (image) page.Images.Add("https://example.test/product.png", new ImageResource { Url = "https://example.test/product.png", Bitmap = new Bitmap(80, 120) });
                graphics = Graphics.FromImage(Bitmap);
                graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                var styles = CssEngine.Compute(page.Document, new List<CssSource> { new CssSource("body{margin:0;font:16px Arial}div,a,img{box-sizing:content-box}" + css, page.BaseUrl) }, width);
                Layout = LayoutEngine.Layout(page, styles, width, graphics);
            }
            public Node Node(string id)
            { foreach (Node node in page.Document.Descendants()) if (node.Attr("id") == id) return node; throw new InvalidOperationException("Missing node #" + id); }
            public LayoutBox Box(string id)
            { Node node = Node(id); foreach (LayoutBox box in Layout.Boxes) if (box.Node == node) return box; throw new InvalidOperationException("Missing box #" + id); }
            public void Paint() { graphics.Clear(Color.White); Painter.Paint(graphics, Layout, page, new RectangleF(0, 0, Bitmap.Width, Bitmap.Height)); }
            public void Dispose() { graphics.Dispose(); Bitmap.Dispose(); page.Dispose(); }
        }
    }
}
