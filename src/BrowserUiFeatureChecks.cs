using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace TraceBrowser
{
    public static class BrowserUiFeatureChecks
    {
        public static void Run(Action<string,Action> check)
        {
            check("Opt-in session restores active GET tab scroll and loads other tabs lazily",delegate
            {
                using(var form=new BrowserForm(null))
                {
                    var state=form.Storage.State;state.RestoreSession=true;
                    state.OpenTabs.Add(new StoredTab {Url="trace:about",Title="About"});state.OpenTabs.Add(new StoredTab {Url="trace:stress",Title="Stress",ScrollY=350});state.OpenTabs.Add(new StoredTab {Url="trace:welcome",Title="Welcome"});state.ActiveTabIndex=1;
                    form.Show();Wait(delegate{return form.TabCount==3 && form.ActiveTabIndex==1 && !form.IsNavigating && form.Viewport.Page!=null;});
                    Require(form.Viewport.Page.Url.EndsWith("/stress.html") && Math.Abs(form.Viewport.ScrollPosition-350)<2,"Active session scroll or URL lost");
                    form.SelectTab(0);Wait(delegate{return !form.IsNavigating && form.Viewport.Page!=null && form.Viewport.Page.Url.EndsWith("/about.html");});
                    Require(form.TabCount==3,"Lazy restore made an extra tab");form.Close();
                }
            });
            check("Large background values cannot crash painting and tiny repeat fills the full box",delegate
            {
                using(var page=new LoadedPage())using(var bitmap=new System.Drawing.Bitmap(100,100))using(var g=System.Drawing.Graphics.FromImage(bitmap))
                {
                    var tile=new System.Drawing.Bitmap(2,2);using(var paint=System.Drawing.Graphics.FromImage(tile))paint.Clear(System.Drawing.Color.Green);page.Images["tile"]=new ImageResource {Bitmap=tile};
                    var layout=new LayoutResult {Width=100,Height=100};layout.Items.Add(new DisplayItem {Kind="background-image",ImageUrl="tile",Bounds=new System.Drawing.RectangleF(0,0,100,100),Text="1e38px 1e38px\nrepeat\n0% 0%"});
                    Painter.Paint(g,layout,page,new System.Drawing.RectangleF(0,0,100,100));layout.Items[0].Text=".1px .1px\nrepeat\n0% 0%";Painter.Paint(g,layout,page,new System.Drawing.RectangleF(0,0,100,100));
                    Require(bitmap.GetPixel(90,90).G>60 && bitmap.GetPixel(90,90).R<50,"Tiny repeated image left a blank region");
                }
            });
        }
        private static void Wait(Func<bool> condition){var watch=Stopwatch.StartNew();while(!condition()){Require(watch.ElapsedMilliseconds<12000,"UI feature timed out");Application.DoEvents();Thread.Sleep(10);}}
        private static void Require(bool value,string message){if(!value)throw new InvalidOperationException(message);}
    }
}
