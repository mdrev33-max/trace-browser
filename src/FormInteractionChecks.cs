using System;

namespace TraceBrowser
{
    public static class FormInteractionChecks
    {
        public static void Run(Action<string,Action> check)
        {
            check("GET form resolves action and serializes successful controls in document order",delegate
            {
                using(var page=Page("<form action='../find?old=yes'><input id=q name=q value='caf&eacute; &amp; sets'><input name=tag value=a><input name=tag value=b><input disabled name=skip value=bad><input type=checkbox name=unchecked><input type=checkbox checked name=checked><input type=hidden name=token value='a=b'><button id=send name=go value=Search>Find</button><button name=other value=no>Other</button></form>"))
                {
                    string error;var result=FormInteraction.Build(page,Id(page,"send"),out error);
                    Require(result!=null && result.PostData==null,error);
                    Require(result.Url=="https://example.test/find?q=caf%C3%A9+%26+sets&tag=a&tag=b&checked=on&token=a%3Db&go=Search",result.Url);
                }
            });
            check("POST form preserves action query and current text selection and external form ownership",delegate
            {
                using(var page=Page("<form id=f action='/search?mode=html' method=post><input id=q name=q value=old><select name=region><option value=all>All</option><option selected value=ca>Canada</option><option disabled value=xx>Disabled</option></select><textarea id=note name=note>Original</textarea><button id=send>Search</button></form><input form=f name=outside value=yes>"))
                {
                    FormInteraction.SetValue(Id(page,"q"),"two words + caf\u00e9");FormInteraction.SetValue(Id(page,"note"),"line1\nline2");
                    string error;var result=FormInteraction.Build(page,Id(page,"send"),out error);
                    Require(result!=null && result.Url=="https://example.test/search?mode=html",error);
                    Require(result.PostData=="q=two+words+%2B+caf%C3%A9&region=ca&note=line1%0D%0Aline2&outside=yes",result.PostData);
                }
            });
            check("Form submitter overrides method and target without leaking excluded values",delegate
            {
                using(var page=Page("<form action=/default method=post><fieldset disabled><input name=secret value=excluded></fieldset><input name=q value=words><input id=send type=submit name=submit value=yes formaction=/override formmethod=get></form>"))
                {
                    string error;var result=FormInteraction.Build(page,Id(page,"send"),out error);
                    Require(result!=null && result.PostData==null && result.Url=="https://example.test/override?q=words&submit=yes",error);
                    Node query=null;foreach(Node n in page.Document.Descendants())if(n.Attr("name")=="q")query=n;
                    Node implicitButton=FormInteraction.ImplicitSubmitter(page,query);
                    Require(implicitButton==Id(page,"send"),"Enter lost the default submit button");
                    var entered=FormInteraction.Build(page,implicitButton,out error);Require(entered.Url==result.Url && entered.PostData==null,"Enter ignored submitter overrides");
                }
            });
            check("Unsupported form methods encodings and nonnetwork actions report errors instead of navigating",delegate
            {
                foreach(string attributes in new[]{"action='javascript:alert(1)'","action='file:///C:/test'","action=/search method=dialog","action=/upload method=post enctype='multipart/form-data'"})
                    using(var page=Page("<form "+attributes+"><input id=q name=q></form>"))
                    {string error;Require(FormInteraction.Build(page,Id(page,"q"),out error)==null && error!="","Unsupported form accepted: "+attributes);}
                using(var page=Page("<input id=q name=q>")){string error;Require(FormInteraction.Build(page,Id(page,"q"),out error)==null && error.Contains("JavaScript"),"Standalone JS input silently ignored");}
            });
            FormAdvancedChecks.Run(check);
        }
        private static LoadedPage Page(string html){return new LoadedPage{Document=HtmlParser.Parse(html),Url="https://example.test/dir/page",BaseUrl="https://example.test/dir/page"};}
        private static Node Id(LoadedPage page,string id){foreach(Node node in page.Document.Descendants())if(node.Attr("id")==id)return node;throw new Exception("Missing "+id);}
        private static void Require(bool value,string error){if(!value)throw new InvalidOperationException(error);}
    }
}
