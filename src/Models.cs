using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Threading;

namespace TraceBrowser
{
    // Shared contracts. Each stage owns its output; drawing never reparses HTML.
    public sealed class Node
    {
        private static int nextId;
        public readonly int Id = Interlocked.Increment(ref nextId);
        public string Tag;
        public string Text = "";
        public Node Parent;
        public readonly List<Node> Children = new List<Node>();
        public readonly Dictionary<string, string> Attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Node(string tag) { Tag = tag.ToLowerInvariant(); }
        public bool IsText { get { return Tag == "#text"; } }
        public string Attr(string name) { string value; return Attributes.TryGetValue(name, out value) ? value : ""; }
        public void Add(Node node) { node.Parent = this; Children.Add(node); }
        public IEnumerable<Node> Descendants()
        {
            var stack = new Stack<Node>(); stack.Push(this);
            while (stack.Count > 0) { var n = stack.Pop(); yield return n; for (int i = n.Children.Count - 1; i >= 0; i--) stack.Push(n.Children[i]); }
        }
        public string TextContent()
        {
            var b = new System.Text.StringBuilder();
            foreach (var n in Descendants()) if (n.IsText) b.Append(n.Text);
            return b.ToString();
        }
        public override string ToString()
        {
            if (IsText) return "#text " + (Text.Length > 55 ? Text.Substring(0, 55) + "..." : Text).Replace("\n", " ");
            return Tag + (Attr("id") == "" ? "" : "#" + Attr("id")) + (Attr("class") == "" ? "" : "." + Attr("class").Replace(" ", "."));
        }
    }
    public sealed class CssSource
    {
        public string Text, Url;
        public CssSource(string text, string url) { Text = text; Url = url; }
    }
    public sealed class ComputedStyle
    {
        public readonly Dictionary<string, string> Values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string Get(string property, string fallback) { string s; return Values.TryGetValue(property, out s) ? s : fallback; }
        public string Get(string property) { return Get(property, ""); }
        public float FontSize { get { return CssValues.Length(Get("font-size", "16px"), 16, 16, 16); } }
    }
    public static class CssValues
    {
        public static float Length(string raw, float reference, float em, float fallback)
        {
            if (String.IsNullOrWhiteSpace(raw)) return fallback;
            LengthNumber value;
            return new LengthParser(raw, reference, em, Double.NaN).TryParse(out value) ? (float)value.Value : fallback;
        }
        // Declaration validation uses a representative context; actual percentages
        // are retained until layout knows the containing block. Unitless nonzero
        // values remain useful to Length's callers, but are not CSS lengths.
        public static bool IsLengthValue(string raw)
        {
            LengthNumber value;
            return new LengthParser(raw, 100, 16, 100).TryParse(out value) && (value.Dimension || value.Value == 0);
        }
        public static bool IsNumberValue(string raw)
        {
            LengthNumber value;
            return new LengthParser(raw, 100, 16, 100).TryParse(out value) && !value.Dimension;
        }
        private struct LengthNumber
        {
            public double Value;
            public bool Dimension;
            public LengthNumber(double value, bool dimension) { Value = value; Dimension = dimension; }
        }
        // Small recursive-descent CSS math parser, deliberately limited to length
        // arithmetic. No script evaluator or browser code participates here.
        private sealed class LengthParser
        {
            private readonly string source;
            private readonly double reference, em, viewport;
            private int position, budget = 512;
            private bool valid = true;
            public LengthParser(string source, double reference, double em, double viewport)
            { this.source = source == null ? "" : source.Trim().ToLowerInvariant(); this.reference = reference; this.em = em; this.viewport = viewport; }
            public bool TryParse(out LengthNumber value)
            {
                value = new LengthNumber();
                if (source.Length == 0 || source.Length > 4096 || source[0] == '(') return false;
                // Bare arithmetic is valid only inside one of the supported math functions.
                value = Primary(0); Space();
                return valid && position == source.Length && Finite(value.Value);
            }
            private LengthNumber Sum(int depth)
            {
                LengthNumber a = Product(depth);
                while (valid)
                {
                    Space(); if (position >= source.Length || source[position] != '+' && source[position] != '-') break;
                    char operation = source[position++]; LengthNumber b = Product(depth);
                    if (a.Dimension != b.Dimension) valid = false;
                    a.Value = operation == '+' ? a.Value + b.Value : a.Value - b.Value;
                    if (!Finite(a.Value)) valid = false;
                }
                return a;
            }
            private LengthNumber Product(int depth)
            {
                LengthNumber a = Primary(depth);
                while (valid)
                {
                    Space(); if (position >= source.Length || source[position] != '*' && source[position] != '/') break;
                    char operation = source[position++]; LengthNumber b = Primary(depth);
                    if (operation == '*')
                    { if (a.Dimension && b.Dimension) valid = false; a.Value *= b.Value; a.Dimension |= b.Dimension; }
                    else
                    { if (b.Dimension || b.Value == 0) valid = false; else a.Value /= b.Value; }
                    if (!Finite(a.Value)) valid = false;
                }
                return a;
            }
            private LengthNumber Primary(int depth)
            {
                Space(); if (--budget < 0 || depth > 32 || position >= source.Length) { valid = false; return new LengthNumber(); }
                if (source[position] == '(')
                {
                    position++; LengthNumber grouped = Sum(depth + 1); Close(); return grouped;
                }
                if (Char.IsLetter(source[position]))
                {
                    int start = position; while (position < source.Length && Char.IsLetter(source[position])) position++;
                    string name = source.Substring(start, position - start);
                    if (position >= source.Length || source[position++] != '(' || name != "calc" && name != "min" && name != "max" && name != "clamp")
                    { valid = false; return new LengthNumber(); }
                    var arguments = new List<LengthNumber>();
                    arguments.Add(Sum(depth + 1)); Space();
                    while (valid && position < source.Length && source[position] == ',' && arguments.Count < 32)
                    { position++; arguments.Add(Sum(depth + 1)); Space(); }
                    Close(); LengthNumber result = arguments[0];
                    if (name == "calc" && arguments.Count != 1 || name == "clamp" && arguments.Count != 3) valid = false;
                    foreach (LengthNumber arg in arguments) if (arg.Dimension != result.Dimension) valid = false;
                    if (name == "min") foreach (LengthNumber arg in arguments) result.Value = Math.Min(result.Value, arg.Value);
                    if (name == "max") foreach (LengthNumber arg in arguments) result.Value = Math.Max(result.Value, arg.Value);
                    // Per CSS, the minimum wins if clamp's minimum exceeds its maximum.
                    if (name == "clamp" && arguments.Count == 3) result.Value = Math.Max(arguments[0].Value, Math.Min(arguments[1].Value, arguments[2].Value));
                    return result;
                }
                int numberStart = position;
                if (source[position] == '+' || source[position] == '-') position++;
                bool digit = false;
                while (position < source.Length && Char.IsDigit(source[position])) { position++; digit = true; }
                if (position < source.Length && source[position] == '.')
                { position++; while (position < source.Length && Char.IsDigit(source[position])) { position++; digit = true; } }
                if (!digit) { valid = false; return new LengthNumber(); }
                // Only consume an e as an exponent when followed by exponent digits;
                // otherwise it is the beginning of em.
                if (position < source.Length && source[position] == 'e')
                {
                    int e = position + 1; if (e < source.Length && (source[e] == '+' || source[e] == '-')) e++;
                    if (e < source.Length && Char.IsDigit(source[e]))
                    { position = e + 1; while (position < source.Length && Char.IsDigit(source[position])) position++; }
                }
                double number;
                if (!Double.TryParse(source.Substring(numberStart, position - numberStart), NumberStyles.Float, CultureInfo.InvariantCulture, out number)) valid = false;
                int unitStart = position; while (position < source.Length && Char.IsLetter(source[position])) position++;
                if (position < source.Length && source[position] == '%') position++;
                string unit = source.Substring(unitStart, position - unitStart); double scale = 1;
                if (unit == "px" || unit == "") { }
                else if (unit == "em") scale = em;
                else if (unit == "rem") scale = 16;
                else if (unit == "pt") scale = 96d / 72;
                else if (unit == "%") scale = reference / 100;
                else if (unit == "vw") scale = viewport / 100;
                else valid = false;
                number *= scale; if (!Finite(number)) valid = false;
                return new LengthNumber(number, unit != "");
            }
            private void Space() { while (position < source.Length && Char.IsWhiteSpace(source[position])) position++; }
            private void Close() { Space(); if (position >= source.Length || source[position++] != ')') valid = false; }
            private static bool Finite(double number) { return !Double.IsNaN(number) && !Double.IsInfinity(number) && Math.Abs(number) <= Single.MaxValue; }
        }
        public static Color ColorValue(string raw, Color fallback)
        {
            if (String.IsNullOrWhiteSpace(raw)) return fallback;
            string s = raw.Trim().ToLowerInvariant();
            if (s == "transparent") return Color.Transparent;
            try
            {
                if (s.StartsWith("rgb"))
                {
                    int a = s.IndexOf('('), b = s.IndexOf(')'); if (a < 0 || b <= a) return fallback;
                    string[] parts = s.Substring(a + 1, b - a - 1).Split(','); if (parts.Length < 3) return fallback;
                    int[] c = new int[3]; for (int i = 0; i < 3; i++) c[i] = (int)Math.Max(0, Math.Min(255, Length(parts[i], 255, 16, 0)));
                    int alpha = parts.Length > 3 ? (int)(255 * Math.Max(0, Math.Min(1, Length(parts[3], 1, 16, 1)))) : 255;
                    return Color.FromArgb(alpha, c[0], c[1], c[2]);
                }
                if (s.StartsWith("#") && s.Length == 4) s = "#" + s[1] + s[1] + s[2] + s[2] + s[3] + s[3];
                if (s.StartsWith("#") && s.Length == 9) return Color.FromArgb(Int32.Parse(s.Substring(7,2), NumberStyles.HexNumber), Int32.Parse(s.Substring(1,2),NumberStyles.HexNumber), Int32.Parse(s.Substring(3,2),NumberStyles.HexNumber),Int32.Parse(s.Substring(5,2),NumberStyles.HexNumber));
                return ColorTranslator.FromHtml(s);
            }
            catch { return fallback; }
        }
    }
    public sealed class ImageResource : IDisposable
    {
        public string Url, Error;
        public Bitmap Bitmap;
        public int IntrinsicWidth = 96, IntrinsicHeight = 64;
        public bool MetadataDecoded;
        public bool HasImage { get { return Bitmap != null || MetadataDecoded; } }
        public int Width { get { return Bitmap == null ? IntrinsicWidth : Bitmap.Width; } }
        public int Height { get { return Bitmap == null ? IntrinsicHeight : Bitmap.Height; } }
        public void Dispose() { if (Bitmap != null) { Bitmap.Dispose(); Bitmap = null; } }
    }
    public sealed class ResourceRecord
    {
        public string Url, Kind, Error;
        public int Status, Bytes;
        public long Milliseconds;
        public override string ToString() { return Kind + " " + Status + " " + Bytes + " bytes " + Milliseconds + " ms " + Url + (String.IsNullOrEmpty(Error) ? "" : " | " + Error); }
    }
    public sealed class LoadedPage : IDisposable
    {
        public string Url, BaseUrl, Source, Title, Error;
        public string FinalRequestMethod = "GET";
        public Node Document;
        public readonly List<CssSource> Stylesheets = new List<CssSource>();
        public readonly Dictionary<string, ImageResource> Images = new Dictionary<string, ImageResource>();
        public readonly List<ResourceRecord> Resources = new List<ResourceRecord>();
        public void Dispose() { foreach (var im in Images.Values) im.Dispose(); }
    }
    public sealed class LayoutBox
    {
        public Node Node;
        public RectangleF Bounds, Content;
        public RectangleF? Clip;
        public string Display;
    }
    public sealed class DisplayItem
    {
        public string Kind; // rect, border, roundrect, roundborder, text, image
        public RectangleF Bounds;
        public RectangleF? Clip;
        public Color Color;
        public string Text, FontFamily, ImageUrl, Href;
        public float FontSize = 16, Thickness = 1, Radius;
        public FontStyle FontStyle = FontStyle.Regular;
        public Node Node;
    }
    public sealed class HitRegion
    {
        public RectangleF Bounds;
        public Node Node;
        public string Href;
    }
    public sealed class LayoutResult
    {
        public readonly List<DisplayItem> Items = new List<DisplayItem>();
        public readonly List<LayoutBox> Boxes = new List<LayoutBox>();
        public readonly List<HitRegion> Links = new List<HitRegion>();
        public float Width, Height;
        public HitRegion HitTest(float x, float y)
        {
            for (int i = Links.Count - 1; i >= 0; i--) if (Links[i].Bounds.Contains(x,y)) return Links[i]; return null;
        }
        public Node NodeAt(float x, float y)
        {
            for (int i = Items.Count-1; i >= 0; i--) if (Items[i].Bounds.Contains(x,y) && (!Items[i].Clip.HasValue || Items[i].Clip.Value.Contains(x,y)) && Items[i].Node != null) return Items[i].Node;
            for (int i = Boxes.Count-1; i >= 0; i--) if (Boxes[i].Bounds.Contains(x,y) && (!Boxes[i].Clip.HasValue || Boxes[i].Clip.Value.Contains(x,y))) return Boxes[i].Node;
            return null;
        }
    }
    public static class Fonts
    {
        private static readonly Dictionary<string,string> ResolvedFamilies=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        public static Font Create(string family, float size, FontStyle style)
        {
            if (String.IsNullOrWhiteSpace(family)) family = "Segoe UI";
            family=ResolveFamily(family);
            size = Math.Max(.1f, Math.Min(160, size));
            try { return new Font(family, size, style, GraphicsUnit.Pixel); }
            catch { return new Font("Segoe UI", size, FontStyle.Regular, GraphicsUnit.Pixel); }
        }
        private static string ResolveFamily(string families)
        {
            lock(ResolvedFamilies)
            {
                string resolved;if(ResolvedFamilies.TryGetValue(families,out resolved)) return resolved;
                foreach(string raw in families.Split(','))
                {
                    string candidate=raw.Trim().Trim('\'', '"');
                    switch(candidate.ToLowerInvariant())
                    {
                        case "sans-serif":case "system-ui":case "-apple-system":case "blinkmacsystemfont":candidate="Segoe UI";break;
                        case "serif":candidate="Georgia";break;
                        case "monospace":case "ui-monospace":candidate="Consolas";break;
                    }
                    try
                    {
                        // Font(string) silently substitutes an unavailable face;
                        // FontFamily(string) lets us honor the next CSS fallback.
                        using(var face=new FontFamily(candidate)) resolved=face.Name;
                        ResolvedFamilies[families]=resolved;return resolved;
                    }
                    catch(ArgumentException) { }
                }
                ResolvedFamilies[families]="Segoe UI";return "Segoe UI";
            }
        }
        public static StringFormat Format()
        {
            var f = (StringFormat)StringFormat.GenericTypographic.Clone();
            f.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
            return f;
        }
    }
}
