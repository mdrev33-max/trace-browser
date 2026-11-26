using System;
using System.Collections.Generic;
using System.Drawing;

namespace TraceBrowser
{
    // A bounded automatic table grid, built with our own cell/block layout.
    // Rowspan and full collapsed-border conflict resolution are unsupported.
    public sealed partial class LayoutEngine
    {
        private const int MaxTableColumns=32;
        private const int MaxTableRows=1000;

        private sealed class TableCellOutput
        {
            public LayoutBox Box;
            public Decoration Decoration;
            public Edges Padding,Border;
            public HitRegion RootHit;
            public int ItemStart,ItemEnd,BoxStart,BoxEnd,LinkStart,LinkEnd;
        }
        private sealed class TableCell
        {
            public Node Node;
            public int Column,Span;
            public float Minimum,Preferred,HardMinimum;
            public TableCellOutput Output;
        }
        private sealed class TableRow
        {
            public Node Node,Group;
            public readonly List<TableCell> Cells=new List<TableCell>();
        }
        private sealed class TableGroup
        {
            public LayoutBox Box;
            public Decoration Decoration;
            public Edges Border;
        }
        private sealed class ColumnHint
        {
            public string Width;
            public ComputedStyle Style;
        }

        private bool TryTableContents(Context c,Node table,float x,float y,float width,int depth,out float bottom)
        {
            bottom=y;if(depth>MaxDepth) return false;
            var rows=new List<TableRow>();var captions=new List<Node>();var hints=new List<ColumnHint>();
            int columns=0;
            CollectTableRows(c,table,null,rows,captions,ref columns,0);
            if(rows.Count==0) return false; // Malformed/non-table content keeps the ordinary flow fallback.
            CollectColumnHints(c,table,hints);
            columns=Math.Max(columns,hints.Count);if(columns==0) columns=1;
            columns=Math.Min(MaxTableColumns,columns);
            ComputedStyle ts=c.Style(table);float horizontal,vertical;
            TableSpacing(ts,width,out horizontal,out vertical);
            float budget=Math.Max(1,width-horizontal*(columns+1));
            var minimum=new float[columns];var preferred=new float[columns];var floors=new float[columns];
            foreach(TableRow row in rows) foreach(TableCell cell in row.Cells)
            {
                MeasureTableCell(c,cell,budget,depth);
                if(cell.Span==1 && cell.Column<columns)
                {
                    minimum[cell.Column]=Math.Max(minimum[cell.Column],cell.Minimum);
                    preferred[cell.Column]=Math.Max(preferred[cell.Column],cell.Preferred);
                    floors[cell.Column]=Math.Max(floors[cell.Column],cell.HardMinimum);
                }
            }
            for(int i=0;i<hints.Count && i<columns;i++)
            {
                if(Auto(hints[i].Width)) continue;
                float wanted=Dimension(hints[i].Width,budget,hints[i].Style.FontSize,0);
                minimum[i]=Math.Max(minimum[i],wanted);preferred[i]=Math.Max(preferred[i],wanted);
            }
            // Spanning cells constrain combined tracks rather than adding columns.
            // Deficits favor the tracks that already contain wider prose.
            foreach(TableRow row in rows) foreach(TableCell cell in row.Cells) if(cell.Span>1)
            {
                SpreadConstraint(minimum,preferred,cell.Column,cell.Span,cell.Minimum-horizontal*(cell.Span-1),false);
                SpreadConstraint(preferred,minimum,cell.Column,cell.Span,cell.Preferred-horizontal*(cell.Span-1),true);
                SpreadConstraint(floors,floors,cell.Column,cell.Span,cell.HardMinimum-horizontal*(cell.Span-1),false);
            }
            float[] widths=AllocateColumns(minimum,preferred,floors,budget);
            float gridWidth=Sum(widths,0,widths.Length)+horizontal*Math.Max(0,columns-1);
            float cursor=y;
            foreach(Node caption in captions) if(CaptionSide(c,caption,ts)!="bottom") cursor=Block(c,caption,x,cursor,width,depth+1);
            cursor+=vertical;
            var groups=new Dictionary<Node,TableGroup>();
            foreach(TableRow row in rows)
            {
                if(cursor>=Limit) break;
                TableGroup group=null;
                if(row.Group!=null && !groups.TryGetValue(row.Group,out group))
                {
                    ComputedStyle gs=c.Style(row.Group);Edges gb=Borders(gs,width);
                    group=new TableGroup {Box=new LayoutBox {Node=row.Group,Display=Display(c,row.Group)},Border=gb,
                        Decoration=ReserveDecorations(c,row.Group,gs,gb)};
                    c.Result.Boxes.Add(group.Box);groups.Add(row.Group,group);
                }
                ComputedStyle rs=c.Style(row.Node);Edges rb=Borders(rs,width);
                var rowBox=new LayoutBox {Node=row.Node,Display="table-row"};c.Result.Boxes.Add(rowBox);
                Decoration rd=ReserveDecorations(c,row.Node,rs,rb);
                float rowHeight=HeightValue(rs.Get("height"),rs.FontSize,0);
                rowHeight=Math.Max(rowHeight,HeightValue(rs.Get("min-height"),rs.FontSize,0));
                foreach(TableCell cell in row.Cells)
                {
                    if(cell.Column>=columns) continue;
                    int span=Math.Min(cell.Span,columns-cell.Column);
                    float cellX=x+horizontal+Sum(widths,0,cell.Column)+horizontal*cell.Column;
                    float cellWidth=Sum(widths,cell.Column,span)+horizontal*Math.Max(0,span-1);
                    cell.Output=new TableCellOutput();
                    float cellBottom=Block(c,cell.Node,cellX,cursor,Math.Max(1,cellWidth),depth+1,Math.Max(1,cellWidth),cell.Output);
                    rowHeight=Math.Max(rowHeight,cellBottom-cursor);
                }
                rowHeight=Math.Min(Limit-cursor,Math.Max(0,rowHeight));
                foreach(TableCell cell in row.Cells) if(cell.Output!=null) StretchTableCell(c,cell,rowHeight);
                rowBox.Bounds=new RectangleF(x+horizontal,cursor,gridWidth,rowHeight);rowBox.Content=rowBox.Bounds;
                SetDecorations(rd,rowBox.Bounds,rb);c.Extent(rowBox.Bounds);
                if(group!=null)
                {
                    if(group.Box.Bounds.Width==0) group.Box.Bounds=rowBox.Bounds;
                    else group.Box.Bounds=RectangleF.Union(group.Box.Bounds,rowBox.Bounds);
                    group.Box.Content=group.Box.Bounds;SetDecorations(group.Decoration,group.Box.Bounds,group.Border);c.Extent(group.Box.Bounds);
                }
                cursor=Math.Min(Limit,cursor+rowHeight+vertical);
            }
            foreach(Node caption in captions) if(CaptionSide(c,caption,ts)=="bottom") cursor=Block(c,caption,x,cursor,width,depth+1);
            bottom=cursor;return true;
        }

