using InterlinedList.Core.Models;

namespace InterlinedList.Presentation.Messages;

public enum ComposeMode { Post, Reply, Quote }

/// <summary>
/// The navigation parameter of <see cref="Services.Pages.Compose"/>: a new message, a reply, a
/// quote (Push &amp; Comment), or a draft to continue.
/// </summary>
public sealed record ComposeParameter(ComposeMode Mode, Message? Target = null, Message? Draft = null)
{
    public static ComposeParameter New { get; } = new(ComposeMode.Post);

    public static ComposeParameter ReplyTo(Message parent) => new(ComposeMode.Reply, parent);

    public static ComposeParameter QuoteOf(Message subject) => new(ComposeMode.Quote, subject);

    public static ComposeParameter ContinueDraft(Message draft) => new(ComposeMode.Post, null, draft);
}
