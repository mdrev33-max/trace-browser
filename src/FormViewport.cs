using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace TraceBrowser
{
    // The document still owns layout and paint. A native editor exists only for
    // the focused form field and uses that field's computed content rectangle.
    public sealed partial class PageViewport
    {
        private Control formEditor;
        private Node editingNode;
        private Font editorFont;
        private bool closingEditor;
        private string editingOriginalState;
        public Control ActiveFormEditor { get { return formEditor; } }
        public event Action<FormSubmission> FormSubmitted;
        public event Action<string> InteractionNotice;
        private void FormNotice(string message){if(InteractionNotice!=null)InteractionNotice(message);}
        private Node FormControlAt(float x,float y)
        {
            if(Layout==null || Styles==null)return null;
            for(int i=Layout.Boxes.Count-1;i>=0;i--)
            {
                LayoutBox box=Layout.Boxes[i];if(!FormInteraction.IsControl(box.Node) || !box.Bounds.Contains(x,y) || box.Clip.HasValue&&!box.Clip.Value.Contains(x,y))continue;
                ComputedStyle style;if(Styles.TryGetValue(box.Node,out style) && (style.Get("visibility")=="hidden" || style.Get("visibility")=="collapse" || style.Get("display")=="none"))continue;
                if(box.Node.Attr("type").Equals("hidden",StringComparison.OrdinalIgnoreCase))continue;
                return box.Node;
            }
            return null;
        }
        private void ActivateLabel(Node label)
        {
            Node node=FormInteraction.LabelControl(Page==null ? null : Page.Document,label);
            if(node!=null)ActivateFormControl(node);
        }
        private void ActivateFormControlOnPointer(Node node,PointF documentPoint)
        {
            int x=0,y=0;
            if(Layout!=null)foreach(LayoutBox box in Layout.Boxes)if(box.Node==node)
            {x=Math.Max(0,(int)Math.Floor(documentPoint.X-box.Content.X));y=Math.Max(0,(int)Math.Floor(documentPoint.Y-box.Content.Y));break;}
            ActivateFormControl(node,x,y);
        }
        private void ActivateFormControl(Node node) {ActivateFormControl(node,0,0);}
        private void ActivateFormControl(Node node,int imageX,int imageY)
        {
            if(node==null)return;
            if(FormInteraction.Disabled(node)){FormNotice("This form control is disabled by the page.");return;}
            if(node==editingNode && formEditor!=null){formEditor.Focus();return;}
            CloseFormEditor(true);
            if(FormInteraction.IsEditable(node)) {OpenTextEditor(node);return;}
            if(node.Tag=="select") {OpenSelectEditor(node);return;}
            string type=node.Attr("type").ToLowerInvariant();
            if(node.Tag=="input" && (type=="checkbox" || type=="radio"))
            {
                FormInteraction.CaptureDefault(node);
                if(type=="radio")foreach(Node other in Page.Document.Descendants())
                    if(other.Tag=="input" && other.Attr("type").Equals("radio",StringComparison.OrdinalIgnoreCase) && (other==node || node.Attr("name")!="" && other.Attr("name")==node.Attr("name")) && FormInteraction.Owner(Page.Document,other)==FormInteraction.Owner(Page.Document,node))
                    {FormInteraction.CaptureDefault(other);other.Attributes.Remove("checked");}
                if(type=="checkbox" && node.Attributes.ContainsKey("checked"))node.Attributes.Remove("checked");else node.Attributes["checked"]="checked";
                Reflow();return;
            }
            if(type=="reset")
            {if(FormInteraction.Reset(Page,node)){Reflow();FormNotice("Form reset to its original values.");}else FormNotice("This reset control has no HTML form.");return;}
            if(type=="file"){FormNotice("File uploads are not supported.");return;}
            if(node.Tag=="button" && (type=="" || type=="submit") || node.Tag=="input" && (type=="submit" || type=="image"))
            {SubmitForm(node,imageX,imageY);return;}
            FormNotice("This control requires website JavaScript, which Trace does not execute.");
        }
        private void OpenTextEditor(Node node)
        {
            ComputedStyle style;Styles.TryGetValue(node,out style);style=style??new ComputedStyle();
            FormInteraction.CaptureDefault(node);editingOriginalState=ControlState(node);
            editorFont=Fonts.Create(style.Get("font-family","Segoe UI"),style.FontSize*ZoomFactor,FontStyle.Regular);
            Color background=CssValues.ColorValue(style.Get("background-color"),Color.White);if(background.A!=255)background=Color.White;
            var text=new TextBox {BorderStyle=BorderStyle.None,Font=editorFont,Text=FormInteraction.Value(node),
                Multiline=node.Tag=="textarea",AcceptsReturn=node.Tag=="textarea",ReadOnly=node.Attributes.ContainsKey("readonly"),
                BackColor=background,ForeColor=CssValues.ColorValue(style.Get("color"),Color.Black),
                AccessibleName=node.Attr("aria-label")!="" ? node.Attr("aria-label") : node.Attr("name")!="" ? node.Attr("name") : "Page input"};
            if(text.BackColor.A!=255)text.BackColor=Color.White;
            text.UseSystemPasswordChar=node.Attr("type").Equals("password",StringComparison.OrdinalIgnoreCase);
            int max;if(Int32.TryParse(node.Attr("maxlength"),out max) && max>=0)text.MaxLength=Math.Min(1000000,max);else text.MaxLength=1000000;
            editingNode=node;formEditor=text;Controls.Add(text);UpdateFormEditorBounds();if(formEditor!=text || text.IsDisposed)return;text.BringToFront();text.Focus();text.SelectAll();
            text.KeyDown+=delegate(object sender,KeyEventArgs e)
            {
                if(e.KeyCode==Keys.Enter && !text.Multiline){e.Handled=true;e.SuppressKeyPress=true;Node submit=editingNode;CloseFormEditor(true);SubmitForm(submit);}
                else if(e.KeyCode==Keys.Escape){e.Handled=true;e.SuppressKeyPress=true;CloseFormEditor(true);Focus();Invalidate();}
                else if(e.KeyCode==Keys.Tab){e.Handled=true;e.SuppressKeyPress=true;FocusNextFormControl(node,e.Shift);}
            };
            text.TextChanged+=delegate{if(!closingEditor && editingNode==node)FormInteraction.SetValue(node,text.Text);};
            text.Leave+=delegate {if(!closingEditor && formEditor==text)CloseFormEditor(true);};
        }
        private sealed class OptionItem
        {public Node Node;public override string ToString(){return Node.TextContent().Trim()+(FormInteraction.Disabled(Node) ? " (disabled)" : "");}}
        private void OpenSelectEditor(Node node)
        {
            ComputedStyle style;Styles.TryGetValue(node,out style);style=style??new ComputedStyle();
            FormInteraction.CaptureDefault(node);editingOriginalState=ControlState(node);
            editorFont=Fonts.Create(style.Get("font-family","Segoe UI"),style.FontSize*ZoomFactor,FontStyle.Regular);
            if(node.Attributes.ContainsKey("multiple")){OpenMultipleSelectEditor(node);return;}
            var combo=new ComboBox {DropDownStyle=ComboBoxStyle.DropDownList,Font=editorFont,AccessibleName=node.Attr("name")!=""?node.Attr("name"):"Page selection",IntegralHeight=true,MaxDropDownItems=15};
            Node selected=FormInteraction.SelectedOption(node);int selectedIndex=-1;
            foreach(Node option in FormInteraction.Options(node)){if(option==selected)selectedIndex=combo.Items.Count;combo.Items.Add(new OptionItem{Node=option});}
            if(combo.Items.Count==0){combo.Dispose();editorFont.Dispose();editorFont=null;return;}
            combo.SelectedIndex=selectedIndex;editingNode=node;formEditor=combo;Controls.Add(combo);UpdateFormEditorBounds();if(formEditor!=combo || combo.IsDisposed)return;combo.BringToFront();combo.Focus();combo.DroppedDown=true;
            combo.SelectionChangeCommitted+=delegate
            {
                var item=combo.SelectedItem as OptionItem;
                if(item!=null && FormInteraction.Disabled(item.Node)){combo.SelectedIndex=selectedIndex;FormNotice("This option is disabled by the page.");return;}
                CloseFormEditor(true);Focus();
            };
            combo.KeyDown+=delegate(object sender,KeyEventArgs e){if(e.KeyCode==Keys.Enter || e.KeyCode==Keys.Escape){e.Handled=true;e.SuppressKeyPress=true;CloseFormEditor(e.KeyCode!=Keys.Escape);Focus();}else if(e.KeyCode==Keys.Tab){e.Handled=true;e.SuppressKeyPress=true;FocusNextFormControl(node,e.Shift);}};
            combo.Leave+=delegate{if(!closingEditor && formEditor==combo)CloseFormEditor(true);};
        }
        private void OpenMultipleSelectEditor(Node node)
        {
            var list=new CheckedListBox {Font=editorFont,BorderStyle=BorderStyle.None,CheckOnClick=true,IntegralHeight=false,
                AccessibleName=node.Attr("aria-label")!="" ? node.Attr("aria-label") : node.Attr("name")!="" ? node.Attr("name") : "Page multiple selection"};
            foreach(Node option in FormInteraction.Options(node))list.Items.Add(new OptionItem{Node=option},option.Attributes.ContainsKey("selected"));
            list.ItemCheck+=delegate(object sender,ItemCheckEventArgs e)
            {if(FormInteraction.Disabled(((OptionItem)list.Items[e.Index]).Node)){e.NewValue=e.CurrentValue;FormNotice("This option is disabled by the page.");}};
            editingNode=node;formEditor=list;Controls.Add(list);UpdateFormEditorBounds();if(formEditor!=list || list.IsDisposed)return;list.BringToFront();list.Focus();
            list.KeyDown+=delegate(object sender,KeyEventArgs e)
            {
                if(e.KeyCode==Keys.Enter || e.KeyCode==Keys.Escape){e.Handled=true;e.SuppressKeyPress=true;CloseFormEditor(e.KeyCode!=Keys.Escape);Focus();}
                else if(e.KeyCode==Keys.Tab){e.Handled=true;e.SuppressKeyPress=true;FocusNextFormControl(node,e.Shift);}
            };
            list.Leave+=delegate{if(!closingEditor && formEditor==list)CloseFormEditor(true);};
        }
        private static string ControlState(Node node)
        {
            if(node.Tag!="select")return FormInteraction.Value(node);
            var selected=new List<string>();foreach(Node option in FormInteraction.Options(node))if(option.Attributes.ContainsKey("selected"))selected.Add(option.Id.ToString());
            return String.Join(",",selected);
        }
        private void FocusNextFormControl(Node node,bool backwards)
        {
            if(TryFocusNextPageTarget(node,backwards))return;
            var candidates=new List<Node>();foreach(Node n in Page.Document.Descendants())if((FormInteraction.IsEditable(n) || n.Tag=="select") && !FormInteraction.Disabled(n))
            {
                ComputedStyle style;if(Styles.TryGetValue(n,out style) && (style.Get("visibility")=="hidden" || style.Get("visibility")=="collapse" || style.Get("display")=="none"))continue;
                foreach(LayoutBox box in Layout.Boxes)if(box.Node==n)
                {
                    RectangleF visible=box.Clip.HasValue ? RectangleF.Intersect(box.Content,box.Clip.Value) : box.Content;
                    if(visible.Width>=5 && visible.Height>=5 && visible.Right>0 && visible.Left<ViewWidth){candidates.Add(n);break;}
                }
            }
            int index=candidates.IndexOf(node);CloseFormEditor(true);
            if(candidates.Count==0 || index<0){Focus();return;}
            Node next=candidates[(index+(backwards ? candidates.Count-1 : 1))%candidates.Count];
            foreach(LayoutBox box in Layout.Boxes)if(box.Node==next){if(box.Bounds.Top<scroll || box.Bounds.Bottom>scroll+Height)SetScroll(Math.Max(0,box.Bounds.Top-20));break;}
            ActivateFormControl(next);
        }
        private void CloseFormEditor(bool commit)
        {
            if(formEditor==null || closingEditor)return;
            closingEditor=true;Control editor=formEditor;Node node=editingNode;
            if(commit)
            {
                var text=editor as TextBox;if(text!=null && text.Text!=FormInteraction.Value(node))FormInteraction.SetValue(node,text.Text);
                var combo=editor as ComboBox;if(combo!=null && combo.SelectedItem is OptionItem)
                {
                    Node chosen=((OptionItem)combo.SelectedItem).Node;
                    if(!FormInteraction.Disabled(chosen) && chosen!=FormInteraction.SelectedOption(node))
                    {foreach(Node option in FormInteraction.Options(node))option.Attributes.Remove("selected");chosen.Attributes["selected"]="selected";}
                }
                var list=editor as CheckedListBox;if(list!=null)for(int i=0;i<list.Items.Count;i++)
                {
                    Node option=((OptionItem)list.Items[i]).Node;if(FormInteraction.Disabled(option))continue;
                    if(list.GetItemChecked(i))option.Attributes["selected"]="selected";else option.Attributes.Remove("selected");
                }
            }
            bool changed=commit && ControlState(node)!=editingOriginalState;
            formEditor=null;editingNode=null;Controls.Remove(editor);editor.Dispose();if(editorFont!=null){editorFont.Dispose();editorFont=null;}closingEditor=false;
            editingOriginalState=null;
            if(changed && !IsDisposed && Page!=null)Reflow();else Invalidate();
        }
        private void UpdateFormEditorBounds()
        {
            if(formEditor==null || editingNode==null || Layout==null)return;
            LayoutBox target=null;foreach(LayoutBox box in Layout.Boxes)if(box.Node==editingNode){target=box;break;}
            if(target==null){CloseFormEditor(true);return;}
            RectangleF rectangle=target.Content;
            if(target.Clip.HasValue)rectangle=RectangleF.Intersect(rectangle,target.Clip.Value);
            rectangle=DocumentToClient(rectangle);rectangle=RectangleF.Intersect(rectangle,ClientContentRectangle);
            if(rectangle.Width<5 || rectangle.Height<5){CloseFormEditor(true);return;}
            formEditor.SetBounds((int)Math.Ceiling(rectangle.X),(int)Math.Ceiling(rectangle.Y),Math.Max(5,(int)rectangle.Width),Math.Max(5,(int)rectangle.Height));
            // Single-line Windows edits use their font height; center within the
            // CSS content rectangle rather than changing surrounding layout.
            var text=formEditor as TextBox;if(text!=null && !text.Multiline)text.Top=(int)(rectangle.Top+Math.Max(0,(rectangle.Height-text.Height)/2));
        }
        private void SubmitForm(Node control)
        {SubmitForm(control,0,0);}
        private void SubmitForm(Node control,int imageX,int imageY)
        {
            if(control==null)return;if(FormInteraction.IsEditable(control))control=FormInteraction.ImplicitSubmitter(Page,control);
            string error;Node invalid=FormInteraction.Validate(Page,control,out error);
            if(error!="")
            {
                FormNotice(error);
                if(invalid!=null){foreach(LayoutBox box in Layout.Boxes)if(box.Node==invalid){SetScroll(Math.Max(0,box.Bounds.Top-20));break;}if(FormInteraction.IsEditable(invalid) || invalid.Tag=="select")ActivateFormControl(invalid);}
                return;
            }
            FormSubmission submission=FormInteraction.Build(Page,control,imageX,imageY,out error);
            if(submission==null){FormNotice(error);return;}
            if(FormSubmitted!=null)FormSubmitted(submission);
        }
    }
}
