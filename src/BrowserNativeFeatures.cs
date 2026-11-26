using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TraceBrowser
{
    public static partial class NativeInteractionChecks
    {
        private static string ExtraBrowserHtml(string path,string submitted)
        {
            if(path=="/features")return "<style>body{margin:24px}#wide{width:1400px;height:70px}#wide-link{margin-left:1100px}</style><nav>Reader outside navigation</nav><article><h1>Browser tools</h1><p>Ownership matters. Test ownership with real text.</p><p><a id='blank-link' href='/two' target='_blank'>Open another tab</a></p><p><a id='middle-link' href='/two'>Middle click target</a></p><div id='wide'><a id='wide-link' href='/two'>Right edge destination</a></div><p>Actual article content.</p></article>";
            if(path=="/fragment-form")return "<form action='/fragment-result' method='post'><input id='fragment-input' name='q' value='keep-me'><button id='fragment-submit'>Send POST</button></form>";
            if(path=="/details-feature")return "<h1>Disclosure fixture</h1><details id='disclosure'><summary id='disclosure-summary'>Expand real content</summary><p id='disclosure-content'>Visible only while open.</p></details>";
            if(path=="/fragment-result")return "<h1>POST fragment result "+WebUtility.HtmlEncode(submitted)+"</h1><p><a id='fragment-link' href='#section'>Go to empty section anchor</a></p><div style='height:1000px'></div><a id='section'></a><p>Section destination</p><div style='height:400px'></div>";
            return null;
        }
        private static void RunBrowserFeatures(BrowserForm form,FixtureServer server,Suite suite)
        {
            suite.Check("Native POST fragment keeps body, empty anchor scrolls and Reload retains method",delegate
            {
                Address(form,server.Url+"fragment-form",false);Wait(delegate{return IsPath(form,"/fragment-form");},"POST fragment fixture");
                ClickElement(form,"fragment-submit");Wait(delegate{return IsPath(form,"/fragment-result");},"POST result");
                Require(server.Last("/fragment-result").StartsWith("POST ") && server.Last("/fragment-result").Contains("q=keep-me"),"Initial POST body missing");
                ClickElement(form,"fragment-link");Wait(delegate{return form.Viewport.ScrollPosition>700;},"Empty fragment anchor");
                Require(Field<NavigationHistory>(form,"history").Current.PostData=="q=keep-me","Fragment lost retained POST body");
                int count=server.Count("/fragment-result"),prompts=0;
                form.ConfirmResubmission=delegate{prompts++;return false;};Click(Find(form,"Reload"));Pump(150);Require(prompts==1 && server.Count("/fragment-result")==count,"Declined resubmission sent a request");
                form.ConfirmResubmission=delegate{prompts++;return true;};Click(Find(form,"Reload"));Wait(delegate{return server.Count("/fragment-result")>count && !form.IsNavigating;},"Retained POST reload");
                Require(server.Last("/fragment-result").StartsWith("POST ") && server.Last("/fragment-result").Contains("q=keep-me"),"Reload lost POST method/body");form.ConfirmResubmission=null;
            });
            suite.Check("Native bookmark star toggles the actual current page",delegate
            {
                Address(form,server.Url+"features",false);Wait(delegate{return IsPath(form,"/features");},"Browser feature fixture");
                Click(Find(form,"Bookmark this page"));Require(form.Storage.IsBookmarked(form.Viewport.Page.Url),"Star did not add bookmark");
                Click(Find(form,"Remove bookmark"));Require(!form.Storage.IsBookmarked(form.Viewport.Page.Url),"Star did not remove bookmark");
            });
            suite.Check("Native find cycles rendered matches and Ctrl+A/C copies page text",delegate
            {
                Chord(Keys.ControlKey,Keys.F);TextBox input=Field<TextBox>(form,"findInput");Wait(delegate{return input.Visible && input.Focused;},"Find input");Type("ownership");
                Wait(delegate{return form.Viewport.FindMatchCount==2;},"Rendered text matches");int first=form.Viewport.CurrentFindMatch;Press(Keys.F3);Require(form.Viewport.CurrentFindMatch!=first,"Next match did not cycle");Press(Keys.Escape);
                IDataObject clipboard=Clipboard.GetDataObject();
                try{Chord(Keys.ControlKey,Keys.A);Chord(Keys.ControlKey,Keys.C);Require(Clipboard.ContainsText() && Clipboard.GetText().Contains("Ownership matters"),"Page copy did not include rendered text");}
                finally{if(clipboard!=null)Clipboard.SetDataObject(clipboard,true);else Clipboard.Clear();}
                AssertIconPixels(form,Path.ChangeExtension(suite.ReportPath,"features.png"));
            });
            suite.Check("Native zoom recalculates layout and target blank opens a usable tab",delegate
            {
                float before=form.Viewport.ViewWidth;Chord(Keys.ControlKey,Keys.Oemplus);Wait(delegate{return !form.Viewport.IsReflowing && form.Viewport.ZoomFactor>1;},"Zoom worker");Require(form.Viewport.ViewWidth<before && Math.Abs(form.Viewport.CapturePreparedPage().ZoomFactor-form.Viewport.ZoomFactor)<.01,"Zoom did not prepare the actual logical viewport");
                int count=form.TabCount;ClickElement(form,"blank-link");Wait(delegate{return form.TabCount==count+1 && IsPath(form,"/two");},"Target blank tab");
                Chord(Keys.ControlKey,Keys.W);Wait(delegate{return form.TabCount==count && IsPath(form,"/features") && !form.Viewport.IsReflowing;},"Blank tab return");Chord(Keys.ControlKey,Keys.D0);Wait(delegate{return !form.Viewport.IsReflowing && Math.Abs(form.Viewport.ZoomFactor-1)<.01;},"Reset zoom");
            });
            suite.Check("Native middle mouse link opens another tab",delegate
            {
                int count=form.TabCount;Node node=form.Viewport.Page.Document.Descendants().First(x=>x.Attr("id")=="middle-link");LayoutBox box=form.Viewport.Layout.Boxes.First(x=>x.Node==node);
                RectangleF bounds=form.Viewport.DocumentToClient(box.Bounds);var point=form.Viewport.PointToScreen(new Point((int)(bounds.Left+Math.Min(40,bounds.Width/2)),(int)(bounds.Top+bounds.Height/2)));
                Require(SetCursorPos(point.X,point.Y),"Cannot position middle-click pointer");IntPtr target=WindowFromPoint(point);Require(target==form.Viewport.Handle || IsChild(form.Viewport.Handle,target),"Middle-click target is covered");
                Send(new Input {Type=0,Data=new InputData {Mouse=new MouseInput {Flags=32}}},new Input {Type=0,Data=new InputData {Mouse=new MouseInput {Flags=64}}});Pump(100);
                Wait(delegate{return form.TabCount==count+1 && IsPath(form,"/two");},"Middle-click tab");Chord(Keys.ControlKey,Keys.W);Wait(delegate{return IsPath(form,"/features");},"Middle tab return");
            });
            suite.Check("Native horizontal scrolling keeps right-edge hyperlink hit testing aligned",delegate
            {
                Click(form.Viewport,new Point(5,20));for(int i=0;i<15;i++)Press(Keys.Right);
                Require(form.Viewport.HorizontalScrollPosition>200,"Overflow did not horizontally scroll");ClickElement(form,"wide-link");Wait(delegate{return IsPath(form,"/two");},"Right-edge click destination");
            });
            suite.Check("Native reader menu opens real article content without surrounding navigation",delegate
            {
                Address(form,server.Url+"features",false);Wait(delegate{return IsPath(form,"/features");},"Reader fixture");int count=form.TabCount;
                Click(Find(form,"Menu"));ContextMenuStrip menu=Field<ContextMenuStrip>(form,"options");Wait(delegate{return menu.Visible;},"Reader menu");ToolStripItem reader=menu.Items.Cast<ToolStripItem>().First(x=>x.Text=="Reader view");
                Click(menu,new Point(reader.Bounds.Left+reader.Bounds.Width/2,reader.Bounds.Top+reader.Bounds.Height/2));
                Wait(delegate{return form.TabCount==count+1 && !form.IsNavigating && form.Viewport.Page!=null && form.Viewport.Page.Title.StartsWith("Reader:");},"Reader worker");
                string text=form.Viewport.Page.Document.TextContent();Require(text.Contains("Actual article content") && !text.Contains("Reader outside navigation"),"Reader invented or lost article content");
                Require(form.Viewport.Layout.Links.Count>0,"Reader discarded article links");Chord(Keys.ControlKey,Keys.W);Wait(delegate{return form.TabCount==count && IsPath(form,"/features");},"Return from reader");
            });
            suite.Check("Native details summary expands by pointer and collapses by keyboard",delegate
            {
                Address(form,server.Url+"details-feature",false);Wait(delegate{return IsPath(form,"/details-feature");},"Details fixture");
                Node content=form.Viewport.Page.Document.Descendants().First(x=>x.Attr("id")=="disclosure-content");Node summary=form.Viewport.Page.Document.Descendants().First(x=>x.Attr("id")=="disclosure-summary");
                Func<bool> painted=delegate{return form.Viewport.Layout.Items.Any(x=>x.Kind=="text" && BelongsTo(x.Node,content));};Require(!painted(),"Closed details content was painted");
                ClickElement(form,"disclosure-summary");Wait(delegate{return !form.Viewport.IsReflowing && painted();},"Pointer expansion");
                Press(Keys.Tab);Wait(delegate{return form.Viewport.KeyboardFocusedControl==summary;},"Summary keyboard focus");Press(Keys.Space);Wait(delegate{return !form.Viewport.IsReflowing && !painted();},"Keyboard collapse");
            });
        }
    }
}
