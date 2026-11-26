using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text.RegularExpressions;

namespace TraceBrowser
{
    public sealed partial class LayoutEngine
    {
        // A positioned pass preserves normal-flow heights and resolves absolute
        // descendants against their nearest positioned ancestor's padding box.
        // Fixed boxes also leave flow and use the initial containing block. They
        // remain in document coordinates (no viewport scroll pinning). Paint order
        // is document order after normal flow, without full stacking contexts.
        private static bool OutOfFlowPositioned(Context c,Node node)
        {
            if(node.IsText) return false;string position=c.Style(node).Get("position");
            return position.Equals("absolute",StringComparison.OrdinalIgnoreCase) || position.Equals("fixed",StringComparison.OrdinalIgnoreCase);
        }
        private void LayoutPositioned(Context c,float viewportWidth,float documentHeight)
        {
            int positioned=0;
            foreach(Node node in c.Page.Document.Descendants())
            {
                if(!OutOfFlowPositioned(c,node) || Display(c,node)=="none") continue;
                bool hiddenAncestor=false;int depth=0;
                for(Node parent=node.Parent;parent!=null;parent=parent.Parent)
                {if(Display(c,parent)=="none") {hiddenAncestor=true;break;}if(++depth>MaxDepth) break;}
                if(hiddenAncestor || depth>MaxDepth || positioned++>=2048) continue;
                ComputedStyle style=c.Style(node);
                RectangleF initial=new RectangleF(0,0,viewportWidth,Math.Max(1,documentHeight));
                RectangleF containing=style.Get("position").Equals("fixed",StringComparison.OrdinalIgnoreCase) ? initial : PositionedContainingBlock(c,node,initial);
                Edges margin=Sides(style,"margin",containing.Width,false),padding=Sides(style,"padding",containing.Width,true),border=Borders(style,containing.Width);
                float? left=Inset(style,"left",containing.Width),right=Inset(style,"right",containing.Width);
                float? top=Inset(style,"top",containing.Height),bottom=Inset(style,"bottom",containing.Height);
                bool borderBox=style.Get("box-sizing")=="border-box";
                float extraWidth=padding.Horizontal+border.Horizontal,extraHeight=padding.Vertical+border.Vertical;
                float available=Math.Max(0,containing.Width-(left??0)-(right??0)-margin.Horizontal);
                float width;
                if(!Auto(style.Get("width"))) width=Dimension(style.Get("width"),containing.Width,style.FontSize,available)+(borderBox ? 0 : extraWidth);
                else if(left.HasValue && right.HasValue) width=available;
                else width=Math.Min(available,FlexPreferredWidth(c,node,available,depth+1));
                float minimum=Dimension(style.Get("min-width"),containing.Width,style.FontSize,0)+(borderBox ? 0 : extraWidth);
                float maximum=Dimension(style.Get("max-width"),containing.Width,style.FontSize,Limit)+(borderBox ? 0 : extraWidth);
                width=Math.Max(extraWidth,Math.Max(minimum,Math.Min(maximum,width)));
                float? height=null;
                if(!Auto(style.Get("height"))) height=Dimension(style.Get("height"),containing.Height,style.FontSize,0)+(borderBox ? 0 : extraHeight);
                else if(top.HasValue && bottom.HasValue) height=Math.Max(0,containing.Height-top.Value-bottom.Value-margin.Vertical);
                if(height.HasValue)
                {
                    float minHeight=Dimension(style.Get("min-height"),containing.Height,style.FontSize,0)+(borderBox ? 0 : extraHeight);
                    float maxHeight=Dimension(style.Get("max-height"),containing.Height,style.FontSize,Limit)+(borderBox ? 0 : extraHeight);
                    height=Math.Max(extraHeight,Math.Max(minHeight,Math.Min(maxHeight,height.Value)));
                }
                var group=new LayoutResult();
                using(var sub=new Context(c.Page,c.Styles,c.Graphics,group,c.ClosedDetails))
                {sub.Cancellation=c.Cancellation;sub.ViewportWidth=c.ViewportWidth;Block(sub,node,0,0,Math.Max(1,width),depth,Math.Max(0,width),null,height,true);}
                if(group.Boxes.Count==0) continue;
                RectangleF box=group.Boxes[0].Bounds;
                float x=left.HasValue ? containing.Left+left.Value+margin.Left : right.HasValue ? containing.Right-right.Value-margin.Right-box.Width : containing.Left+margin.Left;
                float y=top.HasValue ? containing.Top+top.Value+margin.Top : bottom.HasValue ? containing.Bottom-bottom.Value-margin.Bottom-box.Height : containing.Top+margin.Top;
                PointF translation=Translation(style.Get("transform"),box.Width,box.Height,style.FontSize);
                AppendFlexGroup(c,group,x+translation.X,y+translation.Y);
            }
        }
        private static RectangleF PositionedContainingBlock(Context c,Node node,RectangleF initial)
        {
            for(Node parent=node.Parent;parent!=null;parent=parent.Parent)
            {
                string position=c.Style(parent).Get("position","static").ToLowerInvariant();
                if(position=="static" || position=="") continue;
                foreach(LayoutBox box in c.Result.Boxes) if(box.Node==parent)
                {
                    Edges border=Borders(c.Style(parent),box.Bounds.Width);
                    return new RectangleF(box.Bounds.Left+border.Left,box.Bounds.Top+border.Top,
                        Math.Max(0,box.Bounds.Width-border.Horizontal),Math.Max(0,box.Bounds.Height-border.Vertical));
                }
            }
            return initial;
        }
        private static float? Inset(ComputedStyle style,string property,float reference)
        {
            string raw=style.Get(property);if(Auto(raw)) return null;
            float value=CssValues.Length(raw,reference,style.FontSize,Single.NaN);
            return Single.IsNaN(value) || Single.IsInfinity(value) ? (float?)null : Math.Max(-Limit,Math.Min(Limit,value));
        }
        private static PointF Translation(string transform,float width,float height,float em)
        {
            float x=0,y=0;
            foreach(Match match in Regex.Matches(transform??"",@"translate(X|Y|3d)?\s*\(([^)]*)\)",RegexOptions.IgnoreCase))
            {
                string kind=match.Groups[1].Value.ToLowerInvariant();
                string[] parts=match.Groups[2].Value.Split(new[] {',',' ','\t','\r','\n'},StringSplitOptions.RemoveEmptyEntries);
                if(parts.Length==0) continue;
                if(kind=="y") y+=CssValues.Length(parts[0],height,em,0);
                else {x+=CssValues.Length(parts[0],width,em,0);if(kind!="x" && parts.Length>1) y+=CssValues.Length(parts[1],height,em,0);}
            }
            return new PointF(Math.Max(-Limit,Math.Min(Limit,x)),Math.Max(-Limit,Math.Min(Limit,y)));
        }
    }
}
