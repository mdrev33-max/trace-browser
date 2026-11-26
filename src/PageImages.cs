using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace TraceBrowser
{
    // Selection is repeated at layout width. Loading candidates in advance keeps resize
    // free of network I/O; the loader's image count/byte/pixel limits still apply.
    public static class PageImages
    {
        private sealed class Candidate { public string Address; public float Value; public bool Width; }
        private static List<Candidate> Candidates(string raw, string basis)
        {
            var answer = new List<Candidate>();
            // URLs may contain commas (Amazon image names and data URLs do).
            // URL collection ends at whitespace; trailing commas delimit a candidate.
            int offset = 0;
            while (offset < raw.Length && answer.Count < 32)
            {
                while (offset < raw.Length && (Char.IsWhiteSpace(raw[offset]) || raw[offset] == ',')) offset++;
                int start = offset;
                while (offset < raw.Length && !Char.IsWhiteSpace(raw[offset])) offset++;
                string url = raw.Substring(start, offset - start),descriptor="";
                if(url.EndsWith(",",StringComparison.Ordinal))url=url.TrimEnd(',');
                else
                {
                    int descriptorStart = offset;
                    while (offset < raw.Length && raw[offset] != ',') offset++;
                    descriptor = raw.Substring(descriptorStart, offset - descriptorStart).Trim();
                    if (offset < raw.Length) offset++;
                }
                float value = 1; bool width = false;
                if (descriptor.Length > 0)
                {
                    char unit = descriptor[descriptor.Length - 1];
                    if (unit != 'x' && unit != 'w' || !Single.TryParse(descriptor.Substring(0, descriptor.Length - 1), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out value) || value <= 0 || Single.IsInfinity(value) || Single.IsNaN(value)) continue;
                    width = unit == 'w';
                }
                string address = UrlTools.Resolve(basis, url);
                if (address.Length > 0) answer.Add(new Candidate { Address = address, Value = value, Width = width });
            }
            return answer;
        }
        private static bool TypeSupported(string type)
        {
            return String.IsNullOrWhiteSpace(type) || Regex.IsMatch(type.Trim(), @"^image/(?:png|jpe?g|gif|bmp|svg\+xml)$", RegexOptions.IgnoreCase);
        }
        public static IEnumerable<string> Addresses(LoadedPage page, Node image)
        {
            var unique = new HashSet<string>(StringComparer.Ordinal);
            string original = UrlTools.Resolve(page.BaseUrl, image.Attr("src"));
            if (image.Attr("src").Trim().Length > 0 && unique.Add(original)) yield return original;
            foreach (Candidate candidate in Candidates(image.Attr("srcset"), page.BaseUrl)) if (unique.Add(candidate.Address)) yield return candidate.Address;
            if (image.Parent != null && image.Parent.Tag == "picture")
                foreach (Node source in image.Parent.Children)
                {
                    if (source == image) break;
                    if (source.Tag != "source" || !TypeSupported(source.Attr("type"))) continue;
                    foreach (Candidate candidate in Candidates(source.Attr("srcset"), page.BaseUrl)) if (unique.Add(candidate.Address)) yield return candidate.Address;
                }
        }
        public static string Source(LoadedPage page, Node image, float viewportWidth)
        {
            string set = image.Attr("srcset"), sizes = image.Attr("sizes"); bool pictureSource=false;
            if (image.Parent != null && image.Parent.Tag == "picture")
                foreach (Node source in image.Parent.Children)
                {
                    if (source == image) break;
                    if (source.Tag == "source" && TypeSupported(source.Attr("type")) && CssEngine.MediaMatches(source.Attr("media"), viewportWidth) && source.Attr("srcset").Trim().Length > 0)
                    { set = source.Attr("srcset"); sizes = source.Attr("sizes"); pictureSource=true; break; }
                }
            List<Candidate> candidates = Candidates(set, page.BaseUrl);
            bool widthSet=false,hasOne=false;
            foreach(Candidate candidate in candidates){widthSet|=candidate.Width;hasOne|=!candidate.Width&&candidate.Value==1;}
            // The authored src participates as density 1 when an img density set
            // supplies only other densities. Picture sources own their entire set.
            if(!pictureSource && candidates.Count>0 && !widthSet && !hasOne && image.Attr("src").Trim().Length>0)
                candidates.Add(new Candidate{Address=UrlTools.Resolve(page.BaseUrl,image.Attr("src")),Value=1});
            Candidate chosen = null; float desired = SourceSize(sizes, viewportWidth);
            // Desktop raster output is measured in CSS pixels at density 1.
            foreach (Candidate candidate in candidates)
            {
                float density = candidate.Width ? candidate.Value / Math.Max(1, desired) : candidate.Value;
                if (chosen == null) { chosen = candidate; continue; }
                float previous = chosen.Width ? chosen.Value / Math.Max(1, desired) : chosen.Value;
                if (density >= 1 && (previous < 1 || density < previous) || density < 1 && previous < 1 && density > previous) chosen = candidate;
            }
            if (chosen != null) return chosen.Address;
            return image.Attr("src").Trim().Length==0?"":UrlTools.Resolve(page.BaseUrl, image.Attr("src"));
        }
        private static float SourceSize(string sizes, float viewport)
        {
            foreach (string raw in (sizes ?? "").Split(','))
            {
                string item = raw.Trim(); if (item.Length == 0) continue;
                Match match = Regex.Match(item, @"^(.*?)([-+]?\d*\.?\d+(?:px|vw|em|rem))$", RegexOptions.IgnoreCase);
                if (!match.Success || !CssEngine.MediaMatches(match.Groups[1].Value.Trim(), viewport)) continue;
                string size = match.Groups[2].Value;
                float number = size.EndsWith("vw", StringComparison.OrdinalIgnoreCase) ?
                    CssValues.Length(size.Substring(0,size.Length-2), 100, 16, -1) * viewport / 100 : CssValues.Length(size, viewport, 16, -1);
                if (number > 0) return number;
            }
            return viewport;
        }
        public static string Background(ComputedStyle style)
        {
            string image = style.Get("background-image");
            if (image.Length == 0) image = style.Get("background");
            Match match = Regex.Match(image, @"url\(\s*(?:""([^""]*)""|'([^']*)'|([^)]*))\s*\)", RegexOptions.IgnoreCase);
            return match.Success ? (match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Value.Trim()) : "";
        }
    }
}
