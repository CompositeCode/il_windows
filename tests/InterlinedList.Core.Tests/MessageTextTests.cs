using InterlinedList.Core.Text;

namespace InterlinedList.Core.Tests;

public sealed class MessageTextTests
{
    [Theory]
    [InlineData(null, 0)]
    [InlineData("", 0)]
    [InlineData("hello", 5)]
    [InlineData("héllo", 5)]
    [InlineData("héllo", 5)]                 // e + combining acute
    [InlineData("👍", 1)]                           // surrogate pair
    [InlineData("👍🏽", 1)]                          // skin tone modifier
    [InlineData("👨‍👩‍👧‍👦", 1)]                         // ZWJ family
    [InlineData("🇺🇸🇯🇵", 2)]                         // two flags
    [InlineData("a👍b", 3)]
    [InlineData("\r\n", 1)]
    public void Counts_user_visible_characters(string? text, int expected)
    {
        Assert.Equal(expected, MessageText.Length(text));
    }

    [Fact]
    public void Finds_hashtags_lowercased_and_distinct()
    {
        Assert.Equal(["rust", "dotnet", "café", "a_1"],
            MessageText.Hashtags("Learning #Rust and #dotnet, #rust again. #Café #a_1"));
    }

    [Theory]
    [InlineData("no tags here")]
    [InlineData("issue#12 and ##double")]
    [InlineData("a lone # sign")]
    [InlineData(null)]
    public void Ignores_things_that_arent_hashtags(string? text)
    {
        Assert.Empty(MessageText.Hashtags(text));
    }

    [Fact]
    public void Caps_hashtags_at_64_characters()
    {
        var tag = new string('a', 70);
        Assert.Equal([new string('a', 64)], MessageText.Hashtags("#" + tag));
    }

    [Fact]
    public void Finds_mentions_lowercased_and_distinct()
    {
        Assert.Equal(["ada", "grace_h"], MessageText.Mentions("cc @Ada and @grace_h, thanks @ada"));
    }

    [Theory]
    [InlineData("mail me at ada@example.com")]
    [InlineData("@ab is too short")]
    [InlineData(null)]
    public void Ignores_emails_and_short_handles(string? text)
    {
        Assert.Empty(MessageText.Mentions(text));
    }

    [Theory]
    [InlineData("a, b ,c", new[] { "a", "b", "c" })]
    [InlineData(" Book ,book, BOOK , film", new[] { "Book", "film" })]
    [InlineData(",, ,", new string[0])]
    [InlineData("", new string[0])]
    [InlineData(null, new string[0])]
    public void Parses_extra_tags(string? input, string[] expected)
    {
        Assert.Equal(expected, MessageText.ParseExtraTags(input));
    }

    [Fact]
    public void Token_at_the_caret_returns_the_query()
    {
        const string text = "hello @gra";
        Assert.Equal((6, "gra"), MessageText.TokenAt(text, text.Length, '@'));
        Assert.Equal((6, "g"), MessageText.TokenAt(text, 8, '@'));
        Assert.Equal((6, ""), MessageText.TokenAt(text, 7, '@'));
    }

    [Fact]
    public void Token_at_works_for_hashtags_at_the_start()
    {
        Assert.Equal((0, "dot"), MessageText.TokenAt("#dot", 4, '#'));
    }

    [Theory]
    [InlineData("hello world", 11)]       // not a trigger word
    [InlineData("hello @gra", 5)]         // caret in another word
    [InlineData("hello @gra", 6)]         // caret just before the trigger
    [InlineData("@ada", 0)]
    [InlineData("hello @gra ", 11)]       // after a space
    [InlineData("hello", -1)]
    [InlineData("hello", 6)]
    [InlineData("", 0)]
    [InlineData("email@ada", 9)]
    public void Token_at_returns_null_outside_a_token(string text, int caret)
    {
        Assert.Null(MessageText.TokenAt(text, caret, '@'));
    }
}
