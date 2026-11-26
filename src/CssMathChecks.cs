using System;
using System.Collections.Generic;
using System.Drawing;

namespace TraceBrowser
{
    public static class CssMathChecks
    {
        public static void Run(Action<string, Action> check)
        {
            check("CSS calc respects precedence, mixed length units and containing width", delegate
            {
                Near(CssValues.Length("calc((100% - 3 * 20px) / 4)", 1200, 20, -1), 285, "Four equal columns");
                Near(CssValues.Length("calc((100% - 3 * 20px) / 4)", 800, 20, -1), 185, "Responsive columns");
                Near(CssValues.Length("calc(2em + 1rem + 12pt - 10%)", 200, 20, -1), 52, "Mixed units");
                Near(CssValues.Length("calc(100px / 2 / 5 + 3 * 2px)", 200, 16, -1), 16, "Arithmetic associativity");
                Near(CssValues.Length("calc((calc(100% - (11 * 8px)) * .25) + 16px)", 1000, 16, -1), 244, "Nested retail grid expression");
                Near(CssValues.Length("calc(-.1px + 1e1px)", 100, 16, -1), 9.9f, "Signed decimals and exponent");
            });
            check("CSS min max clamp preserve nesting and minimum precedence", delegate
            {
                Near(CssValues.Length("min(600px, 90%)", 400, 16, -1), 360, "Minimum");
                Near(CssValues.Length("max(200px, calc(50% - 10px))", 600, 16, -1), 290, "Maximum");
                Near(CssValues.Length("clamp(14px, min(3em, 30px), 24px)", 400, 16, -1), 24, "Nested clamp");
                Near(CssValues.Length("clamp(40px, 30px, 20px)", 400, 16, -1), 40, "Minimum takes precedence over maximum");
            });
            check("CSS math rejects malformed dimensions and bounded pathological input", delegate
            {
                string deep = "1px"; for (int i = 0; i < 80; i++) deep = "calc(" + deep + ")";
                string[] invalid = { "calc(1px / 0)", "calc(1px * 2px)", "calc(1px / 2px)", "calc(1px + 2)",
                    "calc(1px", "calc()", "min()", "clamp(1px, 2px)", "calc(1px,2px)", "1px + 2px", "(1px)", "calc(1px +)",
                    "calc(1e38px * 1e38)", "calc(2vh + 1px)", "calc(1lh + 2px)", "min(1px,2deg)", "sin(1px)", "NaN", "Infinity", deep };
                foreach (string raw in invalid) Near(CssValues.Length(raw, 500, 16, -321), -321, "Invalid expression " + raw.Substring(0, Math.Min(55, raw.Length)));
                Require(!CssValues.IsLengthValue("12"), "Unitless nonzero declaration accepted as a length");
                Require(CssValues.IsLengthValue("0"), "Unitless zero must remain a valid length");
                Near(CssValues.Length("1e38em", 100, 100, -321), -321, "Unit scaling overflow");
            });
            check("CSS viewport math and nested custom properties resolve before layout", delegate
            {
                Node document = HtmlParser.Parse("<div id=parent><p id=item>Text</p></div>");
                var sources = new List<CssSource> { new CssSource("#parent{--gap:20px;--edge:calc(var(--gap) * 2)}#item{width:calc(50vw - var(--edge));font-size:clamp(14px, 2vw, 24px);line-height:calc(1em + 4px);margin-left:calc(var(--missing, var(--gap)) / 2)}", "test") };
                Node item = Id(document, "item");
                var wide = CssEngine.Compute(document, sources, 1000)[item];
                var narrow = CssEngine.Compute(document, sources, 500)[item];
                Near(CssValues.Length(wide.Get("width"), 100, wide.FontSize, -1), 460, "Viewport width ignores smaller containing width");
                Near(CssValues.Length(narrow.Get("width"), 100, narrow.FontSize, -1), 210, "Viewport width recomputes after resize");
                Near(wide.FontSize, 20, "Responsive font size"); Near(narrow.FontSize, 14, "Minimum font size");
                Near(CssValues.Length(wide.Get("line-height"), 100, 20, -1), 24, "Calculated line height");
                Near(CssValues.Length(wide.Get("margin-left"), 100, 20, -1), 10, "Nested variable fallback");
                var numberHeight = CssEngine.Compute(document, new List<CssSource> { new CssSource("#item{line-height:calc(1 + .5);border-spacing:calc(2px + 2px) calc(1em / 2)}", "test") }, 1000)[item];
                Require(numberHeight.Get("line-height") == "1.5", "Unitless calculated line height became an absolute length");
                Require(numberHeight.Get("border-spacing") == "4px 8px", "Math in paired table spacing remained ambiguous whitespace tokens");
            });
            check("CSS unsupported math retains previous declaration and accepts calculated shorthand", delegate
            {
                Node document = HtmlParser.Parse("<div id=item>Text</div>");
                var sources = new List<CssSource> { new CssSource("#item{width:210px;width:calc(100vh - 20px);width:calc(20px * 2px);max-width:300px;max-width:min(100px,5cqi);padding:calc(1em / 2) 2vw;flex:0 0 calc((100% - 160px)/4);font:700 calc(20px / 2)/calc(1em + 3px) Arial}", "test") };
                var style = CssEngine.Compute(document, sources, 1000)[Id(document, "item")];
                Near(CssValues.Length(style.Get("width"), 600, 16, -1), 210, "Invalid width erased fallback");
                Near(CssValues.Length(style.Get("max-width"), 600, 16, -1), 300, "Unsupported container unit erased fallback");
                Near(CssValues.Length(style.Get("padding-left"), 600, 16, -1), 20, "Viewport shorthand padding");
                Near(CssValues.Length(style.Get("flex-basis"), 600, 16, -1), 110, "Flex math must survive validation at small placeholder widths");
                Near(style.FontSize, 10, "Calculated font shorthand");
                Near(CssValues.Length(style.Get("line-height"), 10, 10, -1), 13, "Font shorthand line height");
            });
            check("CSS calculated retail card widths produce four separate equal columns", delegate
            {
                foreach (float width in new float[] { 1200, 800 })
                using (var page = new LoadedPage { Document = HtmlParser.Parse("<div id=cards><div id=a>One</div><div id=b>Two</div><div id=c>Three</div><div id=d>Four</div></div>") })
                using (var bitmap = new Bitmap(1, 1))
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    page.Stylesheets.Add(new CssSource("body{margin:0}#cards{display:flex;gap:20px}#cards>div{flex:0 0 calc((100% - 60px)/4);min-width:0;padding:10px;box-sizing:border-box}", "test"));
                    var styles = CssEngine.Compute(page.Document, page.Stylesheets, width);
                    LayoutResult result = LayoutEngine.Layout(page, styles, width, graphics);
                    float previousRight = -20;
                    foreach (string id in new[] { "a", "b", "c", "d" })
                    {
                        LayoutBox box = null; foreach (LayoutBox candidate in result.Boxes) if (candidate.Node.Attr("id") == id && candidate.Display != "inline") { box = candidate; break; }
                        Require(box != null, "Missing card " + id);
                        Near(box.Bounds.Width, (width - 60) / 4, "Calculated card width");
                        Near(box.Bounds.Left - previousRight, 20, "Card gap or overlap");
                        Near(box.Bounds.Top, 0, "Cards should occupy one row");
                        previousRight = box.Bounds.Right;
                    }
                    Near(previousRight, width, "Cards overflowed their row");
                }
            });
        }
        private static Node Id(Node document, string id)
        { foreach (Node node in document.Descendants()) if (node.Attr("id") == id) return node; throw new InvalidOperationException("Missing #" + id); }
        private static void Near(float actual, float expected, string message)
        { if (Single.IsNaN(actual) || Math.Abs(actual - expected) > .2f) throw new InvalidOperationException(message + ": expected " + expected + ", got " + actual); }
        private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    }
}
