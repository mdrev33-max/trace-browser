using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Threading;

namespace TraceBrowser
{
    // This engine creates a display list from our tree. It does not ask a native
    // control to interpret markup. All coordinates remain in document space.
    public sealed partial class LayoutEngine
    {
        private const int MaxDepth = 128;
        private const float Limit = 1000000;

        public static LayoutResult Layout(LoadedPage page, Dictionary<Node, ComputedStyle> styles, float viewportWidth, Graphics graphics)
        { return Layout(page, styles, viewportWidth, graphics, CancellationToken.None); }
        public static LayoutResult Layout(LoadedPage page, Dictionary<Node, ComputedStyle> styles, float viewportWidth, Graphics graphics, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var result = new LayoutResult();
            if (page == null || page.Document == null || graphics == null) return result;
            using (var context = new Context(page, styles, graphics, result))
            {
                context.Cancellation = cancellation;
                float width = Math.Max(1, Math.Min(Limit, viewportWidth));
                context.ViewportWidth=width;
                var engine=new LayoutEngine();
                float bottom = engine.Block(context, page.Document, 0, 0, width, 0);
                engine.LayoutPositioned(context,width,bottom);
                ApplyRelativeOffsets(context,width,bottom);
                FinalizeVisibility(context,width,bottom);
            }
            cancellation.ThrowIfCancellationRequested();
            return result;
        }

        // Apply clips after every table alignment and inline-group translation is
        // complete. The rectangles stay in document coordinates, just like paint
        // commands and link hits; viewport scrolling then needs no special case.
        private static void FinalizeVisibility(Context c,float width,float bottom)
        {
            var blocks=new Dictionary<Node,LayoutBox>();
            foreach(var box in c.Result.Boxes)
                if(box.Display!="inline" && !blocks.ContainsKey(box.Node)) blocks.Add(box.Node,box);
            var ownClips=new Dictionary<Node,RectangleF?>();
            var childClips=new Dictionary<Node,RectangleF?>();
            var transparent=new Dictionary<Node,bool>();
            foreach(var node in c.Page.Document.Descendants())
            {
                RectangleF? clip=null;
                if(node.Parent!=null) childClips.TryGetValue(node.Parent,out clip);
                LayoutBox box;
                ComputedStyle style=c.Style(node);
                bool invisible=false;if(node.Parent!=null) transparent.TryGetValue(node.Parent,out invisible);
                invisible=invisible || CssValues.Length(style.Get("opacity","1"),1,style.FontSize,1)<=0;
                transparent[node]=invisible;
                if(blocks.TryGetValue(node,out box))
                {
                    RectangleF explicitClip;
                    if(TryLegacyClip(style,box.Bounds,out explicitClip)) clip=IntersectClip(clip,explicitClip);
                    ownClips[node]=clip;
                    string overflow=style.Get("overflow","visible").Trim().ToLowerInvariant();
                    bool horizontal=ClipsOverflow(style.Get("overflow-x",overflow));
                    bool vertical=ClipsOverflow(style.Get("overflow-y",overflow));
                    if(horizontal || vertical)
                    {
                        Edges border=Borders(style,box.Bounds.Width);
                        RectangleF paddingBox=new RectangleF(box.Bounds.Left+border.Left,box.Bounds.Top+border.Top,
                            Math.Max(0,box.Bounds.Width-border.Horizontal),Math.Max(0,box.Bounds.Height-border.Vertical));
                        if(!horizontal) {paddingBox.X=-Limit;paddingBox.Width=Limit*2;}
                        if(!vertical) {paddingBox.Y=-Limit;paddingBox.Height=Limit*2;}
                        clip=IntersectClip(clip,paddingBox);
                    }
                }
                else ownClips[node]=clip;
                childClips[node]=clip;
            }
            c.Result.Width=width;c.Result.Height=Math.Max(1,bottom);
            foreach(var box in c.Result.Boxes)
            {
                RectangleF? clip;ownClips.TryGetValue(box.Node,out clip);box.Clip=clip;
                // Visibility hides ink and hit targets, but preserves occupied space.
                c.Extent(clip.HasValue ? RectangleF.Intersect(box.Bounds,clip.Value) : box.Bounds);
            }
            for(int i=c.Result.Items.Count-1;i>=0;i--)
            {
                DisplayItem item=c.Result.Items[i];
                bool invisible=false;if(item.Node!=null) transparent.TryGetValue(item.Node,out invisible);
                if(item.Node!=null && (invisible || Hidden(c.Style(item.Node)))) {c.Result.Items.RemoveAt(i);continue;}
                RectangleF? clip=null;if(item.Node!=null) ownClips.TryGetValue(item.Node,out clip);
                LayoutBox controlBox;
                if(item.Kind=="text" && IsFormControl(item.Node) && blocks.TryGetValue(item.Node,out controlBox))
                    clip=IntersectClip(clip,controlBox.Content);
                item.Clip=clip;
                RectangleF visible=clip.HasValue ? RectangleF.Intersect(item.Bounds,clip.Value) : item.Bounds;
                if(visible.Width<=0 || visible.Height<=0) {c.Result.Items.RemoveAt(i);continue;}
                c.Extent(visible);
            }
            for(int i=c.Result.Links.Count-1;i>=0;i--)
            {
                HitRegion hit=c.Result.Links[i];
                // Opacity only affects ink. Transparent controls/links can still
                // intentionally receive pointer input; visibility hides both.
                if(hit.Node!=null && Hidden(c.Style(hit.Node))) {c.Result.Links.RemoveAt(i);continue;}
                RectangleF? clip=null;if(hit.Node!=null) ownClips.TryGetValue(hit.Node,out clip);
                if(clip.HasValue) hit.Bounds=RectangleF.Intersect(hit.Bounds,clip.Value);
                if(hit.Bounds.Width<=0 || hit.Bounds.Height<=0) c.Result.Links.RemoveAt(i);
            }
        }
        private static bool Hidden(ComputedStyle style)
        { string visibility=style.Get("visibility");return visibility=="hidden" || visibility=="collapse"; }
        private static bool ClipsOverflow(string value)
        { value=value.Trim().ToLowerInvariant();return value=="hidden" || value=="clip"; }
        private static RectangleF? IntersectClip(RectangleF? previous,RectangleF next)
        {return previous.HasValue ? RectangleF.Intersect(previous.Value,next) : next;}
        private static bool TryLegacyClip(ComputedStyle style,RectangleF box,out RectangleF clip)
        {
            clip=RectangleF.Empty;
            string position=style.Get("position").ToLowerInvariant();
            if(position!="absolute" && position!="fixed") return false;
            string raw=style.Get("clip").Trim().ToLowerInvariant();
            if(!raw.StartsWith("rect(") || !raw.EndsWith(")")) return false;
            string[] parts=raw.Substring(5,raw.Length-6).Split(new[] {',',' ','\t','\r','\n'},StringSplitOptions.RemoveEmptyEntries);
            if(parts.Length!=4) return false;
            float top=CssValues.Length(parts[0],box.Height,style.FontSize,0);
            float right=CssValues.Length(parts[1],box.Width,style.FontSize,box.Width);
            float bottom=CssValues.Length(parts[2],box.Height,style.FontSize,box.Height);
            float left=CssValues.Length(parts[3],box.Width,style.FontSize,0);
            clip=new RectangleF(box.Left+left,box.Top+top,Math.Max(0,right-left),Math.Max(0,bottom-top));return true;
        }

