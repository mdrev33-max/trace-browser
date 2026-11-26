using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TraceBrowser
{
    public sealed partial class BrowserForm : Form
    {
        private readonly PageLoader loader = new PageLoader();
        private NavigationHistory history = new NavigationHistory();
        private readonly List<BrowserTab> tabs = new List<BrowserTab>();
        private BrowserTab activeTab;
        private long tabActivity;
        private readonly TextBox address = new TextBox();
        private readonly Button back = new ChromeIconButton("back","Back"), forward = new ChromeIconButton("forward","Next"), reload = new ChromeIconButton("reload","Reload");
        private readonly Label status = new Label();
        private readonly Panel compatibilityBar = new Panel();
        private readonly Label compatibilityText = new Label();
        private readonly Button htmlSearchButton = new Button();
        private readonly SplitContainer split = new SplitContainer();
        private readonly TreeView tree = new TreeView();
        private readonly TextBox details = new TextBox(), source = new TextBox(), network = new TextBox();
        private readonly Dictionary<Node,TreeNode> treeNodes = new Dictionary<Node,TreeNode>();
        private CancellationTokenSource cancellation;
        private int generation;
        private bool closed;
        private LoadedPage current;
        private HistoryEntry displayedEntry;
        private ChromeTabStrip tabStrip;
        private OmniboxPanel omnibox;
        private readonly NewTabSearchControl newTabSearch=new NewTabSearchControl();
        private readonly System.Windows.Forms.Timer noticeTimer=new System.Windows.Forms.Timer();
        private readonly System.Windows.Forms.Timer navigationTimer=new System.Windows.Forms.Timer();
        private ChromeIconButton maximizeButton;
        private ContextMenuStrip options;
        private SearchEngine searchEngine=SearchEngine.DuckDuckGoLite;
        private bool navigating;
        public const string BuildLabel="Chrome Search v9.1";
        public static bool IsAuditMode;
        public bool IsNavigating { get { return navigating; } }
        public int NavigationTimeoutMilliseconds { get; set; }
        public SearchEngine ActiveSearchEngine { get { return searchEngine; } }
        public string LastSubmittedQuery { get; private set; }
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr handle,int message,IntPtr parameter,string text);
        private readonly ToolTip tooltips=new ToolTip();
        public readonly PageViewport Viewport = new PageViewport();
        public event Action PageReady;
        public BrowserForm(string initialUrl)
        {
            NavigationTimeoutMilliseconds=30000;
            navigationTimer.Interval=100;navigationTimer.Tick+=delegate{CheckNavigationDeadlines();};navigationTimer.Start();
            Rectangle workingArea=Screen.FromPoint(Cursor.Position).WorkingArea;
            Text = "Trace Browser - "+BuildLabel; FormBorderStyle=FormBorderStyle.None;
            MinimumSize = new Size(Math.Min(820,workingArea.Width),Math.Min(560,workingArea.Height));
            ClientSize = new Size(Math.Max(MinimumSize.Width,Math.Min(1220,workingArea.Width-24)),Math.Max(MinimumSize.Height,Math.Min(840,workingArea.Height-24)));
            StartPosition = FormStartPosition.Manual; Location=new Point(workingArea.Left+(workingArea.Width-Width)/2,workingArea.Top+(workingArea.Height-Height)/2); BackColor = Color.White;
            Font = new Font("Segoe UI",10); KeyPreview = true; MaximizedBounds=workingArea;
            var header = new Panel { Size=new Size(ClientSize.Width,88), Dock=DockStyle.Top, Height=88, BackColor=ChromeTheme.Toolbar };
            tabStrip=new ChromeTabStrip { Size=new Size(ClientSize.Width,40),Dock=DockStyle.Top };
            tabStrip.TabSelected += SelectTab; tabStrip.TabClosed += CloseTab; tabStrip.NewTabRequested += delegate { CreateTab("trace:newtab"); };
            
            var minimize=Icon("minimize","Minimize",new Point(ClientSize.Width-138,0),Color.Transparent);minimize.Size=new Size(46,40);minimize.Anchor=AnchorStyles.Top|AnchorStyles.Right;minimize.Click+=delegate{WindowState=FormWindowState.Minimized;};tabStrip.Controls.Add(minimize);
            maximizeButton=Icon("maximize","Maximize",new Point(ClientSize.Width-92,0),Color.Transparent);maximizeButton.Size=new Size(46,40);maximizeButton.Anchor=AnchorStyles.Top|AnchorStyles.Right;maximizeButton.Click+=delegate{ToggleMaximize();};tabStrip.Controls.Add(maximizeButton);
            var close=Icon("close","Close",new Point(ClientSize.Width-46,0),Color.Transparent);close.Size=new Size(46,40);close.Anchor=AnchorStyles.Top|AnchorStyles.Right;close.Click+=delegate{Close();};tabStrip.Controls.Add(close);
            var toolbar=new Panel {Size=new Size(ClientSize.Width,48),Dock=DockStyle.Fill,BackColor=ChromeTheme.Toolbar};
            ConfigureButton(back,"Back",4,7,34); ConfigureButton(forward,"Next",42,7,34); ConfigureButton(reload,"Reload",80,7,34);
            back.Click += delegate { GoBack(); }; forward.Click += delegate { GoForward(); }; reload.Click += delegate { if(navigating)StopNavigation();else Reload(); };
            toolbar.Controls.Add(back);toolbar.Controls.Add(forward);toolbar.Controls.Add(reload);
            var home=Icon("home","Home",new Point(118,7),Color.Transparent);home.Click+=delegate{Navigate("trace:newtab",true,-1);};toolbar.Controls.Add(home);
            omnibox=new OmniboxPanel {Size=new Size(ClientSize.Width-250,38),Location=new Point(159,5),Anchor=AnchorStyles.Top|AnchorStyles.Left|AnchorStyles.Right};
            var site=Icon("site","Page information",new Point(5,4),Color.Transparent);site.Size=new Size(30,30);site.Click+=delegate{ShowNotice("Trace Browser uses its own HTML/CSS renderer. HTTPS certificate checks use Windows TLS.");};omnibox.Controls.Add(site);
            address.Location=new Point(43,9);address.Width=omnibox.Width-84;address.Anchor=AnchorStyles.Top|AnchorStyles.Left|AnchorStyles.Right;
            address.BorderStyle=BorderStyle.None;address.Font=new Font("Segoe UI",10.5f);address.BackColor=ChromeTheme.Omnibox;address.ForeColor=ChromeTheme.Ink;address.AccessibleName="Search or type a URL";
            address.Enter+=delegate{omnibox.HasFocus=true;address.BackColor=Color.White;omnibox.Invalidate(true);};
            address.Leave+=delegate{omnibox.HasFocus=false;address.BackColor=ChromeTheme.Omnibox;omnibox.Invalidate(true);};
            address.KeyDown+=delegate(object sender,KeyEventArgs e){if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;SubmitAddress(address.Text);}else if(e.KeyCode==Keys.Escape){address.Text=current==null || IsNewTab(current.Url) ? "" : current.Url;Viewport.Focus();}};
            omnibox.Controls.Add(address);
            address.HandleCreated+=delegate{UpdateSearchPrompt();};
            var go=Icon("go","Go",new Point(omnibox.Width-37,4),Color.Transparent);go.Size=new Size(30,30);go.Anchor=AnchorStyles.Top|AnchorStyles.Right;go.Click+=delegate{SubmitAddress(address.Text);};omnibox.Controls.Add(go);toolbar.Controls.Add(omnibox);
            var profile=Icon("profile","Profile",new Point(ClientSize.Width-81,7),Color.Transparent);profile.Anchor=AnchorStyles.Top|AnchorStyles.Right;profile.Click+=delegate{ShowNotice("Trace Browser \u00b7 Maximus Drevniok \u00b7 "+BuildLabel);};toolbar.Controls.Add(profile);
            var menu=Icon("menu","Menu",new Point(ClientSize.Width-43,7),Color.Transparent);menu.Anchor=AnchorStyles.Top|AnchorStyles.Right;
            options=new ContextMenuStrip {Font=new Font("Segoe UI",10),ShowImageMargin=false,Padding=new Padding(6),AccessibleName="Browser menu"};
            options.Items.Add(new ToolStripMenuItem("New tab",null,delegate{CreateTab("trace:newtab");}){ShortcutKeyDisplayString="Ctrl+T"});
            options.Items.Add(new ToolStripMenuItem("Reload",null,delegate{Reload();}){ShortcutKeyDisplayString="Ctrl+R"});
            options.Items.Add(new ToolStripSeparator());
            var providers=new ToolStripMenuItem("Search engine");
            var htmlProvider=providers.DropDownItems.Add("DuckDuckGo Lite",null,delegate{SetSearchEngine(SearchEngine.DuckDuckGoLite);});
            var googleProvider=providers.DropDownItems.Add("Google",null,delegate{SetSearchEngine(SearchEngine.Google);});
            options.Items.Add(providers);
            options.Opening+=delegate{((ToolStripMenuItem)htmlProvider).Checked=searchEngine==SearchEngine.DuckDuckGoLite;((ToolStripMenuItem)googleProvider).Checked=searchEngine==SearchEngine.Google;};
            options.Items.Add(new ToolStripMenuItem("Inspect page",null,delegate{ToggleInspector(!split.Panel2Collapsed);}){ShortcutKeyDisplayString="F12"});
            options.Items.Add("Browser demo",null,delegate{Navigate("trace:welcome",true,-1);});
            options.Items.Add("Search layout test",null,delegate{Navigate("trace:results",true,-1);});
            options.Items.Add(new ToolStripSeparator());
            options.Items.Add("About Trace Browser",null,delegate{Navigate("trace:about",true,-1);});
            options.Items.Add("Trace Browser \u00b7 "+BuildLabel).Enabled=false;
            options.Items.Add("Exit",null,delegate{Close();});
            menu.Click+=delegate{options.Show(menu,new Point(menu.Width,menu.Height),ToolStripDropDownDirection.BelowLeft);};toolbar.Controls.Add(menu);
            header.Controls.Add(toolbar);header.Controls.Add(tabStrip);
            status.Height=24;status.Font=new Font("Segoe UI",8.5f);status.Padding=new Padding(7,4,7,0);status.BackColor=Color.FromArgb(242,243,245);status.ForeColor=ChromeTheme.Ink;status.AutoEllipsis=true;status.Visible=false;
            status.TextChanged+=delegate{PositionStatus();};
            noticeTimer.Interval=5500;noticeTimer.Tick+=delegate{noticeTimer.Stop();UpdateStatus();};
            split.Size=new Size(1220,717); split.Dock = DockStyle.Fill; split.BackColor=Color.FromArgb(220,227,236); split.Panel1MinSize=380; split.Panel2MinSize=300; split.SplitterWidth=5;
            split.Panel1.Controls.Add(Viewport); Viewport.Dock=DockStyle.Fill;
            newTabSearch.Visible=false;newTabSearch.Submitted+=SubmitAddress;Viewport.Controls.Add(newTabSearch);
            Viewport.Controls.Add(status);
            compatibilityBar.Dock=DockStyle.Top;compatibilityBar.Height=44;compatibilityBar.BackColor=Color.FromArgb(234,241,253);compatibilityBar.Visible=false;
            compatibilityText.Dock=DockStyle.Fill;compatibilityText.TextAlign=ContentAlignment.MiddleLeft;compatibilityText.Padding=new Padding(16,0,8,0);compatibilityText.Font=new Font("Segoe UI",9);compatibilityText.AutoEllipsis=true;
            htmlSearchButton.Dock=DockStyle.Right;htmlSearchButton.Width=218;htmlSearchButton.Text="Search with DuckDuckGo Lite";htmlSearchButton.AccessibleName=htmlSearchButton.Text;htmlSearchButton.FlatStyle=FlatStyle.Flat;htmlSearchButton.FlatAppearance.BorderSize=0;htmlSearchButton.BackColor=Color.FromArgb(218,231,251);htmlSearchButton.ForeColor=Color.FromArgb(25,73,152);htmlSearchButton.Click+=delegate{SearchLite();};
            compatibilityBar.Controls.Add(compatibilityText);compatibilityBar.Controls.Add(htmlSearchButton);
            BuildInspector(); Controls.Add(split); Controls.Add(compatibilityBar); Controls.Add(header);
            split.SplitterDistance=ClientSize.Width-380; split.Panel2Collapsed=true;
            Viewport.LinkActivated += ActivateLink;
            Viewport.InspectNode += SelectNode;
            Viewport.FormSubmitted += ActivateSubmission;
            Viewport.InteractionNotice += ShowNotice;
            Viewport.LayoutChanged += delegate { foreach(var tab in tabs)if(tab.Page==Viewport.Page)tab.Prepared=Viewport.CapturePreparedPage();RefreshDetails(); UpdateStatus(); PositionNewTabSearch(); };
            Viewport.ScrollChanged+=PositionNewTabSearch;
            Viewport.Resize+=delegate{PositionStatus();};
            Viewport.MouseMove+=delegate(object sender,MouseEventArgs e){if(navigating || Viewport.Layout==null)return;var point=Viewport.ClientToDocument(new PointF(e.X,e.Y));var hit=Viewport.Layout.HitTest(point.X,point.Y);if(hit!=null){noticeTimer.Stop();status.Text=UrlTools.Resolve(current==null ? "" : current.BaseUrl,hit.Href);}else if(!noticeTimer.Enabled)UpdateStatus();};
            Viewport.MouseLeave+=delegate{if(!noticeTimer.Enabled)UpdateStatus();};
            Resize+=delegate{if(maximizeButton!=null){maximizeButton.Icon=WindowState==FormWindowState.Maximized ? "restore" : "maximize";maximizeButton.Invalidate();}};
            InitializeBrowserFeatures();
            Shown += delegate { OpenInitialTabs(initialUrl); };
            UpdateButtons();UpdateSearchPrompt();
        }
        private new ChromeIconButton Icon(string icon,string label,Point position,Color background)
        {var b=new ChromeIconButton(icon,label){Location=position,BackColor=background.A==0 ? ChromeTheme.Toolbar : background};tooltips.SetToolTip(b,label);return b;}
        private void ConfigureButton(Button b,string label,int x,int y,int width)
        {b.Text=label;b.AccessibleName=label;b.SetBounds(x,y,width,34);b.FlatStyle=FlatStyle.Flat;b.ForeColor=ChromeTheme.Ink;b.BackColor=ChromeTheme.Toolbar;b.FlatAppearance.BorderSize=0;b.Cursor=Cursors.Default;tooltips.SetToolTip(b,label);}
        private void PositionStatus()
        {
            status.Visible=!String.IsNullOrEmpty(status.Text);
            if(!status.Visible)return;
            int textWidth=TextRenderer.MeasureText(status.Text,status.Font).Width+18;
            status.SetBounds(0,Math.Max(0,(int)Viewport.ClientContentRectangle.Bottom-status.Height),Math.Min(Math.Max(120,textWidth),Math.Max(120,(int)Viewport.ClientContentRectangle.Width)),24);
            status.BringToFront();
        }
        private void ShowNotice(string message){status.Text=message;noticeTimer.Stop();noticeTimer.Start();}
        private void UpdateCompatibilityNotice()
        {
            bool google=current!=null && IsGoogleUrl(current.Url) &&
                ((current.Source??"").IndexOf("/httpservice/retry/enablejs",StringComparison.OrdinalIgnoreCase)>=0 || (current.Source??"").IndexOf("turn on javascript",StringComparison.OrdinalIgnoreCase)>=0);
            bool verification=false;
            if(current!=null && current.Document!=null)
                foreach(var node in current.Document.Descendants())
                    if(node.Tag=="form" && node.Attr("action").IndexOf("validateCaptcha",StringComparison.OrdinalIgnoreCase)>=0){verification=true;break;}
            compatibilityText.Text=google ? "Google requires JavaScript. Trace cannot run this page's scripts." : "The site returned a verification challenge. JavaScript verification is not supported by Trace.";
            htmlSearchButton.Visible=google;
            compatibilityBar.Visible=google || verification;
        }
        public void SubmitAddress(string text) {string destination=AddressInput.Resolve(text,searchEngine);if(destination==""){ShowNotice("Unsupported address scheme.");return;}LastSubmittedQuery=(text??"").Trim();Navigate(destination,true,-1);}
        public void SetSearchEngine(SearchEngine engine)
        {
            searchEngine=engine;string query=QueryFromSearchUrl(address.Text);if(query!=""){address.Text=query;LastSubmittedQuery=query;}
            UpdateSearchPrompt();ShowNotice("Search engine: "+ProviderName()+(engine==SearchEngine.Google ? ". Google may require JavaScript." : ""));FocusAddress();
        }
        private string ProviderName(){return searchEngine==SearchEngine.Google ? "Google" : "DuckDuckGo Lite";}
        private void UpdateSearchPrompt()
        {
            string prompt="Search "+ProviderName()+" or type a URL";address.AccessibleName=prompt;
            if(address.IsHandleCreated)SendMessage(address.Handle,0x1501,new IntPtr(1),prompt);
            newTabSearch.Prompt=prompt;
        }
        private static string QueryFromSearchUrl(string text)
        {
            Uri u;if(!Uri.TryCreate(text,UriKind.Absolute,out u) || (u.Scheme!="https" && u.Scheme!="http"))return "";
            if(!(IsGoogleUrl(text) || u.Host=="lite.duckduckgo.com" || u.Host=="html.duckduckgo.com"))return "";
            foreach(string part in u.Query.TrimStart('?').Split('&'))if(part.StartsWith("q="))return Uri.UnescapeDataString(part.Substring(2).Replace('+',' '));return "";
        }
        private static bool IsGoogleUrl(string text)
        {
            Uri uri;if(!Uri.TryCreate(text,UriKind.Absolute,out uri) || (uri.Scheme!="http" && uri.Scheme!="https"))return false;
            // Keep notice detection and query handoff on the same explicit host set.
            string host=uri.DnsSafeHost.TrimEnd('.');
            return host.Equals("google.com",StringComparison.OrdinalIgnoreCase) || host.EndsWith(".google.com",StringComparison.OrdinalIgnoreCase) ||
                host.Equals("google.ca",StringComparison.OrdinalIgnoreCase) || host.EndsWith(".google.ca",StringComparison.OrdinalIgnoreCase);
        }
        private void PositionNewTabSearch()
        {
            bool visible=!navigating && current!=null && IsNewTab(current.Url) && Viewport.Layout!=null;
            LayoutBox target=null;if(visible)foreach(var box in Viewport.Layout.Boxes)if(box.Node.Attr("id")=="newtab-search"){target=box;break;}
            if(target==null){newTabSearch.Visible=false;return;}
            RectangleF client=Viewport.DocumentToClient(target.Bounds);
            int width=Math.Min((int)client.Width,(int)Viewport.ClientContentRectangle.Width-20);
            int left=Math.Max(10,Math.Min((int)client.Left, (int)Viewport.ClientContentRectangle.Width-width-10));
            int top=(int)client.Top;
            newTabSearch.SetBounds(left,top,Math.Max(180,width),58);
            newTabSearch.Visible=top>=0 && top+58<=Viewport.ClientSize.Height;
            newTabSearch.BringToFront();status.BringToFront();
        }
        private void FocusAddress(){address.Focus();address.SelectAll();}
        private static bool IsNewTab(string url){return (url??"").EndsWith("/newtab.html",StringComparison.OrdinalIgnoreCase) || url=="trace:newtab";}
        private void SearchLite(){string query=address.Text.Trim();Uri u;if(Uri.TryCreate(query,UriKind.Absolute,out u))query=QueryFromSearchUrl(query);SetSearchEngine(SearchEngine.DuckDuckGoLite);if(query==""){address.Text="";FocusAddress();status.Text="DuckDuckGo Lite selected. Type a search and press Enter.";return;}LastSubmittedQuery=query;Navigate(AddressInput.SearchQuery(query,searchEngine),true,-1);}
        private void ToggleMaximize(){if(WindowState!=FormWindowState.Maximized)MaximizedBounds=Screen.FromControl(this).WorkingArea;WindowState=WindowState==FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;}
        private static TextBox DebugTextBox()
        { return new TextBox { Dock=DockStyle.Fill, Multiline=true, ScrollBars=ScrollBars.Both, ReadOnly=true, WordWrap=false, Font=new Font("Consolas",9), BackColor=Color.FromArgb(249,251,253), BorderStyle=BorderStyle.None }; }
        private void BuildInspector()
        {
            var tabs = new TabControl { Dock=DockStyle.Fill };
            var domTab = new TabPage("DOM + style"); var srcTab = new TabPage("Source"); var netTab = new TabPage("Network");
            var domSplit = new SplitContainer { Size=new Size(370,700), Dock=DockStyle.Fill, Orientation=Orientation.Horizontal, SplitterDistance=280 };
            tree.Dock=DockStyle.Fill; tree.Font=new Font("Consolas",9); tree.HideSelection=false; tree.BorderStyle=BorderStyle.None;
            tree.AfterSelect += delegate { Viewport.SelectedNode=tree.SelectedNode == null ? null : tree.SelectedNode.Tag as Node; Viewport.Invalidate(); RefreshDetails(); };
            details.Dock=DockStyle.Fill; details.Multiline=true; details.ScrollBars=ScrollBars.Both; details.ReadOnly=true; details.WordWrap=false; details.Font=new Font("Consolas",9); details.BackColor=Color.FromArgb(249,251,253); details.BorderStyle=BorderStyle.None;
            source.Dock=DockStyle.Fill; source.Multiline=true; source.ScrollBars=ScrollBars.Both; source.ReadOnly=true; source.WordWrap=false; source.Font=new Font("Consolas",9); source.BackColor=Color.FromArgb(249,251,253);
            network.Dock=DockStyle.Fill; network.Multiline=true; network.ScrollBars=ScrollBars.Both; network.ReadOnly=true; network.WordWrap=false; network.Font=new Font("Consolas",9); network.BackColor=Color.FromArgb(249,251,253);
            domSplit.Panel1.Controls.Add(tree); domSplit.Panel2.Controls.Add(details); domTab.Controls.Add(domSplit); srcTab.Controls.Add(source); netTab.Controls.Add(network);
            tabs.TabPages.Add(domTab); tabs.TabPages.Add(srcTab); tabs.TabPages.Add(netTab); split.Panel2.Controls.Add(tabs);
            var inspectorHeader=new Panel {Dock=DockStyle.Top,Height=34,Padding=new Padding(6,3,6,3),BackColor=ChromeTheme.Toolbar};
            var inspectorTitle=new Label {Text="Inspector",Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,ForeColor=ChromeTheme.Ink};
            var closeInspector=new Button {Text="Close inspector",AccessibleName="Close inspector",Dock=DockStyle.Right,Width=112,TabStop=true,FlatStyle=FlatStyle.Flat,BackColor=Color.White,ForeColor=ChromeTheme.Ink,Cursor=Cursors.Hand};
            closeInspector.FlatAppearance.BorderColor=Color.FromArgb(188,198,211);
            closeInspector.Click+=delegate{ToggleInspector(true);};
            inspectorHeader.Controls.Add(inspectorTitle);inspectorHeader.Controls.Add(closeInspector);
            split.Panel2.Controls.Add(inspectorHeader);
        }
        public void ToggleInspector(bool currentlyOpen)
        {
            split.Panel2Collapsed=currentlyOpen;
            if (!currentlyOpen) split.SplitterDistance=Math.Max(380,split.Width-380);
            else {Viewport.SelectedNode=null;Viewport.Invalidate();Viewport.Focus();}
            Viewport.Reflow();
        }
        private void SelectNode(Node node)
        {
            if (node == null) return; if (split.Panel2Collapsed) ToggleInspector(false);
            TreeNode item; if (treeNodes.TryGetValue(node,out item)) { tree.SelectedNode=item; item.EnsureVisible(); }
            Viewport.SelectedNode=node; Viewport.Invalidate(); RefreshDetails();
        }
        public void InspectElement(Node node) { SelectNode(node); }
        private void PopulateInspector()
        {
            tree.BeginUpdate(); tree.Nodes.Clear(); treeNodes.Clear(); int count=0;
            if (current != null && current.Document != null) AddTreeNode(current.Document,tree.Nodes,0,ref count);
            if (tree.Nodes.Count>0) { tree.Nodes[0].Expand(); if (tree.Nodes[0].Nodes.Count>0) tree.Nodes[0].Nodes[0].Expand(); }
            tree.EndUpdate(); source.Text=current == null ? "" : current.Source;
            network.Text=current == null ? "" : String.Join(Environment.NewLine,current.Resources.Select(r=>r.ToString()).ToArray());
            details.Text="Right-click a page element to inspect its tree, computed style and box.\r\nOrange outlines show its layout bounds.";
        }
        private void AddTreeNode(Node node,TreeNodeCollection collection,int depth,ref int count)
        {
            if (depth>80 || count++>5000) return;
            if (node.IsText && String.IsNullOrWhiteSpace(node.Text)) return;
            var item = new TreeNode(node.ToString()) { Tag=node }; collection.Add(item); treeNodes[node]=item;
            foreach (var child in node.Children) AddTreeNode(child,item.Nodes,depth+1,ref count);
        }
        private void RefreshDetails()
        {
            var node=Viewport.SelectedNode; if (node == null || Viewport.Styles == null) return;
            var b=new StringBuilder(); b.AppendLine(node.ToString()); b.AppendLine("Node #"+node.Id); b.AppendLine();
            if (Viewport.Layout != null) foreach (var box in Viewport.Layout.Boxes) if (box.Node==node)
            { b.AppendLine("BOX x="+box.Bounds.X.ToString("0.0")+" y="+box.Bounds.Y.ToString("0.0")); b.AppendLine("    w="+box.Bounds.Width.ToString("0.0")+" h="+box.Bounds.Height.ToString("0.0")); b.AppendLine("CONTENT "+box.Content.ToString()); }
            ComputedStyle s; if (Viewport.Styles.TryGetValue(node,out s)) { b.AppendLine(); b.AppendLine("COMPUTED STYLE"); foreach (var p in s.Values.OrderBy(p=>p.Key)) b.AppendLine(p.Key+": "+p.Value); }
            details.Text=b.ToString();
        }
        public void Navigate(string input,bool addHistory,float restoreScroll)
        { Navigate(input,addHistory,restoreScroll,null); }
        public void Navigate(string input,bool addHistory,float restoreScroll,string postData)
        {
            if (closed || String.IsNullOrWhiteSpace(input)) return;
            if (activeTab==null) { CreateTab(input); return; }
            string url;
            try { url=UrlTools.Normalize(input); }
            catch (Exception ex) { status.Text=ex.Message; return; }
            if (String.IsNullOrEmpty(url)) { status.Text="Unsupported URL. Use http://, https://, file:// or trace:welcome."; return; }
            if (addHistory) { SaveDisplayedScroll(); history.Select(displayedEntry); }
            Uri uri, previous;
            if (current != null && Uri.TryCreate(url,UriKind.Absolute,out uri) && Uri.TryCreate(current.Url,UriKind.Absolute,out previous) &&
                uri.GetLeftPart(UriPartial.Path)+uri.Query == previous.GetLeftPart(UriPartial.Path)+previous.Query && !String.IsNullOrEmpty(uri.Fragment) && addHistory && postData==null)
            {
                if (cancellation != null) cancellation.Cancel(); generation++;
                activeTab.Generation=generation;activeTab.Loading=false;navigating=false;
                history.Commit(url,displayedEntry==null ? null : displayedEntry.PostData); displayedEntry=history.Current; address.Text=url; current.Url=url; Viewport.ScrollToFragment(uri.Fragment); SaveActiveTab(); UpdateButtons(); UpdateStatus(); return;
            }
            BrowserTab targetTab=activeTab;
            int ticket=++generation;targetTab.Generation=ticket;
            if (cancellation != null) cancellation.Cancel(); cancellation=new CancellationTokenSource();var requestSource=cancellation; var token=cancellation.Token;
            targetTab.Cancellation=cancellation;targetTab.Loading=true;targetTab.PendingUrl=url;targetTab.Failure="";
            targetTab.LoadStartedUtc=DateTime.UtcNow;targetTab.LoadingStage="Connecting";
            targetTab.PendingAddHistory=addHistory;targetTab.PendingRestoreScroll=restoreScroll;targetTab.PendingPostData=postData;
            navigating=true;newTabSearch.Visible=false;noticeTimer.Stop();compatibilityBar.Visible=false;
            address.Text=IsNewTab(url) ? "" : url; status.Text="Loading "+url+" ...";
            SaveActiveTab();RefreshTabs();UpdateButtons();
            int renderWidth=Viewport.ClientSize.Width,renderHeight=Viewport.ClientSize.Height,barWidth=Viewport.ScrollbarWidth;float renderZoom=Viewport.ZoomFactor;
            Task.Factory.StartNew(delegate
            {
                LoadedPage page=null;
                try
                {
                    page=loader.Load(url,token,postData,delegate(string stage){QueueNavigationStage(targetTab,ticket,stage);},renderWidth/renderZoom);
                    QueueNavigationStage(targetTab,ticket,"Rendering page");
                    return PagePreparation.Build(page,renderWidth,renderHeight,barWidth,token,renderZoom,SystemInformation.HorizontalScrollBarHeight);
                }
                catch { if(page!=null)page.Dispose();throw; }
            },token,TaskCreationOptions.LongRunning,TaskScheduler.Default).ContinueWith(delegate(Task<PreparedPage> task)
            {
                if (closed || IsDisposed || !IsHandleCreated) { if (task.Status==TaskStatus.RanToCompletion) task.Result.Page.Dispose();requestSource.Dispose(); return; }
                try { BeginInvoke(new Action(delegate
                {
                    try
                    {
                    if (closed || targetTab.Closed || ticket!=targetTab.Generation) { if (task.Status==TaskStatus.RanToCompletion) task.Result.Page.Dispose(); return; }
                    if (task.IsFaulted || task.IsCanceled || token.IsCancellationRequested)
                    {
                        string error=task.IsFaulted ? task.Exception.GetBaseException().Message : "Navigation was cancelled.";
                        CommitNavigation(targetTab,ticket,url,addHistory,restoreScroll,postData,PrepareFailure(url,error));return;
                    }
                    CommitNavigation(targetTab,ticket,url,addHistory,restoreScroll,postData,task.Result);
                    }
                    finally{FinishRequestSource(targetTab,requestSource);}
                })); }
                catch (InvalidOperationException) { if (task.Status==TaskStatus.RanToCompletion) task.Result.Page.Dispose();requestSource.Dispose(); }
            },TaskScheduler.Default);
        }
        private void FinishRequestSource(BrowserTab tab,CancellationTokenSource request)
        {if(tab.Cancellation==request)tab.Cancellation=null;if(cancellation==request)cancellation=null;request.Dispose();}
        private void CommitNavigation(BrowserTab targetTab,int ticket,string url,bool addHistory,float restoreScroll,string postData,PreparedPage prepared)
        {
            if(closed || targetTab.Closed || ticket!=targetTab.Generation){prepared.Page.Dispose();return;}
            targetTab.Loading=false;targetTab.PendingPostData=null;
                    var old=targetTab.Page; targetTab.Page=prepared.Page;targetTab.Prepared=prepared;
                    // HTTP transport can omit the requested fragment; it belongs to navigation, not the request bytes.
                    Uri requested, loaded;
                    if (Uri.TryCreate(url,UriKind.Absolute,out requested) && Uri.TryCreate(targetTab.Page.Url,UriKind.Absolute,out loaded) && loaded.Fragment=="" && requested.Fragment!="") targetTab.Page.Url+=requested.Fragment;
                    if (String.IsNullOrEmpty(targetTab.Page.Error))
                    {
                        Viewport.MarkVisited(url);
                        Viewport.MarkVisited(targetTab.Page.Url);
                    }
                    // Ctrl+T focuses the omnibox before the local page has loaded.
                    // Preserve keystrokes received during that async interval.
                    string addressDraft=targetTab==activeTab ? address.Text : targetTab.Address;
                    bool keepDraft=IsNewTab(url) && IsNewTab(targetTab.Page.Url) && !String.IsNullOrEmpty(addressDraft);
                    bool draftFocused=keepDraft && targetTab==activeTab && address.Focused;
                    int draftStart=address.SelectionStart,draftLength=address.SelectionLength;
                    targetTab.Address=keepDraft ? addressDraft : IsNewTab(targetTab.Page.Url) ? "" : targetTab.Page.Url;
                    bool retainPost=String.Equals(targetTab.Page.FinalRequestMethod,"POST",StringComparison.OrdinalIgnoreCase) || !String.IsNullOrEmpty(targetTab.Page.Error) && postData!=null;
                    if (addHistory) targetTab.History.Commit(targetTab.Page.Url,retainPost ? postData : null);
                    targetTab.DisplayedEntry=targetTab.History.Current;
                    if (targetTab.DisplayedEntry!=null)
                    {
                        targetTab.DisplayedEntry.Url=targetTab.Page.Url;
                        targetTab.DisplayedEntry.PostData=retainPost ? postData : null;
                    }
                    targetTab.Scroll=Math.Max(0,restoreScroll);targetTab.SearchDraft="";
                    if(targetTab==activeTab)
                    {
                        RestoreActiveTab();
                        if (restoreScroll<0) { Uri destination; if (Uri.TryCreate(current.Url,UriKind.Absolute,out destination) && destination.Fragment!="") Viewport.ScrollToFragment(destination.Fragment); }
                        targetTab.Scroll=Viewport.ScrollPosition;
                        if(draftFocused){address.Focus();address.Select(Math.Min(draftStart,address.TextLength),Math.Min(draftLength,Math.Max(0,address.TextLength-draftStart)));}
                        else if(IsNewTab(current.Url) && !keepDraft)FocusAddress();
                        if(PageReady!=null)PageReady();
                    }
                    else if(restoreScroll<0 && Uri.TryCreate(targetTab.Page.Url,UriKind.Absolute,out loaded) && loaded.Fragment!="")
                        targetTab.Scroll=-1; // Resolve the fragment when this background tab first gets geometry.
                    if(old!=null)old.Dispose();RefreshTabs();
                    if(!closed && String.IsNullOrEmpty(targetTab.Page.Error))RememberVisit(targetTab.Page);
        }
        private void QueueNavigationStage(BrowserTab tab,int ticket,string stage)
        {
            if(closed || IsDisposed || !IsHandleCreated)return;
            try{BeginInvoke(new Action(delegate{if(!tab.Closed && tab.Generation==ticket && tab.Loading){tab.LoadingStage=stage;if(tab==activeTab)status.Text=stage+" ...";}}));}
            catch(InvalidOperationException){}
        }
        private PreparedPage PrepareFailure(string url,string error)
        {
            var page=new LoadedPage {Url=url,BaseUrl=url,Title="Page could not be loaded",Error=error};
            page.Source="<!doctype html><title>Page could not be loaded</title><body><h1>Page could not be loaded</h1><p>"+System.Net.WebUtility.HtmlEncode(error)+"</p><p>"+System.Net.WebUtility.HtmlEncode(url)+"</p><p>Try another link or reload the page.</p></body>";
            page.Document=HtmlParser.Parse(page.Source);
            page.Stylesheets.Add(new CssSource("body{margin:32px;font-family:Segoe UI;color:#334155}h1{color:#a73d35}p{margin-bottom:18px}","trace:error"));
            return PagePreparation.Build(page,Viewport.ClientSize.Width,Viewport.ClientSize.Height,Viewport.ScrollbarWidth,CancellationToken.None,Viewport.ZoomFactor,SystemInformation.HorizontalScrollBarHeight);
        }
        private void CheckNavigationDeadlines()
        {
            if(closed)return;
            foreach(var tab in tabs.ToArray())
            {
                if(!tab.Loading || (DateTime.UtcNow-tab.LoadStartedUtc).TotalMilliseconds<Math.Max(100,NavigationTimeoutMilliseconds))continue;
                int ticket=++tab.Generation;string url=tab.PendingUrl;bool add=tab.PendingAddHistory;float scroll=tab.PendingRestoreScroll;string pendingBody=tab.PendingPostData;
                if(tab==activeTab)generation=ticket;
                if(tab.Cancellation!=null)tab.Cancellation.Cancel();
                CommitNavigation(tab,ticket,url,add,scroll,pendingBody,PrepareFailure(url,"Navigation timed out. The server or page rendering did not finish within "+(Math.Max(100,NavigationTimeoutMilliseconds)/1000.0).ToString("0.#")+" seconds."));
            }
        }
        public void StopNavigation()
        {
            if(activeTab==null || !navigating)return;
            activeTab.Generation=++generation;activeTab.Loading=false;navigating=false;
            if(cancellation!=null)cancellation.Cancel();activeTab.PendingPostData=null;
            if(current!=null)history.Select(displayedEntry);
            address.Text=current==null || IsNewTab(current.Url) ? "" : current.Url;
            if(current==null){activeTab.Prepared=PrepareFailure(activeTab.PendingUrl,"Navigation stopped.");activeTab.Page=activeTab.Prepared.Page;RestoreActiveTab();}
            UpdateButtons();RefreshTabs();ShowNotice("Navigation stopped.");PositionNewTabSearch();
        }
        public int TabCount { get { return tabs.Count; } }
        public int ActiveTabIndex { get { return tabs.IndexOf(activeTab); } }
        public void CreateTab(string url)
        {CreateTab(url,-1);}
        public void CreateTab(string url,float restoredScroll)
        {
            if(closed)return;
            SaveActiveTab();
            var tab=new BrowserTab {Opener=activeTab};tabs.Add(tab);activeTab=tab;
            RestoreActiveTab();RefreshTabs();
            Navigate(String.IsNullOrWhiteSpace(url) ? "trace:newtab" : url,true,restoredScroll);
            FocusAddress();
        }
        public void SelectTab(int index)
        {
            if(closed || index<0 || index>=tabs.Count || tabs[index]==activeTab)return;
            SaveActiveTab();activeTab=tabs[index];RestoreActiveTab();RefreshTabs();
            if(current==null && !activeTab.Loading && !String.IsNullOrEmpty(activeTab.PendingUrl)){Navigate(activeTab.PendingUrl,true,activeTab.Scroll);return;}
            if(current!=null && !navigating && PageReady!=null)PageReady();
        }
        public void CloseTab(int index)
        {
            if(closed || index<0 || index>=tabs.Count)return;
            if(tabs.Count==1){Close();return;}
            BrowserTab tab=tabs[index];bool selected=tab==activeTab;
            if(selected)SaveActiveTab();
            tab.Closed=true;tab.Generation++;if(tab.Cancellation!=null)tab.Cancellation.Cancel();
            tabs.RemoveAt(index);
            if(selected){activeTab=tabs.OrderByDescending(t=>t.LastActivated).ThenBy(t=>t==tab.Opener ? 0 : 1).First();RestoreActiveTab();}
            foreach(var remaining in tabs)if(remaining.Opener==tab)remaining.Opener=null;
            if(tab.Page!=null)tab.Page.Dispose();
            RefreshTabs();
            if(selected && current!=null && !navigating && PageReady!=null)PageReady();
        }
        private void SaveActiveTab()
        {
            if(activeTab==null)return;
            SaveDisplayedScroll();
            activeTab.Page=current;activeTab.DisplayedEntry=displayedEntry;activeTab.Scroll=Viewport.ScrollPosition;
            if(current!=null && Viewport.Page==current)activeTab.Prepared=Viewport.CapturePreparedPage();
            activeTab.Address=address.Text;activeTab.Query=LastSubmittedQuery;activeTab.SearchDraft=newTabSearch.Input.Text;
            activeTab.Loading=navigating;activeTab.Cancellation=cancellation;activeTab.Generation=generation;
        }
        private void RestoreActiveTab()
        {
            activeTab.LastActivated=++tabActivity;
            current=activeTab.Page;history=activeTab.History;displayedEntry=activeTab.DisplayedEntry;
            cancellation=activeTab.Cancellation;generation=activeTab.Generation;navigating=activeTab.Loading;
            address.Text=activeTab.Address;LastSubmittedQuery=activeTab.Query;newTabSearch.Input.Text=activeTab.SearchDraft;
            noticeTimer.Stop();newTabSearch.Visible=false;UpdateCompatibilityNotice();
            if(navigating)compatibilityBar.Visible=false;
            if(activeTab.Prepared!=null && activeTab.Prepared.Page==current)Viewport.SetPreparedPage(activeTab.Prepared);
            else Viewport.SetPage(current);
            if(activeTab.Scroll<0 && current!=null){Uri fragment;if(Uri.TryCreate(current.Url,UriKind.Absolute,out fragment))Viewport.ScrollToFragment(fragment.Fragment);activeTab.Scroll=Viewport.ScrollPosition;}
            else Viewport.SetScroll(activeTab.Scroll);
            Text=activeTab.Title+" - Trace Browser - "+BuildLabel;
            PopulateInspector();UpdateButtons();
            if(navigating)status.Text=activeTab.LoadingStage+" ...";
            else if(!String.IsNullOrEmpty(activeTab.Failure))status.Text=activeTab.Failure;
            else UpdateStatus();
            PositionNewTabSearch();
        }
        private void RefreshTabs() { tabStrip.SetTabs(tabs,ActiveTabIndex); }
        private void UpdateButtons() { back.Enabled=history.CanBack; forward.Enabled=history.CanForward; reload.Enabled=current!=null || navigating;((ChromeIconButton)reload).Icon=navigating ? "stop" : "reload";reload.Invalidate(); }
        private void UpdateStatus()
        {
            if(navigating)return;
            if (current==null || Viewport.Layout==null) {status.Text="";return;}
            int failures=current.Resources.Count(r=>!String.IsNullOrEmpty(r.Error));
            status.Text=split.Panel2Collapsed ? (current.Error??"") : Viewport.Layout.Boxes.Count+" boxes \u00b7 "+Viewport.Layout.Items.Count+" draw commands \u00b7 "+current.Resources.Count+" resources"+(failures>0 ? " \u00b7 "+failures+" failed" : "");
        }
        private void SaveDisplayedScroll() { if(displayedEntry!=null) displayedEntry.Scroll=Viewport.ScrollPosition; }
        public void GoBack() { if(history.CanBack && !AllowResubmission(history.Entries[history.Index-1].PostData))return; SaveDisplayedScroll(); var entry=history.Back(); if (entry!=null) Navigate(entry.Url,false,entry.Scroll,entry.PostData); UpdateButtons(); }
        public void GoForward() { if(history.CanForward && !AllowResubmission(history.Entries[history.Index+1].PostData))return; SaveDisplayedScroll(); var entry=history.Forward(); if (entry!=null) Navigate(entry.Url,false,entry.Scroll,entry.PostData); UpdateButtons(); }
        public void Reload() { if(current!=null && AllowResubmission(displayedEntry==null ? null : displayedEntry.PostData)) { SaveDisplayedScroll(); history.Select(displayedEntry); Navigate(current.Url,false,Viewport.ScrollPosition,displayedEntry==null ? null : displayedEntry.PostData); } }
        protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
        {
            if(ProcessFeatureKey(keyData))return true;
            if(keyData==Keys.Escape && navigating){StopNavigation();return true;}
            if(keyData==(Keys.Control|Keys.L)) { FocusAddress(); return true; }
            if(keyData==(Keys.Control|Keys.T)) { CreateTab("trace:newtab"); return true; }
            if(keyData==(Keys.Control|Keys.W)) { CloseTab(ActiveTabIndex); return true; }
            if(keyData==(Keys.Control|Keys.Tab) || keyData==(Keys.Control|Keys.PageDown)) { if(tabs.Count>0)SelectTab((ActiveTabIndex+1)%tabs.Count);return true; }
            if(keyData==(Keys.Control|Keys.Shift|Keys.Tab) || keyData==(Keys.Control|Keys.PageUp)) { if(tabs.Count>0)SelectTab((ActiveTabIndex+tabs.Count-1)%tabs.Count);return true; }
            if((keyData&Keys.Modifiers)==Keys.Control && (keyData&Keys.KeyCode)>=Keys.D1 && (keyData&Keys.KeyCode)<=Keys.D9)
            {int digit=(int)(keyData&Keys.KeyCode)-(int)Keys.D1;SelectTab(digit==8 ? tabs.Count-1 : digit);return true;}
            if(keyData==Keys.F5 || keyData==(Keys.Control|Keys.R)) { Reload(); return true; }
            if(keyData==(Keys.Alt|Keys.Left)) { GoBack(); return true; }
            if(keyData==(Keys.Alt|Keys.Right)) { GoForward(); return true; }
            if(keyData==Keys.F12 || keyData==(Keys.Control|Keys.Shift|Keys.I)) { ToggleInspector(!split.Panel2Collapsed); return true; }
            return base.ProcessCmdKey(ref msg,keyData);
        }
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            SaveActiveTab();
            SaveBrowserState();
            DisposeBrowserFeatures();
            closed=true;generation++;
            foreach(var tab in tabs){tab.Closed=true;tab.Generation++;if(tab.Cancellation!=null)tab.Cancellation.Cancel();if(tab.Page!=null)tab.Page.Dispose();}
            loader.Dispose();navigationTimer.Dispose();noticeTimer.Dispose();if(options!=null)options.Dispose();tooltips.Dispose();base.OnFormClosed(e);
        }
        protected override void WndProc(ref Message m)
        {
            if(m.Msg==0xA3 && m.WParam.ToInt32()==2){ToggleMaximize();m.Result=IntPtr.Zero;return;}
            base.WndProc(ref m);
            if(m.Msg!=0x84 || m.Result.ToInt32()!=1)return;
            long coordinates=m.LParam.ToInt64();var point=PointToClient(new Point((short)(coordinates&65535),(short)((coordinates>>16)&65535)));
            if(WindowState==FormWindowState.Normal)
            {
                const int edge=6;bool left=point.X<edge,right=point.X>=ClientSize.Width-edge,top=point.Y<edge,bottom=point.Y>=ClientSize.Height-edge;
                int hit=left&&top?13:right&&top?14:left&&bottom?16:right&&bottom?17:left?10:right?11:top?12:bottom?15:1;
                if(hit!=1){m.Result=new IntPtr(hit);return;}
            }
            if(point.Y<40 && tabStrip!=null && tabStrip.GetChildAtPoint(point)==null)m.Result=new IntPtr(2);
        }
    }
}
