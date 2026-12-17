using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace DW2ModLauncher.Core.Services
{
    /// <summary>A run of text with one style. <see cref="Url"/> is set for a link (http, https or steam only).</summary>
    public sealed class BbSpan
    {
        public string Text { get; set; } = "";
        public bool Bold { get; set; }
        public bool Italic { get; set; }
        public bool Underline { get; set; }
        public bool Strike { get; set; }
        public string Url { get; set; }

        public bool SameStyle(BbSpan other)
        {
            return Bold == other.Bold && Italic == other.Italic && Underline == other.Underline && Strike == other.Strike && Url == other.Url;
        }
    }

    public abstract class BbBlock { }

    /// <summary>Flowing text; <see cref="HeadingLevel"/> is 1 to 3 for [h1] to [h3], 0 for body text. Newlines inside the spans are line breaks.</summary>
    public sealed class BbParagraph : BbBlock
    {
        public int HeadingLevel { get; set; }
        public List<BbSpan> Spans { get; } = new List<BbSpan>();
    }

    public sealed class BbRule : BbBlock { }

    public sealed class BbCodeBlock : BbBlock
    {
        public string Text { get; set; } = "";
    }

    public sealed class BbQuote : BbBlock
    {
        public string Author { get; set; }
        public List<BbBlock> Blocks { get; } = new List<BbBlock>();
    }

    public sealed class BbList : BbBlock
    {
        public bool Ordered { get; set; }
        public List<List<BbBlock>> Items { get; } = new List<List<BbBlock>>();
    }

    /// <summary>
    /// A reader for the part of Steam's BBCode a mod description uses, for showing it as Steam would. No UI.
    /// Understood: [b] [i] [u] [strike], [h1]-[h3], [url=..]text[/url] and [url]..[/url] (http, https and steam links only), [list]/[olist] with [*] (nested),
    /// [quote] / [quote=author], [code], [noparse], [hr]. [img] shows as a link to its address; [spoiler] and the [table] tags show their content with the tags dropped
    /// ([/tr] ends a line, [/td] and [/th] a space). A tag that is not understood, a closing tag with nothing open, or a link whose address is not allowed stays in
    /// the text as typed, so the author sees what Steam would also show. Tag names are not case sensitive. A tag left open applies to the end of what it is in.
    /// </summary>
    public static class BbCode
    {
        private static readonly Regex Tag = new Regex(@"\[(/?)(\*|[a-zA-Z][a-zA-Z0-9]*)(?:=([^\]\r\n]*))?\]", RegexOptions.Compiled);
        private static readonly string[] LinkSchemes = { "http://", "https://", "steam://" };

        /// <summary>True when the address is one a description link may open: http, https or steam.</summary>
        public static bool IsAllowedLink(string url)
        {
            return !string.IsNullOrWhiteSpace(url) && LinkSchemes.Any(s => url.StartsWith(s, StringComparison.OrdinalIgnoreCase)) && !url.Any(char.IsWhiteSpace);
        }

        public static List<BbBlock> Parse(string text)
        {
            if (string.IsNullOrEmpty(text)) return new List<BbBlock>();
            return new Reader(text.Replace("\r\n", "\n").Replace('\r', '\n')).Run();
        }

        private enum FrameKind { Root, List, Item, Quote }

        private sealed class Frame
        {
            public FrameKind Kind;
            public bool Ordered;
            public string Author;
            public readonly List<BbBlock> Blocks = new List<BbBlock>();
            public readonly List<List<BbBlock>> Items = new List<List<BbBlock>>();
        }

        private sealed class Reader
        {
            private readonly string src;
            private readonly List<Frame> stack = new List<Frame> { new Frame { Kind = FrameKind.Root } };
            private List<BbSpan> pending = new List<BbSpan>();
            private int heading, bold, italic, underline, strike;
            private string url;

            public Reader(string source) { src = source; }

            public List<BbBlock> Run()
            {
                int pos = 0;
                while (pos < src.Length)
                {
                    Match m = Tag.Match(src, pos);
                    if (!m.Success) { Text(src.Substring(pos)); break; }
                    if (m.Index > pos) Text(src.Substring(pos, m.Index - pos));
                    pos = m.Index + m.Length;
                    if (!Handle(m.Groups[1].Value.Length > 0, m.Groups[2].Value.ToLowerInvariant(), m.Groups[3].Success ? m.Groups[3].Value.Trim().Trim('"') : null, ref pos))
                        Text(m.Value);
                }
                FlushParagraph();
                while (stack.Count > 1) CloseTop();
                return stack[0].Blocks;
            }

            private bool Handle(bool closing, string name, string arg, ref int pos)
            {
                switch (name)
                {
                    case "b": return Toggle(closing, ref bold);
                    case "i": return Toggle(closing, ref italic);
                    case "u": return Toggle(closing, ref underline);
                    case "strike": return Toggle(closing, ref strike);
                    case "h1":
                    case "h2":
                    case "h3":
                        {
                            int level = name[1] - '0';
                            if (!closing) { FlushParagraph(); heading = level; return true; }
                            if (heading != level) return false;
                            FlushParagraph();
                            heading = 0;
                            return true;
                        }
                    case "url":
                        if (closing)
                        {
                            if (url == null) return false;
                            url = null;
                            return true;
                        }
                        if (url != null) return false;
                        if (arg != null)
                        {
                            if (!IsAllowedLink(arg)) return false;
                            url = arg;
                            return true;
                        }
                        {
                            // [url]address[/url]: the text between is both the address and what is shown
                            int end = src.IndexOf("[/url]", pos, StringComparison.OrdinalIgnoreCase);
                            if (end < 0) return false;
                            string address = src.Substring(pos, end - pos).Trim();
                            if (!IsAllowedLink(address)) return false;
                            string saved = url;
                            url = address;
                            Text(address);
                            url = saved;
                            pos = end + "[/url]".Length;
                            return true;
                        }
                    case "list":
                    case "olist":
                        if (closing) return CloseTo(FrameKind.List);
                        FlushParagraph();
                        stack.Add(new Frame { Kind = FrameKind.List, Ordered = name == "olist" });
                        return true;
                    case "*":
                        {
                            if (closing) return true;
                            int list = stack.FindLastIndex(f => f.Kind == FrameKind.List);
                            if (list < 0) return false;
                            FlushParagraph();
                            while (stack.Count - 1 > list) CloseTop();
                            stack.Add(new Frame { Kind = FrameKind.Item });
                            return true;
                        }
                    case "quote":
                        if (closing) return CloseTo(FrameKind.Quote);
                        FlushParagraph();
                        stack.Add(new Frame { Kind = FrameKind.Quote, Author = string.IsNullOrWhiteSpace(arg) ? null : arg });
                        return true;
                    case "code":
                        {
                            if (closing) return false;
                            string raw = Raw("code", ref pos);
                            FlushParagraph();
                            AddBlock(new BbCodeBlock { Text = raw.Trim('\n') });
                            return true;
                        }
                    case "noparse":
                        if (closing) return false;
                        Text(Raw("noparse", ref pos));
                        return true;
                    case "hr":
                        if (closing) return false;
                        FlushParagraph();
                        AddBlock(new BbRule());
                        return true;
                    case "img":
                        {
                            if (closing) return false;
                            int end = src.IndexOf("[/img]", pos, StringComparison.OrdinalIgnoreCase);
                            if (end < 0) return false;
                            string address = src.Substring(pos, end - pos).Trim();
                            string saved = url;
                            url = IsAllowedLink(address) ? address : saved;
                            Text(address);
                            url = saved;
                            pos = end + "[/img]".Length;
                            return true;
                        }
                    case "spoiler":
                    case "table":
                    case "tr":
                    case "td":
                    case "th":
                        if (closing && name == "tr") Text("\n");
                        else if (closing && (name == "td" || name == "th")) Text(" ");
                        return true;
                    default:
                        return false;
                }
            }

            private static bool Toggle(bool closing, ref int depth)
            {
                if (!closing) { depth++; return true; }
                if (depth == 0) return false;
                depth--;
                return true;
            }

            /// <summary>The text up to the closing tag of a tag whose content is not read ([code], [noparse]); the rest of the text when it never closes.</summary>
            private string Raw(string name, ref int pos)
            {
                string close = "[/" + name + "]";
                int end = src.IndexOf(close, pos, StringComparison.OrdinalIgnoreCase);
                string raw = end < 0 ? src.Substring(pos) : src.Substring(pos, end - pos);
                pos = end < 0 ? src.Length : end + close.Length;
                return raw;
            }

            private void Text(string s)
            {
                if (s.Length == 0) return;
                BbSpan span = new BbSpan { Text = s, Bold = bold > 0, Italic = italic > 0, Underline = underline > 0, Strike = strike > 0, Url = url };
                if (pending.Count > 0 && pending[pending.Count - 1].SameStyle(span)) pending[pending.Count - 1].Text += s;
                else pending.Add(span);
            }

            /// <summary>Ends the paragraph being read, if it has anything but white space: the blank lines around a block belong to the block's spacing.</summary>
            private void FlushParagraph()
            {
                List<BbSpan> spans = pending;
                pending = new List<BbSpan>();
                while (spans.Count > 0 && string.IsNullOrWhiteSpace(spans[0].Text)) spans.RemoveAt(0);
                while (spans.Count > 0 && string.IsNullOrWhiteSpace(spans[spans.Count - 1].Text)) spans.RemoveAt(spans.Count - 1);
                if (spans.Count == 0) return;
                spans[0].Text = spans[0].Text.TrimStart();
                spans[spans.Count - 1].Text = spans[spans.Count - 1].Text.TrimEnd();
                BbParagraph paragraph = new BbParagraph { HeadingLevel = heading };
                paragraph.Spans.AddRange(spans);
                AddBlock(paragraph);
            }

            /// <summary>Adds to the innermost frame; text straight inside a list, before any [*], becomes an item of its own.</summary>
            private void AddBlock(BbBlock block)
            {
                if (stack[stack.Count - 1].Kind == FrameKind.List) stack.Add(new Frame { Kind = FrameKind.Item });
                stack[stack.Count - 1].Blocks.Add(block);
            }

            private bool CloseTo(FrameKind kind)
            {
                int index = stack.FindLastIndex(f => f.Kind == kind);
                if (index < 0) return false;
                FlushParagraph();
                while (stack.Count - 1 >= index) CloseTop();
                return true;
            }

            private void CloseTop()
            {
                Frame frame = stack[stack.Count - 1];
                stack.RemoveAt(stack.Count - 1);
                Frame parent = stack[stack.Count - 1];
                switch (frame.Kind)
                {
                    case FrameKind.Item:
                        parent.Items.Add(frame.Blocks);
                        break;
                    case FrameKind.List:
                        BbList list = new BbList { Ordered = frame.Ordered };
                        list.Items.AddRange(frame.Items);
                        parent.Blocks.Add(list);
                        break;
                    case FrameKind.Quote:
                        BbQuote quote = new BbQuote { Author = frame.Author };
                        quote.Blocks.AddRange(frame.Blocks);
                        parent.Blocks.Add(quote);
                        break;
                }
            }
        }
    }
}
