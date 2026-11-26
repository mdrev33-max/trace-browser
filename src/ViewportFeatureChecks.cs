using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace TraceBrowser
{
    public static class ViewportFeatureChecks
    {
        public static void Run(Action<string,Action> check)
        {
            check("Reflow snapshot isolates mutable form values and remaps all display nodes",delegate
            {
                using(LoadedPage original=Page("<body><input id=q value=before><a id=a href='/next'>Go next</a><img src='asset.png'></body>"))
                using(var pixels=new Bitmap(80,40))
                {
                    original.Images["https://fixture.invalid/asset.png"]=new ImageResource{Bitmap=(Bitmap)pixels.Clone()};
                    Dictionary<Node,Node> map;using(LoadedPage snapshot=PagePreparation.Snapshot(original,out map))
                    {
                        Node input=ById(original,"q");input.Attributes["value"]="after";
                        Require(ById(snapshot,"q").Attr("value")=="before","Worker snapshot observed a later edit");
                        ImageResource image=snapshot.Images["https://fixture.invalid/asset.png"];
                        Require(image.Bitmap==null && image.HasImage && image.Width==80 && image.Height==40,"Snapshot retained GDI image or lost dimensions");
                        PreparedPage prepared=PagePreparation.Build(snapshot,500,250,17,CancellationToken.None);
                        PagePreparation.RestoreOriginalNodes(prepared,original,map);
                        Require(prepared.Page==original && prepared.Styles.ContainsKey(input),"Computed styles did not restore original nodes");
                        foreach(DisplayItem item in prepared.Layout.Items)if(item.Node!=null)Require(prepared.Styles.ContainsKey(item.Node),"Display item kept a snapshot node");
                        bool hasImage=false;foreach(DisplayItem item in prepared.Layout.Items)if(item.Kind=="image")hasImage=true;
                        Require(hasImage,"Metadata-only snapshot converted decoded image to an error");
                    }
                }
            });
            check("Zoom uses logical CSS viewport and real horizontal overflow gutters",delegate
            {
                using(LoadedPage page=Page("<body style='margin:0'><div style='width:1000px;height:20px'>Wide</div></body>"))
                {
                    PreparedPage prepared=PagePreparation.Build(page,500,250,17,CancellationToken.None,2,17);
                    Require(prepared.ZoomFactor==2 && prepared.HorizontalScroll,"Zoom did not expose overflow");
                    Require(prepared.Layout.Width>=1000 && !prepared.VerticalScroll,"Wrong viewport overflow classification");
                    PreparedPage half=PagePreparation.Build(page,500,250,17,CancellationToken.None,.5f,17);
                    Require(!half.HorizontalScroll,"Half zoom should fit 1000 CSS pixels in 500 device pixels");
                }
            });
            check("Worker preparation honors cancellation without publishing a partial snapshot",delegate
            {
                using(LoadedPage page=Page("<body><p>Cancelled</p></body>"))using(var source=new CancellationTokenSource())
                {source.Cancel();bool caught=false;try{PagePreparation.Build(page,500,200,17,source.Token);}catch(OperationCanceledException){caught=true;}Require(caught,"Cancelled layout produced a result");}
            });
            check("Scrollbar media-query cycles publish geometry consistent with reserved gutters",delegate
            {
                using(LoadedPage page=Page("<body style='margin:0'><div id=responsive>Responsive</div></body>"))
                {
                    page.Stylesheets.Add(new CssSource("#responsive{width:100%}@media(min-width:490px){#responsive{height:1000px}}@media(max-width:489px){#responsive{height:100px}}",page.Url));
                    PreparedPage prepared=PagePreparation.Build(page,500,700,17,CancellationToken.None);
                    float logical=500-(prepared.VerticalScroll?17:0);
                    Require(prepared.ConservativeGutters && prepared.VerticalScroll,"Oscillating width did not choose a bounded gutter fallback");
                    foreach(LayoutBox box in prepared.Layout.Boxes)if(box.Node==ById(page,"responsive"))Require(Math.Abs(box.Content.Width-logical)<.1f,"Published scrollbar flags disagree with layout width");
                    Require(Math.Abs(prepared.Layout.Width-logical)<.1f,"Document extent disagrees with reserved viewport width");
                }
            });
        }
        public static void RunUi(Action<string,Action> check)
        {
            check("Horizontal scrolling and zoom preserve real link hit coordinates",delegate
            {
                using(var host=new Form{ClientSize=new Size(500,300),ShowInTaskbar=false})using(var viewport=new PageViewport{Dock=DockStyle.Fill})
                using(LoadedPage page=Page("<body style='margin:0'><div style='width:1000px;height:40px'><a id=a href='/next' style='display:block;margin-left:800px;width:120px'>Go next</a></div></body>"))
                {
                    host.Controls.Add(viewport);host.Show();viewport.SetPage(page);viewport.SetHorizontalScroll(700);
                    string href=null;bool newTab=false;viewport.LinkActivated+=delegate(string value,bool separate){href=value;newTab=separate;};
                    HitRegion target=null;foreach(HitRegion hit in viewport.Layout.Links)if(hit.Href=="/next"){target=hit;break;}Require(target!=null,"No real link geometry");
                    RectangleF point=viewport.DocumentToClient(target.Bounds);Click(viewport,point,MouseButtons.Middle);Require(href=="/next" && newTab,"Scrolled middle-click did not request a new tab");
                    viewport.SetZoom(2);Wait(delegate{return !viewport.IsReflowing;},"Zoom layout");viewport.SetHorizontalScroll(800);
                    target=null;foreach(HitRegion hit in viewport.Layout.Links)if(hit.Href=="/next"){target=hit;break;}
                    href=null;point=viewport.DocumentToClient(target.Bounds);Click(viewport,point,MouseButtons.Left);Require(href=="/next","Zoom changed link hit coordinates");
                    host.Close();
                }
            });
            check("Rendered text selection and find use the page display list",delegate
            {
                using(var host=new Form{ClientSize=new Size(500,300),ShowInTaskbar=false})using(var viewport=new PageViewport{Dock=DockStyle.Fill})
                using(LoadedPage page=Page("<body><p>Hello visible world.</p><p style='display:none'>Invisible secret</p><p>Second visible world.</p></body>"))
                {
                    host.Controls.Add(viewport);host.Show();viewport.SetPage(page);viewport.SelectAllPageText();
                    Require(viewport.SelectedText.Contains("Hello visible world.") && viewport.SelectedText.Contains("Second visible world."),"Selection did not reconstruct painted text");
                    Require(!viewport.SelectedText.Contains("Invisible"),"Copy exposed text hidden by CSS");
                    Require(viewport.FindText("visible")==2 && viewport.CurrentFindMatch==1,"First find results wrong");
                    viewport.FindText("visible");Require(viewport.CurrentFindMatch==2,"Find did not advance to second result");
                    viewport.FindText("visible",true);Require(viewport.CurrentFindMatch==1,"Find backwards did not return to first result");host.Close();
                }
            });
            check("A newer page wins over cancelled asynchronous resize and form reflow",delegate
            {
                var source=new System.Text.StringBuilder("<body><input id=q value=before>");for(int i=0;i<4000;i++)source.Append("<p>Large paragraph "+i+"</p>");source.Append("</body>");
                using(var host=new Form{ClientSize=new Size(500,300),ShowInTaskbar=false})using(var viewport=new PageViewport{Dock=DockStyle.Fill})
                using(LoadedPage large=Page(source.ToString()))using(LoadedPage current=Page("<body><h1 id=current>New page wins</h1></body>"))
                {
                    host.Controls.Add(viewport);host.Show();viewport.SetPage(large);viewport.Reflow();Require(viewport.IsReflowing,"Reflow blocked instead of scheduling a worker");
                    ById(large,"q").Attributes["value"]="changed";viewport.Reflow();viewport.SetPage(current);viewport.Reflow();
                    Wait(delegate{return !viewport.IsReflowing;},"Latest page reflow");
                    Require(viewport.Page==current && viewport.Styles.ContainsKey(ById(current,"current")),"Stale worker installed an older page");
                    foreach(DisplayItem item in viewport.Layout.Items)if(item.Kind=="text")Require(!item.Text.Contains("Large paragraph"),"Older content entered new layout");host.Close();
                }
            });
            check("Interrupted form reflow stays dirty across a tab snapshot restore",delegate
            {
                using(var host=new Form{ClientSize=new Size(500,300),ShowInTaskbar=false})using(var viewport=new PageViewport{Dock=DockStyle.Fill})
                using(LoadedPage edited=Page("<body><input id=q value=before></body>"))using(LoadedPage other=Page("<body>Another tab</body>"))
                {
                    host.Controls.Add(viewport);host.Show();viewport.SetPage(edited);
                    Node input=ById(edited,"q");FormInteraction.SetValue(input,"retained edited value");viewport.Reflow();
                    PreparedPage pending=viewport.CapturePreparedPage();Require(pending.NeedsReflow,"Pending edited layout was marked clean");
                    viewport.SetPage(other);viewport.SetPreparedPage(pending);Require(viewport.IsReflowing,"Restoring same-size dirty snapshot failed to schedule reflow");
                    Wait(delegate{return !viewport.IsReflowing;},"Restored form repaint");
                    bool painted=false;foreach(DisplayItem item in viewport.Layout.Items)if(item.Node==input && item.Kind=="text" && item.Text.Contains("retained edited value"))painted=true;
                    Require(painted && !viewport.CapturePreparedPage().NeedsReflow,"Restored tab retained stale painted form value");host.Close();
                }
            });
            check("Details summary opens by pointer and closes with focused Space",delegate
            {
                using(var host=new Form{ClientSize=new Size(500,300),ShowInTaskbar=false})using(var viewport=new PageViewport{Dock=DockStyle.Fill})
                using(LoadedPage page=Page("<body><details id=d><summary id=s>Show content</summary><p id=hidden>Detail content</p></details></body>"))
                {
                    host.Controls.Add(viewport);host.Show();viewport.SetPage(page);Node detail=ById(page,"d"),summary=ById(page,"s"),hidden=ById(page,"hidden");
                    Require(!HasBox(viewport.Layout,hidden),"Closed details painted child content");
                    RectangleF bounds=RectangleF.Empty;foreach(LayoutBox box in viewport.Layout.Boxes)if(box.Node==summary){bounds=box.Bounds;break;}
                    Require(bounds.Width>0 && bounds.Height>0,"Summary lacks pointer geometry");Click(viewport,viewport.DocumentToClient(bounds),MouseButtons.Left);
                    Wait(delegate{return !viewport.IsReflowing;},"Open details");Require(detail.Attributes.ContainsKey("open") && HasBox(viewport.Layout,hidden),"Pointer did not reveal detail content");
                    typeof(PageViewport).GetMethod("OnKeyDown",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(viewport,new object[]{new KeyEventArgs(Keys.Space)});
                    Wait(delegate{return !viewport.IsReflowing;},"Close details");Require(!detail.Attributes.ContainsKey("open") && !HasBox(viewport.Layout,hidden),"Focused Space did not collapse details");host.Close();
                }
            });
        }
        private static LoadedPage Page(string html) {return new LoadedPage{Document=HtmlParser.Parse(html),BaseUrl="https://fixture.invalid/",Url="https://fixture.invalid/page",Source=html};}
        private static Node ById(LoadedPage page,string id){foreach(Node node in page.Document.Descendants())if(node.Attr("id")==id)return node;throw new Exception("Missing #"+id);}
        private static bool HasBox(LayoutResult layout,Node node){foreach(LayoutBox box in layout.Boxes)if(box.Node==node)return true;return false;}
        private static void Click(PageViewport viewport,RectangleF rectangle,MouseButtons button)
        {Point point=new Point((int)(rectangle.Left+rectangle.Width/2),(int)(rectangle.Top+rectangle.Height/2));Require(viewport.ClientContentRectangle.Contains(point),"Link outside viewport");typeof(PageViewport).GetMethod("OnMouseDown",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(viewport,new object[]{new MouseEventArgs(button,1,point.X,point.Y,0)});}
        private static void Wait(Func<bool> condition,string operation){var watch=Stopwatch.StartNew();while(!condition()){Application.DoEvents();if(watch.ElapsedMilliseconds>15000)throw new Exception(operation+" timeout");Thread.Sleep(5);}Application.DoEvents();}
        private static void Require(bool value,string message){if(!value)throw new Exception(message);}
    }
}
