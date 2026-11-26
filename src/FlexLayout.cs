using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;

namespace TraceBrowser
{
    // Flex items use our ordinary block/text/image pipeline at an allocated size.
    // This bounded implementation supports row wrapping and column flow. Column
    // wrapping, baseline alignment and absolutely positioned children are not a
    // complete CSS flex formatting context.
    public sealed partial class LayoutEngine
    {
        private const int MaxFlexItems=256;
        private sealed class FlexItem
        {
            public Node Node;
            public ComputedStyle Style;
            public Edges Margin,Padding,Border;
            public float Basis,Size,Minimum,Maximum,Grow,Shrink,Cross,Before,After,CrossBefore,CrossAfter;
            public float Width,Height;
            public int Order,Index;
            public bool CrossAuto;
            public string Align;
            public LayoutResult Group;
        }
        private sealed class FlexLine
        {
            public readonly List<FlexItem> Items=new List<FlexItem>();
            public float Cross,MainUsed;
        }
        private bool TryFlexContents(Context c,Node container,float x,float y,float width,float definiteHeight,int depth,out float bottom)
        {
            bottom=y;if(depth>MaxDepth) return true;
            ComputedStyle style=c.Style(container);
            string direction=style.Get("flex-direction","row");
            bool column=direction=="column" || direction=="column-reverse",reverse=direction.EndsWith("reverse");
            string wrap=style.Get("flex-wrap","nowrap");bool wrapping=!column && wrap!="nowrap";
            float mainGap=Gap(style,column ? "row-gap" : "column-gap",width);
            float crossGap=Gap(style,column ? "column-gap" : "row-gap",width);
            var items=new List<FlexItem>();int index=0;
            foreach(Node child in FormattingChildren(c,container))
            {
                if(items.Count>=MaxFlexItems) break;
                if(Display(c,child)=="none" || OutOfFlowPositioned(c,child) || child.IsText && String.IsNullOrWhiteSpace(child.Text)) continue;
                var item=CreateFlexItem(c,child,width,definiteHeight,column,reverse,style.Get("align-items","stretch"),depth+1);
                item.Index=index++;items.Add(item);
            }
            if(items.Count==0) return true;
            items.Sort(delegate(FlexItem a,FlexItem b) {int order=a.Order.CompareTo(b.Order);return order==0 ? a.Index.CompareTo(b.Index) : order;});
            float availableMain=column ? definiteHeight : width;
            if(availableMain<0)
            {
                availableMain=mainGap*Math.Max(0,items.Count-1);
                foreach(var item in items) availableMain+=item.Basis+item.Before+item.After;
            }
            availableMain=Math.Min(Limit,Math.Max(0,availableMain));
            var lines=new List<FlexLine>();var current=new FlexLine();lines.Add(current);
            foreach(var item in items)
            {
                float needed=item.Basis+item.Before+item.After+(current.Items.Count>0 ? mainGap : 0);
                if(wrapping && current.Items.Count>0 && current.MainUsed+needed>availableMain+.1f)
                {current=new FlexLine();lines.Add(current);needed=item.Basis+item.Before+item.After;}
                current.Items.Add(item);current.MainUsed+=needed;
            }
            foreach(var line in lines)
            {
                FlexSizes(line,availableMain,mainGap);
                foreach(var item in line.Items)
                {
                    if(column) RenderFlexItem(c,item,item.Width,item.Size,depth+1,definiteHeight);
                    else RenderFlexItem(c,item,item.Size,null,depth+1,definiteHeight);
                    item.Cross=column ? item.Width : item.Height;
                    line.Cross=Math.Max(line.Cross,item.Cross+item.CrossBefore+item.CrossAfter);
                }
            }
            float naturalCross=crossGap*Math.Max(0,lines.Count-1);foreach(var line in lines) naturalCross+=line.Cross;
            float availableCross=column ? width : definiteHeight<0 ? naturalCross : definiteHeight;
            availableCross=Math.Max(0,availableCross);
            if(lines.Count==1 && !wrapping) lines[0].Cross=availableCross;
            float totalCross=crossGap*Math.Max(0,lines.Count-1);foreach(var line in lines) totalCross+=line.Cross;
            float crossFree=Math.Max(0,availableCross-totalCross),crossOffset=0,extraCrossGap=0;
            string alignContent=style.Get("align-content","stretch");
            if(alignContent=="stretch" && lines.Count>0 && crossFree>0)
            {foreach(var line in lines) line.Cross+=crossFree/lines.Count;crossFree=0;}
            else AlignmentSpacing(alignContent,crossFree,lines.Count,out crossOffset,out extraCrossGap);
            float crossCursor=crossOffset;
            foreach(var line in lines)
            {
                float mainUsed=mainGap*Math.Max(0,line.Items.Count-1);
                foreach(var item in line.Items) mainUsed+=item.Size+item.Before+item.After;
                float mainOffset,extraMainGap;
                AlignmentSpacing(style.Get("justify-content","flex-start"),Math.Max(0,availableMain-mainUsed),line.Items.Count,out mainOffset,out extraMainGap);
                float mainCursor=mainOffset;
                float lineCross=wrap=="wrap-reverse" && !column ? availableCross-crossCursor-line.Cross : crossCursor;
                foreach(var item in line.Items)
                {
                    float room=Math.Max(0,line.Cross-item.CrossBefore-item.CrossAfter);
                    if(item.Align=="stretch" && item.CrossAuto)
                    {
                        if(column) RenderFlexItem(c,item,ClampFlexCross(item,room,true),item.Size,depth+1,definiteHeight);
                        else RenderFlexItem(c,item,item.Size,ClampFlexCross(item,room,false),depth+1,definiteHeight);
                        item.Cross=column ? item.Width : item.Height;
                    }
                    float crossAlign=0,spare=Math.Max(0,room-item.Cross);
                    if(item.Align=="center") crossAlign=spare/2;
                    else if(item.Align=="flex-end" || item.Align=="end" || item.Align=="self-end") crossAlign=spare;
                    float mainPosition=reverse ? availableMain-mainCursor-item.Before-item.Size : mainCursor+item.Before;
                    float crossPosition=lineCross+item.CrossBefore+crossAlign;
                    float dx=x+(column ? crossPosition : mainPosition),dy=y+(column ? mainPosition : crossPosition);
                    AppendFlexGroup(c,item.Group,dx,dy);
                    mainCursor+=item.Before+item.Size+item.After+mainGap+extraMainGap;
                }
                crossCursor+=line.Cross+crossGap+extraCrossGap;
            }
            bottom=y+(column ? availableMain : Math.Max(naturalCross,availableCross));return true;
        }
        private FlexItem CreateFlexItem(Context c,Node node,float width,float height,bool column,bool reverse,string alignment,int depth)
        {
            ComputedStyle style=c.Style(node);var item=new FlexItem {Node=node,Style=style};
            item.Margin=Sides(style,"margin",width,false);item.Padding=Sides(style,"padding",width,true);item.Border=Borders(style,width);
            item.Grow=FlexNumber(style.Get("flex-grow","0"),0);item.Shrink=FlexNumber(style.Get("flex-shrink","1"),1);
            Int32.TryParse(style.Get("order","0"),out item.Order);
            item.Align=style.Get("align-self","auto");if(item.Align=="auto") item.Align=alignment;
            float preferred=FlexPreferredWidth(c,node,width,depth);
            bool borderBox=style.Get("box-sizing")=="border-box";
            float widthExtra=item.Padding.Horizontal+item.Border.Horizontal;
            float naturalWidth=Auto(style.Get("width")) ? preferred : Dimension(style.Get("width"),width,style.FontSize,preferred)+(borderBox ? 0 : widthExtra);
            item.Before=column ? reverse ? item.Margin.Bottom : item.Margin.Top : reverse ? item.Margin.Right : item.Margin.Left;
            item.After=column ? reverse ? item.Margin.Top : item.Margin.Bottom : reverse ? item.Margin.Left : item.Margin.Right;
            item.CrossBefore=column ? item.Margin.Left : item.Margin.Top;item.CrossAfter=column ? item.Margin.Right : item.Margin.Bottom;
            item.CrossAuto=Auto(style.Get(column ? "width" : "height"));
            item.Width=ClampFlexCross(item,column && item.CrossAuto && item.Align=="stretch" ? Math.Max(0,width-item.Margin.Horizontal) : Math.Min(width,naturalWidth),true);
            float extra=column ? item.Padding.Vertical+item.Border.Vertical : widthExtra;
            string minName=column ? "min-height" : "min-width",maxName=column ? "max-height" : "max-width";
            float reference=column ? Math.Max(0,height) : width;
            item.Minimum=Math.Max(extra,Dimension(style.Get(minName),reference,style.FontSize,0)+(borderBox ? 0 : extra));
            item.Maximum=Math.Max(item.Minimum,Dimension(style.Get(maxName),reference,style.FontSize,Limit)+(borderBox ? 0 : extra));
            float natural;
            if(column)
            {RenderFlexItem(c,item,item.Width,null,depth+1,height);natural=item.Height;}
            else natural=naturalWidth;
            string basis=style.Get("flex-basis","auto");
            if(basis!="auto" && basis!="content" && !(column && height<0 && basis.EndsWith("%")))
                natural=Dimension(basis,reference,style.FontSize,natural)+(borderBox ? 0 : extra);
            item.Basis=Math.Max(item.Minimum,Math.Min(item.Maximum,natural));item.Size=item.Basis;return item;
        }
        private float FlexPreferredWidth(Context c,Node node,float width,int depth)
        {
            if(depth>MaxDepth) return 1;
            ComputedStyle style=c.Style(node);
            if(node.Tag=="img") return ImageAtom(c,node,new List<Node>(),width).Width;
            if(IsFormControl(node)) return FormControlWidth(c,node,style,width);
            string display=Display(c,node);
            if(display=="flex" || display=="inline-flex")
            {
                bool column=style.Get("flex-direction","row").StartsWith("column");float total=0;int count=0;
                foreach(Node child in FormattingChildren(c,node))
                {
                    if(count>=MaxFlexItems) break;
                    if(Display(c,child)=="none" || OutOfFlowPositioned(c,child) || child.IsText && String.IsNullOrWhiteSpace(child.Text)) continue;
                    ComputedStyle childStyle=c.Style(child);float preferred=FlexPreferredWidth(c,child,width,depth+1);
                    // Percentage widths inside an intrinsic-size query depend on
                    // the size currently being discovered, so treat them as auto.
                    if(!Auto(childStyle.Get("width")) && !childStyle.Get("width").EndsWith("%"))
                    {
                        preferred=Dimension(childStyle.Get("width"),width,childStyle.FontSize,preferred);
                        if(childStyle.Get("box-sizing")!="border-box") preferred+=Sides(childStyle,"padding",width,true).Horizontal+Borders(childStyle,width).Horizontal;
                    }
                    preferred+=Sides(childStyle,"margin",width,false).Horizontal;
                    total=column ? Math.Max(total,preferred) : total+preferred;count++;
                }
                if(!column && count>1) total+=Gap(style,"column-gap",width)*(count-1);
                return Math.Min(Limit,Math.Max(1,total+Sides(style,"padding",width,true).Horizontal+Borders(style,width).Horizontal));
            }
            var meter=new IntrinsicMeter();
            if(node.IsText) MeasureIntrinsic(c,node,meter,width,depth+1);
            else foreach(Node child in node.Children) MeasureIntrinsic(c,child,meter,width,depth+1);
            meter.Flush();
            return Math.Max(1,meter.Preferred+Sides(style,"padding",width,true).Horizontal+Borders(style,width).Horizontal);
        }
        private static float ClampFlexCross(FlexItem item,float value,bool width)
        {
            string min=width ? "min-width" : "min-height",max=width ? "max-width" : "max-height";
            float extra=width ? item.Padding.Horizontal+item.Border.Horizontal : item.Padding.Vertical+item.Border.Vertical;
            bool borderBox=item.Style.Get("box-sizing")=="border-box";
            float minimum=Dimension(item.Style.Get(min),value,item.Style.FontSize,0)+(borderBox ? 0 : extra);
            float maximum=Dimension(item.Style.Get(max),value,item.Style.FontSize,Limit)+(borderBox ? 0 : extra);
            return Math.Max(extra,Math.Max(minimum,Math.Min(maximum,value)));
        }
        private void RenderFlexItem(Context c,FlexItem item,float width,float? height,int depth,float containingHeight=-1)
        {
            var result=new LayoutResult();
            using(var sub=new Context(c.Page,c.Styles,c.Graphics,result,c.ClosedDetails))
            {sub.Cancellation=c.Cancellation;sub.ViewportWidth=c.ViewportWidth;Block(sub,item.Node,0,0,Math.Max(1,width),depth,Math.Max(0,width),null,height,true,containingHeight<0 ? (float?)null : containingHeight);}
            item.Group=result;
            if(result.Boxes.Count>0) {item.Width=result.Boxes[0].Bounds.Width;item.Height=result.Boxes[0].Bounds.Height;}
            else {item.Width=width;item.Height=height??0;}
        }
        private static void FlexSizes(FlexLine line,float available,float gap)
        {
            float occupied=gap*Math.Max(0,line.Items.Count-1);
            foreach(var item in line.Items) {item.Size=item.Basis;occupied+=item.Size+item.Before+item.After;}
            bool growing=occupied<available;var frozen=new HashSet<FlexItem>();
            for(int pass=0;pass<=line.Items.Count;pass++)
            {
                float used=gap*Math.Max(0,line.Items.Count-1),weight=0;
                foreach(var item in line.Items)
                {used+=item.Size+item.Before+item.After;if(!frozen.Contains(item)) weight+=growing ? item.Grow : item.Shrink*item.Basis;}
                float free=available-used;if(Math.Abs(free)<.05f || weight<=0) break;
                bool clamped=false;
                foreach(var item in line.Items) if(!frozen.Contains(item))
                {
                    float factor=growing ? item.Grow : item.Shrink*item.Basis;
                    float wanted=item.Size+free*factor/weight;
                    float actual=Math.Max(item.Minimum,Math.Min(item.Maximum,wanted));item.Size=actual;
                    if(Math.Abs(actual-wanted)>.01f) {frozen.Add(item);clamped=true;}
                }
                if(!clamped) break;
            }
        }
        private static float FlexNumber(string raw,float fallback)
        {float value;return Single.TryParse(raw,NumberStyles.Float,CultureInfo.InvariantCulture,out value) && !Single.IsNaN(value) && !Single.IsInfinity(value) ? Math.Max(0,Math.Min(10000,value)) : fallback;}
        private static float Gap(ComputedStyle style,string property,float width)
        {return Math.Max(0,Math.Min(Limit,CssValues.Length(style.Get(property,"0"),width,style.FontSize,0)));}
        private static void AlignmentSpacing(string mode,float free,int count,out float offset,out float gap)
        {
            offset=gap=0;if(free<=0 || count<=0) return;
            if(mode=="center") offset=free/2;
            else if(mode=="flex-end" || mode=="end") offset=free;
            else if(mode=="space-between" && count>1) gap=free/(count-1);
            else if(mode=="space-around") {gap=free/count;offset=gap/2;}
            else if(mode=="space-evenly") {gap=free/(count+1);offset=gap;}
        }
        private static void AppendFlexGroup(Context c,LayoutResult group,float dx,float dy)
        {
            foreach(var item in group.Items)
            {item.Bounds=new RectangleF(item.Bounds.X+dx,item.Bounds.Y+dy,item.Bounds.Width,item.Bounds.Height);c.Result.Items.Add(item);}
            foreach(var box in group.Boxes)
            {
                box.Bounds=new RectangleF(box.Bounds.X+dx,box.Bounds.Y+dy,box.Bounds.Width,box.Bounds.Height);
                box.Content=new RectangleF(box.Content.X+dx,box.Content.Y+dy,box.Content.Width,box.Content.Height);c.Result.Boxes.Add(box);
            }
            foreach(var hit in group.Links)
            {hit.Bounds=new RectangleF(hit.Bounds.X+dx,hit.Bounds.Y+dy,hit.Bounds.Width,hit.Bounds.Height);c.Result.Links.Add(hit);}
        }
    }
}