        private static string CaptionSide(Context c,Node caption,ComputedStyle tableStyle)
        { return c.Style(caption).Get("caption-side",tableStyle.Get("caption-side","top")); }
        private static void TableSpacing(ComputedStyle style,float reference,out float horizontal,out float vertical)
        {
            horizontal=vertical=0;
            if(style.Get("border-collapse")=="collapse") return; // Borders remain separate; this is only a spacing approximation.
            string[] tokens=style.Get("border-spacing","2px").Split(new[] {' ','\t','\r','\n'},StringSplitOptions.RemoveEmptyEntries);
            if(tokens.Length==0) return;
            horizontal=Math.Max(0,Math.Min(100,CssValues.Length(tokens[0],reference,style.FontSize,2)));
            vertical=tokens.Length>1 ? Math.Max(0,Math.Min(100,CssValues.Length(tokens[1],reference,style.FontSize,horizontal))) : horizontal;
        }
        private static bool IsRowGroup(string display)
        { return display=="table-row-group" || display=="table-header-group" || display=="table-footer-group"; }
        private static int Span(Node node,string attr)
        { int value;return Int32.TryParse(node.Attr(attr),out value) ? Math.Max(1,Math.Min(MaxTableColumns,value)) : 1; }
        private static void CollectTableRows(Context c,Node owner,Node group,List<TableRow> rows,List<Node> captions,ref int columns,int depth)
        {
            if(depth>32 || rows.Count>=MaxTableRows) return;
            foreach(Node child in owner.Children)
            {
                if(rows.Count>=MaxTableRows) break;
                if(child.IsText) continue;
                string display=Display(c,child);if(display=="none") continue;
                if(display=="table-row")
                {
                    var row=new TableRow {Node=child,Group=group};int column=0;
                    foreach(Node cell in child.Children)
                    {
                        if(cell.IsText || Display(c,cell)!="table-cell" || column>=MaxTableColumns) continue;
                        int span=Math.Min(Span(cell,"colspan"),MaxTableColumns-column);
                        row.Cells.Add(new TableCell {Node=cell,Column=column,Span=span});column+=span;
                    }
                    columns=Math.Max(columns,column);rows.Add(row);
                }
                else if(IsRowGroup(display)) CollectTableRows(c,child,child,rows,captions,ref columns,depth+1);
                else if(group==null && (display=="table-caption" || child.Tag=="caption")) captions.Add(child);
                // A nested table's rows belong exclusively to that nested table.
            }
        }
        private static void CollectColumnHints(Context c,Node table,List<ColumnHint> hints)
        {
            foreach(Node child in table.Children)
            {
                if(child.IsText || Display(c,child)=="none" || hints.Count>=MaxTableColumns) continue;
                if(child.Tag=="col") AddColumnHint(c,child,null,hints);
                else if(child.Tag=="colgroup")
                {
                    int start=hints.Count;
                    foreach(Node col in child.Children) if(col.Tag=="col" && Display(c,col)!="none") AddColumnHint(c,col,c.Style(child),hints);
                    if(hints.Count==start) AddColumnHint(c,child,null,hints);
                }
            }
        }
        private static void AddColumnHint(Context c,Node node,ComputedStyle inherited,List<ColumnHint> hints)
        {
            ComputedStyle style=c.Style(node);string width=style.Get("width");
            if(Auto(width) && inherited!=null) width=inherited.Get("width");
            int span=Span(node,"span");
            for(int i=0;i<span && hints.Count<MaxTableColumns;i++) hints.Add(new ColumnHint {Width=width,Style=style});
        }

