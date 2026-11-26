using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

namespace TraceBrowser
{
    // Deterministic interaction contracts supplement the separate native-input
    // suite. These calls inspect state and pixels, not a claim of OS input.
    public static class LinkInteractionChecks
    {
        public static void Run(Action<string,Action> check)
        {
            check("Hovered links gain underline at paint time without changing cached geometry",delegate
            {
                using(var page=Page("<a id=first href=/destination>Search result title</a>"))
                using(var normal=new Bitmap(400,100))using(var hovered=new Bitmap(400,100))
                {
                    PreparedPage prepared=Prepare(page,400,100);Node anchor=Id(page,"first");
                    RectangleF[] rectangles=ItemBounds(prepared.Layout);FontStyle[] flags=ItemFlags(prepared.Layout);
                    Paint(normal,prepared,null,new RectangleF(0,0,400,100));
                    Paint(hovered,prepared,new LinkPaintState{HoveredLink=anchor},new RectangleF(0,0,400,100));
                    Require(Difference(normal,hovered)>20,"Hover produced no visible underline");
                    SameGeometry(prepared.Layout,rectangles,flags);
                    HitRegion hit=FirstHit(prepared.Layout,anchor);
                    Require(prepared.Layout.HitTest(hit.Bounds.Left+hit.Bounds.Width/2,hit.Bounds.Top+hit.Bounds.Height/2).Href=="/destination","Hover changed click destination");
                }
            });
            check("Visited colors are a paint overlay and distinguish hrefs while preserving display commands",delegate
            {
                using(var page=Page("<a id=first href=/destination>Visited title</a><br><a id=other href=/other>Other title</a>"))
                using(var bitmap=new Bitmap(400,140))
                {
                    PreparedPage prepared=Prepare(page,400,140);RectangleF[] rectangles=ItemBounds(prepared.Layout);FontStyle[] flags=ItemFlags(prepared.Layout);
                    Paint(bitmap,prepared,new LinkPaintState{IsVisited=delegate(string href){return href=="/destination";}},new RectangleF(0,0,400,140));
                    Require(ColorPixels(bitmap,Color.FromArgb(104,29,168))>30,"Visited link did not paint purple");
                    Require(ColorPixels(bitmap,Color.FromArgb(26,13,171))>30,"Unvisited link lost its blue color");
                    foreach(DisplayItem item in prepared.Layout.Items)if(item.Href!=null)Require(item.Color.ToArgb()==Color.FromArgb(26,13,171).ToArgb(),"Cached display color was mutated");
                    SameGeometry(prepared.Layout,rectangles,flags);
                }
            });
            check("Keyboard link focus ring follows hit rectangles and is clipped to the viewport",delegate
            {
                var anchor=new Node("a");anchor.Attributes["href"]="/next";
                var layout=new LayoutResult();layout.Links.Add(new HitRegion{Node=anchor,Href="/next",Bounds=new RectangleF(10,10,120,30)});
                using(var page=new LoadedPage())using(var bitmap=new Bitmap(150,70))using(var g=Graphics.FromImage(bitmap))
                {
                    g.Clear(Color.White);Painter.Paint(g,layout,page,new RectangleF(0,0,70,70),new LinkPaintState{FocusedLink=anchor,ShowFocus=true});
                    Require(ColorPixels(bitmap,Color.FromArgb(26,115,232))>20,"Keyboard outline was not painted");
                    for(int x=71;x<150;x++)for(int y=0;y<70;y++)Require(bitmap.GetPixel(x,y).ToArgb()==Color.White.ToArgb(),"Focus outline escaped viewport clip");
                }
            });
            check("Rounded form focus border retains the painted control radius",delegate
            {
                var field=new Node("input");var layout=new LayoutResult();var bounds=new RectangleF(10,10,180,44);
                layout.Boxes.Add(new LayoutBox{Node=field,Bounds=bounds,Content=new RectangleF(30,20,140,24)});
                layout.Items.Add(new DisplayItem{Node=field,Kind="roundborder",Bounds=bounds,Color=Color.FromArgb(218,220,224),Thickness=1,Radius=22});
                using(var page=new LoadedPage())using(var bitmap=new Bitmap(210,65))using(var g=Graphics.FromImage(bitmap))
                {
                    g.Clear(Color.White);Painter.Paint(g,layout,page,new RectangleF(0,0,210,65),new LinkPaintState{FocusedControl=field,ShowFocus=true});
                    Require(ColorPixels(bitmap,Color.FromArgb(26,115,232))>50,"Field focus border missing");
                    Require(bitmap.GetPixel(11,11).ToArgb()==Color.White.ToArgb(),"Rounded query focus painted a square corner");
                    Require(layout.Items[0].Radius==22,"Focus mutated original radius");
                }
            });
            check("Visited URL matching resolves relative redirects and ignores fragments but preserves path case",delegate
            {
                using(var page=Page("<a href='/destination#second'>Link</a>"))using(var viewport=Viewport(page,400,200))
                {
                    viewport.MarkVisited("https://EXAMPLE.test/destination#first");
                    Require(viewport.IsLinkVisited("/destination#second"),"Fragment or host normalization lost visit");
                    Require(viewport.IsLinkVisited("https://lite.duckduckgo.com/l/?uddg=https%3A%2F%2Fexample.test%2Fdestination%23third"),"Search redirect destination lost visit");
                    Require(!viewport.IsLinkVisited("/Destination"),"Case-sensitive path incorrectly matched visit");
                    Require(!viewport.IsLinkVisited("javascript:alert(1)"),"Nonnetwork URL considered visited");
                    viewport.SetVisitedLinks(new[]{"https://example.test/other"});
                    Require(!viewport.IsLinkVisited("/destination") && viewport.IsLinkVisited("/other#fragment"),"Replacing visited URLs retained stale entries");
                }
            });
            check("Viewport hover honors link identity and resets on scroll reflow leave and page replacement",delegate
            {
                using(var page=Page("<a id=first href=/destination>Search result title</a><div style='height:600px'>Long page</div>"))
                using(var next=Page("<a id=next href=/other>Other page</a>"))using(var viewport=Viewport(page,400,160))
                {
                    Node anchor=Id(page,"first");HitRegion hit=FirstHit(viewport.Layout,anchor);
                    MouseMove(viewport,hit.Bounds.Left+hit.Bounds.Width/2,hit.Bounds.Top+hit.Bounds.Height/2);
                    Require(viewport.HoveredLink==anchor,"Hover did not resolve text to its containing anchor");
                    LayoutResult geometry=viewport.Layout;viewport.SetScroll(10);Require(viewport.HoveredLink==null,"Scroll retained stale hover");Require(Object.ReferenceEquals(geometry,viewport.Layout),"Hover or scroll rebuilt layout");
                    viewport.SetScroll(0);MouseMove(viewport,hit.Bounds.Left+hit.Bounds.Width/2,hit.Bounds.Top+hit.Bounds.Height/2);
                    Call(viewport,"OnMouseLeave",EventArgs.Empty);Require(viewport.HoveredLink==null,"Mouse leave retained underline");
                    MouseMove(viewport,hit.Bounds.Left+hit.Bounds.Width/2,hit.Bounds.Top+hit.Bounds.Height/2);viewport.Reflow();Require(viewport.HoveredLink==null,"Reflow retained stale hover");
                    MouseMove(viewport,hit.Bounds.Left+hit.Bounds.Width/2,hit.Bounds.Top+hit.Bounds.Height/2);viewport.SetPreparedPage(Prepare(next,400,160));
                    Require(viewport.HoveredLink==null && viewport.KeyboardFocusedLink==null,"Changing tab/page retained previous interaction nodes");
                }
            });
            check("Keyboard page targets include form controls and anchors in order and Enter activates focused href",delegate
            {
                using(var page=Page("<form action=/search><input id=q name=q><input type=hidden id=hidden><button id=submit>Search</button></form><a id=first href=/destination>First title</a><a id=excluded href=/excluded tabindex=-1>Excluded</a><a id=other href=/other>Other title</a><a id=hiddenlink href=/hidden style='display:none'>Hidden</a>"))
                using(var viewport=Viewport(page,400,200))
                {
                    Node query=Id(page,"q"),submit=Id(page,"submit"),first=Id(page,"first"),other=Id(page,"other");
                    Require((bool)Call(viewport,"TryFocusNextPageTarget",query,false),"No focus targets found");Require(viewport.KeyboardFocusedControl==submit,"Tab from field skipped submit button");
                    Call(viewport,"TryFocusNextPageTarget",submit,false);Require(viewport.KeyboardFocusedLink==first,"Tab from submit did not reach first title");
                    Call(viewport,"TryFocusNextPageTarget",first,false);Require(viewport.KeyboardFocusedLink==other,"Excluded/hidden link consumed Tab");
                    Call(viewport,"TryFocusNextPageTarget",other,true);Require(viewport.KeyboardFocusedLink==first,"Shift+Tab did not return to previous title");
                    string clicked=null;viewport.LinkClicked+=delegate(string href){clicked=href;};var enter=new KeyEventArgs(Keys.Enter);Call(viewport,"OnKeyDown",enter);
                    Require(clicked=="/destination" && enter.Handled && enter.SuppressKeyPress,"Enter did not activate focused link");
                    viewport.SetPreparedPage(Prepare(page,400,200));Require(viewport.KeyboardFocusedLink==null,"Restoring cached page retained keyboard focus");
                }
            });
        }
        private static LoadedPage Page(string html)
        {
            var page=new LoadedPage{Document=HtmlParser.Parse("<body>"+html+"</body>"),BaseUrl="https://example.test/path/page",Url="https://example.test/path/page"};
            page.Stylesheets.Add(new CssSource("body {margin:10px;font-family:Arial;font-size:20px;} a {color:#1a0dab;text-decoration:none;} input,button {font-size:16px;} input {width:160px;height:24px;} button {padding:8px;}","https://example.test/style.css"));return page;
        }
        private static PreparedPage Prepare(LoadedPage page,int width,int height)
        {
            using(var bitmap=new Bitmap(1,1))using(var g=Graphics.FromImage(bitmap))
            {
                var styles=CssEngine.Compute(page.Document,page.Stylesheets,width);var layout=LayoutEngine.Layout(page,styles,width,g);
                return new PreparedPage{Page=page,Styles=styles,Layout=layout,ClientWidth=width,ClientHeight=height,VerticalScroll=layout.Height>height};
            }
        }
        private static PageViewport Viewport(LoadedPage page,int width,int height)
        {var viewport=new PageViewport{Size=new Size(width,height)};viewport.SetPreparedPage(Prepare(page,width,height));return viewport;}
        private static Node Id(LoadedPage page,string id)
        {foreach(Node node in page.Document.Descendants())if(node.Attr("id")==id)return node;throw new InvalidOperationException("Missing #"+id);}
        private static HitRegion FirstHit(LayoutResult layout,Node anchor)
        {foreach(HitRegion hit in layout.Links)if(LinkPaintState.Anchor(hit.Node)==anchor)return hit;throw new InvalidOperationException("Missing link geometry");}
        private static object Call(PageViewport viewport,string name,params object[] args)
        {
            MethodInfo method=typeof(PageViewport).GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic);Require(method!=null,"Missing "+name);
            try{return method.Invoke(viewport,args);}catch(TargetInvocationException ex){throw ex.InnerException;}
        }
        private static void MouseMove(PageViewport viewport,float x,float y)
        {Call(viewport,"OnMouseMove",new MouseEventArgs(MouseButtons.None,0,(int)x,(int)y,0));}
        private static void Paint(Bitmap bitmap,PreparedPage prepared,LinkPaintState state,RectangleF visible)
        {using(var g=Graphics.FromImage(bitmap)){g.Clear(Color.White);Painter.Paint(g,prepared.Layout,prepared.Page,visible,state);}}
        private static int Difference(Bitmap a,Bitmap b)
        {int count=0;for(int x=0;x<a.Width;x++)for(int y=0;y<a.Height;y++)if(a.GetPixel(x,y).ToArgb()!=b.GetPixel(x,y).ToArgb())count++;return count;}
        private static int ColorPixels(Bitmap bitmap,Color color)
        {int count=0;for(int x=0;x<bitmap.Width;x++)for(int y=0;y<bitmap.Height;y++){Color pixel=bitmap.GetPixel(x,y);if(Math.Abs(pixel.R-color.R)<4 && Math.Abs(pixel.G-color.G)<4 && Math.Abs(pixel.B-color.B)<4)count++;}return count;}
        private static RectangleF[] ItemBounds(LayoutResult layout)
        {var result=new RectangleF[layout.Items.Count];for(int i=0;i<result.Length;i++)result[i]=layout.Items[i].Bounds;return result;}
        private static FontStyle[] ItemFlags(LayoutResult layout)
        {var result=new FontStyle[layout.Items.Count];for(int i=0;i<result.Length;i++)result[i]=layout.Items[i].FontStyle;return result;}
        private static void SameGeometry(LayoutResult layout,RectangleF[] bounds,FontStyle[] flags)
        {Require(layout.Items.Count==bounds.Length,"Paint changed command count");for(int i=0;i<bounds.Length;i++)Require(layout.Items[i].Bounds==bounds[i] && layout.Items[i].FontStyle==flags[i],"Paint mutated cached geometry or font flags");}
        private static void Require(bool value,string error){if(!value)throw new InvalidOperationException(error);}
    }
}
