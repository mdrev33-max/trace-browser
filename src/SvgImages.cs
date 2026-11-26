using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml;

namespace TraceBrowser
{
    // Small SVG image decoder: owned XML interpretation, path geometry and painting.
    // No browser engine, scripts, external references, gradients, filters or CSS sheets.
    public static class SvgImages
    {
        private sealed class PaintStyle
        {
            public string Fill = "black", Stroke = "none", Color = "black", Rule = "nonzero", LineCap = "butt", LineJoin = "miter";
            public float StrokeWidth = 1, Opacity = 1, FillOpacity = 1, StrokeOpacity = 1;
            public bool DisplayNone, Invisible;
            public PaintStyle Copy() { return (PaintStyle)MemberwiseClone(); }
        }
        public static Bitmap Decode(byte[] bytes)
        {
            var document = new XmlDocument(); document.XmlResolver = null;
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 8 * 1024 * 1024 };
            using (var stream = new MemoryStream(bytes, false)) using (XmlReader reader = XmlReader.Create(stream, settings)) document.Load(reader);
            XmlElement root = document.DocumentElement;
            if (root == null || root.LocalName != "svg") throw new InvalidDataException("Image is not an SVG document.");
            float[] view = Numbers(root.GetAttribute("viewBox"));
            float width = Dimension(root.GetAttribute("width"), view.Length == 4 ? view[2] : 300);
            float height = Dimension(root.GetAttribute("height"), view.Length == 4 ? view[3] : 150);
            if (width <= 0 || height <= 0 || width > 4096 || height > 4096 || (double)width * height > 16000000)
                throw new InvalidDataException("SVG dimensions exceed the image limits.");
            var bitmap = new Bitmap(Math.Max(1,(int)Math.Ceiling(width)), Math.Max(1,(int)Math.Ceiling(height)), System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            try
            {
                var ids = new Dictionary<string, XmlElement>(StringComparer.Ordinal); int nodes = 0;
                foreach (XmlNode node in document.SelectNodes("//*"))
                { if (++nodes > 10000) throw new InvalidDataException("SVG node limit exceeded."); var element = node as XmlElement; if (element != null && element.GetAttribute("id").Length > 0) ids[element.GetAttribute("id")] = element; }
                using (Graphics graphics = Graphics.FromImage(bitmap))
                {
                    graphics.Clear(Color.Transparent); graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    if (view.Length == 4 && view[2] > 0 && view[3] > 0)
                    {
                        string aspect = root.GetAttribute("preserveAspectRatio");
                        float sx = width / view[2], sy = height / view[3];
                        if (aspect != "none")
                        {
                            float scale = aspect.IndexOf("slice", StringComparison.OrdinalIgnoreCase) >= 0 ? Math.Max(sx,sy) : Math.Min(sx,sy);
                            float x = (width-view[2]*scale)/2, y = (height-view[3]*scale)/2;
                            if (aspect.IndexOf("xMin",StringComparison.OrdinalIgnoreCase)>=0) x=0; else if(aspect.IndexOf("xMax",StringComparison.OrdinalIgnoreCase)>=0)x=width-view[2]*scale;
                            if (aspect.IndexOf("YMin",StringComparison.OrdinalIgnoreCase)>=0) y=0; else if(aspect.IndexOf("YMax",StringComparison.OrdinalIgnoreCase)>=0)y=height-view[3]*scale;
                            graphics.TranslateTransform(x,y); sx=sy=scale;
                        }
                        graphics.ScaleTransform(sx,sy); graphics.TranslateTransform(-view[0],-view[1]);
                    }
                    int budget = 10000; Draw(root,graphics,new PaintStyle(),ids,0,ref budget);
                }
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }
        private static float Dimension(string value,float fallback) { return CssValues.Length(value, fallback, 16, fallback); }
        private static float Number(XmlElement element,string name,float fallback) { return Dimension(element.GetAttribute(name),fallback); }
        private static float[] Numbers(string text)
        {
            var values = new List<float>();
            foreach(Match match in Regex.Matches(text ?? "", @"[-+]?(?:\d*\.\d+|\d+\.?\d*)(?:[eE][-+]?\d+)?"))
            {
                float value; if(!Single.TryParse(match.Value,NumberStyles.Float,CultureInfo.InvariantCulture,out value) || Single.IsInfinity(value) || Single.IsNaN(value) || Math.Abs(value)>1000000) throw new InvalidDataException("Invalid SVG numeric coordinate.");
                values.Add(value); if(values.Count>16384)throw new InvalidDataException("SVG coordinate limit exceeded.");
            }
            return values.ToArray();
        }
        private static PaintStyle Style(XmlElement element,PaintStyle parent)
        {
            PaintStyle answer=parent.Copy(); var attributes=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(XmlAttribute attribute in element.Attributes)attributes[attribute.LocalName]=attribute.Value;
            foreach(string declaration in element.GetAttribute("style").Split(';')) { int colon=declaration.IndexOf(':'); if(colon>=0)attributes[declaration.Substring(0,colon).Trim()]=declaration.Substring(colon+1).Trim(); }
            string value;
            if(attributes.TryGetValue("fill",out value))answer.Fill=value;
            if(attributes.TryGetValue("stroke",out value))answer.Stroke=value;
            if(attributes.TryGetValue("color",out value))answer.Color=value;
            if(attributes.TryGetValue("fill-rule",out value))answer.Rule=value;
            if(attributes.TryGetValue("stroke-linecap",out value))answer.LineCap=value;
            if(attributes.TryGetValue("stroke-linejoin",out value))answer.LineJoin=value;
            if(attributes.TryGetValue("display",out value))answer.DisplayNone=value=="none";
            if(attributes.TryGetValue("visibility",out value))answer.Invisible=value=="hidden"||value=="collapse";
            if(attributes.TryGetValue("stroke-width",out value))answer.StrokeWidth=Math.Max(0,Math.Min(10000,Dimension(value,1)));
            if(attributes.TryGetValue("opacity",out value))answer.Opacity*=Math.Max(0,Math.Min(1,Dimension(value,1)));
            if(attributes.TryGetValue("fill-opacity",out value))answer.FillOpacity=Math.Max(0,Math.Min(1,Dimension(value,1)));
            if(attributes.TryGetValue("stroke-opacity",out value))answer.StrokeOpacity=Math.Max(0,Math.Min(1,Dimension(value,1)));
            return answer;
        }
        private static Color Paint(string value,PaintStyle style,float alpha)
        {
            if(value.Equals("none",StringComparison.OrdinalIgnoreCase) || value.StartsWith("url(",StringComparison.OrdinalIgnoreCase))return Color.Transparent;
            Color color=CssValues.ColorValue(value.Equals("currentColor",StringComparison.OrdinalIgnoreCase)?style.Color:value,Color.Black);
            return Color.FromArgb(Math.Max(0,Math.Min(255,(int)Math.Round(color.A*style.Opacity*alpha))),color.R,color.G,color.B);
        }
        private static void Transform(Graphics graphics,string raw)
        {
            int count=0;
            foreach(Match transform in Regex.Matches(raw,@"([a-z]+)\s*\(([^)]*)\)",RegexOptions.IgnoreCase))
            {
                if(++count>32)throw new InvalidDataException("SVG transform limit exceeded.");
                float[] values=Numbers(transform.Groups[2].Value); string name=transform.Groups[1].Value.ToLowerInvariant();
                if(name=="translate" && values.Length>=1)graphics.TranslateTransform(values[0],values.Length>1?values[1]:0);
                else if(name=="scale" && values.Length>=1)graphics.ScaleTransform(values[0],values.Length>1?values[1]:values[0]);
                else if(name=="rotate" && values.Length>=1)
                { if(values.Length>=3)graphics.TranslateTransform(values[1],values[2]); graphics.RotateTransform(values[0]); if(values.Length>=3)graphics.TranslateTransform(-values[1],-values[2]); }
                else if(name=="matrix" && values.Length==6)using(var matrix=new Matrix(values[0],values[1],values[2],values[3],values[4],values[5]))graphics.MultiplyTransform(matrix);
                else if(name=="skewx" && values.Length==1)using(var matrix=new Matrix(1,0,(float)Math.Tan(values[0]*Math.PI/180),1,0,0))graphics.MultiplyTransform(matrix);
                else if(name=="skewy" && values.Length==1)using(var matrix=new Matrix(1,(float)Math.Tan(values[0]*Math.PI/180),0,1,0,0))graphics.MultiplyTransform(matrix);
            }
        }
        private static void Draw(XmlElement element,Graphics graphics,PaintStyle inherited,Dictionary<string,XmlElement> ids,int depth,ref int budget)
        {
            if(depth>64 || --budget<0)throw new InvalidDataException("SVG drawing depth/node limit exceeded.");
            string tag=element.LocalName;
            if(tag=="defs" || tag=="symbol" || tag=="clipPath" || tag=="mask" || tag=="script" || tag=="foreignObject" || tag=="linearGradient" || tag=="radialGradient")return;
            GraphicsState state=graphics.Save();
            try
            {
                Transform(graphics,element.GetAttribute("transform")); PaintStyle style=Style(element,inherited);
                if(style.DisplayNone)return;
                if(tag=="use")
                {
                    string reference=element.GetAttribute("href"); if(reference.Length==0)reference=element.GetAttribute("href","http://www.w3.org/1999/xlink");
                    XmlElement target;
                    if(reference.StartsWith("#") && ids.TryGetValue(reference.Substring(1),out target))
                    { graphics.TranslateTransform(Number(element,"x",0),Number(element,"y",0)); Draw(target,graphics,style,ids,depth+1,ref budget); }
                    return;
                }
                using(GraphicsPath path=Shape(element))
                {
                    if(!style.Invisible && path!=null && path.PointCount>0)
                    {
                        path.FillMode=style.Rule=="evenodd"?FillMode.Alternate:FillMode.Winding;
                        Color fill=Paint(style.Fill,style,style.FillOpacity),stroke=Paint(style.Stroke,style,style.StrokeOpacity);
                        if(fill.A>0 && tag!="line")using(var brush=new SolidBrush(fill))graphics.FillPath(brush,path);
                        if(stroke.A>0 && style.StrokeWidth>0)using(var pen=new Pen(stroke,style.StrokeWidth))
                        {
                            pen.StartCap=pen.EndCap=style.LineCap=="round"?LineCap.Round:style.LineCap=="square"?LineCap.Square:LineCap.Flat;
                            pen.LineJoin=style.LineJoin=="round"?LineJoin.Round:style.LineJoin=="bevel"?LineJoin.Bevel:LineJoin.Miter;
                            graphics.DrawPath(pen,path);
                        }
                    }
                }
                if(tag=="svg" || tag=="g" || tag=="a")foreach(XmlNode child in element.ChildNodes)
                { XmlElement childElement=child as XmlElement;if(childElement!=null)Draw(childElement,graphics,style,ids,depth+1,ref budget); }
            }
            finally { graphics.Restore(state); }
        }
        private static GraphicsPath Shape(XmlElement element)
        {
            string tag=element.LocalName;
            if(tag=="path")return Path(element.GetAttribute("d"));
            var path=new GraphicsPath();
            try
            {
                if(tag=="rect")
                {
                    float x=Number(element,"x",0),y=Number(element,"y",0),w=Number(element,"width",0),h=Number(element,"height",0);
                    if(w>0 && h>0)
                    {
                        float rx=Math.Min(w/2,Math.Max(0,Number(element,"rx",Number(element,"ry",0)))),ry=Math.Min(h/2,Math.Max(0,Number(element,"ry",rx)));
                        if(rx>0 && ry>0){path.AddArc(x,y,rx*2,ry*2,180,90);path.AddArc(x+w-rx*2,y,rx*2,ry*2,270,90);path.AddArc(x+w-rx*2,y+h-ry*2,rx*2,ry*2,0,90);path.AddArc(x,y+h-ry*2,rx*2,ry*2,90,90);path.CloseFigure();}
                        else path.AddRectangle(new RectangleF(x,y,w,h));
                    }
                }
                else if(tag=="circle" || tag=="ellipse")
                { float rx=Number(element,tag=="circle"?"r":"rx",0),ry=Number(element,tag=="circle"?"r":"ry",0);if(rx>0&&ry>0)path.AddEllipse(Number(element,"cx",0)-rx,Number(element,"cy",0)-ry,rx*2,ry*2); }
                else if(tag=="line")path.AddLine(Number(element,"x1",0),Number(element,"y1",0),Number(element,"x2",0),Number(element,"y2",0));
                else if(tag=="polygon" || tag=="polyline")
                {
                    float[] values=Numbers(element.GetAttribute("points"));var points=new List<PointF>();for(int i=0;i+1<values.Length;i+=2)points.Add(new PointF(values[i],values[i+1]));
                    if(points.Count>=2){path.AddLines(points.ToArray());if(tag=="polygon")path.CloseFigure();}
                }
                return path;
            }
            catch {path.Dispose();throw;}
        }
        private static GraphicsPath Path(string raw)
        {
            MatchCollection tokens=Regex.Matches(raw,@"[a-zA-Z]|[-+]?(?:\d*\.\d+|\d+\.?\d*)(?:[eE][-+]?\d+)?");
            if(tokens.Count>16384)throw new InvalidDataException("SVG path limit exceeded.");
            var path=new GraphicsPath();PointF point=new PointF(),start=new PointF(),control=new PointF();char command=' ',previous=' ';int index=0;
            try
            {
                while(index<tokens.Count)
                {
                    if(Char.IsLetter(tokens[index].Value[0]))command=tokens[index++].Value[0];
                    bool relative=Char.IsLower(command);char operation=Char.ToUpperInvariant(command);
                    if(operation=='Z'){path.CloseFigure();point=start;previous=command;command=' ';continue;}
                    int length=operation=='H'||operation=='V'?1:operation=='M'||operation=='L'||operation=='T'?2:operation=='S'||operation=='Q'?4:operation=='C'?6:operation=='A'?7:0;
                    if(length==0 || index+length>tokens.Count)throw new InvalidDataException("Unsupported or malformed SVG path command.");
                    var a=new float[length];for(int i=0;i<length;i++)
                    {if(Char.IsLetter(tokens[index].Value[0])||!Single.TryParse(tokens[index++].Value,NumberStyles.Float,CultureInfo.InvariantCulture,out a[i])||Single.IsInfinity(a[i])||Math.Abs(a[i])>1000000)throw new InvalidDataException("Invalid SVG path coordinate.");}
                    PointF next=new PointF();
                    if(operation=='H')next=new PointF((relative?point.X:0)+a[0],point.Y);
                    else if(operation=='V')next=new PointF(point.X,(relative?point.Y:0)+a[0]);
                    else next=new PointF((relative?point.X:0)+a[length-2],(relative?point.Y:0)+a[length-1]);
                    if(operation=='M'){path.StartFigure();point=start=next;command=relative?'l':'L';}
                    else if(operation=='L'||operation=='H'||operation=='V')path.AddLine(point,next);
                    else if(operation=='C')
                    {
                        PointF c1=new PointF(a[0]+(relative?point.X:0),a[1]+(relative?point.Y:0)),c2=new PointF(a[2]+(relative?point.X:0),a[3]+(relative?point.Y:0));
                        path.AddBezier(point,c1,c2,next);control=c2;
                    }
                    else if(operation=='S')
                    {
                        PointF c1=Char.ToUpperInvariant(previous)=='C'||Char.ToUpperInvariant(previous)=='S'?new PointF(2*point.X-control.X,2*point.Y-control.Y):point;
                        PointF c2=new PointF(a[0]+(relative?point.X:0),a[1]+(relative?point.Y:0));path.AddBezier(point,c1,c2,next);control=c2;
                    }
                    else if(operation=='Q'||operation=='T')
                    {
                        PointF c=operation=='Q'?new PointF(a[0]+(relative?point.X:0),a[1]+(relative?point.Y:0)):
                            Char.ToUpperInvariant(previous)=='Q'||Char.ToUpperInvariant(previous)=='T'?new PointF(2*point.X-control.X,2*point.Y-control.Y):point;
                        path.AddBezier(point,new PointF(point.X+2*(c.X-point.X)/3,point.Y+2*(c.Y-point.Y)/3),new PointF(next.X+2*(c.X-next.X)/3,next.Y+2*(c.Y-next.Y)/3),next);control=c;
                    }
                    else if(operation=='A')Arc(path,point,next,a[0],a[1],a[2],a[3]!=0,a[4]!=0);
                    point=next;previous=operation=='M'?(relative?'m':'M'):command;
                }
                return path;
            }
            catch {path.Dispose();throw;}
        }
        // SVG endpoint-to-center conversion, followed by bounded short line segments.
        // Formula: W3C SVG2 Implementation Notes B.2.4/B.2.5.
        private static void Arc(GraphicsPath path,PointF from,PointF to,float rawRx,float rawRy,float degrees,bool large,bool sweep)
        {
            double rx=Math.Abs(rawRx),ry=Math.Abs(rawRy);if(from==to)return;if(rx==0||ry==0){path.AddLine(from,to);return;}
            double phi=degrees*Math.PI/180,cos=Math.Cos(phi),sin=Math.Sin(phi),dx=(from.X-to.X)/2d,dy=(from.Y-to.Y)/2d;
            double xp=cos*dx+sin*dy,yp=-sin*dx+cos*dy,scale=xp*xp/(rx*rx)+yp*yp/(ry*ry);
            if(scale>1){scale=Math.Sqrt(scale);rx*=scale;ry*=scale;}
            double rx2=rx*rx,ry2=ry*ry,denom=rx2*yp*yp+ry2*xp*xp;
            double factor=(large==sweep?-1:1)*Math.Sqrt(Math.Max(0,(rx2*ry2-rx2*yp*yp-ry2*xp*xp)/denom));
            double cxp=factor*rx*yp/ry,cyp=-factor*ry*xp/rx,cx=cos*cxp-sin*cyp+(from.X+to.X)/2d,cy=sin*cxp+cos*cyp+(from.Y+to.Y)/2d;
            double ux=(xp-cxp)/rx,uy=(yp-cyp)/ry,vx=(-xp-cxp)/rx,vy=(-yp-cyp)/ry;
            double start=Math.Atan2(uy,ux),delta=Math.Atan2(ux*vy-uy*vx,ux*vx+uy*vy);
            if(!sweep&&delta>0)delta-=2*Math.PI;if(sweep&&delta<0)delta+=2*Math.PI;
            int segments=Math.Max(1,Math.Min(256,(int)Math.Ceiling(Math.Abs(delta)*Math.Max(1,Math.Sqrt(Math.Max(rx,ry))))));PointF previous=from;
            for(int i=1;i<=segments;i++)
            {double angle=start+delta*i/segments;PointF next=i==segments?to:new PointF((float)(cx+rx*Math.Cos(angle)*cos-ry*Math.Sin(angle)*sin),(float)(cy+rx*Math.Cos(angle)*sin+ry*Math.Sin(angle)*cos));path.AddLine(previous,next);previous=next;}
        }
    }
}
