using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace TraceBrowser
{
    // These checks use the real form, its message queue and viewport input handlers.
    // They do not substitute a reference browser or bypass the navigation pipeline.
    public static class UiChecks
    {
        private sealed class Suite
        {
            public readonly List<string> Lines = new List<string>();
            public int Passed, Failed;
            public void Check(string name, Action action)
            {
                try { action(); Passed++; Lines.Add("PASS " + name); }
                catch (Exception ex)
                {
                    if (ex is TargetInvocationException && ex.InnerException != null) ex = ex.InnerException;
                    Failed++; Lines.Add("FAIL " + name + ": " + ex.GetType().Name + " - " + ex.Message);
                }
            }
        }

        public static int Run(string reportPath)
        {
            var suite = new Suite();
            suite.Lines.Add("Trace Browser WinForms navigation and input regression checks");
            suite.Lines.Add("UTC: " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss"));
            suite.Lines.Add("Real controls, native character/key messages and asynchronous page loading; viewport mouse events dispatched through OnMouseDown.");
            BrowserForm form = null;
            try
            {
                string welcome = UrlTools.DemoUri("trace:welcome");
                string about = UrlTools.DemoUri("trace:about");
                form = new BrowserForm("trace:welcome");
                form.ShowInTaskbar = false;
                int ready = 0;
                form.PageReady += delegate { ready++; };
                form.Show();

                suite.Check("Own desktop window keeps navigation, omnibox and menu inside the shell", delegate
                {
                    Require(form.IsHandleCreated && form.Visible, "Browser form was not shown.");
                    Require(form.FormBorderStyle == FormBorderStyle.None, "System title bar duplicates the drawn tab strip.");
                    HeaderGeometry(form);
                    Require(form.Viewport.ClientSize.Width > 300 && form.Viewport.ClientSize.Height > 300, "Page viewport has no usable area.");
                });

                suite.Check("Initial PageReady displays bundled HTML with own layout and resources", delegate
                {
                    Wait(delegate { return ready > 0 && IsPage(form, welcome); }, "Initial welcome page");
                    Require(String.IsNullOrEmpty(form.Viewport.Page.Error), "Welcome load error: " + form.Viewport.Page.Error);
                    Require(form.Viewport.Layout != null && form.Viewport.Layout.Items.Count > 20 && form.Viewport.Layout.Boxes.Count > 10, "Own layout/display list is missing.");
                    Require(Field<TextBox>(form, "address").Text == form.Viewport.Page.Url, "Address and displayed document disagree.");
                    Require(form.Viewport.Page.Images.Count > 0 && form.Viewport.Page.Stylesheets.Count > 0, "Welcome external resources were not loaded.");
                    Require(Field<bool>(form.Viewport, "hasVerticalScroll") && form.Viewport.ViewWidth < form.Viewport.ClientSize.Width, "Long welcome page does not reserve a scrollbar gutter.");
                });

                suite.Check("Minimum window size preserves distinct controls and an editable omnibox", delegate
                {
                    Size original = form.Size;
                    TextBox input = Field<TextBox>(form, "address");
                    string originalText = input.Text;
                    try
                    {
                        form.Size = form.MinimumSize;
                        Application.DoEvents();
                        HeaderGeometry(form);
                        FocusForKeyboard(form, input);
                        Type(input, "search words 123 caf\u00e9");
                        Require(input.Text == "search words 123 caf\u00e9", "Native character input lost text, spaces, digits or Unicode.");
                        Require(form.Viewport.ClientSize.Width > 300 && form.Viewport.ClientSize.Height > 300, "Minimum window leaves no usable webpage area.");
                    }
                    finally { input.Text = originalText; form.Size = original; }
                });

                suite.Check("Focused address textbox submits Enter through its native message queue", delegate
                {
                    TextBox input = Field<TextBox>(form, "address");
                    FocusForKeyboard(form, input);
                    Type(input, "trace:about");
                    int before = ready;
                    Enter(input);
                    Wait(delegate { return ready > before && IsPage(form, about); }, "Address Enter navigation");
                    Require(input.Text == about, "Enter did not submit the address textbox contents.");
                    before = ready; form.Navigate(welcome, true, -1);
                    Wait(delegate { return ready > before && IsPage(form, welcome); }, "Return from keyboard check");
                });

                suite.Check("F12 and the browser menu both open the inspector and reflow the page", delegate
                {
                    TextBox input = Field<TextBox>(form, "address");
                    SplitContainer split = Field<SplitContainer>(form, "split");
                    ContextMenuStrip options = Field<ContextMenuStrip>(form, "options");
                    float fullWidth = form.Viewport.ViewWidth;
                    try
                    {
                        Require(split.Panel2Collapsed, "Inspector must start closed.");
                        FocusForKeyboard(form, input);
                        Key(input, Keys.F12);
                        Wait(delegate { return !split.Panel2Collapsed && form.Viewport.ViewWidth < fullWidth - 200 && !form.Viewport.IsReflowing; }, "F12 inspector opening");
                        Near(form.Viewport.Layout.Width, form.Viewport.ViewWidth, "F12 inspector reflow width");
                        FocusForKeyboard(form, input);
                        Key(input, Keys.F12);
                        Wait(delegate { return split.Panel2Collapsed && Math.Abs(form.Viewport.ViewWidth - fullWidth) < 1; }, "F12 inspector closing");
                        Button menu = FindButton(form, "Menu");
                        Require(menu != null, "Browser menu button is missing.");
                        Click(menu);
                        Wait(delegate { return options.Visible; }, "Browser menu opening");
                        ToolStripItem inspect = null;
                        foreach (ToolStripItem item in options.Items)
                            if (item.Text == "Inspect page") { inspect = item; break; }
                        Require(inspect != null && inspect.Available && inspect.Enabled, "Inspect page is inaccessible from the menu.");
                        inspect.PerformClick();
                        options.Close();
                        Wait(delegate { return !split.Panel2Collapsed && form.Viewport.ViewWidth < fullWidth - 200 && !form.Viewport.IsReflowing; }, "Menu inspector opening");
                        Near(form.Viewport.Layout.Width, form.Viewport.ViewWidth, "Menu inspector reflow width");
                        Button closeInspector=FindButton(form,"Close inspector");
                        Require(closeInspector!=null && closeInspector.Visible && closeInspector.Enabled && closeInspector.TabStop && closeInspector.AccessibleName=="Close inspector", "Visible keyboard-accessible inspector close button is missing.");
                        Click(closeInspector);
                        Wait(delegate { return split.Panel2Collapsed && Math.Abs(form.Viewport.ViewWidth-fullWidth)<1 && !form.Viewport.IsReflowing; }, "Close inspector button and full-width reflow");
                        Require(form.Viewport.Focused && form.Viewport.SelectedNode==null, "Closing the inspector did not restore page focus and clear the inspection outline.");
                    }
                    finally { options.Close(); form.ToggleInspector(true); }
                });

                suite.Check("Google script notice requires explicit choice and hands off the decoded query", delegate
                {
                    foreach (string host in new string[] { "www.google.com", "www.google.ca" })
                        CompatibilityFixture(form, "https://" + host + "/search?q=books+%26+caf%C3%A9", "<p>Please turn on JavaScript.</p>", delegate
                        {
                            Panel bar = Field<Panel>(form, "compatibilityBar");
                            Button choice = Field<Button>(form, "htmlSearchButton");
                            Require(bar.Visible && choice.Visible && choice.Enabled, "Google script notice has no explicit HTML-search choice.");
                            Require(Field<Label>(form, "compatibilityText").Text.Contains("JavaScript"), "Google script limitation is not explained.");
                            Require(form.ActiveSearchEngine == SearchEngine.Google, "Notice changed search engines without user action.");
                            // Exercise the real button handler and query extraction while the
                            // existing close guard prevents any external request in this test.
                            SetField(form, "closed", true);
                            Click(choice);
                            SetField(form, "closed", false);
                            Require(form.ActiveSearchEngine == SearchEngine.DuckDuckGoLite, "Explicit HTML-search choice did not select DuckDuckGo Lite.");
                            Require(form.LastSubmittedQuery == "books & caf\u00e9", "Explicit search handoff lost decoded spaces, ampersand or Unicode.");
                        });
                });

                suite.Check("Compatibility notices match provider hosts and verification forms without navigating", delegate
                {
                    foreach (string url in new string[] { "https://example.org/help?source=google.com", "https://google.com.example.org/search", "https://notgoogle.com/search", "file:///C:/google.com/help.html" })
                        CompatibilityFixture(form, url, "<p>Please turn on JavaScript.</p>", delegate
                        {
                            Require(!Field<Panel>(form, "compatibilityBar").Visible, "An unrelated host or URL path triggered the Google notice: " + url);
                        });
                    CompatibilityFixture(form, "https://www.google.com/search?q=books", "<p>Ordinary search results</p>", delegate
                    {
                        Require(!Field<Panel>(form, "compatibilityBar").Visible, "Normal Google HTML triggered a script-gate notice.");
                    });
                    CompatibilityFixture(form, "https://www.amazon.ca/errors/validateCaptcha", "<form action='/errors/validateCaptcha'><input name='field-keywords'></form>", delegate
                    {
                        Require(Field<Panel>(form, "compatibilityBar").Visible, "Site verification form has no compatibility explanation.");
                        Require(!Field<Button>(form, "htmlSearchButton").Visible, "Verification notice incorrectly offers a search-provider fallback.");
                        Require(Field<Label>(form, "compatibilityText").Text.Contains("verification"), "Verification limitation is not explained.");
                    });
                    Require(!Field<Panel>(form, "compatibilityBar").Visible, "Notice remains after restoring an ordinary document.");
                });

                // Initial visibility and bounds were verified above. Subsequent checks
                // retain real window handles while keeping the test out of the way.
                form.Hide();
                float welcomeScroll = 0;
                string aboutFragment = about + "#limits";
                suite.Check("Viewport mouse click after scrolling follows a relative hyperlink", delegate
                {
                    Require(IsPage(form, welcome), "Welcome page was not loaded.");
                    HitRegion hit = null;
                    for (int i = form.Viewport.Layout.Links.Count - 1; i >= 0; i--)
                    {
                        HitRegion candidate = form.Viewport.Layout.Links[i];
                        if (candidate.Href == "about.html#limits") { hit = candidate; break; }
                    }
                    Require(hit != null, "Bundled relative about/fragment link was not laid out.");
                    form.Viewport.SetScroll(Math.Max(0, hit.Bounds.Top - form.Viewport.ClientSize.Height / 3));
                    welcomeScroll = form.Viewport.ScrollPosition;
                    Require(welcomeScroll > 0, "Test link did not require a scroll offset.");
                    Point pointer = VisiblePoint(form.Viewport, hit.Bounds);
                    int before = ready;
                    Mouse(form.Viewport, MouseButtons.Left, pointer);
                    Wait(delegate { return ready > before && IsPage(form, aboutFragment); }, "Scrolled relative link navigation");
                    Require(form.Viewport.ScrollPosition > 0, "Cross-page fragment did not scroll to its target.");
                });

                suite.Check("Back restores displayed welcome URL and saved scroll", delegate
                {
                    int before = ready; form.GoBack();
                    Wait(delegate { return ready > before && IsPage(form, welcome); }, "Back navigation");
                    Near(form.Viewport.ScrollPosition, welcomeScroll, "Welcome scroll restoration");
                    Require(Field<NavigationHistory>(form, "history").CanForward, "Forward history was lost.");
                });

                suite.Check("Forward restores the about page and fragment entry", delegate
                {
                    int before = ready; form.GoForward();
                    Wait(delegate { return ready > before && IsPage(form, aboutFragment); }, "Forward navigation");
                    Require(form.Viewport.ScrollPosition > 0, "Forward lost the about scroll position.");
                    Require(Field<TextBox>(form, "address").Text == aboutFragment, "Forward address lost fragment.");
                });

                suite.Check("Reload ignores unsubmitted edits in the address field", delegate
                {
                    Require(IsPage(form, aboutFragment), "About page was not displayed.");
                    int entries = Field<NavigationHistory>(form, "history").Entries.Count;
                    float saved = form.Viewport.ScrollPosition;
                    Field<TextBox>(form, "address").Text = "trace:stress";
                    int before = ready; form.Reload();
                    Wait(delegate { return ready > before && IsPage(form, aboutFragment); }, "Reload of current page");
                    Require(Field<TextBox>(form, "address").Text == aboutFragment, "Reload used unsubmitted URL text.");
                    Require(Field<NavigationHistory>(form, "history").Entries.Count == entries, "Reload added a history entry.");
                    Near(form.Viewport.ScrollPosition, saved, "Reload scroll restoration");
                });

                suite.Check("Reload restores saved zero rather than reapplying URL fragment", delegate
                {
                    Require(IsPage(form, aboutFragment), "Fragment page was not displayed.");
                    form.Viewport.SetScroll(0);
                    int before = ready; form.Reload();
                    Wait(delegate { return ready > before && IsPage(form, aboutFragment); }, "Zero-scroll fragment reload");
                    Near(form.Viewport.ScrollPosition, 0, "Reload replaced saved zero with fragment scroll");
                });

                suite.Check("Back restores saved zero for an entry with a fragment", delegate
                {
                    form.Viewport.SetScroll(0);
                    int before = ready; form.Navigate(welcome, true, -1);
                    Wait(delegate { return ready > before && IsPage(form, welcome); }, "Leave zero-scroll fragment entry");
                    before = ready; form.GoBack();
                    Wait(delegate { return ready > before && IsPage(form, aboutFragment); }, "Return to zero-scroll fragment entry");
                    Near(form.Viewport.ScrollPosition, 0, "Back replaced saved zero with fragment scroll");
                });

                suite.Check("Right-click opens inspector, selects DOM/style and reflows viewport", delegate
                {
                    float fullWidth = form.Viewport.ViewWidth;
                    DisplayItem target = null;
                    foreach (DisplayItem item in form.Viewport.Layout.Items)
                        if (item.Kind == "text" && item.Node != null && item.Bounds.Width > 2 && item.Bounds.Top >= form.Viewport.ScrollPosition && item.Bounds.Bottom < form.Viewport.ScrollPosition + form.Viewport.ClientSize.Height)
                        { target = item; break; }
                    Require(target != null, "No visible text available for inspection.");
                    Mouse(form.Viewport, MouseButtons.Right, VisiblePoint(form.Viewport, target.Bounds));
                    SplitContainer split = Field<SplitContainer>(form, "split");
                    Require(!split.Panel2Collapsed && form.Viewport.SelectedNode != null, "Right-click failed to open/select inspector.");
                    Require(Field<TreeView>(form, "tree").SelectedNode != null, "Inspector DOM selection is missing.");
                    Require(Field<TextBox>(form, "details").Text.Contains("COMPUTED STYLE"), "Inspector did not expose selected node style.");
                    Require(form.Viewport.ViewWidth < fullWidth - 200, "Inspector did not reduce viewport width.");
                    Wait(delegate{return !form.Viewport.IsReflowing;},"Inspector worker reflow");
                    Near(form.Viewport.Layout.Width, form.Viewport.ViewWidth, "Inspector reflow width");
                    form.ToggleInspector(true);
                    Require(split.Panel2Collapsed, "Inspector toggle failed to close panel.");
                    Near(form.Viewport.ViewWidth, fullWidth, "Closed inspector viewport width");
                });

                suite.Check("Resize timer recomputes layout for current viewport width", delegate
                {
                    float oldWidth = form.Viewport.ViewWidth;
                    form.ClientSize = new Size(1020, 740);
                    Wait(delegate { return form.Viewport.Layout != null && Math.Abs(form.Viewport.Layout.Width - form.Viewport.ViewWidth) < 1; }, "Resized layout");
                    Require(form.Viewport.ViewWidth < oldWidth - 100, "Viewport did not resize.");
                    Require(form.Viewport.Layout.Items.Count > 0, "Resize lost the display list.");
                });

                suite.Check("Omnibox Enter opens the new-tab page and clears its internal URL", delegate
                {
                    form.Show();
                    TextBox address = Field<TextBox>(form, "address");
                    FocusForKeyboard(form, address);
                    Type(address, "trace:newtab");
                    int before=ready;Enter(address);
                    Wait(delegate{return ready>before && form.Viewport.Page!=null && form.Viewport.Page.Url.EndsWith("/newtab.html",StringComparison.OrdinalIgnoreCase);},"Omnibox new-tab submission");
                    Require(Field<TextBox>(form,"address").Text=="","New tab exposes a file path instead of ready search field");
                    Require(Field<ChromeTabStrip>(form,"tabStrip").Title=="New Tab","Caption does not reflect new-tab document");
                    Require(!Field<bool>(form.Viewport, "hasVerticalScroll"), "Short new-tab page retains a vertical scrollbar.");
                    Near(form.Viewport.ViewWidth, form.Viewport.ClientSize.Width, "New tab reserves an unnecessary scrollbar gutter");
                    TextBox input=NewTabInput(form);
                    Require(input.Visible && input.Parent.Visible,"New-tab page has no visible editable search input");
                    Require(input.Parent.ClientRectangle.Contains(input.Bounds),"New-tab search input is outside its control bounds");
                });

                suite.Check("Editable new-tab search submits Enter through its native message queue", delegate
                {
                    TextBox input = NewTabInput(form);
                    FocusForKeyboard(form, input);
                    Require(input.Visible && input.Parent.Visible, "New-tab search input is hidden.");
                    Require(input.Parent.ClientRectangle.Contains(input.Bounds), "New-tab input is outside its search control.");
                    Type(input, "trace:about");
                    int before = ready;
                    Enter(input);
                    Wait(delegate { return ready > before && IsPage(form, about); }, "New-tab Enter navigation");
                    Require(!input.Parent.Visible, "New-tab search control remains over a loaded webpage.");
                    before = ready; form.Navigate("trace:newtab", true, -1);
                    Wait(delegate { return ready > before && form.Viewport.Page != null && form.Viewport.Page.Url.EndsWith("/newtab.html", StringComparison.OrdinalIgnoreCase); }, "Return to editable new tab");
                });

                suite.Check("New-tab input stays inside viewport and receives focus after resize", delegate
                {
                    form.ClientSize = new Size(900, 660);
                    TextBox input = NewTabInput(form);
                    Wait(delegate { return input.Parent.Visible && input.Parent.Parent != null && input.Parent.Parent.ClientRectangle.Contains(input.Parent.Bounds); }, "Resized new-tab input placement");
                    Require(input.Width >= 200 && input.Parent.ClientRectangle.Contains(input.Bounds), "Resized new-tab input has unusable bounds.");
                    FocusForKeyboard(form, input);
                    Require(input.ContainsFocus, "Resized new-tab input cannot receive keyboard focus.");
                    form.Hide();
                });

                suite.Check("Search result table reflows, keeps columns and navigates a scrolled title", delegate
                {
                    string results = UrlTools.DemoUri("trace:results");
                    Size originalSize = form.ClientSize;
                    try
                    {
                        form.ClientSize = new Size(900, 560);
                        int before = ready; form.Navigate("trace:results", true, -1);
                        Wait(delegate { return ready > before && IsPage(form, results); }, "Local results fixture");
                        Require(String.IsNullOrEmpty(form.Viewport.Page.Error), "Results fixture did not load.");
                        LayoutBox rank = BoxById(form.Viewport.Layout, "rank1");
                        LayoutBox title = BoxById(form.Viewport.Layout, "title1");
                        LayoutBox snippet = BoxById(form.Viewport.Layout, "snippet1");
                        Near(rank.Bounds.Top, title.Bounds.Top, "Result number and title must share a row");
                        Require(rank.Bounds.Right <= title.Bounds.Left + 1 && rank.Bounds.Width < title.Bounds.Width, "Result number occupies or overlaps the title column.");
                        Near(title.Content.Left, snippet.Content.Left, "Result title and snippet content columns");
                        Require(snippet.Bounds.Top >= title.Bounds.Bottom - 1, "Snippet overlaps the result title row.");

                        float fullWidth = form.Viewport.ViewWidth;
                        form.ToggleInspector(false);
                        Wait(delegate { return form.Viewport.ViewWidth < fullWidth - 200 && Math.Abs(form.Viewport.Layout.Width - form.Viewport.ViewWidth) < 1; }, "Narrow results table reflow");
                        float firstLine = Single.MaxValue, lastLine = Single.MinValue;
                        foreach (DisplayItem item in form.Viewport.Layout.Items)
                            if (item.Kind == "text" && item.Href == "stress.html")
                            { firstLine = Math.Min(firstLine, item.Bounds.Top); lastLine = Math.Max(lastLine, item.Bounds.Top); }
                        Require(firstLine < Single.MaxValue && lastLine - firstLine > 10, "Long result title did not wrap across lines in the narrow viewport.");
                        form.ToggleInspector(true);
                        Wait(delegate { return Math.Abs(form.Viewport.ViewWidth - fullWidth) < 1 && Math.Abs(form.Viewport.Layout.Width - fullWidth) < 1; }, "Full-width results table reflow");

                        HitRegion hit = null;
                        foreach (HitRegion candidate in form.Viewport.Layout.Links)
                            if (candidate.Href == "about.html") { hit = candidate; break; }
                        Require(hit != null, "Second result title has no clickable region.");
                        form.Viewport.SetScroll(Math.Max(0, hit.Bounds.Top - form.Viewport.ClientSize.Height / 3));
                        float savedScroll = form.Viewport.ScrollPosition;
                        Require(savedScroll > 0, "Results title click did not exercise a viewport scroll offset.");
                        before = ready; Mouse(form.Viewport, MouseButtons.Left, VisiblePoint(form.Viewport, hit.Bounds));
                        Wait(delegate { return ready > before && IsPage(form, about); }, "Scrolled results title navigation");
                        before = ready; form.GoBack();
                        Wait(delegate { return ready > before && IsPage(form, results); }, "Back to results table");
                        Near(form.Viewport.ScrollPosition, savedScroll, "Results history scroll restoration");
                        rank = BoxById(form.Viewport.Layout, "rank1"); title = BoxById(form.Viewport.Layout, "title1");
                        Near(rank.Bounds.Top, title.Bounds.Top, "Restored result table row");
                        Require(rank.Bounds.Right <= title.Bounds.Left + 1, "Restored result table lost its columns.");
                    }
                    finally
                    {
                        form.ToggleInspector(true);
                        form.ClientSize = originalSize;
                    }
                });

                suite.Check("Superseded asynchronous navigation cannot replace latest page", delegate
                {
                    int before = ready;
                    form.Navigate("trace:stress", true, -1);
                    form.Navigate(welcome, true, -1);
                    Wait(delegate { return ready > before && IsPage(form, welcome); }, "Latest navigation");
                    Pump(150);
                    Require(IsPage(form, welcome) && ready == before + 1, "Cancelled page was committed after the latest navigation.");
                });

                suite.Check("Closing with pending navigation cancels work and delivers no page", delegate
                {
                    int before = ready;
                    form.Navigate("trace:stress", true, -1);
                    CancellationTokenSource pending = Field<CancellationTokenSource>(form, "cancellation");
                    form.Close();
                    Require(form.IsDisposed && pending.IsCancellationRequested, "Close did not dispose form/cancel pending request.");
                    Pump(200);
                    Require(ready == before, "PageReady was delivered after close.");
                });
            }
            catch (Exception ex) { suite.Failed++; suite.Lines.Add("FAIL GUI setup/runner: " + ex); }
            finally { if (form != null) { if (!form.IsDisposed) form.Close(); form.Dispose(); } }

            ViewportFeatureChecks.RunUi(suite.Check);
            BrowserUiFeatureChecks.Run(suite.Check);
            suite.Lines.Add("");
            suite.Lines.Add("RESULT: " + suite.Passed + " passed, " + suite.Failed + " failed.");
            suite.Lines.Add("Scope: normal/minimum window geometry, native textbox character/Enter messages, F12/menu inspector access, viewport event dispatch and asynchronous GUI navigation. Live external search responses remain manual checks.");
            string path = Path.GetFullPath(reportPath);
            string directory = Path.GetDirectoryName(path);
            if (!String.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllLines(path, suite.Lines.ToArray(), new UTF8Encoding(false));
            return suite.Failed == 0 ? 0 : 1;
        }

        private static bool IsPage(BrowserForm form, string url)
        { return form.Viewport.Page != null && String.Equals(form.Viewport.Page.Url, url, StringComparison.OrdinalIgnoreCase); }
        private static LayoutBox BoxById(LayoutResult layout, string id)
        {
            foreach (LayoutBox box in layout.Boxes)
                if (box.Node != null && box.Node.Attr("id") == id) return box;
            throw new InvalidOperationException("Layout box for #" + id + " is missing.");
        }
        private static T Field<T>(object instance, string name)
        {
            FieldInfo field = instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null) throw new InvalidOperationException("Missing test field " + name);
            return (T)field.GetValue(instance);
        }
        private static void SetField(object instance, string name, object value)
        {
            FieldInfo field = instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null) throw new InvalidOperationException("Missing test field " + name);
            field.SetValue(instance, value);
        }
        private static void Call(object instance, string name)
        {
            MethodInfo method = instance.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Require(method != null, "Missing test method " + name);
            method.Invoke(instance, new object[0]);
        }
        private static void CompatibilityFixture(BrowserForm form, string url, string html, Action check)
        {
            LoadedPage original = Field<LoadedPage>(form, "current");
            TextBox input = Field<TextBox>(form, "address");
            string originalText = input.Text, originalQuery = form.LastSubmittedQuery;
            SearchEngine originalEngine = form.ActiveSearchEngine;
            bool originalClosed = Field<bool>(form, "closed");
            int generation = Field<int>(form, "generation");
            int historyCount = Field<NavigationHistory>(form, "history").Entries.Count;
            using (var page = new LoadedPage { Url = url, BaseUrl = url, Source = html, Document = HtmlParser.Parse(html) })
            {
                try
                {
                    SetField(form, "current", page);
                    SetField(form, "searchEngine", SearchEngine.Google);
                    input.Text = url;
                    Call(form, "UpdateCompatibilityNotice");
                    Require(Field<int>(form, "generation") == generation && Field<NavigationHistory>(form, "history").Entries.Count == historyCount && input.Text == url, "Compatibility notice navigated or changed the URL automatically.");
                    check();
                    Require(Field<int>(form, "generation") == generation && Field<NavigationHistory>(form, "history").Entries.Count == historyCount, "Notice fixture unexpectedly started navigation.");
                }
                finally
                {
                    SetField(form, "closed", originalClosed);
                    SetField(form, "current", original);
                    SetField(form, "searchEngine", originalEngine);
                    input.Text = originalText;
                    typeof(BrowserForm).GetProperty("LastSubmittedQuery").GetSetMethod(true).Invoke(form, new object[] { originalQuery });
                    Call(form, "UpdateSearchPrompt");
                    Call(form, "UpdateCompatibilityNotice");
                }
            }
        }
        private static TextBox NewTabInput(BrowserForm form)
        {
            object control = Field<object>(form, "newTabSearch");
            Require(control != null, "Editable new-tab search control is missing.");
            PropertyInfo property = control.GetType().GetProperty("Input", BindingFlags.Instance | BindingFlags.Public);
            FieldInfo field = control.GetType().GetField("Input", BindingFlags.Instance | BindingFlags.Public);
            TextBox input = property != null ? property.GetValue(control, null) as TextBox : field != null ? field.GetValue(control) as TextBox : null;
            Require(input != null, "New-tab search control has no public Input textbox.");
            return input;
        }
        private static void FocusForKeyboard(BrowserForm form, TextBox input)
        {
            form.Show(); form.Activate(); input.Focus();
            Application.DoEvents();
            Require(input.Visible && input.IsHandleCreated && input.ContainsFocus, "Textbox did not receive actual window focus.");
        }
        private static void HeaderGeometry(BrowserForm form)
        {
            TextBox input = Field<TextBox>(form, "address");
            OmniboxPanel omnibox = Field<OmniboxPanel>(form, "omnibox");
            Require(input.Visible && input.Width > 200 && input.Parent == omnibox && omnibox.ClientRectangle.Contains(input.Bounds), "URL field is hidden, too narrow or outside its omnibox.");
            Require(omnibox.Visible && omnibox.Parent.ClientRectangle.Contains(omnibox.Bounds), "Omnibox extends beyond its toolbar.");
            foreach (string label in new string[] { "Back", "Next", "Reload", "Profile", "Menu" })
            {
                Button button = FindButton(form, label);
                Require(button != null && button.Visible && button.Parent.ClientRectangle.Contains(button.Bounds), label + " control is hidden or outside its toolbar.");
            }
            var toolbarControls = new List<Control>();
            foreach (Control control in omnibox.Parent.Controls)
                if (control.Visible) toolbarControls.Add(control);
            for (int i = 0; i < toolbarControls.Count; i++)
                for (int j = i + 1; j < toolbarControls.Count; j++)
                    Require(!toolbarControls[i].Bounds.IntersectsWith(toolbarControls[j].Bounds), "Toolbar controls overlap: " + toolbarControls[i].AccessibleName + " / " + toolbarControls[j].AccessibleName);
            foreach (Control control in omnibox.Controls)
                if (control != input && control.Visible)
                    Require(!input.Bounds.IntersectsWith(control.Bounds), "URL text overlaps the omnibox " + control.AccessibleName + " control.");
            Rectangle viewport = form.Viewport.RectangleToScreen(form.Viewport.ClientRectangle);
            Rectangle toolbar = omnibox.Parent.RectangleToScreen(omnibox.Parent.ClientRectangle);
            Require(viewport.Top >= toolbar.Bottom, "Webpage viewport overlaps the browser toolbar.");
        }
        [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
        private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        private static void Type(TextBox input, string text)
        {
            Require(input.ContainsFocus, "Typing target lacks keyboard focus.");
            input.SelectAll();
            foreach (char character in text)
                Require(PostMessage(input.Handle, 0x0102, new IntPtr(character), new IntPtr(1)), "Could not queue typed character.");
            Wait(delegate { return input.Text == text; }, "Native textbox character input");
        }
        private static void Key(TextBox input, Keys key)
        {
            Require(PostMessage(input.Handle, 0x0100, new IntPtr((int)key), new IntPtr(1)), "Could not queue key-down.");
            Require(PostMessage(input.Handle, 0x0101, new IntPtr((int)key), new IntPtr(unchecked((int)0xc0000001))), "Could not queue key-up.");
        }
        private static void Click(Button button)
        { button.PerformClick(); Application.DoEvents(); }
        private static void Enter(TextBox input)
        {
            // The real WinForms message queue preprocesses these key messages before
            // dispatching KeyDown; direct OnKeyDown reflection would skip that path.
            Require(PostMessage(input.Handle, 0x0100, new IntPtr((int)Keys.Return), new IntPtr(0x001c0001)), "Could not queue Enter key-down.");
            Require(PostMessage(input.Handle, 0x0101, new IntPtr((int)Keys.Return), new IntPtr(unchecked((int)0xc01c0001))), "Could not queue Enter key-up.");
        }
        private static Button FindButton(Control root, string text)
        {
            foreach (Control child in root.Controls)
            {
                Button button = child as Button;
                if (button != null && button.Text == text) return button;
                Button nested = FindButton(child, text); if (nested != null) return nested;
            }
            return null;
        }
        private static Point VisiblePoint(PageViewport viewport, RectangleF bounds)
        {
            var point = new Point((int)(bounds.X + bounds.Width / 2), (int)(bounds.Y + bounds.Height / 2 - viewport.ScrollPosition));
            Require(point.X >= 0 && point.X < viewport.ViewWidth && point.Y >= 0 && point.Y < viewport.ClientSize.Height, "Mouse target is outside visible viewport.");
            return point;
        }
        private static void Mouse(PageViewport viewport, MouseButtons button, Point point)
        {
            MethodInfo handler = typeof(PageViewport).GetMethod("OnMouseDown", BindingFlags.Instance | BindingFlags.NonPublic);
            Require(handler != null, "Viewport mouse handler is missing.");
            handler.Invoke(viewport, new object[] { new MouseEventArgs(button, 1, point.X, point.Y, 0) });
        }
        private static void Wait(Func<bool> predicate, string operation)
        {
            var clock = Stopwatch.StartNew();
            while (!predicate())
            {
                Require(clock.ElapsedMilliseconds < 5000, operation + " timed out after five seconds.");
                Application.DoEvents(); Thread.Sleep(10);
            }
        }
        private static void Pump(int milliseconds)
        {
            var clock = Stopwatch.StartNew();
            do { Application.DoEvents(); Thread.Sleep(10); } while (clock.ElapsedMilliseconds < milliseconds);
        }
        private static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException(message); }
        private static void Near(float actual, float expected, string message)
        { Require(Math.Abs(actual - expected) < 1.1f, message + " (expected " + expected + ", got " + actual + ")"); }
    }
}
