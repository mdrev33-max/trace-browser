using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;

namespace TraceBrowser
{
    // Network and rendering workers return complete, privately owned snapshots.
    // The UI installs one only after checking the tab's navigation generation.
    public sealed class PreparedPage
    {
        public LoadedPage Page;
        public Dictionary<Node, ComputedStyle> Styles;
        public LayoutResult Layout;
        public int ClientWidth, ClientHeight;
        public bool VerticalScroll, HorizontalScroll, NeedsReflow, ConservativeGutters;
        public float ZoomFactor = 1;
        public bool Fits(int width, int height) { return ClientWidth == width && ClientHeight == height; }
    }

    public static class PagePreparation
    {
        public static PreparedPage Build(LoadedPage page, int width, int height, int scrollWidth, CancellationToken cancellation)
        { return Build(page, width, height, scrollWidth, cancellation, 1, scrollWidth); }

        public static PreparedPage Build(LoadedPage page, int width, int height, int scrollWidth, CancellationToken cancellation, float zoomFactor, int horizontalScrollHeight)
        {
            zoomFactor = Math.Max(.5f, Math.Min(2, zoomFactor));
            var prepared = new PreparedPage { Page = page, ClientWidth = width, ClientHeight = height, ZoomFactor = zoomFactor };
            using (var bitmap = new Bitmap(1, 1)) using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                // A media query can make a scrollbar appear at one width and
                // disappear at the width that scrollbar creates. Detect that
                // cycle and reserve every observed gutter, then rebuild using
                // exactly those flags so geometry and hit coordinates agree.
                var seen = new HashSet<int>(); int observed = 0;
                for (int pass = 0; pass < 5; pass++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    int state = (prepared.VerticalScroll ? 1 : 0) | (prepared.HorizontalScroll ? 2 : 0);
                    seen.Add(state); observed |= state;
                    float available = BuildAtGutters(prepared, page, width, scrollWidth, zoomFactor, graphics, cancellation);
                    bool horizontal = prepared.Layout.Width > available + .5f;
                    float visibleHeight = Math.Max(1, (height - (prepared.HorizontalScroll ? horizontalScrollHeight : 0)) / zoomFactor);
                    bool vertical = prepared.Layout.Height > visibleHeight + .5f;
                    if (vertical == prepared.VerticalScroll && horizontal == prepared.HorizontalScroll) break;
                    int next = (vertical ? 1 : 0) | (horizontal ? 2 : 0); observed |= next;
                    if (seen.Contains(next) || pass == 4)
                    {
                        prepared.ConservativeGutters = true;
                        prepared.VerticalScroll = (observed & 1) != 0; prepared.HorizontalScroll = (observed & 2) != 0;
                        // Reserving an additional gutter may reveal overflow in
                        // the other direction. This fallback grows monotonically.
                        for (int fallback = 0; fallback < 3; fallback++)
                        {
                            available = BuildAtGutters(prepared, page, width, scrollWidth, zoomFactor, graphics, cancellation);
                            bool addHorizontal = !prepared.HorizontalScroll && prepared.Layout.Width > available + .5f;
                            visibleHeight = Math.Max(1, (height - (prepared.HorizontalScroll ? horizontalScrollHeight : 0)) / zoomFactor);
                            bool addVertical = !prepared.VerticalScroll && prepared.Layout.Height > visibleHeight + .5f;
                            if (!addHorizontal && !addVertical) break;
                            prepared.HorizontalScroll |= addHorizontal; prepared.VerticalScroll |= addVertical;
                        }
                        break;
                    }
                    prepared.VerticalScroll = vertical; prepared.HorizontalScroll = horizontal;
                }
            }
            cancellation.ThrowIfCancellationRequested();
            return prepared;
        }
        private static float BuildAtGutters(PreparedPage prepared, LoadedPage page, int width, int scrollWidth, float zoomFactor, Graphics graphics, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            float available = Math.Max(60, (width - (prepared.VerticalScroll ? scrollWidth : 0)) / zoomFactor);
            prepared.Styles = CssEngine.Compute(page.Document, SearchTheme.Sources(page, available), available, cancellation);
            prepared.Layout = LayoutEngine.Layout(page, prepared.Styles, available, graphics, cancellation);
            return available;
        }

        // Form values are mutable UI state. Clone only the DOM and image metadata
        // on the UI thread, then do CSS/layout against that private snapshot. No
        // worker accesses live attributes or an image bitmap being disposed.
        public static LoadedPage Snapshot(LoadedPage page, out Dictionary<Node, Node> originals)
        {
            originals = new Dictionary<Node, Node>();
            var copy = new LoadedPage { Url = page.Url, BaseUrl = page.BaseUrl, Source = page.Source, Title = page.Title, Error = page.Error, FinalRequestMethod = page.FinalRequestMethod };
            if (page.Document != null)
            {
                var clones = new Dictionary<Node, Node>();
                foreach (Node node in page.Document.Descendants())
                {
                    var clone = new Node(node.Tag) { Text = node.Text };
                    foreach (var attribute in node.Attributes) clone.Attributes[attribute.Key] = attribute.Value;
                    clones[node] = clone; originals[clone] = node;
                    if (node.Parent != null) clones[node.Parent].Add(clone); else copy.Document = clone;
                }
            }
            copy.Stylesheets.AddRange(page.Stylesheets);
            foreach (var image in page.Images)
                copy.Images[image.Key] = new ImageResource { Url = image.Value.Url, Error = image.Value.Error, IntrinsicWidth = image.Value.Width, IntrinsicHeight = image.Value.Height, MetadataDecoded = image.Value.HasImage };
            return copy;
        }

        public static void RestoreOriginalNodes(PreparedPage prepared, LoadedPage originalPage, Dictionary<Node, Node> originals)
        {
            var styles = new Dictionary<Node, ComputedStyle>();
            foreach (var item in prepared.Styles) { Node node; if (originals.TryGetValue(item.Key, out node)) styles[node] = item.Value; }
            prepared.Styles = styles;
            foreach (DisplayItem item in prepared.Layout.Items) { Node node; if (item.Node != null && originals.TryGetValue(item.Node, out node)) item.Node = node; }
            foreach (LayoutBox box in prepared.Layout.Boxes) { Node node; if (box.Node != null && originals.TryGetValue(box.Node, out node)) box.Node = node; }
            foreach (HitRegion link in prepared.Layout.Links) { Node node; if (link.Node != null && originals.TryGetValue(link.Node, out node)) link.Node = node; }
            prepared.Page = originalPage;
        }
    }
}
