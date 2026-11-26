using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace TraceBrowser
{
    // Native chrome drawn from primitives. This supplies no webpage renderer.
    public static class ChromeTheme
    {
        public static readonly Color Frame=Color.FromArgb(222,230,243);
        public static readonly Color Toolbar=Color.White;
        public static readonly Color Ink=Color.FromArgb(60,64,67);
        public static readonly Color Omnibox=Color.FromArgb(234,239,247);
        public static GraphicsPath Rounded(RectangleF r,float radius)
        {
            var path=new GraphicsPath(); float d=Math.Min(radius*2,Math.Min(r.Width,r.Height));
            if(d<=0) { path.AddRectangle(r); return path; }
            path.AddArc(r.X,r.Y,d,d,180,90); path.AddArc(r.Right-d,r.Y,d,d,270,90);
            path.AddArc(r.Right-d,r.Bottom-d,d,d,0,90); path.AddArc(r.X,r.Bottom-d,d,d,90,90); path.CloseFigure(); return path;
        }
    }
    public sealed class ChromeIconButton : Button
    {
        public string Icon;
        private bool hovered,pressed;
        public ChromeIconButton(string icon,string label)
        {
            Icon=icon; Text=label; AccessibleName=label; TabStop=false; Size=new Size(34,34);
            FlatStyle=FlatStyle.Flat; FlatAppearance.BorderSize=0; ForeColor=ChromeTheme.Ink;
            SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true);
            BackColor=ChromeTheme.Toolbar; Cursor=Cursors.Default;
            UseVisualStyleBackColor=false;
        }
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // Native Button transparency can repaint its parent's children into
            // this child window, leaving black squares on screen even though
            // DrawToBitmap looks correct. Paint the small parent surface directly.
            Color background=Parent==null ? ChromeTheme.Toolbar : Parent.BackColor;
            var tab=Parent as ChromeTabButton;if(tab!=null)background=tab.SurfaceColor;
            using(var brush=new SolidBrush(background))e.Graphics.FillRectangle(brush,ClientRectangle);
            var bar=Parent as OmniboxPanel;
            if(bar!=null)
            {
                var saved=e.Graphics.Save();e.Graphics.TranslateTransform(-Left,-Top);e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
                using(var shape=ChromeTheme.Rounded(new RectangleF(1,1,bar.Width-2,bar.Height-2),bar.Height/2f-1))
                using(var brush=new SolidBrush(bar.HasFocus ? Color.White : ChromeTheme.Omnibox))
                {e.Graphics.FillPath(brush,shape);if(bar.HasFocus)using(var pen=new Pen(Color.FromArgb(26,115,232),2f))e.Graphics.DrawPath(pen,shape);}
                e.Graphics.Restore(saved);
            }
        }
        protected override void OnMouseEnter(EventArgs e) { hovered=true;Invalidate();base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovered=false;pressed=false;Invalidate();base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { pressed=true;Invalidate();base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed=false;Invalidate();base.OnMouseUp(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            // FlatStyle can set ButtonBase's Opaque style, skipping the framework
            // background callback on real WM_PAINT. Initialize this buffer here
            // too; otherwise it can retain a different button's previous pixels.
            OnPaintBackground(e);
            var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
            Color ink=Enabled ? ForeColor : Color.FromArgb(174,178,185);
            bool windowControl=Icon=="close" || Icon=="minimize" || Icon=="maximize" || Icon=="restore";
            if(hovered && Enabled) using(var b=new SolidBrush(Icon=="close" ? Color.FromArgb(232,17,35) : pressed ? Color.FromArgb(203,211,224) : Color.FromArgb(224,230,239)))
                using(var path=ChromeTheme.Rounded(new RectangleF(0,0,Width,Height),windowControl ? 0 : Height/2f)) g.FillPath(b,path);
            if(hovered && Icon=="close") ink=Color.White;
            float x=Width/2f,y=Height/2f;
            using(var p=new Pen(ink,windowControl ? 1.05f : 1.7f)) using(var b=new SolidBrush(ink))
            {
                p.StartCap=LineCap.Round;p.EndCap=LineCap.Round;
                if(Icon=="back" || Icon=="forward")
                { float s=Icon=="back" ? -1 : 1;g.DrawLine(p,x-7*s,y,x+7*s,y);g.DrawLine(p,x+7*s,y,x+1*s,y-6);g.DrawLine(p,x+7*s,y,x+1*s,y+6); }
                else if(Icon=="reload") {g.DrawArc(p,x-7,y-7,14,14,42,285);g.DrawLines(p,new PointF[]{new PointF(x+6,y-7),new PointF(x+7,y-1),new PointF(x+1,y-2)});}
                else if(Icon=="home") {g.DrawLines(p,new PointF[]{new PointF(x-8,y),new PointF(x,y-7),new PointF(x+8,y)});g.DrawLines(p,new PointF[]{new PointF(x-5,y-2),new PointF(x-5,y+7),new PointF(x+5,y+7),new PointF(x+5,y-2)});}
                else if(Icon=="site") {g.DrawLine(p,x-6,y-3,x+6,y-3);g.DrawLine(p,x-6,y+4,x+6,y+4);g.FillEllipse(b,x-4,y-5.5f,5,5);g.FillEllipse(b,x+1,y+1.5f,5,5);}
                else if(Icon=="star") {var pts=new PointF[10];for(int i=0;i<10;i++){double a=-Math.PI/2+i*Math.PI/5;float r=i%2==0 ? 8 : 3.8f;pts[i]=new PointF(x+(float)Math.Cos(a)*r,y+(float)Math.Sin(a)*r);}g.DrawPolygon(p,pts);}
                else if(Icon=="inspect") {g.DrawLines(p,new PointF[]{new PointF(x-3,y-6),new PointF(x-9,y),new PointF(x-3,y+6)});g.DrawLines(p,new PointF[]{new PointF(x+3,y-6),new PointF(x+9,y),new PointF(x+3,y+6)});g.DrawLine(p,x+1,y-7,x-1,y+7);}
                else if(Icon=="menu") {for(int i=-1;i<=1;i++)g.FillEllipse(b,x-1.5f,y+i*6-1.5f,3,3);}
                else if(Icon=="plus") {g.DrawLine(p,x-6,y,x+6,y);g.DrawLine(p,x,y-6,x,y+6);}
                else if(Icon=="stop") g.FillRectangle(b,x-5,y-5,10,10);
                else if(Icon=="close" || Icon=="tabclose") {float r=Icon=="tabclose" ? 3.5f : 5;g.DrawLine(p,x-r,y-r,x+r,y+r);g.DrawLine(p,x-r,y+r,x+r,y-r);}
                else if(Icon=="minimize") g.DrawLine(p,x-5,y+1,x+5,y+1);
                else if(Icon=="maximize") g.DrawRectangle(p,x-5,y-5,10,10);
                else if(Icon=="restore") {g.DrawRectangle(p,x-5,y-3,8,8);g.DrawLines(p,new PointF[]{new PointF(x-3,y-5),new PointF(x+5,y-5),new PointF(x+5,y+3)});}
                else if(Icon=="profile") {using(var circle=new SolidBrush(Color.FromArgb(202,220,250)))g.FillEllipse(circle,x-12,y-12,24,24);using(var person=new SolidBrush(Color.FromArgb(44,90,157))){g.FillEllipse(person,x-3.5f,y-6.5f,7,7);g.FillEllipse(person,x-7,y+2,14,8);}}
                else if(Icon=="search") {g.DrawEllipse(p,x-7,y-7,11,11);g.DrawLine(p,x+2,y+2,x+7,y+7);}
                else if(Icon=="go") {g.DrawLine(p,x-6,y,x+6,y);g.DrawLine(p,x+6,y,x+1,y-5);g.DrawLine(p,x+6,y,x+1,y+5);}
            }
        }
    }
    public sealed class OmniboxPanel : Panel
    {
        public bool HasFocus;
        public OmniboxPanel() { DoubleBuffered=true;BackColor=ChromeTheme.Toolbar;Padding=new Padding(0); }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e); e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
            using(var path=ChromeTheme.Rounded(new RectangleF(1,1,Width-2,Height-2),Height/2f-1))
            using(var b=new SolidBrush(HasFocus ? Color.White : ChromeTheme.Omnibox))
            {e.Graphics.FillPath(b,path);if(HasFocus)using(var p=new Pen(Color.FromArgb(26,115,232),2f))e.Graphics.DrawPath(p,path);}
        }
    }
    public sealed class ChromeTabButton : Control
    {
        public string Title="New Tab";
        public bool Selected, Loading;
        private bool hovered;
        public readonly ChromeIconButton CloseButton=new ChromeIconButton("tabclose","Close tab");
        public event Action SelectedByUser, ClosedByUser;
        public Color SurfaceColor { get { return Selected ? ChromeTheme.Toolbar : hovered ? Color.FromArgb(237,241,248) : ChromeTheme.Frame; } }
        public ChromeTabButton()
        {
            SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
            BackColor=ChromeTheme.Frame;TabStop=false;Height=34;
            CloseButton.Size=new Size(24,24);CloseButton.Anchor=AnchorStyles.Top|AnchorStyles.Right;CloseButton.Location=new Point(Width-29,5);
            CloseButton.Click+=delegate{if(ClosedByUser!=null)ClosedByUser();};Controls.Add(CloseButton);
        }
        public Rectangle GetCloseBounds() { return CloseButton.Bounds; }
        protected override void OnResize(EventArgs e){base.OnResize(e);CloseButton.SetBounds(Math.Max(0,Width-29),5,24,24);}
        protected override void OnMouseEnter(EventArgs e){hovered=true;Invalidate(true);base.OnMouseEnter(e);}
        protected override void OnMouseLeave(EventArgs e){hovered=false;Invalidate(true);base.OnMouseLeave(e);}
        protected override void OnMouseDown(MouseEventArgs e)
        {base.OnMouseDown(e);if(e.Button==MouseButtons.Middle){if(ClosedByUser!=null)ClosedByUser();}else if(e.Button==MouseButtons.Left && SelectedByUser!=null)SelectedByUser();}
        protected override void OnPaintBackground(PaintEventArgs e){using(var b=new SolidBrush(ChromeTheme.Frame))e.Graphics.FillRectangle(b,ClientRectangle);}
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
            if(Selected || hovered)
            {
                using(var path=ChromeTheme.Rounded(new RectangleF(0,0,Width,Height+8),10))using(var b=new SolidBrush(SurfaceColor))g.FillPath(b,path);
            }
            else using(var p=new Pen(Color.FromArgb(180,190,206)))g.DrawLine(p,Width-1,8,Width-1,26);
            if(Loading){using(var p=new Pen(Color.FromArgb(26,115,232),2))g.DrawArc(p,12,10,14,14,25,275);}
            else
            {
                using(var b=new SolidBrush(Color.FromArgb(26,115,232)))g.FillEllipse(b,11,9,16,16);
                using(var p=new Pen(Color.White,1.5f)){g.DrawEllipse(p,14,12,10,10);g.DrawLine(p,14,17,24,17);g.DrawLine(p,19,12,19,22);}
            }
            using(var font=new Font("Segoe UI",9))TextRenderer.DrawText(g,Title,font,new Rectangle(34,0,Math.Max(0,Width-65),Height),ChromeTheme.Ink,TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix);
        }
    }
    public sealed class ChromeTabStrip : Panel
    {
        public string Title="New Tab";
        private readonly List<ChromeTabButton> tabButtons=new List<ChromeTabButton>();
        private readonly ChromeIconButton plus=new ChromeIconButton("plus","New tab");
        private readonly ChromeIconButton previous=new ChromeIconButton("back","Previous tabs"),next=new ChromeIconButton("forward","Next tabs");
        private int activeIndex,firstVisible;
        public event Action<int> TabSelected,TabClosed;
        public event Action NewTabRequested;
        public ChromeTabStrip()
        {
            DoubleBuffered=true;Height=40;BackColor=ChromeTheme.Frame;
            plus.Size=new Size(30,30);plus.Click+=delegate{if(NewTabRequested!=null)NewTabRequested();};Controls.Add(plus);
            previous.Size=next.Size=new Size(27,30);previous.Click+=delegate{firstVisible=Math.Max(0,firstVisible-1);ArrangeTabs(false);};next.Click+=delegate{firstVisible=Math.Min(Math.Max(0,tabButtons.Count-1),firstVisible+1);ArrangeTabs(false);};Controls.Add(previous);Controls.Add(next);
        }
        public ChromeTabButton TabAt(int index) { return index<0 || index>=tabButtons.Count ? null : tabButtons[index]; }
        public void SetTabs(IList<BrowserTab> tabs,int selected)
        {
            while(tabButtons.Count<tabs.Count)
            {
                var button=new ChromeTabButton();tabButtons.Add(button);Controls.Add(button);
                button.SelectedByUser+=delegate{int index=tabButtons.IndexOf(button);if(index>=0 && TabSelected!=null)TabSelected(index);};
                button.ClosedByUser+=delegate{int index=tabButtons.IndexOf(button);if(index>=0 && TabClosed!=null)TabClosed(index);};
            }
            while(tabButtons.Count>tabs.Count){var last=tabButtons[tabButtons.Count-1];tabButtons.Remove(last);Controls.Remove(last);last.Dispose();}
            activeIndex=selected;Title=selected<0 ? "New Tab" : tabs[selected].Title;
            for(int i=0;i<tabs.Count;i++){tabButtons[i].Title=tabs[i].Title;tabButtons[i].AccessibleName=tabs[i].Title;tabButtons[i].Selected=i==selected;tabButtons[i].Loading=tabs[i].Loading;tabButtons[i].Invalidate(true);}
            ArrangeTabs(true);Invalidate();
        }
        protected override void OnResize(EventArgs e){base.OnResize(e);if(plus!=null)ArrangeTabs(true);}
        private void ArrangeTabs(bool revealSelected)
        {
            const int windowButtons=138;
            int available=Math.Max(86,Width-windowButtons-52);
            bool overflow=tabButtons.Count*86>available;
            int count=overflow ? Math.Max(1,(available-58)/86) : Math.Max(1,tabButtons.Count);
            if(!overflow)firstVisible=0;
            else
            {
                firstVisible=Math.Min(firstVisible,Math.Max(0,tabButtons.Count-count));
                if(revealSelected){if(activeIndex<firstVisible)firstVisible=activeIndex;if(activeIndex>=firstVisible+count)firstVisible=activeIndex-count+1;}
            }
            int width=Math.Min(248,Math.Max(86,(available-(overflow ? 58 : 0))/count));
            int left=8;
            previous.Visible=next.Visible=overflow;
            if(overflow){previous.SetBounds(left,5,27,30);left+=29;previous.Enabled=firstVisible>0;}
            for(int i=0;i<tabButtons.Count;i++)
            {bool visible=i>=firstVisible && i<firstVisible+count;tabButtons[i].Visible=visible;if(visible){tabButtons[i].SetBounds(left,6,width,34);left+=width;}}
            if(overflow){next.SetBounds(left+2,5,27,30);next.Enabled=firstVisible+count<tabButtons.Count;left+=29;}
            plus.SetBounds(left+4,5,30,30);plus.BringToFront();
        }
        protected override void WndProc(ref Message message)
        {
            base.WndProc(ref message);
            if(message.Msg!=0x84)return;
            long coordinates=message.LParam.ToInt64();
            var point=PointToClient(new Point((short)(coordinates&65535),(short)((coordinates>>16)&65535)));
            // Let the form provide native caption dragging/double-click and edge
            // resizing in the empty strip; actual tab/window buttons keep input.
            if(GetChildAtPoint(point)==null)message.Result=new IntPtr(-1);
        }
    }
}
