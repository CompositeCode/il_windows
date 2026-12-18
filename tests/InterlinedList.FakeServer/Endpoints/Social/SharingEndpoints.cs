using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace InterlinedList.FakeServer.Endpoints.Social;

/// <summary>
/// Sharing for <c>lists</c>, <c>documents</c>, <c>list-folders</c> and <c>doc-folders</c>, keyed by
/// (type, id) without needing the resource to exist: access, grants, links (optional password),
/// invites and watch; plus opening links, claiming them, invites and shared-with-me.
/// The first person to touch an item's sharing owns it unless a test calls <c>SetShareOwner</c>.
/// Lists/Documents fakes that map the literal routes (e.g. <c>/v1/lists/{id}/access</c>) take precedence.
/// </summary>
public static class SharingEndpoints
{
    private static readonly string[] Types = ["lists", "documents", "list-folders", "doc-folders"];
    private static readonly string[] Roles = ["viewer", "commenter", "editor", "manager"];
    private static readonly string[] LinkRoles = ["viewer", "commenter", "editor"];

    public static int Rank(string? role) => role switch
    {
        "viewer" => 1, "commenter" => 2, "editor" => 3, "manager" => 4, "owner" => 5, _ => 0,
    };

    /// <summary>The share record for (type, id), created on first use. Call under the state lock.</summary>
    public static FakeShare ShareOf(FakeServerHost host, string type, string id)
    {
        if (!Types.Contains(type)) throw FakeHttp.NotFound();
        var shares = host.State.Social().Shares;
        if (!shares.TryGetValue((type, id), out var share))
        {
            share = new FakeShare { Type = type, Id = id, Title = $"Shared {type.TrimEnd('s')} {id}" };
            shares[(type, id)] = share;
        }
        return share;
    }

    /// <summary>Everyone's role on an item: owner, the best grant, or none.</summary>
    public static string RoleOf(FakeShare share, FakeUser user) =>
        share.OwnerId == user.Id ? "owner"
        : share.Grants.Where(g => g.User.Id == user.Id).Select(g => g.Role).OrderByDescending(Rank).FirstOrDefault() ?? "none";

