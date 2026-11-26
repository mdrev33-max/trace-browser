using System;
using System.Drawing;
using System.Windows.Forms;

namespace TraceBrowser
{
    public static partial class NativeInteractionChecks
    {
        private static void RunAdvancedForms(BrowserForm form,FixtureServer server,Suite suite)
        {
            suite.Check("Native label activation preserves disabled selection and first-legend payload",delegate
            {
                OpenAdvancedForm(form,server,"labels");
                Node select=ById(form.Viewport.Page.Document,"locked-select");bool lockedPaint=false;
                foreach(DisplayItem item in form.Viewport.Layout.Items)if(item.Node==select && item.Kind=="text" && item.Text.Contains("Locked"))lockedPaint=true;
                Require(lockedPaint,"Authored disabled option did not paint Locked");
                ClickElement(form,"checkbox-label");Wait(delegate{return ById(form.Viewport.Page.Document,"label-checkbox").Attributes.ContainsKey("checked") && !form.Viewport.IsReflowing;},"Label toggles checkbox");
                ClickElement(form,"labels-submit");Wait(delegate{return IsPath(form,"/advanced-form-result-labels") && !Property<bool>(form,"IsNavigating");},"Label form request");
                string request=server.Last("/advanced-form-result-labels");
                Require(request.StartsWith("POST ") && request.EndsWith("flag=on&legend=enabled"),"Label/legend/disabled-select payload incorrect: "+request);
            });
            suite.Check("Native reset restores edited text checkbox and option without a reload",delegate
            {
                OpenAdvancedForm(form,server,"reset");int requests=server.Count("/advanced-reset");
                ClickElement(form,"reset-query");Wait(delegate{return form.Viewport.ActiveFormEditor is TextBox;},"Reset text editor");
                Chord(Keys.ControlKey,Keys.A);Type("edited value");Press(Keys.Escape);Wait(delegate{return !form.Viewport.IsReflowing;},"Reset text edit reflow");
                ClickElement(form,"reset-checkbox");Wait(delegate{return !form.Viewport.IsReflowing;},"Reset checkbox edit");
                ClickElement(form,"reset-select");Wait(delegate{return form.Viewport.ActiveFormEditor is ComboBox;},"Reset selection editor");
                Press(Keys.Down);if(form.Viewport.ActiveFormEditor!=null)Press(Keys.Return);Wait(delegate{return form.Viewport.ActiveFormEditor==null && !form.Viewport.IsReflowing;},"Reset selection commit");
                Require(ById(form.Viewport.Page.Document,"reset-query").Attr("value")=="edited value" && !ById(form.Viewport.Page.Document,"reset-checkbox").Attributes.ContainsKey("checked") && SelectValue(ById(form.Viewport.Page.Document,"reset-select"))=="b","Native edits did not establish reset precondition");
                ClickElement(form,"reset-button");Wait(delegate{return !form.Viewport.IsReflowing;},"Reset layout completion");
                Require(ById(form.Viewport.Page.Document,"reset-query").Attr("value")=="original" && ById(form.Viewport.Page.Document,"reset-checkbox").Attributes.ContainsKey("checked") && SelectValue(ById(form.Viewport.Page.Document,"reset-select"))=="a","Reset did not restore all original state");
                Require(server.Count("/advanced-reset")==requests,"Reset unexpectedly reloaded the page");
                ClickElement(form,"reset-submit");Wait(delegate{return IsPath(form,"/advanced-form-result-reset");},"Reset submission");
                Require(server.Last("/advanced-form-result-reset").EndsWith("q=original&checked=on&choice=a"),"Restored values did not submit");
            });
            suite.Check("Native image-submit pointer position produces coordinate fields",delegate
            {
                OpenAdvancedForm(form,server,"image");Node image=ById(form.Viewport.Page.Document,"coordinate-image");LayoutBox box=null;
                foreach(LayoutBox candidate in form.Viewport.Layout.Boxes)if(candidate.Node==image){box=candidate;break;}
                Require(box!=null,"Image submitter has no rendered geometry");
                RectangleF client=form.Viewport.DocumentToClient(new RectangleF(box.Content.X+12.5f,box.Content.Y+7.5f,0,0));
                Point click=new Point((int)client.X,(int)client.Y);PointF actual=form.Viewport.ClientToDocument(click);
                int expectedX=Math.Max(0,(int)Math.Floor(actual.X-box.Content.X)),expectedY=Math.Max(0,(int)Math.Floor(actual.Y-box.Content.Y));
                Require(expectedX>0 && expectedY>0,"Coordinate pointer test fell outside image content");
                Click(form.Viewport,click);Wait(delegate{return IsPath(form,"/advanced-form-result-image");},"Image submit request");
                string request=server.Last("/advanced-form-result-image");
                Require(request.EndsWith("q=coordinate&commit.x="+expectedX+"&commit.y="+expectedY),"Image coordinate payload differs from actual pointer: "+request);
                suite.Lines.Add("Image submit native document coordinates: x="+expectedX+", y="+expectedY);
            });
            suite.Check("Native multiple-selection editor adds an option and omits disabled selections",delegate
            {
                OpenAdvancedForm(form,server,"multiple");ClickElement(form,"multiple-select");Wait(delegate{return form.Viewport.ActiveFormEditor is CheckedListBox;},"Multiple-selection editor");
                var list=(CheckedListBox)form.Viewport.ActiveFormEditor;Rectangle item=list.GetItemRectangle(1);
                Click(list,new Point(8,item.Top+item.Height/2));Press(Keys.Return);
                Wait(delegate{return form.Viewport.ActiveFormEditor==null && !form.Viewport.IsReflowing;},"Multiple-selection commit");
                ClickElement(form,"multiple-submit");Wait(delegate{return IsPath(form,"/advanced-form-result-multiple");},"Multiple-selection request");
                Require(server.Last("/advanced-form-result-multiple").EndsWith("choice=alpha&choice=beta"),"Multiple-selection native payload incorrect: "+server.Last("/advanced-form-result-multiple"));
            });
            suite.Check("Native required email and numeric-range validation blocks requests and focuses invalid controls",delegate
            {
                OpenAdvancedForm(form,server,"validation");int requests=server.Count("/advanced-form-result-validation");
                ClickElement(form,"validation-submit");Wait(delegate{return form.Viewport.ActiveFormEditor is TextBox && Field<Node>(form.Viewport,"editingNode").Attr("id")=="validation-email";},"Required field focus");
                Type("invalid");Press(Keys.Return);Wait(delegate{return form.Viewport.ActiveFormEditor is TextBox && Field<Node>(form.Viewport,"editingNode").Attr("id")=="validation-email";},"Email syntax focus");
                Pump(150);Require(server.Count("/advanced-form-result-validation")==requests,"Invalid email made a request");
                Chord(Keys.ControlKey,Keys.A);Type("person@example.test");Press(Keys.Return);
                Wait(delegate{return form.Viewport.ActiveFormEditor is TextBox && Field<Node>(form.Viewport,"editingNode").Attr("id")=="validation-number";},"Minimum-number validation focus");
                Require(server.Count("/advanced-form-result-validation")==requests,"Invalid range made a request");
                Chord(Keys.ControlKey,Keys.A);Type("3");Press(Keys.Return);Wait(delegate{return IsPath(form,"/advanced-form-result-validation") && !Property<bool>(form,"IsNavigating");},"Validated form request");
                Require(server.Last("/advanced-form-result-validation").EndsWith("email=person%40example.test&quantity=3"),"Valid edited values did not submit");
            });
        }
        private static void OpenAdvancedForm(BrowserForm form,FixtureServer server,string kind)
        {
            Address(form,server.Url+"advanced-"+kind,false);
            Wait(delegate{return IsPath(form,"/advanced-"+kind) && !Property<bool>(form,"IsNavigating") && !form.Viewport.IsReflowing;},"Advanced "+kind+" fixture");
        }
        private static string ExtraFormHtml(string path)
        {
            const string style="<style>input[type=checkbox]{width:18px;height:18px;padding:0;margin:8px} label{display:block;width:450px;padding:8px} select{display:block;width:260px;height:32px;padding:6px;margin:10px} fieldset{margin:10px;padding:8px} input[type=image]{width:100px;height:50px;padding:4px}</style>";
            if(path=="/advanced-labels")return style+"<h1>Label, legend and selected-state test</h1><form method=post action='/advanced-form-result-labels'><label id=checkbox-label for=label-checkbox>Enable the audited checkbox</label><input id=label-checkbox type=checkbox name=flag><fieldset disabled><legend>First legend <input id=legend-field name=legend value=enabled></legend><input name=skip value=excluded></fieldset><select id=locked-select name=choice><option disabled selected value=locked>Locked</option><option value=open>Open</option></select><button id=labels-submit>Submit labels</button></form>";
            if(path=="/advanced-reset")return style+"<h1>Restore original controls</h1><form method=post action='/advanced-form-result-reset'><input id=reset-query name=q value=original><input id=reset-checkbox type=checkbox name=checked checked><select id=reset-select name=choice><option selected value=a>A</option><option value=b>B</option></select><button id=reset-button type=reset>Reset</button><button id=reset-submit>Submit reset values</button></form>";
            if(path=="/advanced-image")return style+"<h1>Pointer coordinates</h1><form method=post action='/advanced-form-result-image'><input type=hidden name=q value=coordinate><input id=coordinate-image type=image name=commit value=wrong alt='Submit coordinates'></form>";
            if(path=="/advanced-multiple")return style+"<style>select{height:120px}</style><h1>Edit multiple options</h1><form method=post action='/advanced-form-result-multiple'><select id=multiple-select name=choice multiple size=4><option selected value=alpha>Alpha</option><option value=beta>Beta</option><option disabled selected value=blocked>Disabled</option><option value=gamma>Gamma</option></select><button id=multiple-submit>Submit selected options</button></form>";
            if(path=="/advanced-validation")return style+"<h1>Validate before request</h1><form method=post action='/advanced-form-result-validation'><p><input id=validation-email type=email required name=email placeholder='Email address'></p><p><input id=validation-number type=number name=quantity min=2 max=4 value=1></p><button id=validation-submit>Submit validated values</button></form>";
            if(path.StartsWith("/advanced-form-result-",StringComparison.Ordinal))return "<h1>Advanced form accepted</h1><p>Request details are recorded by the local HTTP audit server.</p>";
            return null;
        }
    }
}
