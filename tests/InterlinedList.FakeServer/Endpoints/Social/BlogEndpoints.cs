using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace InterlinedList.FakeServer.Endpoints.Social;

/// <summary>The read-only blog: official posts, member blogs (with <c>?tag=</c>, #545) and email subscription.</summary>
public static class BlogEndpoints
{
    public static void Map(WebApplication app, FakeServerHost host)
    {
        var state = host.State;

        List<FakeBlogPost> Posts(Func<FakeBlogPost, bool> where, string? tag)
        {
            lock (state.Gate)
                return state.Social().BlogPosts
                    .Where(where)
                    .Where(p => string.IsNullOrEmpty(tag) || p.Tags.Contains(tag.TrimStart('#'), StringComparer.OrdinalIgnoreCase))
                    .OrderByDescending(p => p.PublishedAt)
                    .ToList();
        }

        app.MapGet("/v1/blog", (HttpContext ctx) =>
        {
            if (ctx.Request.Query["official"] == "false")
                throw FakeHttp.Error(422, "validation_failed", "Member blogs are listed under /v1/users/{id}/blog.");
            var tag = ctx.Request.Query["tag"].ToString();
            return FakeHttp.Page(ctx, Posts(p => p.IsOfficial, tag).Select(p => SocialShapes.BlogPost(p, markdown: false)));
        });

        app.MapGet("/v1/blog/{slug}", (string slug) =>
        {
            var post = Posts(p => p.IsOfficial && p.Slug == slug, null).FirstOrDefault() ?? throw FakeHttp.NotFound("That post doesn't exist.");
            return FakeHttp.Json(SocialShapes.BlogPost(post, markdown: true));
        });

        app.MapPost("/v1/blog/subscribe", async (HttpContext ctx) =>
        {
            var body = await FakeHttp.BodyAsync(ctx);
            var email = body.Str("email") ?? "";
            var blog = body.Str("blog") ?? "";
            if (!email.Contains('@') || email.Length < 3) throw FakeHttp.Validation("email", "Enter a valid email address.");
            if (blog.Length == 0) throw FakeHttp.Validation("blog", "Required.");
            lock (state.Gate) state.Social().BlogSubscriptions.Add((email, blog));
            return FakeHttp.Json(new { status = "pending" }, 202);
        });

        app.MapGet("/v1/users/{id}/blog", (HttpContext ctx, string id) =>
        {
            var owner = state.UserById(id) ?? throw FakeHttp.NotFound("That person doesn't exist.");
            var tag = ctx.Request.Query["tag"].ToString();
            return FakeHttp.Page(ctx, Posts(p => p.Owner?.Id == owner.Id, tag).Select(p => SocialShapes.BlogPost(p, markdown: false)));
        });

        app.MapGet("/v1/users/{handle}/blog/{slug}", (string handle, string slug) =>
        {
            var owner = state.UserByHandle(handle) ?? throw FakeHttp.NotFound("That person doesn't exist.");
            var post = Posts(p => p.Owner?.Id == owner.Id && p.Slug == slug, null).FirstOrDefault()
                       ?? throw FakeHttp.NotFound("That post doesn't exist.");
            return FakeHttp.Json(SocialShapes.BlogPost(post, markdown: true));
        });
    }
}
