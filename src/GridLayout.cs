using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Text.RegularExpressions;

namespace TraceBrowser
{
    // A bounded two-dimensional grid, sharing the normal block/inline painter.
    // Supports explicit tracks, integer repeat, minmax, fractions, gaps, spans,
    // auto placement, named rectangular areas and item alignment. Subgrid and auto-repeat
    // deliberately remain outside this formatting context.
    public sealed partial class LayoutEngine
    {
        private const int MaxGridTracks=64,MaxGridRows=256,MaxGridItems=512;
        private sealed class GridTrack
        {
            public float Minimum,Maximum=Limit,Fraction,Size;
            public bool Auto;
        }
        private sealed class GridItem
        {
            public Node Node;
            public ComputedStyle Style;
            public int Column=-1,Row=-1,ColumnSpan=1,RowSpan=1,Index,Order;
            public float Width,Height;
            public Edges Margin;
            public LayoutResult Group;
        }
        private sealed class GridArea
        {public int Row,Column,Rows=1,Columns=1;}
        private bool TryGridContents(Context c,Node container,float x,float y,float width,float definiteHeight,int depth,out float bottom)
        {
            bottom=y;if(depth>MaxDepth) return true;
            ComputedStyle style=c.Style(container);
            List<GridTrack> columns=GridTracks(style.Get("grid-template-columns"),width,style.FontSize);
            List<GridTrack> rows=GridTracks(style.Get("grid-template-rows"),definiteHeight,style.FontSize,MaxGridRows);
            int explicitColumns=columns.Count,explicitRows=rows.Count;
            int areaColumns,areaRows;
            Dictionary<string,GridArea> areas=GridAreas(style.Get("grid-template-areas"),out areaColumns,out areaRows);
            explicitColumns=Math.Max(explicitColumns,areaColumns);explicitRows=Math.Max(explicitRows,areaRows);
            var items=new List<GridItem>();int index=0;
            foreach(Node child in FormattingChildren(c,container))
            {
                c.Cancellation.ThrowIfCancellationRequested();
                if(items.Count>=MaxGridItems) break;
                if(Display(c,child)=="none" || OutOfFlowPositioned(c,child) || child.IsText && String.IsNullOrWhiteSpace(child.Text)) continue;
                var item=new GridItem {Node=child,Style=c.Style(child),Index=index++};
                Int32.TryParse(item.Style.Get("order","0"),out item.Order);
                GridPlacement(item.Style,"column",explicitColumns,out item.Column,out item.ColumnSpan);
                GridPlacement(item.Style,"row",explicitRows,out item.Row,out item.RowSpan);
                GridArea area;
                if(areas.TryGetValue(item.Style.Get("grid-area").Trim(),out area))
                {if(item.Column<0){item.Column=area.Column;item.ColumnSpan=area.Columns;}if(item.Row<0){item.Row=area.Row;item.RowSpan=area.Rows;}}
                item.Margin=Sides(item.Style,"margin",width,false);items.Add(item);
            }
            if(items.Count==0) return true;
            items.Sort(delegate(GridItem a,GridItem b) {int order=a.Order.CompareTo(b.Order);return order==0 ? a.Index.CompareTo(b.Index) : order;});
            int columnCount=Math.Max(1,explicitColumns),rowCount=Math.Max(1,explicitRows);
            foreach(GridItem item in items)
            {
                columnCount=Math.Min(MaxGridTracks,Math.Max(columnCount,item.Column<0 ? item.ColumnSpan : item.Column+item.ColumnSpan));
                if(item.Row>=0) rowCount=Math.Min(MaxGridRows,Math.Max(rowCount,item.Row+item.RowSpan));
            }
            bool columnFlow=style.Get("grid-auto-flow","row").IndexOf("column",StringComparison.Ordinal)>=0;
            bool dense=style.Get("grid-auto-flow").IndexOf("dense",StringComparison.Ordinal)>=0;
            var occupied=new bool[MaxGridRows,MaxGridTracks];
            // Definite placements reserve their cells before automatic items.
            foreach(GridItem item in items) if(item.Column>=0 && item.Row>=0)
                GridOccupy(occupied,item);
            int cursorRow=0,cursorColumn=0;
            foreach(GridItem item in items)
            {
                if(item.Column>=0 && item.Row>=0) continue;
                int initialRow=dense ? 0 : cursorRow,initialColumn=dense ? 0 : cursorColumn;
                bool found=false;
                for(int attempt=0;attempt<MaxGridRows*MaxGridTracks && !found;attempt++)
                {
                    int row,column;
                    if(item.Row>=0) {row=item.Row;column=attempt;}
                    else if(item.Column>=0) {row=attempt;column=item.Column;}
                    else if(columnFlow)
                    {row=(initialRow+attempt)%Math.Max(1,rowCount);column=initialColumn+(initialRow+attempt)/Math.Max(1,rowCount);}
                    else
                    {column=(initialColumn+attempt)%Math.Max(1,columnCount);row=initialRow+(initialColumn+attempt)/Math.Max(1,columnCount);}
                    if(row+item.RowSpan>MaxGridRows || column+item.ColumnSpan>MaxGridTracks) continue;
                    if(item.Column<0 && item.Row<0 && !columnFlow && column+item.ColumnSpan>columnCount) continue;
                    if(item.Column<0 && item.Row<0 && columnFlow && row+item.RowSpan>rowCount) continue;
                    if(!GridFree(occupied,row,column,item.RowSpan,item.ColumnSpan)) continue;
                    item.Row=row;item.Column=column;GridOccupy(occupied,item);found=true;
                    rowCount=Math.Max(rowCount,row+item.RowSpan);columnCount=Math.Max(columnCount,column+item.ColumnSpan);
                    if(!dense) {cursorRow=row;cursorColumn=column;if(columnFlow) cursorRow++;else cursorColumn++;}
                }
                if(!found) {item.Row=MaxGridRows-1;item.Column=0;item.RowSpan=item.ColumnSpan=1;}
            }
            GridImplicit(columns,columnCount,style.Get("grid-auto-columns","auto"),width,style.FontSize);
            GridImplicit(rows,rowCount,style.Get("grid-auto-rows","auto"),definiteHeight,style.FontSize);
            float columnGap=Gap(style,"column-gap",width),rowGap=Gap(style,"row-gap",width);
            // Intrinsic text/image widths constrain automatic and minmax(auto)
            // tracks. Fixed tracks may overflow by author choice.
            foreach(GridItem item in items)
            {
                float preferred=FlexPreferredWidth(c,item.Node,width,depth+1)+item.Margin.Horizontal;
                if(!Auto(item.Style.Get("width")))
                {
                    preferred=Dimension(item.Style.Get("width"),width,item.Style.FontSize,preferred)+item.Margin.Horizontal;
                    if(item.Style.Get("box-sizing")!="border-box") preferred+=Sides(item.Style,"padding",width,true).Horizontal+Borders(item.Style,width).Horizontal;
                }
                GridContentConstraint(columns,item.Column,item.ColumnSpan,Math.Max(0,preferred-columnGap*(item.ColumnSpan-1)));
            }
            string justifyContent=style.Get("justify-content","normal"),alignContent=style.Get("align-content","normal");
            GridAllocate(columns,Math.Max(0,width-columnGap*(columns.Count-1)),justifyContent=="normal" || justifyContent=="stretch");
            foreach(GridItem item in items)
            {
                float cellWidth=GridSum(columns,item.Column,item.ColumnSpan)+columnGap*(item.ColumnSpan-1);
                RenderGridItem(c,item,Math.Max(0,cellWidth),null,style,depth+1);
                GridContentConstraint(rows,item.Row,item.RowSpan,Math.Max(0,item.Height+item.Margin.Vertical-rowGap*(item.RowSpan-1)),definiteHeight<0);
            }
            if(definiteHeight>=0) GridAllocate(rows,Math.Max(0,definiteHeight-rowGap*(rows.Count-1)),alignContent=="normal" || alignContent=="stretch");
            else
            {
                float fractionUnit=0;foreach(GridTrack track in rows) if(track.Fraction>0) fractionUnit=Math.Max(fractionUnit,track.Size/track.Fraction);
                foreach(GridTrack track in rows) track.Size=Math.Max(track.Minimum,Math.Min(track.Maximum,track.Fraction>0 ? fractionUnit*track.Fraction : track.Size));
            }
            float usedWidth=GridSum(columns,0,columns.Count)+columnGap*(columns.Count-1);
            float usedHeight=GridSum(rows,0,rows.Count)+rowGap*(rows.Count-1);
            float horizontalOffset,horizontalExtra,verticalOffset,verticalExtra;
            AlignmentSpacing(style.Get("justify-content","start"),Math.Max(0,width-usedWidth),columns.Count,out horizontalOffset,out horizontalExtra);
            AlignmentSpacing(style.Get("align-content","start"),Math.Max(0,definiteHeight-usedHeight),rows.Count,out verticalOffset,out verticalExtra);
            foreach(GridItem item in items)
            {
                float cellWidth=GridSum(columns,item.Column,item.ColumnSpan)+(columnGap+horizontalExtra)*(item.ColumnSpan-1);
                float cellHeight=GridSum(rows,item.Row,item.RowSpan)+(rowGap+verticalExtra)*(item.RowSpan-1);
                RenderGridItem(c,item,cellWidth,cellHeight,style,depth+1);
                float dx=x+horizontalOffset+GridSum(columns,0,item.Column)+(columnGap+horizontalExtra)*item.Column+item.Margin.Left;
                float dy=y+verticalOffset+GridSum(rows,0,item.Row)+(rowGap+verticalExtra)*item.Row+item.Margin.Top;
                dx+=GridItemOffset(item.Style.Get("justify-self","auto"),style.Get("justify-items","stretch"),cellWidth-item.Margin.Horizontal-item.Width);
                dy+=GridItemOffset(item.Style.Get("align-self","auto"),style.Get("align-items","stretch"),cellHeight-item.Margin.Vertical-item.Height);
                AppendFlexGroup(c,item.Group,dx,dy);
            }
            bottom=y+Math.Max(usedHeight,Math.Max(0,definiteHeight));return true;
        }
        private void RenderGridItem(Context c,GridItem item,float cellWidth,float? cellHeight,ComputedStyle parent,int depth)
        {
            float width=Math.Max(0,cellWidth-item.Margin.Horizontal);
            string horizontal=item.Style.Get("justify-self","auto");if(horizontal=="auto") horizontal=parent.Get("justify-items","stretch");
            string vertical=item.Style.Get("align-self","auto");if(vertical=="auto") vertical=parent.Get("align-items","stretch");
            bool stretchWidth=horizontal=="stretch" && Auto(item.Style.Get("width"));
            if(stretchWidth) width=GridItemSize(item.Style,width,cellWidth,true);
            float? allocatedWidth=stretchWidth ? (float?)width : null;
            if(!stretchWidth && Auto(item.Style.Get("width"))) width=Math.Min(width,FlexPreferredWidth(c,item.Node,Math.Max(1,width),depth+1));
            float? allocatedHeight=cellHeight.HasValue && vertical=="stretch" && Auto(item.Style.Get("height")) ? (float?)Math.Max(0,cellHeight.Value-item.Margin.Vertical) : null;
            if(allocatedHeight.HasValue) allocatedHeight=GridItemSize(item.Style,allocatedHeight.Value,cellHeight.Value,false);
            var result=new LayoutResult();
            using(var sub=new Context(c.Page,c.Styles,c.Graphics,result,c.ClosedDetails))
            {
                sub.Cancellation=c.Cancellation;sub.ViewportWidth=c.ViewportWidth;
                Block(sub,item.Node,allocatedWidth.HasValue ? 0 : -item.Margin.Left,allocatedWidth.HasValue ? 0 : -item.Margin.Top,Math.Max(1,width+item.Margin.Horizontal),depth,
                    allocatedWidth,null,allocatedHeight,true,cellHeight);
            }
            item.Group=result;
            if(result.Boxes.Count>0) {item.Width=result.Boxes[0].Bounds.Width;item.Height=result.Boxes[0].Bounds.Height;}
            else {item.Width=width;item.Height=allocatedHeight??0;}
        }
        private static float GridItemOffset(string own,string inherited,float spare)
        {
            string alignment=own=="auto" ? inherited : own;spare=Math.Max(0,spare);
            if(alignment=="center") return spare/2;
            if(alignment=="end" || alignment=="self-end" || alignment=="flex-end") return spare;
            return 0;
        }
        private static float GridItemSize(ComputedStyle style,float size,float reference,bool horizontal)
        {
            float extra=horizontal ? Sides(style,"padding",reference,true).Horizontal+Borders(style,reference).Horizontal : Sides(style,"padding",reference,true).Vertical+Borders(style,reference).Vertical;
            bool borderBox=style.Get("box-sizing")=="border-box";
            string dimension=horizontal ? "width" : "height";
            float minimum=Dimension(style.Get("min-"+dimension),reference,style.FontSize,0)+(borderBox ? 0 : extra);
            float maximum=Dimension(style.Get("max-"+dimension),reference,style.FontSize,Limit)+(borderBox ? 0 : extra);
            return Math.Max(extra,Math.Max(minimum,Math.Min(maximum,size)));
        }
        private static bool GridFree(bool[,] occupied,int row,int column,int rowSpan,int columnSpan)
        {
            if(row<0 || column<0 || row+rowSpan>MaxGridRows || column+columnSpan>MaxGridTracks) return false;
            for(int r=row;r<row+rowSpan;r++) for(int col=column;col<column+columnSpan;col++) if(occupied[r,col]) return false;
            return true;
        }
        private static Dictionary<string,GridArea> GridAreas(string raw,out int columns,out int rows)
        {
            columns=rows=0;var areas=new Dictionary<string,GridArea>(StringComparer.Ordinal);
            var cells=new List<string[]>();
            foreach(Match match in Regex.Matches(raw??"","\"([^\"]*)\"|'([^']*)'"))
            {
                string[] line=(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value).Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
                if(line.Length==0 || line.Length>MaxGridTracks || cells.Count>=MaxGridRows || columns!=0 && line.Length!=columns) {columns=rows=0;return new Dictionary<string,GridArea>();}
                columns=line.Length;int row=cells.Count;cells.Add(line);
                for(int col=0;col<line.Length;col++)
                {
                    string name=line[col];if(name.Trim('.').Length==0) continue;
                    GridArea area;if(!areas.TryGetValue(name,out area)) areas.Add(name,new GridArea {Row=row,Column=col});
                    else {area.Columns=Math.Max(area.Columns,col-area.Column+1);area.Rows=Math.Max(area.Rows,row-area.Row+1);}
                }
            }
            rows=cells.Count;
            foreach(var pair in areas)
            {GridArea a=pair.Value;for(int row=a.Row;row<a.Row+a.Rows;row++)for(int col=a.Column;col<a.Column+a.Columns;col++)if(cells[row][col]!=pair.Key){columns=rows=0;return new Dictionary<string,GridArea>();}}
            return areas;
        }
        private static void GridOccupy(bool[,] occupied,GridItem item)
        {for(int row=item.Row;row<Math.Min(MaxGridRows,item.Row+item.RowSpan);row++) for(int col=item.Column;col<Math.Min(MaxGridTracks,item.Column+item.ColumnSpan);col++) occupied[row,col]=true;}
        private static void GridPlacement(ComputedStyle style,string axis,int explicitCount,out int start,out int span)
        {
            string a=style.Get("grid-"+axis+"-start","auto"),b=style.Get("grid-"+axis+"-end","auto");
            string shorthand=style.Get("grid-"+axis);
            if(shorthand!="" && a=="auto" && b=="auto") {string[] pieces=shorthand.Split('/');a=pieces[0].Trim();if(pieces.Length>1)b=pieces[1].Trim();}
            int av,bv;bool aSpan=GridSpan(a,out av),bSpan=GridSpan(b,out bv);
            int ai=GridLine(a,explicitCount),bi=GridLine(b,explicitCount);
            int limit=axis=="row" ? MaxGridRows : MaxGridTracks;
            span=Math.Min(limit,aSpan ? av : bSpan ? bv : ai>=0 && bi>=0 ? Math.Max(1,bi-ai) : 1);
            start=ai>=0 ? ai : bi>=0 ? Math.Max(0,bi-span) : -1;
            if(start>=limit) start=limit-1;
            if(start>=0) span=Math.Min(span,limit-start);
        }
        private static bool GridSpan(string raw,out int span)
        {span=1;string[] parts=raw.Trim().Split((char[])null,StringSplitOptions.RemoveEmptyEntries);return parts.Length==2 && parts[0]=="span" && Int32.TryParse(parts[1],out span) && span>0;}
        private static int GridLine(string raw,int count)
        {int n;if(!Int32.TryParse(raw.Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out n) || n==0) return -1;return n>0 ? n-1 : Math.Max(0,count+1+n);}
        private static List<GridTrack> GridTracks(string raw,float reference,float em,int limit=MaxGridTracks)
        {
            var tracks=new List<GridTrack>();GridTrackTokens(raw,reference,em,tracks,0,limit);return tracks;
        }
        private static void GridTrackTokens(string raw,float reference,float em,List<GridTrack> result,int depth,int limit)
        {
            if(depth>8 || String.IsNullOrWhiteSpace(raw) || raw.Trim()=="none") return;
            foreach(string token in GridTokens(raw))
            {
                if(result.Count>=limit) return;
                if(token.StartsWith("[")) continue;
                if(token.StartsWith("repeat(",StringComparison.OrdinalIgnoreCase) && token.EndsWith(")"))
                {
                    string body=token.Substring(7,token.Length-8);int comma=GridComma(body),count;
                    if(comma>0 && Int32.TryParse(body.Substring(0,comma).Trim(),out count) && count>0)
                        for(int repeat=0;repeat<Math.Min(limit,count);repeat++) GridTrackTokens(body.Substring(comma+1),reference,em,result,depth+1,limit);
                }
                else result.Add(GridTrackValue(token,reference,em));
            }
        }
        private static GridTrack GridTrackValue(string raw,float reference,float em)
        {
            var track=new GridTrack();raw=raw.Trim().ToLowerInvariant();
            if(reference<0 && raw.IndexOf('%')>=0) {track.Auto=true;return track;}
            if(raw.StartsWith("minmax(") && raw.EndsWith(")"))
            {
                string body=raw.Substring(7,raw.Length-8);int comma=GridComma(body);
                if(comma>=0)
                {
                    string min=body.Substring(0,comma).Trim(),max=body.Substring(comma+1).Trim();
                    track.Minimum=Dimension(min,reference,em,0);track.Size=track.Minimum;
                    float fraction;
                    if(GridFraction(max,out fraction)) track.Fraction=fraction;
                    else if(Auto(max) || max=="max-content" || max=="min-content") track.Auto=true;
                    else {track.Maximum=Math.Max(track.Minimum,Dimension(max,reference,em,Limit));track.Auto=true;}
                    return track;
                }
            }
            float fr;if(GridFraction(raw,out fr)) track.Fraction=fr;
            else if(Auto(raw) || raw=="min-content" || raw=="max-content") track.Auto=true;
            else {track.Size=track.Minimum=Dimension(raw,reference,em,0);track.Maximum=track.Size;}
            return track;
        }
        private static bool GridFraction(string raw,out float value)
        {value=0;return raw.EndsWith("fr") && Single.TryParse(raw.Substring(0,raw.Length-2),NumberStyles.Float,CultureInfo.InvariantCulture,out value) && value>=0 && !Single.IsNaN(value) && !Single.IsInfinity(value);}
        private static List<string> GridTokens(string raw)
        {
            var list=new List<string>();int level=0,start=-1;
            for(int i=0;i<=raw.Length;i++)
            {
                char ch=i==raw.Length ? ' ' : raw[i];
                if(ch=='(' || ch=='[') level++;else if(ch==')' || ch==']') level--;
                if(Char.IsWhiteSpace(ch) && level==0) {if(start>=0){list.Add(raw.Substring(start,i-start));start=-1;}}
                else if(start<0) start=i;
            }
            return list;
        }
        private static int GridComma(string raw)
        {int level=0;for(int i=0;i<raw.Length;i++){if(raw[i]=='(')level++;else if(raw[i]==')')level--;else if(raw[i]==',' && level==0)return i;}return -1;}
        private static void GridImplicit(List<GridTrack> tracks,int count,string raw,float reference,float em)
        {
            List<GridTrack> pattern=GridTracks(raw,reference,em);if(pattern.Count==0) pattern.Add(new GridTrack {Auto=true});
            int initial=tracks.Count;
            while(tracks.Count<count)
            {GridTrack source=pattern[(tracks.Count-initial)%pattern.Count];tracks.Add(new GridTrack {Minimum=source.Minimum,Maximum=source.Maximum,Fraction=source.Fraction,Auto=source.Auto,Size=source.Size});}
        }
        private static void GridContentConstraint(List<GridTrack> tracks,int start,int span,float desired,bool fractions=false)
        {
            float current=GridSum(tracks,start,span),weight=0;
            bool fractionTracks=false;
            if(fractions)for(int i=start;i<Math.Min(tracks.Count,start+span);i++)if(tracks[i].Fraction>0)fractionTracks=true;
            for(int i=start;i<Math.Min(tracks.Count,start+span);i++) if(fractionTracks ? tracks[i].Fraction>0 : tracks[i].Auto) weight++;
            if(desired<=current || weight==0) return;
            float extra=(desired-current)/weight;
            for(int i=start;i<Math.Min(tracks.Count,start+span);i++) if(fractionTracks ? tracks[i].Fraction>0 : tracks[i].Auto) tracks[i].Size=Math.Min(tracks[i].Maximum,tracks[i].Size+extra);
        }
        private static void GridAllocate(List<GridTrack> tracks,float available,bool stretchAuto)
        {
            var frozen=new HashSet<GridTrack>();
            for(int pass=0;pass<=tracks.Count;pass++)
            {
                float fixedSize=0,fraction=0;
                foreach(GridTrack track in tracks) {if(track.Fraction>0 && !frozen.Contains(track)) fraction+=track.Fraction;else fixedSize+=track.Size;}
                if(fraction<=0) break;
                float unit=Math.Max(0,available-fixedSize)/fraction;bool changed=false;
                foreach(GridTrack track in tracks) if(track.Fraction>0 && !frozen.Contains(track))
                {
                    float desired=unit*track.Fraction;track.Size=Math.Max(track.Minimum,Math.Min(track.Maximum,desired));
                    if(Math.Abs(track.Size-desired)>.01f) {frozen.Add(track);changed=true;}
                }
                if(!changed) break;
            }
            float used=GridSum(tracks,0,tracks.Count),free=available-used;int autos=0;
            foreach(GridTrack track in tracks) if(track.Auto) autos++;
            if(autos>0 && free>0 && stretchAuto)
            {foreach(GridTrack track in tracks) if(track.Auto) track.Size=Math.Min(track.Maximum,track.Size+free/autos);}
            // Automatic columns may shrink toward their minimum to retain a
            // bounded viewport. Fixed tracks preserve authored overflow.
            else if(autos>0 && free<0)
            {
                float reducible=0;foreach(GridTrack track in tracks) if(track.Auto) reducible+=Math.Max(0,track.Size-track.Minimum);
                if(reducible>0) foreach(GridTrack track in tracks) if(track.Auto) track.Size-=Math.Min(1,-free/reducible)*Math.Max(0,track.Size-track.Minimum);
            }
        }
        private static float GridSum(List<GridTrack> tracks,int start,int count)
        {float sum=0;for(int i=Math.Max(0,start);i<Math.Min(tracks.Count,start+count);i++) sum+=tracks[i].Size;return sum;}
    }
}
