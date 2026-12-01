using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public class HtmlToTextTests
{
    private static readonly Uri Page = new("https://example.com/docs/page.html");

    [Fact]
    public void Headings_become_hash_lines()
    {
        Assert.Equal("# One\n\n### Three\n\nText", HtmlToText.Convert("<h1>One</h1><h3>Three</h3><p>Text</p>"));
    }

    [Fact]
    public void List_items_become_dash_lines()
    {
        Assert.Equal("- a\n- b", HtmlToText.Convert("<ul><li>a</li><li>b</li></ul>"));
    }

    [Theory]
    [InlineData("script")]
    [InlineData("style")]
    [InlineData("noscript")]
    [InlineData("svg")]
    [InlineData("head")]
    [InlineData("nav")]
    [InlineData("footer")]
    public void Skipped_tags_lose_their_content(string tag)
    {
        Assert.Equal("kept", HtmlToText.Convert($"<{tag}>gone</{tag}><p>kept</p>"));
    }

    [Fact]
    public void Script_with_a_tag_inside_a_string_is_removed_whole()
    {
        Assert.Equal("kept", HtmlToText.Convert("<script>var a = '<p>gone</p>';</script>kept"));
    }

    [Fact]
    public void Unclosed_script_removes_the_rest()
    {
        Assert.Equal("before", HtmlToText.Convert("before<script>gone"));
    }

    [Fact]
    public void Comments_are_removed()
    {
        Assert.Equal("a b", HtmlToText.Convert("a <!-- gone > still gone --> b"));
    }

    [Fact]
    public void Entities_are_decoded()
    {
        Assert.Equal("a & b <c> é x", HtmlToText.Convert("a &amp; b &lt;c&gt; &eacute;&nbsp;x"));
    }

    [Fact]
    public void Links_keep_their_address()
    {
        Assert.Equal("see docs (https://a.org/x) now", HtmlToText.Convert("see <a href=\"https://a.org/x\">docs</a> now"));
    }

    [Theory]
    [InlineData("other.html", "https://example.com/docs/other.html")]
    [InlineData("/root", "https://example.com/root")]
    [InlineData("../up", "https://example.com/up")]
    public void Relative_links_are_made_absolute(string href, string expected)
    {
        Assert.Equal($"x ({expected})", HtmlToText.Convert($"<a href='{href}'>x</a>", Page));
    }

    [Theory]
    [InlineData("#top")]
    [InlineData("javascript:go()")]
    [InlineData("mailto:a@b.c")]
    public void Links_that_cannot_be_followed_keep_only_the_text(string href)
    {
        Assert.Equal("x", HtmlToText.Convert($"<a href=\"{href}\">x</a>", Page));
    }

    [Fact]
    public void Only_the_href_attribute_is_used()
    {
        Assert.Equal("x (https://a.org/y)", HtmlToText.Convert("<a data-href=\"https://bad.org\" href=\"https://a.org/y\">x</a>"));
    }

    [Fact]
    public void Greater_than_inside_an_attribute_does_not_end_the_tag()
    {
        Assert.Equal("x", HtmlToText.Convert("<div title=\"a > b\">x</div>"));
    }

    [Fact]
    public void Whitespace_collapses_outside_pre_and_stays_inside()
    {
        Assert.Equal("a b\n\nx\n  y", HtmlToText.Convert("<p>a \n   b</p><pre>x\n  y</pre>"));
    }

    [Fact]
    public void Line_breaks_and_blank_lines_are_tidy()
    {
        Assert.Equal("a\nb\n\nc", HtmlToText.Convert("a<br>b<p></p><p></p><p></p><div></div>c"));
    }

    [Fact]
    public void A_lone_less_than_sign_stays_text()
    {
        Assert.Equal("1 < 2", HtmlToText.Convert("1 < 2"));
    }

    [Fact]
    public void Unfinished_tag_at_the_end_does_not_crash()
    {
        Assert.Equal("a", HtmlToText.Convert("a<div class=\"x"));
    }

    [Fact]
    public void Empty_input_gives_empty_text()
    {
        Assert.Equal("", HtmlToText.Convert(""));
    }

    [Fact]
    public void Head_without_an_end_tag_stops_at_body()
    {
        Assert.Equal("hello", HtmlToText.Convert("<head><title>x</title><body><p>hello</p>"));
    }

    [Theory]
    [InlineData("<head><script>var t='<body class=x>';doEvil();</script><title>T</title></head><body><p>real</p></body>")]
    [InlineData("<head><!-- <body> --><style>a{}</style></head><body><p>real</p></body>")]
    [InlineData("<head><style>a::before{content:'</head>'}</style></head><body><p>real</p></body>")]
    public void Body_text_inside_the_head_is_not_the_body(string html)
    {
        Assert.Equal("real", HtmlToText.Convert(html));
    }

    [Fact]
    public void Head_without_end_tag_or_body_ends_at_the_first_page_tag()
    {
        Assert.Equal("Hello world", HtmlToText.Convert("<!doctype html><head><meta charset=utf-8><title>T</title><p>Hello world"));
    }

    [Fact]
    public void Header_end_tag_does_not_close_the_head()
    {
        Assert.Equal("real", HtmlToText.Convert("<head><title>x</title></head><header>real</header>"));
    }

    [Theory]
    [InlineData("<a href=/it's>link</a><p>it's rest</p><p>tail</p>", "it's rest")]
    [InlineData("<p data-x=it's>Don't stop</p><p>more</p>", "Don't stop")]
    public void Stray_quote_does_not_pair_with_a_later_apostrophe(string html, string kept)
    {
        Assert.Contains(kept, HtmlToText.Convert(html));
    }

    [Fact]
    public void Quoted_value_can_hold_a_tag_end()
    {
        Assert.Equal("link (/x)", HtmlToText.Convert("<a title = 'a>b' href=/x>link</a>"));
    }

    [Theory]
    [InlineData("<nav>x</nav'><p>rest</p>")]
    [InlineData("<nav>x</nav a='><p>rest</p>")]
    public void Stray_quote_in_a_skipped_end_tag_keeps_the_rest_of_the_page(string html)
    {
        Assert.Equal("rest", HtmlToText.Convert(html));
    }

    [Fact]
    public void Stray_quote_in_a_tag_keeps_the_rest_of_the_page()
    {
        Assert.Contains("rest", HtmlToText.Convert("<a href=/it's>link</a><p>rest</p>"));
    }
}