    public static void Map(WebApplication app, FakeServerHost host)
    {
        var state = host.State;
        var store = state.Social();

        FakeShare Owned(HttpContext ctx, string type, string id, out FakeUser me, out string role)
        {
            me = ctx.User(host);
            var share = ShareOf(host, type, id);
            share.OwnerId ??= me.Id;
            role = RoleOf(share, me);
            return share;
        }

        void RequireManager(string role)
        {
            if (Rank(role) < Rank("manager")) throw FakeHttp.Error(403, "forbidden", "Only managers can change who has access.");
        }

        object Grant(FakeShare share, FakeGrant g) => new
        {
            id = g.Id,
            resource_type = share.Type,
            resource_id = share.Id,
            principal_type = "user",
            principal_id = g.User.Id,
            principal = new { handle = g.User.Handle, display_name = g.User.DisplayName },
            role = g.Role,
            granted_by = g.GrantedBy,
            created_at = g.CreatedAt,
        };

        object Link(FakeShareLink l, bool withToken) => new
        {
            id = l.Id,
            role = l.Role,
            requires_sign_in = false,
            has_password = l.Password is not null,
            expires_at = l.ExpiresAt,
            revoked_at = l.RevokedAt,
            last_used_at = l.LastUsedAt,
            created_at = l.CreatedAt,
            url = withToken ? "https://interlinedlist.com/s/" + l.Token : null,
            token = withToken ? l.Token : null,
        };

        object Invite(FakeInvite i) => new { id = i.Id, email = i.Email, role = i.Role, expires_at = i.ExpiresAt, created_at = i.CreatedAt };

        app.MapGet("/v1/{type}/{id}/access", (HttpContext ctx, string type, string id) =>
        {
            lock (state.Gate)
            {
                var share = Owned(ctx, type, id, out _, out var role);
                if (role == "none") throw FakeHttp.NotFound();
                var manage = Rank(role) >= Rank("manager");
                return FakeHttp.Json(new
                {
                    my_role = role,
                    owner_id = share.OwnerId,
                    visibility = share.Visibility,
                    grants = manage ? share.Grants.Select(g => Grant(share, g)).ToList() : new List<object>(),
                    links = manage ? share.Links.Where(l => l.IsLive).Select(l => Link(l, false)).ToList() : new List<object>(),
                    invites = manage ? share.Invites.Where(i => i.State == "pending").Select(Invite).ToList() : new List<object>(),
                });
            }
        });

        app.MapPost("/v1/{type}/{id}/grants", async (HttpContext ctx, string type, string id) =>
        {
            var body = await FakeHttp.BodyAsync(ctx);
            var newRole = body.Str("role") ?? "";
            if (!Roles.Contains(newRole)) throw FakeHttp.Validation("role", "Choose a role.");
            if (body.Str("principal_type") is not "user") throw FakeHttp.Validation("principal_type", "Only people can be invited here.");
            FakeUser grantee;
            object result;
            FakeShare share;
            FakeUser me;
            lock (state.Gate)
            {
                share = Owned(ctx, type, id, out me, out var role);
                RequireManager(role);
                if (Rank(newRole) > Rank(role)) throw FakeHttp.Error(403, "forbidden", "You can give a role up to your own.");
                var handle = body.Str("handle");
                var principalId = body.Str("principal_id");
                grantee = (handle is not null ? state.UserByHandle(handle) : principalId is not null ? state.UserById(principalId) : null)
                          ?? throw FakeHttp.Validation("handle", "There's no one with that handle.");
                if (grantee.Id == share.OwnerId) throw FakeHttp.Validation("handle", "That's the owner.");
                var existing = share.Grants.FirstOrDefault(g => g.User.Id == grantee.Id);
                if (existing is not null) existing.Role = newRole;
                else share.Grants.Add(existing = new FakeGrant { Id = FakeIds.New("gr_"), User = grantee, Role = newRole, GrantedBy = me.Id });
                result = Grant(share, existing);
            }
            host.AddNotification(grantee, "share.granted", $"{me.DisplayName} shared {share.Title} with you", share.Route, me);
            return FakeHttp.Json(result, 201);
        });

        app.MapPatch("/v1/{type}/{id}/grants/{grantId}", async (HttpContext ctx, string type, string id, string grantId) =>
        {
            var body = await FakeHttp.BodyAsync(ctx);
            var newRole = body.Str("role") ?? "";
            if (!Roles.Contains(newRole)) throw FakeHttp.Validation("role", "Choose a role.");
            lock (state.Gate)
            {
                var share = Owned(ctx, type, id, out _, out var role);
                RequireManager(role);
                var grant = share.Grants.FirstOrDefault(g => g.Id == grantId) ?? throw FakeHttp.NotFound();
                if (Rank(newRole) > Rank(role) || Rank(grant.Role) > Rank(role))
                    throw FakeHttp.Error(403, "forbidden", "You can give a role up to your own.");
                grant.Role = newRole;
                return FakeHttp.Json(Grant(share, grant));
            }
        });

        app.MapDelete("/v1/{type}/{id}/grants/{grantId}", (HttpContext ctx, string type, string id, string grantId) =>
        {
            lock (state.Gate)
            {
                var share = Owned(ctx, type, id, out var me, out var role);
                var grant = share.Grants.FirstOrDefault(g => g.Id == grantId) ?? throw FakeHttp.NotFound();
                if (grant.User.Id != me.Id) // anyone may leave
                {
                    RequireManager(role);
                    if (Rank(grant.Role) > Rank(role)) throw FakeHttp.Error(403, "forbidden", "You can't remove someone above you.");
                }
                share.Grants.Remove(grant);
                return FakeHttp.NoContent();
            }
        });

        app.MapPost("/v1/{type}/{id}/links", async (HttpContext ctx, string type, string id) =>
        {
            var body = await FakeHttp.BodyAsync(ctx);
            var linkRole = body.Str("role") ?? "";
            if (!LinkRoles.Contains(linkRole)) throw FakeHttp.Validation("role", "Links give viewer, commenter or editor.");
            var password = body.Str("password");
            if (password is not null && (password.Length < 4 || password.Length > 128))
                throw FakeHttp.Validation("password", "Use 4–128 characters.");
            DateTimeOffset? expires = (body.Str("expires_at") ?? "never") switch
            {
                "never" => null,
                "1d" => DateTimeOffset.UtcNow.AddDays(1),
                "7d" => DateTimeOffset.UtcNow.AddDays(7),
                "30d" => DateTimeOffset.UtcNow.AddDays(30),
                var s when DateTimeOffset.TryParse(s, out var d) => d,
                _ => throw FakeHttp.Validation("expires_at", "never, 1d, 7d, 30d or a date."),
            };
            lock (state.Gate)
            {
                var share = Owned(ctx, type, id, out _, out var role);
                RequireManager(role);
                if (Rank(linkRole) > Rank(role)) throw FakeHttp.Error(403, "forbidden", "You can give a role up to your own.");
                var link = new FakeShareLink
                {
                    Id = FakeIds.New("lk_"), Token = "ils_" + Guid.NewGuid().ToString("N"), Role = linkRole, Password = password, ExpiresAt = expires,
                };
                share.Links.Add(link);
                if (share.Visibility == "private") share.Visibility = "link";
                return FakeHttp.Json(Link(link, true), 201);
            }
        });

        app.MapDelete("/v1/{type}/{id}/links/{linkId}", (HttpContext ctx, string type, string id, string linkId) =>
        {
            lock (state.Gate)
            {
                var share = Owned(ctx, type, id, out _, out var role);
                RequireManager(role);
                var link = share.Links.FirstOrDefault(l => l.Id == linkId) ?? throw FakeHttp.NotFound();
                link.RevokedAt ??= DateTimeOffset.UtcNow;
                return FakeHttp.NoContent();
            }
        });

        app.MapPost("/v1/{type}/{id}/invites", async (HttpContext ctx, string type, string id) =>
        {
            var body = await FakeHttp.BodyAsync(ctx);
            var email = body.Str("email") ?? "";
            var inviteRole = body.Str("role") ?? "";
            if (!email.Contains('@') || email.StartsWith('@')) throw FakeHttp.Validation("email", "Enter an email address.");
            if (!Roles.Contains(inviteRole)) throw FakeHttp.Validation("role", "Choose a role.");
            lock (state.Gate)
            {
                var share = Owned(ctx, type, id, out _, out var role);
                RequireManager(role);
                if (Rank(inviteRole) > Rank(role)) throw FakeHttp.Error(403, "forbidden", "You can give a role up to your own.");
                var invite = new FakeInvite
                {
                    Id = FakeIds.New("iv_"), Token = "ili_" + Guid.NewGuid().ToString("N"), Email = email, Role = inviteRole,
                    ExpiresAt = DateTimeOffset.UtcNow.AddDays(14),
                };
                share.Invites.Add(invite);
                return FakeHttp.Json(Invite(invite), 201);
            }
        });

        app.MapDelete("/v1/{type}/{id}/invites/{inviteId}", (HttpContext ctx, string type, string id, string inviteId) =>
        {
            lock (state.Gate)
            {
                var share = Owned(ctx, type, id, out _, out var role);
                RequireManager(role);
                var invite = share.Invites.FirstOrDefault(i => i.Id == inviteId) ?? throw FakeHttp.NotFound();
                invite.State = "revoked";
                return FakeHttp.NoContent();
            }
        });

        app.MapPut("/v1/{type}/{id}/watch", async (HttpContext ctx, string type, string id) =>
        {
            var body = ctx.Request.ContentLength > 0 ? await FakeHttp.BodyAsync(ctx) : default;
            var mode = body.Str("mode") ?? "digest";
            if (mode is not ("digest" or "immediate")) throw FakeHttp.Validation("mode", "digest or immediate.");
            lock (state.Gate)
            {
                var share = Owned(ctx, type, id, out var me, out var role);
                if (role == "none" && share.Visibility is not ("public" or "link")) throw FakeHttp.NotFound();
                share.Watchers[me.Id] = mode;
                return FakeHttp.Json(new { watching = true, mode });
            }
        });

        app.MapDelete("/v1/{type}/{id}/watch", (HttpContext ctx, string type, string id) =>
        {
            lock (state.Gate)
            {
                var share = Owned(ctx, type, id, out var me, out _);
                share.Watchers.Remove(me.Id);
                return FakeHttp.NoContent();
            }
        });

        // ── Opening links ──

        (FakeShare Share, FakeShareLink Link) FindLink(string token)
        {
            foreach (var share in store.Shares.Values)
                foreach (var link in share.Links)
                    if (link.Token == token && link.IsLive) return (share, link);
            throw FakeHttp.NotFound("This link doesn't work any more.");
        }

        app.MapGet("/v1/shared/{token}", (HttpContext ctx, string token) =>
        {
            var password = ctx.Request.Headers["X-Share-Password"].ToString();
            lock (state.Gate)
            {
                var (share, link) = FindLink(token);
                if (link.Password is not null)
                {
                    if (password.Length == 0) throw FakeHttp.Error(401, "password_required", "This link needs a password.");
                    if (password != link.Password) throw FakeHttp.Error(403, "password_invalid", "That password isn't right.");
                }
                link.LastUsedAt = DateTimeOffset.UtcNow;
                return FakeHttp.Json(new
                {
                    resource_type = share.SingularType,
                    resource_id = share.Id,
                    title = share.Title,
                    role = link.Role,
                    requires_sign_in = false,
                    route = share.Route,
                    share_token_header = "X-Share-Token",
                });
            }
        });

        app.MapPost("/v1/shared/{token}/claim", (HttpContext ctx, string token) =>
        {
            var me = ctx.User(host);
            var password = ctx.Request.Headers["X-Share-Password"].ToString();
            lock (state.Gate)
            {
                var (share, link) = FindLink(token);
                if (link.Password is not null && password != link.Password)
                    throw FakeHttp.Error(403, "password_invalid", "That password isn't right.");
                if (share.OwnerId == me.Id)
                    return FakeHttp.Json(new { resource_type = share.SingularType, resource_id = share.Id, role = "owner", grant_id = (string?)null, route = share.Route });
                var grant = share.Grants.FirstOrDefault(g => g.User.Id == me.Id);
                if (grant is null) share.Grants.Add(grant = new FakeGrant { Id = FakeIds.New("gr_"), User = me, Role = link.Role, GrantedBy = share.OwnerId ?? me.Id });
                else if (Rank(link.Role) > Rank(grant.Role)) grant.Role = link.Role; // never lowers
                return FakeHttp.Json(new { resource_type = share.SingularType, resource_id = share.Id, role = grant.Role, grant_id = grant.Id, route = share.Route });
            }
        });

        // ── Invites ──

        (FakeShare Share, FakeInvite Invite)? FindInvite(string token)
        {
            foreach (var share in store.Shares.Values)
                foreach (var invite in share.Invites)
                    if (invite.Token == token)
                    {
                        if (invite.State == "pending" && invite.ExpiresAt < DateTimeOffset.UtcNow) invite.State = "expired";
                        return (share, invite);
                    }
            return null;
        }

        app.MapGet("/v1/invites/{token}", (HttpContext ctx, string token) =>
        {
            var me = CoreEndpoints.TryUser(ctx, host);
            lock (state.Gate)
            {
                var (share, invite) = FindInvite(token) ?? throw FakeHttp.NotFound("That invitation doesn't exist.");
                var visible = invite.State is "pending" or "accepted";
                return FakeHttp.Json(new
                {
                    state = invite.State,
                    resource_type = share.SingularType,
                    role = invite.Role,
                    title = visible ? share.Title : null,
                    route = visible ? share.Route : null,
                    email_matches = me is not null && me.EmailVerified && string.Equals(me.Email, invite.Email, StringComparison.OrdinalIgnoreCase),
                    accepted_by_me = me is not null && invite.AcceptedBy == me.Id,
                });
            }
        });

        app.MapPost("/v1/invites/{token}/accept", (HttpContext ctx, string token) =>
        {
            var me = ctx.User(host);
            FakeShare share;
            FakeGrant? grant;
            lock (state.Gate)
            {
                var found = FindInvite(token);
                if (found is not { } f || f.Invite.State != "pending") throw FakeHttp.NotFound("This invitation can't be used.");
                share = f.Share;
                var invite = f.Invite;
                if (!me.EmailVerified) throw FakeHttp.Error(403, "email_unverified", "Verify your email first.", new { verify_url = "https://interlinedlist.com/settings/account" });
                if (!string.Equals(me.Email, invite.Email, StringComparison.OrdinalIgnoreCase))
                    throw FakeHttp.Error(403, "forbidden", "This invitation is for another email address.");
                invite.State = "accepted";
                invite.AcceptedBy = me.Id;
                grant = share.Grants.FirstOrDefault(g => g.User.Id == me.Id);
                if (grant is null) share.Grants.Add(grant = new FakeGrant { Id = FakeIds.New("gr_"), User = me, Role = invite.Role, GrantedBy = share.OwnerId ?? me.Id });
                else if (Rank(invite.Role) > Rank(grant.Role)) grant.Role = invite.Role;
            }
            return FakeHttp.Json(new { resource_type = share.SingularType, resource_id = share.Id, role = grant.Role, route = share.Route });
        });

        app.MapGet("/v1/shared-with-me", (HttpContext ctx) =>
        {
            var me = ctx.User(host);
            var type = ctx.Request.Query["type"].ToString();
            if (type.Length > 0 && !Types.Contains(type)) throw FakeHttp.Validation("type", "Unknown type.");
            lock (state.Gate)
            {
                var items = store.Shares.Values
                    .Where(s => type.Length == 0 || s.Type == type)
                    .SelectMany(s => s.Grants.Where(g => g.User.Id == me.Id).Select(g => (Share: s, Grant: g)))
                    .OrderByDescending(x => x.Grant.CreatedAt)
                    .Select(x =>
                    {
                        var owner = x.Share.OwnerId is { } oid ? state.UserById(oid) : null;
                        return new
                        {
                            grant_id = x.Grant.Id,
                            resource_type = x.Share.SingularType,
                            resource_id = x.Share.Id,
                            title = x.Share.Title,
                            role = x.Grant.Role,
                            owner_id = x.Share.OwnerId ?? "",
                            shared_by = owner is null ? null : new { handle = owner.Handle ?? "", display_name = (string?)owner.DisplayName },
                            route = x.Share.Route,
                            shared_at = x.Grant.CreatedAt.ToString("O"),
                            expires_at = (string?)null,
                        };
                    })
                    .ToList();
                return FakeHttp.DataList(items);
            }
        });
    }
}