        private sealed class FontMetrics
        {
            public Font Font;
            public float Ascent, Descent;
        }

        private sealed class Context : IDisposable
        {
            public LoadedPage Page;
            public Dictionary<Node, ComputedStyle> Styles;
            public Graphics Graphics;
            public LayoutResult Result;
            public StringFormat Format = Fonts.Format();
            public CancellationToken Cancellation;
            public float ViewportWidth;
            public readonly HashSet<Node> ClosedDetails;
            private readonly Dictionary<string, FontMetrics> fonts = new Dictionary<string, FontMetrics>();
            public Context(LoadedPage page, Dictionary<Node, ComputedStyle> styles, Graphics graphics, LayoutResult result,HashSet<Node> closedDetails=null)
            { Page = page; Styles = styles; Graphics = graphics; Result = result;ClosedDetails=closedDetails??ClosedDetailsNodes(page.Document); }
            public ComputedStyle Style(Node n)
            {
                Cancellation.ThrowIfCancellationRequested();
                ComputedStyle s;
                if (Styles != null && Styles.TryGetValue(n, out s)) return s;
                if (n.IsText && n.Parent != null) return Style(n.Parent);
                return new ComputedStyle();
            }
            public FontMetrics Metrics(ComputedStyle style)
            {
                string family = style.Get("font-family", "Segoe UI");
                float size = Math.Max(0, Math.Min(160, style.FontSize));
                FontStyle flags = FontFlags(style);
                string key = family + "|" + size.ToString(CultureInfo.InvariantCulture) + "|" + (int)flags;
                FontMetrics m;
                if (!fonts.TryGetValue(key, out m))
                {
                    if(size==0) {m=new FontMetrics();fonts.Add(key,m);return m;}
                    Font f = Fonts.Create(family, size, flags);
                    float em = f.FontFamily.GetEmHeight(f.Style);
                    m = new FontMetrics { Font = f,
                        Ascent = f.Size * f.FontFamily.GetCellAscent(f.Style) / em,
                        Descent = f.Size * f.FontFamily.GetCellDescent(f.Style) / em };
                    fonts.Add(key, m);
                }
                return m;
            }
            public float Measure(string text, ComputedStyle style)
            {
                Cancellation.ThrowIfCancellationRequested();
                if (String.IsNullOrEmpty(text) || style.FontSize<=0) return 0;
                return Graphics.MeasureString(text, Metrics(style).Font, new SizeF(Limit, Limit), Format).Width;
            }
            public void Extent(RectangleF r)
            {
                Result.Width = Math.Max(Result.Width, Math.Min(Limit, r.Right));
                Result.Height = Math.Max(Result.Height, Math.Min(Limit, r.Bottom));
            }
            public void Dispose()
            { foreach (var m in fonts.Values) if(m.Font!=null) m.Font.Dispose(); Format.Dispose(); }
        }

        private sealed class Edges
        {
            public float Left, Top, Right, Bottom;
            public float Horizontal { get { return Left + Right; } }
            public float Vertical { get { return Top + Bottom; } }
        }

        private static Edges Sides(ComputedStyle s, string prefix, float reference, bool nonnegative)
        {
            var e = new Edges {
                Left = CssValues.Length(s.Get(prefix + "-left"), reference, s.FontSize, 0),
                Right = CssValues.Length(s.Get(prefix + "-right"), reference, s.FontSize, 0),
                Top = CssValues.Length(s.Get(prefix + "-top"), reference, s.FontSize, 0),
                Bottom = CssValues.Length(s.Get(prefix + "-bottom"), reference, s.FontSize, 0) };
            if (nonnegative) { e.Left = Math.Max(0,e.Left); e.Right = Math.Max(0,e.Right); e.Top = Math.Max(0,e.Top); e.Bottom = Math.Max(0,e.Bottom); }
            return e;
        }

