using System;
using System.Collections.Generic;

namespace TraceBrowser
{
    // Table semantics are generic: no provider names or special search-page rules.
    public static class SearchFormattingChecks
    {
        public static void Run(Action<string, Action> check)
        {
            check("CSS table, row, group, cell and caption UA semantics", delegate
            {
                Node document = HtmlParser.Parse("<table id=t><caption id=cap>Caption</caption><colgroup id=cg><col id=col></colgroup><thead id=head><tr id=hr><th id=header>Title</th></tr></thead><tbody id=body><tr id=row><td id=cell>Text</td></tr></tbody><tfoot id=foot><tr><td>Foot</td></tr></tfoot></table>");
                var styles = Style(document, "");
                string[] ids = { "t", "cap", "cg", "col", "head", "body", "foot", "row", "cell" };
                string[] displays = { "table", "table-caption", "table-column-group", "table-column", "table-header-group", "table-row-group", "table-footer-group", "table-row", "table-cell" };
                for (int i = 0; i < ids.Length; i++) Equal(styles[ById(document, ids[i])].Get("display"), displays[i], ids[i] + " display");
                Equal(styles[ById(document, "t")].Get("border-spacing"), "2px", "Default table spacing");
                Equal(styles[ById(document, "t")].Get("box-sizing"), "border-box", "Table sizing");
                Equal(styles[ById(document, "cell")].Get("padding-left"), "1px", "Default cell padding");
                Equal(styles[ById(document, "header")].Get("text-align"), "center", "Default header alignment");
            });
            check("CSS explicit table display keywords survive parsing and cascade", delegate
            {
                Node document = HtmlParser.Parse("<div id=t><div id=head><div id=row><span id=cell>Text</span></div></div><div id=body></div><div id=foot></div><div id=cap></div></div>");
                var styles = Style(document, "#t{display:TABLE}#head{display:table-header-group}#body{display:table-row-group}#foot{display:table-footer-group}#row{display:table-row}#cell{display:table-cell}#cap{display:table-caption}");
                Equal(styles[ById(document, "t")].Get("display"), "table", "Table display normalization");
                Equal(styles[ById(document, "head")].Get("display"), "table-header-group", "Header display");
                Equal(styles[ById(document, "body")].Get("display"), "table-row-group", "Body display");
                Equal(styles[ById(document, "foot")].Get("display"), "table-footer-group", "Footer display");
                Equal(styles[ById(document, "row")].Get("display"), "table-row", "Row display");
                Equal(styles[ById(document, "cell")].Get("display"), "table-cell", "Cell display");
                Equal(styles[ById(document, "cap")].Get("display"), "table-caption", "Caption display");
            });
            check("CSS legacy table hints preserve separate box and text alignment", delegate
            {
                Node document = HtmlParser.Parse("<table id=t width='50%' cellpadding='7' cellspacing='4' align='center'><tr align='right'><td id=a>A</td><td id=b style='padding:2px;text-align:left'>B</td></tr></table>");
                var styles = Style(document, ""); ComputedStyle table = styles[ById(document, "t")];
                Equal(table.Get("width"), "50%", "Legacy percentage width");
                Equal(table.Get("margin-left"), "auto", "Centered table left margin");
                Equal(table.Get("margin-right"), "auto", "Centered table right margin");
                Equal(table.Get("text-align"), "left", "Table alignment leaked into text");
                Equal(table.Get("border-spacing"), "4px", "Legacy cellspacing");
                Equal(styles[ById(document, "a")].Get("padding-left"), "7px", "Legacy cellpadding");
                Equal(styles[ById(document, "a")].Get("text-align"), "right", "Inherited row alignment");
                Equal(styles[ById(document, "b")].Get("padding-left"), "2px", "Inline padding override");
                Equal(styles[ById(document, "b")].Get("text-align"), "left", "Inline text alignment override");
            });
            check("CSS authored table styles override presentational HTML hints", delegate
            {
                Node document = HtmlParser.Parse("<table id=t width='50%' cellpadding='7' cellspacing='4' align='center'><tr><td id=a>A</td><td id=b style='padding:2px'>B</td></tr></table>");
                var styles = Style(document, "table{width:300px;margin-left:0;border-spacing:1px}td{padding:5px}");
                Equal(styles[ById(document, "t")].Get("width"), "300px", "Authored width override");
                Equal(styles[ById(document, "t")].Get("margin-left"), "0", "Authored margin override");
                Equal(styles[ById(document, "t")].Get("border-spacing"), "1px", "Authored spacing override");
                Equal(styles[ById(document, "a")].Get("padding-left"), "5px", "Authored padding override");
                Equal(styles[ById(document, "b")].Get("padding-left"), "2px", "Inline padding precedence");
            });
            check("CSS nested table cellpadding is scoped to the nearest table", delegate
            {
                Node document = HtmlParser.Parse("<table cellpadding=7><tr><td id=outer><table cellpadding=1><tr><td id=inner>Inner</td></tr></table></td></tr></table>");
                var styles = Style(document, "");
                Equal(styles[ById(document, "outer")].Get("padding-top"), "7px", "Outer cellpadding");
                Equal(styles[ById(document, "inner")].Get("padding-top"), "1px", "Nested cellpadding leaked");
            });
            check("CSS table spacing validation and row vertical alignment inheritance", delegate
            {
                Node document = HtmlParser.Parse("<table id=t><tbody valign=bottom><tr><td id=a>A</td><td id=b valign=top>B</td><td id=c style='vertical-align:middle'>C</td></tr></tbody></table>");
                var styles = Style(document, "table{border-spacing:4px 6px;border-spacing:-1px;border-spacing:10%;border-collapse:COLLAPSE}");
                Equal(styles[ById(document, "t")].Get("border-spacing"), "4px 6px", "Invalid spacing erased useful fallback");
                Equal(styles[ById(document, "t")].Get("border-collapse"), "collapse", "Collapse keyword normalization");
                Equal(styles[ById(document, "a")].Get("vertical-align"), "bottom", "Group/row alignment propagation");
                Equal(styles[ById(document, "b")].Get("vertical-align"), "top", "Legacy cell alignment");
                Equal(styles[ById(document, "c")].Get("vertical-align"), "middle", "Authored cell alignment");
            });
        }
        private static Dictionary<Node, ComputedStyle> Style(Node document, string css)
        { return CssEngine.Compute(document, new List<CssSource> { new CssSource(css, "https://example.test/styles.css") }, 800); }
        private static Node ById(Node document, string id)
        { foreach (Node node in document.Descendants()) if (node.Attr("id") == id) return node; throw new InvalidOperationException("Missing #" + id); }
        private static void Equal(string actual, string expected, string message)
        { if (actual != expected) throw new InvalidOperationException(message + ": expected " + expected + ", got " + actual); }
    }
}
