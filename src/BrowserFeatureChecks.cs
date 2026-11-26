using System;
using System.Drawing;
using System.Linq;

namespace TraceBrowser
{
    public static class BrowserFeatureChecks
    {
        public static void Run(Action<string,Action> check)
        {
            check("Reader view preserves genuine article text and links and removes surrounding menus",delegate
            {
                using(var original=new LoadedPage {Url="https://fixture.test/doc",BaseUrl="https://fixture.test/",Title="Article",Document=HtmlParser.Parse("<body><nav>Menu outside</nav><main><h1>Actual article</h1><p>Ownership matters <a href='next'>Next page</a></p><nav>Inner menu</nav><script>fake()</script></main><footer>Footer</footer></body>")})
                using(var reader=ReaderMode.Create(original))
                {
                    Require(reader!=null,"Reader was not created");string text=reader.Document.TextContent();
                    Require(text.Contains("Actual article") && text.Contains("Ownership matters") && !text.Contains("Menu outside") && !text.Contains("Inner menu") && !text.Contains("fake()"),"Reader changed article or retained chrome/scripts");
                    Require(reader.Document.Descendants().Any(x=>x.Tag=="a" && UrlTools.Resolve(reader.BaseUrl,x.Attr("href"))=="https://fixture.test/next"),"Reader lost actual link destination");
                    Require(original.Document.TextContent().Contains("Inner menu"),"Reader mutated original DOM");
                }
            });
            check("Background image cover preserves aspect ratio and clips outside the box",delegate
            {
                using(var page=new LoadedPage())using(var bitmap=new Bitmap(100,100))using(var graphics=Graphics.FromImage(bitmap))
                {
                    var source=new Bitmap(20,10);using(var paint=Graphics.FromImage(source)){paint.Clear(Color.Red);paint.FillRectangle(Brushes.Blue,10,0,10,10);}page.Images["image"]=new ImageResource {Bitmap=source};
                    var layout=new LayoutResult {Width=100,Height=100};layout.Items.Add(new DisplayItem {Kind="background-image",ImageUrl="image",Bounds=new RectangleF(10,10,60,60),Text="cover\nno-repeat\ncenter center"});
                    graphics.Clear(Color.White);Painter.Paint(graphics,layout,page,new RectangleF(0,0,100,100));
                    Require(bitmap.GetPixel(12,40).R>220 && bitmap.GetPixel(67,40).B>220,"Cover did not preserve left/right image content");
                    Require(bitmap.GetPixel(5,40).ToArgb()==Color.White.ToArgb() && bitmap.GetPixel(75,40).ToArgb()==Color.White.ToArgb(),"Background escaped its box");
                }
            });
            check("Background image repeat tiles and zero font paints no glyph ink",delegate
            {
                using(var page=new LoadedPage())using(var bitmap=new Bitmap(60,40))using(var graphics=Graphics.FromImage(bitmap))
                {
                    var source=new Bitmap(8,8);using(var paint=Graphics.FromImage(source))paint.Clear(Color.Green);page.Images["image"]=new ImageResource {Bitmap=source};
                    var layout=new LayoutResult {Width=60,Height=40};layout.Items.Add(new DisplayItem {Kind="background-image",ImageUrl="image",Bounds=new RectangleF(0,0,40,40),Text="auto\nrepeat\n0% 0%"});
                    layout.Items.Add(new DisplayItem {Kind="text",Text="Zero",FontSize=0,Color=Color.Red,Bounds=new RectangleF(40,0,20,20)});
                    graphics.Clear(Color.White);Painter.Paint(graphics,layout,page,new RectangleF(0,0,60,40));
                    Require(bitmap.GetPixel(36,36).G==Color.Green.G,"Background failed to repeat");
                    for(int y=0;y<40;y++)for(int x=40;x<60;x++)Require(bitmap.GetPixel(x,y).ToArgb()==Color.White.ToArgb(),"Zero-size font painted ink");
                }
            });
            check("Reader copies and serializes deeply nested article nodes without recursion",delegate
            {
                using(var original=new LoadedPage {Url="https://fixture.test/",BaseUrl="https://fixture.test/",Title="Deep"})
                {
                    original.Document=new Node("#document");var article=new Node("article");original.Document.Add(article);Node parent=article;
                    for(int i=0;i<10000;i++){var child=new Node("div");parent.Add(child);parent=child;}parent.Add(new Node("#text"){Text="Deep real content"});
                    using(var reader=ReaderMode.Create(original))Require(reader.Source.Contains("Deep real content"),"Deep reader lost article content");
                }
            });
        }
        private static void Require(bool value,string message){if(!value)throw new InvalidOperationException(message);}
    }
}
