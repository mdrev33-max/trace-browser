using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace TraceBrowser
{
    public sealed partial class PageViewport : Control
    {
        private readonly VScrollBar scrollBar = new VScrollBar();
        private readonly HScrollBar horizontalBar = new HScrollBar();
        private readonly System.Windows.Forms.Timer resizeTimer = new System.Windows.Forms.Timer();
        private float scroll, horizontalScroll, zoomFactor = 1;
        private bool hasVerticalScroll, hasHorizontalScroll;
        private int reflowGeneration;
        private CancellationTokenSource reflowCancellation;
        private bool reflowing,layoutDirty;
        private int layoutClientWidth,layoutClientHeight;
        private float layoutZoomFactor=1;
        private readonly HashSet<string> visitedLinks = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string,string> resolvedLinkKeys = new Dictionary<string,string>(StringComparer.Ordinal);
        private Node hoveredLink, focusedLink, focusedControl;
        private bool keyboardFocus;
        public LoadedPage Page { get; private set; }
        public new LayoutResult Layout { get; private set; }
        public Dictionary<Node, ComputedStyle> Styles { get; private set; }
        public Node SelectedNode;
        public event Action<string> LinkClicked;
        public event Action<string, bool> LinkActivated;
        public event Action<string, string> DownloadRequested;
        public event Action<Node> InspectNode;
        public event Action LayoutChanged;
        public event Action ScrollChanged;
        public Node HoveredLink { get { return hoveredLink; } }
        public Node KeyboardFocusedLink { get { return focusedLink; } }
        public Node KeyboardFocusedControl { get { return focusedControl; } }
        public PageViewport()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Color.White; TabStop = true;
            scrollBar.Dock = DockStyle.Right; scrollBar.Visible = false;
            scrollBar.ValueChanged += delegate { scroll = scrollBar.Value; ClearLinkHover(); UpdateFormEditorBounds(); Invalidate(); if(ScrollChanged!=null)ScrollChanged(); };
            scrollBar.Dock = DockStyle.None;
            horizontalBar.Visible = false;
            horizontalBar.ValueChanged += delegate { horizontalScroll = horizontalBar.Value; ClearLinkHover(); UpdateFormEditorBounds(); Invalidate(); if(ScrollChanged!=null)ScrollChanged(); };
            Controls.Add(scrollBar); Controls.Add(horizontalBar);
            resizeTimer.Interval = 100;
            resizeTimer.Tick += delegate { resizeTimer.Stop(); Reflow(); };
        }
        public float ScrollPosition { get { return scroll; } }
        public float HorizontalScrollPosition { get { return horizontalScroll; } }
        public float ZoomFactor { get { return zoomFactor; } }
        public bool IsReflowing { get { return reflowing; } }
        public RectangleF ClientContentRectangle { get { return new RectangleF(0, 0, Math.Max(1, ClientSize.Width - (hasVerticalScroll ? scrollBar.Width : 0)), Math.Max(1, ClientSize.Height - (hasHorizontalScroll ? horizontalBar.Height : 0))); } }
        public float ViewWidth { get { return Math.Max(60, ClientContentRectangle.Width / zoomFactor); } }
        public float ViewHeight { get { return ClientContentRectangle.Height / zoomFactor; } }
        public int ScrollbarWidth { get { return scrollBar.Width; } }
        public int HorizontalScrollbarHeight { get { return horizontalBar.Height; } }
        public RectangleF DocumentToClient(RectangleF rectangle) { return new RectangleF((rectangle.X-horizontalScroll)*zoomFactor,(rectangle.Y-scroll)*zoomFactor,rectangle.Width*zoomFactor,rectangle.Height*zoomFactor); }
        public PointF ClientToDocument(PointF point) { return new PointF(point.X/zoomFactor+horizontalScroll,point.Y/zoomFactor+scroll); }
        public void SetZoom(float value)
        { value=Math.Max(.5f,Math.Min(2,value));if(Math.Abs(value-zoomFactor)<.001f)return;CloseFormEditor(true);zoomFactor=value;Reflow(); }
        public void SetVisitedLinks(IEnumerable<string> urls)
        {
            visitedLinks.Clear();
            if(urls!=null) foreach(string url in urls)
            {string key=LinkPaintState.CanonicalUrl(url);if(key!=null)visitedLinks.Add(key);}
            Invalidate();
        }
        public void MarkVisited(string url)
        {
            string key=LinkPaintState.CanonicalUrl(url);
            if(key!=null && visitedLinks.Add(key))Invalidate();
        }
        public bool IsLinkVisited(string href)
        {
            if(Page==null || href==null)return false;
            string key;
            if(!resolvedLinkKeys.TryGetValue(href,out key))
            {key=LinkPaintState.CanonicalUrl(NavigationUrls.ResolveLink(Page.BaseUrl,href));resolvedLinkKeys[href]=key;}
            return key!=null && visitedLinks.Contains(key);
        }
        private void ResetLinkInteraction()
        {hoveredLink=null;focusedLink=null;focusedControl=null;keyboardFocus=false;resolvedLinkKeys.Clear();Cursor=Cursors.Default;}
        private void ClearLinkHover()
        {if(hoveredLink==null)return;hoveredLink=null;Cursor=Cursors.Default;Invalidate();}
        public PreparedPage CapturePreparedPage()
        {
            if(Page==null || Layout==null || Styles==null)return null;
            // Select editors commit only when closed, which can happen after
            // the tab has captured its snapshot. An open editor is therefore
            // conservatively dirty even if live DOM attributes still match.
            bool edited=formEditor!=null;
            return new PreparedPage {Page=Page,Layout=Layout,Styles=Styles,ClientWidth=layoutClientWidth,ClientHeight=layoutClientHeight,VerticalScroll=hasVerticalScroll,HorizontalScroll=hasHorizontalScroll,ZoomFactor=layoutZoomFactor,NeedsReflow=layoutDirty || reflowing || edited};
        }
        public void SetPreparedPage(PreparedPage prepared)
        {
            CloseFormEditor(true); resizeTimer.Stop();
            CancelReflow();
            ResetLinkInteraction();
            Page = prepared.Page; Styles = prepared.Styles; Layout = prepared.Layout;
            layoutDirty=prepared.NeedsReflow;
            layoutClientWidth=prepared.ClientWidth;layoutClientHeight=prepared.ClientHeight;layoutZoomFactor=prepared.ZoomFactor;
            SelectedNode = null; scroll = 0; horizontalScroll=0; hasVerticalScroll = prepared.VerticalScroll;hasHorizontalScroll=prepared.HorizontalScroll;
            scrollBar.Visible = hasVerticalScroll;
            horizontalBar.Visible=hasHorizontalScroll;
            ResetTextInteraction();
            UpdateScroll(); SetScroll(0); SetHorizontalScroll(0); Invalidate();
            if (LayoutChanged != null) LayoutChanged();
            Focus();
            if(prepared.NeedsReflow || Math.Abs(prepared.ZoomFactor-zoomFactor)>.001f || !prepared.Fits(ClientSize.Width,ClientSize.Height))Reflow();
        }
        public void SetPage(LoadedPage page)
        {
            CloseFormEditor(true);
            CancelReflow();
            ResetLinkInteraction();
            ResetTextInteraction();
            Page = page; SelectedNode = null; scroll = 0;horizontalScroll=0;layoutDirty=false;
            if(page==null){Layout=null;Styles=null;hasVerticalScroll=false;hasHorizontalScroll=false;scrollBar.Visible=false;horizontalBar.Visible=false;UpdateScroll();Invalidate();return;}
            // Initial fallback is bounded to setting a new document; resize and
            // editing use the asynchronous snapshot path below.
            var prepared=PagePreparation.Build(page,ClientSize.Width,ClientSize.Height,scrollBar.Width,CancellationToken.None,zoomFactor,horizontalBar.Height);
            InstallReflow(prepared,0,0);Focus();
        }
        public void Reflow()
        {
            if (Page == null || Page.Document == null || Width < 50) return;
            layoutDirty=true;
            ClearLinkHover();
            CancelReflow();
            if(!IsHandleCreated)CreateControl();
            var cancellation=new CancellationTokenSource();reflowCancellation=cancellation;reflowing=true;
            int generation=reflowGeneration,width=ClientSize.Width,height=ClientSize.Height,verticalWidth=scrollBar.Width,horizontalHeight=horizontalBar.Height;
            float factor=zoomFactor;LoadedPage original=Page;
            Dictionary<Node,Node> originals;LoadedPage snapshot=PagePreparation.Snapshot(original,out originals);
            ThreadPool.QueueUserWorkItem(delegate
            {
                PreparedPage prepared=null;Exception failure=null;
                try {prepared=PagePreparation.Build(snapshot,width,height,verticalWidth,cancellation.Token,factor,horizontalHeight);PagePreparation.RestoreOriginalNodes(prepared,original,originals);}
                catch(OperationCanceledException) { }
                catch(Exception ex) {failure=ex;}
                finally {snapshot.Dispose();}
                if(cancellation.IsCancellationRequested || IsDisposed || !IsHandleCreated){cancellation.Dispose();return;}
                try {BeginInvoke((Action)delegate
                {
                    if(generation!=reflowGeneration || Page!=original || IsDisposed){cancellation.Dispose();return;}
                    reflowCancellation=null;reflowing=false;cancellation.Dispose();
                    if(prepared!=null)InstallReflow(prepared,scroll,horizontalScroll);
                    else if(failure!=null)FormNotice("Layout failed: "+failure.Message);
                });}
                catch(InvalidOperationException){cancellation.Dispose();}
            });
        }
        private void CancelReflow()
        {reflowGeneration++;var previous=reflowCancellation;reflowCancellation=null;if(previous!=null)try{previous.Cancel();}catch(ObjectDisposedException){}reflowing=false;}
        private void InstallReflow(PreparedPage prepared,float saved,float savedHorizontal)
        {
            Layout=prepared.Layout;Styles=prepared.Styles;hasVerticalScroll=prepared.VerticalScroll;hasHorizontalScroll=prepared.HorizontalScroll;
            layoutDirty=false;prepared.NeedsReflow=false;
            layoutClientWidth=prepared.ClientWidth;layoutClientHeight=prepared.ClientHeight;layoutZoomFactor=prepared.ZoomFactor;
            scrollBar.Visible=hasVerticalScroll;horizontalBar.Visible=hasHorizontalScroll;
            RebuildRenderedText();UpdateScroll();SetScroll(saved);SetHorizontalScroll(savedHorizontal);UpdateFormEditorBounds();Invalidate();
            if(LayoutChanged!=null)LayoutChanged();
        }
        private void UpdateScroll()
        {
            int height = Layout == null ? 0 : (int)Math.Ceiling(Math.Min(10000000, Layout.Height));
            scrollBar.Minimum = 0;
            scrollBar.LargeChange = Math.Max(1, (int)ViewHeight);
            scrollBar.SmallChange = 40;
            scrollBar.Maximum = Math.Max(scrollBar.LargeChange-1, height-1);
            int width=Layout==null?0:(int)Math.Ceiling(Math.Min(10000000,Layout.Width));
            horizontalBar.Minimum=0;horizontalBar.LargeChange=Math.Max(1,(int)ViewWidth);horizontalBar.SmallChange=40;
            horizontalBar.Maximum=Math.Max(horizontalBar.LargeChange-1,width-1);
            RectangleF content=ClientContentRectangle;
            scrollBar.SetBounds((int)content.Width,0,scrollBar.Width,(int)content.Height);
            horizontalBar.SetBounds(0,(int)content.Height,(int)content.Width,horizontalBar.Height);
        }
        public void SetHorizontalScroll(float value)
        {
            int max=Math.Max(0,horizontalBar.Maximum-horizontalBar.LargeChange+1);
            horizontalScroll=Math.Max(0,Math.Min(max,value));ClearLinkHover();horizontalBar.Value=(int)horizontalScroll;UpdateFormEditorBounds();Invalidate();if(ScrollChanged!=null)ScrollChanged();
        }
        public void SetScroll(float value)
        {
            int max = Math.Max(0,scrollBar.Maximum-scrollBar.LargeChange+1);
            scroll = Math.Max(0,Math.Min(max,value));
            ClearLinkHover();scrollBar.Value = (int)scroll; UpdateFormEditorBounds(); Invalidate();if(ScrollChanged!=null)ScrollChanged();
        }
        public void ScrollToFragment(string fragment)
        {
            if (Layout == null) return;
            try { fragment = Uri.UnescapeDataString(fragment.TrimStart('#')); } catch { fragment = fragment.TrimStart('#'); }
            if (fragment == "") { SetScroll(0); return; }
            foreach (var box in Layout.Boxes)
                if (box.Node.Attr("id") == fragment || box.Node.Attr("name") == fragment)
                { SetScroll(box.Bounds.Top); return; }
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); resizeTimer.Stop(); resizeTimer.Start(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e); e.Graphics.Clear(Color.White);
            if (Page == null || Layout == null)
            {
                using (var f = Fonts.Create("Segoe UI",18,FontStyle.Regular)) e.Graphics.DrawString("Loading your page...", f, Brushes.SlateGray, 32, 40);
                return;
            }
            e.Graphics.SetClip(ClientContentRectangle);
            e.Graphics.ScaleTransform(zoomFactor,zoomFactor);
            e.Graphics.TranslateTransform(-horizontalScroll,-scroll);
            Painter.Paint(e.Graphics,Layout,Page,new RectangleF(horizontalScroll,scroll,ViewWidth,ViewHeight),
                new LinkPaintState {HoveredLink=hoveredLink,FocusedLink=focusedLink,
                    FocusedControl=editingNode??focusedControl,ShowFocus=keyboardFocus && Focused || formEditor!=null && formEditor.ContainsFocus,IsVisited=IsLinkVisited});
            PaintTextInteraction(e.Graphics);
            if (SelectedNode != null)
            {
                using (var p = new Pen(Color.FromArgb(235,128,35),2))
                using (var b = new SolidBrush(Color.FromArgb(22,235,128,35)))
                    foreach (var box in Layout.Boxes) if (box.Node == SelectedNode)
                    { e.Graphics.FillRectangle(b,box.Bounds); e.Graphics.DrawRectangle(p,box.Bounds.X,box.Bounds.Y,box.Bounds.Width,box.Bounds.Height); }
            }
        }
        protected override void OnMouseWheel(MouseEventArgs e)
        {base.OnMouseWheel(e);if((ModifierKeys&Keys.Control)!=0)SetZoom(zoomFactor+(e.Delta>0?.1f:-.1f));else if((ModifierKeys&Keys.Shift)!=0)SetHorizontalScroll(horizontalScroll-e.Delta/120f*100);else SetScroll(scroll-e.Delta/120f*100);}
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            PointF point=ClientToDocument(e.Location);
            if(UpdateTextSelection(point))return;
            Node control=FormControlAt(point.X,point.Y);
            HitRegion hit=control==null && Layout!=null && ClientContentRectangle.Contains(e.Location) ? Layout.HitTest(point.X,point.Y) : null;
            Node anchor=hit==null ? null : LinkPaintState.Anchor(hit.Node);
            if(anchor!=hoveredLink){hoveredLink=anchor;Invalidate();}
            Cursor = control!=null ? (FormInteraction.IsEditable(control) ? Cursors.IBeam : Cursors.Hand) : hit!=null ? Cursors.Hand : Cursors.Default;
        }
        protected override void OnMouseLeave(EventArgs e) {base.OnMouseLeave(e);ClearLinkHover();}
        protected override void OnGotFocus(EventArgs e) {base.OnGotFocus(e);Invalidate();}
        protected override void OnLostFocus(EventArgs e) {base.OnLostFocus(e);Invalidate();}
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e); Focus();keyboardFocus=false;focusedLink=null;focusedControl=null; if (Layout == null) return;
            PointF point=ClientToDocument(e.Location);
            if(!ClientContentRectangle.Contains(e.Location))return;
            if (e.Button == MouseButtons.Right)
            { if (InspectNode != null) InspectNode(Layout.NodeAt(point.X,point.Y)); }
            else if (e.Button == MouseButtons.Left || e.Button == MouseButtons.Middle)
            {
                Node control=e.Button==MouseButtons.Left?FormControlAt(point.X,point.Y):null;
                if(control!=null){ClearTextSelection();ClearLinkHover();ActivateFormControlOnPointer(control,point);return;}
                CloseFormEditor(true);
                var hit = Layout.HitTest(point.X,point.Y);
                if(hit!=null){ClearTextSelection();ActivateLink(hit.Href,LinkPaintState.Anchor(hit.Node),e.Button==MouseButtons.Middle || (ModifierKeys&Keys.Control)!=0);return;}
                if(e.Button==MouseButtons.Left)
                {
                    Node summary=SummaryAt(point);
                    if(IsSummary(summary)){ClearTextSelection();focusedControl=summary;ToggleSummary(summary);return;}
                    Node label=Layout.NodeAt(point.X,point.Y);while(label!=null && label.Tag!="label")label=label.Parent;
                    if(label!=null){ClearTextSelection();ActivateLabel(label);return;}
                    BeginTextSelection(point);
                }
            }
        }
        protected override void OnMouseUp(MouseEventArgs e) {base.OnMouseUp(e);EndTextSelection();}
        private void ActivateLink(string href,Node anchor,bool newTab)
        {
            if(anchor!=null && anchor.Attributes.ContainsKey("download") && DownloadRequested!=null){DownloadRequested(href,anchor.Attr("download"));return;}
            if(anchor!=null && anchor.Attr("target").Equals("_blank",StringComparison.OrdinalIgnoreCase))newTab=true;
            if(LinkActivated!=null)LinkActivated(href,newTab);else if(LinkClicked!=null)LinkClicked(href);
        }
        private static bool IsSummary(Node node)
        {
            if(node==null || node.Tag!="summary" || node.Parent==null || node.Parent.Tag!="details")return false;
            foreach(Node child in node.Parent.Children)if(child.Tag=="summary")return child==node;
            return false;
        }
        private Node SummaryAt(PointF point)
        {
            Node node=Layout.NodeAt(point.X,point.Y);while(node!=null && node.Tag!="summary")node=node.Parent;
            if(IsSummary(node))return node;
            // The entire summary box is clickable, including blank space after
            // its caption; outer block boxes may otherwise win NodeAt's fallback.
            for(int i=Layout.Boxes.Count-1;i>=0;i--)
            {
                LayoutBox box=Layout.Boxes[i];if(!IsSummary(box.Node) || !box.Bounds.Contains(point) || box.Clip.HasValue && !box.Clip.Value.Contains(point))continue;
                ComputedStyle style;if(Styles.TryGetValue(box.Node,out style) && (style.Get("visibility")=="hidden" || style.Get("visibility")=="collapse" || style.Get("display")=="none"))continue;
                return box.Node;
            }
            return null;
        }
        private bool ToggleSummary(Node node)
        {
            if(!IsSummary(node))return false;
            if(node.Parent.Attributes.ContainsKey("open"))node.Parent.Attributes.Remove("open");else node.Parent.Attributes["open"]="";
            Reflow();return true;
        }
        protected override bool IsInputKey(Keys keyData)
        { var k = keyData & Keys.KeyCode; return k == Keys.Enter && (focusedLink!=null || focusedControl!=null) || k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down || k == Keys.PageDown || k == Keys.PageUp || k == Keys.Home || k == Keys.End || base.IsInputKey(keyData); }
        protected override bool ProcessDialogKey(Keys keyData)
        {
            if((keyData&Keys.KeyCode)==Keys.Tab && (keyData&(Keys.Control|Keys.Alt))==0 && (Focused || formEditor!=null && formEditor.ContainsFocus))
                if(TryFocusNextPageTarget(editingNode??focusedLink??focusedControl,(keyData&Keys.Shift)!=0))return true;
            return base.ProcessDialogKey(keyData);
        }
        private List<Node> PageFocusTargets()
        {
            var result=new List<Node>();if(Page==null || Page.Document==null || Layout==null)return result;
            var anchors=new HashSet<Node>();
            foreach(HitRegion hit in Layout.Links)
                if(hit.Bounds.Width>0 && hit.Bounds.Height>0 && hit.Bounds.Right>0)
                {Node anchor=LinkPaintState.Anchor(hit.Node);if(anchor!=null)anchors.Add(anchor);}
            foreach(Node node in Page.Document.Descendants())
            {
                int tabIndex;if(Int32.TryParse(node.Attr("tabindex"),out tabIndex) && tabIndex<0)continue;
                if(anchors.Contains(node)){result.Add(node);continue;}
                if(!IsSummary(node) && (!FormInteraction.IsControl(node) || FormInteraction.Disabled(node) || node.Attr("type").Equals("hidden",StringComparison.OrdinalIgnoreCase)))continue;
                ComputedStyle style;
                if(Styles!=null && Styles.TryGetValue(node,out style) && (style.Get("visibility")=="hidden" || style.Get("visibility")=="collapse" || style.Get("display")=="none"))continue;
                foreach(LayoutBox box in Layout.Boxes)if(box.Node==node)
                {
                    RectangleF visible=box.Clip.HasValue ? RectangleF.Intersect(box.Content,box.Clip.Value) : box.Content;
                    if(visible.Width>=5 && visible.Height>=5 && visible.Right>0){result.Add(node);break;}
                }
            }
            // Positive tabindex values precede normal document-order targets.
            var positions=new Dictionary<Node,int>();for(int i=0;i<result.Count;i++)positions[result[i]]=i;
            result.Sort(delegate(Node a,Node b)
            {
                int ai,bi;if(!Int32.TryParse(a.Attr("tabindex"),out ai) || ai<=0)ai=Int32.MaxValue;
                if(!Int32.TryParse(b.Attr("tabindex"),out bi) || bi<=0)bi=Int32.MaxValue;
                int order=ai.CompareTo(bi);return order!=0 ? order : positions[a].CompareTo(positions[b]);
            });
            return result;
        }
        private bool TryFocusNextPageTarget(Node current,bool backwards)
        {
            List<Node> targets=PageFocusTargets();if(targets.Count==0)return false;
            int index=targets.IndexOf(current);
            Node next=targets[index<0 ? (backwards ? targets.Count-1 : 0) : (index+(backwards ? targets.Count-1 : 1))%targets.Count];
            CloseFormEditor(true);ClearLinkHover();focusedLink=null;focusedControl=null;keyboardFocus=true;
            RectangleF bounds=RectangleF.Empty;
            if(next.Tag=="a")
            {focusedLink=next;foreach(HitRegion hit in Layout.Links)if(LinkPaintState.Anchor(hit.Node)==next){bounds=hit.Bounds;break;}}
            else
            {focusedControl=next;foreach(LayoutBox box in Layout.Boxes)if(box.Node==next){bounds=box.Bounds;break;}}
            if(bounds.Top<scroll || bounds.Bottom>scroll+ViewHeight)SetScroll(Math.Max(0,bounds.Top-20));
            if(bounds.Left<horizontalScroll || bounds.Right>horizontalScroll+ViewWidth)SetHorizontalScroll(Math.Max(0,bounds.Left-20));
            if(FormInteraction.IsEditable(next) || next.Tag=="select")ActivateFormControl(next);else Focus();
            Invalidate();return true;
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if(e.Control && e.KeyCode==Keys.C){e.Handled=true;e.SuppressKeyPress=true;CopySelection();return;}
            if(e.Control && e.KeyCode==Keys.A){e.Handled=true;e.SuppressKeyPress=true;SelectAllPageText();return;}
            if(e.KeyCode==Keys.Enter && focusedLink!=null)
            {e.Handled=true;e.SuppressKeyPress=true;ActivateLink(focusedLink.Attr("href"),focusedLink,e.Control);return;}
            if((e.KeyCode==Keys.Enter || e.KeyCode==Keys.Space) && focusedControl!=null)
            {e.Handled=true;e.SuppressKeyPress=true;if(!ToggleSummary(focusedControl))ActivateFormControl(focusedControl);return;}
            if (e.KeyCode == Keys.Down) SetScroll(scroll+40);
            else if (e.KeyCode == Keys.Up) SetScroll(scroll-40);
            else if (e.KeyCode == Keys.Right) SetHorizontalScroll(horizontalScroll+40);
            else if (e.KeyCode == Keys.Left) SetHorizontalScroll(horizontalScroll-40);
            else if (e.KeyCode == Keys.PageDown || e.KeyCode == Keys.Space) SetScroll(scroll+ViewHeight-40);
            else if (e.KeyCode == Keys.PageUp) SetScroll(scroll-ViewHeight+40);
            else if (e.KeyCode == Keys.Home) SetScroll(0);
            else if (e.KeyCode == Keys.End) SetScroll(float.MaxValue);
        }
        protected override void Dispose(bool disposing) { if (disposing) {CancelReflow();CloseFormEditor(false);resizeTimer.Dispose();} base.Dispose(disposing); }
    }
}