        private static Edges Borders(ComputedStyle s, float reference)
        {
            return new Edges { Left = BorderWidth(s,"left",reference), Right = BorderWidth(s,"right",reference),
                Top = BorderWidth(s,"top",reference), Bottom = BorderWidth(s,"bottom",reference) };
        }
        private static float BorderWidth(ComputedStyle s, string side, float reference)
        {
            string kind = s.Get("border-" + side + "-style",s.Get("border-style","none"));
            if (kind == "none" || kind == "hidden") return 0;
            string raw = s.Get("border-" + side + "-width",s.Get("border-width","3px"));
            if (raw == "thin") return 1; if (raw == "medium") return 3; if (raw == "thick") return 5;
            return Math.Max(0,Math.Min(100,CssValues.Length(raw,reference,s.FontSize,0)));
        }
        private static bool Auto(string raw) { return String.IsNullOrWhiteSpace(raw) || String.Equals(raw.Trim(),"auto",StringComparison.OrdinalIgnoreCase); }
        private static bool CssWhitespace(char ch) { return ch==' ' || ch=='\t' || ch=='\r' || ch=='\n' || ch=='\f'; }
        private static float Dimension(string raw, float reference, float em, float fallback)
        { return Math.Max(0, Math.Min(Limit, CssValues.Length(raw,reference,em,fallback))); }
        private static float HeightValue(string raw, float em, float fallback,float? containingHeight=null)
        {
            // Percentages need a definite containing content height. Auto-sized
            // ancestors retain natural height instead of introducing a cycle.
            if (!String.IsNullOrEmpty(raw) && raw.IndexOf('%')>=0 && !containingHeight.HasValue) return fallback;
            return Dimension(raw,containingHeight??0,em,fallback);
        }
        private static string Display(Context c, Node n)
        {
            if(c.ClosedDetails.Contains(n)) return "none";
            if (n.IsText) return "inline";
            string d = c.Style(n).Get("display");
            if (d != "") return d;
            switch(n.Tag)
            {
                case "head": case "script": case "style": case "title": case "meta": case "link": return "none";
                case "#document": case "html": case "body": case "div": case "p": case "section": case "article":
                case "main": case "header": case "footer": case "nav": case "aside": case "h1": case "h2":
                case "h3": case "h4": case "h5": case "h6": case "ul": case "ol": case "pre": case "blockquote":
                case "form": case "hr": return "block";
                case "table": return "table";
                case "tr": return "table-row";
                case "td": case "th": return "table-cell";
                case "thead": case "tbody": case "tfoot": return "table-row-group";
                case "li": return "list-item";
                default: return "inline";
            }
        }
        private static bool IsBlock(string display)
        { return display != "none" && display != "inline" && display != "inline-block" && display != "inline-flex" && display != "inline-grid"; }
        private static HashSet<Node> ClosedDetailsNodes(Node document)
        {
            var hidden=new HashSet<Node>();
            foreach(Node node in document.Descendants()) if(node.Tag=="details" && !node.Attributes.ContainsKey("open"))
            {
                Node summary=null;foreach(Node child in node.Children)if(child.Tag=="summary"){summary=child;break;}
                foreach(Node child in node.Children)if(child!=summary)foreach(Node descendant in child.Descendants())hidden.Add(descendant);
            }
            return hidden;
        }
        private static IEnumerable<Node> FormattingChildren(Context c,Node parent,int depth=0)
        {
            if(depth>MaxDepth) yield break;
            foreach(Node child in parent.Children)
            {
                if(Display(c,child)=="contents") foreach(Node descendant in FormattingChildren(c,child,depth+1)) yield return descendant;
                else yield return child;
            }
        }
        private static FontStyle FontFlags(ComputedStyle s)
        {
            FontStyle f = FontStyle.Regular; int weight;
            string w = s.Get("font-weight");
            if (w == "bold" || w == "bolder" || (Int32.TryParse(w,out weight) && weight >= 600)) f |= FontStyle.Bold;
            string italic = s.Get("font-style"); if (italic == "italic" || italic == "oblique") f |= FontStyle.Italic;
            if (s.Get("text-decoration").IndexOf("underline",StringComparison.OrdinalIgnoreCase) >= 0) f |= FontStyle.Underline;
            if (s.Get("text-decoration").IndexOf("line-through",StringComparison.OrdinalIgnoreCase) >= 0) f |= FontStyle.Strikeout;
            return f;
        }
        private static float LineHeight(ComputedStyle s)
        {
            string raw = s.Get("line-height","normal"); float n;
            if (float.TryParse(raw,NumberStyles.Float,CultureInfo.InvariantCulture,out n)) return Math.Max(0,n*s.FontSize);
            return Math.Max(0,CssValues.Length(raw,s.FontSize,s.FontSize,s.FontSize*1.35f));
        }
        private static string Link(Node n)
        {
            for (int depth = 0; n != null && depth < MaxDepth; n = n.Parent,depth++)
                if (n.Tag == "a" && n.Attributes.ContainsKey("href")) return n.Attr("href");
            return null;
        }

