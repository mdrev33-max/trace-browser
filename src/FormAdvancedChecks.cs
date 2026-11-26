using System;

namespace TraceBrowser
{
    public static class FormAdvancedChecks
    {
        public static void Run(Action<string,Action> check)
        {
            check("Disabled authored select option stays visible and does not submit another value",delegate
            {
                using(var page=Page("<form method=post><select id=s name=choice><option disabled selected value=locked>Locked</option><option value=open>Open</option></select><button id=send>Send</button></form>"))
                {
                    Node select=Id(page,"s");Require(FormInteraction.SelectedOption(select).Attr("value")=="locked","Disabled selection silently changed");
                    Require(FormInteraction.SelectText(select)=="Locked","Paint label differs from selection");
                    Require(Submit(page,"send").PostData=="","Disabled selected option submitted or enabled option substituted");
                }
            });
            check("Single-select last authored selection and multiple selections retain consistent state",delegate
            {
                using(var page=Page("<form method=post><select id=s name=one><option selected value=a>A</option><option selected value=b>B</option></select><select id=m name=many multiple><option selected value=x>X</option><optgroup disabled><option selected value=z>Z</option></optgroup><option selected value=y>Y</option></select><select size=3 name=empty><option value=n>No automatic list selection</option></select><button id=send>Send</button></form>"))
                {
                    Require(FormInteraction.SelectText(Id(page,"s"))=="B","Single-select selection differs from last authored selection");
                    Require(FormInteraction.SelectText(Id(page,"m"))=="X, Z, Y","Multiple-select display dropped authored selection");
                    Require(Submit(page,"send").PostData=="one=b&many=x&many=y","Multiple selection payload incorrect");
                }
            });
            check("Disabled fieldset exempts only its first legend and still respects outer fieldsets",delegate
            {
                using(var page=Page("<form method=post><fieldset disabled><legend><input id=first name=first value=yes></legend><legend><input id=second name=second value=no></legend><input id=outside name=outside value=no><fieldset disabled><legend><input id=nested name=nested value=no></legend></fieldset></fieldset><button id=send>Send</button></form>"))
                {
                    Require(!FormInteraction.Disabled(Id(page,"first")),"First legend input incorrectly disabled");
                    Require(FormInteraction.Disabled(Id(page,"second")) && FormInteraction.Disabled(Id(page,"outside")) && FormInteraction.Disabled(Id(page,"nested")),"Nonexempt field escaped disabled fieldset");
                    Require(Submit(page,"send").PostData=="first=yes","Disabled fieldset entry construction incorrect");
                }
            });
            check("Named and unnamed image submitters send only the clicked coordinate entries",delegate
            {
                using(var page=Page("<form method=post><input name=q value=term><input id=named type=image name=commit value=wrong><input id=unnamed type=image><button id=send>Send</button></form>"))
                {
                    string error;var named=FormInteraction.Build(page,Id(page,"named"),12,34,out error);
                    Require(named!=null && named.PostData=="q=term&commit.x=12&commit.y=34",named==null ? error : named.PostData);
                    var unnamed=FormInteraction.Build(page,Id(page,"unnamed"),-1,9,out error);Require(unnamed.PostData=="q=term&x=0&y=9",unnamed.PostData);
                    Require(Submit(page,"send").PostData=="q=term","Unclicked image added coordinates");
                }
            });
            check("Reset restores captured original text checked selection and external owned controls",delegate
            {
                using(var page=Page("<form id=f method=post><input id=q name=q value=original><textarea id=t name=t>Initial note</textarea><input id=c type=checkbox name=c checked><select id=s name=s multiple><option id=a selected value=a>A</option><option id=b value=b>B</option></select><button id=reset type=reset>Reset</button><button id=send>Send</button></form><input id=ext form=f name=ext value=outside><input id=other name=other value=unowned>"))
                {
                    FormInteraction.SetValue(Id(page,"q"),"changed");FormInteraction.SetValue(Id(page,"t"),"new note");FormInteraction.SetValue(Id(page,"ext"),"different");
                    FormInteraction.CaptureDefault(Id(page,"c"));Id(page,"c").Attributes.Remove("checked");
                    FormInteraction.CaptureDefault(Id(page,"s"));Id(page,"a").Attributes.Remove("selected");Id(page,"b").Attributes["selected"]="selected";
                    Require(FormInteraction.Reset(page,Id(page,"reset")),"Reset refused form");
                    Require(Submit(page,"send").PostData=="q=original&t=Initial+note&c=on&s=a&ext=outside","Reset did not restore defaults");
                    Require(Id(page,"other").Attr("value")=="unowned","Reset changed unrelated field");
                    FormInteraction.SetValue(Id(page,"q"),"second change");FormInteraction.Reset(page,Id(page,"reset"));Require(FormInteraction.Value(Id(page,"q"))=="original","Repeated reset replaced original default");
                }
            });
            check("Label for and nested association resolve visible controls without guessing missing targets",delegate
            {
                using(var page=Page("<label id=explicit for=q>Query</label><input id=q><label id=wrapped><input type=hidden id=secret><input id=check type=checkbox>Check</label><label id=missing for=absent>Missing</label>"))
                {
                    Require(FormInteraction.LabelControl(page.Document,Id(page,"explicit"))==Id(page,"q"),"Explicit label did not resolve");
                    Require(FormInteraction.LabelControl(page.Document,Id(page,"wrapped"))==Id(page,"check"),"Nested label resolved hidden control");
                    Require(FormInteraction.LabelControl(page.Document,Id(page,"missing"))==null,"Missing for target guessed a control");
                }
            });
            check("Required text checkbox and radio validation blocks empty submissions",delegate
            {
                using(var page=Page("<form method=post><input id=q required name=q><input id=c type=checkbox required name=c><input id=r type=radio required name=r value=a><input id=r2 type=radio name=r value=b><input disabled required name=ignored><button id=send>Send</button></form>"))
                {
                    Invalid(page,"q");FormInteraction.SetValue(Id(page,"q"),"ok");Invalid(page,"c");
                    Id(page,"c").Attributes["checked"]="checked";Invalid(page,"r");Id(page,"r2").Attributes["checked"]="checked";
                    Require(Submit(page,"send").PostData=="q=ok&c=on&r=b","Required controls did not become valid");
                }
            });
            check("Email URL and number validation rejects malformed or out-of-range values",delegate
            {
                using(var page=Page("<form method=post><input id=e type=email name=e value=bad><input id=u type=url name=u value=relative><input id=n type=number name=n min=2 max=4 value=1><button id=send>Send</button></form>"))
                {
                    Invalid(page,"e");FormInteraction.SetValue(Id(page,"e"),"me@example.test");Invalid(page,"u");
                    FormInteraction.SetValue(Id(page,"u"),"https://example.test/");Invalid(page,"n");
                    FormInteraction.SetValue(Id(page,"n"),"NaN");Invalid(page,"n");FormInteraction.SetValue(Id(page,"n"),"5");Invalid(page,"n");
                    FormInteraction.SetValue(Id(page,"n"),"3");Require(Submit(page,"send").PostData.Contains("n=3"),"Valid numeric range rejected");
                }
            });
            check("Novalidate overrides validation and formtarget preserves the submitter target",delegate
            {
                using(var page=Page("<form target=_self method=post><input required name=q><button id=send formnovalidate formtarget=_blank>Send</button></form>"))
                {var result=Submit(page,"send");Require(result.PostData=="q=" && result.Target=="_blank","Submitter validation or target override lost");}
                using(var page=Page("<form novalidate method=post><input type=email name=e value=bad><button id=send>Send</button></form>"))
                {Require(Submit(page,"send").PostData=="e=bad","Form novalidate lost");}
            });
            check("Edited text length and required select validation reject invalid state",delegate
            {
                using(var page=Page("<form method=post><input id=q name=q minlength=3 maxlength=6 value=ok><select id=s name=s required><option selected value=''>Choose</option><option id=good value=yes>Yes</option></select><button id=send>Send</button></form>"))
                {
                    Invalid(page,"s");FormInteraction.SetValue(Id(page,"q"),"x");Invalid(page,"q");FormInteraction.SetValue(Id(page,"q"),"toolong");Invalid(page,"q");
                    FormInteraction.SetValue(Id(page,"q"),"valid");Id(page,"s").Children[0].Attributes.Remove("selected");Id(page,"good").Attributes["selected"]="selected";
                    Require(Submit(page,"send").PostData=="q=valid&s=yes","Valid select/text rejected");
                }
            });
            check("Required list selections accept empty legitimate values and preserve disabled authored state",delegate
            {
                using(var page=Page("<form method=post><select name=multi multiple required><option selected value=''>Empty legitimate multi value</option></select><select name=list size=3 required><option selected value=''>Empty list value</option></select><select name=locked required><option disabled selected value=locked>Locked</option><option value=open>Open</option></select><button id=send>Send</button></form>"))
                {Require(Submit(page,"send").PostData=="multi=&list=","Required list or disabled authored selection incorrectly substituted");}
            });
        }
        private static void Invalid(LoadedPage page,string id)
        {
            string error;Require(FormInteraction.Validate(page,Id(page,"send"),out error)==Id(page,id) && error!="","Expected invalid "+id+": "+error);
            Require(FormInteraction.Build(page,Id(page,"send"),out error)==null,"Invalid form submitted");
        }
        private static FormSubmission Submit(LoadedPage page,string id)
        {string error;FormSubmission result=FormInteraction.Build(page,Id(page,id),out error);Require(result!=null,error);return result;}
        private static LoadedPage Page(string html){return new LoadedPage{Document=HtmlParser.Parse(html),Url="https://example.test/dir/page",BaseUrl="https://example.test/dir/page"};}
        private static Node Id(LoadedPage page,string id){foreach(Node node in page.Document.Descendants())if(node.Attr("id")==id)return node;throw new Exception("Missing "+id);}
        private static void Require(bool value,string message){if(!value)throw new InvalidOperationException(message);}
    }
}
