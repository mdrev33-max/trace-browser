using System;
using System.Drawing;
using System.Linq;
using System.Net;
using System.Text;

namespace TraceBrowser
{
    // Reader view copies genuine fetched article/main nodes into a simpler owned document.
    // It does not manufacture site content or execute scripts.
    public static class ReaderMode
    {
        public static LoadedPage Create(LoadedPage original)
        {return Create(original,System.Threading.CancellationToken.None);}
        public static LoadedPage Create(LoadedPage original,System.Threading.CancellationToken cancellation)
        {
            if(original==null || original.Document==null)return null;
            Node content=null;int best=-1,candidates=0;
            foreach(var node in original.Document.Descendants())
            {
                cancellation.ThrowIfCancellationRequested();if(node.Tag!="article" && node.Tag!="main")continue;
                int score=0,visited=0;foreach(var child in node.Descendants()){if((++visited&127)==0)cancellation.ThrowIfCancellationRequested();if(child.IsText)score+=child.Text.Length;if(visited>=100000)break;}
                if(score>best){best=score;content=node;}if(++candidates>=64)break;
            }
            if(content==null)return null;
            var page=new LoadedPage {Url=original.Url,BaseUrl=original.BaseUrl,Title="Reader: "+original.Title};
            var root=new Node("#document");var html=new Node("html");root.Add(html);var body=new Node("body");html.Add(body);body.Add(Copy(content,cancellation));page.Document=root;
            page.Stylesheets.Add(new CssSource("body{max-width:760px;margin:24px auto;padding:24px;color:#202124;background:white;font-family:Georgia;font-size:18px;line-height:1.6}h1{font-size:32px}h2{font-size:25px}h3{font-size:21px}p,ul,ol,pre,table{margin:14px 0}img{max-width:100%;height:auto}pre,code{font-family:Consolas;background:#f1f3f4}a{color:#1a0dab}nav,header,footer,aside,button,input,select,textarea{display:none}","trace:reader"));
            // The loader fetches/caches only images referenced by this smaller
            // document. No bitmaps are shared with or copied from the source tab.
            foreach(var resource in original.Resources)page.Resources.Add(resource);
            var source=new StringBuilder("<!doctype html><title>"+WebUtility.HtmlEncode(page.Title)+"</title>");Serialize(html,source,cancellation);page.Source=source.ToString();return page;
        }
        private static Node Copy(Node source,System.Threading.CancellationToken cancellation)
        {
            var target=new Node(source.Tag){Text=source.Text};var stack=new System.Collections.Generic.Stack<Tuple<Node,Node>>();stack.Push(Tuple.Create(source,target));int budget=100000;
            while(stack.Count>0)
            {
                cancellation.ThrowIfCancellationRequested();
                if(--budget<0)throw new InvalidOperationException("Reader document exceeds the node limit.");
                var pair=stack.Pop();foreach(var attribute in pair.Item1.Attributes)if(attribute.Key!="style" && attribute.Key!="class" && !attribute.Key.StartsWith("on",StringComparison.OrdinalIgnoreCase))pair.Item2.Attributes[attribute.Key]=attribute.Value;
                foreach(var child in pair.Item1.Children)if(child.Tag!="script" && child.Tag!="style" && child.Tag!="nav" && child.Tag!="header" && child.Tag!="footer" && child.Tag!="aside")
                {var copied=new Node(child.Tag){Text=child.Text};pair.Item2.Add(copied);stack.Push(Tuple.Create(child,copied));}
            }
            return target;
        }
        private static void Serialize(Node node,StringBuilder target,System.Threading.CancellationToken cancellation)
        {
            var stack=new System.Collections.Generic.Stack<Tuple<Node,bool>>();stack.Push(Tuple.Create(node,false));
            while(stack.Count>0)
            {
                cancellation.ThrowIfCancellationRequested();
                var entry=stack.Pop();Node item=entry.Item1;
                if(item.IsText){target.Append(WebUtility.HtmlEncode(item.Text));continue;}
                if(entry.Item2){target.Append("</").Append(item.Tag).Append('>');continue;}
                target.Append('<').Append(item.Tag);foreach(var attribute in item.Attributes)target.Append(' ').Append(attribute.Key).Append("=\"").Append(WebUtility.HtmlEncode(attribute.Value)).Append('"');target.Append('>');
                stack.Push(Tuple.Create(item,true));for(int i=item.Children.Count-1;i>=0;i--)stack.Push(Tuple.Create(item.Children[i],false));
            }
        }
    }
}
