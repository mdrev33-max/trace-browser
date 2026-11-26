using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;

namespace TraceBrowser
{
    public static class ClippingChecks
    {
        public static void Run(Action<string,Action> check)
        {
            check("Font-family lists use the first installed CSS fallback",delegate
            {
                using(var font=Fonts.Create("Definitely Missing Trace Font, Arial, sans-serif",16,FontStyle.Regular))
                    Require(font.Name=="Arial","Missing first font ignored the available Arial fallback");
                using(var font=Fonts.Create("Definitely Missing Trace Font, monospace",16,FontStyle.Regular))
                    Require(font.Name=="Consolas","Generic fallback did not resolve to monospace");
            });
            check("Hidden accessibility text cannot overlap results or enlarge document scrolling",delegate
            {
                using(var scene=new Scene("<div id='sr'><a href='hidden'>Accessibility navigation instructions hidden from view</a></div><p id='result'>A readable search result</p>",
                    "#sr{width:1px;height:1px;overflow:hidden;color:red}p{margin:0}",400))
                {
                    Require(scene.Layout.Height<80,"Clipped letters still create a long scrolling page");
                    foreach(var hit in scene.Layout.Links) Require(hit.Bounds.Width<=1.01f && hit.Bounds.Height<=1.01f,"Hidden link escaped the one-pixel clip");
                    Require(scene.Layout.HitTest(2,35)==null,"Invisible accessibility text remains clickable");
                    scene.Paint();
                    for(int y=2;y<200;y++) for(int x=0;x<8;x++)
                    {Color pixel=scene.Bitmap.GetPixel(x,y);Require(!(pixel.R>pixel.G+50 && pixel.R>pixel.B+50),"Red hidden glyph painted over the result");}
                }
            });
            check("Nested overflow clips intersect paint and links in document coordinates",delegate
            {
                using(var scene=new Scene("<div id='outer'><div id='inner'><a href='visible'>This long linked phrase extends beyond both clipped boxes.</a></div></div><p>Following text</p>",
                    "#outer{width:90px;height:24px;overflow-x:visible;overflow:hidden;overflow:nonsense;padding:2px}#inner{width:130px;height:40px;overflow:clip;margin-left:20px}a{white-space:nowrap;color:red}p{margin:0}",360))
                {
                    RectangleF outer=scene.Box("outer").Bounds,inner=scene.Box("inner").Bounds;
                    Require(scene.Layout.Links.Count>0,"Visible part of clipped link disappeared");
                    foreach(var hit in scene.Layout.Links)
                        Require(Contains(outer,hit.Bounds) && Contains(inner,hit.Bounds),"Link outside nested clipping intersection");
                    foreach(var item in scene.Layout.Items) if(item.Kind=="text" && item.Href!=null)
                    {Require(item.Clip.HasValue,"Clipped text lacks paint clip");Require(Contains(outer,item.Clip.Value) && Contains(inner,item.Clip.Value),"Paint clip ignores ancestor");}
                    scene.Paint();
                    for(int y=0;y<25;y++) for(int x=96;x<320;x++) Require(scene.Bitmap.GetPixel(x,y).ToArgb()==Color.White.ToArgb(),"Glyph ink leaked beyond clip");
                    Require(scene.Layout.HitTest(100,10)==null,"Off-box text is clickable");
                }
            });
            check("Visibility preserves layout and allows explicitly visible descendants",delegate
            {
                using(var scene=new Scene("<div id='hidden'><a href='hidden'>Hidden words</a><a id='visible' href='visible'>Visible child</a></div><p id='next'>Following</p>",
                    "#hidden{visibility:hidden;height:60px;background:red}#visible{visibility:visible}p{margin:0}",400))
                {
                    Require(scene.Box("next").Bounds.Top>=59,"Visibility:hidden removed occupied layout space");
                    string text=scene.Text();Require(!text.Contains("Hidden") && text.Contains("Visible"),"Visibility inheritance/override incorrect");
                    foreach(var hit in scene.Layout.Links) Require(hit.Href=="visible","Invisible link remains clickable");
                    foreach(var item in scene.Layout.Items) Require(item.Kind!="rect" || item.Color.ToArgb()!=Color.Red.ToArgb(),"Hidden parent background painted");
                }
            });
            check("Clips follow inline-group placement and table vertical alignment",delegate
            {
                using(var scene=new Scene("<table><tr><td style='height:120px'>Tall</td><td style='vertical-align:bottom'><span id='clip'><a href='clip'>A long clipped inline control</a></span></td></tr></table>",
                    "table{width:300px}#clip{display:inline-block;width:70px;height:22px;overflow:hidden}a{white-space:nowrap}",420))
                {
                    RectangleF box=scene.Box("clip").Bounds;
                    Require(box.Top>60,"Table did not move the inline group");
                    Require(scene.Layout.Links.Count>0,"Translated visible link was lost");
                    foreach(var hit in scene.Layout.Links) Require(Contains(box,hit.Bounds),"Link clip stayed at pre-translation origin");
                    foreach(var item in scene.Layout.Items) if(item.Href!=null)
                        Require(item.Clip.HasValue && Contains(box,item.Clip.Value),"Paint clip stayed at pre-translation origin");
                }
            });
            check("Select values render once instead of dumping every option into results",delegate
            {
                using(var scene=new Scene("<select><option>All Regions</option><option selected>Canada</option><option>Argentina</option><option>Australia</option></select><select><option>Any Time</option><option>Past Day</option></select><input type='hidden' value='secret'><input type='text' value='discrete math'><input type='submit' value='Search'>",
                    "",600))
                {
                    string text=scene.Text();
                    Require(text.Contains("Canada") && text.Contains("Any Time") && text.Contains("discrete math") && text.Contains("Search"),"Current control values not painted");
                    Require(!text.Contains("Argentina") && !text.Contains("Australia") && !text.Contains("All Regions") && !text.Contains("Past Day") && !text.Contains("secret"),"Nonselected/hidden form text escaped");
                    Require(scene.Layout.Height<100,"Option lists expanded the page");
                }
            });
            check("Long input values and legacy clipping cannot spill over following content",delegate
            {
                using(var scene=new Scene("<input id='query' value='a very very very very very very long search query'><div id='sr'><a href='hidden'>An invisible legacy clipped link</a></div><p>After the field</p>",
                    "#query{width:100px}#sr{position:absolute;clip:rect(0,0,0,0);width:1px;height:1px}p{margin:0}",360))
                {
                    RectangleF content=scene.Box("query").Content;
                    foreach(var item in scene.Layout.Items) if(item.Node.Attr("id")=="query" && item.Kind=="text")
                        Require(item.Clip.HasValue && Contains(content,item.Clip.Value),"Input value overflows its field");
                    Require(scene.Layout.Links.Count==0,"Legacy fully clipped link remains clickable");
                    Require(scene.Layout.Height<100,"Legacy clipped content expands scrolling");
                }
            });
        }
        private static bool Contains(RectangleF outer,RectangleF inner)
        {return inner.Left>=outer.Left-.05f && inner.Top>=outer.Top-.05f && inner.Right<=outer.Right+.05f && inner.Bottom<=outer.Bottom+.05f;}
        private static void Require(bool value,string message) {if(!value) throw new InvalidOperationException(message);}
        private sealed class Scene:IDisposable
        {
            public readonly Bitmap Bitmap=new Bitmap(700,260);
            public readonly LoadedPage Page;
            public readonly LayoutResult Layout;
            private readonly Graphics graphics;
            public Scene(string body,string css,int width)
            {
                Page=new LoadedPage {Document=HtmlParser.Parse("<body>"+body+"</body>"),BaseUrl="https://test.invalid/"};
                var sources=new List<CssSource> {new CssSource("body{margin:0;font:16px Arial;background:white}"+css,"test")};
                graphics=Graphics.FromImage(Bitmap);graphics.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                Layout=LayoutEngine.Layout(Page,CssEngine.Compute(Page.Document,sources,width),width,graphics);
            }
            public LayoutBox Box(string id)
            {foreach(var box in Layout.Boxes) if(box.Node.Attr("id")==id) return box;throw new InvalidOperationException("Missing box "+id);}
            public string Text() {var s=new StringBuilder();foreach(var item in Layout.Items) if(item.Kind=="text")s.Append(item.Text);return s.ToString();}
            public void Paint() {graphics.Clear(Color.White);Painter.Paint(graphics,Layout,Page,new RectangleF(0,0,Bitmap.Width,Bitmap.Height));}
            public void Dispose() {graphics.Dispose();Bitmap.Dispose();Page.Dispose();}
        }
    }
}
