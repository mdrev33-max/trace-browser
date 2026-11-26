using System;
using System.Collections.Generic;
using System.Text;

namespace TraceBrowser
{
    // A browser user stylesheet for the provider's actual HTML, not a generated
    // results page. Source, document nodes, form ownership and URLs are untouched.
    public static class SearchTheme
    {
        public const string StylesheetUrl = "trace:search-theme";

        public static bool IsApplied(LoadedPage page)
        {
            Uri location;
            if (page == null || page.Document == null || !String.IsNullOrEmpty(page.Error) ||
                !Uri.TryCreate(page.Url, UriKind.Absolute, out location) || !ProviderLocation(location)) return false;
            bool query = false, result = false;
            foreach (Node node in page.Document.Descendants())
            {
                if (node.Tag == "input" && HasClass(node, "query") && node.Attr("name") == "q")
                {
                    Node form = Ancestor(node, "form"); Uri action;
                    if (form != null && Uri.TryCreate(location, form.Attr("action"), out action) && ProviderLocation(action)) query = true;
                }
                if (node.Tag == "a" && HasClass(node, "result-link") && node.Attr("href") != "" && Ancestor(node, "table") != null) result = true;
            }
            return query && result;
        }

        public static IList<CssSource> Sources(LoadedPage page, float viewportWidth)
        {
            var sources = new List<CssSource>();
            if (page != null) sources.AddRange(page.Stylesheets);
            if (!IsApplied(page)) return sources;
            sources.Add(new CssSource(Stylesheet(page), StylesheetUrl));
            return sources;
        }

