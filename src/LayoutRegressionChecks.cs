using System;
using System.Collections.Generic;
using System.Drawing;

namespace TraceBrowser
{
    public static class LayoutRegressionChecks
    {
        public static void Run(Action<string,Action> check)
        {
            check("Automatic image max-height retains the intrinsic aspect ratio",delegate
            {
                using(var s=new Scene("<img id='target' src='/ratio.png'>","#target{max-height:50px}"))
                {Near(s.Box("target").Content.Width,100);Near(s.Box("target").Content.Height,50);}
            });
            check("Image border-box maximum height accounts for padding and borders",delegate
            {
                using(var s=new Scene("<img id='target' src='/ratio.png'>","#target{width:100px;box-sizing:border-box;padding:10px;max-height:40px}"))
                {Near(s.Box("target").Bounds.Height,40);Near(s.Box("target").Content.Height,20);Near(s.Box("target").Bounds.Width,100);}
            });
            check("Authored automatic image dimensions override HTML presentation hints",delegate
            {
                using(var s=new Scene("<img id='target' width='400' height='200' src='/ratio.png'>","#target{width:auto;height:auto}"))
                {Near(s.Box("target").Content.Width,200);Near(s.Box("target").Content.Height,100);}
                using(var s=new Scene("<img id='target' width='80' src='/ratio.png'>",""))
                {Near(s.Box("target").Content.Width,80);Near(s.Box("target").Content.Height,40);}
            });
            check("Automatic image max-width and max-height use the stricter ratio constraint",delegate
            {
                using(var s=new Scene("<img id='target' src='/ratio.png'>","#target{max-width:150px;max-height:50px}"))
                {Near(s.Box("target").Content.Width,100);Near(s.Box("target").Content.Height,50);}
            });
            check("Zero font size produces no painted glyphs and preserves following text",delegate
            {
                using(var s=new Scene("<span id='zero'>Invisible glyphs</span><span id='visible'>Visible</span>","#zero{font-size:0;line-height:0}"))
                {bool visible=false;foreach(DisplayItem item in s.Layout.Items)if(item.Kind=="text"){Require(item.Node.Parent.Attr("id")!="zero","Zero font emitted ink");if(item.Node.Parent.Attr("id")=="visible")visible=true;}Require(visible,"Visible sibling disappeared");}
            });
            check("Empty href is a real clickable same-document link",delegate
            {
                using(var s=new Scene("<a id='link' href=''>Current document</a>",""))
                {bool found=false;foreach(HitRegion hit in s.Layout.Links)if(hit.Href==""){found=true;Require(s.Layout.HitTest(hit.Bounds.Left+hit.Bounds.Width/2,hit.Bounds.Top+hit.Bounds.Height/2)!=null,"Empty href cannot hit-test");}Require(found,"Empty href discarded");}
            });
            check("Empty ID and named anchors retain fragment destination positions",delegate
            {
                using(var s=new Scene("<div id='before' style='height:80px'></div><a id='destination'></a><a name='legacy' id='named'></a><div id='after'>After</div>",""))
                {Near(s.Box("destination").Bounds.Top,80);Near(s.Box("named").Bounds.Top,80);Near(s.Box("after").Bounds.Top,80);Require(s.Box("destination").Bounds.Height==0,"Empty target invented layout space");}
            });
            check("Uppercase automatic margins center authored block widths",delegate
            {
                using(var s=new Scene("<div id='target'>Centered</div>","#target{width:200px;margin-left:AUTO;margin-right:AUTO}")) Near(s.Box("target").Bounds.Left,150);
            });
            check("Zero opacity suppresses descendant ink while preserving boxes and interaction",delegate
            {
                using(var s=new Scene("<div id='ghost'><a href='/hidden'>Duplicate hidden price</a></div><div id='target'>Real price</div>","#ghost{opacity:0;height:30px}"))
                {Near(s.Box("target").Bounds.Top,30);Require(s.Layout.Links.Count>0,"Opacity incorrectly disabled pointer interaction");foreach(DisplayItem item in s.Layout.Items)Require(item.Text==null || item.Text.IndexOf("Duplicate",StringComparison.Ordinal)<0,"Transparent accessibility text painted");}
            });
            check("Relative offsets translate wrapped link ink and hits without changing flow height",delegate
            {
                using(var s=new Scene("<div id='target'><a id='link' href='/real'>Moved link</a></div><div id='after'>After</div>","#target{position:relative;left:30px;top:10px;height:40px}"))
                {Near(s.Box("target").Bounds.Left,30);Near(s.Box("target").Bounds.Top,10);Near(s.Box("after").Bounds.Top,40);foreach(HitRegion hit in s.Layout.Links)Require(hit.Bounds.Left>=30 && hit.Bounds.Top>=10,"Relative link hit remained at old origin");}
            });
            check("Display contents contributes its children as flex and grid items",delegate
            {
                foreach(string mode in new[]{"flex","grid"})
                using(var s=new Scene("<div id='target'><div id='wrapper'><div id='a'>A</div><div id='b'>B</div></div><div id='c'>C</div></div>","#target{display:"+mode+";width:300px;grid-template-columns:repeat(3,100px)}#wrapper{display:contents}#a,#b,#c{width:100px;height:30px;flex:none}"))
                {Near(s.Box("a").Bounds.Top,s.Box("b").Bounds.Top);Near(s.Box("b").Bounds.Top,s.Box("c").Bounds.Top);Near(s.Box("b").Bounds.Left-s.Box("a").Bounds.Left,100);Near(s.Box("c").Bounds.Left-s.Box("b").Bounds.Left,100);foreach(LayoutBox box in s.Layout.Boxes)Require(box.Node.Attr("id")!="wrapper","Contents generated its own box");}
            });
            check("Picture media selection uses the viewport inside a narrow flex column",delegate
            {
                using(var page=new LoadedPage {Document=HtmlParser.Parse("<body><div id='row'><div id='column'><picture><source media='(min-width:900px)' srcset='/wide.png'><img id='image' src='/small.png'></picture></div></div></body>"),BaseUrl="https://picture.test/"})
                {
                    page.Images["https://picture.test/wide.png"]=new ImageResource {Url="https://picture.test/wide.png",Bitmap=new Bitmap(200,100)};
                    page.Images["https://picture.test/small.png"]=new ImageResource {Url="https://picture.test/small.png",Bitmap=new Bitmap(100,50)};
                    foreach(float viewport in new[]{1000f,800f})
                    {
                        var styles=CssEngine.Compute(page.Document,new List<CssSource>{new CssSource("body{margin:0}#row{display:flex}#column{width:500px;flex:none}",page.BaseUrl)},viewport);
                        using(var bitmap=new Bitmap(1,1))using(var graphics=Graphics.FromImage(bitmap))
                        {LayoutResult layout=LayoutEngine.Layout(page,styles,viewport,graphics);bool found=false;foreach(DisplayItem item in layout.Items)if(item.Kind=="image"){found=true;Require(item.ImageUrl==(viewport>=900 ? "https://picture.test/wide.png" : "https://picture.test/small.png"),"Picture media used the allocated column width");}Require(found,"Responsive image was not painted");}
                    }
                }
            });
            check("Closed details exposes its first summary while open details exposes all content",delegate
            {
                foreach(bool open in new[]{false,true})
                using(var s=new Scene("<details id='target'"+(open ? " open" : "")+"><summary id='heading'>Summary</summary><div id='content'>Expanded content</div><div id='positioned'>Positioned detail</div></details>","details,summary{display:block}#positioned{position:absolute;top:0;left:0}"))
                {
                    bool content=false,positioned=false;
                    foreach(DisplayItem item in s.Layout.Items)if(item.Kind=="text"){if(item.Text.IndexOf("Expanded",StringComparison.Ordinal)>=0)content=true;if(item.Text.IndexOf("Positioned",StringComparison.Ordinal)>=0)positioned=true;}
                    Require(content==open && positioned==open,"Closed details leaked ordinary or positioned content");Require(s.Box("heading").Bounds.Height>0,"Summary disappeared");
                }
            });
        }
        private static void Require(bool ok,string message) {if(!ok)throw new InvalidOperationException(message);}
        private static void Near(float actual,float expected) {if(Math.Abs(actual-expected)>.6f)throw new InvalidOperationException("Expected "+expected+", got "+actual);}
        private sealed class Scene:IDisposable
        {
            private readonly LoadedPage page;
            public readonly LayoutResult Layout;
            public Scene(string html,string css)
            {
                page=new LoadedPage {Document=HtmlParser.Parse("<body>"+html+"</body>"),BaseUrl="https://layout.test/"};
                page.Images["https://layout.test/ratio.png"]=new ImageResource {Url="https://layout.test/ratio.png",Bitmap=new Bitmap(200,100)};
                var styles=CssEngine.Compute(page.Document,new List<CssSource> {new CssSource("body{margin:0;font:16px Arial}"+css,page.BaseUrl)},500);
                using(var bitmap=new Bitmap(1,1))using(var graphics=Graphics.FromImage(bitmap)) Layout=LayoutEngine.Layout(page,styles,500,graphics);
            }
            public LayoutBox Box(string id) {foreach(LayoutBox box in Layout.Boxes)if(box.Node.Attr("id")==id)return box;throw new InvalidOperationException("Missing box "+id);}
            public void Dispose() {page.Dispose();}
        }
    }
}
