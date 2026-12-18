using InterlinedList.E2E.Support;
using InterlinedList.Presentation.Messages;

namespace InterlinedList.E2E.Messages;

public sealed class MessageMarkdownTests
{
    [Fact]
    public void Message_markdown_becomes_native_blocks_with_links_tags_and_mentions()
    {
        var blocks = MessageMarkdown.Parse(
            "Hello **bold** and *soft* with `code`, see https://example.org and [docs](https://interlinedlist.com/help).\n\n" +
            "- first #tag\n- second @grace\n\n" +
            "```\nvar x = 1;\n```\n\n" +
            "> quoted ~~old~~");

        Assert.Equal([MdBlockKind.Paragraph, MdBlockKind.ListItem, MdBlockKind.ListItem, MdBlockKind.Code, MdBlockKind.Quote],
            blocks.Select(b => b.Kind));

        var p = blocks[0].Runs;
        Assert.Contains(p, r => r.Text == "bold" && r.Bold);
        Assert.Contains(p, r => r.Text == "soft" && r.Italic);
        Assert.Contains(p, r => r.Text == "code" && r.Code);
        Assert.Contains(p, r => r.Link == MdLinkKind.Url && r.Target == "https://example.org");
        Assert.Contains(p, r => r.Text == "docs" && r.Target == "https://interlinedlist.com/help");

        Assert.Equal("•", blocks[1].Marker);
        Assert.Contains(blocks[1].Runs, r => r.Link == MdLinkKind.Hashtag && r.Target == "tag");
        Assert.Contains(blocks[2].Runs, r => r.Link == MdLinkKind.Mention && r.Target == "grace");
        Assert.Equal("var x = 1;", blocks[3].Runs.Single().Text);
        Assert.Contains(blocks[4].Runs, r => r.Text == "old" && r.Strike);
    }

    [Fact]
    public async Task Cards_expose_their_content_as_blocks()
    {
        await using var app = await TestApp.StartAsync();
        await app.PostAsAsync(app.Server.Grace, "1. one\n2. two");
        await app.SignInAsync(realtime: false);
        var card = (await app.OpenTimelineAsync()).Items.Single();
        Assert.Equal(["1.", "2."], card.ContentBlocks.Select(b => b.Marker));
        Assert.Equal("1. one\n2. two", MessageMarkdown.PlainText(card.ContentBlocks));
    }
}