        private static bool ProviderLocation(Uri location)
        {
            return (location.Scheme == "https" || location.Scheme == "http") &&
                location.Host.Equals("lite.duckduckgo.com", StringComparison.OrdinalIgnoreCase) &&
                location.AbsolutePath.TrimEnd('/') == "/lite";
        }
        public static bool HasClass(Node node, string name)
        {
            if (node == null) return false;
            foreach (string token in node.Attr("class").Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
                if (token == name) return true;
            return false;
        }
        private static Node Ancestor(Node node, string tag)
        { for (Node parent = node.Parent; parent != null; parent = parent.Parent) if (parent.Tag == tag) return parent; return null; }

        private static string Stylesheet(LoadedPage page)
        {
            var css = new StringBuilder(@"
html { background-color:#ffffff !important; color:#202124 !important; font-family:Arial, 'Segoe UI', sans-serif !important; font-size:15px !important; line-height:23px !important; }
body { display:block !important; box-sizing:border-box !important; width:720px !important; max-width:calc(100% - 40px) !important; margin:28px 20px 48px 120px !important; padding:0 !important; color:#202124 !important; background-color:#ffffff !important; text-align:left !important; }
body > .extra { display:none !important; }
.header { font-size:22px !important; line-height:29px !important; font-weight:700 !important; color:#3c4043 !important; margin:0 0 18px !important; padding:0 !important; text-align:left !important; }
form { margin:0 !important; padding:0 !important; }
input.query { display:inline-block !important; box-sizing:border-box !important; width:calc(100% - 104px) !important; max-width:100% !important; height:46px !important; margin:0 !important; padding:10px 18px !important; border:1px solid #dadce0 !important; border-radius:24px !important; color:#202124 !important; background-color:#ffffff !important; font-family:Arial, 'Segoe UI', sans-serif !important; font-size:16px !important; line-height:24px !important; }
input.submit { display:inline-block !important; box-sizing:border-box !important; width:88px !important; height:42px !important; margin:0 0 0 8px !important; padding:9px 14px !important; border:1px solid #1a73e8 !important; border-radius:22px !important; color:#ffffff !important; background-color:#1a73e8 !important; font-size:14px !important; line-height:22px !important; }
.filters { display:flex !important; flex-direction:row !important; flex-wrap:wrap !important; justify-content:flex-start !important; align-items:center !important; gap:8px !important; margin:14px 0 22px !important; padding:0 0 16px !important; border-bottom:1px solid #ebedef !important; }
.filters select { display:inline-block !important; box-sizing:border-box !important; width:148px !important; height:34px !important; margin:0 !important; padding:6px 11px !important; border:1px solid #dadce0 !important; border-radius:17px !important; font-size:13px !important; line-height:20px !important; color:#5f6368 !important; background-color:#ffffff !important; }
body > table { display:block !important; width:100% !important; max-width:100% !important; margin:0 !important; padding:0 !important; border:0 !important; border-spacing:0 !important; }
.next_form, .prev_form { display:block !important; width:100% !important; margin:0 0 18px !important; }
input.navbutton { box-sizing:border-box !important; width:132px !important; min-height:34px !important; margin:0 !important; padding:7px 15px !important; border:1px solid #dadce0 !important; border-radius:17px !important; font-size:13px !important; line-height:20px !important; color:#1a73e8 !important; background-color:#ffffff !important; }
.result-link { display:block !important; width:auto !important; max-width:100% !important; margin:0 0 5px !important; padding:0 !important; font-size:20px !important; line-height:27px !important; font-weight:400 !important; color:#1a0dab !important; text-decoration:none !important; white-space:normal !important; }
.result-snippet { font-size:15px !important; line-height:23px !important; color:#4d5156 !important; white-space:normal !important; margin:0 0 6px !important; }
.result-snippet b { font-weight:700 !important; }
.link-text { display:inline !important; font-size:13px !important; line-height:20px !important; color:#5f6368 !important; white-space:normal !important; }
.timestamp { font-size:12px !important; line-height:20px !important; color:#80868b !important; white-space:normal !important; }
a.result-link:hover { text-decoration:underline !important; }
a.result-link:visited { color:#681da8 !important; }
input.query:focus { border-color:#1a73e8 !important; }
@media (max-width:900px) { body { width:calc(100% - 40px) !important; max-width:720px !important; margin-left:20px !important; margin-right:20px !important; } }
@media (max-width:480px) { body { width:calc(100% - 28px) !important; max-width:720px !important; margin-left:14px !important; margin-right:14px !important; margin-top:22px !important; } input.query { width:calc(100% - 96px) !important; padding-left:14px !important; padding-right:14px !important; } input.submit { width:80px !important; padding-left:10px !important; padding-right:10px !important; } .filters select { width:140px !important; } }
");
            // Identify only tables containing real provider results. Selector paths
            // address existing nodes without adding marker attributes/classes.
            var tables = new HashSet<Node>();
            foreach (Node node in page.Document.Descendants())
                if (node.Tag == "a" && HasClass(node, "result-link")) { Node table = Ancestor(node, "table"); if (table != null) tables.Add(table); }
            foreach (Node table in tables)
            {
                string path = Path(table);
                css.Append(path).Append(" { margin:6px 0 18px !important; }\n");
                css.Append(path).Append(" tbody, ").Append(path).Append(" tr, ").Append(path).Append(" td { display:block !important; box-sizing:border-box !important; width:auto !important; max-width:100% !important; margin:0 !important; padding:0 !important; border:0 !important; text-align:left !important; white-space:normal !important; }\n");
                css.Append(path).Append(" .result-snippet { margin-bottom:6px !important; }\n");
                foreach (Node row in table.Descendants())
                {
                    if (row.Tag != "tr" || Ancestor(row, "table") != table) continue;
                    bool content = false, control = false;
                    foreach (Node n in row.Descendants())
                    {
                        if (HasClass(n, "result-link") || HasClass(n, "result-snippet") || HasClass(n, "link-text")) content = true;
                        if (n.Tag == "form" || n.Tag == "input" || n.Tag == "select" || n.Tag == "button" || n.Tag == "img") control = true;
                    }
                    var cells = new List<Node>(); foreach (Node child in row.Children) if (child.Tag == "td" || child.Tag == "th") cells.Add(child);
                    // A one-cell colspan footer can contain Next/Previous forms;
                    // it is not a rank cell and must keep its visible controls.
                    if (content && cells.Count == 2)
                        css.Append(Path(cells[0])).Append(" { display:none !important; }\n");
                    if (!content && !control && String.IsNullOrWhiteSpace(row.TextContent().Replace('\u00a0', ' ')))
                    {
                        css.Append(Path(row)).Append(" { height:26px !important; }\n");
                        css.Append(Path(row)).Append(" > td { display:none !important; }\n");
                    }
                }
            }
            return css.ToString();
        }
        private static string Path(Node node)
        {
            var path = new List<string>();
            for (Node current = node; current != null && current.Tag != "#document"; current = current.Parent)
            {
                int index = 1;
                if (current.Parent != null) foreach (Node sibling in current.Parent.Children)
                { if (sibling == current) break; if (sibling.Tag == current.Tag) index++; }
                path.Add(current.Tag + ":nth-of-type(" + index + ")");
            }
            path.Reverse(); return String.Join(" > ", path.ToArray());
        }
    }
}
