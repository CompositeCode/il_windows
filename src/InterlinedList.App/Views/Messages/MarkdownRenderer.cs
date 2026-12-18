using InterlinedList.Presentation.Messages;
using InterlinedList.Presentation.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace InterlinedList.App.Views.Messages;

/// <summary>
/// Renders <see cref="MessageMarkdown"/> blocks into a RichTextBlock (native MarkdownView for short
/// content, spec §11). Links open in-app when they're InterlinedList routes, otherwise in the browser.
/// </summary>
public static class MarkdownRenderer
{
    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas");

    public static void Render(RichTextBlock target, IReadOnlyList<MdBlock>? blocks)
    {
        target.Blocks.Clear();
        if (blocks is null) return;
        foreach (var block in blocks)
        {
            var paragraph = new Paragraph { Margin = new Thickness(block.Level * 16, 0, 0, 6) };
            switch (block.Kind)
            {
                case MdBlockKind.Heading:
                    paragraph.FontWeight = FontWeights.SemiBold;
                    paragraph.FontSize = block.Level <= 1 ? 20 : block.Level == 2 ? 18 : 16;
                    break;
                case MdBlockKind.Quote:
                    paragraph.Margin = new Thickness(12 + block.Level * 16, 0, 0, 6);
                    paragraph.Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
                    break;
                case MdBlockKind.Code:
                    paragraph.FontFamily = Mono;
                    break;
                case MdBlockKind.Rule:
                    paragraph.Inlines.Add(new Run { Text = "———" });
                    break;
                case MdBlockKind.ListItem when !string.IsNullOrEmpty(block.Marker):
                    paragraph.Inlines.Add(new Run { Text = block.Marker + " " });
                    break;
            }
            foreach (var run in block.Runs) paragraph.Inlines.Add(InlineFor(run));
            target.Blocks.Add(paragraph);
        }
    }

    private static Inline InlineFor(MdRun run)
    {
        if (run.Text == "\n") return new LineBreak();
        var text = new Run { Text = run.Text };
        if (run.Bold) text.FontWeight = FontWeights.Bold;
        if (run.Italic) text.FontStyle = Windows.UI.Text.FontStyle.Italic;
        if (run.Strike) text.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
        if (run.Code) text.FontFamily = Mono;
        if (run.Link == MdLinkKind.None || string.IsNullOrEmpty(run.Target)) return text;

        var link = new Hyperlink();
        link.Inlines.Add(text);
        var target = run.Target;
        var kind = run.Link;
        link.Click += async (_, _) => await OpenAsync(kind, target);
        return link;
    }

    private static async Task OpenAsync(MdLinkKind kind, string target)
    {
        var services = App.Services;
        switch (kind)
        {
            case MdLinkKind.Hashtag:
                services.GetRequiredService<INavigationService>().NavigateTo(Pages.Tag, target);
                break;
            case MdLinkKind.Mention:
                services.GetRequiredService<INavigationService>().NavigateTo(Pages.Profile, target);
                break;
            default:
                if (!await services.GetRequiredService<LinkNavigator>().TryOpenAsync(target) &&
                    Uri.TryCreate(target, UriKind.Absolute, out var uri))
                    await services.GetRequiredService<ILauncher>().OpenAsync(uri);
                break;
        }
    }
}
