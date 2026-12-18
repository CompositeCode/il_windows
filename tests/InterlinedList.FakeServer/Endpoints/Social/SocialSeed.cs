namespace InterlinedList.FakeServer.Endpoints.Social;

/// <summary>Sample people, posts, lists, documents and blog posts for the Social tests.</summary>
public static class SocialSeed
{
    public const string LinEmail = "lin@example.com";

    public static void Seed(FakeServerHost host)
    {
        var state = host.State;
        var store = state.Social();
        lock (state.Gate)
        {
            if (store.Seeded) return;
            store.Seeded = true;
        }
        var ada = host.Ada;
        var grace = host.Grace;
        var lin = host.AddPrivateUser(LinEmail, "lin", "Lin Park");
        lin.Bio = "Private account. Ask first.";
        var ken = state.AddUser("ken@example.com", FakeServerHost.AdaPassword, "ken", "Ken Thompson");
        ken.Bio = "Unix, C, and chess endgames.";
        var barbara = state.AddUser("barbara@example.com", FakeServerHost.AdaPassword, "barbara", "Barbara Liskov");
        barbara.Bio = "Substitutability matters.";
        grace.Bio = "Rear admiral. Compilers. Nanoseconds.";
        ada.Bio = "The analytical engine weaves algebraic patterns.";

        var now = DateTimeOffset.UtcNow;
        lock (state.Gate)
        {
            store.Follows.Add((grace.Id, ada.Id));
            store.Follows.Add((grace.Id, ken.Id));
            store.Follows.Add((barbara.Id, grace.Id));

            // ── Official blog ──
            store.BlogPosts.Add(new FakeBlogPost
            {
                Id = FakeIds.New("d_"), Slug = "introducing-lists", Title = "Introducing lists",
                Excerpt = "Structured lists with fields, views and sharing.",
                HeroUrl = "https://cdn.interlinedlist.com/blog/lists.png", HeroAlt = "A table of books with ratings",
                Tags = ["product", "lists"], PublishedAt = now.AddDays(-1),
                Markdown = "## Lists are here\n\nKeep **anything** in a list. Read [the help](/help/lists) or visit [our friends](https://example.org).\n\n<script>alert('x')</script>\n\n![chart](https://cdn.interlinedlist.com/blog/chart.png)\n\n[bad](javascript:alert(1))",
            });
            store.BlogPosts.Add(new FakeBlogPost
            {
                Id = FakeIds.New("d_"), Slug = "documents-that-think", Title = "Documents that think",
                Excerpt = "Live co-editing and AI assistance.", Tags = ["product", "documents"], PublishedAt = now.AddDays(-5),
                Markdown = "# Documents\n\nWrite together, in real time.",
            });
            store.BlogPosts.Add(new FakeBlogPost
            {
                Id = FakeIds.New("d_"), Slug = "our-privacy-promise", Title = "Our privacy promise",
                Excerpt = "No ads. No tracking.", Tags = ["privacy"], PublishedAt = now.AddDays(-30),
                Markdown = "We don't sell your data.",
            });

            // ── Grace's blog ──
            store.BlogPosts.Add(new FakeBlogPost
            {
                Id = FakeIds.New("d_"), Slug = "the-first-bug", Title = "The first bug", Owner = grace,
                Excerpt = "It really was a moth.", HeroUrl = "https://cdn.interlinedlist.com/u/grace/moth.jpg",
                HeroAlt = "A moth taped into a logbook", Tags = ["history"], PublishedAt = now.AddDays(-2),
                Markdown = "In 1947 we found a **moth** in relay 70.",
            });
            store.BlogPosts.Add(new FakeBlogPost
            {
                Id = FakeIds.New("d_"), Slug = "why-cobol", Title = "Why COBOL", Owner = grace,
                Excerpt = "Programs for people.", Tags = ["languages", "history"], PublishedAt = now.AddDays(-10),
                Markdown = "Programs should read like English.",
            });
            store.BlogPosts.Add(new FakeBlogPost
            {
                Id = FakeIds.New("d_"), Slug = "nanoseconds", Title = "Nanoseconds", Owner = grace,
                Excerpt = "About a foot of wire.", Tags = ["teaching"], PublishedAt = now.AddDays(-20),
                Markdown = "Here is a nanosecond.",
            });

            // ── Messages ──
            void Post(FakeUser author, string content, int minutesAgo, string kind = "post", bool media = false, params string[] tags) =>
                store.Messages.Add(new FakeSampleMessage
                {
                    Id = FakeIds.New("m_"), Author = author, Content = content, Kind = kind, HasMedia = media,
                    Tags = tags.ToList(), PublishedAt = now.AddMinutes(-minutesAgo),
                });
            Post(grace, "Compilers translate ideas into machines #compilers", 10, tags: "compilers");
            Post(grace, "The first bug was a moth #history", 20, media: true, tags: "history");
            Post(grace, "Agreed, Ada!", 25, kind: "reply");
            Post(ada, "Notes on the analytical engine #math #history", 30, tags: ["math", "history"]);
            Post(ken, "Unix philosophy: do one thing well #unix", 40, tags: "unix");
            Post(lin, "Private thoughts #private", 50, tags: "private");
            for (var i = 1; i <= 30; i++) Post(ken, $"Weekly music pick {i} #music", 100 + i, tags: "music");
            store.Messages[0].DugBy.Add(ada.Id);

            // ── Public lists and documents ──
            store.Lists.Add(new FakeSampleItem { Id = FakeIds.New("l_"), Owner = grace, Title = "Programming languages", Slug = "programming-languages", Description = "Every language I've used", Tags = ["languages"] });
            store.Lists.Add(new FakeSampleItem { Id = FakeIds.New("l_"), Owner = ada, Title = "Reading list", Slug = "reading-list", Tags = ["books"] });
            for (var i = 1; i <= 30; i++)
                store.Lists.Add(new FakeSampleItem { Id = FakeIds.New("l_"), Owner = ken, Title = $"Music playlist {i}", Slug = $"music-playlist-{i}", Tags = ["music"] });
            store.Documents.Add(new FakeSampleItem { Id = FakeIds.New("d_"), Owner = grace, Title = "Compiler notes", Slug = "compiler-notes", Tags = ["compilers"] });
            store.Documents.Add(new FakeSampleItem { Id = FakeIds.New("d_"), Owner = ada, Title = "Engine design", Slug = "engine-design", Tags = ["math"] });
        }
    }
}
