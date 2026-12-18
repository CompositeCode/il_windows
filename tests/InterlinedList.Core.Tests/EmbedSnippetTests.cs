using System.Globalization;
using InterlinedList.Core.Links;

namespace InterlinedList.Core.Tests;

public sealed class EmbedSnippetTests
{
    private static readonly DateTimeOffset Published = new(2026, 3, 9, 23, 30, 0, TimeSpan.FromHours(-5));

    [Fact]
    public void Builds_the_links_guide_snippet()
    {
        var html = EmbedSnippet.Build("m_1", new Uri("https://interlinedlist.com/@ada/m/m_1"), "Hello", "Ada Lovelace", "ada", Published);

        Assert.Equal(
            "<blockquote class=\"interlinedlist-embed\" data-id=\"m_1\" cite=\"https://interlinedlist.com/@ada/m/m_1\">\n" +
            "  <p>Hello</p>\n" +
            "  &mdash; Ada Lovelace (@ada) <a href=\"https://interlinedlist.com/@ada/m/m_1\">March 10, 2026</a>\n" +
            "</blockquote>\n" +
            "<script async src=\"https://interlinedlist.com/embed/widgets.js\" charset=\"utf-8\"></script>",
            html);
    }

    [Fact]
    public void Escapes_content_names_and_ids()
    {
        var html = EmbedSnippet.Build("m_\"1", new Uri("https://interlinedlist.com/@ada/m/m_1?a=1&b=2"),
            "<script>alert('x')</script> & \"quotes\"", "Ada <Admin>", "ada", Published);

        Assert.Contains("data-id=\"m_&quot;1\"", html);
        Assert.Contains("cite=\"https://interlinedlist.com/@ada/m/m_1?a=1&amp;b=2\"", html);
        Assert.Contains("<p>&lt;script&gt;alert(&#39;x&#39;)&lt;/script&gt; &amp; &quot;quotes&quot;</p>", html);
        Assert.Contains("&mdash; Ada &lt;Admin&gt; (@ada)", html);
        Assert.DoesNotContain("<script>alert", html);
    }

    [Fact]
    public void Keeps_only_the_first_280_characters()
    {
        var content = new string('a', 280) + "TAIL";
        var html = EmbedSnippet.Build("m_1", new Uri("https://interlinedlist.com/@ada/m/m_1"), content, "Ada", "ada", Published);
        Assert.Contains("<p>" + new string('a', 280) + "</p>", html);
        Assert.DoesNotContain("TAIL", html);
    }

    [Fact]
    public void Exactly_280_characters_are_kept_whole()
    {
        var content = new string('b', 280);
        var html = EmbedSnippet.Build("m_1", new Uri("https://interlinedlist.com/@ada/m/m_1"), content, "Ada", "ada", Published);
        Assert.Contains("<p>" + content + "</p>", html);
    }

    [Fact]
    public void Never_splits_an_emoji_at_the_cut()
    {
        var content = new string('a', 279) + "👍" + "more";
        var html = EmbedSnippet.Build("m_1", new Uri("https://interlinedlist.com/@ada/m/m_1"), content, "Ada", "ada", Published);
        Assert.Contains("<p>" + new string('a', 279) + "</p>", html);
        Assert.DoesNotContain("\uD83D", html);
    }

    [Fact]
    public void Dates_are_english_whatever_the_culture()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            var html = EmbedSnippet.Build("m_1", new Uri("https://interlinedlist.com/@ada/m/m_1"), "x", "Ada", "ada", Published);
            Assert.Contains(">March 10, 2026</a>", html);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
