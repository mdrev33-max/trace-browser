using System;
using System.Collections.Generic;
using System.Drawing;

namespace TraceBrowser
{
    public sealed partial class LayoutEngine
    {
        // Relative offsets move ink and interactions together after flow sizing;
        // the following sibling still uses the element's original flow position.
        private static void ApplyRelativeOffsets(Context c,float width,float height)
        {
            var boxes=new Dictionary<Node,LayoutBox>();
            foreach(LayoutBox box in c.Result.Boxes) if(!boxes.ContainsKey(box.Node)) boxes.Add(box.Node,box);
            var offsets=new Dictionary<Node,PointF>();
            foreach(Node node in c.Page.Document.Descendants())
            {
                c.Cancellation.ThrowIfCancellationRequested();
                PointF offset=PointF.Empty;if(node.Parent!=null) offsets.TryGetValue(node.Parent,out offset);
                ComputedStyle style=c.Style(node);
                if(!node.IsText && style.Get("position")=="relative")
                {
                    RectangleF containing=new RectangleF(0,0,width,height);LayoutBox own;
                    for(Node parent=node.Parent;parent!=null;parent=parent.Parent)
                    {
                        LayoutBox parentBox;if(boxes.TryGetValue(parent,out parentBox) && parentBox.Display!="inline") {containing=parentBox.Content;break;}
                    }
                    float? left=Inset(style,"left",containing.Width),right=Inset(style,"right",containing.Width);
                    float? top=Inset(style,"top",containing.Height),bottom=Inset(style,"bottom",containing.Height);
                    offset.X+=left??-(right??0);offset.Y+=top??-(bottom??0);
                    if(boxes.TryGetValue(node,out own))
                    {PointF transform=Translation(style.Get("transform"),own.Bounds.Width,own.Bounds.Height,style.FontSize);offset.X+=transform.X;offset.Y+=transform.Y;}
                }
                // Fixed positioning belongs to the viewport and does not inherit
                // the ancestor's relative movement.
                else if(!node.IsText && style.Get("position")=="fixed") offset=PointF.Empty;
                offsets[node]=offset;
            }
            foreach(LayoutBox box in c.Result.Boxes)
            {PointF offset;if(offsets.TryGetValue(box.Node,out offset)){box.Bounds=MoveRelative(box.Bounds,offset);box.Content=MoveRelative(box.Content,offset);}}
            foreach(DisplayItem item in c.Result.Items)
            {PointF offset;if(item.Node!=null && offsets.TryGetValue(item.Node,out offset)) item.Bounds=MoveRelative(item.Bounds,offset);}
            foreach(HitRegion hit in c.Result.Links)
            {PointF offset;if(hit.Node!=null && offsets.TryGetValue(hit.Node,out offset)) hit.Bounds=MoveRelative(hit.Bounds,offset);}
        }
        private static RectangleF MoveRelative(RectangleF rect,PointF offset)
        {rect.Offset(offset);return rect;}
    }
}
