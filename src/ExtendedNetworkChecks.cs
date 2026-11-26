using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace TraceBrowser
{
    public static class ExtendedNetworkChecks
    {
        public static void Run(Action<string,Action> check)
        {
            check("HTML style/link media conditions survive loading and reevaluate at resize",delegate
            {
                WithFolder(delegate(string folder)
                {
                    File.WriteAllText(Path.Combine(folder,"wide.css"),"p{padding:20px}");
                    File.WriteAllText(Path.Combine(folder,"page.html"),"<style>p{color:red}</style><style media='(min-width:1200px)'>p{color:blue}</style><link rel=stylesheet media='(max-width:900px)' href=wide.css><p>Media</p>");
                    using(var loader=new PageLoader())using(var page=loader.Load(new Uri(Path.Combine(folder,"page.html")).AbsoluteUri,CancellationToken.None))
                    {
                        Node p=Find(page.Document,"p");var narrow=CssEngine.Compute(page.Document,page.Stylesheets,800);var wide=CssEngine.Compute(page.Document,page.Stylesheets,1300);
                        Require(narrow[p].Get("color")=="red" && wide[p].Get("color")=="blue","Media CSS was applied at the wrong width.");
                        Require(narrow[p].Get("padding-top")=="20px" && wide[p].Get("padding-top")!="20px","External media condition was lost.");
                    }
                });
            });
            check("CSS imports retain local source bases, parent order, and bounded cycles",delegate
            {
                WithFolder(delegate(string folder)
                {
                    Directory.CreateDirectory(Path.Combine(folder,"styles"));
                    File.WriteAllText(Path.Combine(folder,"styles","a.css"),"@import 'b.css';p{color:red;background-image:url(icon.svg)}");
                    File.WriteAllText(Path.Combine(folder,"styles","b.css"),"@import 'a.css';p{color:blue}");
                    File.WriteAllText(Path.Combine(folder,"styles","icon.svg"),"<svg xmlns='http://www.w3.org/2000/svg' width='20' height='10'><rect width='20' height='10' fill='red'/></svg>");
                    File.WriteAllText(Path.Combine(folder,"page.html"),"<link rel=stylesheet href=styles/a.css><p>Import</p>");
                    using(var loader=new PageLoader())using(var page=loader.Load(new Uri(Path.Combine(folder,"page.html")).AbsoluteUri,CancellationToken.None))
                    {
                        Node p=Find(page.Document,"p");var style=CssEngine.Compute(page.Document,page.Stylesheets,800)[p];
                        Require(style.Get("color")=="red","Imported CSS incorrectly overrode importing rules.");
                        string image=new Uri(Path.Combine(folder,"styles","icon.svg")).AbsoluteUri;
                        Require(PageImages.Background(style)==image && page.Images.ContainsKey(image) && page.Images[image].Bitmap!=null,"CSS background did not resolve against stylesheet URL/decode SVG.");
                        int imports=0,cycles=0;foreach(var record in page.Resources)if(record.Kind=="stylesheet"){imports++;if((record.Error??"").Contains("cycle"))cycles++;}
                        Require(imports<6 && cycles==1,"CSS import cycle was not bounded or diagnosed.");
                    }
                });
            });
            check("Responsive srcset chooses closest width and picture source on each layout width",delegate
            {
                var page=new LoadedPage{BaseUrl="https://fixture.test/",Document=HtmlParser.Parse("<picture><source media='(min-width:900px)' type='image/png' srcset='wide.png 1x'><img src='fallback.png' srcset='small.png 400w, large.png 1000w' sizes='50vw'></picture>")};
                Node image=Find(page.Document,"img");
                Require(PageImages.Source(page,image,800)=="https://fixture.test/small.png","Simple sizes width was ignored.");
                Require(PageImages.Source(page,image,850)=="https://fixture.test/large.png","Larger width did not select sufficient candidate.");
                Require(PageImages.Source(page,image,1000)=="https://fixture.test/wide.png","Picture media source was ignored.");
                page.Document=HtmlParser.Parse("<picture><source type='image/webp' srcset='unsupported.webp'><source srcset='plain.png'><img src='fallback.png'></picture>");image=Find(page.Document,"img");
                Require(PageImages.Source(page,image,400)=="https://fixture.test/plain.png","Unconditional picture source or unsupported type filtering failed.");
                page.Document=HtmlParser.Parse("<img src='normal.png' srcset='retina.png 2x'>");image=Find(page.Document,"img");
                Require(PageImages.Source(page,image,800)=="https://fixture.test/normal.png","Authored src did not participate as density1 fallback.");
                page.Document=HtmlParser.Parse("<img srcset='https://images.fixture.test/photo._AC_T1,QL80_.jpg 1x, https://images.fixture.test/photo._AC_T2,QL80_.jpg 2x'>");image=Find(page.Document,"img");
                Require(PageImages.Source(page,image,800)=="https://images.fixture.test/photo._AC_T1,QL80_.jpg","Commas inside actual imageURL were mistaken for candidate delimiters.");
            });
            check("Own SVG geometry decoder paints paths, curves, arcs and group transforms",delegate
            {
                string svg="<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 100 50' width='100' height='50'><rect width='100' height='50' fill='white'/><g transform='translate(10 0)' fill='red'><path d='M0 0H20V20H0Z'/></g><path fill='blue' d='M50 25a10 10 0 1 0 20 0a10 10 0 1 0 -20 0Z'/><path stroke='green' fill='none' stroke-width='3' d='M5 40 Q20 20 35 40 T65 40'/></svg>";
                using(Bitmap bitmap=SvgImages.Decode(Encoding.UTF8.GetBytes(svg)))
                {Require(bitmap.Width==100&&bitmap.Height==50,"SVG dimensions changed.");Require(bitmap.GetPixel(15,10).R>200&&bitmap.GetPixel(15,10).G<30,"Group path did not paint at transformed position.");Require(bitmap.GetPixel(60,25).B>200&&bitmap.GetPixel(60,25).R<30,"Elliptical arc path did not fill.");Require(bitmap.GetPixel(5,5).ToArgb()==Color.White.ToArgb(),"ViewBox alignment/background changed.");}
            });
            check("Image budget prioritizes viewport-selected images and background sprites over variants",delegate
            {
                WithFolder(delegate(string folder)
                {
                    string asset="<svg width='20' height='10'><rect width='20' height='10' fill='red'/></svg>";
                    var html=new StringBuilder("<style>");for(int i=0;i<8;i++){File.WriteAllText(Path.Combine(folder,"background-"+i+".svg"),asset);html.Append(".icon").Append(i).Append("{background-image:url(background-").Append(i).Append(".svg)}");}html.Append("</style>");
                    for(int i=0;i<40;i++)
                    {
                        for(int density=0;density<3;density++)File.WriteAllText(Path.Combine(folder,"asset-"+i+"-"+density+".svg"),asset);
                        html.Append("<img src='asset-").Append(i).Append("-0.svg' srcset='asset-").Append(i).Append("-1.svg 1x, asset-").Append(i).Append("-2.svg 2x'>");
                    }
                    File.WriteAllText(Path.Combine(folder,"priority.html"),html.ToString());
                    using(var loader=new PageLoader())using(var page=loader.Load(new Uri(Path.Combine(folder,"priority.html")).AbsoluteUri,CancellationToken.None,null,null,800))
                    {
                        int decoded=0;var diagnostics=new StringBuilder();foreach(var image in page.Images.Values)if(image.Bitmap!=null)decoded++;else if(diagnostics.Length<1500)diagnostics.Append(image.Url).Append(": ").Append(image.Error).Append("; ");Require(decoded==48,"Download cap/prioritized image coverage changed: decoded="+decoded+". "+diagnostics);
                        foreach(Node node in page.Document.Descendants())if(node.Tag=="img")Require(page.Images[PageImages.Source(page,node,800)].Bitmap!=null,"Unused density variants exhausted cap before selected image.");
                        for(int i=0;i<8;i++)Require(page.Images[UrlTools.Resolve(page.BaseUrl,"background-"+i+".svg")].Bitmap!=null,"Background sprite reserve was consumed by image variants.");
                    }
                });
            });
            check("SVG XML and dimensions enforce non-networked bounded decoding",delegate
            {
                RejectSvg("<!DOCTYPE svg [<!ENTITY x SYSTEM 'file:///invalid'>]><svg>&x;</svg>");
                RejectSvg("<svg width='100000' height='100000'><rect width='2' height='2'/></svg>");
                using(Bitmap bitmap=SvgImages.Decode(Encoding.UTF8.GetBytes("<svg width='20' height='10'><use href='https://invalid.test/external.svg'/><script>anything</script></svg>")))Require(bitmap.GetPixel(5,5).A==0,"External use/script unexpectedly painted.");
                WithFolder(delegate(string folder)
                {
                    string svg="<svg width='10' height='10'><rect width='10' height='10' style='fill:red;--example:100%'/></svg>";
                    string address="data:image/svg+xml;utf8,"+Uri.EscapeDataString(svg).Replace("100%25","100%");
                    File.WriteAllText(Path.Combine(folder,"data.html"),"<img src=\""+address+"\">");
                    using(var loader=new PageLoader())using(var page=loader.Load(new Uri(Path.Combine(folder,"data.html")).AbsoluteUri,CancellationToken.None))
                    {Require(page.Images.ContainsKey(address)&&page.Images[address].Bitmap!=null&&page.Images[address].Bitmap.GetPixel(5,5).R>200,"Literal percent in image dataURL was incorrectly rejected.");}
                });
            });
            check("Resource cache bounds freshness and stores only explicitly public GET resources",delegate
            {
                using(var server=new CacheServer())using(var loader=new PageLoader())
                {
                    using(var a=loader.Load(server.Root,CancellationToken.None)){}
                    using(var b=loader.Load(server.Root,CancellationToken.None)){}
                    Require(server.Count("/")==2,"Main document was cached.");
                    Require(server.Count("/public.css")==1,"Fresh explicit public CSS was fetched twice.");
                    Require(server.Count("/private.css")==2&&server.Count("/old.css")==2,"No-store/stale CSS was cached.");
                    loader.ClearResourceCache();using(var c=loader.Load(server.Root,CancellationToken.None)){}
                    Require(server.Count("/public.css")==2,"Clear cache retained resource response.");
                }
                var cache=new ResourceCache();ResourceCache.Entry entry;
                cache.Put("expired",new ResourceCache.Entry{Bytes=new byte[1]},TimeSpan.FromMilliseconds(1));Thread.Sleep(5);Require(!cache.TryGet("expired",out entry),"Expired cache entry remained fresh.");
                for(int i=0;i<150;i++)cache.Put(i.ToString(),new ResourceCache.Entry{Bytes=new byte[1]},TimeSpan.FromMinutes(1));Require(!cache.TryGet("0",out entry)&&cache.TryGet("149",out entry),"Entry count did not evict least recently used resource.");
            });
            check("Persistent cookies retain explicit expiry/security/path and exclude session cookies",delegate
            {
                WithFolder(delegate(string folder)
                {
                    string path=Path.Combine(folder,"cookies.xml");Uri uri=new Uri("https://accounts.fixture.test/login/start");
                    var jar=new CookieContainer();var store=new PersistentCookies(jar,path);
                    string persistent="token=keep; Path=/login; Expires="+DateTime.UtcNow.AddDays(2).ToString("R")+"; Secure; HttpOnly";
                    jar.SetCookies(uri,persistent);jar.SetCookies(uri,"temporary=session; Path=/login");store.Remember(uri,new[]{persistent,"temporary=session; Path=/login"});store.Save();
                    var reopened=new CookieContainer();var restored=new PersistentCookies(reopened,path);Cookie token=reopened.GetCookies(uri)["token"];
                    Require(token!=null&&token.Value=="keep"&&token.Secure&&token.HttpOnly&&token.Path=="/login","Persistent cookie attributes were lost.");
                    Require(reopened.GetCookies(uri)["temporary"]==null,"Session cookie was persisted.");
                    Require(reopened.GetCookies(new Uri("https://sub.accounts.fixture.test/login"))["token"]==null,"Host-only cookie leaked to a subdomain after restart.");
                    restored.Save();
                });
            });
        }
        private static void WithFolder(Action<string> action)
        {string folder=Path.Combine(Path.GetTempPath(),"trace-network-check-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);try{action(folder);}finally{try{Directory.Delete(folder,true);}catch{}}}
        private static void RejectSvg(string svg){bool rejected=false;try{using(var bitmap=SvgImages.Decode(Encoding.UTF8.GetBytes(svg))) {}}catch(Exception){rejected=true;}Require(rejected,"Invalid/unsafe SVG was accepted.");}
        private static Node Find(Node root,string tag){foreach(Node node in root.Descendants())if(node.Tag==tag)return node;throw new InvalidOperationException("Missing fixture element.");}
        private static void Require(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
        private sealed class CacheServer:IDisposable
        {
            private readonly TcpListener listener=new TcpListener(IPAddress.Loopback,0);private readonly Thread accept;private readonly Dictionary<string,int> counts=new Dictionary<string,int>();public readonly string Root;
            public CacheServer(){listener.Start();Root="http://127.0.0.1:"+((IPEndPoint)listener.LocalEndpoint).Port+"/";accept=new Thread(Accept){IsBackground=true};accept.Start();}
            public int Count(string path){lock(counts){int count;return counts.TryGetValue(path,out count)?count:0;}}
            private void Accept(){try{while(true){TcpClient client=listener.AcceptTcpClient();ThreadPool.QueueUserWorkItem(delegate{Serve(client);});}}catch(SocketException){}catch(ObjectDisposedException){}}
            private void Serve(TcpClient client)
            {
                try{using(client)using(var stream=client.GetStream())using(var reader=new StreamReader(stream,Encoding.ASCII,false,1024,true))
                {
                    client.ReceiveTimeout=2000;string first=reader.ReadLine();if(first==null)return;string path=first.Split(' ')[1];Uri absolute;if(Uri.TryCreate(path,UriKind.Absolute,out absolute))path=absolute.PathAndQuery;
                    while(!String.IsNullOrEmpty(reader.ReadLine())){}lock(counts){int count;counts.TryGetValue(path,out count);counts[path]=count+1;}
                    bool document=path=="/";string body=document?"<link rel=stylesheet href=public.css><link rel=stylesheet href=private.css><link rel=stylesheet href=old.css><p>Cache</p>":"p{color:red}";
                    byte[] bytes=Encoding.UTF8.GetBytes(body);string cache=path=="/public.css"?"Cache-Control: public, max-age=120\r\n":path=="/old.css"?"Cache-Control: public, max-age=120\r\nAge: 240\r\n":"Cache-Control: no-store\r\n";
                    byte[] header=Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: "+(document?"text/html":"text/css")+"; charset=utf-8\r\nContent-Length: "+bytes.Length+"\r\nConnection: close\r\n"+cache+"\r\n");stream.Write(header,0,header.Length);stream.Write(bytes,0,bytes.Length);
                }}catch(IOException){}catch(SocketException){}catch(ObjectDisposedException){}
            }
            public void Dispose(){listener.Stop();accept.Join(1000);}
        }
    }
}