        private float Block(Context c, Node n, float availableX, float availableY, float availableWidth, int depth, float? allocatedCellWidth = null, TableCellOutput cellOutput = null, float? allocatedBorderHeight = null, bool flexAllocation = false,float? containingHeight=null,FloatSpace floatSpace=null)
        {
            if (depth > MaxDepth || Display(c,n) == "none") return availableY;
            ComputedStyle style = c.Style(n);
            bool ownsFloatSpace=floatSpace==null || NewFloatContext(c,n,style);
            if(ownsFloatSpace) floatSpace=new FloatSpace();
            Edges margin = Sides(style,"margin",availableWidth,false), padding = Sides(style,"padding",availableWidth,true), border = Borders(style,availableWidth);
            if(allocatedCellWidth.HasValue) margin=new Edges(); // CSS margins do not apply to table cells.
            Atom blockImage = n.Tag == "img" ? ImageAtom(c,n,new List<Node>(),availableWidth,containingHeight) : null;
            bool widthAuto = Auto(style.Get("width"));
            float contentWidth = widthAuto ? availableWidth-margin.Horizontal-padding.Horizontal-border.Horizontal : Dimension(style.Get("width"),availableWidth,style.FontSize,availableWidth);
            bool borderBox = style.Get("box-sizing") == "border-box";
            if (!widthAuto && borderBox) contentWidth -= padding.Horizontal+border.Horizontal;
            float minimum = Dimension(style.Get("min-width"),availableWidth,style.FontSize,0);
            float maximum = Dimension(style.Get("max-width"),availableWidth,style.FontSize,Limit);
            if (borderBox) { minimum = Math.Max(0,minimum-padding.Horizontal-border.Horizontal); maximum = Math.Max(0,maximum-padding.Horizontal-border.Horizontal); }
            contentWidth = Math.Max(0,Math.Max(minimum,Math.Min(maximum,contentWidth)));
            if(blockImage != null) contentWidth = blockImage.ImageWidth;
            if(allocatedCellWidth.HasValue) contentWidth=Math.Max(0,allocatedCellWidth.Value-padding.Horizontal-border.Horizontal);
            if(blockImage!=null && allocatedCellWidth.HasValue)
            {
                if(Auto(style.Get("height")) || style.Get("height").IndexOf('%')>=0 && !containingHeight.HasValue) blockImage.ImageHeight*=contentWidth/Math.Max(1,blockImage.ImageWidth);
                blockImage.ImageWidth=contentWidth;
                if(allocatedBorderHeight.HasValue) blockImage.ImageHeight=Math.Max(0,allocatedBorderHeight.Value-padding.Vertical-border.Vertical);
            }
            float outerWidth = contentWidth+padding.Horizontal+border.Horizontal;
            float free = availableWidth-outerWidth-margin.Horizontal;
            bool autoLeft = String.Equals(style.Get("margin-left"),"auto",StringComparison.OrdinalIgnoreCase), autoRight = String.Equals(style.Get("margin-right"),"auto",StringComparison.OrdinalIgnoreCase);
            if (free > 0 && !allocatedCellWidth.HasValue) { if (autoLeft && autoRight) { margin.Left += free/2; margin.Right += free/2; } else if (autoLeft) margin.Left += free; else if (autoRight) margin.Right += free; }
            float x = availableX+margin.Left, y = availableY+margin.Top;
            float contentX = x+border.Left+padding.Left, contentY = y+border.Top+padding.Top;
            var box = new LayoutBox { Node = n, Display = flexAllocation && Display(c,n)=="inline" ? "block" : Display(c,n) };
            c.Result.Boxes.Add(box);
            // Reserve decoration slots now so ancestor backgrounds paint before children.
            var decorations = ReserveDecorations(c,n,style,border);
            if(cellOutput!=null)
            {
                cellOutput.Box=box;cellOutput.Decoration=decorations;cellOutput.Padding=padding;cellOutput.Border=border;
                cellOutput.ItemStart=c.Result.Items.Count;cellOutput.BoxStart=c.Result.Boxes.Count;cellOutput.LinkStart=c.Result.Links.Count;
            }
            float? definiteHeight=null;
            if(!Auto(style.Get("height")))
            {
                float specified=HeightValue(style.Get("height"),style.FontSize,-1,containingHeight);
                if(specified>=0) definiteHeight=Math.Max(0,specified-(borderBox ? padding.Vertical+border.Vertical : 0));
            }
            if(definiteHeight.HasValue)
            {
                float min=HeightValue(style.Get("min-height"),style.FontSize,0,containingHeight),max=HeightValue(style.Get("max-height"),style.FontSize,Limit,containingHeight);
                if(borderBox){min=Math.Max(0,min-padding.Vertical-border.Vertical);max=Math.Max(0,max-padding.Vertical-border.Vertical);}
                definiteHeight=Math.Max(min,Math.Min(max,definiteHeight.Value));
            }
            if(allocatedBorderHeight.HasValue) definiteHeight=Math.Max(0,allocatedBorderHeight.Value-padding.Vertical-border.Vertical);
            var line = new Line(this,c,style,contentX,contentY,Math.Max(1,contentWidth),depth,definiteHeight,floatSpace);
            if (Display(c,n) == "list-item") ListMarker(c,n,style,contentX,contentY);
            if (n.Tag == "img")
            {
                Atom image = blockImage;
                // A block image's own box model is already represented by this block.
                image.Margin = new Edges(); image.Padding = new Edges(); image.Border = new Edges();
                image.Width = image.ImageWidth; image.Height = image.ImageHeight; image.Ascent = image.Height; image.Descent = 0;
                PaintAtom(c,new Positioned {Atom=image,X=contentX,Bounds=new RectangleF(contentX,contentY,image.Width,image.Height)});
            }
            else if(n.IsText) TextFlow(c,n,line,new List<Node>());
            else if(IsFormControl(n))
            {
                // Controls are painted values in this bounded browser. A select
                // exposes only its selected option, never its entire option list.
                string label=FormControlText(n);
                line.Add(TextAtom(c,n,style,label.Length==0 ? " " : label,new List<Node>(),false),false);
            }
            else
            {
                float tableBottom,flexBottom,gridBottom;
                float requestedHeight=definiteHeight??-1;
                if((Display(c,n)=="flex" || Display(c,n)=="inline-flex") && TryFlexContents(c,n,contentX,contentY,Math.Max(1,contentWidth),requestedHeight,depth+1,out flexBottom)) line.Y=flexBottom;
                else if((Display(c,n)=="grid" || Display(c,n)=="inline-grid") && TryGridContents(c,n,contentX,contentY,Math.Max(1,contentWidth),requestedHeight,depth+1,out gridBottom)) line.Y=gridBottom;
                else if(Display(c,n)=="table" && TryTableContents(c,n,contentX,contentY,Math.Max(1,contentWidth),depth+1,out tableBottom)) line.Y=tableBottom;
                else foreach (Node child in n.Children) Flow(c,child,line,new List<Node>(),depth+1);
            }
            line.Flush(false);
            float naturalHeight = blockImage != null ? blockImage.ImageHeight : Math.Max(0,line.Y-contentY);
            if(ownsFloatSpace) naturalHeight=Math.Max(naturalHeight,floatSpace.Bottom-contentY);
            if (n.Tag == "hr" && naturalHeight == 0) naturalHeight = 1;
            float height = definiteHeight??naturalHeight;
            float minHeight = HeightValue(style.Get("min-height"),style.FontSize,0,containingHeight), maxHeight = HeightValue(style.Get("max-height"),style.FontSize,Limit,containingHeight);
            if (borderBox) { minHeight = Math.Max(0,minHeight-padding.Vertical-border.Vertical); maxHeight = Math.Max(0,maxHeight-padding.Vertical-border.Vertical); }
            height = Math.Max(minHeight,Math.Min(maxHeight,height));
            if(allocatedCellWidth.HasValue && !flexAllocation || Display(c,n)=="table") height=Math.Max(naturalHeight,height);
            if(allocatedBorderHeight.HasValue) height=Math.Max(0,allocatedBorderHeight.Value-padding.Vertical-border.Vertical);
            box.Bounds = new RectangleF(x,y,outerWidth,height+padding.Vertical+border.Vertical);
            box.Content = new RectangleF(contentX,contentY,contentWidth,height);
            SetDecorations(decorations,box.Bounds,border);
            if (n.Tag == "hr" && style.Get("background-color", "transparent") == "transparent")
                c.Result.Items.Add(new DisplayItem { Kind="rect", Bounds=box.Content, Color=Color.FromArgb(140,150,165), Node=n });
            string href = Link(n);
            if (href != null && n.Tag == "a")
            {
                var hit=new HitRegion {Node=n,Href=href,Bounds=box.Bounds};c.Result.Links.Add(hit);
                if(cellOutput!=null) cellOutput.RootHit=hit;
            }
            c.Extent(box.Bounds);
            float bottom = Math.Min(Limit,box.Bounds.Bottom+margin.Bottom);
            c.Result.Height = Math.Max(c.Result.Height,bottom);
            if(cellOutput!=null)
            {
                cellOutput.ItemEnd=c.Result.Items.Count;cellOutput.BoxEnd=c.Result.Boxes.Count;cellOutput.LinkEnd=c.Result.Links.Count;
            }
            return bottom;
        }

        private static bool IsFormControl(Node node)
        {return node!=null && (node.Tag=="input" || node.Tag=="select" || node.Tag=="textarea" || node.Tag=="button");}
        private static string FormControlText(Node node)
        {
            if(node.Tag=="select")
            {
                return FormInteraction.SelectText(node)+"  \u25be";
            }
            if(node.Tag=="input")
            {
                string type=node.Attr("type").ToLowerInvariant();
                if(type=="checkbox") return node.Attributes.ContainsKey("checked") ? "\u2611" : "\u2610";
                if(type=="radio") return node.Attributes.ContainsKey("checked") ? "\u25cf" : "\u25cb";
                string value=node.Attr("value");
                if(type=="password") return new string('\u2022',Math.Min(128,value.Length));
                if(value!="") return NormalizeLabel(value);
                if(type=="submit") return "Submit";
                if(type=="reset") return "Reset";
                return NormalizeLabel(node.Attr("placeholder"));
            }
            return NormalizeLabel(node.TextContent());
        }
        private static string NormalizeLabel(string raw)
        {return String.Join(" ",(raw??"").Split((char[])null,StringSplitOptions.RemoveEmptyEntries));}
        private static float FormControlWidth(Context c,Node node,ComputedStyle style,float available)
        {
            float width=c.Measure(FormControlText(node),style);
            if(node.Tag=="input")
            {
                string type=node.Attr("type").ToLowerInvariant();
                if(type=="" || type=="text" || type=="search" || type=="url" || type=="email" || type=="password" || type=="tel" || type=="number")
                {
                    int size;if(!Int32.TryParse(node.Attr("size"),out size)) size=20;
                    width=c.Measure("0",style)*Math.Max(1,Math.Min(100,size));
                }
            }
            if(node.Tag=="textarea") width=Math.Max(width,style.FontSize*12);
            return Math.Min(available,Math.Max(style.FontSize,width)+Sides(style,"padding",available,true).Horizontal+Borders(style,available).Horizontal);
        }

