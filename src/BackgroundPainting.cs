using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace TraceBrowser
{
    public static partial class Painter
    {
        private static void PaintBackgroundImage(Graphics graphics,LoadedPage page,DisplayItem item)
        {
            ImageResource image;if(item.ImageUrl==null || !page.Images.TryGetValue(item.ImageUrl,out image) || image.Bitmap==null)return;
            string[] fields=(item.Text??"").Split('\n');string size=fields.Length>0 ? fields[0].Trim().ToLowerInvariant() : "auto";
            string repeat=fields.Length>1 ? fields[1].Trim().ToLowerInvariant() : "repeat";
            string position=fields.Length>2 ? fields[2].Trim().ToLowerInvariant() : "0% 0%";
            RectangleF box=item.Bounds;float width=image.Width,height=image.Height;
            if(size=="cover" || size=="contain")
            {float factor=size=="cover" ? Math.Max(box.Width/width,box.Height/height) : Math.Min(box.Width/width,box.Height/height);width*=factor;height*=factor;}
            else
            {
                var parts=CssEngine.ValueWords(size);float w=width,h=height;
                if(parts.Count>0 && parts[0]!="auto")w=CssValues.Length(parts[0],box.Width,item.FontSize,width);
                if(parts.Count>1 && parts[1]!="auto")h=CssValues.Length(parts[1],box.Height,item.FontSize,height);
                else if(parts.Count>0 && parts[0]!="auto")h=w*height/width;
                if(parts.Count>1 && parts[0]=="auto" && parts[1]!="auto")w=h*width/height;
                width=w;height=h;
            }
            if(Single.IsNaN(width) || Single.IsNaN(height) || Single.IsInfinity(width) || Single.IsInfinity(height) || width<.1f || height<.1f || width>100000 || height>100000)return;
            var coordinates=CssEngine.ValueWords(position);
            string x=coordinates.Count>0 ? coordinates[0] : "0%",y=coordinates.Count>1 ? coordinates[1] : "center";
            if(x=="top" || x=="bottom"){string swap=y;y=x;x=swap;}
            float left=box.Left+BackgroundPosition(x,box.Width-width,item.FontSize),top=box.Top+BackgroundPosition(y,box.Height-height,item.FontSize);
            if(Single.IsNaN(left) || Single.IsNaN(top) || Single.IsInfinity(left) || Single.IsInfinity(top) || Math.Abs(left)>10000000 || Math.Abs(top)>10000000)return;
            bool repeatX=repeat=="repeat" || repeat=="repeat-x",repeatY=repeat=="repeat" || repeat=="repeat-y";
            var repeatParts=CssEngine.ValueWords(repeat);if(repeatParts.Count==2){repeatX=repeatParts[0]=="repeat";repeatY=repeatParts[1]=="repeat";}
            if(repeatX)left-=((float)Math.Ceiling((left-box.Left)/width))*width;
            if(repeatY)top-=((float)Math.Ceiling((top-box.Top)/height))*height;
            GraphicsState saved=graphics.Save();
            try
            {
                using(var clip=RoundedPath(box,item.Radius))graphics.SetClip(clip,CombineMode.Intersect);
                if(repeatX || repeatY)
                {
                    graphics.SetClip(new RectangleF(repeatX ? box.Left : left,repeatY ? box.Top : top,repeatX ? box.Width : width,repeatY ? box.Height : height),CombineMode.Intersect);
                    using(var brush=new TextureBrush(image.Bitmap,WrapMode.Tile))using(var transform=new Matrix(width/image.Width,0,0,height/image.Height,left,top))
                    {brush.Transform=transform;graphics.FillRectangle(brush,box);}return;
                }
                graphics.DrawImage(image.Bitmap,new RectangleF(left,top,width,height));
            }
            finally{graphics.Restore(saved);}
        }
        private static float BackgroundPosition(string value,float free,float em)
        {
            if(value=="center")return free/2;
            if(value=="right" || value=="bottom")return free;
            if(value=="left" || value=="top")return 0;
            return CssValues.Length(value,free,em,0);
        }
    }
}
