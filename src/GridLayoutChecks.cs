using System;
using System.Collections.Generic;
using System.Drawing;

namespace TraceBrowser
{
    public static class GridLayoutChecks
    {
        public static void Run(Action<string,Action> check)
        {
            check("Grid allocates fixed and unequal fractional columns with gaps",delegate
            {
                using(var s=new Scene("<div id='grid'><div id='a'>A</div><div id='b'>B</div><div id='c'>C</div></div>","#grid{display:grid;width:500px;grid-template-columns:100px 1fr 2fr;gap:20px}",600))
                {Near(s.Box("a").Bounds.Width,100);Near(s.Box("b").Bounds.Width,120);Near(s.Box("c").Bounds.Width,240);Near(s.Box("c").Bounds.Right,s.Box("grid").Content.Right);}
            });
            check("Grid repeat and automatic rows use tallest cells before following content",delegate
            {
                using(var s=new Scene("<div id='grid'><div id='a'>A</div><div id='b'>B</div><div id='c'>C</div><div id='d'>D</div></div><div id='after'>After</div>","#grid{display:grid;width:330px;grid-template-columns:repeat(3,1fr);gap:12px 15px;align-items:start}#a{height:20px}#b{height:40px}#c{height:30px}#d{height:25px}",500))
                {Near(s.Box("a").Bounds.Width,100);Near(s.Box("b").Bounds.Left-s.Box("a").Bounds.Right,15);Near(s.Box("d").Bounds.Top-s.Box("b").Bounds.Bottom,12);Near(s.Box("grid").Content.Height,77);Require(s.Box("after").Bounds.Top>=s.Box("d").Bounds.Bottom-.6f,"Following block overlaps grid");}
            });
            check("Grid explicit column spans reserve cells before auto placement",delegate
            {
                using(var s=new Scene("<div id='grid'><div id='a'>Automatic</div><div id='wide'>Wide</div><div id='b'>Second</div></div>","#grid{display:grid;width:320px;grid-template-columns:repeat(3,100px);grid-auto-rows:30px;gap:10px}#wide{grid-column:2 / span 2;grid-row:1}",450))
                {Near(s.Box("wide").Bounds.Width,210);Near(s.Box("a").Bounds.Left,s.Box("grid").Content.Left);Near(s.Box("a").Bounds.Top,s.Box("wide").Bounds.Top);Near(s.Box("b").Bounds.Top-s.Box("a").Bounds.Top,40);}
            });
            check("Grid negative end line spans the explicit column set",delegate
            {
                using(var s=new Scene("<div id='grid'><div id='wide'>Wide</div><div id='a'>A</div></div>","#grid{display:grid;width:320px;grid-template-columns:repeat(3,100px);gap:10px}#wide{grid-column:1 / -1}",450))
                {Near(s.Box("wide").Bounds.Width,320);Require(s.Box("a").Bounds.Top>=s.Box("wide").Bounds.Bottom+9.4f,"Automatic item overlaps full-width span");}
            });
            check("Grid percentage tracks resolve against container content width",delegate
            {
                using(var s=new Scene("<div id='grid'><div id='a'>A</div><div id='b'>B</div><div id='c'>C</div></div>","#grid{display:grid;width:500px;grid-template-columns:25% 100px 1fr;column-gap:20px}",600))
                {Near(s.Box("a").Bounds.Width,125);Near(s.Box("b").Bounds.Width,100);Near(s.Box("c").Bounds.Width,235);}
            });
            check("Grid minmax fractions respect minima while distributing remaining space",delegate
            {
                using(var s=new Scene("<div id='grid'><div id='a'>A</div><div id='b'>B</div></div>","#grid{display:grid;width:300px;grid-template-columns:minmax(150px,1fr) 1fr;gap:10px}",450))
                {Near(s.Box("a").Bounds.Width,150);Near(s.Box("b").Bounds.Width,140);Near(s.Box("b").Bounds.Right,s.Box("grid").Content.Right);}
            });
            check("Grid fractional rows consume a definite content height",delegate
            {
                using(var s=new Scene("<div id='grid'><div id='a'>A</div><div id='b'>B</div></div>","#grid{display:grid;width:100px;height:200px;grid-template-columns:100px;grid-template-rows:1fr 2fr;row-gap:20px}",300))
                {Near(s.Box("a").Bounds.Height,60);Near(s.Box("b").Bounds.Height,120);Near(s.Box("b").Bounds.Bottom,s.Box("grid").Content.Bottom);}
            });
            check("Grid row spans include intervening gaps",delegate
            {
                using(var s=new Scene("<div id='grid'><div id='span'>Spanning</div><div id='a'>A</div><div id='b'>B</div></div>","#grid{display:grid;width:210px;grid-template-columns:100px 100px;grid-template-rows:30px 40px;gap:10px}#span{grid-row:1 / span 2;grid-column:1}",350))
                {Near(s.Box("span").Bounds.Height,80);Near(s.Box("a").Bounds.Height,30);Near(s.Box("b").Bounds.Height,40);Near(s.Box("b").Bounds.Top-s.Box("a").Bounds.Bottom,10);}
            });
            check("Grid centers authored item sizes within each cell",delegate
            {
                using(var s=new Scene("<div id='grid'><div id='a'>A</div></div>","#grid{display:grid;width:100px;grid-template-columns:100px;grid-template-rows:80px;justify-items:center;align-items:center}#a{width:40px;height:20px}",250))
                {Near(s.Box("a").Bounds.Left-s.Box("grid").Content.Left,30);Near(s.Box("a").Bounds.Top-s.Box("grid").Content.Top,30);Near(s.Box("a").Bounds.Width,40);Near(s.Box("a").Bounds.Height,20);}
            });
            check("Grid implicit row sizes and ordering preserve the document tree",delegate
            {
                using(var s=new Scene("<div id='grid'><div id='a'>A</div><div id='b'>B</div><div id='c'>C</div></div>","#grid{display:grid;width:100px;grid-template-columns:100px;grid-auto-rows:25px;row-gap:5px}#a{order:2}#b{order:-1}",250))
                {Near(s.Box("grid").Content.Height,85);Require(s.Box("b").Bounds.Top<s.Box("c").Bounds.Top && s.Box("c").Bounds.Top<s.Box("a").Bounds.Top,"Visual ordering failed");Require(s.Node("grid").Children[0].Attr("id")=="a","Grid mutated DOM order");}
            });
            check("Grid column auto-flow fills explicit rows before extending columns",delegate
            {
                using(var s=new Scene("<div id='grid'><div id='a'>A</div><div id='b'>B</div><div id='c'>C</div></div>","#grid{display:grid;width:210px;grid-template-rows:30px 30px;grid-auto-columns:100px;grid-auto-flow:column;gap:10px}",350))
                {Near(s.Box("a").Bounds.Left,s.Box("b").Bounds.Left);Near(s.Box("b").Bounds.Top-s.Box("a").Bounds.Bottom,10);Near(s.Box("c").Bounds.Left-s.Box("a").Bounds.Right,10);Near(s.Box("c").Bounds.Top,s.Box("a").Bounds.Top);}
            });
            check("Nested grids translate wrapped links and hit regions together",delegate
            {
                using(var s=new Scene("<div id='outer'><div id='side'>Side</div><div id='inner'><div id='heading'>Heading</div><a id='result' href='/real'>A long real hyperlink that must wrap into several lines</a></div></div>","#outer{display:grid;width:280px;grid-template-columns:90px 170px;gap:20px}#inner{display:grid;grid-template-columns:1fr;gap:8px}",450))
                {
                    RectangleF target=s.Box("result").Bounds;int hits=0;var lines=new HashSet<int>();
                    foreach(HitRegion hit in s.Layout.Links) if(hit.Href=="/real") {hits++;Require(Contains(target,hit.Bounds),"Hit region escaped translated link");Require(s.Layout.HitTest(hit.Bounds.Left+hit.Bounds.Width/2,hit.Bounds.Top+hit.Bounds.Height/2)!=null,"Translated link does not hit-test");}
                    foreach(DisplayItem item in s.Layout.Items) if(item.Kind=="text" && Within(item.Node,s.Node("result"))) {Require(Contains(target,item.Bounds),"Paint escaped translated link");lines.Add((int)Math.Round(item.Bounds.Top));}
                    Require(hits>0 && lines.Count>1,"Linked title did not wrap");Require(target.Top>=s.Box("heading").Bounds.Bottom+7.4f,"Nested grid gap lost");
                }
            });
            check("Automatic height fractional grid rows retain their content",delegate
            {
                using(var s=new Scene("<div id='grid'><div id='a'>First line</div><div id='b'>Second line</div></div><div id='after'>After</div>","#grid{display:grid;width:120px;grid-template-columns:1fr;grid-template-rows:1fr 1fr;gap:7px}",300))
                {Require(s.Box("a").Bounds.Height>10 && s.Box("b").Bounds.Height>10,"Indefinite fractions collapsed");Near(s.Box("b").Bounds.Top-s.Box("a").Bounds.Bottom,7);Require(s.Box("after").Bounds.Top>=s.Box("b").Bounds.Bottom-.6f,"Following block overlaps indefinite rows");}
            });
            check("Grid stretch respects item maximum border-box dimensions",delegate
            {
                using(var s=new Scene("<div id='grid'><div id='a'>A</div></div>","#grid{display:grid;width:100px;grid-template-columns:100px;grid-template-rows:80px}#a{box-sizing:border-box;padding:5px;max-width:60px;max-height:40px}",250))
                {Near(s.Box("a").Bounds.Width,60);Near(s.Box("a").Bounds.Height,40);}
            });
            check("Percentage grid rows in automatic-height containers retain content",delegate
            {
                using(var s=new Scene("<div id='grid'><div id='a'>A</div><div id='b'>B</div></div>","#grid{display:grid;width:100px;grid-template-columns:100px;grid-template-rows:50% 50%}",250))
                {Require(s.Box("a").Bounds.Height>10 && s.Box("b").Bounds.Height>10,"Indefinite percentage rows collapsed");Near(s.Box("b").Bounds.Top,s.Box("a").Bounds.Bottom);}
            });
            check("Named rectangular grid areas place sidebars across header and body rows",delegate
            {
                using(var s=new Scene("<div id='grid'><div id='heading'>Heading</div><div id='right'>Right</div><div id='content'>Content</div><div id='left'>Left</div></div>","#grid{display:grid;width:500px;grid-template-columns:100px 10px 280px 10px 100px;grid-template-rows:30px 70px;grid-template-areas:'left . heading . right' 'left . content . right'}#heading{grid-area:heading}#right{grid-area:right}#content{grid-area:content}#left{grid-area:left}",650))
                {Near(s.Box("left").Bounds.Left,s.Box("grid").Content.Left);Near(s.Box("left").Bounds.Height,100);Near(s.Box("heading").Bounds.Width,280);Near(s.Box("heading").Bounds.Left-s.Box("left").Bounds.Right,10);Near(s.Box("content").Bounds.Top-s.Box("heading").Bounds.Top,30);Near(s.Box("right").Bounds.Width,100);Near(s.Box("right").Bounds.Right,s.Box("grid").Content.Right);}
            });
            check("Grid explicit row lines beyond column limits retain their row positions",delegate
            {
                using(var s=new Scene("<div id='grid'><div id='a'>A</div></div>","#grid{display:grid;width:100px;grid-template-columns:100px;grid-auto-rows:1px}#a{grid-row:100;height:1px}",250))
                {Near(s.Box("a").Bounds.Top-s.Box("grid").Content.Top,99);Near(s.Box("grid").Content.Height,100);}
            });
            check("A tall spanning sidebar grows the flexible body row without stretching the header",delegate
            {
                using(var s=new Scene("<div id='grid'><div id='heading'>Heading</div><div id='content'>Content</div><div id='sidebar'>Sidebar</div></div>","#grid{display:grid;width:300px;grid-template-columns:100px 200px;grid-template-rows:min-content 1fr;grid-template-areas:'sidebar heading' 'sidebar content'}#heading{grid-area:heading;height:30px}#content{grid-area:content}#sidebar{grid-area:sidebar;height:300px}",450))
                {Near(s.Box("content").Bounds.Top-s.Box("heading").Bounds.Top,30);Near(s.Box("grid").Content.Height,300);}
            });
        }
        private static void Require(bool ok,string message) {if(!ok)throw new InvalidOperationException(message);}
        private static void Near(float actual,float expected) {if(Math.Abs(actual-expected)>.6f)throw new InvalidOperationException("Expected "+expected+", got "+actual);}
        private static bool Contains(RectangleF a,RectangleF b) {return b.Left>=a.Left-.6f && b.Top>=a.Top-.6f && b.Right<=a.Right+.6f && b.Bottom<=a.Bottom+.6f;}
        private static bool Within(Node n,Node ancestor) {for(;n!=null;n=n.Parent)if(n==ancestor)return true;return false;}
        private sealed class Scene:IDisposable
        {
            private readonly LoadedPage page;
            public readonly LayoutResult Layout;
            public Scene(string html,string css,float width)
            {
                page=new LoadedPage {Document=HtmlParser.Parse("<body>"+html+"</body>"),BaseUrl="https://grid.test/"};
                var styles=CssEngine.Compute(page.Document,new List<CssSource> {new CssSource("body{margin:0;font:16px Arial}"+css,page.BaseUrl)},width);
                using(var bitmap=new Bitmap(1,1))using(var graphics=Graphics.FromImage(bitmap)) Layout=LayoutEngine.Layout(page,styles,width,graphics);
            }
            public Node Node(string id) {foreach(Node n in page.Document.Descendants())if(n.Attr("id")==id)return n;throw new InvalidOperationException("Missing node "+id);}
            public LayoutBox Box(string id) {Node node=Node(id);foreach(LayoutBox box in Layout.Boxes)if(box.Node==node)return box;throw new InvalidOperationException("Missing box "+id);}
            public void Dispose() {page.Dispose();}
        }
    }
}