        private sealed class Decoration
        {
            public DisplayItem Background, BackgroundImage, RoundedBorder, Left, Top, Right, Bottom;
            public ComputedStyle Style;
        }
        private static Decoration ReserveDecorations(Context c,Node node,ComputedStyle style,Edges border)
        {
            var d = new Decoration { Style=style };
            bool rounded=CornerRadius(style,1,1)>0;
            Color bg = CssValues.ColorValue(style.Get("background-color"),Color.Transparent);
            if (bg.A > 0) { d.Background = new DisplayItem { Kind=rounded ? "roundrect" : "rect",Color=bg,Node=node }; c.Result.Items.Add(d.Background); }
            string image=PageImages.Background(style);
            if(!String.IsNullOrEmpty(image)) image=UrlTools.Resolve(c.Page.BaseUrl,image);
            if(!String.IsNullOrEmpty(image))
            {
                d.BackgroundImage=new DisplayItem {Kind="background-image",Node=node,ImageUrl=image,
                    FontSize=style.FontSize,Text=style.Get("background-size","auto")+"\n"+style.Get("background-repeat","repeat")+"\n"+style.Get("background-position","0% 0%")};
                c.Result.Items.Add(d.BackgroundImage);
            }
            if(rounded && UniformBorder(style,border))
            {
                d.RoundedBorder=BorderItem(node,style,"left");d.RoundedBorder.Kind="roundborder";d.RoundedBorder.Thickness=border.Left;
                c.Result.Items.Add(d.RoundedBorder);return d;
            }
            if (border.Left>0) { d.Left = BorderItem(node,style,"left"); c.Result.Items.Add(d.Left); }
            if (border.Top>0) { d.Top = BorderItem(node,style,"top"); c.Result.Items.Add(d.Top); }
            if (border.Right>0) { d.Right = BorderItem(node,style,"right"); c.Result.Items.Add(d.Right); }
            if (border.Bottom>0) { d.Bottom = BorderItem(node,style,"bottom"); c.Result.Items.Add(d.Bottom); }
            return d;
        }
        private static DisplayItem BorderItem(Node n,ComputedStyle s,string side)
        {
            string raw=s.Get("border-"+side+"-color",s.Get("border-color",s.Get("color","black")));
            if(raw=="currentcolor") raw=s.Get("color","black");
            return new DisplayItem { Kind="rect",Node=n,Color=CssValues.ColorValue(raw,Color.Black) };
        }
        private static bool UniformBorder(ComputedStyle s,Edges b)
        {
            if(b.Left<=0 || Math.Abs(b.Left-b.Right)>.01f || Math.Abs(b.Left-b.Top)>.01f || Math.Abs(b.Left-b.Bottom)>.01f) return false;
            string kind=s.Get("border-left-style",s.Get("border-style","none"));
            int color=BorderItem(null,s,"left").Color.ToArgb();
            foreach(string side in new[] {"top","right","bottom"})
                if(s.Get("border-"+side+"-style",s.Get("border-style","none"))!=kind || BorderItem(null,s,side).Color.ToArgb()!=color) return false;
            return true;
        }
        private static float CornerRadius(ComputedStyle s,float width,float height)
        {
            // This bounded subset uses one circular radius at every corner. The
            // first shorthand value is supported; ellipses/per-corner values are not.
            string raw=s.Get("border-radius","0").Trim();
            int end=raw.IndexOfAny(new[] {' ','\t','\r','\n','/'});if(end>=0) raw=raw.Substring(0,end);
            float reference=Math.Max(0,Math.Min(width,height));
            return Math.Max(0,Math.Min(reference/2,CssValues.Length(raw,reference,s.FontSize,0)));
        }
        private static void SetDecorations(Decoration d,RectangleF r,Edges b)
        {
            float radius=CornerRadius(d.Style,r.Width,r.Height);
            if (d.Background != null) { d.Background.Bounds=r;d.Background.Radius=radius;d.Background.Kind=radius>0 ? "roundrect" : "rect"; }
            if(d.BackgroundImage!=null) {d.BackgroundImage.Bounds=r;d.BackgroundImage.Radius=radius;}
            if (d.RoundedBorder!=null) {d.RoundedBorder.Bounds=r;d.RoundedBorder.Radius=radius;}
            if (d.Left!=null) d.Left.Bounds=new RectangleF(r.X,r.Y,b.Left,r.Height);
            if (d.Top!=null) d.Top.Bounds=new RectangleF(r.X,r.Y,r.Width,b.Top);
            if (d.Right!=null) d.Right.Bounds=new RectangleF(r.Right-b.Right,r.Y,b.Right,r.Height);
            if (d.Bottom!=null) d.Bottom.Bounds=new RectangleF(r.X,r.Bottom-b.Bottom,r.Width,b.Bottom);
        }
        private static void ListMarker(Context c,Node n,ComputedStyle s,float x,float y)
        {
            if (s.Get("list-style-type") == "none") return;
            string text = "\u2022";
            if (n.Parent != null && (n.Parent.Tag == "ol" || s.Get("list-style-type") == "decimal"))
            {
                int start; if (!Int32.TryParse(n.Parent.Attr("start"),out start)) start=1;
                foreach (var child in n.Parent.Children) { if (child==n) break; if(child.Tag=="li") start++; }
                int specified; if(Int32.TryParse(n.Attr("value"),out specified)) start=specified;
                text=start.ToString(CultureInfo.InvariantCulture)+".";
            }
            if(s.FontSize<=0) return;
            float width=c.Measure(text,s);
            c.Result.Items.Add(TextItem(n,s,text,new RectangleF(x-width-8,y,width,LineHeight(s))));
        }

