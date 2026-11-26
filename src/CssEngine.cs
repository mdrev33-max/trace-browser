using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace TraceBrowser
{
    // Own CSS rule scanner, selector matcher and per-property cascade. This is a
    // bounded subset, not a CSSOM supplied by a browser widget.
    public static class CssEngine
    {
        private static readonly string[] Sides = { "top", "right", "bottom", "left" };
        private static readonly HashSet<string> Inherited = new HashSet<string>(
            "color font-family font-size font-style font-weight line-height text-align white-space text-decoration list-style-type visibility cursor border-spacing border-collapse".Split(' '));
        private static readonly HashSet<string> Blocks = new HashSet<string>(
            "html body address article aside blockquote div dl dt dd fieldset figcaption figure footer form h1 h2 h3 h4 h5 h6 header hgroup main nav ol p pre section ul details summary".Split(' '));
        private static readonly HashSet<string> Hidden = new HashSet<string>(
            "head title meta link style script base template".Split(' '));
        private static readonly HashSet<string> LowercaseProperties = new HashSet<string>(
            "display white-space text-align vertical-align font-style box-sizing visibility overflow overflow-x overflow-y text-decoration list-style-type border-collapse caption-side table-layout flex-direction flex-wrap flex-basis justify-content align-items align-self align-content grid-auto-flow justify-items justify-self position cursor background-size background-position background-repeat".Split(' '), StringComparer.Ordinal);
        private static readonly HashSet<string> LengthProperties = new HashSet<string>(
            "width height font-size line-height border-spacing border-radius flex-basis top right bottom left transform vertical-align grid-template-columns grid-template-rows grid-auto-columns grid-auto-rows background-size background-position".Split(' '), StringComparer.Ordinal);
        // Construct default values and edge property strings once. Each node still
        // owns an independent dictionary; styles never share mutable declarations.
        private static readonly ComputedStyle InitialTemplate = CreateInitialStyle();
        private sealed class Declaration { public string Property, Value; public bool Important, BackgroundVariable; public int Order; }
        private sealed class Rule { public Selector Selector; public List<Declaration> Declarations; }
        // A selector can match a node only if its rightmost compound matches.
        // Index each rule under one positive condition from that compound. Never
        // index :not() conditions, which would exclude the nodes they apply to.
        private sealed class RuleIndex
        {
            private readonly Dictionary<string, List<Rule>> ids = new Dictionary<string, List<Rule>>(StringComparer.Ordinal);
            private readonly Dictionary<string, List<Rule>> classes = new Dictionary<string, List<Rule>>(StringComparer.Ordinal);
            private readonly Dictionary<string, List<Rule>> tags = new Dictionary<string, List<Rule>>(StringComparer.Ordinal);
            private readonly List<Rule> fallback = new List<Rule>();
            public RuleIndex(List<Rule> rules, CancellationToken cancellation)
            {
                foreach (var rule in rules)
                {
                    cancellation.ThrowIfCancellationRequested();
                    Compound last = rule.Selector.Parts[rule.Selector.Parts.Count - 1];
                    Test key = null;
                    foreach (var test in last.Tests) if (test.Kind == "id") { key = test; break; }
                    if (key == null) foreach (var test in last.Tests) if (test.Kind == "class") { key = test; break; }
                    if (key != null) Add(key.Kind == "id" ? ids : classes, key.Name, rule);
                    else if (last.Tag != null) Add(tags, last.Tag, rule);
                    else fallback.Add(rule);
                }
            }
            private static void Add(Dictionary<string, List<Rule>> map, string key, Rule rule)
            {
                List<Rule> bucket;
                if (!map.TryGetValue(key, out bucket)) map[key] = bucket = new List<Rule>();
                bucket.Add(rule);
            }
            public IEnumerable<Rule> Candidates(Node node)
            {
                foreach (var rule in fallback) yield return rule;
                List<Rule> bucket;
                if (ids.TryGetValue(node.Attr("id"), out bucket)) foreach (var rule in bucket) yield return rule;
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (string name in node.Attr("class").Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
                    if (seen.Add(name) && classes.TryGetValue(name, out bucket)) foreach (var rule in bucket) yield return rule;
                if (tags.TryGetValue(node.Tag, out bucket)) foreach (var rule in bucket) yield return rule;
            }
        }
        private sealed class Winner { public Declaration Declaration; public Specificity Specificity; }
        private struct Specificity : IComparable<Specificity>
        {
            public int Inline, Ids, Classes, Types;
            public int CompareTo(Specificity b)
            {
                int c = Inline.CompareTo(b.Inline); if (c != 0) return c;
                c = Ids.CompareTo(b.Ids); if (c != 0) return c;
                c = Classes.CompareTo(b.Classes); return c != 0 ? c : Types.CompareTo(b.Types);
            }
            public void Add(Specificity b) { Inline += b.Inline; Ids += b.Ids; Classes += b.Classes; Types += b.Types; }
        }
        private sealed class Test { public string Kind, Name, Value, Operator; public Compound Negated; public List<Compound> Choices; }
        private sealed class Compound { public string Tag; public readonly List<Test> Tests = new List<Test>(); public Specificity Specificity; }
        private sealed class Selector
        {
            public readonly List<Compound> Parts = new List<Compound>();
            public readonly List<char> Relations = new List<char>();
            public Specificity Specificity;
            public bool Matches(Node node, CancellationToken cancellation) { int visits = 4096; return MatchAt(node, Parts.Count - 1, ref visits, cancellation); }
            private bool MatchAt(Node node, int index, ref int visits, CancellationToken cancellation)
            {
                cancellation.ThrowIfCancellationRequested();
                if (--visits < 0) return false;
                if (node == null || node.IsText || !MatchCompound(node, Parts[index], cancellation, ref visits)) return false;
                if (index == 0) return true;
                char relation = Relations[index - 1];
                if (relation == '>') return MatchAt(node.Parent, index - 1, ref visits, cancellation);
                if (relation == '+') return MatchAt(PreviousElement(node, cancellation), index - 1, ref visits, cancellation);
                if (relation == '~') { for (var n = PreviousElement(node, cancellation); n != null && visits > 0; n = PreviousElement(n, cancellation)) if (MatchAt(n, index - 1, ref visits, cancellation)) return true; return false; }
                for (var n = node.Parent; n != null && visits > 0; n = n.Parent) if (MatchAt(n, index - 1, ref visits, cancellation)) return true;
                return false;
            }
        }

        public static Dictionary<Node, ComputedStyle> Compute(Node document, IList<CssSource> sources, float viewportWidth)
        { return Compute(document, sources, viewportWidth, CancellationToken.None); }

        public static Dictionary<Node, ComputedStyle> Compute(Node document, IList<CssSource> sources, float viewportWidth, CancellationToken cancellation)
        { long attempts; return ComputeForChecks(document, sources, viewportWidth, true, cancellation, out attempts); }

        // Exhaustive mode is a deterministic oracle for the optimization: same
        // parser/cascade, only candidate selection changes. Not a reference engine.
        internal static Dictionary<Node, ComputedStyle> ComputeForChecks(Node document, IList<CssSource> sources, float viewportWidth, bool indexed, CancellationToken cancellation, out long selectorAttempts)
        {
            cancellation.ThrowIfCancellationRequested();
            selectorAttempts = 0;
            var rules = new List<Rule>(); int order = 0;
            if (sources != null) foreach (var source in sources)
            {
                cancellation.ThrowIfCancellationRequested();
                ScanRules(RemoveComments(source.Text ?? "", cancellation), viewportWidth, rules, ref order, 0, cancellation);
            }
            RuleIndex ruleIndex = indexed ? new RuleIndex(rules, cancellation) : null;
            var computed = new Dictionary<Node, ComputedStyle>();
            foreach (var node in document.Descendants())
            {
                cancellation.ThrowIfCancellationRequested();
                ComputedStyle parent = null; if (node.Parent != null) computed.TryGetValue(node.Parent, out parent);
                var style = InitialStyle();
                if (parent != null) foreach (var pair in parent.Values)
                    if (Inherited.Contains(pair.Key) || pair.Key.StartsWith("--", StringComparison.Ordinal)) style.Values[pair.Key] = pair.Value;
                ApplyUserAgent(node, style);
                Dictionary<string,string> backgroundVariables=null;
                if (!node.IsText)
                {
                    var winners = new Dictionary<string, Winner>(StringComparer.OrdinalIgnoreCase);
                    IEnumerable<Rule> candidates = ruleIndex == null ? (IEnumerable<Rule>)rules : ruleIndex.Candidates(node);
                    foreach (var rule in candidates)
                    {
                        cancellation.ThrowIfCancellationRequested(); selectorAttempts++;
                        if (rule.Selector.Matches(node, cancellation))
                            foreach (var declaration in rule.Declarations) { cancellation.ThrowIfCancellationRequested(); Offer(winners, declaration, rule.Selector.Specificity); }
                    }
                    string inline = node.Attr("style");
                    if (inline != "") foreach (var declaration in ParseDeclarations(inline, ref order, cancellation))
                        Offer(winners, declaration, new Specificity { Inline = 1 });
                    foreach (var pair in winners)
                    {
                        style.Values[pair.Key] = pair.Value.Declaration.Value;
                        if(pair.Value.Declaration.BackgroundVariable)
                        {if(backgroundVariables==null)backgroundVariables=new Dictionary<string,string>();backgroundVariables[pair.Key]=pair.Value.Declaration.Value;}
                    }
                }
                var properties = new List<string>(style.Values.Keys);
                // A deferred shorthand can reference an explicitly inherited
                // custom property. Resolve those CSS-wide keywords before any
                // var() expansion, regardless of dictionary insertion order.
                foreach(string property in properties)if(property.StartsWith("--",StringComparison.Ordinal))
                {
                    string value=style.Values[property].Trim();
                    if(value.Equals("inherit",StringComparison.OrdinalIgnoreCase) || value.Equals("unset",StringComparison.OrdinalIgnoreCase))style.Values[property]=parent==null ? "" : parent.Get(property,"");
                    else if(value.Equals("initial",StringComparison.OrdinalIgnoreCase))style.Values[property]="";
                }
                Dictionary<string,Dictionary<string,string>> backgroundExpansions=null;
                foreach (string property in properties)
                {
                    cancellation.ThrowIfCancellationRequested();
                    string shorthand;
                    if(backgroundVariables!=null && backgroundVariables.TryGetValue(property,out shorthand))
                    {
                        if(backgroundExpansions==null)backgroundExpansions=new Dictionary<string,Dictionary<string,string>>();
                        Dictionary<string,string> expanded;
                        if(!backgroundExpansions.TryGetValue(shorthand,out expanded))
                        {TryBackground(ResolveVariables(shorthand,style,0),out expanded);backgroundExpansions[shorthand]=expanded;}
                        style.Values[property]=expanded==null ? InitialValue(property) : expanded[property];
                    }
                    string value = style.Values[property].Trim();
                    bool unset = value.Equals("unset", StringComparison.OrdinalIgnoreCase);
                    if (value.Equals("inherit", StringComparison.OrdinalIgnoreCase) || (unset && (Inherited.Contains(property) || property.StartsWith("--", StringComparison.Ordinal))))
                        style.Values[property] = parent == null ? InitialValue(property) : parent.Get(property, InitialValue(property));
                    else if (value.Equals("initial", StringComparison.OrdinalIgnoreCase) || unset) style.Values[property] = InitialValue(property);
                }
                foreach (string property in properties) if (!property.StartsWith("--", StringComparison.Ordinal))
                {
                    style.Values[property] = ResolveVariables(style.Values[property], style, 0);
                    if (UsesLengths(property)) style.Values[property] = ResolveViewportWidth(style.Values[property], viewportWidth);
                    if (LowercaseProperties.Contains(property) || property.EndsWith("-style", StringComparison.Ordinal))
                        style.Values[property] = style.Values[property].ToLowerInvariant();
                    else if (UsesLengths(property))
                    {
                        // CSS keywords are case-insensitive. Do not lowercase arbitrary
                        // property data such as font families, custom values or URLs.
                        string keyword = style.Values[property].Trim().ToLowerInvariant();
                        if (keyword == "auto" || keyword == "none" || keyword == "normal") style.Values[property] = keyword;
                    }
                }
                float parentSize = parent == null ? 16 : parent.FontSize;
                float size = FontSize(style.Get("font-size", "16px"), parentSize);
                style.Values["font-size"] = Format(size) + "px";
                style.Values["opacity"]=Format(Math.Max(0,Math.Min(1,CssValues.Length(style.Get("opacity","1"),1,1,1))));
                string normalizedPosition;
                if(BackgroundPosition(style.Get("background-position"),out normalizedPosition))style.Values["background-position"]=normalizedPosition;
                string weight = style.Get("font-weight", "400").ToLowerInvariant();
                if (weight == "normal") weight = "400"; else if (weight == "bold") weight = "700";
                else if (weight == "bolder") weight = parent != null && parent.Get("font-weight", "400") == "700" ? "900" : "700";
                else if (weight == "lighter") weight = "300";
                style.Values["font-weight"] = weight;
                string lineHeight = style.Get("line-height", "normal");
                if (IsMath(lineHeight) && CssValues.IsNumberValue(lineHeight)) style.Values["line-height"] = Format(Math.Max(0, CssValues.Length(lineHeight, size, size, 1.3f)));
                else if (lineHeight.EndsWith("em", StringComparison.Ordinal) || lineHeight.EndsWith("%", StringComparison.Ordinal) || lineHeight.EndsWith("pt", StringComparison.Ordinal) || IsMath(lineHeight)) style.Values["line-height"] = Format(CssValues.Length(lineHeight, size, size, size * 1.3f)) + "px";
                if (style.Get("border-spacing").Contains("("))
                {
                    var spacing = Words(style.Get("border-spacing"));
                    for (int index = 0; index < spacing.Count; index++) spacing[index] = Format(Math.Max(0, CssValues.Length(spacing[index], viewportWidth, size, 0))) + "px";
                    style.Values["border-spacing"] = String.Join(" ", spacing.ToArray());
                }
                if (style.Get("color").Equals("currentcolor", StringComparison.OrdinalIgnoreCase)) style.Values["color"] = parent == null ? "#17212e" : parent.Get("color", "#17212e");
                foreach (string property in properties) if (property.EndsWith("-color", StringComparison.Ordinal) && style.Values[property].Equals("currentcolor", StringComparison.OrdinalIgnoreCase)) style.Values[property] = style.Get("color");
                computed[node] = style;
            }
            return computed;
        }

        private static void Offer(Dictionary<string, Winner> winners, Declaration declaration, Specificity specificity)
        {
            Winner prior;
            if (winners.TryGetValue(declaration.Property, out prior))
            {
                if (prior.Declaration.Important && !declaration.Important) return;
                if (prior.Declaration.Important == declaration.Important)
                {
                    int comparison = specificity.CompareTo(prior.Specificity);
                    if (comparison < 0 || (comparison == 0 && declaration.Order < prior.Declaration.Order)) return;
                }
            }
            winners[declaration.Property] = new Winner { Declaration = declaration, Specificity = specificity };
        }
        private static ComputedStyle InitialStyle()
        {
            var result = new ComputedStyle();
            foreach (var pair in InitialTemplate.Values) result.Values.Add(pair.Key, pair.Value);
            return result;
        }
        private static ComputedStyle CreateInitialStyle()
        {
            var s = new ComputedStyle();
            s.Values["display"] = "inline"; s.Values["color"] = "#17212e"; s.Values["background-color"] = "transparent";
            s.Values["background-image"]="none";s.Values["background-size"]="auto";s.Values["background-position"]="0% 0%";s.Values["background-repeat"]="repeat";s.Values["opacity"]="1";
            s.Values["font-family"] = "Segoe UI, sans-serif"; s.Values["font-size"] = "16px"; s.Values["font-weight"] = "400"; s.Values["font-style"] = "normal";
            s.Values["line-height"] = "normal"; s.Values["text-align"] = "left"; s.Values["white-space"] = "normal"; s.Values["text-decoration"] = "none";
            s.Values["width"] = "auto"; s.Values["height"] = "auto"; s.Values["max-width"] = "none"; s.Values["max-height"] = "none";
            s.Values["min-width"] = "0px"; s.Values["min-height"] = "0px"; s.Values["box-sizing"] = "content-box";
            s.Values["visibility"] = "visible"; s.Values["overflow"] = "visible"; s.Values["list-style-type"] = "disc";
            s.Values["overflow-x"]="visible";s.Values["overflow-y"]="visible";
            s.Values["flex-direction"]="row";s.Values["flex-wrap"]="nowrap";
            s.Values["flex-grow"]="0";s.Values["flex-shrink"]="1";s.Values["flex-basis"]="auto";
            s.Values["justify-content"]="flex-start";s.Values["align-items"]="stretch";s.Values["align-self"]="auto";s.Values["align-content"]="stretch";
            s.Values["row-gap"]="0px";s.Values["column-gap"]="0px";s.Values["order"]="0";
            s.Values["grid-template-columns"]="none";s.Values["grid-template-rows"]="none";
            s.Values["grid-template-areas"]="none";s.Values["grid-area"]="auto";
            s.Values["grid-auto-columns"]="auto";s.Values["grid-auto-rows"]="auto";s.Values["grid-auto-flow"]="row";
            s.Values["grid-column-start"]="auto";s.Values["grid-column-end"]="auto";
            s.Values["grid-row-start"]="auto";s.Values["grid-row-end"]="auto";
            s.Values["justify-items"]="stretch";s.Values["justify-self"]="auto";
            s.Values["border-spacing"] = "0px"; s.Values["border-collapse"] = "separate";
            s.Values["vertical-align"] = "baseline"; s.Values["caption-side"] = "top"; s.Values["table-layout"] = "auto";
            foreach (string side in Sides)
            {
                s.Values["margin-" + side] = "0px"; s.Values["padding-" + side] = "0px";
                s.Values["border-" + side + "-width"] = "0px"; s.Values["border-" + side + "-style"] = "none"; s.Values["border-" + side + "-color"] = "currentcolor";
            }
            return s;
        }
        private static string InitialValue(string property)
        {
            if (property.StartsWith("--", StringComparison.Ordinal)) return "";
            return InitialTemplate.Get(property, "");
        }
        private static void ApplyUserAgent(Node node, ComputedStyle s)
        {
            string tag = node.Tag;
            if (tag == "#document" || Blocks.Contains(tag)) s.Values["display"] = "block";
            if (Hidden.Contains(tag) || node.Attributes.ContainsKey("hidden")) s.Values["display"] = "none";
            if(tag=="summary")s.Values["cursor"]="pointer";
            if (tag == "body") SetEdges(s, "margin", "8px");
            if (tag == "p" || tag == "blockquote" || tag == "pre" || tag == "dl" || tag == "ul" || tag == "ol")
            { s.Values["margin-top"] = "1em"; s.Values["margin-bottom"] = "1em"; }
            if (tag == "blockquote" || tag == "figure") { s.Values["margin-left"] = "40px"; s.Values["margin-right"] = "40px"; }
            if (tag == "dd") s.Values["margin-left"] = "40px";
            if (tag == "ul" || tag == "ol") s.Values["padding-left"] = "32px";
            if (tag == "ol") s.Values["list-style-type"] = "decimal";
            if (tag == "li") s.Values["display"] = "list-item";
            if (tag.Length == 2 && tag[0] == 'h' && tag[1] >= '1' && tag[1] <= '6')
            {
                string[] sizes = { "2em", "1.5em", "1.17em", "1em", ".83em", ".67em" };
                s.Values["font-size"] = sizes[tag[1] - '1']; s.Values["font-weight"] = "700";
                s.Values["margin-top"] = ".67em"; s.Values["margin-bottom"] = ".67em";
            }
            if (tag == "b" || tag == "strong" || tag == "th") s.Values["font-weight"] = "700";
            if (tag == "i" || tag == "em" || tag == "cite" || tag == "address") s.Values["font-style"] = "italic";
            if (tag == "small") s.Values["font-size"] = ".83em";
            if (tag == "big") s.Values["font-size"] = "1.17em";
            if (tag == "code" || tag == "pre" || tag == "kbd" || tag == "samp") s.Values["font-family"] = "Consolas, monospace";
            if (tag == "pre") s.Values["white-space"] = "pre";
            if (tag == "a" && node.Attributes.ContainsKey("href")) { s.Values["color"] = "#176bd6"; s.Values["text-decoration"] = "underline"; s.Values["cursor"] = "pointer"; }
            if (tag == "u" || tag == "ins") s.Values["text-decoration"] = "underline";
            if (tag == "s" || tag == "del" || tag == "strike") s.Values["text-decoration"] = "line-through";
            if (tag == "table") { s.Values["display"] = "table"; s.Values["border-spacing"] = "2px"; s.Values["box-sizing"] = "border-box"; }
            if (tag == "tr") { s.Values["display"] = "table-row"; s.Values["vertical-align"] = "inherit"; }
            if (tag == "thead") s.Values["display"] = "table-header-group";
            if (tag == "tbody") s.Values["display"] = "table-row-group";
            if (tag == "tfoot") s.Values["display"] = "table-footer-group";
            if (tag == "thead" || tag == "tbody" || tag == "tfoot") s.Values["vertical-align"] = "inherit";
            if (tag == "colgroup") s.Values["display"] = "table-column-group";
            if (tag == "col") s.Values["display"] = "table-column";
            if (tag == "td" || tag == "th")
            {
                s.Values["display"] = "table-cell"; s.Values["vertical-align"] = "inherit"; SetEdges(s, "padding", "1px");
                if (tag == "th" && s.Get("text-align") == "left") s.Values["text-align"] = "center";
            }
            if (tag == "caption") { s.Values["display"] = "table-caption"; s.Values["text-align"] = "center"; }
            if (tag == "img" || tag == "input" || tag == "button" || tag == "select" || tag == "textarea") s.Values["display"] = "inline-block";
            if(tag=="input" || tag=="button" || tag=="select" || tag=="textarea")
            {
                s.Values["font-size"]="13px";s.Values["white-space"]="nowrap";
                s.Values["background-color"]=tag=="button" || tag=="select" ? "#f1f3f4" : "#ffffff";
                s.Values["border-radius"]="3px";
                foreach(string side in Sides)
                {
                    s.Values["border-"+side+"-width"]="1px";s.Values["border-"+side+"-style"]="solid";s.Values["border-"+side+"-color"]="#a4a7ab";
                    s.Values["padding-"+side]=side=="left" || side=="right" ? "7px" : "3px";
                }
                if(node.Attributes.ContainsKey("disabled")) s.Values["color"]="#777777";
                if(tag=="input" && node.Attr("type").Equals("hidden",StringComparison.OrdinalIgnoreCase)) s.Values["display"]="none";
            }
            if (tag == "input" && node.Attr("type").Equals("hidden", StringComparison.OrdinalIgnoreCase)) s.Values["display"] = "none";
            if (tag == "hr") { s.Values["display"] = "block"; s.Values["margin-top"] = "8px"; s.Values["margin-bottom"] = "8px"; s.Values["border-top-width"] = "1px"; s.Values["border-top-style"] = "solid"; s.Values["border-top-color"] = "#bac4cf"; }
            string presentationalWidth = PresentationalLength(node.Attr("width"));
            if (node.Attr("width") != "" && (!(tag == "table" || tag == "td" || tag == "th") || CssValues.Length(presentationalWidth, 100, 16, -1) > 0)) s.Values["width"] = presentationalWidth;
            if (node.Attr("height") != "") s.Values["height"] = PresentationalLength(node.Attr("height"));
            if (node.Attr("bgcolor") != "") s.Values["background-color"] = node.Attr("bgcolor");
            if (node.Attr("color") != "") s.Values["color"] = node.Attr("color");
            if (tag == "table")
            {
                // Table alignment positions its box. It does not align all cell text.
                if (node.Attr("align").Trim().Equals("center", StringComparison.OrdinalIgnoreCase))
                { s.Values["margin-left"] = "auto"; s.Values["margin-right"] = "auto"; }
                string spacing = LegacyPixelLength(node.Attr("cellspacing"));
                if (spacing != "") s.Values["border-spacing"] = spacing;
            }
            else if (node.Attr("align") != "")
            {
                string align = node.Attr("align").Trim().ToLowerInvariant();
                if (align == "middle" || align == "absmiddle") align = "center";
                if (align == "left" || align == "right" || align == "center" || align == "justify") s.Values["text-align"] = align;
            }
            if (tag == "td" || tag == "th")
            {
                Node table = NearestTable(node); string padding = table == null ? "" : LegacyPixelLength(table.Attr("cellpadding"));
                if (padding != "") SetEdges(s, "padding", padding);
            }
            if (tag == "td" || tag == "th" || tag == "tr" || tag == "thead" || tag == "tbody" || tag == "tfoot")
            {
                string valign = node.Attr("valign").Trim().ToLowerInvariant();
                if (valign == "top" || valign == "middle" || valign == "bottom" || valign == "baseline") s.Values["vertical-align"] = valign;
            }
        }
        private static Node NearestTable(Node node)
        { for (Node parent = node.Parent; parent != null; parent = parent.Parent) if (parent.Tag == "table") return parent; return null; }
        private static string LegacyPixelLength(string value)
        { int pixels; return Int32.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out pixels) && pixels >= 0 ? Math.Min(1000000, pixels).ToString(CultureInfo.InvariantCulture) + "px" : ""; }
        private static string PresentationalLength(string value)
        { float n; return Single.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out n) ? value + "px" : value; }
        private static void SetEdges(ComputedStyle s, string prefix, string value) { foreach (string side in Sides) s.Values[prefix + "-" + side] = value; }

        private static void ScanRules(string css, float viewportWidth, List<Rule> rules, ref int order, int depth, CancellationToken cancellation)
        {
            if (depth > 64) return;
            int position = 0;
            while (position < css.Length)
            {
                cancellation.ThrowIfCancellationRequested();
                SkipSpace(css, ref position); if (position >= css.Length) break;
                int delimiter = FindTopLevel(css, position, '{', ';', cancellation); if (delimiter < 0) break;
                string prelude = css.Substring(position, delimiter - position).Trim();
                if (css[delimiter] == ';') { position = delimiter + 1; continue; }
                int end = Matching(css, delimiter, '{', '}', cancellation); if (end < 0) end = css.Length;
                string body = css.Substring(delimiter + 1, end - delimiter - 1);
                if (prelude.StartsWith("@media", StringComparison.OrdinalIgnoreCase))
                { if (prelude.Substring(6).Trim().Length>0 && MediaMatches(prelude.Substring(6), viewportWidth)) ScanRules(body, viewportWidth, rules, ref order, depth + 1, cancellation); }
                else if (prelude.StartsWith("@layer", StringComparison.OrdinalIgnoreCase)) ScanRules(body, viewportWidth, rules, ref order, depth + 1, cancellation);
                else if (!prelude.StartsWith("@", StringComparison.Ordinal))
                {
                    var declarations = ParseDeclarations(body, ref order, cancellation);
                    foreach (string branch in SplitTopLevel(prelude, ',', cancellation))
                    { cancellation.ThrowIfCancellationRequested(); Selector selector = ParseSelector(branch.Trim(), cancellation); if (selector != null) rules.Add(new Rule { Selector = selector, Declarations = declarations }); }
                }
                position = end < css.Length ? end + 1 : css.Length;
            }
        }
        // Screen and width queries are evaluated each time styles are computed.
        // Network media attributes and @import media qualifiers become @media
        // wrappers, so resizing never freezes a stylesheet's initial eligibility.
        public static bool MediaMatches(string raw, float width)
        {
            // An omitted HTML media/sizes qualifier applies to every screen.
            // The rule scanner separately rejects an empty @media prelude.
            if(String.IsNullOrWhiteSpace(raw))return true;
            foreach (string branch in SplitTopLevel(raw.ToLowerInvariant(), ','))
            {
                string query = branch.Trim(); if (query == "") continue;
                bool negate = query.StartsWith("not ", StringComparison.Ordinal);
                if (negate) query = query.Substring(4).TrimStart();
                else if (query.StartsWith("only ", StringComparison.Ordinal)) query = query.Substring(5).TrimStart();
                bool ok = true, valid = true;
                Match type = Regex.Match(query, @"^([a-z-]+)\b");
                if (type.Success)
                {
                    string mediaType = type.Groups[1].Value;
                    ok = mediaType == "screen" || mediaType == "all";
                    query = query.Substring(type.Length).TrimStart();
                    if (query != "")
                    {
                        if (!query.StartsWith("and ", StringComparison.Ordinal)) valid = false;
                        else query = query.Substring(4).TrimStart();
                    }
                }
                else if (negate) valid = false; // The supported MQ3 `not` form needs a media type.
                while (valid && query.Length > 0)
                {
                    if (query[0] != '(') { valid = false; break; }
                    int end = Matching(query, 0, '(', ')'); if (end < 0) { valid = false; break; }
                    string feature = query.Substring(1, end - 1).Trim();
                    Match condition = Regex.Match(feature, @"^(min-width|max-width|width)\s*:\s*(.+)$");
                    if (condition.Success)
                    {
                        string value = condition.Groups[2].Value.Trim();
                        float limit = value.Contains("%") || !NonnegativeLength(value) ? -1 : CssValues.Length(value, width, 16, -1);
                        if (limit < 0) valid = false;
                        else if ((condition.Groups[1].Value == "min-width" && width < limit) || (condition.Groups[1].Value == "max-width" && width > limit) || (condition.Groups[1].Value == "width" && Math.Abs(width - limit) > .5f)) ok = false;
                    }
                    else ok = false; // Unsupported features are false, never silently true.
                    query = query.Substring(end + 1).TrimStart();
                    if (query.Length > 0)
                    {
                        if (!query.StartsWith("and ", StringComparison.Ordinal)) valid = false;
                        else { query = query.Substring(4).TrimStart(); if (query.Length == 0) valid = false; }
                    }
                }
                if (valid && (negate ? !ok : ok)) return true;
            }
            return false;
        }
        private static List<Declaration> ParseDeclarations(string body, ref int order, CancellationToken cancellation = default(CancellationToken))
        {
            var result = new List<Declaration>();
            foreach (string raw in SplitTopLevel(RemoveComments(body, cancellation), ';', cancellation))
            {
                cancellation.ThrowIfCancellationRequested();
                int colon = FindTopLevel(raw, 0, ':', '\0', cancellation); if (colon < 0) continue;
                string name = raw.Substring(0, colon).Trim().ToLowerInvariant();
                string value = raw.Substring(colon + 1).Trim(); if (name.Length == 0 || value.Length == 0) continue;
                bool important = Regex.IsMatch(value, @"!\s*important\s*$", RegexOptions.IgnoreCase);
                if (important) value = Regex.Replace(value, @"!\s*important\s*$", "", RegexOptions.IgnoreCase).Trim();
                if (value.Length == 0) continue;
                int declarationOrder = ++order;
                Expand(result, name, value, important, declarationOrder);
            }
            return result;
        }
        private static void Add(List<Declaration> into, string property, string value, bool important, int order)
        { if (SupportedValue(property, value)) into.Add(new Declaration { Property = property, Value = value, Important = important, Order = order }); }
        // Unsupported syntax must not erase a useful preceding fallback declaration.
        private static bool SupportedValue(string property, string value)
        {
            string v = value.Trim().ToLowerInvariant();
            if (property.StartsWith("--", StringComparison.Ordinal) || v == "inherit" || v == "initial" || v == "unset" || v.Contains("var(")) return true;
            if (property == "color" || property.EndsWith("-color", StringComparison.Ordinal)) return IsColor(v);
            if(property=="opacity")return CssValues.IsNumberValue(v);
            if(property=="background-image")return BackgroundImage(v);
            if(property=="background-size")return BackgroundSize(v);
            if(property=="background-repeat")return BackgroundRepeat(v);
            if(property=="background-position"){string normalized;return BackgroundPosition(v,out normalized);}
            if (property == "display") return Array.IndexOf(new[] { "none", "inline", "block", "inline-block", "list-item", "table", "table-row", "table-cell", "table-row-group", "table-header-group", "table-footer-group", "table-column", "table-column-group", "table-caption", "flex", "inline-flex", "grid", "inline-grid", "flow-root", "contents" }, v) >= 0;
            if (property == "border-spacing")
            {
                var lengths = Words(v); if (lengths.Count < 1 || lengths.Count > 2) return false;
                foreach (string length in lengths) if (!NonnegativeLength(length) || length.Contains("%")) return false;
                return true;
            }
            if (property == "border-collapse") return v == "separate" || v == "collapse";
            if (property == "table-layout") return v == "auto" || v == "fixed";
            if (property == "caption-side") return v == "top" || v == "bottom";
            if (property == "vertical-align") return Array.IndexOf(new[] { "baseline", "top", "middle", "bottom", "text-top", "text-bottom", "sub", "super" }, v) >= 0 || IsSupportedLength(v);
            if (property == "width" || property == "height" || property.EndsWith("-width", StringComparison.Ordinal) && !property.StartsWith("border-", StringComparison.Ordinal) || property.EndsWith("-height", StringComparison.Ordinal) && property != "line-height" || property.StartsWith("margin-", StringComparison.Ordinal) || property.StartsWith("padding-", StringComparison.Ordinal) || property.StartsWith("border-", StringComparison.Ordinal) && property.EndsWith("-width", StringComparison.Ordinal))
            {
                if (v == "auto" && (property == "width" || property == "height" || property.StartsWith("margin-", StringComparison.Ordinal) || property.StartsWith("min-", StringComparison.Ordinal))) return true;
                if (v == "none" && property.StartsWith("max-", StringComparison.Ordinal)) return true;
                if (property.StartsWith("border-", StringComparison.Ordinal) && (v == "thin" || v == "medium" || v == "thick")) return true;
                // Margins may be negative. Literal negative dimensions/padding/
                // border widths invalidate the whole declaration; math remains
                // valid and its used value is clamped by layout instead.
                return property.StartsWith("margin-", StringComparison.Ordinal) ? IsSupportedLength(v) : NonnegativeLength(v);
            }
            if (property == "font-size") return IsSizeKeyword(v) || NonnegativeLength(v);
            if (property == "top" || property == "right" || property == "bottom" || property == "left") return v == "auto" || IsSupportedLength(v);
            if (property == "line-height")
            { return v == "normal" || NonnegativeLength(v) || CssValues.IsNumberValue(v) && CssValues.Length(v, 100, 16, -1) >= 0; }
            if (property == "font-style") return v == "normal" || v == "italic" || v == "oblique";
            if(property=="visibility") return v=="visible" || v=="hidden" || v=="collapse";
            if(property=="flex-direction") return v=="row" || v=="row-reverse" || v=="column" || v=="column-reverse";
            if(property=="flex-wrap") return v=="nowrap" || v=="wrap" || v=="wrap-reverse";
            if(property=="flex-grow" || property=="flex-shrink")
            {float n;return Single.TryParse(v,NumberStyles.Float,CultureInfo.InvariantCulture,out n) && n>=0 && !Single.IsInfinity(n) && !Single.IsNaN(n);}
            if(property=="flex-basis") return v=="auto" || v=="content" || NonnegativeLength(v);
            if(property=="order") {int n;return Int32.TryParse(v,NumberStyles.Integer,CultureInfo.InvariantCulture,out n);}
            if(property=="row-gap" || property=="column-gap") return v=="normal" || NonnegativeLength(v);
            if(property=="justify-content") return Array.IndexOf(new[] {"normal","flex-start","flex-end","start","end","center","space-between","space-around","space-evenly"},v)>=0;
            if(property=="align-items" || property=="align-self") return Array.IndexOf(new[] {"normal","auto","stretch","flex-start","flex-end","start","end","self-start","self-end","center","baseline"},v)>=0;
            if(property=="align-content") return Array.IndexOf(new[] {"normal","stretch","flex-start","flex-end","start","end","center","space-between","space-around","space-evenly"},v)>=0;
            if(property=="justify-items" || property=="justify-self") return Array.IndexOf(new[] {"normal","auto","stretch","start","end","self-start","self-end","center","baseline","left","right"},v)>=0;
            if(property=="grid-template-columns" || property=="grid-template-rows") return v=="none" || GridTracks(v,0);
            if(property=="grid-template-areas")return v=="none" || GridAreas(value);
            if(property=="grid-area")return v=="auto" || GridAreaName(value.Trim());
            if(property=="grid-auto-columns" || property=="grid-auto-rows") return GridTracks(v,0);
            if(property=="grid-auto-flow") return v=="row" || v=="column" || v=="dense" || v=="row dense" || v=="column dense" || v=="dense row" || v=="dense column";
            if(property=="grid-column-start" || property=="grid-column-end" || property=="grid-row-start" || property=="grid-row-end") return GridLine(v);
            if(property=="overflow" || property=="overflow-x" || property=="overflow-y")
            {
                var values=Words(v);if(values.Count<1 || values.Count>(property=="overflow" ? 2 : 1)) return false;
                foreach(string item in values) if(item!="visible" && item!="hidden" && item!="clip" && item!="scroll" && item!="auto") return false;
                return true;
            }
            if (property == "font-weight")
            { float n; return v == "normal" || v == "bold" || v == "bolder" || v == "lighter" || Single.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out n) && n >= 1 && n <= 1000; }
            if (property.EndsWith("-style", StringComparison.Ordinal) && property.StartsWith("border-", StringComparison.Ordinal)) return IsBorderStyle(v);
            return true;
        }
        private static bool IsSupportedLength(string value)
        { return CssValues.IsLengthValue(value); }
        private static bool IsMath(string value)
        { return value.StartsWith("calc(", StringComparison.OrdinalIgnoreCase) || value.StartsWith("min(", StringComparison.OrdinalIgnoreCase) || value.StartsWith("max(", StringComparison.OrdinalIgnoreCase) || value.StartsWith("clamp(", StringComparison.OrdinalIgnoreCase); }
        private static bool NonnegativeLength(string value)
        {
            // Math may be negative in the representative 100px validation context
            // yet positive in the actual containing block. Layout clamps used sizes.
            return IsSupportedLength(value) && (IsMath(value) || CssValues.Length(ResolveViewportWidth(value, 100), 100, 16, -1) >= 0);
        }
        private static bool GridTracks(string value, int depth)
        {
            if (depth > 8 || value.Length > 4096) return false;
            // Named lines can label supported tracks, but named placement is not
            // implemented. Malformed labels and all unsupported track functions
            // leave a preceding declaration intact.
            if (value.Contains("["))
            {
                value = Regex.Replace(value, @"\[[\w\s-]*\]", " ");
                if (value.Contains("[") || value.Contains("]")) return false;
            }
            var tracks = Words(value); if (tracks.Count == 0 || tracks.Count > 128) return false;
            foreach (string track in tracks)
            {
                if (track == "auto" || track=="min-content" || track=="max-content" || NonnegativeLength(track)) continue;
                float fraction;
                if (track.EndsWith("fr", StringComparison.Ordinal) && Single.TryParse(track.Substring(0,track.Length-2),NumberStyles.Float,CultureInfo.InvariantCulture,out fraction) && fraction>=0 && !Single.IsInfinity(fraction) && !Single.IsNaN(fraction)) continue;
                if (track.StartsWith("repeat(",StringComparison.Ordinal) && track.EndsWith(")",StringComparison.Ordinal))
                {
                    var args=SplitTopLevel(track.Substring(7,track.Length-8),','); int repeat;
                    if(args.Count!=2 || !Int32.TryParse(args[0].Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out repeat) || repeat<1 || repeat>128 || !GridTracks(args[1].Trim(),depth+1)) return false;
                    continue;
                }
                if (track.StartsWith("minmax(",StringComparison.Ordinal) && track.EndsWith(")",StringComparison.Ordinal))
                {
                    var args=SplitTopLevel(track.Substring(7,track.Length-8),','); if(args.Count!=2) return false;
                    string min=args[0].Trim(),max=args[1].Trim();
                    if(min!="auto" && min!="min-content" && min!="max-content" && !NonnegativeLength(min)) return false;
                    if(max=="auto" || max=="min-content" || max=="max-content" || NonnegativeLength(max)) continue;
                    if(max.EndsWith("fr",StringComparison.Ordinal) && Single.TryParse(max.Substring(0,max.Length-2),NumberStyles.Float,CultureInfo.InvariantCulture,out fraction) && fraction>=0 && !Single.IsInfinity(fraction) && !Single.IsNaN(fraction)) continue;
                }
                return false;
            }
            return true;
        }
        private static bool GridLine(string value)
        {
            string raw=value.Trim().ToLowerInvariant();if(raw=="auto") return true;
            var parts=Words(raw);int line;
            if(parts.Count==1) return Int32.TryParse(parts[0],NumberStyles.Integer,CultureInfo.InvariantCulture,out line) && line!=0 && line>=-1024 && line<=1024;
            if(parts.Count==2 && (parts[0]=="span" || parts[1]=="span")) return Int32.TryParse(parts[0]=="span" ? parts[1] : parts[0],NumberStyles.Integer,CultureInfo.InvariantCulture,out line) && line>0 && line<=128;
            return false;
        }
        private static bool GridAreaName(string value)
        {
            string keyword=value.ToLowerInvariant();return keyword!="inherit" && keyword!="initial" && keyword!="unset" && keyword!="span" && keyword!="none" &&
                Regex.IsMatch(value,@"^(?:[a-zA-Z_\u0080-\uffff][\w-]*|-[a-zA-Z_\u0080-\uffff][\w-]*)$");
        }
        private static bool GridAreas(string value)
        {
            if(value.Length>65536)return false;var rows=Words(value);if(rows.Count<1 || rows.Count>256)return false;
            int columns=-1;var areas=new Dictionary<string,int[]>(StringComparer.Ordinal);
            for(int row=0;row<rows.Count;row++)
            {
                string raw=rows[row];if(raw.Length<2 || raw[0]!='\'' && raw[0]!='"' || raw[raw.Length-1]!=raw[0])return false;
                string[] cells=raw.Substring(1,raw.Length-2).Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
                if(cells.Length<1 || cells.Length>64 || columns>=0 && columns!=cells.Length)return false;columns=cells.Length;
                for(int column=0;column<cells.Length;column++)
                {
                    string name=cells[column];if(Regex.IsMatch(name,@"^\.+$"))continue;if(!GridAreaName(name))return false;
                    int[] area;if(!areas.TryGetValue(name,out area))areas[name]=area=new[]{row,row,column,column,0};
                    area[1]=row;area[2]=Math.Min(area[2],column);area[3]=Math.Max(area[3],column);area[4]++;
                }
            }
            foreach(int[] area in areas.Values)if((area[1]-area[0]+1)*(area[3]-area[2]+1)!=area[4])return false;
            return true;
        }
        private static readonly string[] BackgroundProperties={"background-color","background-image","background-size","background-position","background-repeat"};
        private static bool BackgroundImage(string value)
        {
            string raw=value.Trim();if(raw.Equals("none",StringComparison.OrdinalIgnoreCase))return true;
            if(!raw.StartsWith("url(",StringComparison.OrdinalIgnoreCase) || Matching(raw,3,'(',')')!=raw.Length-1)return false;
            string address=raw.Substring(4,raw.Length-5).Trim();if(address.Length==0)return false;
            if(address[0]=='\'' || address[0]=='"')return address.Length>=2 && address[address.Length-1]==address[0];
            foreach(char c in address)if(Char.IsWhiteSpace(c) || c=='\'' || c=='"')return false;
            return true;
        }
        private static bool BackgroundSize(string value)
        {
            string raw=value.Trim().ToLowerInvariant();if(raw=="cover" || raw=="contain")return true;
            var parts=Words(raw);if(parts.Count<1 || parts.Count>2)return false;
            foreach(string part in parts)if(part!="auto" && !NonnegativeLength(part))return false;
            return true;
        }
        private static bool BackgroundRepeat(string value)
        {
            string raw=value.Trim().ToLowerInvariant();if(raw=="repeat-x" || raw=="repeat-y")return true;
            var parts=Words(raw);if(parts.Count<1 || parts.Count>2)return false;
            foreach(string part in parts)if(part!="repeat" && part!="no-repeat")return false;
            return true;
        }
        private static bool BackgroundPosition(string value,out string normalized)
        {
            normalized="";var parts=Words(value.Trim().ToLowerInvariant());if(parts.Count<1 || parts.Count>2)return false;
            foreach(string part in parts)if(part!="left" && part!="center" && part!="right" && part!="top" && part!="bottom" && !IsSupportedLength(part))return false;
            string x=parts[0],y=parts.Count==2 ? parts[1] : "center";
            bool verticalX=x=="top" || x=="bottom",verticalY=y=="top" || y=="bottom";
            bool horizontalX=x=="left" || x=="right",horizontalY=y=="left" || y=="right";
            if(parts.Count==1 && verticalX){y=x;x="center";}
            else if(parts.Count==2)
            {
                if(verticalX && (horizontalY || y=="center")){string swap=x;x=y;y=swap;}
                else if(x=="center" && horizontalY){x=y;y="center";}
                else if(verticalX || horizontalY || horizontalX && horizontalY || verticalX && verticalY)return false;
            }
            normalized=x+" "+y;return true;
        }
        private static bool TryBackground(string value,out Dictionary<string,string> result)
        {
            result=null;string raw=value.Trim();if(raw.Length==0 || SplitTopLevel(raw,',').Count!=1)return false;
            var answer=new Dictionary<string,string>();foreach(string property in BackgroundProperties)answer[property]=InitialValue(property);
            string whole=raw.ToLowerInvariant();
            if(whole=="inherit" || whole=="initial" || whole=="unset")
            {foreach(string property in BackgroundProperties)answer[property]=whole;result=answer;return true;}
            var slash=SplitTopLevel(raw,'/');if(slash.Count>2)return false;
            var positions=new List<string>();var sizes=new List<string>();var repeats=new List<string>();bool image=false,color=false,attachment=false;
            for(int section=0;section<slash.Count;section++)foreach(string token in Words(slash[section]))
            {
                string keyword=token.ToLowerInvariant();
                if(BackgroundImage(token))
                {if(image)return false;image=true;answer["background-image"]=keyword=="none" ? "none" : token;}
                else if(keyword=="repeat" || keyword=="no-repeat" || keyword=="repeat-x" || keyword=="repeat-y")repeats.Add(keyword);
                else if(IsColor(keyword))
                {if(color)return false;color=true;answer["background-color"]=token;}
                else if(keyword=="scroll") {if(attachment)return false;attachment=true; /* default attachment */ }
                else if(section==0)positions.Add(keyword);
                else sizes.Add(keyword);
            }
            if(positions.Count>0)
            {string position;if(!BackgroundPosition(String.Join(" ",positions.ToArray()),out position))return false;answer["background-position"]=position;}
            if(slash.Count==2)
            {
                if(positions.Count==0 || sizes.Count==0)return false;
                string size=String.Join(" ",sizes.ToArray());if(!BackgroundSize(size))return false;answer["background-size"]=size;
            }
            if(repeats.Count>0)
            {string repeat=String.Join(" ",repeats.ToArray());if(!BackgroundRepeat(repeat))return false;answer["background-repeat"]=repeat;}
            result=answer;return true;
        }
        // Graphics parsing shares this whitespace tokenizer so math expressions
        // remain one component instead of being split at spaces inside calc().
        public static List<string> ValueWords(string value) {return Words(value??"");}
        private static bool UsesLengths(string property)
        {
            return LengthProperties.Contains(property) || property.EndsWith("-width", StringComparison.Ordinal) || property.EndsWith("-height", StringComparison.Ordinal) ||
                property.StartsWith("margin-", StringComparison.Ordinal) || property.StartsWith("padding-", StringComparison.Ordinal) || property.EndsWith("-gap", StringComparison.Ordinal);
        }
        private static string ResolveViewportWidth(string value, float viewportWidth)
        {
            if (value.IndexOf("vw", StringComparison.OrdinalIgnoreCase) < 0) return value;
            // Only vw has a known context in this width-driven engine. In particular,
            // never silently substitute the width for vh or container-query units.
            return Regex.Replace(value, @"(?<![\w.])([+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:e[+-]?\d+)?)vw\b", delegate(Match match)
            {
                double amount;
                if (!Double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out amount)) return match.Value;
                amount *= viewportWidth / 100d;
                return !Double.IsInfinity(amount) && !Double.IsNaN(amount) && Math.Abs(amount) <= Single.MaxValue ? amount.ToString("0.########", CultureInfo.InvariantCulture) + "px" : match.Value;
            }, RegexOptions.IgnoreCase);
        }
        private static void Expand(List<Declaration> into, string name, string value, bool important, int order)
        {
            if(name=="grid-column" || name=="grid-row")
            {
                var parts=SplitTopLevel(value.ToLowerInvariant(),'/');if(parts.Count<1 || parts.Count>2) return;
                string start=parts[0].Trim(),end=parts.Count==2 ? parts[1].Trim() : "auto";
                if(parts.Count==1 && (start=="inherit" || start=="initial" || start=="unset")) end=start;
                if(parts.Count==2 && (start=="inherit" || start=="initial" || start=="unset" || end=="inherit" || end=="initial" || end=="unset")) return;
                if(!SupportedValue(name+"-start",start) || !SupportedValue(name+"-end",end)) return;
                Add(into,name+"-start",start,important,order);Add(into,name+"-end",end,important,order);return;
            }
            if(name=="gap")
            {
                var parts=Words(value);if(parts.Count<1 || parts.Count>2) return;
                foreach(string part in parts) if(!SupportedValue("row-gap",part)) return;
                Add(into,"row-gap",parts[0],important,order);Add(into,"column-gap",parts.Count==2 ? parts[1] : parts[0],important,order);return;
            }
            if(name=="flex-flow")
            {
                string direction="row",wrap="nowrap";var parts=Words(value.ToLowerInvariant());
                if(parts.Count<1 || parts.Count>2) return;
                if(parts.Count==1 && (parts[0]=="inherit" || parts[0]=="initial" || parts[0]=="unset")) direction=wrap=parts[0];
                else foreach(string part in parts)
                {
                    if(part=="row" || part=="row-reverse" || part=="column" || part=="column-reverse") direction=part;
                    else if(part=="nowrap" || part=="wrap" || part=="wrap-reverse") wrap=part;
                    else return;
                }
                Add(into,"flex-direction",direction,important,order);Add(into,"flex-wrap",wrap,important,order);return;
            }
            if(name=="flex")
            {
                string grow="1",shrink="1",basis="0%",raw=value.Trim().ToLowerInvariant();
                if(raw=="inherit" || raw=="initial" || raw=="unset") grow=shrink=basis=raw;
                else if(raw=="none") {grow="0";shrink="0";basis="auto";}
                else if(raw=="auto") basis="auto";
                else
                {
                    var parts=Words(raw);if(parts.Count<1 || parts.Count>3) return;
                    int numbers=0;bool hasBasis=false;
                    foreach(string part in parts)
                    {
                        float number;
                        if(Single.TryParse(part,NumberStyles.Float,CultureInfo.InvariantCulture,out number) && number>=0 && !Single.IsInfinity(number) && !Single.IsNaN(number) && numbers<2)
                        {if(numbers++==0) grow=part;else shrink=part;}
                        else if(!hasBasis && (part=="auto" || part=="content" || NonnegativeLength(part))) {basis=part;hasBasis=true;}
                        else return;
                    }
                }
                Add(into,"flex-grow",grow,important,order);Add(into,"flex-shrink",shrink,important,order);Add(into,"flex-basis",basis,important,order);return;
            }
            if(name=="overflow")
            {
                var parts=Words(value);if(parts.Count<1 || parts.Count>2) return;
                foreach(string part in parts) if(!SupportedValue("overflow-x",part)) return;
                Add(into,name,value,important,order);
                Add(into,"overflow-x",parts[0],important,order);
                Add(into,"overflow-y",parts.Count==2 ? parts[1] : parts[0],important,order);return;
            }
            if (name == "margin" || name == "padding" || name == "border-width" || name == "border-style" || name == "border-color")
            {
                var parts = Words(value); if (parts.Count == 0 || parts.Count > 4) return;
                if (parts.Count > 1) foreach (string part in parts)
                { string keyword = part.ToLowerInvariant(); if (keyword == "inherit" || keyword == "initial" || keyword == "unset") return; }
                string[] expanded = { parts[0], parts.Count > 1 ? parts[1] : parts[0], parts.Count > 2 ? parts[2] : parts[0], parts.Count > 3 ? parts[3] : (parts.Count > 1 ? parts[1] : parts[0]) };
                for (int i = 0; i < 4; i++)
                {
                    string property = name.StartsWith("border-", StringComparison.Ordinal) ? "border-" + Sides[i] + "-" + name.Substring(7) : name + "-" + Sides[i];
                    if (!SupportedValue(property, expanded[i])) return;
                }
                for (int i = 0; i < 4; i++)
                {
                    string property = name.StartsWith("border-", StringComparison.Ordinal) ? "border-" + Sides[i] + "-" + name.Substring(7) : name + "-" + Sides[i];
                    Add(into, property, expanded[i], important, order);
                }
                return;
            }
            if (name == "border" || Array.IndexOf(new[] { "border-top", "border-right", "border-bottom", "border-left" }, name) >= 0)
            {
                string width = "3px", borderStyle = "none", color = "currentcolor";
                var parts = Words(value);bool hasWidth=false,hasStyle=false,hasColor=false;
                foreach (string part in parts)
                {
                    string keyword = part.ToLowerInvariant();
                    if (keyword == "inherit" || keyword == "initial" || keyword == "unset") { if(parts.Count!=1) return; width = borderStyle = color = keyword; break; }
                    if (IsBorderStyle(keyword)) { if(hasStyle) return; hasStyle=true;borderStyle = keyword; }
                    else if (NonnegativeLength(keyword) || keyword == "thin" || keyword == "medium" || keyword == "thick")
                    { if(hasWidth) return;hasWidth=true;width = keyword == "thin" ? "1px" : keyword == "medium" ? "3px" : keyword == "thick" ? "5px" : part; }
                    else if (IsColor(keyword) || keyword.Contains("var(")) {if(hasColor) return;hasColor=true;color=part;}
                    else return;
                }
                foreach (string side in Sides) if (name == "border" || name == "border-" + side)
                { Add(into, "border-" + side + "-width", width, important, order); Add(into, "border-" + side + "-style", borderStyle, important, order); Add(into, "border-" + side + "-color", color, important, order); }
                return;
            }
            if (name == "background")
            {
                if(value.IndexOf("var(",StringComparison.OrdinalIgnoreCase)>=0)
                {
                    Add(into,"background",value,important,order);
                    foreach(string property in BackgroundProperties)into.Add(new Declaration{Property=property,Value=value,Important=important,Order=order,BackgroundVariable=true});
                    return;
                }
                Dictionary<string,string> expanded;if(!TryBackground(value,out expanded))return;
                Add(into,"background",value,important,order);
                foreach(var pair in expanded)Add(into,pair.Key,pair.Value,important,order);return;
            }
            if (name == "font")
            {
                string keyword = value.ToLowerInvariant();
                if (keyword == "inherit" || keyword == "initial" || keyword == "unset")
                { foreach (string p in new[] { "font-family", "font-size", "font-weight", "font-style", "line-height" }) Add(into, p, value, important, order); return; }
                var parts = Words(value); int sizeIndex = -1; string fontSize = "", lineHeight = "normal";
                for (int i = 0; i < parts.Count; i++)
                {
                    string part = parts[i]; int slash = FindTopLevel(part, 0, '/', '\0'); string sizePart = slash < 0 ? part : part.Substring(0, slash);
                    if (IsSupportedLength(sizePart) || IsSizeKeyword(sizePart)) { sizeIndex = i; fontSize = sizePart; if (slash >= 0) lineHeight = part.Substring(slash + 1); break; }
                }
                if (sizeIndex < 0) return;
                int familyAt = sizeIndex + 1;
                if (familyAt < parts.Count && parts[familyAt] == "/") { familyAt++; if (familyAt < parts.Count) lineHeight = parts[familyAt++]; }
                if (familyAt >= parts.Count || !SupportedValue("font-size",fontSize) || !SupportedValue("line-height",lineHeight)) return;
                for(int i=0;i<sizeIndex;i++)
                {string word=parts[i].ToLowerInvariant();if(word!="normal" && word!="small-caps" && word!="italic" && word!="oblique" && word!="bold" && word!="bolder" && word!="lighter" && !Regex.IsMatch(word,@"^[1-9]00$")) return;}
                Add(into, "font-style", "normal", important, order); Add(into, "font-weight", "400", important, order);
                for (int i = 0; i < sizeIndex; i++)
                { string word = parts[i].ToLowerInvariant(); if (word == "italic" || word == "oblique") Add(into, "font-style", word, important, order); else if (word == "bold" || word == "bolder" || word == "lighter" || Regex.IsMatch(word, @"^[1-9]00$")) Add(into, "font-weight", word, important, order); }
                Add(into, "font-size", fontSize, important, order); Add(into, "line-height", lineHeight, important, order);
                if (familyAt < parts.Count) Add(into, "font-family", String.Join(" ", parts.GetRange(familyAt, parts.Count - familyAt).ToArray()), important, order);
                return;
            }
            if (name == "list-style")
            {
                foreach (string part in Words(value))
                { string keyword = part.ToLowerInvariant(); if (Array.IndexOf(new[] { "none", "disc", "circle", "square", "decimal", "lower-alpha", "upper-alpha", "lower-roman", "upper-roman" }, keyword) >= 0) Add(into, "list-style-type", keyword, important, order); }
                return;
            }
            Add(into, name, value, important, order);
        }

        private static Selector ParseSelector(string raw, CancellationToken cancellation)
        {
            if (raw.Length == 0) return null;
            var selector = new Selector(); int position = 0;
            while (position < raw.Length)
            {
                cancellation.ThrowIfCancellationRequested();
                SkipSpace(raw, ref position); int start = position; int brackets = 0, parentheses = 0; char quote = '\0';
                while (position < raw.Length)
                {
                    if ((position & 1023) == 0) cancellation.ThrowIfCancellationRequested();
                    char c = raw[position];
                    if (c == '\\') { position += Math.Min(2, raw.Length - position); continue; }
                    if (quote != '\0') { if (c == quote) quote = '\0'; position++; continue; }
                    if (c == '\'' || c == '"') quote = c;
                    else if (c == '[') brackets++; else if (c == ']') brackets--; else if (c == '(') parentheses++; else if (c == ')') parentheses--;
                    else if (brackets == 0 && parentheses == 0 && (Char.IsWhiteSpace(c) || c == '>' || c == '+' || c == '~')) break;
                    position++;
                }
                if (position == start || brackets != 0 || parentheses != 0 || quote != '\0') return null;
                Compound part = ParseCompound(raw.Substring(start, position - start), 0, cancellation); if (part == null) return null;
                selector.Parts.Add(part); selector.Specificity.Add(part.Specificity);
                if (selector.Parts.Count > 128) return null;
                bool spaced = false; while (position < raw.Length && Char.IsWhiteSpace(raw[position])) { position++; spaced = true; }
                if (position >= raw.Length) break;
                char relation = ' ';
                if (raw[position] == '>' || raw[position] == '+' || raw[position] == '~') relation = raw[position++];
                else if (!spaced) return null;
                SkipSpace(raw, ref position); if (position >= raw.Length) return null;
                selector.Relations.Add(relation);
            }
            return selector.Parts.Count > 0 && selector.Relations.Count == selector.Parts.Count - 1 ? selector : null;
        }
        private static Compound ParseCompound(string raw, int depth, CancellationToken cancellation)
        {
            if (depth > 64) return null;
            var part = new Compound(); int p = 0;
            if (p < raw.Length && raw[p] == '*') p++;
            else if (p < raw.Length && IdentifierChar(raw[p])) { part.Tag = ReadIdentifier(raw, ref p, cancellation).ToLowerInvariant(); part.Specificity.Types++; }
            while (p < raw.Length)
            {
                cancellation.ThrowIfCancellationRequested();
                char c = raw[p++];
                if (c == '.' || c == '#')
                {
                    string name = ReadIdentifier(raw, ref p, cancellation); if (name.Length == 0) return null;
                    part.Tests.Add(new Test { Kind = c == '.' ? "class" : "id", Name = name });
                    if (c == '#') part.Specificity.Ids++; else part.Specificity.Classes++;
                }
                else if (c == '[')
                {
                    int end = Matching(raw, p - 1, '[', ']', cancellation); if (end < 0) return null;
                    string inside = raw.Substring(p, end - p).Trim();
                    Match m = Regex.Match(inside, @"^([\w:-]+)\s*(?:(~=|\|=|\^=|\$=|\*=|=)\s*(.*))?$", RegexOptions.Singleline); if (!m.Success) return null;
                    string attrValue = m.Groups[3].Value.Trim();
                    if (attrValue.Length > 1 && (attrValue[0] == '\'' || attrValue[0] == '"'))
                    { char q = attrValue[0]; int last = attrValue.LastIndexOf(q); if (last == 0 || attrValue.Substring(last + 1).Trim() != "") return null; attrValue = attrValue.Substring(1, last - 1); }
                    part.Tests.Add(new Test { Kind = "attribute", Name = m.Groups[1].Value, Operator = m.Groups[2].Value, Value = attrValue });
                    part.Specificity.Classes++; p = end + 1;
                }
                else if (c == ':')
                {
                    if (p < raw.Length && raw[p] == ':') return null; // No generated content / pseudo elements.
                    string name = ReadIdentifier(raw, ref p, cancellation).ToLowerInvariant(); string arg = "";
                    if (p < raw.Length && raw[p] == '(') { int end = Matching(raw, p, '(', ')', cancellation); if (end < 0) return null; arg = raw.Substring(p + 1, end - p - 1).Trim(); p = end + 1; }
                    if (name == "not")
                    {
                        Compound negated = ParseCompound(arg, depth + 1, cancellation); if (negated == null) return null;
                        part.Tests.Add(new Test { Kind = "not", Negated = negated }); part.Specificity.Add(negated.Specificity);
                    }
                    else if(name=="is" || name=="where")
                    {
                        var choices=new List<Compound>();Specificity maximum=new Specificity();var branches=SplitTopLevel(arg,',',cancellation);
                        if(branches.Count>64)return null;
                        foreach(string branch in branches)
                        {
                            Compound choice=ParseCompound(branch.Trim(),depth+1,cancellation);
                            // A forgiving compound-selector list ignores unsupported
                            // branches. Complex combinators inside it are outside the
                            // bounded subset; normal surrounding combinators still work.
                            if(choice==null)continue;choices.Add(choice);
                            if(choice.Specificity.CompareTo(maximum)>0)maximum=choice.Specificity;
                        }
                        if(choices.Count==0)return null;
                        part.Tests.Add(new Test{Kind="any",Choices=choices});if(name=="is")part.Specificity.Add(maximum);
                    }
                    else
                    {
                        if (Array.IndexOf(new[] { "root", "first-child", "last-child", "only-child", "empty", "nth-child", "nth-of-type", "first-of-type", "last-of-type", "link", "any-link", "hover", "focus", "active", "visited", "checked", "disabled", "enabled" }, name) < 0) return null;
                        if ((name == "nth-child" || name == "nth-of-type") && !Regex.IsMatch(arg.Replace(" ", ""), @"^(odd|even|[+-]?\d+|[+-]?\d*n([+-]\d+)?)$", RegexOptions.IgnoreCase)) return null;
                        part.Tests.Add(new Test { Kind = "pseudo", Name = name, Value = arg }); part.Specificity.Classes++;
                    }
                }
                else return null;
            }
            return part.Tag == null && part.Tests.Count == 0 && raw != "*" ? null : part;
        }
        private static bool MatchCompound(Node node, Compound part, CancellationToken cancellation)
        {int visits=4096;return MatchCompound(node,part,cancellation,ref visits);}
        private static bool MatchCompound(Node node, Compound part, CancellationToken cancellation,ref int visits)
        {
            if(--visits<0)return false;
            if (node == null || node.IsText || node.Tag.StartsWith("#", StringComparison.Ordinal)) return false;
            if (part.Tag != null && node.Tag != part.Tag) return false;
            foreach (var test in part.Tests)
            {
                cancellation.ThrowIfCancellationRequested();
                if(--visits<0)return false;
                if (test.Kind == "id" && node.Attr("id") != test.Name) return false;
                if (test.Kind == "class" && !HasWord(node.Attr("class"), test.Name)) return false;
                if (test.Kind == "not")
                {bool negated=MatchCompound(node,test.Negated,cancellation,ref visits);if(visits<0 || negated)return false;}
                if(test.Kind=="any")
                {
                    bool matched=false;foreach(Compound choice in test.Choices)if(MatchCompound(node,choice,cancellation,ref visits)){matched=true;break;}
                    if(!matched)return false;
                }
                if (test.Kind == "attribute")
                {
                    string value; if (!node.Attributes.TryGetValue(test.Name, out value)) return false;
                    if (test.Operator == "=" && value != test.Value) return false;
                    if (test.Operator == "~=" && !HasWord(value, test.Value)) return false;
                    if (test.Operator == "|=" && value != test.Value && !value.StartsWith(test.Value + "-", StringComparison.Ordinal)) return false;
                    if (test.Operator == "^=" && (test.Value == "" || !value.StartsWith(test.Value, StringComparison.Ordinal))) return false;
                    if (test.Operator == "$=" && (test.Value == "" || !value.EndsWith(test.Value, StringComparison.Ordinal))) return false;
                    if (test.Operator == "*=" && (test.Value == "" || value.IndexOf(test.Value, StringComparison.Ordinal) < 0)) return false;
                }
                if (test.Kind == "pseudo" && !MatchPseudo(node, test.Name, test.Value, cancellation)) return false;
            }
            return true;
        }
        private static bool MatchPseudo(Node node, string name, string arg, CancellationToken cancellation)
        {
            if (name == "root") return node.Tag == "html" && node.Parent != null && node.Parent.Tag == "#document";
            if (name == "link" || name == "any-link") return node.Tag == "a" && node.Attributes.ContainsKey("href");
            if (name == "hover" || name == "focus" || name == "active" || name == "visited") return false;
            if (name == "checked") return node.Attributes.ContainsKey("checked") || node.Attributes.ContainsKey("selected");
            if (name == "disabled") return node.Attributes.ContainsKey("disabled");
            if (name == "enabled") return Array.IndexOf(new[] { "input", "button", "select", "textarea", "option" }, node.Tag) >= 0 && !node.Attributes.ContainsKey("disabled");
            if (name == "empty") { foreach (var child in node.Children) { cancellation.ThrowIfCancellationRequested(); if (!child.IsText || child.Text.Length > 0) return false; } return true; }
            if (node.Parent == null) return false;
            bool sameType = name == "nth-of-type" || name == "first-of-type" || name == "last-of-type";
            int index = 0, count = 0;
            foreach (var child in node.Parent.Children) { cancellation.ThrowIfCancellationRequested(); if (!child.IsText && (!sameType || child.Tag == node.Tag)) { count++; if (child == node) index = count; } }
            if (name == "first-child" || name == "first-of-type") return index == 1;
            if (name == "last-child" || name == "last-of-type") return index == count;
            if (name == "only-child") return count == 1;
            string expr = arg.Replace(" ", "").ToLowerInvariant();
            if (expr == "odd") return index % 2 == 1; if (expr == "even") return index % 2 == 0;
            int number; if (Int32.TryParse(expr, out number)) return index == number;
            Match m = Regex.Match(expr, @"^([+-]?\d*)n([+-]\d+)?$"); if (!m.Success) return false;
            string aText = m.Groups[1].Value; int a;
            if (aText == "" || aText == "+") a = 1; else if (aText == "-") a = -1; else if (!Int32.TryParse(aText, out a)) return false;
            int b = 0; if (m.Groups[2].Success && !Int32.TryParse(m.Groups[2].Value, out b)) return false;
            long difference = (long)index - b;
            return a == 0 ? index == b : difference % a == 0 && difference / a >= 0;
        }
        private static Node PreviousElement(Node node, CancellationToken cancellation)
        {
            if (node == null || node.Parent == null) return null;
            Node previous = null; foreach (var child in node.Parent.Children) { cancellation.ThrowIfCancellationRequested(); if (child == node) return previous; if (!child.IsText) previous = child; } return null;
        }
        private static bool HasWord(string value, string word)
        { foreach (string token in value.Split((char[])null, StringSplitOptions.RemoveEmptyEntries)) if (token == word) return true; return false; }
        private static bool IdentifierChar(char c) { return Char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '\\' || c >= 128; }
        private static string ReadIdentifier(string raw, ref int p, CancellationToken cancellation)
        {
            var b = new StringBuilder();
            while (p < raw.Length && IdentifierChar(raw[p]))
            {
                if ((p & 1023) == 0) cancellation.ThrowIfCancellationRequested();
                if (raw[p] != '\\') { b.Append(raw[p++]); continue; }
                p++; if (p >= raw.Length) break; int start = p;
                while (p < raw.Length && p - start < 6 && Uri.IsHexDigit(raw[p])) p++;
                if (p > start)
                {
                    int code = Int32.Parse(raw.Substring(start, p - start), NumberStyles.HexNumber);
                    if (code > 0 && code <= 0x10ffff && !(code >= 0xd800 && code <= 0xdfff)) b.Append(Char.ConvertFromUtf32(code));
                    if (p < raw.Length && Char.IsWhiteSpace(raw[p])) p++;
                }
                else b.Append(raw[p++]);
            }
            return b.ToString();
        }

        private static float FontSize(string value, float parent)
        {
            value = value.Trim().ToLowerInvariant(); float size;
            if (value == "smaller") size = parent * .83f; else if (value == "larger") size = parent * 1.2f;
            else if (value == "xx-small") size = 9; else if (value == "x-small") size = 10; else if (value == "small") size = 13;
            else if (value == "medium") size = 16; else if (value == "large") size = 18; else if (value == "x-large") size = 24; else if (value == "xx-large") size = 32;
            else size = CssValues.Length(value, parent, parent, parent);
            return Math.Max(0, Math.Min(160, size));
        }
        private static string ResolveVariables(string value, ComputedStyle style, int depth)
        {
            if (depth > 8 || value.Length > 16384) return "";
            if (value.IndexOf('(') < 0) return value;
            int replacements = 0; int p = value.IndexOf("var(", StringComparison.OrdinalIgnoreCase);
            while (p >= 0)
            {
                if (++replacements > 128 || value.Length > 16384) return "";
                int end = Matching(value, p + 3, '(', ')'); if (end < 0) return value;
                string args = value.Substring(p + 4, end - p - 4); int comma = FindTopLevel(args, 0, ',', '\0');
                string name = (comma < 0 ? args : args.Substring(0, comma)).Trim();
                string replacement = style.Get(name, comma < 0 ? "" : args.Substring(comma + 1).Trim());
                replacement = ResolveVariables(replacement, style, depth + 1);
                value = value.Substring(0, p) + replacement + value.Substring(end + 1); p = value.IndexOf("var(", StringComparison.OrdinalIgnoreCase);
            }
            return value;
        }
        private static bool IsColor(string value)
        {
            value = value.ToLowerInvariant();
            if (value == "transparent" || value == "currentcolor") return true;
            if(value.StartsWith("#",StringComparison.Ordinal))return Regex.IsMatch(value,@"^#(?:[a-f0-9]{3}|[a-f0-9]{6}|[a-f0-9]{8})$");
            if(value.StartsWith("rgb(",StringComparison.Ordinal) || value.StartsWith("rgba(",StringComparison.Ordinal))
            {
                int open=value.IndexOf('(');if(Matching(value,open,'(',')')!=value.Length-1)return false;
                var parts=SplitTopLevel(value.Substring(open+1,value.Length-open-2),',');if(parts.Count<3 || parts.Count>4)return false;
                foreach(string part in parts)
                {string component=part.Trim();if(!CssValues.IsNumberValue(component) && !(component.EndsWith("%",StringComparison.Ordinal) && IsSupportedLength(component)))return false;}
                return true;
            }
            try { Color c = ColorTranslator.FromHtml(value); return c.IsKnownColor || c.IsNamedColor && c.A != 0; } catch { return false; }
        }
        private static bool IsLength(string value) { return IsSupportedLength(value); }
        private static bool IsSizeKeyword(string value) { return Array.IndexOf(new[] { "xx-small", "x-small", "small", "medium", "large", "x-large", "xx-large", "smaller", "larger" }, value.ToLowerInvariant()) >= 0; }
        private static bool IsBorderStyle(string value) { return Array.IndexOf(new[] { "none", "hidden", "solid", "dashed", "dotted", "double", "groove", "ridge", "inset", "outset" }, value) >= 0; }
        private static string Format(float value) { return value.ToString("0.###", CultureInfo.InvariantCulture); }
        private static void SkipSpace(string raw, ref int p) { while (p < raw.Length && Char.IsWhiteSpace(raw[p])) p++; }
        private static string RemoveComments(string raw, CancellationToken cancellation = default(CancellationToken))
        {
            var b = new StringBuilder(); char quote = '\0';
            for (int p = 0; p < raw.Length; p++)
            {
                if ((p & 1023) == 0) cancellation.ThrowIfCancellationRequested();
                char c = raw[p];
                if (quote != '\0') { b.Append(c); if (c == '\\' && p + 1 < raw.Length) b.Append(raw[++p]); else if (c == quote) quote = '\0'; continue; }
                if (c == '\'' || c == '"') { quote = c; b.Append(c); }
                else if (c == '/' && p + 1 < raw.Length && raw[p + 1] == '*')
                { int end = raw.IndexOf("*/", p + 2, StringComparison.Ordinal); if (end < 0) break; b.Append(' '); p = end + 1; }
                else b.Append(c);
            }
            return b.ToString();
        }
        private static int Matching(string raw, int start, char open, char close, CancellationToken cancellation = default(CancellationToken))
        {
            int depth = 0; char quote = '\0';
            for (int p = start; p < raw.Length; p++)
            {
                if ((p & 1023) == 0) cancellation.ThrowIfCancellationRequested();
                char c = raw[p]; if (c == '\\') { p++; continue; }
                if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
                if (c == '\'' || c == '"') quote = c; else if (c == open) depth++; else if (c == close && --depth == 0) return p;
            }
            return -1;
        }
        private static int FindTopLevel(string raw, int start, char one, char two, CancellationToken cancellation = default(CancellationToken))
        {
            int brackets = 0, parentheses = 0; char quote = '\0';
            for (int p = start; p < raw.Length; p++)
            {
                if ((p & 1023) == 0) cancellation.ThrowIfCancellationRequested();
                char c = raw[p]; if (c == '\\') { p++; continue; }
                if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
                if (c == '\'' || c == '"') { quote = c; continue; }
                if (brackets == 0 && parentheses == 0 && (c == one || c == two && two != '\0')) return p;
                if (c == '[') brackets++; else if (c == ']') brackets--; else if (c == '(') parentheses++; else if (c == ')') parentheses--;
            }
            return -1;
        }
        private static List<string> SplitTopLevel(string raw, char delimiter, CancellationToken cancellation = default(CancellationToken))
        {
            var pieces = new List<string>(); int start = 0;
            while (start <= raw.Length) { cancellation.ThrowIfCancellationRequested(); int end = FindTopLevel(raw, start, delimiter, '\0', cancellation); if (end < 0) { pieces.Add(raw.Substring(start)); break; } pieces.Add(raw.Substring(start, end - start)); start = end + 1; }
            return pieces;
        }
        private static List<string> Words(string raw)
        {
            var pieces = new List<string>(); int start = -1, depth = 0; char quote = '\0';
            for (int p = 0; p <= raw.Length; p++)
            {
                char c = p == raw.Length ? ' ' : raw[p];
                if (start < 0) { if (Char.IsWhiteSpace(c)) continue; start = p; }
                if (c == '\\' && p + 1 < raw.Length) { p++; continue; }
                if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
                if (c == '\'' || c == '"') quote = c; else if (c == '(') depth++; else if (c == ')') depth--;
                if (depth == 0 && Char.IsWhiteSpace(c)) { pieces.Add(raw.Substring(start, p - start)); start = -1; }
            }
            return pieces;
        }
    }
}

