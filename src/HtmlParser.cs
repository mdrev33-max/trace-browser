using System;
using System.Collections.Generic;
using System.Net;
using System.Text;

namespace TraceBrowser
{
    // A small tokenizer and tree builder. It deliberately does not call an HTML library.
    // Recovery is useful rather than HTML5-complete: optional p/li/cell closes and a
    // normalized html/head/body tree are supported, but foster parenting is not.
    public static class HtmlParser
    {
        private static readonly HashSet<string> VoidTags = new HashSet<string>(
            "area base br col embed hr img input link meta param source track wbr".Split(' '));
        private static readonly HashSet<string> BlockTags = new HashSet<string>(
            "address article aside blockquote div dl fieldset footer form h1 h2 h3 h4 h5 h6 header hr main nav ol p pre section table ul".Split(' '));
        private static readonly HashSet<string> HeadTags = new HashSet<string>(
            "base link meta title style".Split(' '));

        public static Node Parse(string source)
        {
            source = source ?? "";
            var document = new Node("#document");
            var stack = new List<Node>(); stack.Add(document);
            int position = 0;
            while (position < source.Length)
            {
                if (source[position] != '<')
                {
                    int end = source.IndexOf('<', position); if (end < 0) end = source.Length;
                    AddText(stack[stack.Count - 1], Decode(source.Substring(position, end - position)));
                    position = end; continue;
                }
                if (Starts(source, position, "<!--"))
                {
                    int end = source.IndexOf("-->", position + 4, StringComparison.Ordinal);
                    position = end < 0 ? source.Length : end + 3; continue;
                }
                if (position + 1 < source.Length && (source[position + 1] == '!' || source[position + 1] == '?'))
                {
                    int end = FindTagEnd(source, position + 2);
                    position = end < 0 ? source.Length : end + 1; continue;
                }
                int cursor = position + 1; bool closing = false;
                if (cursor < source.Length && source[cursor] == '/') { closing = true; cursor++; }
                SkipSpace(source, ref cursor);
                int start = cursor;
                while (cursor < source.Length && NameChar(source[cursor])) cursor++;
                if (cursor == start || !Char.IsLetter(source[start]))
                {
                    AddText(stack[stack.Count - 1], "<"); position++; continue;
                }
                string tag = source.Substring(start, cursor - start).ToLowerInvariant();
                if (closing)
                {
                    int end = FindTagEnd(source, cursor);
                    position = end < 0 ? source.Length : end + 1;
                    Close(stack, tag); continue;
                }
                var node = new Node(tag); bool selfClosing = false;
                // Attribute scanning understands quoted >, entity values and boolean attrs.
                while (cursor < source.Length)
                {
                    SkipSpace(source, ref cursor);
                    if (cursor >= source.Length) break;
                    if (source[cursor] == '>') { cursor++; break; }
                    if (source[cursor] == '/' && cursor + 1 < source.Length && source[cursor + 1] == '>')
                    { selfClosing = true; cursor += 2; break; }
                    int attrStart = cursor;
                    while (cursor < source.Length && !Char.IsWhiteSpace(source[cursor]) && source[cursor] != '=' && source[cursor] != '>' && source[cursor] != '/') cursor++;
                    if (cursor == attrStart) { cursor++; continue; }
                    string name = source.Substring(attrStart, cursor - attrStart).ToLowerInvariant();
                    SkipSpace(source, ref cursor); string value = "";
                    if (cursor < source.Length && source[cursor] == '=')
                    {
                        cursor++; SkipSpace(source, ref cursor);
                        if (cursor < source.Length && (source[cursor] == '\'' || source[cursor] == '"'))
                        {
                            char quote = source[cursor++]; int valueStart = cursor;
                            while (cursor < source.Length && source[cursor] != quote) cursor++;
                            value = source.Substring(valueStart, cursor - valueStart);
                            if (cursor < source.Length) cursor++;
                        }
                        else
                        {
                            int valueStart = cursor;
                            while (cursor < source.Length && !Char.IsWhiteSpace(source[cursor]) && source[cursor] != '>') cursor++;
                            value = source.Substring(valueStart, cursor - valueStart);
                        }
                    }
                    if (!node.Attributes.ContainsKey(name)) node.Attributes[name] = Decode(value);
                }
                position = cursor;
                RecoverBeforeOpen(stack, tag);
                stack[stack.Count - 1].Add(node);
                if (VoidTags.Contains(tag) || selfClosing) continue;
                if (tag == "script" || tag == "style" || tag == "title" || tag == "textarea")
                {
                    int end = FindRawClose(source, position, tag);
                    string raw = source.Substring(position, (end < 0 ? source.Length : end) - position);
                    AddText(node, tag == "script" || tag == "style" ? raw : Decode(raw));
                    if (end < 0) position = source.Length;
                    else { int finish = FindTagEnd(source, end + 2 + tag.Length); position = finish < 0 ? source.Length : finish + 1; }
                    continue;
                }
                stack.Add(node);
            }
            NormalizeDocument(document);
            return document;
        }