        private sealed class Atom
        {
            public Node Node;
            public ComputedStyle Style;
            public string Kind,Text,Href,ImageUrl;
            public List<Node> Ancestors;
            public float Width,Height,Ascent,Descent,ImageWidth,ImageHeight;
            public Edges Margin,Padding,Border;
            public LayoutResult Group;
            public bool IsSpace;
        }
        private Atom TextAtom(Context c,Node n,ComputedStyle s,string text,List<Node> ancestors,bool space)
        {
            FontMetrics m=c.Metrics(s); float natural=m.Ascent+m.Descent, leading=Math.Max(0,LineHeight(s)-natural)/2;
            return new Atom { Node=n,Style=s,Text=text,Kind="text",Href=Link(n),Ancestors=ancestors,IsSpace=space,
                Width=c.Measure(text,s),Height=natural,Ascent=m.Ascent+leading,Descent=m.Descent+leading };
        }
        private Atom ImageAtom(Context c,Node n,List<Node> ancestors,float availableWidth,float? containingHeight=null)
        {
            ComputedStyle s=c.Style(n); string url=PageImages.Source(c.Page,n,c.ViewportWidth>0 ? c.ViewportWidth : availableWidth);
            ImageResource resource; c.Page.Images.TryGetValue(url ?? "",out resource);
            float iw=resource==null ? 96 : resource.Width, ih=resource==null ? 64 : resource.Height;
            Edges margin=Sides(s,"margin",availableWidth,false), padding=Sides(s,"padding",availableWidth,true), border=Borders(s,availableWidth);
            string wr=s.Get("width"), hr=s.Get("height");
            bool wa=Auto(wr),ha=Auto(hr) || hr.IndexOf('%')>=0 && !containingHeight.HasValue; float width=wa ? iw : Dimension(wr,availableWidth,s.FontSize,iw);
            float height=ha ? ih : HeightValue(hr,s.FontSize,ih,containingHeight);
            bool bb=s.Get("box-sizing")=="border-box";
            if(bb && !wa) width=Math.Max(0,width-padding.Horizontal-border.Horizontal);
            if(bb && !ha) height=Math.Max(0,height-padding.Vertical-border.Vertical);
            if(!wa && ha) height=width*ih/Math.Max(1,iw);
            if(wa && !ha) width=height*iw/Math.Max(1,ih);
            float maximum=Dimension(s.Get("max-width"),availableWidth,s.FontSize,Limit);
            float minimum=Dimension(s.Get("min-width"),availableWidth,s.FontSize,0);
            if(bb) { maximum=Math.Max(0,maximum-padding.Horizontal-border.Horizontal); minimum=Math.Max(0,minimum-padding.Horizontal-border.Horizontal); }
            if(wa && ha) maximum=Math.Min(maximum,Math.Max(1,availableWidth-margin.Horizontal-padding.Horizontal-border.Horizontal));
            float maxHeight=HeightValue(s.Get("max-height"),s.FontSize,Limit,containingHeight);
            float minHeight=HeightValue(s.Get("min-height"),s.FontSize,0,containingHeight);
            if(bb) {maxHeight=Math.Max(0,maxHeight-padding.Vertical-border.Vertical);minHeight=Math.Max(0,minHeight-padding.Vertical-border.Vertical);}
            // Replaced content with automatic dimensions retains its intrinsic
            // ratio while constraints are satisfiable. An authored dimension is
            // independent: constraining the other axis must not rewrite it.
            if(wa && ha && width>0 && height>0)
            {
                float low=Math.Max(minimum/width,minHeight/height),high=Math.Min(maximum/width,maxHeight/height);
                float scale=Math.Max(low,Math.Min(high,1));
                if(low<=high) {width*=scale;height*=scale;}
                else {width=Math.Max(minimum,Math.Min(maximum,width));height=Math.Max(minHeight,Math.Min(maxHeight,height));}
            }
            else
            {
                float oldWidth=width; width=Math.Max(minimum,Math.Min(maximum,width));
                if(ha && oldWidth>0) height*=width/oldWidth;
                float oldHeight=height; height=Math.Max(minHeight,Math.Min(maxHeight,height));
                if(wa && oldHeight>0) width=Math.Max(minimum,Math.Min(maximum,width*height/oldHeight));
            }
            float outerHeight=Math.Max(0,height+margin.Vertical+padding.Vertical+border.Vertical);
            return new Atom {Node=n,Style=s,Kind="image",Href=Link(n),ImageUrl=url,Ancestors=ancestors,
                Width=Math.Max(0,width+margin.Horizontal+padding.Horizontal+border.Horizontal),Height=outerHeight,
                Ascent=outerHeight,Descent=0,ImageWidth=width,ImageHeight=height,Margin=margin,Padding=padding,Border=border};
        }

        private void Flow(Context c,Node n,Line line,List<Node> ancestors,int depth)
        {
            if(depth>MaxDepth) return;
            string display=Display(c,n); if(display=="none") return;
            if(OutOfFlowPositioned(c,n)) return;
            if(n.IsText) { TextFlow(c,n,line,ancestors); return; }
            if(display=="contents") {foreach(Node child in n.Children) Flow(c,child,line,ancestors,depth+1);return;}
            if(IsFloat(c,n) && TryFloat(c,n,line,depth)) return;
            if(IsBlock(display))
            {
                line.Flush(false);
                line.Y=line.Floats.Clear(c.Style(n).Get("clear"),line.Y);
                float blockX=line.BaseX,blockWidth=line.BaseWidth;
                if(NewFloatContext(c,n,c.Style(n)))
                {float left,right;line.Floats.Edges(blockX,line.Y,blockWidth,LineHeight(c.Style(n)),out left,out right);blockX=left;blockWidth=Math.Max(1,right-left);}
                line.Y=Block(c,n,blockX,line.Y,blockWidth,depth,containingHeight:line.ContainingHeight,floatSpace:line.Floats);
                line.RefreshFloats();
                return;
            }
            if(n.Tag=="br") { line.Flush(true); return; }
            if(n.Tag=="img") { line.Add(ImageAtom(c,n,ancestors,line.Width,line.ContainingHeight),true); return; }
            if(display=="inline-block" || display=="inline-flex" || display=="inline-grid")
            {
                ComputedStyle s=c.Style(n);
                float width=line.Width;
                if(Auto(s.Get("width")))
                {
                    // Bounded shrink-to-fit approximation; a specified width uses the normal box algorithm.
                    width=IsFormControl(n) ? FormControlWidth(c,n,s,line.Width) : Math.Min(line.Width,Math.Max(s.FontSize*2,c.Measure(n.TextContent(),s)+Sides(s,"padding",line.Width,true).Horizontal+Borders(s,line.Width).Horizontal));
                }
                var group=new LayoutResult();
                using(var sub=new Context(c.Page,c.Styles,c.Graphics,group,c.ClosedDetails))
                {
                    sub.Cancellation=c.Cancellation;sub.ViewportWidth=c.ViewportWidth;
                    float h=Block(sub,n,0,0,Math.Max(1,width),depth,containingHeight:line.ContainingHeight);
                    // The atom occupies its margin box; overflowing descendants do
                    // not enlarge that box (their painted extents are tracked later).
                    group.Height=Math.Max(0,h);
                    if(group.Boxes.Count>0)
                        group.Width=Math.Max(0,group.Boxes[0].Bounds.Right+Sides(s,"margin",width,false).Right);
                }
                line.Add(new Atom { Node=n,Style=s,Kind="group",Href=Link(n),Ancestors=ancestors,
                    Width=group.Width,Height=group.Height,Ascent=group.Height,Descent=0,Group=group },true);
                return;
            }
            var chain=new List<Node>(ancestors); chain.Add(n);
            // Empty inline elements still locate fragment destinations. Preserve
            // their zero-size position without inventing clickable ink or space.
            if(n.Children.Count==0 && (n.Attr("id")!="" || n.Tag=="a" && n.Attr("name")!=""))
                c.Result.Boxes.Add(new LayoutBox {Node=n,Display="inline",Bounds=new RectangleF(line.Cursor,line.Y,0,0),Content=new RectangleF(line.Cursor,line.Y,0,0)});
            ComputedStyle style=c.Style(n); Edges pad=Sides(style,"padding",line.Width,true),border=Borders(style,line.Width),margin=Sides(style,"margin",line.Width,false);
            float before=Math.Max(0,pad.Left+border.Left+margin.Left),after=Math.Max(0,pad.Right+border.Right+margin.Right);
            if(before>0) line.Add(new Atom {Node=n,Style=style,Kind="space",Ancestors=chain,Width=before,Ascent=LineHeight(style),Descent=0,Href=Link(n)},false);
            foreach(var child in n.Children) Flow(c,child,line,chain,depth+1);
            if(after>0) line.Add(new Atom {Node=n,Style=style,Kind="space",Ancestors=chain,Width=after,Ascent=LineHeight(style),Descent=0,Href=Link(n)},false);
        }

