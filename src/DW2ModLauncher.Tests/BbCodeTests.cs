using System.Collections.Generic;
using System.Linq;
using DW2ModLauncher.Core.Services;
using Xunit;

namespace DW2ModLauncher.Tests
{
    public class BbCodeTests
    {
        private static BbParagraph Para(string text) { return Assert.IsType<BbParagraph>(Assert.Single(BbCode.Parse(text))); }

        [Fact]
        public void Styles_AreCaseInsensitive_AndNest()
        {
            BbParagraph p = Para("a [B]b[i]c[/i][/B] d");
            Assert.Equal(new[] { "a ", "b", "c", " d" }, p.Spans.Select(s => s.Text));
            Assert.Equal(new[] { false, true, true, false }, p.Spans.Select(s => s.Bold));
            Assert.Equal(new[] { false, false, true, false }, p.Spans.Select(s => s.Italic));
        }

        [Fact]
        public void Headings_AreTheirOwnBlocks()
        {
            List<BbBlock> blocks = BbCode.Parse("[h1]Title[/h1]\nbody\n[h2]Sub[/h2]");
            Assert.Equal(new[] { 1, 0, 2 }, blocks.Cast<BbParagraph>().Select(p => p.HeadingLevel));
            Assert.Equal("body", ((BbParagraph)blocks[1]).Spans.Single().Text);
        }

        [Fact]
        public void Links_BothForms_AndOnlyAllowedSchemes()
        {
            BbParagraph p = Para("[url=https://a.example/x]see[/url] [url]steam://url/Foo[/url]");
            Assert.Equal("https://a.example/x", p.Spans[0].Url);
            Assert.Equal("see", p.Spans[0].Text);
            Assert.Equal("steam://url/Foo", p.Spans.Last().Url);

            BbParagraph bad = Para("[url=javascript:alert(1)]x[/url]");
            Assert.All(bad.Spans, s => Assert.Null(s.Url));
            Assert.Equal("[url=javascript:alert(1)]x[/url]", string.Concat(bad.Spans.Select(s => s.Text)));
        }

        [Fact]
        public void Lists_NestAndNumber_AndItemsEndAtTheNextStar()
        {
            BbList list = Assert.IsType<BbList>(Assert.Single(BbCode.Parse("[list]\n[*] one\n[*] two\n[list][*] inner[/list]\n[*] three\n[/list]")));
            Assert.False(list.Ordered);
            Assert.Equal(3, list.Items.Count);
            Assert.Equal(2, list.Items[1].Count);
            Assert.IsType<BbList>(list.Items[1][1]);

            Assert.True(Assert.IsType<BbList>(Assert.Single(BbCode.Parse("[olist][*]a[/olist]"))).Ordered);
        }

        [Fact]
        public void Quote_Code_Noparse_AndRule()
        {
            List<BbBlock> blocks = BbCode.Parse("[quote=Ann]hi[/quote][code]\n[b]x[/b]\n[/code][hr]a [noparse][b][/noparse]");
            BbQuote quote = Assert.IsType<BbQuote>(blocks[0]);
            Assert.Equal("Ann", quote.Author);
            Assert.Equal("[b]x[/b]", Assert.IsType<BbCodeBlock>(blocks[1]).Text);
            Assert.IsType<BbRule>(blocks[2]);
            BbParagraph last = Assert.IsType<BbParagraph>(blocks[3]);
            Assert.Equal("a [b]", string.Concat(last.Spans.Select(s => s.Text)));
            Assert.All(last.Spans, s => Assert.False(s.Bold));
        }

        [Fact]
        public void UnknownAndUnbalancedTags_StayAsTyped_AndOpenOnesEndWithTheText()
        {
            Assert.Equal("[foo]x[/b]", string.Concat(Para("[foo]x[/b]").Spans.Select(s => s.Text)));
            BbParagraph open = Para("[b]never closed");
            Assert.True(open.Spans.Single().Bold);
            BbList list = Assert.IsType<BbList>(Assert.Single(BbCode.Parse("[list][*]unclosed")));
            Assert.Single(list.Items);
            Assert.Equal("[*]x", string.Concat(Para("[*]x").Spans.Select(s => s.Text)));
        }

        [Fact]
        public void EmptyText_HasNoBlocks()
        {
            Assert.Empty(BbCode.Parse(""));
            Assert.Empty(BbCode.Parse("  \n "));
        }
    }
}
