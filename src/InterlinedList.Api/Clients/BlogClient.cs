using InterlinedList.Api.Http;
using InterlinedList.Core.Models;

namespace InterlinedList.Api.Clients;

/// <summary>The read-only blog (spec §12): the official blog, member blogs and email subscription.</summary>
public sealed class BlogClient(ApiClient api)
{
    /// <summary>The official InterlinedList blog, newest first; <paramref name="tag"/> filters server-side.</summary>
    public Task<Page<BlogPost>> ListOfficialAsync(string? tag = null, PageRequest? page = null, CancellationToken ct = default) =>
        api.GetPageAsync<BlogPost>("/v1/blog", page, RequestOptions.WithQuery(("official", "true"), ("tag", Blank(tag))), ct);

    public Task<BlogPostWithMarkdown> GetOfficialAsync(string slug, CancellationToken ct = default) =>
        api.GetAsync<BlogPostWithMarkdown>($"/v1/blog/{Uri.EscapeDataString(slug)}", null, ct);

    /// <summary>A member's blog, newest published first; <paramref name="tag"/> filters server-side (#545).</summary>
    public Task<Page<DocumentMeta>> ListMemberAsync(string userIdOrHandle, string? tag = null, PageRequest? page = null, CancellationToken ct = default) =>
        api.GetPageAsync<DocumentMeta>($"/v1/users/{Uri.EscapeDataString(userIdOrHandle)}/blog", page,
            RequestOptions.WithQuery(("tag", Blank(tag))), ct);

    public Task<Document> GetMemberPostAsync(string handle, string slug, CancellationToken ct = default) =>
        api.GetAsync<Document>($"/v1/users/{Uri.EscapeDataString(handle)}/blog/{Uri.EscapeDataString(slug)}", null, ct);

    /// <summary>Double opt-in email subscription; <paramref name="blog"/> is <c>official</c> or a member handle.</summary>
    public Task<BlogSubscribePending> SubscribeAsync(string email, string blog, CancellationToken ct = default) =>
        api.PostAsync<BlogSubscribePending>("/v1/blog/subscribe", new { email, blog }, null, ct);

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