        private void TextFlow(Context c,Node n,Line line,List<Node> ancestors)
        {
            ComputedStyle s=c.Style(n); string white=s.Get("white-space","normal");
            string text=n.Text ?? "";
            if(white=="pre" || white=="pre-wrap" || white=="break-spaces")
            {
                string normalized=text.Replace("\r\n","\n").Replace('\r','\n').Replace("\t","    ");
                string[] rows=normalized.Split('\n');
                for(int i=0;i<rows.Length;i++)
                {
                    if(rows[i].Length>0)
                    {
                        if(white=="pre") line.Add(TextAtom(c,n,s,rows[i],ancestors,false),false);
                        else PreservedWords(c,n,s,rows[i],line,ancestors);
                    }
                    if(i<rows.Length-1) line.Flush(true);
                }
                return;
            }
            if(white=="pre-line") text=text.Replace("\r\n","\n").Replace('\r','\n');
            int cursor=0;
            while(cursor<text.Length)
            {
                if(white=="pre-line" && text[cursor]=='\n') { line.Flush(true); cursor++; continue; }
                bool whitespace=CssWhitespace(text[cursor]); int start=cursor++;
                while(cursor<text.Length && CssWhitespace(text[cursor])==whitespace && !(white=="pre-line" && text[cursor]=='\n')) cursor++;
                if(whitespace) line.Space(TextAtom(c,n,s," ",ancestors,true));
                else line.Add(TextAtom(c,n,s,text.Substring(start,cursor-start),ancestors,false),white!="nowrap");
            }
        }
        private void PreservedWords(Context c,Node n,ComputedStyle s,string text,Line line,List<Node> ancestors)
        {
            int i=0;
            while(i<text.Length)
            {
                bool ws=Char.IsWhiteSpace(text[i]); int start=i++;
                while(i<text.Length && Char.IsWhiteSpace(text[i])==ws) i++;
                line.Add(TextAtom(c,n,s,text.Substring(start,i-start),ancestors,ws),true);
            }
        }

        private sealed class Positioned
        {
            public Atom Atom; public float X; public RectangleF Bounds;
        }
        private sealed class InlineSegment
        {
            public Node Node; public RectangleF Bounds;
        }
        private sealed class Line
        {
            private LayoutEngine owner; private Context c; private ComputedStyle style; private int depth;
            public float X,Y,Width;
            public readonly float BaseX,BaseWidth;
            public readonly FloatSpace Floats;
            public float Cursor {get{return X+used;}}
            public float? ContainingHeight;
            private float used;
            private List<Atom> atoms=new List<Atom>();
            private Atom pendingSpace;
            public Line(LayoutEngine owner,Context c,ComputedStyle style,float x,float y,float width,int depth,float? containingHeight=null,FloatSpace floats=null)
            { this.owner=owner;this.c=c;this.style=style;BaseX=X=x;Y=y;BaseWidth=Width=width;this.depth=depth;ContainingHeight=containingHeight;Floats=floats??new FloatSpace();RefreshFloats(); }
            public void RefreshFloats(float minimumHeight=0)
            {
                float left,right,h=Math.Max(minimumHeight,LineHeight(style));
                Floats.Edges(BaseX,Y,BaseWidth,h,out left,out right);
                for(int pass=0;pass<256 && right-left<.1f;pass++)
                {float next=Floats.NextBottom(Y);if(next<=Y)break;Y=next;Floats.Edges(BaseX,Y,BaseWidth,h,out left,out right);}
                X=left;Width=Math.Max(.1f,right-left);
            }
            public void Space(Atom a) { if(atoms.Count>0) pendingSpace=a; }
            public void Add(Atom a,bool wrap)
            {
                if(Y>=Limit) return;
                if(atoms.Count==0) RefreshFloats(a.Ascent+a.Descent);
                float space=pendingSpace==null ? 0 : pendingSpace.Width;
                if(wrap && atoms.Count>0 && used+space+a.Width>Width+.1f) Flush(false);
                if(pendingSpace!=null && atoms.Count>0) { atoms.Add(pendingSpace);used+=pendingSpace.Width; }
                pendingSpace=null;
                if(wrap && a.Kind=="text" && !a.IsSpace && a.Width>Width && a.Text.Length>1)
                {
                    // Emergency wrapping guarantees progress for long URLs or pathological tokens.
                    string remaining=a.Text;
                    while(remaining.Length>0)
                    {
                        if(atoms.Count>0) Flush(false);
                        int low=1,high=remaining.Length,best=1;
                        while(low<=high)
                        {
                            int originalMid=(low+high)/2;
                            int mid=originalMid;
                            if(mid<remaining.Length && Char.IsHighSurrogate(remaining[mid-1]) && Char.IsLowSurrogate(remaining[mid])) mid++;
                            float w=c.Measure(remaining.Substring(0,mid),a.Style);
                            if(w<=Width+.1f) {best=mid;low=originalMid+1;} else high=originalMid-1;
                        }
                        if(best<remaining.Length && Char.IsHighSurrogate(remaining[best-1]) && Char.IsLowSurrogate(remaining[best])) best++;
                        Atom piece=owner.TextAtom(c,a.Node,a.Style,remaining.Substring(0,best),a.Ancestors,false);
                        atoms.Add(piece);used+=piece.Width;
                        remaining=remaining.Substring(best);
                        if(remaining.Length>0) Flush(false);
                    }
                    return;
                }
                atoms.Add(a);used+=a.Width;
            }
            public void Flush(bool force)
            {
                pendingSpace=null;
                if(atoms.Count==0) {if(force) Y=Math.Min(Limit,Y+LineHeight(style));return;}
                float ascent=0,descent=0;
                foreach(var a in atoms) {ascent=Math.Max(ascent,a.Ascent);descent=Math.Max(descent,a.Descent);}
                float h=Math.Max(LineHeight(style),ascent+descent);
                float slack=Math.Max(0,h-ascent-descent);ascent+=slack/2;
                float shift=0;string align=style.Get("text-align");
                if(align=="center") shift=Math.Max(0,(Width-used)/2);else if(align=="right" || align=="end") shift=Math.Max(0,Width-used);
                var positioned=new List<Positioned>();float cursor=X+shift;
                foreach(var a in atoms)
                {
                    float ay=Y+ascent-a.Ascent;
                    if(a.Kind=="text")
                    {
                        FontMetrics m=c.Metrics(a.Style);
                        ay=Y+ascent-m.Ascent;
                    }
                    var p=new Positioned {Atom=a,X=cursor,Bounds=new RectangleF(cursor,ay,a.Width,Math.Max(1,a.Height))};
                    positioned.Add(p);cursor+=a.Width;
                }
                // Inline ancestors receive one box per line. This avoids clickable
                // union rectangles spanning the empty gap between wrapped fragments.
                var segments=new List<InlineSegment>();var active=new Dictionary<Node,InlineSegment>();
                foreach(var p in positioned)
                {
                    var seen=new HashSet<Node>();
                    if(p.Atom.Ancestors!=null) foreach(Node node in p.Atom.Ancestors)
                    {
                        seen.Add(node);InlineSegment seg;
                        if(!active.TryGetValue(node,out seg))
                        {seg=new InlineSegment {Node=node,Bounds=new RectangleF(p.Bounds.X,Y,p.Bounds.Width,h)};active[node]=seg;segments.Add(seg);}
                        else seg.Bounds=RectangleF.Union(seg.Bounds,new RectangleF(p.Bounds.X,Y,p.Bounds.Width,h));
                    }
                    var remove=new List<Node>();foreach(var node in active.Keys) if(!seen.Contains(node)) remove.Add(node);
                    foreach(var node in remove) active.Remove(node);
                }
                foreach(var seg in segments)
                {
                    ComputedStyle ss=c.Style(seg.Node);Edges pad=Sides(ss,"padding",Width,true),b=Borders(ss,Width);
                    RectangleF r=seg.Bounds;r.Y-=pad.Top+b.Top;r.Height+=pad.Vertical+b.Vertical;
                    SetDecorations(ReserveDecorations(c,seg.Node,ss,b),r,b);
                    c.Result.Boxes.Add(new LayoutBox {Node=seg.Node,Display="inline",Bounds=r,Content=seg.Bounds});c.Extent(r);
                }
                foreach(var p in positioned) PaintAtom(c,p);
                Y=Math.Min(Limit,Y+h);c.Result.Height=Math.Max(c.Result.Height,Y);atoms.Clear();used=0;RefreshFloats();
            }
        }

