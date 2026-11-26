using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using System.Threading;

namespace TraceBrowser
{
    public static class CssPerformanceChecks
    {
        public static void Run(Action<string, Action> check)
        {
            check("Indexed CSS preserves exhaustive cascade across combinators, fallbacks and source order", delegate
            {
                Node document = HtmlParser.Parse("<body><main id=container class='area'><h2 id=title>Title</h2>" +
                    "<p id='escaped:id' class='item active item' data-role='result'><a id=first href='/one'>One</a></p>" +
                    "<p id=second class='item muted' data-role='result'><a href='/two'>Two</a></p>" +
                    "<p id=third class='item active'><span>Three</span></p><input checked><div></div></main></body>");
                var sources = new List<CssSource> {
                    new CssSource("*{color:black;--gap:6px} [data-role]{margin-left:3px} :not(.muted){padding-top:2px}" +
                        "main > p.item{color:blue} h2 + .item{color:red} h2 ~ p{font-weight:700}" +
                        ".area .active{background-color:yellow} #second{color:green!important}" +
                        "#escaped\\:id{color:purple} a:any-link{font-size:15px} p:first-of-type{border:1px solid red}" +
                        "input:checked{width:20px} div:empty{height:10px} .item:not(#second){padding-left:var(--gap)}" +
                        "@media(min-width:700px){.active{margin-right:9px}}", "first.css"),
                    new CssSource("p{color:orange}.item{color:teal}.active{color:navy}.item{color:olive}" +
                        "#third.active,main #third{color:maroon}.item{padding-bottom:4px!important}", "second.css") };
                foreach (float width in new float[] { 600, 900 })
                {
                    long indexedAttempts, exhaustiveAttempts;
                    var indexed = CssEngine.ComputeForChecks(document, sources, width, true, CancellationToken.None, out indexedAttempts);
                    var exhaustive = CssEngine.ComputeForChecks(document, sources, width, false, CancellationToken.None, out exhaustiveAttempts);
                    EqualStyles(indexed, exhaustive);
                    Require(indexedAttempts < exhaustiveAttempts, "Candidate index did not discard irrelevant rules");
                }
            });
            check("Indexed CSS avoids document-times-rule matching on a large stylesheet", delegate
            {
                var html = new StringBuilder("<body><main>");
                var css = new StringBuilder("*{box-sizing:border-box} [data-active]{font-weight:700}");
                for (int i = 0; i < 1200; i++)
                {
                    css.Append(".unused").Append(i).Append("{margin-left:2px}#absent").Append(i).Append("{color:red}");
                    if (i < 180) html.Append("<p class='card card group").Append(i % 7).Append("' data-active>Item ").Append(i).Append("</p>");
                }
                for (int i = 0; i < 7; i++) css.Append("main > .group").Append(i).Append("{padding-left:").Append(i).Append("px}");
                css.Append(".card{color:blue}.card{color:green!important}p{line-height:1.4}");
                html.Append("</main></body>");
                Node document = HtmlParser.Parse(html.ToString());
                var sources = new List<CssSource> { new CssSource(css.ToString(), "large.css") };
                long indexedAttempts, exhaustiveAttempts;
                var indexed = CssEngine.ComputeForChecks(document, sources, 1000, true, CancellationToken.None, out indexedAttempts);
                var exhaustive = CssEngine.ComputeForChecks(document, sources, 1000, false, CancellationToken.None, out exhaustiveAttempts);
                EqualStyles(indexed, exhaustive);
                Require(indexedAttempts * 100 < exhaustiveAttempts,
                    "Rule candidates were not reduced by at least 100 times (" + indexedAttempts + " vs " + exhaustiveAttempts + ")");
            });
            check("CSS computation honors cancellation before work and between stylesheet sources", delegate
            {
                Node document = HtmlParser.Parse("<p>Cancellation</p>");
                using (var cancellation = new CancellationTokenSource())
                {
                    cancellation.Cancel(); bool caught = false;
                    try { CssEngine.Compute(document, new List<CssSource>(), 800, cancellation.Token); }
                    catch (OperationCanceledException) { caught = true; }
                    Require(caught, "Already-canceled CSS work completed instead of stopping");
                }
                using (var cancellation = new CancellationTokenSource())
                {
                    var sources = new CancelAfterSource(cancellation);
                    sources.Add(new CssSource("p{color:red}", "first.css"));
                    sources.Add(new CssSource("p{color:blue}", "second.css"));
                    bool caught = false;
                    try { CssEngine.Compute(document, sources, 800, cancellation.Token); }
                    catch (OperationCanceledException) { caught = true; }
                    Require(caught && sources.FirstSourceReturned, "Cancellation during a CSS request was ignored");
                }
            });
        }
        // Deterministically cancel after the first source has actually been consumed,
        // without a timing threshold or a thread that can outlive the test suite.
        private sealed class CancelAfterSource : List<CssSource>, IEnumerable<CssSource>
        {
            private readonly CancellationTokenSource cancellation;
            public bool FirstSourceReturned;
            public CancelAfterSource(CancellationTokenSource cancellation) { this.cancellation = cancellation; }
            IEnumerator<CssSource> IEnumerable<CssSource>.GetEnumerator()
            {
                for (int i = 0; i < Count; i++)
                {
                    if (i > 0) cancellation.Cancel();
                    FirstSourceReturned = true; yield return this[i];
                }
            }
            IEnumerator IEnumerable.GetEnumerator() { return ((IEnumerable<CssSource>)this).GetEnumerator(); }
        }
        private static void EqualStyles(Dictionary<Node, ComputedStyle> indexed, Dictionary<Node, ComputedStyle> exhaustive)
        {
            Require(indexed.Count == exhaustive.Count, "Computed node counts differ");
            foreach (var pair in exhaustive)
            {
                ComputedStyle actual;
                Require(indexed.TryGetValue(pair.Key, out actual), "Indexed styles omit a node");
                Require(actual.Values.Count == pair.Value.Values.Count, "Property counts differ for " + pair.Key);
                foreach (var property in pair.Value.Values)
                    Require(actual.Get(property.Key) == property.Value,
                        "Cascade differs for " + pair.Key + " property " + property.Key + ": " + actual.Get(property.Key) + " vs " + property.Value);
            }
        }
        private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    }
}
