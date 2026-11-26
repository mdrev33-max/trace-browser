using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace TraceBrowser
{
    public sealed partial class PageViewport
    {
        private sealed class RenderedTextRun { public DisplayItem Item; public int Start, Length; }
        private readonly List<RenderedTextRun> renderedTextRuns=new List<RenderedTextRun>();
        private string renderedText="", findQuery="";
        private readonly List<int> findOffsets=new List<int>();
        private int selectionAnchor=-1,selectionEnd=-1,currentFind=-1;
        private bool selectingText;
        private LayoutResult textLayout;
        public int FindMatchCount { get { return findOffsets.Count; } }
        public int CurrentFindMatch { get { return currentFind+1; } }
        public bool HasSelection { get { return selectionAnchor>=0 && selectionEnd>=0 && selectionAnchor!=selectionEnd; } }
        public string SelectedText
        {
            get {EnsureRenderedText();if(!HasSelection)return "";int start=Math.Min(selectionAnchor,selectionEnd),end=Math.Max(selectionAnchor,selectionEnd);return renderedText.Substring(start,Math.Min(renderedText.Length,end)-start);}
        }
        private void ResetTextInteraction()
        {ClearTextSelection();findQuery="";findOffsets.Clear();currentFind=-1;textLayout=null;renderedTextRuns.Clear();renderedText="";}
        private void ClearTextSelection()
        {selectionAnchor=selectionEnd=-1;selectingText=false;Capture=false;Invalidate();}
        private void EnsureRenderedText() {if(textLayout!=Layout)RebuildRenderedText();}
        private void RebuildRenderedText()
        {
            renderedTextRuns.Clear();var text=new StringBuilder();DisplayItem previous=null;
            if(Layout!=null)foreach(DisplayItem item in Layout.Items)
            {
                if(item.Kind!="text" || String.IsNullOrEmpty(item.Text) || item.Bounds.Width<=0 || item.Bounds.Height<=0 || item.Clip.HasValue && !item.Clip.Value.IntersectsWith(item.Bounds))continue;
                if(previous!=null && text.Length>0 && !Char.IsWhiteSpace(text[text.Length-1]) && !Char.IsWhiteSpace(item.Text[0]))
                {
                    bool differentLine=Math.Abs(item.Bounds.Top-previous.Bounds.Top)>Math.Min(item.Bounds.Height,previous.Bounds.Height)*.5f;
                    if(differentLine)text.Append('\n');else if(item.Bounds.Left-previous.Bounds.Right>1)text.Append(' ');
                }
                renderedTextRuns.Add(new RenderedTextRun{Item=item,Start=text.Length,Length=item.Text.Length});text.Append(item.Text);previous=item;
            }
            string next=text.ToString();if(next!=renderedText)selectionAnchor=selectionEnd=-1;
            renderedText=next;textLayout=Layout;RebuildFindOffsets();
        }
        private void RebuildFindOffsets()
        {
            findOffsets.Clear();if(findQuery.Length==0){currentFind=-1;return;}
            int position=0;
            // Bounded highlighting avoids turning a one-character query on a
            // multi-megabyte document into an unbounded paint-time allocation.
            while(position<renderedText.Length && findOffsets.Count<5000)
            {int found=renderedText.IndexOf(findQuery,position,StringComparison.OrdinalIgnoreCase);if(found<0)break;findOffsets.Add(found);position=found+Math.Max(1,findQuery.Length);}
            currentFind=findOffsets.Count==0?-1:Math.Max(0,Math.Min(currentFind,findOffsets.Count-1));
        }
        public int FindText(string query,bool backwards)
        {
            EnsureRenderedText();query=query??"";
            if(query!=findQuery){findQuery=query;currentFind=-1;RebuildFindOffsets();currentFind=backwards?findOffsets.Count-1:findOffsets.Count==0?-1:0;}
            else if(findOffsets.Count>0)currentFind=(currentFind+(backwards?findOffsets.Count-1:1))%findOffsets.Count;
            if(currentFind>=0)
            {
                int offset=findOffsets[currentFind];
                foreach(RenderedTextRun run in renderedTextRuns)if(offset>=run.Start && offset<run.Start+run.Length)
                {SetScroll(Math.Max(0,run.Item.Bounds.Top-ViewHeight*.35f));if(run.Item.Bounds.Left<horizontalScroll || run.Item.Bounds.Right>horizontalScroll+ViewWidth)SetHorizontalScroll(Math.Max(0,run.Item.Bounds.Left-20));break;}
            }
            Invalidate();return findOffsets.Count;
        }
        public int FindText(string query) {return FindText(query,false);}
        public int RefreshFindText(string query)
        {EnsureRenderedText();query=query??"";if(query!=findQuery){findQuery=query;currentFind=-1;RebuildFindOffsets();}Invalidate();return findOffsets.Count;}
        public void SelectAllPageText()
        {EnsureRenderedText();selectionAnchor=0;selectionEnd=renderedText.Length;Invalidate();}
        public bool CopySelection()
        {
            string value=SelectedText;if(value.Length==0)return false;
            try {Clipboard.SetText(value);return true;}catch(System.Runtime.InteropServices.ExternalException){FormNotice("Clipboard is busy; try copying again.");return false;}
        }
        private void BeginTextSelection(PointF point)
        {EnsureRenderedText();selectionAnchor=selectionEnd=TextOffsetAt(point);selectingText=selectionAnchor>=0;Capture=selectingText;Invalidate();}
        private bool UpdateTextSelection(PointF point)
        {
            if(!selectingText)return false;
            if(point.Y<scroll)SetScroll(scroll-20);else if(point.Y>scroll+ViewHeight)SetScroll(scroll+20);
            selectionEnd=TextOffsetAt(point);Cursor=Cursors.IBeam;Invalidate();return true;
        }
        private void EndTextSelection() {if(!selectingText)return;selectingText=false;Capture=false;Invalidate();}
        private int TextOffsetAt(PointF point)
        {
            RenderedTextRun nearest=null;float best=Single.MaxValue;
            foreach(RenderedTextRun run in renderedTextRuns)
            {
                RectangleF bounds=run.Item.Bounds;
                float y=point.Y<bounds.Top?bounds.Top-point.Y:point.Y>bounds.Bottom?point.Y-bounds.Bottom:0;
                float x=point.X<bounds.Left?bounds.Left-point.X:point.X>bounds.Right?point.X-bounds.Right:0;
                float distance=y*1000+x;if(distance<best){nearest=run;best=distance;}
                if(distance==0)break;
            }
            if(nearest==null)return -1;
            if(point.X<=nearest.Item.Bounds.Left)return nearest.Start;if(point.X>=nearest.Item.Bounds.Right)return nearest.Start+nearest.Length;
            using(var bitmap=new Bitmap(1,1))using(var graphics=Graphics.FromImage(bitmap))
            {
                int low=0,high=nearest.Length;float desired=point.X-nearest.Item.Bounds.Left;
                while(low<high){int middle=(low+high)/2;if(PrefixWidth(graphics,nearest.Item,middle)<desired)low=middle+1;else high=middle;}
                if(low>0){float left=PrefixWidth(graphics,nearest.Item,low-1),right=PrefixWidth(graphics,nearest.Item,low);if(desired-left<right-desired)low--;}
                return nearest.Start+low;
            }
        }
        private static float PrefixWidth(Graphics graphics,DisplayItem item,int length)
        {
            if(length<=0)return 0;if(length>=item.Text.Length)return item.Bounds.Width;
            using(var font=Fonts.Create(item.FontFamily,item.FontSize,item.FontStyle))using(var format=Fonts.Format())
                return graphics.MeasureString(item.Text.Substring(0,length),font,Int32.MaxValue,format).Width;
        }
        private void PaintTextInteraction(Graphics graphics)
        {
            EnsureRenderedText();if(!HasSelection && findOffsets.Count==0)return;
            int selectedStart=Math.Min(selectionAnchor,selectionEnd),selectedEnd=Math.Max(selectionAnchor,selectionEnd);
            RectangleF visible=new RectangleF(horizontalScroll,scroll,ViewWidth,ViewHeight);
            foreach(RenderedTextRun run in renderedTextRuns)
            {
                if(!run.Item.Bounds.IntersectsWith(visible))continue;
                if(HasSelection)PaintTextRange(graphics,run,selectedStart,selectedEnd,Color.FromArgb(95,83,151,245));
                if(findOffsets.Count>0)
                {
                    int low=findOffsets.BinarySearch(run.Start-findQuery.Length+1);if(low<0)low=~low;
                    for(int match=low;match<findOffsets.Count && findOffsets[match]<run.Start+run.Length;match++)
                        PaintTextRange(graphics,run,findOffsets[match],findOffsets[match]+findQuery.Length,Color.FromArgb(match==currentFind?150:80,255,match==currentFind?161:226,0));
                }
            }
        }
        private static void PaintTextRange(Graphics graphics,RenderedTextRun run,int start,int end,Color color)
        {
            int left=Math.Max(0,start-run.Start),right=Math.Min(run.Length,end-run.Start);if(left>=right)return;
            float first=PrefixWidth(graphics,run.Item,left),last=PrefixWidth(graphics,run.Item,right);
            var bounds=new RectangleF(run.Item.Bounds.Left+first,run.Item.Bounds.Top,Math.Max(0,last-first),run.Item.Bounds.Height);
            if(run.Item.Clip.HasValue)bounds=RectangleF.Intersect(bounds,run.Item.Clip.Value);
            if(bounds.Width>0 && bounds.Height>0)using(var brush=new SolidBrush(color))graphics.FillRectangle(brush,bounds);
        }
    }
}