        private static DisplayItem TextItem(Node n,ComputedStyle s,string text,RectangleF bounds)
        {
            return new DisplayItem {Kind="text",Node=n,Bounds=bounds,Text=text,FontFamily=s.Get("font-family","Segoe UI"),
                FontSize=s.FontSize,FontStyle=FontFlags(s),Color=CssValues.ColorValue(s.Get("color","black"),Color.Black),Href=Link(n)};
        }
        private static void PaintAtom(Context c,Positioned p)
        {
            Atom a=p.Atom;RectangleF r=p.Bounds;
            if(a.Kind=="text" && a.Style.FontSize>0 && r.Width>0) c.Result.Items.Add(TextItem(a.Node,a.Style,a.Text,r));
            else if(a.Kind=="image")
            {
                RectangleF box=new RectangleF(r.X+a.Margin.Left,r.Y+a.Margin.Top,
                    a.ImageWidth+a.Padding.Horizontal+a.Border.Horizontal,a.ImageHeight+a.Padding.Vertical+a.Border.Vertical);
                RectangleF content=new RectangleF(box.X+a.Border.Left+a.Padding.Left,box.Y+a.Border.Top+a.Padding.Top,a.ImageWidth,a.ImageHeight);
                SetDecorations(ReserveDecorations(c,a.Node,a.Style,a.Border),box,a.Border);
                c.Result.Boxes.Add(new LayoutBox {Node=a.Node,Display="inline",Bounds=box,Content=content});
                ImageResource resource;c.Page.Images.TryGetValue(a.ImageUrl??"",out resource);
                if(content.Width<=0 || content.Height<=0) { r=box; c.Extent(r); return; }
                if(resource!=null && resource.HasImage)
                    c.Result.Items.Add(new DisplayItem {Kind="image",Node=a.Node,ImageUrl=a.ImageUrl,Bounds=content,Href=a.Href});
                else
                {
                    c.Result.Items.Add(new DisplayItem {Kind="rect",Node=a.Node,Bounds=content,Color=Color.FromArgb(235,238,242)});
                    c.Result.Items.Add(new DisplayItem {Kind="border",Node=a.Node,Bounds=content,Color=Color.FromArgb(140,150,165),Thickness=1});
                    string label=a.Node.Attr("alt");if(label=="") label="[image unavailable]";
                    while(label.Length>1 && c.Measure(label,a.Style)>Math.Max(0,content.Width-8)) label=label.Substring(0,label.Length-1);
                    if(content.Width>12 && content.Height>LineHeight(a.Style))
                        c.Result.Items.Add(TextItem(a.Node,a.Style,label,new RectangleF(content.X+4,content.Y+4,Math.Max(0,content.Width-8),LineHeight(a.Style))));
                }
                r=box;c.Extent(content);
            }
            else if(a.Kind=="group")
            {
                float dx=r.X,dy=r.Y;
                foreach(var item in a.Group.Items)
                {
                    item.Bounds=new RectangleF(item.Bounds.X+dx,item.Bounds.Y+dy,item.Bounds.Width,item.Bounds.Height);
                    c.Result.Items.Add(item);c.Extent(item.Bounds);
                }
                foreach(var box in a.Group.Boxes)
                {
                    box.Bounds=new RectangleF(box.Bounds.X+dx,box.Bounds.Y+dy,box.Bounds.Width,box.Bounds.Height);
                    box.Content=new RectangleF(box.Content.X+dx,box.Content.Y+dy,box.Content.Width,box.Content.Height);c.Result.Boxes.Add(box);
                }
                foreach(var hit in a.Group.Links)
                {hit.Bounds=new RectangleF(hit.Bounds.X+dx,hit.Bounds.Y+dy,hit.Bounds.Width,hit.Bounds.Height);c.Result.Links.Add(hit);}
            }
            if(a.Href!=null && r.Width>0 && r.Height>0) c.Result.Links.Add(new HitRegion {Node=a.Node,Href=a.Href,Bounds=r});
            c.Extent(r);
        }
    }
}
