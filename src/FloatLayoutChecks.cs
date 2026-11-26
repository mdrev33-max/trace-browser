using System;
using System.Collections.Generic;
using System.Drawing;

namespace TraceBrowser
{
    public static class FloatLayoutChecks
    {
        public static void Run(Action<string,Action> check)
        {
            check("Left floats leave adjacent text beside their margin box",delegate
            {
                using(var s=new Scene("<div id='float'>Side</div><p id='text'>Alpha beta gamma delta epsilon zeta eta theta iota kappa lambda mu nu xi omicron pi rho sigma tau upsilon phi chi psi omega.</p>","#float{float:left;width:100px;height:60px;margin-right:15px}p{margin:0}",300))
                {RectangleF f=s.Box("float").Bounds;bool beside=false,below=false;foreach(DisplayItem item in s.Layout.Items)if(item.Kind=="text" && Within(item.Node,s.Node("text"))){if(item.Bounds.Top<60){beside=true;Require(item.Bounds.Left>=f.Right+14.4f,"Text crossed float's margin edge");}else if(item.Bounds.Left<20)below=true;}Require(beside,"Text did not sit beside float");Require(below,"Text did not regain full width below float");}
            });
            check("Right floats reserve their side while clear both moves following blocks below",delegate
            {
                using(var s=new Scene("<div id='float'>Right</div><p id='text'>Adjacent text</p><div id='after'>Cleared</div>","#float{float:right;width:90px;height:70px;margin-left:10px}p{margin:0}#after{clear:both}",300))
                {Near(s.Box("float").Bounds.Right,300);Near(s.Box("after").Bounds.Top,70);foreach(DisplayItem item in s.Layout.Items)if(item.Kind=="text" && Within(item.Node,s.Node("text")))Require(item.Bounds.Right<=200.6f,"Text crossed right float");}
            });
            check("Adjacent left and right floats share a row when they fit",delegate
            {
                using(var s=new Scene("<div id='left'>L</div><div id='right'>R</div><p id='text'>Middle</p>","#left{float:left;width:80px;height:50px}#right{float:right;width:70px;height:50px}p{margin:0}",300))
                {Near(s.Box("left").Bounds.Top,s.Box("right").Bounds.Top);Near(s.Box("right").Bounds.Right,300);foreach(DisplayItem item in s.Layout.Items)if(item.Kind=="text" && Within(item.Node,s.Node("text")))Require(item.Bounds.Left>=79.4f && item.Bounds.Right<=230.6f,"Middle text overlaps a float");}
            });
            check("Floats that cannot fit drop below preceding floats",delegate
            {
                using(var s=new Scene("<div id='a'>A</div><div id='b'>B</div>","#a,#b{float:left;width:180px;height:40px}",300))
                {Near(s.Box("b").Bounds.Top,s.Box("a").Bounds.Bottom);Near(s.Box("b").Bounds.Left,0);}
            });
            check("Flow-root contains its floats and preserves following block position",delegate
            {
                using(var s=new Scene("<div id='root'><div id='float'>Float</div></div><div id='after'>After</div>","#root{display:flow-root}#float{float:left;width:100px;height:80px}",300))
                {Near(s.Box("root").Content.Height,80);Near(s.Box("after").Bounds.Top,80);}
            });
            check("Clearing one side respects that side's tallest float",delegate
            {
                using(var s=new Scene("<div id='left'>Left</div><div id='right'>Right</div><div id='after'>Clear left</div>","#left{float:left;width:80px;height:40px}#right{float:right;width:80px;height:90px}#after{clear:left;height:20px}",300))
                {Near(s.Box("after").Bounds.Top,40);}
            });
            check("Floated image links retain translated image and hit geometry",delegate
            {
                using(var s=new Scene("<a id='float' href='/picture'><img id='image' src='/ratio.png'></a><p>Image beside text</p>","#float{float:right;width:80px}#image{width:80px}p{margin:0}",300))
                {Near(s.Box("image").Bounds.Left,220);Near(s.Box("image").Bounds.Height,40);bool hit=false;foreach(HitRegion link in s.Layout.Links)if(link.Href=="/picture"){hit=true;Require(link.Bounds.Left>=219.4f,"Floated hit not translated");}Require(hit,"Floated link vanished");}
            });
            check("Nested floated elements contain their own float descendants",delegate
            {
                using(var s=new Scene("<div id='outer'><div id='inner'>Inner</div></div><div id='after'>After</div>","#outer{float:left;width:140px}#inner{float:left;width:100px;height:55px}#after{clear:both}",300))
                {Near(s.Box("outer").Bounds.Height,55);Near(s.Box("after").Bounds.Top,55);}
            });
        }
        private static void Require(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
        private static void Near(float actual,float expected){if(Math.Abs(actual-expected)>.6f)throw new InvalidOperationException("Expected "+expected+", got "+actual);}
        private static bool Within(Node n,Node ancestor){for(;n!=null;n=n.Parent)if(n==ancestor)return true;return false;}
        private sealed class Scene:IDisposable
        {
            private readonly LoadedPage page;public readonly LayoutResult Layout;
            public Scene(string html,string css,float width)
            {
                page=new LoadedPage{Document=HtmlParser.Parse("<body>"+html+"</body>"),BaseUrl="https://float.test/"};page.Images["https://float.test/ratio.png"]=new ImageResource{Url="https://float.test/ratio.png",Bitmap=new Bitmap(200,100)};
                var styles=CssEngine.Compute(page.Document,new List<CssSource>{new CssSource("body{margin:0;font:16px Arial}"+css,page.BaseUrl)},width);
                using(var bitmap=new Bitmap(1,1))using(var graphics=Graphics.FromImage(bitmap))Layout=LayoutEngine.Layout(page,styles,width,graphics);
            }
            public Node Node(string id){foreach(Node n in page.Document.Descendants())if(n.Attr("id")==id)return n;throw new InvalidOperationException("Missing node "+id);}
            public LayoutBox Box(string id){Node n=Node(id);foreach(LayoutBox box in Layout.Boxes)if(box.Node==n)return box;throw new InvalidOperationException("Missing box "+id);}
            public void Dispose(){page.Dispose();}
        }
    }
}
