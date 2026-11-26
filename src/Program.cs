using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace TraceBrowser
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
                BrowserForm.IsAuditMode=args.Length>0 && (args[0].EndsWith("test",StringComparison.Ordinal) || args[0]=="--screenshot" || args[0]=="--render" || args[0]=="--probe");
                if (args.Length>0 && args[0]=="--self-test") return SelfTests.Run(args.Length>1 ? args[1] : "test-results.txt");
                if (args.Length>0 && args[0]=="--ui-test") return UiChecks.Run(args.Length>1 ? args[1] : "ui-test-results.txt");
                if (args.Length>0 && args[0]=="--interaction-test") return NativeInteractionChecks.Run(args.Length>1 ? args[1] : "interaction-test-results.txt");
                if (args.Length>0 && args[0]=="--live-interaction-test") return NativeInteractionChecks.RunLive(args.Length>1 ? args[1] : "live-interaction-test-results.txt");
                if (args.Length>0 && args[0]=="--probe")
                {
                    if(args.Length<3) throw new ArgumentException("Usage: TraceBrowser.exe --probe URL report.txt");
                    using(var loader=new PageLoader()) using(var page=loader.Load(args[1],System.Threading.CancellationToken.None))
                    {
                        var report=new System.Text.StringBuilder(); report.AppendLine("Requested: "+args[1]); report.AppendLine("Final URL: "+page.Url); report.AppendLine("Title: "+page.Title); report.AppendLine("Error: "+page.Error);
                        foreach(var resource in page.Resources) report.AppendLine(resource.ToString());
                        File.WriteAllText(args[2],report.ToString()); return String.IsNullOrEmpty(page.Error) ? 0 : 2;
                    }
                }
                if (args.Length>0 && args[0]=="--render")
                {
                    if(args.Length<3) throw new ArgumentException("Usage: TraceBrowser.exe --render URL output.png [width]");
                    int width=args.Length>3 ? Int32.Parse(args[3]) : 1000;
                    using(var loader=new PageLoader()) using(var page=loader.Load(args[1],System.Threading.CancellationToken.None,null,null,width))
                    using(var measurement=new Bitmap(1,1)) using(var g=Graphics.FromImage(measurement))
                    {
                        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                        var styles=CssEngine.Compute(page.Document,SearchTheme.Sources(page,width),width);
                        var layout=LayoutEngine.Layout(page,styles,width,g);
                        using(var bitmap=new Bitmap(width,(int)Math.Min(8000,Math.Max(200,Math.Ceiling(layout.Height)))))
                        using(var paint=Graphics.FromImage(bitmap)) { paint.Clear(Color.White); Painter.Paint(paint,layout,page,new RectangleF(0,0,bitmap.Width,bitmap.Height)); bitmap.Save(args[2],ImageFormat.Png); }
                    }
                    return 0;
                }
                string firstPage=args.Length>0 && args[0]!="--screenshot" ? args[0] : args.Length>3 ? args[3] : null;
                var form=new BrowserForm(firstPage);
                if(args.Length>0 && args[0]=="--screenshot")
                {
                    form.ClientSize=new Size(1220,700);
                    string path=args.Length>1 ? args[1] : "browser.png";
                    form.PageReady += delegate
                    {
                        if(args.Length>2 && args[2]=="--inspect") { form.ToggleInspector(false); foreach(var n in form.Viewport.Page.Document.Descendants()) if(n.Tag=="h1") { form.InspectElement(n); break; } }
                        var timer=new Timer { Interval=600 }; timer.Tick += delegate { timer.Stop(); using(var bitmap=new Bitmap(form.Width,form.Height)) { form.DrawToBitmap(bitmap,new Rectangle(0,0,form.Width,form.Height)); bitmap.Save(path,ImageFormat.Png); } timer.Dispose(); form.Close(); }; timer.Start();
                    };
                }
                Application.Run(form); return 0;
            }
            catch(Exception ex) { File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"crash-log.txt"),ex.ToString()); return 1; }
        }
    }
}