        private sealed class IntrinsicMeter
        {
            public float Minimum,Preferred,Line,Word,PendingSpace;
            public void WordBreak(float space)
            { Minimum=Math.Max(Minimum,Word);Word=0;if(Line>0) PendingSpace=space; }
            public void Token(float width)
            {
                if(PendingSpace>0 && Line>0) Line+=PendingSpace;
                PendingSpace=0;Line=Math.Min(Limit,Line+width);Word=Math.Min(Limit,Word+width);
                Minimum=Math.Max(Minimum,Word);
            }
            public void Object(float width)
            { WordBreak(0);Token(width);WordBreak(0); }
            public void Flush()
            { Minimum=Math.Max(Minimum,Word);Preferred=Math.Max(Preferred,Line);Line=Word=PendingSpace=0; }
        }
        private void MeasureTableCell(Context c,TableCell cell,float reference,int depth)
        {
            ComputedStyle style=c.Style(cell.Node);var meter=new IntrinsicMeter();
            foreach(Node child in cell.Node.Children) MeasureIntrinsic(c,child,meter,reference,depth+1);
            meter.Flush();Edges pad=Sides(style,"padding",reference,true),border=Borders(style,reference);
            float extra=pad.Horizontal+border.Horizontal;
            float minimum=Math.Max(1,meter.Minimum+extra),preferred=Math.Max(minimum,meter.Preferred+extra);
            bool boxSizing=style.Get("box-sizing")=="border-box";
            if(!Auto(style.Get("width")))
            {
                float wanted=Dimension(style.Get("width"),reference,style.FontSize,0)+(boxSizing ? 0 : extra);
                minimum=Math.Max(minimum,wanted);preferred=Math.Max(preferred,wanted);
            }
            float minWidth=Dimension(style.Get("min-width"),reference,style.FontSize,0)+(boxSizing ? 0 : extra);
            float maxWidth=Dimension(style.Get("max-width"),reference,style.FontSize,Limit)+(boxSizing ? 0 : extra);
            minimum=Math.Max(minWidth,Math.Min(maxWidth,minimum));preferred=Math.Max(minimum,Math.Min(maxWidth,preferred));
            cell.Minimum=minimum;cell.Preferred=preferred;cell.HardMinimum=extra+1;
        }
        private void MeasureIntrinsic(Context c,Node node,IntrinsicMeter meter,float reference,int depth)
        {
            if(depth>MaxDepth || Display(c,node)=="none" || OutOfFlowPositioned(c,node)) return;
            ComputedStyle style=c.Style(node);
            if(Display(c,node)=="contents") {foreach(Node child in node.Children)MeasureIntrinsic(c,child,meter,reference,depth+1);return;}
            if(node.IsText)
            {
                string text=node.Text??"",white=style.Get("white-space","normal");
                if(white=="pre" || white=="pre-wrap" || white=="break-spaces")
                {
                    string[] lines=text.Replace("\r\n","\n").Replace('\r','\n').Replace("\t","    ").Split('\n');
                    for(int i=0;i<lines.Length;i++) {meter.Token(c.Measure(lines[i],style));if(i<lines.Length-1) meter.Flush();}
                    return;
                }
                int cursor=0;
                while(cursor<text.Length)
                {
                    if(white=="pre-line" && text[cursor]=='\n') {meter.Flush();cursor++;continue;}
                    bool ws=CssWhitespace(text[cursor]);int start=cursor++;
                    while(cursor<text.Length && CssWhitespace(text[cursor])==ws && !(white=="pre-line" && text[cursor]=='\n')) cursor++;
                    if(ws) meter.WordBreak(c.Measure(" ",style));else meter.Token(c.Measure(text.Substring(start,cursor-start),style));
                }
                if(white=="nowrap") meter.Minimum=Math.Max(meter.Minimum,meter.Line);
                return;
            }
            if(node.Tag=="br") {meter.Flush();return;}
            if(node.Tag=="img") {meter.Object(ImageAtom(c,node,new List<Node>(),reference).Width);return;}
            if(IsFormControl(node)) {meter.Object(FormControlWidth(c,node,style,reference));return;}
            if(Display(c,node)=="flex" || Display(c,node)=="inline-flex")
            {
                bool standalone=Display(c,node)=="flex";if(standalone) meter.Flush();
                meter.Object(FlexPreferredWidth(c,node,reference,depth+1));if(standalone) meter.Flush();return;
            }
            bool block=IsBlock(Display(c,node));
            if(block) meter.Flush();
            Edges p=Sides(style,"padding",reference,true),b=Borders(style,reference);
            if(p.Left+b.Left>0) meter.Token(p.Left+b.Left);
            foreach(Node child in node.Children) MeasureIntrinsic(c,child,meter,reference,depth+1);
            if(p.Right+b.Right>0) meter.Token(p.Right+b.Right);
            if(!Auto(style.Get("width")))
            {
                float wanted=Dimension(style.Get("width"),reference,style.FontSize,0);
                if(style.Get("box-sizing")!="border-box") wanted+=p.Horizontal+b.Horizontal;
                meter.Minimum=Math.Max(meter.Minimum,wanted);meter.Preferred=Math.Max(meter.Preferred,wanted);
            }
            if(block) meter.Flush();
        }
        private static float Sum(float[] values,int start,int count)
        { float value=0;for(int i=start;i<values.Length && i<start+count;i++) value+=values[i];return value; }
        private static void SpreadConstraint(float[] target,float[] other,int column,int span,float required,bool preferredConstraint)
        {
            span=Math.Min(span,target.Length-column);if(span<=0) return;
            float deficit=required-Sum(target,column,span);if(deficit<=0) return;
            var weights=new float[span];float total=0;
            for(int i=0;i<span;i++)
            {
                int index=column+i;
                weights[i]=Math.Max(1,preferredConstraint ? target[index]-other[index] : other[index]);total+=weights[i];
            }
            for(int i=0;i<span;i++) target[column+i]=Math.Min(Limit,target[column+i]+deficit*weights[i]/total);
        }
        private static float[] AllocateColumns(float[] minimum,float[] preferred,float[] floors,float budget)
        {
            int count=minimum.Length;var result=new float[count];float minSum=0,prefSum=0;
            for(int i=0;i<count;i++)
            {
                floors[i]=Math.Max(1,floors[i]);minimum[i]=Math.Max(floors[i],minimum[i]);
                preferred[i]=Math.Max(minimum[i],preferred[i]);minSum+=minimum[i];prefSum+=preferred[i];
            }
            // Padding and borders cannot wrap. Permit horizontal overflow rather
            // than overlapping adjacent cells when those alone exceed the viewport.
            float hardSum=Sum(floors,0,count);budget=Math.Max(hardSum,budget);
            if(budget<minSum)
            {
                float fixedSum=0,flexSum=0;
                for(int i=0;i<count;i++) if(preferred[i]-minimum[i]<1) fixedSum+=minimum[i];else flexSum+=minimum[i];
                if(fixedSum<budget && flexSum>0)
                    for(int i=0;i<count;i++) result[i]=preferred[i]-minimum[i]<1 ? minimum[i] : minimum[i]*(budget-fixedSum)/flexSum;
                else for(int i=0;i<count;i++) result[i]=minimum[i]*budget/minSum;
                // Enforce hard floors by redistributing surplus from wider tracks.
                float deficit=0,surplus=0;
                for(int i=0;i<count;i++) if(result[i]<floors[i]) deficit+=floors[i]-result[i];else surplus+=result[i]-floors[i];
                for(int i=0;i<count;i++) result[i]=result[i]<floors[i] ? floors[i] : result[i]-(surplus>0 ? deficit*(result[i]-floors[i])/surplus : 0);
            }
            else if(budget<prefSum)
            {
                float flexibility=prefSum-minSum,ratio=flexibility<=0 ? 0 : (budget-minSum)/flexibility;
                for(int i=0;i<count;i++) result[i]=minimum[i]+(preferred[i]-minimum[i])*ratio;
            }
            else
            {
                float extra=budget-prefSum,flexibility=prefSum-minSum;
                for(int i=0;i<count;i++) result[i]=preferred[i]+extra*(flexibility>0 ? (preferred[i]-minimum[i])/flexibility : 1f/count);
            }
            return result;
        }