        private static void RecoverBeforeOpen(List<Node> stack, string tag)
        {
            if (BlockTags.Contains(tag)) CloseInScope(stack, "p", "html body table td th".Split(' '));
            if (tag == "li") CloseInScope(stack, "li", "ul ol".Split(' '));
            if (tag == "dt" || tag == "dd") { CloseInScope(stack, "dt", new[] { "dl" }); CloseInScope(stack, "dd", new[] { "dl" }); }
            if (tag == "tr") CloseInScope(stack, "tr", new[] { "table" });
            if (tag == "td" || tag == "th") { CloseInScope(stack, "td", new[] { "tr", "table" }); CloseInScope(stack, "th", new[] { "tr", "table" }); }
            if (tag == "option") CloseInScope(stack, "option", new[] { "select" });
            if (tag == "body") Close(stack, "head");
            if (stack.Count > 1 && stack[stack.Count - 1].Tag == "head" && !HeadTags.Contains(tag) && tag != "script") Close(stack, "head");
        }
        private static void CloseInScope(List<Node> stack, string tag, string[] boundaries)
        {
            for (int i = stack.Count - 1; i > 0; i--)
            {
                if (stack[i].Tag == tag) { stack.RemoveRange(i, stack.Count - i); return; }
                if (Array.IndexOf(boundaries, stack[i].Tag) >= 0) return;
            }
        }
        private static void Close(List<Node> stack, string tag)
        {
            for (int i = stack.Count - 1; i > 0; i--) if (stack[i].Tag == tag)
            { stack.RemoveRange(i, stack.Count - i); return; }
        }
        private static void NormalizeDocument(Node document)
        {
            Node html = null, head = null, body = null;
            foreach (var n in document.Children) if (n.Tag == "html") { html = n; break; }
            if (html == null) html = new Node("html");
            foreach (var n in html.Children) { if (n.Tag == "head" && head == null) head = n; if (n.Tag == "body" && body == null) body = n; }
            foreach (var n in document.Children) { if (n.Tag == "head" && head == null) head = n; if (n.Tag == "body" && body == null) body = n; }
            if (head == null) head = new Node("head"); if (body == null) body = new Node("body");
            var loose = new List<Node>();
            foreach (var n in document.Children) if (n != html && n != head && n != body) loose.Add(n);
            foreach (var n in html.Children) if (n != head && n != body) loose.Add(n);
            document.Children.Clear(); html.Children.Clear(); document.Add(html); html.Add(head); html.Add(body);
            foreach (var n in loose)
            {
                if (HeadTags.Contains(n.Tag)) head.Add(n);
                else if (n.Tag == "html" || n.Tag == "head" || n.Tag == "body")
                { var children = new List<Node>(n.Children); foreach (var child in children) body.Add(child); }
                else body.Add(n);
            }
        }
        private static void AddText(Node parent, string text)
        {
            if (text.Length == 0) return;
            if (parent.Children.Count > 0 && parent.Children[parent.Children.Count - 1].IsText) parent.Children[parent.Children.Count - 1].Text += text;
            else { var node = new Node("#text"); node.Text = text; parent.Add(node); }
        }
        private static string Decode(string s) { return WebUtility.HtmlDecode(s); }
        private static bool NameChar(char c) { return Char.IsLetterOrDigit(c) || c == ':' || c == '_' || c == '-'; }
        private static void SkipSpace(string s, ref int i) { while (i < s.Length && Char.IsWhiteSpace(s[i])) i++; }
        private static bool Starts(string s, int i, string target)
        { return i + target.Length <= s.Length && String.Compare(s, i, target, 0, target.Length, StringComparison.OrdinalIgnoreCase) == 0; }
        private static int FindTagEnd(string s, int i)
        {
            char quote = '\0';
            for (; i < s.Length; i++)
            {
                char c = s[i]; if (quote != '\0') { if (c == quote) quote = '\0'; }
                else if (c == '\'' || c == '"') quote = c; else if (c == '>') return i;
            }
            return -1;
        }
        private static int FindRawClose(string s, int i, string tag)
        {
            string target = "</" + tag;
            while (i < s.Length)
            {
                int found = s.IndexOf(target, i, StringComparison.OrdinalIgnoreCase); if (found < 0) return -1;
                int after = found + target.Length;
                if (after == s.Length || Char.IsWhiteSpace(s[after]) || s[after] == '>') return found;
                i = after;
            }
            return -1;
        }
    }
}
