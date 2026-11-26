using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace TraceBrowser
{
    public sealed partial class BrowserForm
    {
        private BrowserStorage storage;
        private ChromeIconButton bookmarkButton;
        private readonly Panel findBar=new Panel();
        private readonly TextBox findInput=new TextBox();
        private readonly Label findCount=new Label();
        private readonly List<CancellationTokenSource> downloads=new List<CancellationTokenSource>();
        public Func<bool> ConfirmResubmission;
        public BrowserStorage Storage { get { return storage; } }

        private void InitializeBrowserFeatures()
        {
            storage=new BrowserStorage(IsAuditMode ? Path.Combine(Path.GetTempPath(),"TraceBrowser-test-"+Guid.NewGuid().ToString("N")) : null);
            if(!IsAuditMode)storage.Load();
            searchEngine=storage.State.SearchProvider.Equals("google",StringComparison.OrdinalIgnoreCase) ? SearchEngine.Google : SearchEngine.DuckDuckGoLite;
            Viewport.SetZoom(storage.State.Zoom);
            Viewport.SetVisitedLinks(storage.State.History.Select(x=>x.Url));
            bookmarkButton=Icon("star","Bookmark this page",new Point(omnibox.Width-70,4),ChromeTheme.Omnibox);
            bookmarkButton.Size=new Size(30,30);bookmarkButton.Anchor=AnchorStyles.Top|AnchorStyles.Right;
            bookmarkButton.Click+=delegate{ToggleBookmark();};omnibox.Controls.Add(bookmarkButton);address.Width=omnibox.Width-114;
            var zoomMenu=new ToolStripMenuItem("Zoom");
            zoomMenu.DropDownItems.Add("Zoom in    Ctrl++",null,delegate{ChangeZoom(.1f);});
            zoomMenu.DropDownItems.Add("Zoom out   Ctrl+-",null,delegate{ChangeZoom(-.1f);});
            zoomMenu.DropDownItems.Add("Reset to 100%   Ctrl+0",null,delegate{Viewport.SetZoom(1);});
            options.Items.Insert(2,new ToolStripMenuItem("Find in page",null,delegate{OpenFind();}){ShortcutKeyDisplayString="Ctrl+F"});
            options.Items.Insert(3,zoomMenu);
            options.Items.Insert(4,new ToolStripMenuItem("Bookmark this page",null,delegate{ToggleBookmark();}){ShortcutKeyDisplayString="Ctrl+D"});
            options.Items.Insert(5,new ToolStripMenuItem("Bookmarks",null,delegate{ShowSavedPages(true); }));
            options.Items.Insert(6,new ToolStripMenuItem("History",null,delegate{ShowSavedPages(false); }){ShortcutKeyDisplayString="Ctrl+H"});
            options.Items.Insert(7,new ToolStripMenuItem("Save page source...",null,delegate{SavePageSource();}){ShortcutKeyDisplayString="Ctrl+S"});
            options.Items.Insert(8,new ToolStripMenuItem("Reader view",null,delegate{OpenReader();}));
            var restore=new ToolStripMenuItem("Restore tabs on next launch") {CheckOnClick=true,Checked=storage.State.RestoreSession};
            restore.CheckedChanged+=delegate{storage.State.RestoreSession=restore.Checked;SaveBrowserState();};options.Items.Insert(9,restore);
            options.Items.Insert(10,new ToolStripMenuItem("Clear saved history",null,delegate{storage.State.History.Clear();Viewport.SetVisitedLinks(null);SaveBrowserState();ShowNotice("Saved history cleared.");}));
            options.Items.Insert(11,new ToolStripMenuItem("Download current URL...",null,delegate{RequestDownload(current==null ? "" : current.Url,"");}));
            findBar.Size=new Size(410,44);findBar.BackColor=ChromeTheme.Toolbar;findBar.Visible=false;findBar.AccessibleName="Find in page";
            findInput.SetBounds(12,11,172,22);findInput.AccessibleName="Find text";
            findCount.SetBounds(187,12,84,22);findCount.Font=new Font("Segoe UI",8.5f);findCount.TextAlign=ContentAlignment.MiddleLeft;
            var previous=Icon("back","Previous match",new Point(271,5),ChromeTheme.Toolbar);
            var next=Icon("forward","Next match",new Point(306,5),ChromeTheme.Toolbar);
            var close=Icon("tabclose","Close find",new Point(354,5),ChromeTheme.Toolbar);
            previous.Click+=delegate{FindPageText(true);};next.Click+=delegate{FindPageText(false);};close.Click+=delegate{CloseFind();};
            findInput.TextChanged+=delegate{FindPageText(false);};
            findInput.KeyDown+=delegate(object sender,KeyEventArgs e){if(e.KeyCode==Keys.Enter){FindPageText(e.Shift);e.SuppressKeyPress=true;}else if(e.KeyCode==Keys.Escape){CloseFind();e.SuppressKeyPress=true;}};
            findBar.Controls.AddRange(new Control[]{findInput,findCount,previous,next,close});Viewport.Controls.Add(findBar);
            Viewport.Resize+=delegate{PositionFind();};
            Viewport.LayoutChanged+=delegate{UpdateBookmarkButton();if(findBar.Visible){int count=Viewport.RefreshFindText(findInput.Text);findCount.Text=count==0 ? "No matches" : count+" matches";}};
            Viewport.DownloadRequested+=RequestDownload;
            PositionFind();
        }
        private void OpenInitialTabs(string initialUrl)
        {
            if(tabs.Count!=0)return;
            if(String.IsNullOrEmpty(initialUrl) && storage.State.RestoreSession && storage.State.OpenTabs.Count>0)
            {
                var saved=storage.State.OpenTabs.ToArray();int active=storage.State.ActiveTabIndex;
                foreach(var tab in saved)tabs.Add(new BrowserTab {PendingUrl=tab.Url,Address=tab.Url,Scroll=tab.ScrollY,RestoredTitle=tab.Title});
                SelectTab(Math.Max(0,Math.Min(tabs.Count-1,active)));
            }
            else CreateTab(String.IsNullOrEmpty(initialUrl) ? "trace:newtab" : initialUrl);
        }
        private void ActivateLink(string href,bool newTab)
        {
            if(href=="trace:focus-search"){FocusAddress();return;}
            string target=NavigationUrls.ResolveLink(current==null ? "" : current.BaseUrl,href);
            if(newTab || (ModifierKeys&Keys.Control)!=0)CreateTab(target);else Navigate(target,true,-1);
        }
        private void ActivateSubmission(FormSubmission submission)
        {
            if(submission==null)return;
            string target=(submission.Target??"").ToLowerInvariant();
            if(target!="" && target!="_self" && target!="_top" && target!="_parent")
            {SaveActiveTab();var tab=new BrowserTab {Opener=activeTab};tabs.Add(tab);activeTab=tab;RestoreActiveTab();RefreshTabs();}
            Navigate(submission.Url,true,-1,submission.PostData);
        }
        private bool AllowResubmission(string body)
        {
            if(body==null)return true;
            if(ConfirmResubmission!=null)return ConfirmResubmission();
            if(IsAuditMode)return true;
            return MessageBox.Show(this,"This page was submitted using POST. Send the form data again?","Confirm form resubmission",MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes;
        }
        private void RememberVisit(LoadedPage page)
        {
            if(page==null || page.Url==null)return;
            storage.RecordVisit(page.Url,page.Title);
            if(!IsAuditMode)SaveBrowserState();
        }
        private void SaveBrowserState()
        {
            if(storage==null || IsAuditMode)return;
            storage.State.Zoom=Viewport.ZoomFactor;storage.State.SearchProvider=searchEngine==SearchEngine.Google ? "google" : "duckduckgo";
            storage.State.OpenTabs.Clear();
            int storedActive=0;foreach(var tab in tabs)
            {
                string url=tab.Page==null ? tab.PendingUrl : tab.Page.Url;
                // Session restoration loads URLs with GET. Never persist or replay a POST body.
                if(tab.DisplayedEntry!=null && tab.DisplayedEntry.PostData!=null)continue;
                if(!String.IsNullOrEmpty(url)){if(tab==activeTab)storedActive=storage.State.OpenTabs.Count;storage.State.OpenTabs.Add(new StoredTab{Url=url,Title=tab.Title,ScrollY=tab==activeTab ? Viewport.ScrollPosition : tab.Scroll});}
            }
            storage.State.ActiveTabIndex=storedActive;
            if(!storage.Save() && !closed)ShowNotice("Settings could not be saved: "+storage.LastError);
        }
        public void ToggleBookmark()
        {
            if(current==null)return;
            bool removed=storage.RemoveBookmark(current.Url);
            if(!removed && !storage.AddBookmark(current.Url,current.Title)){ShowNotice("This page could not be bookmarked. Check the address or bookmark limit.");return;}
            SaveBrowserState();UpdateBookmarkButton();ShowNotice(removed ? "Bookmark removed." : "Bookmark saved.");
        }
        private void UpdateBookmarkButton()
        {
            if(bookmarkButton==null)return;
            bool saved=current!=null && storage.IsBookmarked(current.Url);
            bookmarkButton.ForeColor=saved ? Color.FromArgb(26,115,232) : ChromeTheme.Ink;
            bookmarkButton.AccessibleName=saved ? "Remove bookmark" : "Bookmark this page";bookmarkButton.Invalidate();
        }
        private void ShowSavedPages(bool bookmarks)
        {
            using(var dialog=new Form {Text=bookmarks ? "Bookmarks" : "Browsing history",Size=new Size(770,510),StartPosition=FormStartPosition.CenterParent,MinimizeBox=false,ShowInTaskbar=false})
            {
                var list=new ListView {Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false};
                list.Columns.Add("Title",265);list.Columns.Add("Address",460);
                var pages=bookmarks ? storage.State.Bookmarks.ToArray() : storage.State.History.ToArray();
                foreach(var page in pages){var item=new ListViewItem(page.Title??page.Url){Tag=page};item.SubItems.Add(page.Url);list.Items.Add(item);}
                var footer=new FlowLayoutPanel {Dock=DockStyle.Bottom,Height=48,Padding=new Padding(9)};
                var open=new Button {Text="Open",Width=95};var remove=new Button {Text="Remove",Width=95};
                Action openPage=delegate{if(list.SelectedItems.Count==0)return;string url=((StoredPage)list.SelectedItems[0].Tag).Url;dialog.Close();CreateTab(url);};
                open.Click+=delegate{openPage();};list.DoubleClick+=delegate{openPage();};
                remove.Click+=delegate{if(list.SelectedItems.Count==0)return;var item=list.SelectedItems[0];var page=(StoredPage)item.Tag;if(bookmarks)storage.RemoveBookmark(page.Url);else storage.State.History.Remove(page);list.Items.Remove(item);SaveBrowserState();UpdateBookmarkButton();};
                footer.Controls.Add(open);footer.Controls.Add(remove);dialog.Controls.Add(list);dialog.Controls.Add(footer);dialog.ShowDialog(this);
            }
        }
        private void ChangeZoom(float step){Viewport.SetZoom((float)Math.Round(Viewport.ZoomFactor+step,1));ShowNotice("Zoom "+Math.Round(Viewport.ZoomFactor*100)+"%");}
        private void PositionFind(){findBar.Location=new Point(Math.Max(0,Viewport.ClientSize.Width-findBar.Width-22),4);if(findBar.Visible)findBar.BringToFront();}
        private void OpenFind(){findBar.Visible=true;PositionFind();findInput.Focus();findInput.SelectAll();FindPageText(false);}
        private void CloseFind(){findBar.Visible=false;Viewport.FindText("",false);Viewport.Focus();}
        private void FindPageText(bool backwards){int count=Viewport.FindText(findInput.Text,backwards);findCount.Text=count==0 ? "No matches" : count+" matches";findBar.BringToFront();}
        private bool ProcessFeatureKey(Keys key)
        {
            if(key==(Keys.Control|Keys.F)){OpenFind();return true;}
            if(key==Keys.F3 || key==(Keys.Shift|Keys.F3)){if(!findBar.Visible)OpenFind();else FindPageText((key&Keys.Shift)!=0);return true;}
            if(key==Keys.Escape && findBar.Visible){CloseFind();return true;}
            if(key==(Keys.Control|Keys.D)){ToggleBookmark();return true;}
            if(key==(Keys.Control|Keys.H)){ShowSavedPages(false);return true;}
            if(key==(Keys.Control|Keys.S)){SavePageSource();return true;}
            if(key==(Keys.Control|Keys.U)){ToggleInspector(false);var inspector=split.Panel2.Controls.OfType<TabControl>().FirstOrDefault();if(inspector!=null)inspector.SelectedIndex=1;return true;}
            if(key==(Keys.Control|Keys.Oemplus) || key==(Keys.Control|Keys.Shift|Keys.Oemplus) || key==(Keys.Control|Keys.Add)){ChangeZoom(.1f);return true;}
            if(key==(Keys.Control|Keys.OemMinus) || key==(Keys.Control|Keys.Subtract)){ChangeZoom(-.1f);return true;}
            if(key==(Keys.Control|Keys.D0) || key==(Keys.Control|Keys.NumPad0)){Viewport.SetZoom(1);return true;}
            if(key==(Keys.Control|Keys.C) && Viewport.Focused){Viewport.CopySelection();return true;}
            if(key==(Keys.Control|Keys.A) && Viewport.Focused){Viewport.SelectAllPageText();return true;}
            return false;
        }
        private void SavePageSource()
        {
            if(current==null)return;
            using(var picker=new SaveFileDialog {Title="Save the displayed page's HTML source",FileName="page.html",Filter="HTML source|*.html|All files|*.*",DefaultExt="html"})
            {
                if(picker.ShowDialog(this)!=DialogResult.OK)return;
                try{File.WriteAllText(picker.FileName,current.Source??"",new System.Text.UTF8Encoding(false));ShowNotice("Saved displayed HTML source.");}
                catch(Exception ex){ShowNotice("Source could not be saved: "+ex.Message);}
            }
        }
        private async void RequestDownload(string reference,string suggestedName)
        {
            string url=NavigationUrls.ResolveLink(current==null ? "" : current.BaseUrl,reference);Uri uri;
            if(!Uri.TryCreate(url,UriKind.Absolute,out uri) || uri.Scheme!="http" && uri.Scheme!="https"){ShowNotice("Downloads support HTTP and HTTPS files.");return;}
            string suggested=String.IsNullOrEmpty(suggestedName) ? DownloadManager.SuggestedFileName(url) : DownloadManager.SuggestedFileName(url,"attachment; filename=\""+suggestedName.Replace("\"","")+"\"");
            using(var picker=new SaveFileDialog {Title="Save downloaded file",FileName=suggested,Filter="All files|*.*"})
            {
                if(picker.ShowDialog(this)!=DialogResult.OK)return;
                using(var cancel=new CancellationTokenSource())
                using(var dialog=new Form {Text="Downloading file",Size=new Size(500,165),StartPosition=FormStartPosition.CenterParent,ShowInTaskbar=false,MinimizeBox=false,MaximizeBox=false})
                {
                    var label=new Label {AutoEllipsis=true,Location=new Point(16,15),Size=new Size(455,42),Text=url};
                    var progress=new ProgressBar {Location=new Point(16,64),Size=new Size(350,22),Style=ProgressBarStyle.Marquee};
                    var stop=new Button {Text="Cancel",Location=new Point(377,60),Size=new Size(90,30)};stop.Click+=delegate{cancel.Cancel();};
                    dialog.FormClosing+=delegate{cancel.Cancel();};dialog.Controls.AddRange(new Control[]{label,progress,stop});downloads.Add(cancel);dialog.Show(this);
                    try
                    {
                        var updates=new Progress<DownloadProgress>(delegate(DownloadProgress state){if(dialog.IsDisposed)return;label.Text=state.BytesReceived.ToString("N0")+" bytes received";if(state.TotalBytes.HasValue && state.TotalBytes.Value>0){progress.Style=ProgressBarStyle.Blocks;progress.Value=(int)Math.Min(100,state.BytesReceived*100/state.TotalBytes.Value);}});
                        using(var manager=new DownloadManager())await manager.DownloadAsync(url,picker.FileName,updates,cancel.Token);
                        if(!closed)ShowNotice("Saved "+Path.GetFileName(picker.FileName));
                    }
                    catch(OperationCanceledException){if(!closed)ShowNotice("Download cancelled.");}
                    catch(Exception ex){if(!closed)ShowNotice("Download failed: "+ex.Message);}
                    finally{downloads.Remove(cancel);if(!dialog.IsDisposed)dialog.Close();}
                }
            }
        }
        private void OpenReader()
        {
            if(current==null)return;
            if(!current.Document.Descendants().Any(x=>x.Tag=="article" || x.Tag=="main")){ShowNotice("No article or main content was found on this page.");return;}
            Dictionary<Node,Node> map;LoadedPage snapshot=PagePreparation.Snapshot(current,out map);string url=current.Url;
            SaveActiveTab();var tab=new BrowserTab {Opener=activeTab};tabs.Add(tab);activeTab=tab;RestoreActiveTab();RefreshTabs();
            int ticket=++generation;tab.Generation=ticket;tab.Loading=true;navigating=true;tab.PendingUrl=url;tab.LoadStartedUtc=DateTime.UtcNow;tab.PendingAddHistory=true;tab.PendingRestoreScroll=-1;
            tab.Cancellation=new CancellationTokenSource();cancellation=tab.Cancellation;var requestSource=cancellation;var token=cancellation.Token;
            status.Text="Preparing reader view...";UpdateButtons();RefreshTabs();
            int width=Viewport.ClientSize.Width,height=Viewport.ClientSize.Height,bar=Viewport.ScrollbarWidth;float zoom=Viewport.ZoomFactor;
            System.Threading.Tasks.Task.Factory.StartNew(delegate
            {
                LoadedPage reader=null;
                try{token.ThrowIfCancellationRequested();reader=ReaderMode.Create(snapshot,token);token.ThrowIfCancellationRequested();loader.LoadReaderImages(reader,token,width/zoom);return PagePreparation.Build(reader,width,height,bar,token,zoom,SystemInformation.HorizontalScrollBarHeight);}
                catch{if(reader!=null)reader.Dispose();throw;}
                finally{snapshot.Dispose();}
            },CancellationToken.None,System.Threading.Tasks.TaskCreationOptions.LongRunning,System.Threading.Tasks.TaskScheduler.Default).ContinueWith(delegate(System.Threading.Tasks.Task<PreparedPage> task)
            {
                if(closed || IsDisposed || !IsHandleCreated){if(task.Status==System.Threading.Tasks.TaskStatus.RanToCompletion)task.Result.Page.Dispose();requestSource.Dispose();return;}
                try{BeginInvoke((Action)delegate{try{if(tab.Closed || ticket!=tab.Generation){if(task.Status==System.Threading.Tasks.TaskStatus.RanToCompletion)task.Result.Page.Dispose();return;}if(task.Status==System.Threading.Tasks.TaskStatus.RanToCompletion)CommitNavigation(tab,ticket,url,true,-1,null,task.Result);else CommitNavigation(tab,ticket,url,true,-1,null,PrepareFailure(url,task.IsFaulted ? task.Exception.GetBaseException().Message : "Reader view cancelled."));}finally{FinishRequestSource(tab,requestSource);}});}
                catch(InvalidOperationException){if(task.Status==System.Threading.Tasks.TaskStatus.RanToCompletion)task.Result.Page.Dispose();requestSource.Dispose();}
            });
        }
        private void DisposeBrowserFeatures(){foreach(var cancel in downloads.ToArray())cancel.Cancel();findBar.Dispose();}
    }
}
