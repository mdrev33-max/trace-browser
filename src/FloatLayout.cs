using System;
using System.Collections.Generic;
using System.Drawing;

namespace TraceBrowser
{
    public sealed partial class LayoutEngine
    {
        private sealed class FloatRegion
        {public RectangleF Bounds;public bool Right;}
        private sealed class FloatSpace
        {
            public readonly List<FloatRegion> Regions=new List<FloatRegion>();
            public float Bottom;
            public void Edges(float x,float y,float width,float height,out float left,out float right)
            {
                left=x;right=x+width;
                foreach(FloatRegion region in Regions)
                {
                    RectangleF r=region.Bounds;
                    if(r.Bottom<=y+.01f || r.Top>=y+Math.Max(.1f,height) || r.Right<=x || r.Left>=x+width) continue;
                    if(region.Right) right=Math.Min(right,r.Left);else left=Math.Max(left,r.Right);
                }
            }
            public float NextBottom(float y)
            {float next=Limit;foreach(FloatRegion r in Regions)if(r.Bounds.Bottom>y+.01f)next=Math.Min(next,r.Bounds.Bottom);return next==Limit ? y : next;}
            public float Clear(string mode,float y)
            {
                mode=(mode??"").ToLowerInvariant();
                if(mode!="both" && mode!="left" && mode!="right") return y;
                foreach(FloatRegion region in Regions)if(mode=="both" || region.Right && mode=="right" || !region.Right && mode=="left") y=Math.Max(y,region.Bounds.Bottom);
                return y;
            }
        }
        private static bool IsFloat(Context c,Node node)
        {string value=c.Style(node).Get("float").ToLowerInvariant();return value=="left" || value=="right";}
        private static bool NewFloatContext(Context c,Node node,ComputedStyle style)
        {
            string display=Display(c,node),overflow=style.Get("overflow","visible");
            return IsFloat(c,node) || OutOfFlowPositioned(c,node) || display=="flow-root" || display=="inline-block" || display=="flex" || display=="inline-flex" || display=="grid" || display=="inline-grid" || display=="table" || display=="table-cell" || overflow=="hidden" || overflow=="auto" || overflow=="scroll";
        }
        private bool TryFloat(Context c,Node node,Line line,int depth)
        {
            if(line.Floats.Regions.Count>=256) return false;
            line.Flush(false);ComputedStyle style=c.Style(node);bool right=style.Get("float").Equals("right",StringComparison.OrdinalIgnoreCase);
            Edges margin=Sides(style,"margin",line.BaseWidth,false),padding=Sides(style,"padding",line.BaseWidth,true),border=Borders(style,line.BaseWidth);
            float preferred=FlexPreferredWidth(c,node,line.BaseWidth,depth+1);
            if(!Auto(style.Get("width"))) preferred=Dimension(style.Get("width"),line.BaseWidth,style.FontSize,preferred)+(style.Get("box-sizing")=="border-box" ? 0 : padding.Horizontal+border.Horizontal);
            float available=Math.Max(1,Math.Min(line.BaseWidth,preferred+margin.Horizontal));
            var group=new LayoutResult();
            using(var sub=new Context(c.Page,c.Styles,c.Graphics,group,c.ClosedDetails))
            {sub.Cancellation=c.Cancellation;sub.ViewportWidth=c.ViewportWidth;Block(sub,node,0,0,available,depth,containingHeight:line.ContainingHeight);}
            if(group.Boxes.Count==0) return true;
            LayoutBox root=group.Boxes[0];float outerWidth=Math.Max(0,root.Bounds.Width+margin.Horizontal),outerHeight=Math.Max(0,root.Bounds.Height+margin.Vertical);
            float y=line.Floats.Clear(style.Get("clear"),line.Y),left,rightEdge;
            line.Floats.Edges(line.BaseX,y,line.BaseWidth,outerHeight,out left,out rightEdge);
            for(int pass=0;pass<256 && rightEdge-left<outerWidth-.1f;pass++)
            {float next=line.Floats.NextBottom(y);if(next<=y)break;y=next;line.Floats.Edges(line.BaseX,y,line.BaseWidth,outerHeight,out left,out rightEdge);}
            float x=right ? rightEdge-outerWidth : left;
            AppendFlexGroup(c,group,x,y);
            line.Floats.Regions.Add(new FloatRegion {Bounds=new RectangleF(x,y,outerWidth,outerHeight),Right=right});
            line.Floats.Bottom=Math.Max(line.Floats.Bottom,y+outerHeight);
            line.RefreshFloats();return true;
        }
    }
}
