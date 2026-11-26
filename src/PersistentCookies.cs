using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using System.Xml;

namespace TraceBrowser
{
    // Only cookies with explicit unexpired persistence dates survive restart.
    // XmlReader forbids DTDs and external entities. Bad stores fail closed.
    internal sealed class PersistentCookies
    {
        private readonly CookieContainer cookies;
        private readonly string path;
        private readonly Dictionary<string,Uri> scopes=new Dictionary<string,Uri>(StringComparer.Ordinal);
        private readonly Dictionary<string,bool> hostOnly=new Dictionary<string,bool>(StringComparer.Ordinal);
        private readonly object gate=new object();
        public PersistentCookies(CookieContainer cookies):this(cookies,BrowserForm.IsAuditMode?null:Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TraceBrowser","cookies.xml")){}
        internal PersistentCookies(CookieContainer cookies,string path)
        {this.cookies=cookies;this.path=path;Load();}
        private void Load()
        {
            if(String.IsNullOrEmpty(path))return;
            try
            {
                if(!File.Exists(path)||new FileInfo(path).Length>1024*1024)return;
                var settings=new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=1024*1024};
                var document=new XmlDocument();document.XmlResolver=null;
                using(XmlReader reader=XmlReader.Create(path,settings))
                    document.Load(reader);
                int count=0;
                foreach(XmlNode node in document.SelectNodes("/cookies/cookie"))
                {
                    var element=node as XmlElement;if(element==null)continue;
                    try
                    {
                        if(++count>512)break;
                        DateTime expires;if(!DateTime.TryParse(element.GetAttribute("expires"),null,System.Globalization.DateTimeStyles.RoundtripKind,out expires)||expires.ToUniversalTime()<=DateTime.UtcNow)continue;
                        string domain=element.GetAttribute("domain"),scope=element.GetAttribute("path");if(scope.Length==0)scope="/";
                        if(String.IsNullOrEmpty(domain)||domain.Length>253||scope.Length>4096)continue;
                        bool restricted=element.GetAttribute("hostOnly")!="false";
                        var cookie=new Cookie(element.GetAttribute("name"),element.GetAttribute("value"),scope){Expires=expires,Secure=element.GetAttribute("secure")=="true",HttpOnly=element.GetAttribute("httpOnly")=="true"};
                        Uri uri;string address=(cookie.Secure?"https://":"http://")+domain.TrimStart('.')+scope;
                        if(Uri.TryCreate(address,UriKind.Absolute,out uri))
                        {
                            if(restricted)cookies.Add(uri,cookie);else{cookie.Domain=domain;cookies.Add(cookie);}
                            scopes[address]=uri;hostOnly[Key(domain,scope,cookie.Name)]=restricted;
                        }
                    }
                    catch(CookieException){/* Skip invalid records in an otherwise valid store. */}
                    catch(ArgumentException){/* Skip malformed attributes. */}
                }
            }
            catch{/* A corrupt/inaccessible user store never prevents browsing. */}
        }
        public void Remember(Uri response,IEnumerable<string> headers)
        {
            lock(gate)
            {
                foreach(string header in headers)
                {
                    string scope=response.AbsolutePath;int slash=scope.LastIndexOf('/');scope=slash<=0?"/":scope.Substring(0,slash);
                    Match attr=Regex.Match(header,@"(?:^|;)\s*Path\s*=\s*([^;]+)",RegexOptions.IgnoreCase);
                    if(attr.Success&&attr.Groups[1].Value.Trim().StartsWith("/"))scope=attr.Groups[1].Value.Trim();
                    var builder=new UriBuilder(response){Path=scope,Query="",Fragment=""};
                    if(scopes.Count<512||scopes.ContainsKey(builder.Uri.AbsoluteUri))scopes[builder.Uri.AbsoluteUri]=builder.Uri;
                    int equals=header.IndexOf('=');
                    if(equals>0)
                    {
                        string name=header.Substring(0,equals).Trim();Match domainAttr=Regex.Match(header,@"(?:^|;)\s*Domain\s*=\s*([^;]+)",RegexOptions.IgnoreCase);
                        string domain=domainAttr.Success?domainAttr.Groups[1].Value.Trim():response.Host;
                        string key=Key(domain,scope,name);if(hostOnly.Count<1024||hostOnly.ContainsKey(key))hostOnly[key]=!domainAttr.Success;
                    }
                }
            }
        }
        public void Save()
        {
            if(String.IsNullOrEmpty(path))return;
            lock(gate)
            {
                try
                {
                    string directory=Path.GetDirectoryName(path);if(!Directory.Exists(directory))Directory.CreateDirectory(directory);
                    string temporary=path+".tmp";var unique=new HashSet<string>(StringComparer.Ordinal);int count=0;
                    using(XmlWriter writer=XmlWriter.Create(temporary,new XmlWriterSettings{Indent=true}))
                    {
                        writer.WriteStartElement("cookies");
                        foreach(Uri scope in scopes.Values)foreach(Cookie cookie in cookies.GetCookies(scope))
                        {
                            if(cookie.Expires==DateTime.MinValue||cookie.Expired||cookie.Expires.ToUniversalTime()<=DateTime.UtcNow||count>=512)continue;
                            string key=Key(cookie.Domain,cookie.Path,cookie.Name);if(!unique.Add(key))continue;count++;
                            bool restricted;if(!hostOnly.TryGetValue(key,out restricted))restricted=true;
                            writer.WriteStartElement("cookie");writer.WriteAttributeString("name",cookie.Name);writer.WriteAttributeString("value",cookie.Value);
                            writer.WriteAttributeString("domain",cookie.Domain);writer.WriteAttributeString("path",cookie.Path);writer.WriteAttributeString("expires",cookie.Expires.ToUniversalTime().ToString("o"));
                            writer.WriteAttributeString("hostOnly",restricted?"true":"false");
                            writer.WriteAttributeString("secure",cookie.Secure?"true":"false");writer.WriteAttributeString("httpOnly",cookie.HttpOnly?"true":"false");writer.WriteEndElement();
                        }
                        writer.WriteEndElement();
                    }
                    if(File.Exists(path))File.Replace(temporary,path,null);else File.Move(temporary,path);
                }
                catch{/* Permission/disk errors never discard the live cookie session. */}
            }
        }
        private static string Key(string domain,string path,string name){return domain.TrimStart('.').ToLowerInvariant()+"\n"+path+"\n"+name;}
    }
}
