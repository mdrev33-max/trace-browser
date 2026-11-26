using System;
using System.Collections.Generic;

namespace TraceBrowser
{
    // Independent regression inputs taken from the v8 audit. These check cascade
    // results at stage boundaries rather than duplicating the parser's branches.
    public static class AuditCssChecks
    {
        public static void Run(Action<string, Action> check)
        {
            check("Audit CSS literal negative dimensions preserve the last valid declaration", delegate
            {
                ComputedStyle s=Style("width:200px;width:-10px;height:90px;height:-1px;min-width:20px;min-width:-1px;max-height:50px;max-height:-1px;padding-top:10px;padding-top:-2px;border-top-width:3px;border-top-width:-1px;font-size:18px;font-size:-5px;line-height:1.4;line-height:-1;margin-left:-20px");
                Equal(s,"width","200px");Equal(s,"height","90px");Equal(s,"min-width","20px");Equal(s,"max-height","50px");
                Equal(s,"padding-top","10px");Equal(s,"border-top-width","3px");Equal(s,"font-size","18px");Equal(s,"line-height","1.4");Equal(s,"margin-left","-20px");
                Equal(Style("width:200px;width:calc(10px - 20px)"),"width","calc(10px - 20px)");
            });
            check("Audit CSS invalid edge shorthand is discarded atomically", delegate
            {
                ComputedStyle s=Style("padding:10px;padding:20px bogus;margin:7px;margin:9px initial;border-width:2px;border-width:5px -1px;border-style:solid;border-style:dashed broken;border-color:red;border-color:blue bogus");
                foreach(string side in new[]{"top","right","bottom","left"})
                { Equal(s,"padding-"+side,"10px");Equal(s,"margin-"+side,"7px");Equal(s,"border-"+side+"-width","2px");Equal(s,"border-"+side+"-style","solid");Equal(s,"border-"+side+"-color","red"); }
                Equal(Style("padding:1px 2px 3px 4px"),"padding-left","4px");
            });
            check("Audit CSS invalid gap overflow border and font shorthand preserve prior styles", delegate
            {
                ComputedStyle s=Style("gap:8px 12px;gap:20px bogus;overflow:hidden;overflow:auto bogus;border:2px solid red;border:6px solid nonsense;font:700 18px/1.5 Arial;font:-2px MissingFace");
                Equal(s,"row-gap","8px");Equal(s,"column-gap","12px");Equal(s,"overflow-x","hidden");Equal(s,"overflow-y","hidden");
                Equal(s,"border-left-width","2px");Equal(s,"border-left-color","red");Equal(s,"font-size","18px");Equal(s,"font-weight","700");Equal(s,"font-family","Arial");
            });
            check("Audit CSS case-insensitive sizing keywords and zero font inheritance", delegate
            {
                Node doc=HtmlParser.Parse("<div id=parent><span id=child>Hidden text</span></div><div id=item>Other text</div>");
                var styles=CssEngine.Compute(doc,new List<CssSource>{new CssSource("#parent{font-size:0}#item{width:AuTo;height:AUTO;margin:0 AUTO;max-width:NoNe;background-image:url('MixedCase/Asset.PNG')}","fixture")},800);
                Equal(styles[Id(doc,"item")],"width","auto");Equal(styles[Id(doc,"item")],"height","auto");Equal(styles[Id(doc,"item")],"margin-left","auto");Equal(styles[Id(doc,"item")],"max-width","none");
                Equal(styles[Id(doc,"item")],"background-image","url('MixedCase/Asset.PNG')");
                Require(styles[Id(doc,"parent")].FontSize==0 && styles[Id(doc,"child")].FontSize==0,"Zero font size gained visible inherited size");
            });
            check("Audit CSS media screen width conditions re-evaluate instead of freezing", delegate
            {
                Node doc=HtmlParser.Parse("<div id=item>Responsive</div>");
                var sheets=new List<CssSource>{new CssSource("#item{color:red}@media (min-width:1200px){#item{color:blue}}@media only screen and (max-width:500px){#item{color:green}}@media print{#item{color:purple}}","fixture")};
                Equal(CssEngine.Compute(doc,sheets,800)[Id(doc,"item")],"color","red");
                Equal(CssEngine.Compute(doc,sheets,1300)[Id(doc,"item")],"color","blue");
                Equal(CssEngine.Compute(doc,sheets,400)[Id(doc,"item")],"color","green");
                Require(CssEngine.MediaMatches("not print",800),"Nonprint screen query excluded");
                Require(!CssEngine.MediaMatches("not screen and (min-width:600px)",800),"Negated matching screen query applied");
                Require(CssEngine.MediaMatches("not screen and (min-width:600px)",400),"Negated false screen condition excluded");
                Require(CssEngine.MediaMatches("print, screen and (min-width:50em)",800),"Comma/relative media branch excluded");
                Require(CssEngine.MediaMatches("",800) && CssEngine.MediaMatches(null,800),"Omitted HTML media qualifier was excluded");
                Equal(CssEngine.Compute(doc,new List<CssSource>{new CssSource("#item{color:red}@media {#item{color:blue}}","fixture")},800)[Id(doc,"item")],"color","red");
                Require(!CssEngine.MediaMatches("(prefers-unknown:thing)",800) && !CssEngine.MediaMatches("screen and",800) && !CssEngine.MediaMatches("screen and (min-width:12)",800),"Unsupported/malformed media query treated as supported");
            });
            check("Grid CSS defaults, bounded tracks and line shorthands resolve through cascade", delegate
            {
                ComputedStyle s=Style("display:grid;grid-template-columns:repeat(2,minmax(20px,1fr));grid-template-rows:40px auto;grid-column:2 / span 2;grid-row:-2 / -1;grid-auto-flow:column dense;justify-items:center;grid-template-columns:subgrid;grid-column:0 / 3");
                Equal(s,"display","grid");Equal(s,"grid-template-columns","repeat(2,minmax(20px,1fr))");Equal(s,"grid-template-rows","40px auto");
                Equal(s,"grid-column-start","2");Equal(s,"grid-column-end","span 2");Equal(s,"grid-row-start","-2");Equal(s,"grid-row-end","-1");Equal(s,"grid-auto-flow","column dense");Equal(s,"justify-items","center");
                Equal(Style(""),"grid-auto-rows","auto");Equal(Style(""),"grid-column-start","auto");
                Equal(Style("grid-template-columns:10vw 1fr"),"grid-template-columns","80px 1fr");
            });
            check("Empty authored href receives link defaults and matches link selectors", delegate
            {
                Node doc=HtmlParser.Parse("<a id=empty href=''>Reload this document</a><a id=plain>Plain anchor</a>");
                var styles=CssEngine.Compute(doc,new List<CssSource>{new CssSource("a:any-link{font-weight:bold}","fixture")},800);
                Equal(styles[Id(doc,"empty")],"font-weight","700");Equal(styles[Id(doc,"empty")],"cursor","pointer");
                Equal(styles[Id(doc,"plain")],"font-weight","400");
            });
            check("Single-layer background shorthand sets and resets the owned paint properties",delegate
            {
                ComputedStyle image=Style("background:url('MixedCase/Asset.PNG') center / cover no-repeat #123456");
                Equal(image,"background-image","url('MixedCase/Asset.PNG')");Equal(image,"background-size","cover");Equal(image,"background-position","center center");Equal(image,"background-repeat","no-repeat");Equal(image,"background-color","#123456");
                ComputedStyle reset=Style("background:url(a.png) right bottom / 20px 30px repeat-x red;background:blue");
                Equal(reset,"background-image","none");Equal(reset,"background-size","auto");Equal(reset,"background-position","0% 0%");Equal(reset,"background-repeat","repeat");Equal(reset,"background-color","blue");
                ComputedStyle positional=Style("background:rgba(255,0,0,.5) url(x.png) top right / 50vw auto repeat no-repeat");
                Equal(positional,"background-position","right top");Equal(positional,"background-size","400px auto");Equal(positional,"background-repeat","repeat no-repeat");
            });
            check("Background shorthand variables respect important and later longhand declarations",delegate
            {
                ComputedStyle s=Style("--paint:url('Case.PNG') center / cover no-repeat red;background:var(--paint);background-size:20px;background-position:bottom;opacity:calc(1 / 2)");
                Equal(s,"background-image","url('Case.PNG')");Equal(s,"background-size","20px");Equal(s,"background-position","center bottom");Equal(s,"background-color","red");Equal(s,"opacity","0.5");
                Equal(Style("background:var(--missing, blue)"),"background-color","blue");
                Equal(Style("background:red;background:var(--missing)"),"background-color","transparent");
                Equal(Style("background:red!important;background-image:url(x.png)"),"background-image","none");
                Node doc=HtmlParser.Parse("<div id=parent><div id=child>Text</div></div>");
                var styles=CssEngine.Compute(doc,new List<CssSource>{new CssSource("#parent{--paint:red;background:blue}#child{--paint:inherit;background:var(--paint)}","fixture")},800);
                Equal(styles[Id(doc,"child")],"background-color","red");
            });
            check("Unsupported multilayer or invalid background syntax preserves an earlier fallback",delegate
            {
                ComputedStyle s=Style("background:url(a.png) center / contain no-repeat red;background:url(b.png),url(c.png);background:linear-gradient(red,blue);background:url(d.png) left right / cover;background-repeat:repeat-x no-repeat;background-size:-5px;background-position:top bottom;background:red scroll scroll;background:#ggg");
                Equal(s,"background-image","url(a.png)");Equal(s,"background-size","contain");Equal(s,"background-position","center center");Equal(s,"background-repeat","no-repeat");Equal(s,"background-color","red");
                Equal(Style("color:red;color:rgb(bogus,0,0);color:#zzzzzz"),"color","red");
                Require(CssEngine.ValueWords("calc(100% - 20px) auto").Count==2,"Paint tokenizer split a math component");
            });
            check("Opacity rejects invalid dimensions and clamps numerical used values",delegate
            {
                Equal(Style("opacity:.5;opacity:20px"),"opacity","0.5");Equal(Style("opacity:-2"),"opacity","0");Equal(Style("opacity:3"),"opacity","1");Equal(Style(""),"opacity","1");
            });
            check("Named grid areas preserve identifiers and reject nonrectangular templates",delegate
            {
                ComputedStyle s=Style("grid-template-areas:'Head Head' 'Left Main';grid-area:Main;grid-template-areas:'Head Left' 'Left Head';grid-area:1 / 2;grid-template-columns:min-content minmax(20px,max-content)");
                Equal(s,"grid-template-areas","'Head Head' 'Left Main'");Equal(s,"grid-area","Main");Equal(s,"grid-template-columns","min-content minmax(20px,max-content)");
                Equal(Style("grid-template-areas:'a a' 'b'"),"grid-template-areas","none");
            });
            check("Is and where compound lists match with maximum and zero specificity",delegate
            {
                Node doc=HtmlParser.Parse("<main class=layout><p id=picked class=card>Text</p><p id=plain>Other</p></main>");
                string css=".layout :is(.card,#missing){color:red}.card{color:blue}:where(#picked){font-weight:700}.card{font-weight:400}:is(.card,:unsupported){margin-left:12px}:where(.layout) > :is(.card,:not(#picked)){padding-top:5px}";
                var styles=CssEngine.Compute(doc,new List<CssSource>{new CssSource(css,"fixture")},800);
                Equal(styles[Id(doc,"picked")],"color","red");Equal(styles[Id(doc,"picked")],"font-weight","400");Equal(styles[Id(doc,"picked")],"margin-left","12px");Equal(styles[Id(doc,"picked")],"padding-top","5px");
                Equal(styles[Id(doc,"plain")],"color","#17212e");Equal(styles[Id(doc,"plain")],"padding-top","5px");
            });
            check("Details and summary defaults remain overrideable by authored CSS",delegate
            {
                Node doc=HtmlParser.Parse("<details id=details><summary id=summary>More</summary><p>Body</p></details>");
                var defaults=CssEngine.Compute(doc,new List<CssSource>(),800);
                Equal(defaults[Id(doc,"details")],"display","block");Equal(defaults[Id(doc,"summary")],"display","block");Equal(defaults[Id(doc,"summary")],"cursor","pointer");
                var authored=CssEngine.Compute(doc,new List<CssSource>{new CssSource("#summary{display:inline;cursor:default}","fixture")},800);
                Equal(authored[Id(doc,"summary")],"display","inline");Equal(authored[Id(doc,"summary")],"cursor","default");
            });
        }
        private static ComputedStyle Style(string declarations)
        {
            Node doc=HtmlParser.Parse("<div id=item>Fixture</div>");
            return CssEngine.Compute(doc,new List<CssSource>{new CssSource("#item{"+declarations+"}","fixture")},800)[Id(doc,"item")];
        }
        private static Node Id(Node document,string id)
        {foreach(Node node in document.Descendants()) if(node.Attr("id")==id) return node;throw new InvalidOperationException("Missing #"+id);}
        private static void Equal(ComputedStyle style,string property,string value)
        {Require(style.Get(property)==value,property+": expected "+value+", got "+style.Get(property));}
        private static void Require(bool condition,string message)
        {if(!condition) throw new InvalidOperationException(message);}
    }
}
