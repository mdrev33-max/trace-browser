using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace TraceBrowser
{
    // This suite runs on the interactive Windows desktop. It intentionally does
    // not call PerformClick, OnMouseDown, SubmitAddress or navigation methods.
    // A sandbox that denies SendInput must report a failure, never a passing audit.
    public static partial class NativeInteractionChecks
    {
        [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Type; public InputData Data; }
        [StructLayout(LayoutKind.Explicit)] private struct InputData { [FieldOffset(0)] public MouseInput Mouse; [FieldOffset(0)] public KeyInput Key; }
        [StructLayout(LayoutKind.Sequential)] private struct MouseInput { public int X,Y; public uint Data,Flags,Time; public IntPtr Extra; }
        [StructLayout(LayoutKind.Sequential)] private struct KeyInput { public ushort VirtualKey,Scan; public uint Flags,Time; public IntPtr Extra; }
        [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left,Top,Right,Bottom; }
        [DllImport("user32.dll",SetLastError=true)] private static extern uint SendInput(uint count,Input[] inputs,int size);
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x,int y);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent,IntPtr child);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd,int attribute,out NativeRect rect,int size);
        private static string lastPointer="none";

        private sealed class Suite
        {
            public readonly List<string> Lines=new List<string>(); public int Passed,Failed;
            public string ReportPath; public Func<string> Diagnostic;
            public void Check(string name,Action test)
            {
                try {test();Passed++;Lines.Add("PASS "+name);}
                catch(Exception ex)
                {
                    Failed++;Lines.Add("FAIL "+name+": "+ex.GetType().Name+" - "+ex.Message);
                    if(Diagnostic!=null)try{Lines.Add("STATE "+Diagnostic());}catch(Exception state){Lines.Add("STATE unavailable: "+state.Message);}
                }
                if(ReportPath!=null)File.WriteAllLines(ReportPath,Lines);
            }
        }

        public static int Run(string reportPath)
        {
            var suite=new Suite {ReportPath=reportPath};BrowserForm form=null;
            suite.Diagnostic=delegate{return DiagnosticState(form);};
            suite.Lines.Add("Trace Browser native desktop acceptance audit");
            suite.Lines.Add("UTC: "+DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss"));
            suite.Lines.Add("Actual SendInput mouse/keyboard; WindowFromPoint verifies targets; DWM physical bounds and CopyFromScreen verify real painted pixels.");
            suite.Lines.Add("Public search availability is tested separately; local HTTP fixtures exercise real network, forms and navigation deterministically.");
            try
            {
                using(var server=new FixtureServer())
                {
                    form=new BrowserForm(server.Url+"one");
                    form.TopMost=true;form.StartPosition=FormStartPosition.Manual;form.Location=new Point(40,40);form.ClientSize=new Size(1000,700);
                    form.Show();form.Activate();SetForegroundWindow(form.Handle);
                    Wait(delegate{return IsPath(form,"/one");},"Initial HTTP page");Pump(350);
                    suite.Check("Live painted icon pixels are clean and every enabled shell control accepts a pointer hit",delegate
                    {
                        AssertIconPixels(form,Path.ChangeExtension(reportPath,"normal.png"));
                        foreach(string name in new[]{"New tab","Minimize","Maximize","Close","Reload","Home","Go","Menu","Profile"}) AssertPointerTarget(Find(form,name));
                        float fullWidth=form.Viewport.ViewWidth;
                        Press(Keys.F12);
                        Wait(delegate{return !Field<SplitContainer>(form,"split").Panel2Collapsed && !form.Viewport.IsReflowing;},"Native inspector opening");
                        Control inspectorClose=Find(form,"Close inspector");AssertPointerTarget(inspectorClose);
                        AssertIconPixels(form,Path.ChangeExtension(reportPath,"inspector-open.png"));
                        Click(inspectorClose);
                        Wait(delegate{return Field<SplitContainer>(form,"split").Panel2Collapsed && Math.Abs(form.Viewport.ViewWidth-fullWidth)<1 && !form.Viewport.IsReflowing;},"Native inspector close and restored viewport");
                        Require(form.Viewport.Focused && form.Viewport.SelectedNode==null,"Inspector close retained focus or an inspection outline.");
                    });
                    suite.Check("Native omnibox typing and Enter load an HTTP URL",delegate
                    {
                        Address(form,server.Url+"two",false);Wait(delegate{return IsPath(form,"/two");},"Omnibox Enter");
                    });
                    suite.Check("Pointer Back, Forward and Reload preserve the current HTTP page",delegate
                    {
                        Click(Find(form,"Back"));Wait(delegate{return IsPath(form,"/one");},"Back button");
                        Click(Find(form,"Next"));Wait(delegate{return IsPath(form,"/two");},"Forward button");
                        int requests=server.Count("/two");Click(Find(form,"Reload"));Wait(delegate{return server.Count("/two")>requests && IsPath(form,"/two");},"Reload button");
                    });
                    suite.Check("Pointer plus creates another tab and retains the first document",delegate
                    {
                        int count=Property<int>(form,"TabCount");Click(Find(form,"New tab"));Wait(delegate{return Property<int>(form,"TabCount")==count+1 && NewTab(form);},"New tab button");
                        Click(Tab(form,0),new Point(45,18));Wait(delegate{return IsPath(form,"/two") && Property<int>(form,"ActiveTabIndex")==0;},"First tab restoration");
                        Click(Tab(form,1),new Point(45,18));Wait(delegate{return NewTab(form);},"Second tab restoration");
                    });
                    suite.Check("New-tab field takes real pointer focus, characters and Enter",delegate
                    {
                        TextBox input=Field<NewTabSearchControl>(form,"newTabSearch").Input;Click(input);Type(server.Url+"one");Press(Keys.Return);Wait(delegate{return IsPath(form,"/one");},"New-tab input Enter");
                    });
                    suite.Check("Each tab restores its own URL, navigation history and scroll",delegate
                    {
                        Click(form.Viewport,new Point(450,300));Press(Keys.PageDown);Wait(delegate{return form.Viewport.ScrollPosition>0;},"PageDown scroll");float saved=form.Viewport.ScrollPosition;
                        Click(Tab(form,0),new Point(45,18));Wait(delegate{return IsPath(form,"/two");},"Switch first tab");
                        Click(Find(form,"Back"));Wait(delegate{return IsPath(form,"/one");},"First tab history");
                        Click(Tab(form,1),new Point(45,18));Wait(delegate{return IsPath(form,"/one");},"Switch second tab");
                        Require(Math.Abs(form.Viewport.ScrollPosition-saved)<2,"Switching tabs lost saved scroll.");
                        Require(!Find(form,"Back").Enabled || Field<NavigationHistory>(form,"history").Entries.Count<=2,"Other tab's history leaked into this tab.");
                    });
                    suite.Check("Ctrl+T adds a tab and Ctrl+W closes only the active tab",delegate
                    {
                        int count=Property<int>(form,"TabCount");Chord(Keys.ControlKey,Keys.T);Wait(delegate{return Property<int>(form,"TabCount")==count+1 && NewTab(form);},"Ctrl+T");
                        Chord(Keys.ControlKey,Keys.W);Wait(delegate{return !form.IsDisposed && Property<int>(form,"TabCount")==count;},"Ctrl+W");
                        Require(form.Visible && IsPath(form,"/one"),"Closing a tab lost the previous tab or entire window.");
                    });
                    suite.Check("Typing immediately after Ctrl+T survives asynchronous new-tab loading",delegate
                    {
                        int count=Property<int>(form,"TabCount");Key(Keys.ControlKey,false);Key(Keys.T,false);Key(Keys.T,true);Key(Keys.ControlKey,true);
                        RawType("quick search words 123 caf\u00e9");Pump(100);Wait(delegate{return Property<int>(form,"TabCount")==count+1 && NewTab(form);},"Immediate new-tab typing");
                        TextBox input=Field<TextBox>(form,"address");Require(input.Text=="quick search words 123 caf\u00e9","Async new-tab completion erased or changed typed search text: "+input.Text);
                        Require(input.SelectionLength==0,"Async new-tab completion selected typed text for accidental replacement.");
                        Chord(Keys.ControlKey,Keys.W);Wait(delegate{return Property<int>(form,"TabCount")==count;},"Close immediate-typing tab");
                    });
                    suite.Check("Background and closed-tab loads cannot replace the active tab",delegate
                    {
                        int count=Property<int>(form,"TabCount"),slowCount=server.Count("/slow");Address(form,server.Url+"slow",false);
                        Wait(delegate{return server.Count("/slow")>slowCount;},"Delayed HTTP request");Click(Find(form,"New tab"));Wait(delegate{return NewTab(form);},"Tab during load");
                        Address(form,server.Url+"two",false);Wait(delegate{return IsPath(form,"/two");},"Active page while background loads");Pump(1400);
                        Require(IsPath(form,"/two") && Property<int>(form,"TabCount")==count+1,"Background response replaced active document.");
                        Click(Tab(form,1),new Point(45,18));Wait(delegate{return IsPath(form,"/slow");},"Completed background tab");
                        slowCount=server.Count("/slow");Click(Find(form,"Reload"));Wait(delegate{return server.Count("/slow")>slowCount;},"Pending reload before close");
                        Control close=((ChromeTabButton)Tab(form,1)).CloseButton;Click(close);Wait(delegate{return Property<int>(form,"TabCount")==count;},"Close pending tab");Pump(1400);
                        Require(IsPath(form,"/two"),"Closed-tab response replaced active document.");
                    });
                    suite.Check("Unsubmitted form edits retain both DOM value and painted text across a tab switch",delegate
                    {
                        Address(form,server.Url+"forms",false);Wait(delegate{return IsPath(form,"/forms") && !Property<bool>(form,"IsNavigating");},"Form-state fixture");
                        int editedTab=Property<int>(form,"ActiveTabIndex"),count=Property<int>(form,"TabCount");string value="unsent edited query 456";
                        ClickElement(form,"query-get");Wait(delegate{return form.Viewport.ActiveFormEditor is TextBox;},"Unsubmitted editor activation");
                        Chord(Keys.ControlKey,Keys.A);Type(value);Click(Find(form,"New tab"));Wait(delegate{return NewTab(form) && Property<int>(form,"TabCount")==count+1;},"Tab switch after form edit");
                        Click(Tab(form,editedTab),new Point(45,18));Wait(delegate{return IsPath(form,"/forms") && !Property<bool>(form,"IsNavigating") && !form.Viewport.IsReflowing;},"Edited-form tab restoration");
                        Node input=null;foreach(Node node in form.Viewport.Page.Document.Descendants())if(node.Attr("id")=="query-get"){input=node;break;}
                        Require(input!=null && input.Attr("value")==value,"Switching tabs discarded the unsubmitted DOM input value.");
                        bool painted=false;foreach(DisplayItem item in form.Viewport.Layout.Items)if(item.Kind=="text" && item.Node==input && item.Text.Contains(value)){painted=true;break;}
                        Require(painted,"Restored tab reused a stale painted input value despite retaining the edited DOM.");
                        Require(form.Viewport.ActiveFormEditor==null,"A hidden native editor persisted across the tab switch.");
                        AssertIconPixels(form,Path.ChangeExtension(reportPath,"edited-form.png"));
                        Click(((ChromeTabButton)Tab(form,count)).CloseButton);Wait(delegate{return Property<int>(form,"TabCount")==count && Property<int>(form,"ActiveTabIndex")==editedTab;},"Close temporary form-state tab");
                    });
                    suite.Check("In-page GET search accepts typing and Enter and sends encoded values",delegate
                    {
                        Address(form,server.Url+"forms",true);Wait(delegate{return IsPath(form,"/forms");},"GET fixture");
                        ClickElement(form,"query-get");Wait(delegate{return form.Viewport.ActiveFormEditor is TextBox;},"GET editor activation");
                        Chord(Keys.ControlKey,Keys.A);Type("books & caf\u00e9");Press(Keys.Return);Wait(delegate{return IsPath(form,"/get");},"GET form submission");
                        string request=server.Last("/get");Require(request.Contains("q=books+%26+caf%C3%A9") && request.Contains("source=fixture"),"GET lost query encoding or hidden input: "+request);
                        Require(form.Viewport.Page.Document.TextContent().Contains("books & caf\u00e9"),"GET response does not show the submitted search.");
                    });
                    suite.Check("In-page POST search submits by pointer button through actual HTTP",delegate
                    {
                        Address(form,server.Url+"forms",false);Wait(delegate{return IsPath(form,"/forms");},"POST fixture");
                        ClickElement(form,"query-post");Wait(delegate{return form.Viewport.ActiveFormEditor is TextBox;},"POST editor activation");
                        Chord(Keys.ControlKey,Keys.A);Type("second search 123");ClickElement(form,"post-submit");Wait(delegate{return IsPath(form,"/post");},"POST button submission");
                        string request=server.Last("/post");Require(request.StartsWith("POST ") && request.Contains("q=second+search+123"),"POST request lost body or method: "+request);
                    });
                    suite.Check("Results can be searched again, then a visible result link opens by pointer",delegate
                    {
                        ClickElement(form,"query-again");Wait(delegate{return form.Viewport.ActiveFormEditor is TextBox;},"Results editor");
                        Chord(Keys.ControlKey,Keys.A);Type("third query");Press(Keys.Return);Wait(delegate{return IsPath(form,"/get") && server.Last("/get").Contains("q=third+query");},"Repeat search");
                        ClickElement(form,"result-link");Wait(delegate{return IsPath(form,"/two");},"Search result link");
                    });
                    suite.Check("Result with slow optional assets and a large document finishes while desktop input remains responsive",delegate
                    {
                        Address(form,server.Url+"navigation",false);Wait(delegate{return IsPath(form,"/navigation") && !Property<bool>(form,"IsNavigating");},"Navigation fixture");
                        using(var heartbeat=new UiHeartbeat())
                        {
                            Stopwatch load=Stopwatch.StartNew();ClickElement(form,"slow-assets-link");
                            Wait(delegate{return IsPath(form,"/slow-assets") && !Property<bool>(form,"IsNavigating");},"Slow-assets result completion");
                            Require(load.ElapsedMilliseconds<10000,"Optional resources kept the result hidden for more than10s.");
                            Require(form.Viewport.Layout!=null && form.Viewport.Layout.Items.Count>1000,"Large result did not produce its own populated layout.");
                            heartbeat.AssertResponsive("Slow-assets result",900);
                            suite.Lines.Add("Large result: "+load.ElapsedMilliseconds+" ms; UI ticks="+heartbeat.Ticks+"; longest heartbeat gap="+heartbeat.MaximumGap+" ms; paint items="+form.Viewport.Layout.Items.Count);
                        }
                    });
                    suite.Check("A stalled result times out, clears Loading and accepts the next native navigation",delegate
                    {
                        Address(form,server.Url+"navigation",false);Wait(delegate{return IsPath(form,"/navigation") && !Property<bool>(form,"IsNavigating");},"Timeout fixture");
                        int timeout=form.NavigationTimeoutMilliseconds;form.NavigationTimeoutMilliseconds=1200;
                        try
                        {
                            using(var heartbeat=new UiHeartbeat())
                            {
                                ClickElement(form,"stalled-link");Wait(delegate{return !Property<bool>(form,"IsNavigating");},"Stalled-result timeout");
                                Require(form.Viewport.Page!=null && !String.IsNullOrEmpty(form.Viewport.Page.Error),"Timeout did not expose a readable error page.");
                                Require(form.Viewport.Page.Document.TextContent().IndexOf("tim",StringComparison.OrdinalIgnoreCase)>=0,"Timeout error does not explain the time limit.");
                                heartbeat.AssertResponsive("Stalled-result timeout",900);
                            }
                        }
                        finally{form.NavigationTimeoutMilliseconds=timeout;}
                        Address(form,server.Url+"two",false);Wait(delegate{return IsPath(form,"/two") && !Property<bool>(form,"IsNavigating");},"Navigation after timeout");
                        Pump(200);Require(IsPath(form,"/two"),"Late stalled response replaced the recovered document.");
                    });
                    suite.Check("Native Escape cancels a pending result without leaving Loading stuck",delegate
                    {
                        Address(form,server.Url+"navigation",false);Wait(delegate{return IsPath(form,"/navigation") && !Property<bool>(form,"IsNavigating");},"Cancel fixture");
                        int requests=server.Count("/stalled");ClickElement(form,"stalled-link");Wait(delegate{return server.Count("/stalled")>requests && Property<bool>(form,"IsNavigating");},"Pending result request");
                        Press(Keys.Escape);Wait(delegate{return !Property<bool>(form,"IsNavigating");},"Escape cancellation");
                        Address(form,server.Url+"one",false);Wait(delegate{return IsPath(form,"/one") && !Property<bool>(form,"IsNavigating");},"Navigation after Escape");
                    });
                    suite.Check("Cancelling Back retains the displayed history position so the next Back does not skip a page",delegate
                    {
                        Address(form,server.Url+"one",false);Wait(delegate{return IsPath(form,"/one") && !Property<bool>(form,"IsNavigating");},"History page A");
                        Address(form,server.Url+"slow",false);Wait(delegate{return IsPath(form,"/slow") && !Property<bool>(form,"IsNavigating");},"History page B");
                        Address(form,server.Url+"two",false);Wait(delegate{return IsPath(form,"/two") && !Property<bool>(form,"IsNavigating");},"History page C");
                        int requests=server.Count("/slow");Click(Find(form,"Back"));Wait(delegate{return server.Count("/slow")>requests && Property<bool>(form,"IsNavigating");},"Pending Back to page B");
                        Press(Keys.Escape);Wait(delegate{return !Property<bool>(form,"IsNavigating");},"Cancel Back to page B");
                        Require(IsPath(form,"/two"),"Cancelling Back changed the displayed page before its response was ready.");
                        Click(Find(form,"Back"));Wait(delegate{return !Property<bool>(form,"IsNavigating");},"Second Back completion");
                        Require(IsPath(form,"/slow"),"The next Back skipped page B after the preceding Back was cancelled.");
                        Require(server.Count("/slow")>=requests+2,"The second Back did not retry the cancelled page B request.");
                    });
                    suite.Check("Native hover and keyboard focus expose link feedback, Enter navigates, and Back paints the visited link",delegate
                    {
                        Address(form,server.Url+"feedback",false);Wait(delegate{return IsPath(form,"/feedback") && !Property<bool>(form,"IsNavigating");},"Link feedback fixture");
                        Node link=ById(form.Viewport.Page.Document,"feedback-link");Require(link!=null,"Link feedback fixture is absent.");
                        Require(!form.Viewport.IsLinkVisited(link.Attr("href")),"Fresh feedback destination is already visited before its first activation.");
                        MoveToNode(form,link);Wait(delegate{return form.Viewport.HoveredLink==link;},"Native link hover");
                        Require(form.Viewport.Cursor==Cursors.Hand,"Hovered link does not expose a hand pointer.");
                        AssertIconPixels(form,Path.ChangeExtension(reportPath,"link-hover.png"));
                        Click(form.Viewport,new Point(5,20));Press(Keys.Tab);Wait(delegate{return form.Viewport.KeyboardFocusedLink==link;},"Keyboard link focus");
                        AssertIconPixels(form,Path.ChangeExtension(reportPath,"link-focus.png"));
                        Press(Keys.Return);Wait(delegate{return IsPath(form,"/feedback-destination") && !Property<bool>(form,"IsNavigating");},"Keyboard link Enter");
                        Click(Find(form,"Back"));Wait(delegate{return IsPath(form,"/feedback") && !Property<bool>(form,"IsNavigating");},"Visited link Back");
                        link=ById(form.Viewport.Page.Document,"feedback-link");Require(form.Viewport.IsLinkVisited(link.Attr("href")),"Successful keyboard navigation did not retain visited-link state.");
                        Move(form.Viewport,new Point(5,20));AssertNodeColor(form,link,ColorTranslator.FromHtml("#681da8"),"Visited link title");
                        AssertIconPixels(form,Path.ChangeExtension(reportPath,"link-visited.png"));
                    });
                    RunBrowserFeatures(form,server,suite);
                    RunAdvancedForms(form,server,suite);
                    suite.Check("Menu and window icons work with native pointer input at minimum width",delegate
                    {
                        form.Size=form.MinimumSize;Pump(350);AssertIconPixels(form,Path.ChangeExtension(reportPath,"minimum.png"));
                        Click(Find(form,"Menu"));Wait(delegate{return Field<ContextMenuStrip>(form,"options").Visible;},"Menu open");Press(Keys.Escape);Pump(100);
                        Click(Find(form,"Maximize"));Wait(delegate{return form.WindowState==FormWindowState.Maximized;},"Maximize icon");Pump(250);
                        AssertIconPixels(form,Path.ChangeExtension(reportPath,"maximized.png"));
                        Click(Find(form,"Maximize"));Wait(delegate{return form.WindowState==FormWindowState.Normal;},"Restore icon");
                    });
                }
            }
            catch(Exception ex){suite.Failed++;suite.Lines.Add("FAIL Audit setup: "+ex.ToString());}
            finally{if(form!=null && !form.IsDisposed){form.Close();form.Dispose();}}
            suite.Lines.Add("RESULT: "+suite.Passed+" passed, "+suite.Failed+" failed");File.WriteAllLines(reportPath,suite.Lines);return suite.Failed==0?0:1;
        }

        public static int RunLive(string reportPath)
        {
            var suite=new Suite {ReportPath=reportPath};BrowserForm form=null;int ready=0;
            suite.Diagnostic=delegate{return DiagnosticState(form);};
            suite.Lines.Add("Trace Browser live public-search native acceptance audit");suite.Lines.Add("UTC: "+DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss"));
            suite.Lines.Add("Actual SendInput; plain public queries; real provider result links and final target checked. No credentials or verification bypass.");
            try
            {
                form=new BrowserForm("trace:newtab");form.TopMost=true;form.ClientSize=new Size(1100,740);form.StartPosition=FormStartPosition.Manual;form.Location=new Point(30,30);
                form.PageReady+=delegate{ready++;};form.Show();form.Activate();SetForegroundWindow(form.Handle);Wait(delegate{return NewTab(form);},"Live audit new tab");
                suite.Check("Typed omnibox query displays real DuckDuckGo Lite search results",delegate
                {
                    int before=ready;Address(form,"example domain",false);WaitLive(delegate{return ready>before;},"Live omnibox search");AssertLiveResults(form,"example domain",suite);
                    AssertIconPixels(form,Path.ChangeExtension(reportPath,"omnibox.png"));
                });
                suite.Check("Native plus and center search field submit a second public query",delegate
                {
                    int count=Property<int>(form,"TabCount");Click(Find(form,"New tab"));Wait(delegate{return NewTab(form) && Property<int>(form,"TabCount")==count+1;},"Live second tab");
                    TextBox input=Field<NewTabSearchControl>(form,"newTabSearch").Input;Click(input);Type("iana reserved domains");int before=ready;Press(Keys.Return);WaitLive(delegate{return ready>before;},"Live center search");AssertLiveResults(form,"iana reserved domains",suite);
                    AssertIconPixels(form,Path.ChangeExtension(reportPath,"center.png"));
                });
                suite.Check("Real results-page search field can be edited and resubmitted",delegate
                {
                    Node query=QueryNode(form);Require(query!=null,"Provider's editable query field is absent");ClickNode(form,query);Wait(delegate{return form.Viewport.ActiveFormEditor is TextBox;},"Provider query editor");
                    Chord(Keys.ControlKey,Keys.A);Type("example domain");int before=ready;Press(Keys.Return);WaitLive(delegate{return ready>before;},"Provider form resubmission");AssertLiveResults(form,"example domain",suite);
                    suite.Lines.Add("Provider form final method: "+form.Viewport.Page.FinalRequestMethod);
                    AssertIconPixels(form,Path.ChangeExtension(reportPath,"inpage.png"));
                });
                suite.Check("Real search results use readable widths, a rounded query field and responsive layout at wide and narrow window sizes",delegate
                {
                    AssertSearchAppearance(form,false,suite);Node query=QueryNode(form);ClickNode(form,query);
                    Wait(delegate{return form.Viewport.ActiveFormEditor is TextBox && form.Viewport.ActiveFormEditor.Focused;},"Themed query field focus");
                    Require(form.Viewport.ActiveFormEditor.AccessibleName!="","Query editor has no accessible focus target.");
                    AssertIconPixels(form,Path.ChangeExtension(reportPath,"search-focus.png"));Press(Keys.Escape);
                    form.ClientSize=new Size(780,740);Pump(300);AssertSearchAppearance(form,true,suite);
                    AssertIconPixels(form,Path.ChangeExtension(reportPath,"search-narrow.png"));
                    form.ClientSize=new Size(1100,740);Pump(300);AssertSearchAppearance(form,false,suite);
                    AssertIconPixels(form,Path.ChangeExtension(reportPath,"search-wide.png"));
                });
                suite.Check("The real region filter remains editable and submits its selected value with the existing query",delegate
                {
                    Node region=null;foreach(Node node in form.Viewport.Page.Document.Descendants())if(node.Tag=="select" && node.Attr("name")=="kl"){region=node;break;}
                    Require(region!=null,"Provider region filter is absent.");string original=SelectValue(region);ClickNode(form,region);
                    Wait(delegate{return form.Viewport.ActiveFormEditor is ComboBox;},"Provider region editor");Press(Keys.Down);if(form.Viewport.ActiveFormEditor!=null)Press(Keys.Return);
                    Wait(delegate{return form.Viewport.ActiveFormEditor==null;},"Region filter commit");
                    string selected=SelectValue(region);Require(selected!="" && selected!=original,"Native selection did not change the provider region.");
                    Node query=QueryNode(form);ClickNode(form,query);Wait(delegate{return form.Viewport.ActiveFormEditor is TextBox;},"Filtered query editor");
                    int before=ready;Press(Keys.Return);WaitLive(delegate{return ready>before && !Property<bool>(form,"IsNavigating");},"Filtered provider form submission");AssertLiveResults(form,"example domain",suite);
                    Node returned=null;foreach(Node node in form.Viewport.Page.Document.Descendants())if(node.Tag=="select" && node.Attr("name")=="kl"){returned=node;break;}
                    Require(returned!=null && SelectValue(returned)==selected,"Provider did not retain the submitted region value.");
                    suite.Lines.Add("Provider filter: kl="+selected+" | final method="+form.Viewport.Page.FinalRequestMethod);
                    AssertIconPixels(form,Path.ChangeExtension(reportPath,"search-filter.png"));
                });
                suite.Check("Pointer click on a real public result loads its external target",delegate
                {
                    Node result=null;foreach(Node node in form.Viewport.Page.Document.Descendants())if(node.Tag=="a" && node.Attr("class").Contains("result-link") && ExampleHost(ResultHost(node.Attr("href")))){result=node;break;}
                    Require(result!=null,"No example.com result is available in this provider response");suite.Lines.Add("Clicked result: "+result.TextContent()+" | "+result.Attr("href"));
                    ClickNode(form,result);WaitLive(delegate{Uri uri;return form.Viewport.Page!=null && Uri.TryCreate(form.Viewport.Page.Url,UriKind.Absolute,out uri) && ExampleHost(uri.Host);},"External result page");
                    Require(String.IsNullOrEmpty(form.Viewport.Page.Error) && form.Viewport.Page.Document.TextContent().Contains("Example Domain"),"External result failed or has unexpected content");suite.Lines.Add("External target: "+form.Viewport.Page.Url+" | "+form.Viewport.Page.Title);
                    AssertIconPixels(form,Path.ChangeExtension(reportPath,"external.png"));
                    int before=ready;Click(Find(form,"Back"));WaitLive(delegate{return ready>before && !Property<bool>(form,"IsNavigating");},"Back to real search results");
                    AssertLiveResults(form,"example domain",suite);Node visited=null;foreach(Node node in form.Viewport.Page.Document.Descendants())if(node.Tag=="a" && node.Attr("class").Contains("result-link") && ExampleHost(ResultHost(node.Attr("href")))){visited=node;break;}
                    Require(visited!=null && form.Viewport.IsLinkVisited(visited.Attr("href")),"Result did not retain visited state after Back.");
                    MoveToNode(form,visited);Wait(delegate{return form.Viewport.HoveredLink==visited;},"Live result hover");AssertIconPixels(form,Path.ChangeExtension(reportPath,"search-hover.png"));
                    Move(form.Viewport,new Point(5,20));AssertNodeColor(form,visited,ColorTranslator.FromHtml("#681da8"),"Visited public result");
                    AssertIconPixels(form,Path.ChangeExtension(reportPath,"search-visited.png"));
                });
                suite.Check("A real Wikipedia result finishes rendering and clears Loading",delegate
                {
                    int before=ready;Address(form,"wikipedia cat",false);WaitLive(delegate{return ready>before && !Property<bool>(form,"IsNavigating");},"Wikipedia search");AssertLiveResults(form,"wikipedia cat",suite);
                    Node result=null;foreach(Node node in form.Viewport.Page.Document.Descendants())
                        if(node.Tag=="a" && node.Attr("class").Contains("result-link") && ResultHost(node.Attr("href"))=="en.wikipedia.org" && ResultTarget(node.Attr("href")).AbsolutePath=="/wiki/Cat"){result=node;break;}
                    Require(result!=null,"No en.wikipedia.org/wiki/Cat result is available in this provider response.");
                    suite.Lines.Add("Clicked large result: "+result.TextContent()+" | "+result.Attr("href"));
                    using(var heartbeat=new UiHeartbeat())
                    {
                        Stopwatch load=Stopwatch.StartNew();ClickNode(form,result);WaitLive(delegate
                        {
                            Uri uri;return !Property<bool>(form,"IsNavigating") && form.Viewport.Page!=null && Uri.TryCreate(form.Viewport.Page.Url,UriKind.Absolute,out uri) && uri.Host=="en.wikipedia.org" && uri.AbsolutePath=="/wiki/Cat";
                        },"Wikipedia result page");
                        Require(String.IsNullOrEmpty(form.Viewport.Page.Error),"Wikipedia result failed: "+form.Viewport.Page.Error);
                        Require(form.Viewport.Page.Title.IndexOf("Cat",StringComparison.OrdinalIgnoreCase)>=0 && form.Viewport.Page.Document.TextContent().Length>20000,"Wikipedia result has unexpected or incomplete content.");
                        Require(form.Viewport.Layout!=null && form.Viewport.Layout.Items.Count>1000,"Wikipedia produced no substantial owned layout.");
                        heartbeat.AssertResponsive("Wikipedia result",1500);
                        suite.Lines.Add("Wikipedia target: "+form.Viewport.Page.Url+" | "+form.Viewport.Page.Title+" | "+load.ElapsedMilliseconds+" ms | UI ticks="+heartbeat.Ticks+" | longest heartbeat gap="+heartbeat.MaximumGap+" ms | paint items="+form.Viewport.Layout.Items.Count);
                    }
                    AssertIconPixels(form,Path.ChangeExtension(reportPath,"wikipedia.png"));
                });
            }
            catch(Exception ex){suite.Failed++;suite.Lines.Add("FAIL Live audit setup: "+ex.ToString());}
            finally{if(form!=null && !form.IsDisposed){form.Close();form.Dispose();}}
            suite.Lines.Add("RESULT: "+suite.Passed+" passed, "+suite.Failed+" failed");File.WriteAllLines(reportPath,suite.Lines);return suite.Failed==0?0:1;
        }
        private static Node QueryNode(BrowserForm form){foreach(Node node in form.Viewport.Page.Document.Descendants())if(node.Tag=="input" && node.Attr("name")=="q" && FormInteraction.IsEditable(node))return node;return null;}
        private static string DiagnosticState(BrowserForm form)
        {
            if(form==null)return "form=null";if(form.IsDisposed)return "form=disposed";
            LoadedPage page=form.Viewport.Page;var state=new StringBuilder();
            state.Append("URL=").Append(page==null?"null":page.Url).Append(" | Error=").Append(page==null?"null":page.Error??"").Append(" | IsNavigating=").Append(form.IsNavigating)
                .Append(" | Tabs=").Append(form.TabCount).Append(" | Active=").Append(form.ActiveTabIndex).Append(" | Caption=").Append(form.Text)
                .Append(" | Address=").Append(Field<TextBox>(form,"address").Text).Append(" | Status=").Append(Field<Label>(form,"status").Text).Append(" | LastPointer=").Append(lastPointer);
            int index=0;foreach(BrowserTab tab in Field<List<BrowserTab>>(form,"tabs"))
                state.Append(" | Tab").Append(index++).Append("[url=").Append(tab.Page==null?"null":tab.Page.Url).Append(",error=").Append(tab.Page==null?"null":tab.Page.Error??"")
                    .Append(",loading=").Append(tab.Loading).Append(",generation=").Append(tab.Generation).Append(",stage=").Append(tab.LoadingStage).Append(",pending=").Append(tab.PendingUrl)
                    .Append(",cancelled=").Append(tab.Cancellation!=null && tab.Cancellation.IsCancellationRequested).Append("]");
            return state.ToString();
        }
        private static Node ById(Node document,string id){foreach(Node node in document.Descendants())if(node.Attr("id")==id)return node;return null;}
        private static string SelectValue(Node select){Node option=FormInteraction.SelectedOption(select);return option==null ? "" : option.Attributes.ContainsKey("value") ? option.Attr("value") : option.TextContent();}
        private static void AssertSearchAppearance(BrowserForm form,bool narrow,Suite suite)
        {
            Require(SearchTheme.IsApplied(form.Viewport.Page),"Public result page did not receive the search theme.");
            Require(form.Viewport.Layout!=null && form.Viewport.Styles!=null,"Search theme has no owned layout.");
            LayoutBox body=null;foreach(LayoutBox box in form.Viewport.Layout.Boxes)if(box.Node.Tag=="body"){body=box;break;}
            Require(body!=null && body.Content.Width<=760 && body.Content.Width>=400,"Search content column has an unexpected width: "+(body==null ? "missing" : body.Content.Width.ToString()));
            Require(body.Bounds.Left>=0 && body.Bounds.Right<=form.Viewport.ViewWidth+1,"The search column exceeds the visible viewport.");
            Node query=QueryNode(form);Require(query!=null,"Themed query field is missing.");bool rounded=false;
            foreach(DisplayItem item in form.Viewport.Layout.Items)if(item.Node==query && (item.Kind=="roundrect" || item.Kind=="roundborder") && item.Radius>=14)rounded=true;
            Require(rounded,"The query field has no rounded shape in the owned display list.");
            int titles=0,visible=0;
            foreach(Node node in form.Viewport.Page.Document.Descendants())if(node.Tag=="a" && node.Attr("class").Contains("result-link"))
            {
                ComputedStyle style;Require(form.Viewport.Styles.TryGetValue(node,out style),"Result title has no computed style.");
                Require(style.FontSize>=19 && style.FontSize<=24,"Result title typography is not in the intended readable range.");
                Require(!style.Get("text-decoration").Contains("underline"),"Result titles are permanently underlined before hover.");titles++;
                foreach(DisplayItem item in form.Viewport.Layout.Items)if(item.Kind=="text" && BelongsTo(item.Node,node) && item.Bounds.Bottom>=form.Viewport.ScrollPosition && item.Bounds.Top<form.Viewport.ScrollPosition+form.Viewport.Height)
                {
                    RectangleF bounds=item.Clip.HasValue ? RectangleF.Intersect(item.Bounds,item.Clip.Value) : item.Bounds;
                    Require(bounds.Left>=-.5f && bounds.Right<=form.Viewport.ViewWidth+1,"Visible result text overflows horizontally after responsive reflow: "+item.Text);visible++;
                }
            }
            Require(titles>=3 && visible>=1,"The themed page has no visible real result titles.");
            suite.Lines.Add("Search appearance: "+(narrow?"narrow":"wide")+" | viewport="+form.Viewport.ViewWidth+" | column="+body.Content.Width+" | result titles="+titles+" | rounded query=True");
        }
        private static bool BelongsTo(Node child,Node ancestor){for(Node node=child;node!=null;node=node.Parent)if(node==ancestor)return true;return false;}
        private static void AssertLiveResults(BrowserForm form,string query,Suite suite)
        {
            Require(String.IsNullOrEmpty(form.Viewport.Page.Error),"Live provider load failed: "+form.Viewport.Page.Error);Node field=QueryNode(form);Require(field!=null && field.Attr("value")==query,"Provider did not return the submitted query.");
            int count=0;foreach(Node node in form.Viewport.Page.Document.Descendants())if(node.Tag=="a" && node.Attr("class").Contains("result-link") && ResultHost(node.Attr("href"))!="")count++;
            Require(count>=3,"Provider response has fewer than three real external result links (possibly a challenge or error).");
            suite.Lines.Add("Live results: query="+query+" | title="+form.Viewport.Page.Title+" | links="+count+" | final="+form.Viewport.Page.Url);
        }
        private static string ResultHost(string href)
        {
            try{Uri uri=ResultTarget(href);return uri.Host.EndsWith("duckduckgo.com")?"":uri.Host;}catch{return "";}
        }
        private static Uri ResultTarget(string href){Uri uri=new Uri(href.StartsWith("//")?"https:"+href:href);if(uri.Host.EndsWith("duckduckgo.com"))foreach(string part in uri.Query.TrimStart('?').Split('&'))if(part.StartsWith("uddg="))uri=new Uri(Uri.UnescapeDataString(part.Substring(5)));return uri;}
        private static bool ExampleHost(string host){return host=="example.com" || host=="www.example.com";}

        private static void Address(BrowserForm form,string value,bool button)
        {
            Click(Field<TextBox>(form,"address"));Chord(Keys.ControlKey,Keys.A);Type(value);
            if(button)Click(Find(form,"Go"));else Press(Keys.Return);
        }
        private static void ClickElement(BrowserForm form,string id)
        {
            Node node=null;foreach(Node candidate in form.Viewport.Page.Document.Descendants())if(candidate.Attr("id")==id){node=candidate;break;}Require(node!=null,"No node for #"+id);ClickNode(form,node);
        }
        private static void ClickNode(BrowserForm form,Node node)
        {
            LayoutBox target=null;foreach(LayoutBox box in form.Viewport.Layout.Boxes)if(box.Node==node){target=box;break;}
            if(node.Tag=="a")foreach(DisplayItem item in form.Viewport.Layout.Items)
                if((item.Kind=="text" || item.Kind=="image") && item.Href!=null && BelongsTo(item.Node,node))
                {target=new LayoutBox {Bounds=item.Clip.HasValue ? RectangleF.Intersect(item.Bounds,item.Clip.Value) : item.Bounds,Node=node};if(target.Bounds.Width>0 && target.Bounds.Height>0)break;}
            if(target==null && node.Tag=="a")foreach(DisplayItem item in form.Viewport.Layout.Items)if(item.Href==node.Attr("href")){target=new LayoutBox{Bounds=item.Bounds,Node=node};break;}
            Require(target!=null,"No rendered box for "+node);
            RectangleF visible=form.Viewport.DocumentToClient(target.Bounds);
            if(visible.Top<0 || visible.Top+Math.Min(visible.Height,40)>form.Viewport.ClientContentRectangle.Height)
            {
                // Focus a margin, then scroll with actual keys rather than mutating geometry.
                Click(form.Viewport,new Point(5,20));Press(Keys.Home);Pump(100);
                for(int i=0;i<100 && target.Bounds.Top-form.Viewport.ScrollPosition>form.Viewport.ViewHeight-50;i++)Press(Keys.PageDown);
            }
            visible=form.Viewport.DocumentToClient(target.Bounds);
            var point=new Point((int)(visible.Left+Math.Min(visible.Width/2,80)),(int)(visible.Top+visible.Height/2));
            Require(form.Viewport.ClientContentRectangle.Contains(point),"Element is outside visible viewport: "+node);Click(form.Viewport,point);
        }
        private static void MoveToNode(BrowserForm form,Node node)
        {
            DisplayItem target=null;foreach(DisplayItem item in form.Viewport.Layout.Items)if(item.Kind=="text" && BelongsTo(item.Node,node)){target=item;break;}
            Require(target!=null,"No rendered text exists for hover target "+node);
            if(target.Bounds.Top-form.Viewport.ScrollPosition<0 || target.Bounds.Bottom-form.Viewport.ScrollPosition>form.Viewport.Height)
            {
                Click(form.Viewport,new Point(5,20));Press(Keys.Home);
                for(int i=0;i<100 && target.Bounds.Top-form.Viewport.ScrollPosition>form.Viewport.Height-50;i++)Press(Keys.PageDown);
            }
            Move(form.Viewport,new Point((int)(target.Bounds.Left+Math.Min(target.Bounds.Width/2,25)),(int)(target.Bounds.Top+target.Bounds.Height/2-form.Viewport.ScrollPosition)));
        }
        private static void Move(Control control,Point client)
        {
            Point point=control.PointToScreen(client);IntPtr hit=WindowFromPoint(point);Require(hit==control.Handle || IsChild(control.Handle,hit),"Native hover target is covered.");
            Require(SetCursorPos(point.X,point.Y),"SetCursorPos could not reach the native hover target.");Pump(100);
        }
        private static void AssertNodeColor(BrowserForm form,Node node,Color expected,string name)
        {
            RectangleF text=RectangleF.Empty;foreach(DisplayItem item in form.Viewport.Layout.Items)if(item.Kind=="text" && BelongsTo(item.Node,node))text=text.IsEmpty ? item.Bounds : RectangleF.Union(text,item.Bounds);
            Require(!text.IsEmpty,"No painted text exists for "+name);text.Inflate(3,3);text.Offset(0,-form.Viewport.ScrollPosition);
            Require(text.Top>=0 && text.Bottom<form.Viewport.Height,"Color assertion target is outside the visible page.");
            NativeRect rect;Require(DwmGetWindowAttribute(form.Handle,9,out rect,Marshal.SizeOf(typeof(NativeRect)))==0,"Cannot read physical window bounds for text color.");
            using(var screenshot=new Bitmap(rect.Right-rect.Left,rect.Bottom-rect.Top))using(var graphics=Graphics.FromImage(screenshot))
            {
                graphics.CopyFromScreen(new Point(rect.Left,rect.Top),Point.Empty,screenshot.Size);
                Point offset=form.PointToClient(form.Viewport.PointToScreen(Point.Empty));float sx=screenshot.Width/(float)form.Width,sy=screenshot.Height/(float)form.Height;
                var area=Rectangle.Intersect(new Rectangle((int)((offset.X+text.Left)*sx),(int)((offset.Y+text.Top)*sy),Math.Max(1,(int)(text.Width*sx)),Math.Max(1,(int)(text.Height*sy))),new Rectangle(Point.Empty,screenshot.Size));
                int matching=0;for(int y=area.Top;y<area.Bottom;y++)for(int x=area.Left;x<area.Right;x++)
                {Color pixel=screenshot.GetPixel(x,y);if(Math.Abs(pixel.R-expected.R)<35 && Math.Abs(pixel.G-expected.G)<35 && Math.Abs(pixel.B-expected.B)<35)matching++;}
                Require(matching>=6,name+" did not paint its expected color on the actual desktop ("+matching+" matching pixels).");
            }
        }
        private static bool IsPath(BrowserForm f,string path){Uri u;return f.Viewport.Page!=null && Uri.TryCreate(f.Viewport.Page.Url,UriKind.Absolute,out u) && u.AbsolutePath==path && String.IsNullOrEmpty(f.Viewport.Page.Error);}
        private static bool NewTab(BrowserForm f){return f.Viewport.Page!=null && f.Viewport.Page.Url.EndsWith("/newtab.html",StringComparison.OrdinalIgnoreCase);}
        private static T Field<T>(object target,string name){FieldInfo field=target.GetType().GetField(name,BindingFlags.Instance|BindingFlags.NonPublic);Require(field!=null,"Missing field "+name);return (T)field.GetValue(target);}
        private static T Property<T>(object target,string name){PropertyInfo property=target.GetType().GetProperty(name);Require(property!=null,"Missing property "+name);return (T)property.GetValue(target,null);}
        private static Control Tab(BrowserForm form,int index){object strip=Field<ChromeTabStrip>(form,"tabStrip");MethodInfo method=strip.GetType().GetMethod("TabAt");Require(method!=null,"TabAt API is absent");Control tab=method.Invoke(strip,new object[]{index}) as Control;Require(tab!=null,"Tab is absent");return tab;}
        private static Control Find(Control root,string name){if(root.AccessibleName==name)return root;foreach(Control child in root.Controls){Control found=Find(child,name);if(found!=null)return found;}return null;}
        private static void AssertPointerTarget(Control control){Require(control!=null && control.Visible && control.Enabled,"Pointer target is missing, hidden or disabled");Point p=control.PointToScreen(new Point(control.Width/2,control.Height/2));IntPtr hit=WindowFromPoint(p);Require(hit==control.Handle || IsChild(control.Handle,hit),"Pointer target is covered: "+control.AccessibleName);}
        private static void Click(Control control){Require(control!=null,"Pointer target is missing");Click(control,new Point(control.Width/2,control.Height/2));}
        private static void Click(Control control,Point client)
        {
            Require(control!=null && control.Visible && control.Enabled,"Pointer target is unavailable");Point p=control.PointToScreen(client);IntPtr hit=WindowFromPoint(p);
            Require(hit==control.Handle || IsChild(control.Handle,hit),"Pointer target is covered: "+control.AccessibleName);
            Require(SetCursorPos(p.X,p.Y),"Cannot position the native pointer for "+control.AccessibleName);
            Point actual=Cursor.Position;IntPtr actualHit=WindowFromPoint(actual);
            lastPointer="target="+(control.AccessibleName??control.GetType().Name)+" expected="+p+" actual="+actual+" targetHwnd="+control.Handle+" actualHwnd="+actualHit;
            Require(actual==p && (actualHit==control.Handle || IsChild(control.Handle,actualHit)),"Native pointer changed before click: "+lastPointer);
            // No message-pump gap between positioning and the atomic pair. A real
            // desktop user can move the cursor while Pump runs; injecting down/up
            // together prevents an unrelated motion from splitting this click.
            Send(new Input{Type=0,Data=new InputData{Mouse=new MouseInput{Flags=2}}},new Input{Type=0,Data=new InputData{Mouse=new MouseInput{Flags=4}}});Pump(100);
        }
        private static void Send(params Input[] inputs){uint sent=SendInput((uint)inputs.Length,inputs,Marshal.SizeOf(typeof(Input)));Require(sent==inputs.Length,"Native SendInput was denied (error "+Marshal.GetLastWin32Error()+"). Run the audit on the interactive desktop.");}
        private static void Key(Keys key,bool up){Send(new Input{Type=1,Data=new InputData{Key=new KeyInput{VirtualKey=(ushort)key,Flags=up?2u:0u}}});}
        private static void Press(Keys key){Key(key,false);Key(key,true);Pump(60);}
        private static void Chord(Keys modifier,Keys key){Key(modifier,false);try{Key(key,false);Key(key,true);}finally{Key(modifier,true);}Pump(80);}
        private static void RawType(string text){foreach(char c in text){Send(new Input{Type=1,Data=new InputData{Key=new KeyInput{Scan=c,Flags=4}}});Send(new Input{Type=1,Data=new InputData{Key=new KeyInput{Scan=c,Flags=6}}});}}
        private static void Type(string text){RawType(text);Pump(120);}
        private static void AssertIconPixels(BrowserForm form,string path)
        {
            NativeRect rect;Require(DwmGetWindowAttribute(form.Handle,9,out rect,Marshal.SizeOf(typeof(NativeRect)))==0,"Cannot read physical window bounds");
            using(var screenshot=new Bitmap(rect.Right-rect.Left,rect.Bottom-rect.Top))using(var g=Graphics.FromImage(screenshot))
            {
                g.CopyFromScreen(new Point(rect.Left,rect.Top),Point.Empty,screenshot.Size);screenshot.Save(path);
                float scaleX=screenshot.Width/(float)form.Width,scaleY=screenshot.Height/(float)form.Height;
                foreach(Control control in AllControls(form))
                {
                    if(!(control is ChromeIconButton) || !control.Visible)continue;
                    Point logical=form.PointToClient(control.PointToScreen(Point.Empty));Rectangle area=new Rectangle((int)(logical.X*scaleX),(int)(logical.Y*scaleY),Math.Max(1,(int)(control.Width*scaleX)),Math.Max(1,(int)(control.Height*scaleY)));
                    Require(area.Left>=0 && area.Top>=0 && area.Right<=screenshot.Width && area.Bottom<=screenshot.Height,"Icon lies outside visible window: "+control.AccessibleName);
                    int black=0;for(int y=area.Top;y<area.Bottom;y++)for(int x=area.Left;x<area.Right;x++){Color p=screenshot.GetPixel(x,y);if(p.R<18 && p.G<18 && p.B<18)black++;}
                    Require(black<area.Width*area.Height*.025,"Black/corrupted native icon background: "+control.AccessibleName+" ("+black+" dark pixels)");
                }
            }
        }
        private static IEnumerable<Control> AllControls(Control root){foreach(Control c in root.Controls){yield return c;foreach(Control child in AllControls(c))yield return child;}}
        private static void Wait(Func<bool> predicate,string name){var timer=Stopwatch.StartNew();while(!predicate()){Require(timer.ElapsedMilliseconds<10000,name+" timed out");Pump(10);}}
        private static void WaitLive(Func<bool> predicate,string name){var timer=Stopwatch.StartNew();while(!predicate()){Require(timer.ElapsedMilliseconds<30000,name+" timed out after30s");Pump(10);}}
        private static void Pump(int milliseconds){var timer=Stopwatch.StartNew();do{Application.DoEvents();Thread.Sleep(10);}while(timer.ElapsedMilliseconds<milliseconds);}
        private static void Require(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}

        private sealed class UiHeartbeat:IDisposable
        {
            private readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer();private readonly Stopwatch clock=Stopwatch.StartNew();private long last;
            public int Ticks;public long MaximumGap;
            public UiHeartbeat(){timer.Interval=25;timer.Tick+=delegate{long now=clock.ElapsedMilliseconds;MaximumGap=Math.Max(MaximumGap,now-last);last=now;Ticks++;};timer.Start();}
            public void AssertResponsive(string name,int maximumGap){Pump(40);Require(Ticks>=2,name+" never serviced the desktop heartbeat.");Require(MaximumGap<maximumGap,name+" blocked the UI message pump for "+MaximumGap+" ms.");}
            public void Dispose(){timer.Stop();timer.Dispose();}
        }

        private sealed class FixtureServer:IDisposable
        {
            private readonly TcpListener listener;private readonly Thread thread;private volatile bool stopped;private readonly List<string> requests=new List<string>();
            public string Url;
            public FixtureServer(){listener=new TcpListener(IPAddress.Loopback,0);listener.Start();Url="http://127.0.0.1:"+((IPEndPoint)listener.LocalEndpoint).Port+"/";thread=new Thread(Loop){IsBackground=true};thread.Start();}
            public int Count(string path){lock(requests){int result=0;foreach(string item in requests)if(Matches(item,path))result++;return result;}}
            public string Last(string path){lock(requests){for(int i=requests.Count-1;i>=0;i--)if(Matches(requests[i],path))return requests[i];return "";}}
            private static bool Matches(string request,string path){return request.Contains(" "+path+" ") || request.Contains(" "+path+"?");}
            private void Loop(){while(!stopped){try{TcpClient client=listener.AcceptTcpClient();ThreadPool.QueueUserWorkItem(delegate{try{using(client){client.ReceiveTimeout=5000;using(NetworkStream stream=client.GetStream())Serve(stream);}}catch(Exception){}});}catch(Exception){if(stopped)return;}}}
            private void Serve(NetworkStream stream)
            {
                var header=new List<byte>();int value;while(header.Count<65536 && (value=stream.ReadByte())>=0){header.Add((byte)value);int n=header.Count;if(n>=4 && header[n-4]==13 && header[n-3]==10 && header[n-2]==13 && header[n-1]==10)break;}
                string headers=Encoding.ASCII.GetString(header.ToArray());string[] lines=headers.Split(new[]{"\r\n"},StringSplitOptions.None);if(lines.Length==0)return;
                string[] first=lines[0].Split(' ');if(first.Length<2)return;int length=0;foreach(string line in lines)if(line.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase))Int32.TryParse(line.Substring(15).Trim(),out length);
                byte[] body=new byte[Math.Min(Math.Max(length,0),65536)];int got=0;while(got<body.Length){int n=stream.Read(body,got,body.Length-got);if(n<=0)break;got+=n;}
                string data=Encoding.UTF8.GetString(body,0,got);lock(requests)requests.Add(lines[0]+"\n"+data);
                Uri uri=new Uri(Url.TrimEnd('/')+first[1]);if(uri.AbsolutePath=="/slow")Thread.Sleep(1200);if(uri.AbsolutePath=="/stalled")Thread.Sleep(5000);
                if(uri.AbsolutePath.StartsWith("/optional-")){Thread.Sleep(3000);Respond(stream,"text/css",".optional{color:#345}");return;}
                string query=first[0]=="POST"?data:uri.Query.TrimStart('?');string submitted="";
                foreach(string pair in query.Split('&'))if(pair.StartsWith("q="))submitted=Uri.UnescapeDataString(pair.Substring(2).Replace('+',' '));
                string html="<!doctype html><html><head><meta charset='utf-8'><title>Native audit "+uri.AbsolutePath+"</title><style>body{font-family:Arial;margin:24px;font-size:18px} input{display:inline-block;width:290px;height:30px;padding:6px;margin:10px} button{padding:8px;margin:10px} .spacer{height:1400px}</style></head><body>";
                string extraForm=ExtraFormHtml(uri.AbsolutePath),extraBrowser=ExtraBrowserHtml(uri.AbsolutePath,submitted);
                if(extraForm!=null)html+=extraForm;else if(extraBrowser!=null)html+=extraBrowser;
                else if(uri.AbsolutePath=="/navigation")html+="<h1>Navigation regression fixture</h1><p><a id='slow-assets-link' href='/slow-assets'>Large result with delayed resources</a></p><p><a id='stalled-link' href='/stalled'>Stalled destination result</a></p>";
                else if(uri.AbsolutePath=="/feedback")html+="<style>a{color:#1a0dab;text-decoration:none;font-size:20px}</style><h1>Link feedback fixture</h1><p><a id='feedback-link' href='/feedback-destination'>Native hover and keyboard navigation result</a></p>";
                else if(uri.AbsolutePath=="/slow-assets")
                {
                    var content=new StringBuilder("<h1>Large usable result</h1>");for(int i=0;i<16;i++)content.Append("<link rel='stylesheet' href='/optional-"+i+".css'>");
                    content.Append("<style>");for(int i=0;i<160;i++)content.Append(".group"+i+" p{margin:4px;color:#243447}");content.Append("</style>");
                    for(int i=0;i<1200;i++)content.Append("<div class='group"+(i%160)+"'><p>Paragraph "+i+". This is independently measured and laid out browser text.</p></div>");
                    for(int i=0;i<16;i++)content.Append("<img width='48' height='32' src='/optional-image-"+i+"'>");html+=content.ToString();
                }
                else if(uri.AbsolutePath=="/forms")html+="<h1>Search forms</h1><form action='/get' method='get'><input id='query-get' name='q' value='initial'><input type='hidden' name='source' value='fixture'><button type='submit'>Search GET</button></form><form action='/post' method='post'><input id='query-post' name='q' value='initial'><button id='post-submit' type='submit'>Search POST</button></form>";
                else if(uri.AbsolutePath=="/get" || uri.AbsolutePath=="/post")html+="<h1>Results for "+WebUtility.HtmlEncode(submitted)+"</h1><form action='/get' method='get'><input id='query-again' name='q' value='"+WebUtility.HtmlEncode(submitted)+"'><button type='submit'>Search again</button></form><p><a id='result-link' href='/two'>Open result page</a></p>";
                else html+="<h1>Page "+uri.AbsolutePath+"</h1><p>Native input audit fixture.</p><a href='/forms'>Search forms</a><div class='spacer'>Scroll testing area</div><p>Bottom of page</p>";
                html+="</body></html>";Respond(stream,"text/html; charset=utf-8",html);
            }
            private static void Respond(NetworkStream stream,string type,string text){byte[] response=Encoding.UTF8.GetBytes(text);byte[] prefix=Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: "+type+"\r\nContent-Length: "+response.Length+"\r\nConnection: close\r\n\r\n");stream.Write(prefix,0,prefix.Length);stream.Write(response,0,response.Length);}
            public void Dispose(){stopped=true;listener.Stop();thread.Join(1000);}
        }
    }
}
