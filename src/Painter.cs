using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace TraceBrowser
{
    // Interaction is a paint-time overlay. A cached layout can be restored in
    // another tab without carrying a previous pointer position or visited color.
    public sealed class LinkPaintState
    {
        public Node HoveredLink, FocusedLink, FocusedControl;
        public Func<string, bool> IsVisited;
        public bool ShowFocus;
        public Color VisitedColor = Color.FromArgb(104, 29, 168);

        public static Node Anchor(Node node)
        {
            for (int depth=0; node!=null && depth<2048; node=node.Parent,depth++)
                if (node.Tag=="a" && node.Attributes.ContainsKey("href")) return node;
            return null;
        }
        public static string CanonicalUrl(string value)
        {
            Uri uri;
            if (!Uri.TryCreate(value,UriKind.Absolute,out uri) ||
                (uri.Scheme!="http" && uri.Scheme!="https")) return null;
            // Fragments name a location inside a document, not a new visit.
            string absolute=uri.AbsoluteUri;int fragment=absolute.IndexOf('#');
            return fragment<0 ? absolute : absolute.Substring(0,fragment);
        }
    }

    public static partial class Painter
    {
        // A display-list interpreter: no HTML widgets, embedded engines or implicit layout.
        public static void Paint(Graphics g, LayoutResult layout, LoadedPage page, RectangleF visible)
        { Paint(g,layout,page,visible,null); }
        public static void Paint(Graphics g, LayoutResult layout, LoadedPage page, RectangleF visible, LinkPaintState links)
        {
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            var visited=new Dictionary<string,bool>(StringComparer.Ordinal);
            foreach (var item in layout.Items)
            {
                if (item.Bounds.Width<=0 || item.Bounds.Height<=0 || !item.Bounds.IntersectsWith(visible)) continue;
                if(item.Clip.HasValue && !item.Clip.Value.IntersectsWith(visible)) continue;
                GraphicsState saved=null;
                if(item.Clip.HasValue) {saved=g.Save();g.SetClip(item.Clip.Value,CombineMode.Intersect);}
                try
                {
                if (item.Kind == "rect")
                {
                    if (item.Color.A > 0) using (var b = new SolidBrush(item.Color)) g.FillRectangle(b, item.Bounds);
                }
                else if (item.Kind == "border")
                {
                    using (var p = new Pen(item.Color, Math.Max(1, item.Thickness)))
                    {
                        p.Alignment = PenAlignment.Inset;
                        g.DrawRectangle(p, item.Bounds.X, item.Bounds.Y, item.Bounds.Width, item.Bounds.Height);
                    }
                }
                else if(item.Kind=="roundrect" || item.Kind=="roundborder")
                {
                    // Rounding is our primitive geometry, independent of browser
                    // chrome and any HTML widget. Fill a border ring inside the box.
                    SmoothingMode previous=g.SmoothingMode;g.SmoothingMode=SmoothingMode.AntiAlias;
                    try
                    {
                        if(item.Kind=="roundrect")
                        {
                            if(item.Color.A>0) using(var path=RoundedPath(item.Bounds,item.Radius))
                            using(var brush=new SolidBrush(item.Color)) g.FillPath(brush,path);
                        }
                        else
                        {
                            float thickness=Math.Max(.1f,Math.Min(Math.Min(item.Bounds.Width,item.Bounds.Height),item.Thickness));
                            RectangleF inset=item.Bounds;inset.Inflate(-thickness,-thickness);
                            using(var outer=RoundedPath(item.Bounds,item.Radius))
                            using(var ring=new GraphicsPath(FillMode.Alternate))
                            using(var brush=new SolidBrush(item.Color))
                            {
                                ring.AddPath(outer,false);
                                if(inset.Width>0 && inset.Height>0)
                                    using(var inner=RoundedPath(inset,Math.Max(0,item.Radius-thickness))) ring.AddPath(inner,false);
                                g.FillPath(brush,ring);
                            }
                        }
                    }
                    finally {g.SmoothingMode=previous;}
                }
                else if(item.Kind=="background-image") PaintBackgroundImage(g,page,item);
                else if (item.Kind == "text")
                {
                    if(item.FontSize<=0)continue;
                    FontStyle flags=item.FontStyle;Color color=item.Color;
                    if(links!=null && item.Href!=null)
                    {
                        if(links.HoveredLink!=null && LinkPaintState.Anchor(item.Node)==links.HoveredLink) flags|=FontStyle.Underline;
                        if(links.IsVisited!=null)
                        {
                            bool wasVisited;
                            if(!visited.TryGetValue(item.Href,out wasVisited))
                            {wasVisited=links.IsVisited(item.Href);visited[item.Href]=wasVisited;}
                            if(wasVisited) color=links.VisitedColor;
                        }
                    }
                    using (var font = Fonts.Create(item.FontFamily, item.FontSize, flags))
                    using (var brush = new SolidBrush(color))
                    using (var format = Fonts.Format())
                        g.DrawString(item.Text ?? "", font, brush, item.Bounds.Location, format);
                }
                else if (item.Kind == "image")
                {
                    ImageResource image;
                    if (item.ImageUrl != null && page.Images.TryGetValue(item.ImageUrl, out image) && image.Bitmap != null)
                        g.DrawImage(image.Bitmap, item.Bounds);
                    else
                    {
                        using (var b = new SolidBrush(Color.FromArgb(238, 242, 247))) g.FillRectangle(b, item.Bounds);
                        using (var p = new Pen(Color.FromArgb(166, 178, 192)))
                        { g.DrawRectangle(p, item.Bounds.X, item.Bounds.Y, Math.Max(1,item.Bounds.Width-1),Math.Max(1,item.Bounds.Height-1)); }
                        using (var f = Fonts.Create("Segoe UI", 11, FontStyle.Regular))
                        using (var b = new SolidBrush(Color.FromArgb(74, 88, 105)))
                            g.DrawString(String.IsNullOrEmpty(item.Text) ? "Image unavailable" : item.Text, f, b, item.Bounds);
                    }
                }
                }
                finally {if(saved!=null) g.Restore(saved);}
            }
            if(links!=null && links.ShowFocus) PaintFocus(g,layout,visible,links);
        }
        private static void PaintFocus(Graphics g,LayoutResult layout,RectangleF visible,LinkPaintState state)
        {
            var rectangles=new List<RectangleF>();
            float controlRadius=3;
            if(state.FocusedControl!=null)
                foreach(DisplayItem item in layout.Items)
                    if(item.Node==state.FocusedControl && (item.Kind=="roundrect" || item.Kind=="roundborder"))controlRadius=Math.Max(controlRadius,item.Radius);
            if(state.FocusedLink!=null)
                foreach(HitRegion hit in layout.Links)
                    if(LinkPaintState.Anchor(hit.Node)==state.FocusedLink) AddFocusRectangle(rectangles,hit.Bounds);
            if(state.FocusedControl!=null)
                foreach(LayoutBox box in layout.Boxes)
                    if(box.Node==state.FocusedControl)
                        AddFocusRectangle(rectangles,box.Clip.HasValue ? RectangleF.Intersect(box.Bounds,box.Clip.Value) : box.Bounds);
            GraphicsState saved=g.Save();
            try
            {
                g.SetClip(visible,CombineMode.Intersect);
                using(var pen=new Pen(Color.FromArgb(26,115,232),2))
                    foreach(RectangleF rectangle in rectangles)
                    {
                        if(rectangle.Width<2 || rectangle.Height<2 || !rectangle.IntersectsWith(visible)) continue;
                        RectangleF inset=rectangle;inset.Inflate(-1,-1);
                        using(var path=RoundedPath(inset,state.FocusedControl!=null ? controlRadius : 3)) g.DrawPath(pen,path);
                    }
            }
            finally {g.Restore(saved);}
        }
        private static void AddFocusRectangle(List<RectangleF> rectangles,RectangleF candidate)
        {
            if(candidate.Width<=0 || candidate.Height<=0)return;
            // Inline words share one outline per line. A block link's outer hit
            // rectangle subsumes its words rather than drawing duplicate rings.
            for(int i=rectangles.Count-1;i>=0;i--)
            {
                RectangleF previous=rectangles[i];
                if(previous.Contains(candidate))return;
                bool sameLine=Math.Abs(previous.Top-candidate.Top)<2 && Math.Abs(previous.Bottom-candidate.Bottom)<2;
                bool adjacent=previous.Left<=candidate.Right+8 && previous.Right+8>=candidate.Left;
                if(candidate.Contains(previous) || sameLine && adjacent)
                {candidate=RectangleF.Union(candidate,previous);rectangles.RemoveAt(i);}
            }
            rectangles.Add(candidate);
        }
        private static GraphicsPath RoundedPath(RectangleF bounds,float radius)
        {
            var path=new GraphicsPath();radius=Math.Max(0,Math.Min(Math.Min(bounds.Width,bounds.Height)/2,radius));
            if(radius<=0) {path.AddRectangle(bounds);return path;}
            float d=radius*2;
            path.AddArc(bounds.Left,bounds.Top,d,d,180,90);
            path.AddArc(bounds.Right-d,bounds.Top,d,d,270,90);
            path.AddArc(bounds.Right-d,bounds.Bottom-d,d,d,0,90);
            path.AddArc(bounds.Left,bounds.Bottom-d,d,d,90,90);
            path.CloseFigure();return path;
        }
    }
}