        private static void StretchTableCell(Context c,TableCell cell,float rowHeight)
        {
            TableCellOutput output=cell.Output;LayoutBox box=output.Box;if(box==null) return;
            float extra=Math.Max(0,rowHeight-box.Bounds.Height),offset=0;
            string align=c.Style(cell.Node).Get("vertical-align","top");
            if(align=="middle") offset=extra/2;else if(align=="bottom") offset=extra;
            if(offset>0)
            {
                for(int i=output.ItemStart;i<output.ItemEnd;i++)
                { DisplayItem item=c.Result.Items[i];item.Bounds=new RectangleF(item.Bounds.X,item.Bounds.Y+offset,item.Bounds.Width,item.Bounds.Height);c.Extent(item.Bounds); }
                for(int i=output.BoxStart;i<output.BoxEnd;i++)
                {
                    LayoutBox child=c.Result.Boxes[i];child.Bounds=new RectangleF(child.Bounds.X,child.Bounds.Y+offset,child.Bounds.Width,child.Bounds.Height);
                    child.Content=new RectangleF(child.Content.X,child.Content.Y+offset,child.Content.Width,child.Content.Height);c.Extent(child.Bounds);
                }
                for(int i=output.LinkStart;i<output.LinkEnd;i++)
                {
                    HitRegion hit=c.Result.Links[i];if(hit==output.RootHit) continue;
                    hit.Bounds=new RectangleF(hit.Bounds.X,hit.Bounds.Y+offset,hit.Bounds.Width,hit.Bounds.Height);
                }
            }
            box.Bounds=new RectangleF(box.Bounds.X,box.Bounds.Y,box.Bounds.Width,rowHeight);
            box.Content=new RectangleF(box.Content.X,box.Content.Y,box.Content.Width,Math.Max(0,rowHeight-output.Padding.Vertical-output.Border.Vertical));
            if(output.RootHit!=null) output.RootHit.Bounds=box.Bounds;
            SetDecorations(output.Decoration,box.Bounds,output.Border);c.Extent(box.Bounds);
        }
    }
}
