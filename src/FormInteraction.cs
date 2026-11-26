using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace TraceBrowser
{
    public sealed class FormSubmission
    {
        public string Url;
        // Null means GET. An empty string is an actual POST with an empty body.
        public string PostData;
        public string Target;
    }
    public static class FormInteraction
    {
        private sealed class DefaultState
        {
            public string Value;
            public bool HasValue,Checked;
            public readonly Dictionary<Node,bool> Selected=new Dictionary<Node,bool>();
        }
        // Defaults are separate from live DOM attributes, which represent edited
        // control state in this browser. Weak keys do not retain abandoned pages.
        private static readonly ConditionalWeakTable<Node,DefaultState> defaults=new ConditionalWeakTable<Node,DefaultState>();
        public static bool IsControl(Node node)
        { return node!=null && (node.Tag=="input" || node.Tag=="textarea" || node.Tag=="select" || node.Tag=="button"); }
        public static bool IsEditable(Node node)
        {
            if(node==null)return false;
            if(node.Tag=="textarea")return true;
            if(node.Tag!="input")return false;
            string type=node.Attr("type").ToLowerInvariant();
            return type=="" || type=="text" || type=="search" || type=="url" || type=="email" || type=="password" || type=="tel" || type=="number";
        }
        public static bool Disabled(Node node)
        {
            for(Node n=node;n!=null;n=n.Parent)
            {
                if(!n.Attributes.ContainsKey("disabled"))continue;
                if(n==node || n.Tag=="optgroup")return true;
                if(n.Tag!="fieldset")continue;
                Node legend=null;foreach(Node child in n.Children)if(child.Tag=="legend"){legend=child;break;}
                // Only the first direct legend exempts its descendants, and an
                // outer disabled fieldset can still disable that same control.
                bool inLegend=false;for(Node p=node;p!=null && p!=n;p=p.Parent)if(p==legend){inLegend=true;break;}
                if(!inLegend)return true;
            }
            return false;
        }
        public static Node Owner(Node document,Node control)
        {
            if(document==null || control==null)return null;
            string id=control.Attr("form");
            if(control.Attributes.ContainsKey("form"))
            {if(id=="")return null;foreach(Node n in document.Descendants())if(n.Attr("id")==id)return n.Tag=="form" ? n : null;return null;}
            for(Node n=control.Parent;n!=null;n=n.Parent)if(n.Tag=="form")return n;
            return null;
        }
        public static string Value(Node node)
        {return node.Tag=="textarea" ? node.TextContent() : node.Attr("value");}
        public static void SetValue(Node node,string value)
        {
            CaptureDefault(node);SetLiveValue(node,value);
        }
        private static void SetLiveValue(Node node,string value)
        {
            if(node.Tag=="textarea") {node.Children.Clear();node.Add(new Node("#text"){Text=value??""});}
            else node.Attributes["value"]=value??"";
        }
        public static void CaptureDefault(Node node)
        {
            if(node==null || !IsControl(node))return;
            defaults.GetValue(node,delegate(Node key)
            {
                var state=new DefaultState {Value=Value(key),HasValue=key.Attributes.ContainsKey("value"),Checked=key.Attributes.ContainsKey("checked")};
                if(key.Tag=="select")foreach(Node option in Options(key))state.Selected[option]=option.Attributes.ContainsKey("selected");
                return state;
            });
        }
        public static bool Reset(LoadedPage page,Node control)
        {
            if(page==null || page.Document==null || control==null)return false;
            Node form=Owner(page.Document,control);if(form==null)return false;
            foreach(Node node in page.Document.Descendants())
            {
                if(!IsControl(node) || Owner(page.Document,node)!=form)continue;
                DefaultState state;if(!defaults.TryGetValue(node,out state))continue;
                if(node.Tag=="select")foreach(var pair in state.Selected)
                {if(pair.Value)pair.Key.Attributes["selected"]="selected";else pair.Key.Attributes.Remove("selected");}
                else
                {
                    SetLiveValue(node,state.Value);
                    if(node.Tag!="textarea" && !state.HasValue)node.Attributes.Remove("value");
                    if(state.Checked)node.Attributes["checked"]="checked";else node.Attributes.Remove("checked");
                }
            }
            return true;
        }
        public static List<Node> Options(Node select)
        {var result=new List<Node>();foreach(Node n in select.Descendants())if(n.Tag=="option")result.Add(n);return result;}
        public static Node SelectedOption(Node select)
        {
            Node first=null,selected=null;
            foreach(Node option in Options(select))
            {
                if(first==null && !Disabled(option))first=option;
                if(option.Attributes.ContainsKey("selected"))selected=option;
            }
            // An authored disabled selection remains visible and is omitted from
            // submission. Never silently replace it with another option's value.
            if(selected!=null)return selected;
            int size;if(select.Attributes.ContainsKey("multiple") || Int32.TryParse(select.Attr("size"),out size)&&size>1)return null;
            return first;
        }
        public static string SelectText(Node select)
        {
            if(!select.Attributes.ContainsKey("multiple")){Node option=SelectedOption(select);return option==null ? "" : option.TextContent();}
            var labels=new List<string>();foreach(Node option in Options(select))if(option.Attributes.ContainsKey("selected"))labels.Add(option.TextContent());
            return String.Join(", ",labels);
        }
        public static Node LabelControl(Node document,Node label)
        {
            if(document==null || label==null || label.Tag!="label")return null;
            if(label.Attributes.ContainsKey("for"))
            {if(label.Attr("for")=="")return null;foreach(Node node in document.Descendants())if(node.Attr("id")==label.Attr("for"))return Labelable(node) ? node : null;return null;}
            foreach(Node node in label.Descendants())if(Labelable(node))return node;
            return null;
        }
        private static bool Labelable(Node node)
        {return IsControl(node) && !node.Attr("type").Equals("hidden",StringComparison.OrdinalIgnoreCase);}
        public static string Encode(string value)
        {
            // UTF-8 application/x-www-form-urlencoded, including normalized line endings.
            value=(value??"").Replace("\r\n","\n").Replace("\r","\n").Replace("\n","\r\n");
            var result=new StringBuilder();foreach(byte b in Encoding.UTF8.GetBytes(value))
            {
                if(b>=65&&b<=90 || b>=97&&b<=122 || b>=48&&b<=57 || b==42 || b==45 || b==46 || b==95)result.Append((char)b);
                else if(b==32)result.Append('+');else result.Append('%').Append(b.ToString("X2"));
            }
            return result.ToString();
        }
        public static Node ImplicitSubmitter(LoadedPage page,Node field)
        {
            Node form=Owner(page.Document,field);if(form==null)return field;
            foreach(Node node in page.Document.Descendants())
            {
                if(!IsControl(node) || Disabled(node) || Owner(page.Document,node)!=form)continue;
                string type=node.Attr("type").ToLowerInvariant();
                if(node.Tag=="button" && (type=="" || type=="submit") || node.Tag=="input" && (type=="submit" || type=="image"))return node;
            }
            return field;
        }
        public static FormSubmission Build(LoadedPage page,Node control,out string error)
        {return Build(page,control,0,0,out error);}
        public static FormSubmission Build(LoadedPage page,Node control,int imageX,int imageY,out string error)
        {
            error="";if(page==null || page.Document==null){error="There is no document to submit.";return null;}
            Node form=Owner(page.Document,control);
            if(form==null){error="This control requires website JavaScript; it has no HTML form.";return null;}
            Validate(page,control,out error);if(error!="")return null;
            string action=control.Attr("formaction");if(action=="")action=form.Attr("action");
            string target=action=="" ? page.Url : UrlTools.Resolve(page.BaseUrl,action);
            Uri uri;if(!Uri.TryCreate(target,UriKind.Absolute,out uri) || uri.Scheme!="http" && uri.Scheme!="https")
            {error="Forms can submit only to HTTP or HTTPS addresses.";return null;}
            string method=control.Attr("formmethod");if(method=="")method=form.Attr("method");method=method.ToLowerInvariant();
            if(method!="" && method!="get" && method!="post"){error="This form method is not supported.";return null;}
            string encoding=control.Attr("formenctype");if(encoding=="")encoding=form.Attr("enctype");
            if(method=="post" && encoding!="" && !encoding.Equals("application/x-www-form-urlencoded",StringComparison.OrdinalIgnoreCase))
            {error="File upload and multipart forms are not supported.";return null;}
            var pairs=new List<string>();
            foreach(Node n in page.Document.Descendants())
            {
                if(!IsControl(n) || Disabled(n) || Owner(page.Document,n)!=form)continue;
                string type=n.Attr("type").ToLowerInvariant();
                bool submit=n.Tag=="button" && (type=="" || type=="submit") || n.Tag=="input" && (type=="submit" || type=="image");
                if(submit && n!=control || type=="reset" || type=="button")continue;
                if(n.Tag=="input" && type=="image")
                {
                    string prefix=n.Attr("name")=="" ? "" : n.Attr("name")+".";
                    pairs.Add(Encode(prefix+"x")+"="+Math.Max(0,imageX).ToString(CultureInfo.InvariantCulture));
                    pairs.Add(Encode(prefix+"y")+"="+Math.Max(0,imageY).ToString(CultureInfo.InvariantCulture));continue;
                }
                if(n.Attr("name")=="")continue;
                if(type=="file"){error="File uploads are not supported.";return null;}
                if((type=="checkbox" || type=="radio") && !n.Attributes.ContainsKey("checked"))continue;
                if(n.Tag=="select")
                {
                    bool multiple=n.Attributes.ContainsKey("multiple");Node selected=SelectedOption(n);
                    foreach(Node option in Options(n))if(!Disabled(option) && (multiple ? option.Attributes.ContainsKey("selected") : option==selected))
                        pairs.Add(Encode(n.Attr("name"))+"="+Encode(option.Attributes.ContainsKey("value") ? option.Attr("value") : option.TextContent().Trim()));
                }
                else
                {
                    string value=Value(n);if((type=="checkbox" || type=="radio") && !n.Attributes.ContainsKey("value"))value="on";
                    pairs.Add(Encode(n.Attr("name"))+"="+Encode(value));
                }
            }
            string data=String.Join("&",pairs);var builder=new UriBuilder(uri);builder.Fragment="";
            string browsingTarget=control.Attr("formtarget");if(browsingTarget=="")browsingTarget=form.Attr("target");
            if(method=="post")return new FormSubmission{Url=builder.Uri.AbsoluteUri,PostData=data,Target=browsingTarget};
            builder.Query=data;return new FormSubmission{Url=builder.Uri.AbsoluteUri,Target=browsingTarget};
        }
        // Deliberate validation subset: required, email/url syntax, finite number
        // min/max and edited text length. Script APIs, pattern and date/step are
        // not implemented. Return the first invalid control for focus feedback.
        public static Node Validate(LoadedPage page,Node submitter,out string error)
        {
            error="";if(page==null || page.Document==null || submitter==null)return null;
            Node form=Owner(page.Document,submitter);if(form==null || form.Attributes.ContainsKey("novalidate") || submitter.Attributes.ContainsKey("formnovalidate"))return null;
            foreach(Node node in page.Document.Descendants())
            {
                if(!IsControl(node) || Disabled(node) || Owner(page.Document,node)!=form || IsEditable(node) && node.Attributes.ContainsKey("readonly"))continue;
                string type=node.Attr("type").ToLowerInvariant(),value=Value(node),reason="";
                bool required=node.Attributes.ContainsKey("required");
                if(node.Tag=="select")
                {
                    List<Node> options=Options(node);Node selected=SelectedOption(node);bool multiple=node.Attributes.ContainsKey("multiple");
                    int size;if(!Int32.TryParse(node.Attr("size"),out size) || size<=0)size=multiple ? 4 : 1;
                    Node placeholder=options.Count>0 && size==1 && options[0].Parent==node && (options[0].Attributes.ContainsKey("value") ? options[0].Attr("value") : options[0].TextContent().Trim())=="" ? options[0] : null;
                    int selectedCount=0;Node only=null;
                    foreach(Node option in options)if(multiple ? option.Attributes.ContainsKey("selected") : option==selected){selectedCount++;only=option;}
                    if(required && (selectedCount==0 || selectedCount==1 && only==placeholder))reason="Choose a value.";
                }
                else if(node.Tag=="input" && type=="checkbox")
                {if(required && !node.Attributes.ContainsKey("checked"))reason="Select this checkbox.";}
                else if(node.Tag=="input" && type=="radio")
                {
                    if(required)
                    {
                        bool checkedRadio=false;foreach(Node other in page.Document.Descendants())
                            if(other.Tag=="input" && other.Attr("type").Equals("radio",StringComparison.OrdinalIgnoreCase) && (other==node || node.Attr("name")!="" && other.Attr("name")==node.Attr("name")) && Owner(page.Document,other)==form && other.Attributes.ContainsKey("checked"))checkedRadio=true;
                        if(!checkedRadio)reason="Choose one option in this group.";
                    }
                }
                else if(IsEditable(node))
                {
                    if(required && value.Length==0)reason="Enter a value.";
                    else if(value.Length>0)
                    {
                        if(type=="email" && !ValidEmail(value,node.Attributes.ContainsKey("multiple")))reason="Enter a valid email address.";
                        else if(type=="url"){Uri uri;if(!Uri.TryCreate(value,UriKind.Absolute,out uri))reason="Enter a complete URL.";}
                        else if(type=="number")
                        {
                            double number,bound;
                            if(!Number(value,out number))reason="Enter a number.";
                            else if(Number(node.Attr("min"),out bound) && number<bound)reason="Enter a number at least "+node.Attr("min")+".";
                            else if(Number(node.Attr("max"),out bound) && number>bound)reason="Enter a number no greater than "+node.Attr("max")+".";
                        }
                        if(type!="number")
                        {
                            int length;DefaultState edited;
                            // HTML text-length constraints apply after a user edit.
                            if(defaults.TryGetValue(node,out edited) && value!=edited.Value)
                            {
                                int valueLength=node.Tag=="textarea" ? value.Replace("\r\n","\n").Replace("\r","\n").Length : value.Length;
                                if(Int32.TryParse(node.Attr("minlength"),out length) && length>=0 && valueLength<length)reason="Enter at least "+length+" characters.";
                                else if(Int32.TryParse(node.Attr("maxlength"),out length) && length>=0 && valueLength>length)reason="Enter no more than "+length+" characters.";
                            }
                        }
                    }
                }
                if(reason!=""){string name=node.Attr("aria-label");if(name=="")name=node.Attr("name");error=(name=="" ? "Form field" : name)+": "+reason;return node;}
            }
            return null;
        }
        private static bool Number(string value,out double number)
        {
            number=0;
            return Regex.IsMatch(value??"",@"^-?(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?$") && Double.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out number) && !Double.IsNaN(number) && !Double.IsInfinity(number);
        }
        private static bool ValidEmail(string value,bool multiple)
        {
            var addresses=multiple ? value.Split(',') : new[]{value};
            foreach(string address in addresses)
                if(!Regex.IsMatch(address.Trim(),@"^[a-zA-Z0-9.!#$%&'*+/=?^_`{|}~-]+@[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?(?:\.[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?)*$"))return false;
            return true;
        }
    }
}
