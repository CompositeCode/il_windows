# InterlinedList for Windows — Application Specification

| | |
|---|---|
| **Product** | InterlinedList native Windows client (`il_windows`) |
| **Status** | Draft 2 — updated for the native-app API contract (2026-12-05 hand-off) |
| **Date** | 2026-12-06 (Draft 1: 2026-11-30) |
| **Owner** | Adron Hall / CompositeCode |
| **Sources** | [Help Center](https://interlinedlist.com/help) (all 19 topics), [Developers](https://interlinedlist.com/developers), [OpenAPI 3.1 document](https://interlinedlist.com/v1/openapi.json) (API 1.0.0), and the new native-app API contract: the [native-app hand-off](https://github.com/CompositeCode/interlinedlist_v2/blob/docs/api-contract-for-native-apps/new-docs-for-apps.md), [AsyncAPI 3.0](https://interlinedlist.com/v1/asyncapi.json), [editor schema](https://interlinedlist.com/v1/doc-schema.json) and the developer guides (Conventions, Errors, Realtime, Collaborative documents, Links and embeds, Building a native app, Changelog) |
| **Contract status** | The new contract is in [interlinedlist_v2 PR #563](https://github.com/CompositeCode/interlinedlist_v2/pull/563), not yet deployed. On 2026-12-06 production still served the old `openapi.json` (no schemas) and `/v1/asyncapi.json`, `/v1/doc-schema.json` and the new guides returned 404. Until it deploys, generate from the branch or a locally run API (see [gaps.md](gaps.md) G31) |

---

## 1. Purpose and scope

Build a first-class native Windows desktop application for [InterlinedList](https://interlinedlist.com) that matches the web app's capabilities for the three core features — **Messages**, **Documents** and **Lists** — including every create, update, delete and editing capability the website offers. The app also includes a read-only **Blog** reader and the complete **Settings** area. It is distributed as a standard **MSI** installer and is removed through the normal Windows uninstall paths (Settings → Apps → Installed apps, Control Panel → Programs and Features, or `msiexec /x`).

### 1.1 In scope

| Area | Level of support |
|---|---|
| Messages (posts) | Full: compose, reply, quote, edit, delete, drafts, scheduling, cross-posting, media, timeline, threads, digs, pushes, bookmarks, reporting |
| Documents | Full: create, edit (live collaborative Markdown), folders, templates, comments, versions, sharing, trash, export, blog publishing |
| Lists | Full: create (build / template / AI / CSV), fields & schema, rows, five view kinds, folders, hierarchy, connections, sharing, history, comments, import/export, GitHub-backed lists |
| Create from… | Full: turn messages, lists, documents and selections into lists, documents or message drafts |
| Blog | Read-only: official blog and member blogs, tag pages; no authoring UI in the Blog tab (publishing a document stays inside Documents, because the website does it there) |
| Settings | Full parity with web: Profile, Account, Subscription, Preferences, Notifications, Privacy & Safety, Integrations, Developer, Data |
| Supporting surfaces | Sign-in/sign-up, notification inbox, search, minimal profile view, follow requests — needed so the core features work end-to-end |

### 1.2 Out of scope for v1

- Direct messages (DMs) — planned for a later milestone (§17); the API surface is listed in Appendix A so the architecture accounts for it.
- Admin / moderator tooling (`/v1/admin/*`).
- Background folder sync of documents to disk (the separate "Windows Sync" product). The app *uses* the sync endpoints only for its offline cache (§5.6).
- ARM32, Windows 10 versions older than 1809, Microsoft Store distribution (MSIX may follow later; MSI is the requirement).

### 1.3 Guiding principles

1. **The API is the source of truth.** The OpenAPI document states "Everything the web app does is available through the InterlinedList REST API." The client never re-implements server rules; it reads limits from `GET /v1/limits`, capabilities from `GET /v1/me/capabilities`, plan from `GET /v1/me/plan` and AI availability from `GET /v1/ai/status` instead of hard-coding them. Models are generated from the published contracts, and unknown fields and enum values are ignored (changes within `/v1` are additive).
2. **Native first.** Use Windows conventions: Fluent design, Mica backdrop, title-bar integration, keyboard accelerators, system toasts, Windows Credential Manager, light/dark/high-contrast themes, Narrator support.
3. **Never lose user input.** Drafts autosave, documents merge through Yjs, list rows resolve field-level conflicts, and offline edits queue.
4. **Clean install, clean uninstall.**

---

## 2. Platform and technology stack

| Concern | Choice | Notes |
|---|---|---|
| Language / runtime | C# 14 on **.NET 10 (LTS)** | Self-contained publish so users need no separate runtime |
| UI framework | **WinUI 3** via **Windows App SDK 1.8+** | Unpackaged, `WindowsAppSDKSelfContained=true`, required for MSI deployment |
| Pattern | MVVM with **CommunityToolkit.Mvvm** | Source-generated observable properties and relay commands |
| DI / hosting | `Microsoft.Extensions.Hosting`, `DependencyInjection`, `Logging`, `Options` | |
| HTTP | `HttpClient` via `IHttpClientFactory` + **Microsoft.Extensions.Http.Resilience** (Polly) | Retries only on idempotent calls or calls carrying an `Idempotency-Key` |
| API client | Generated from `/v1/openapi.json` with **Microsoft Kiota** (or NSwag), wrapped by hand-written service interfaces | The contract now types every client-facing response (214 shared `components.schemas`, stable `operationId`s, declared errors, headers, scopes, `x-step-up`, `x-rate-class`). No hand-written models |
| JSON | `System.Text.Json` source generation, `snake_case` naming policy | |
| Realtime | **AWS AppSync Events** WebSocket protocol over `System.Net.WebSockets.ClientWebSocket` (no AWS SDK), behind `IRealtimeClient` | Contract: `/v1/asyncapi.json` and the Realtime guide (§5.4) |
| Collaborative docs | **Yjs** inside the editor WebView2: y-prosemirror mapping, root `XmlFragment "default"`, v1 update encoding | Node/mark schema from `/v1/doc-schema.json`; the editor is built for one `schema_version` (§5.7) |
| Rich editors | **WebView2** hosting a bundled, offline Markdown editor (TipTap/ProseMirror + Yjs) | Assets ship in the MSI; no remote code loading |
| Markdown rendering (read-only) | Markdig → WebView2, or Markdig → native `RichTextBlock` for short content (messages) | Messages render natively for performance; documents/blog use WebView2 |
| Data grid | **CommunityToolkit WinUI DataGrid** (or a virtualised custom `ItemsRepeater` grid) | Must handle 50,000-row lists with server-side paging |
| Local cache | **SQLite** via `Microsoft.Data.Sqlite` (+ Dapper or EF Core) | Per-account database in `%LOCALAPPDATA%` |
| Secrets | **Windows Credential Manager** (`Windows.Security.Credentials.PasswordVault`) | Device tokens never touch disk in plain text |
| Notifications | `Microsoft.Windows.AppNotifications` (toast) | Raised from the realtime `user` channel while the app or its tray icon runs; WNS push isn't available yet ([#557](https://github.com/CompositeCode/interlinedlist_v2/issues/557)) |
| Logging | `Microsoft.Extensions.Logging` → rolling file (Serilog) in `%LOCALAPPDATA%\InterlinedList\logs` | No content or tokens in logs |
| Installer | **WiX Toolset v6** (`.wixproj`, MSBuild SDK) | §15 |
| CI | GitHub Actions, `windows-latest` | §16 |
| Tests | xUnit, FluentAssertions, NSubstitute, WireMock.Net (API fakes), WinAppDriver/Appium or FlaUI for UI smoke tests | §16 |

**Minimum OS:** Windows 10 version 1809 (build 17763) x64; Windows 11 x64 and ARM64 fully supported. WebView2 Evergreen runtime is required (present on all supported Windows 11 builds; the MSI bootstraps it on Windows 10 when missing — §15.1).

---

## 3. Solution layout

```
il_windows/
├─ SPECIFICATION.md
├─ README.md
├─ InterlinedList.Windows.sln
├─ src/
│  ├─ InterlinedList.App/             WinUI 3 app: windows, pages, views, view models, resources
│  ├─ InterlinedList.Core/            Domain models, service interfaces, validation, limits/capabilities
│  ├─ InterlinedList.Api/             Generated + hand-written API client, auth handler, error mapping
│  ├─ InterlinedList.Realtime/        Ticketing, WebSocket client, channel routing
│  ├─ InterlinedList.Data/            SQLite cache, outbox (offline queue), migrations
│  ├─ InterlinedList.Editor/          WebView2 editor bundle (TypeScript, TipTap, Yjs) + C# bridge
│  └─ InterlinedList.Installer/       WiX v6 project, bundle (Burn) for WebView2 bootstrap
├─ tests/
│  ├─ InterlinedList.Core.Tests/
│  ├─ InterlinedList.Api.Tests/
│  ├─ InterlinedList.Data.Tests/
│  └─ InterlinedList.UiTests/
├─ tools/                             OpenAPI client generation scripts
└─ .github/workflows/                 build.yml, release.yml
```

Dependencies point inward: `App → Core ← Api/Realtime/Data`. `Core` has no Windows or HTTP dependencies, so it is fully unit-testable.

---

## 4. Application shell and navigation

### 4.1 Main window

- WinUI `NavigationView` in Left mode (collapses to LeftCompact below 1000 px, LeftMinimal below 640 px).
- Custom title bar (`ExtendsContentIntoTitleBar`) with Mica backdrop; global **search box** in the title bar (`Ctrl+K` or `/` focuses it, mirroring the web).
- Account switcher button in the title bar (avatar) — up to **5 signed-in accounts** (matches "Accounts on this device").
- Plan badge (Free/Standard) and account-standing banner area (restricted/suspended/banned) under the title bar.
- Window size, position and pane state persisted per user.

### 4.2 Navigation items

| Item | Page | Badge |
|---|---|---|
| Home | Timeline (Following / Everything / Mine / Followers) | New-messages count |
| Compose | Opens composer (also `Ctrl+N`) | — |
| Drafts | Drafts list | Count |
| Scheduled | Scheduled messages | Count / limit on Free |
| Bookmarks | Bookmarked messages | — |
| Documents | Document workspace | — |
| Lists | Lists workspace | — |
| Blog | Read-only blog reader | — |
| Notifications | Inbox | Unread count |
| Search | Results page (Messages / People / Tags / Lists / Documents) | — |
| *(footer)* Profile | My profile view | Follow-request count |
| *(footer)* Settings | Settings shell (§10) | — |
| *(footer)* Help | Opens `https://interlinedlist.com/help` in the browser | — |

### 4.3 Multi-window

Documents and lists can be opened in their own top-level window ("Open in new window", `Ctrl+Shift+Enter`), so a user can write a document beside a list.

### 4.4 Links and deep links

Routing follows the Links and embeds guide. Messages and notifications carry a `route` (their web path); the app maps `route` to a native page instead of building paths itself.

**Web URLs** (`https://interlinedlist.com/…`), recognised when pasted into search, opened from a notification `route`, or found in content:

| Pattern | Opens |
|---|---|
| `/@{handle}` (and `/u/{handle}`) | Profile |
| `/@{handle}/m/{id}` | Message thread |
| `/@{handle}/lists/{slug}`, `/lists/{id}`, `/lists/{id}?row={rowId}` | List (and row) |
| `/@{handle}/docs/{slug}`, `/docs/{id}` | Document |
| `/@{handle}/blog`, `/@{handle}/blog/{slug}`, `/blog`, `/blog/{slug}` | Blog index / post |
| `/tags/{tag}` | Hashtag page |
| `/s/{token}` | Share link (§11) |
| `/invites/{token}` | Email invite (§11) |
| `/verify-email?token=`, `/reset-password?token=` | Email verification / password reset (§5.2) |
| `/settings/{section}` | The matching Settings section |

Unpackaged desktop apps can't claim `https` links from the browser, so these are handled when they reach the app, not intercepted system-wide.

**`interlinedlist:` scheme.** The installer registers it (§15). The server only ever returns a browser to a `return_to` the app supplied, and today that's one flow: account linking returns to `interlinedlist://oauth/{provider}?code=&state=` (§10.7). Toast activation uses COM activation arguments, not URIs.

Single-instance behaviour: `AppInstance.FindOrRegisterForKey` redirects activation to the running instance.

---

## 5. Architecture and cross-cutting services

### 5.1 API conventions (Conventions and Errors guides)

- **Base URL:** `https://interlinedlist.com`; every path already includes `/v1` (don't add it twice). Configurable for a local or staging API in `appsettings.json`, never user-editable in release builds.
- **Auth:** `Authorization: Bearer <token>`. The app uses **device tokens** (`ilt_…`, refresh `ilr_…`), which are unscoped. Personal access tokens (`ilp_…`) are only created and shown in Settings → Developer, never used by the app.
- **Responses:** a single resource is the object itself (versioned ones send `ETag`); collections are `{data, page: {next_cursor, has_more, total?}}`. A few capped collections are `{data}` only (row comments, fields `{schema_version, data}`, views `{data, prefs}`, folders, connections, templates, contributors, shared-with-me, muted words, suggestions). Async work answers `202` with an ID; `POST /v1/documents/sync` answers `207`. Timestamps are ISO 8601 UTC. Message `content` is Markdown; `?render=html` adds sanitised `content_html`.
- **Paging:** `limit` (default 25, max 100) + opaque `cursor` until `has_more` is false (`400 invalid_cursor` otherwise). Exceptions: list rows also take `offset` (0–10,000) and `include=total`; document sync uses `next_since`; search pages only for `type=messages`. Pagers are `IAsyncEnumerable<T>` behind `IncrementalLoadingCollection`.
- **Errors:** `{error: {code, message, details}}`; `message` is English and safe to show; validation errors carry `details.fields`. `ErrorPresenter` maps the documented codes (for example `version_conflict`, `precondition_required`, `reauthentication_required`, `mfa_not_enabled`, `platform_session_required`, `plan_required`, `subscription_required`, `rate_limited`, `media_not_ready`, `idempotency_key_reused`, `idempotency_in_progress`, `invalid_cursor`, `scope_missing`, `handle_taken`) to localised InfoBars or dialogs and falls back to `message`.
- **Idempotency:** `Idempotency-Key` (a GUID per user action, reused on retry) on every `POST` that may be retried; **required** on `POST /v1/messages`, `POST /v1/lists/{id}/rows:batch`, `POST /v1/exports` and DM send. Keys last 24 h; a replay returns `Idempotent-Replayed: true`; `409 idempotency_in_progress` waits and retries.
- **Concurrency:** versioned resources (messages, rows, list schemas, documents) send `ETag: W/"{version}"`; the app sends it back in `If-Match`. Stale → `409 version_conflict` (rows add `details.conflicts` and `details.current`). `If-Match` is optional except on `PUT /v1/documents/{id}/content` (`428 precondition_required` without it).
- **Rate limits:** per token, one-minute windows by class (`read` 300, `write` 60, `media` 10, `search` 30, `report` 10, `auth` 10, `doc` 1200). Every response has `RateLimit-Limit/Remaining/Reset`; `429 rate_limited` has `Retry-After`, which the app honours and shows ("You can post again in 4 minutes"). Fair-use posting limits and cooldowns also return `429`.
- **Step-up:** `403 reauthentication_required` on creating API tokens or webhooks, adding another two-factor method, and account deletion. The app asks for a **two-factor or recovery code** (not a password), calls `POST /v1/auth/reauthenticate {code | recovery_code}` (opens a 10-minute window) and replays once. An account without two-factor gets `409 mfa_not_enabled`, so those actions explain that two-factor must be turned on first; `429 too_many_attempts` after 5 failures in 15 minutes.
- **IDs:** prefixed ULIDs (`u_`, `m_`, `l_`, `r_`, `d_`, `f_`, `cv_`, `dm_`, `md_`, `sa_`, `lt_`, `sj_`, `tk_`, `wh_`, `rp_`, `ex_`; SubstratalApps `usr_`, `org_`). Opaque strings.
- **Tracing and client identity:** log each response's `X-Request-Id` (and include it in diagnostics); send `User-Agent: InterlinedList-Windows/{version}`.

### 5.2 Authentication and sessions (Building a native app guide)

| Flow | Endpoint(s) | Client behaviour |
|---|---|---|
| Sign in | `POST /v1/auth/login {email, password, client_kind: "desktop", device_label: "<PC name> (Windows)"}` | One of: signed in `{access: "active", token, refresh_token, token_type, expires_at, needs_handle, me}`; two-factor `{mfa_required, mfa_ticket, methods, expires_in}`; no access `{access: "none", reason, help_url}` (show `help_url`). `desktop` until `windows` exists ([#556](https://github.com/CompositeCode/interlinedlist_v2/issues/556)); `device_label` is accepted but not stored yet |
| Two-factor | `POST /v1/auth/mfa/verify {mfa_ticket, code \| recovery_code}` | Returns the signed-in result |
| Sign up | `POST /v1/auth/signup` | Email, password (12–128), display name; signs in the same way, then email verification |
| Handle | `GET /v1/handles/{handle}/availability`, `PUT /v1/me/handle` | Required before posting when `needs_handle` is true |
| Email verification | `POST /v1/auth/email/verify {token}`, `…/verify/resend` | Token from a pasted `/verify-email?token=` link; banner until verified |
| Forgot / reset password | `POST /v1/auth/password/forgot`, `POST /v1/auth/password/reset {token, password}` | Token from a pasted `/reset-password?token=` link, or finish on the web |
| Refresh | `POST /v1/auth/refresh {refresh_token}` | Access token lasts 30 days; refresh token is single-use and returns a new pair (store it before use); sessions last up to 90 days from sign-in |
| Sign out | `POST /v1/auth/logout` (`{all_sessions: true}` = every native device, not the website) | Clears the account's tokens and cache |
| Access status | `GET /v1/auth/access`, `GET /v1/me` | Standing, verification, plan |
| Org invitation | `POST /v1/auth/invitations/accept` | Standard through an organisation |

- The refresh token is stored in Credential Manager under `InterlinedList:{accountId}`; the access token is held in memory and also persisted there.
- **One refresh at a time per device.** A `DelegatingHandler` serialises refresh across all threads and windows. If a refresh loses a race (`401 unauthenticated`), it re-reads Credential Manager for a newer pair before asking the person to sign in.
- **When access changes:** `401 unauthenticated` → refresh once, then sign in; `401 subscription_required` → sign out (access ended); `403 plan_required` → upgrade prompt, never sign out; `401 platform_session_required` on account endpoints (password, two-factor, email, sessions, subscription, deletion, devices) → ask the person to sign in again while the rest of the app keeps working; realtime `session.revoked` → §5.4.
- Signing in with GitHub/Mastodon/Bluesky/LinkedIn/X isn't offered (the service doesn't support it).
- **Several accounts:** up to 5, each with its own token pair and SQLite cache. Only the active account holds a realtime socket; switching accounts closes it, opens one for the new account and catches up over REST.

### 5.3 Limits and capabilities

On sign-in, on every realtime reconnect or return to the foreground, and on the `capabilities.changed` / `access.lapsed` events, the app loads:

- `GET /v1/limits` — fair-use limits and accepted media formats. The help pages say this endpoint is "the only source for help, pricing and composer", so all counters and validators read from it.
- `GET /v1/me/capabilities` — `can` (every action key, true when allowed) and `denials` (the reason for each denied action: `plan_required`, `email_unverified`, `standing_restricted`, `limit_reached`, …), typed per action key in the `Capabilities` schema.
- `GET /v1/me/plan` (`PlanStatus`) — Free/Standard, Free limits, usage and `upgrade_url`.
- `GET /v1/ai/status` — whether AI is available and which features are live.

Reference values today (for tests and defaults only; **never hard-coded in UI logic**):

| Limit | Value |
|---|---|
| Message length | 666 default, user-adjustable 100–5,000 |
| Images / video per message | 8 images (20 MB each, alt text ≤ 1,500) / 1 video (≤ 100 MB, ≤ 3 min) |
| Extra tags per message | 10 |
| Content warning | 200 chars |
| Posting rate | 30/hour, 300/day |
| Scheduled messages pending | 500 (Free: 2) |
| Lists owned | Unlimited (Free: 1) |
| Documents owned | Unlimited (Free: 5; templates excluded, blog posts included) |
| Rows per list / fields per schema | 50,000 / 200 |
| Document size | 2 MB Markdown |
| AI actions | 50/day + monthly budget (Standard only) |
| API tokens / webhooks | 20 / 5 |
| Media storage | 10 GB soft cap |

**Gating UX:** when `can[action]` is false, the action stays visible but disabled with a tooltip built from `denials[action]` ("Verify your email to post", "Free plan: 1 of 1 lists used — Upgrade"). Standard-only AI actions show a **Standard** badge. When at a limit, the app says so *before* the user starts, matching the web.

**Account standing:** Restricted → read-only (all create/edit commands disabled); Suspended → full-screen notice; Banned → sign-out with notice.

### 5.4 Realtime (AsyncAPI document and Realtime guide)

**Connection.** One socket per app (shared by every window), for the active account:

1. `POST /v1/realtime/ticket {channels}` → `{ticket, connect_ticket, endpoint, http_endpoint, channels, publish, expires_at, expires_in}`. `user/{usr}`, `feed/{usr}` and `msg/*` are always included; the app requests up to 50 `list/{id}`, `doc/{id}` (and later `dm/{id}`) channels — the union of what's open in all windows — and compares the returned `channels` with what it asked for.
2. Open `endpoint` (never hard-coded; `rt.interlinedlist.com` isn't configured) with subprotocols `aws-appsync-event-ws` and `header-<base64url {"host": <http_endpoint host>, "Authorization": connect_ticket}>`.
3. `{"type":"connection_init"}` → `connection_ack` (`connectionTimeoutMs`); expect `ka` keep-alives and reconnect if none arrives in time.
4. Subscribe `{type: "subscribe", id, channel, authorization: {host, Authorization: ticket}}`, using the **wire name** (`_` → `-`, leading `/`, e.g. `/list/l-01J…`). Use `{ns}/{id}/*` to get sub-channels. Don't retry `subscribe_error` in a loop.
5. Events arrive as `{type: "data", id, event: "<JSON string>"}`; parse `event` into `{type, id?, data?}`. Unknown event types are ignored.

**Ticket refresh.** Tickets last 60 s. Refresh 20 s before expiry, scheduled from `expires_in` on a monotonic clock (`Stopwatch`), without reconnecting; retry after ~10 s on network/5xx; `401` or `403 standing_suspended` ends realtime (treated like `session.revoked`). No ticket requests while no socket is open.

**Reconnect.** After an acknowledged socket drops: backoff from 0.5 s doubling to 30 s with jitter. On Windows **sleep/resume** (`PowerManager`/`SystemEvents.PowerModeChanged`) and **network changes** (`NetworkInformation.NetworkStatusChanged`, VPN on/off), close the socket immediately, get a new ticket and reconnect rather than waiting for the keep-alive timeout.

**Catch-up after every connect, reconnect and return to the foreground** (events are hints and never replayed):

| Surface | Catch-up |
|---|---|
| Timeline | `GET /v1/timeline/updates?since=<newest id>`, then load |
| Lists | Re-fetch rows on screen (and schema/views if shown) |
| Documents | `GET /v1/documents/{id}/state` and apply it |
| Notifications | Re-fetch unread counts |

**Events consumed** (payloads from the AsyncAPI document): on `user` — `notification.created`, `notification.unread_count`, `dm.unread_count`, `session.revoked`, `access.lapsed`, `capabilities.changed`, `devices.changed`, `media.ready`, `media.failed`, `syndication.updated`, `export.ready`, `import.done`, `link_preview.ready`, `ai.delta`, `ai.done`, `ai.error`, `ai.applied`; on `feed` — `timeline.new`; on `msg/{id}` — `reply.created`, `counts.updated`, `message.external_counts`, `message.link_card`; on `list/{id}` — `row.created`, `row.updated`, `row.deleted`, `row.moved` (bulk: `{row_ids, count}`), `schema.changed`, `view.changed`, `list.synced`, `list.sync_failed`; on `doc/{id}` — `doc.update`, `doc.version_created`; sub-channels — `presence`, `awareness`.

**Client publish** (only to the ticket's `publish` list; lossy; never while disconnected; own echoes ignored): `list/{id}/presence` (heartbeat every 20 s and on focus change, ≤ 1 per 2 s, `left: true` on leave) and `doc/{id}/awareness` (§5.7). The cap is **120 publishes a minute per user across all devices**, so the app throttles awareness to ≤ 1 a second (the web editor can exhaust the cap on its own; publishes refused with `publish_error` are dropped silently).

**`session.revoked {reason, scope}`:** `scope: "all"` → close the socket, don't reconnect, leave the signed-in UI (lapse → plan page, suspension/ban → standing notice, otherwise sign-in). `scope: "devices"` → this device token was signed out; sign out.

**Tray mode.** When the window is closed and "Keep running in the notification area" is on, the app keeps only `user/{usr}` (and `feed/{usr}` if the tray shows it), keeps refreshing tickets every 40 s, and raises toasts from `notification.created`.

**Fallback.** Timer polling is used only when realtime is unavailable and the app is in the foreground (unread counts every 60 s, timeline updates every 60 s). Live co-editing and AI streaming need the socket; without it, documents open in Markdown mode (§7.3) and AI actions are disabled until it returns (there is no REST read of AI results yet, [#537](https://github.com/CompositeCode/interlinedlist_v2/issues/537)).

### 5.5 Media uploads

1. `POST /v1/media/uploads {kind, content_type, bytes, purpose}` → `{media_id, upload: {url, fields}, expires_at}` (15 minutes).
2. Multipart `POST` to `upload.url`: every `upload.fields` entry first, the file last; progress and cancellation in the UI.
3. **No completion call.** Status goes `pending` → `processing` → `ready`, or `failed` / `quarantined`. Images and videos get `media.ready` / `media.failed` on the `user` channel; plain files (and import uploads) don't, so the app polls `GET /v1/media/{id}` for those. Videos stay `processing` until transcoding finishes.
4. Attach `media_id` once ready (otherwise `409 media_not_ready`). `PATCH /v1/media/{id}` sets alt text; `POST /v1/media/{id}/alt-text:suggest` suggests it (Standard). Don't use `POST /v1/ai/preview` with `feature: alt_text`; it always fails today.

Purposes: `message`, `dm`, `document`, `list_cell`, `header`, `blog_hero`, `import`. Pre-validation of type and size uses `/v1/limits`. Display uses `url`, `preview_url` or a `variants` entry; private URLs are signed for 1 hour, so the app re-reads the media object instead of caching URLs. `POST /v1/media/cookies` returns the CloudFront cookie values in its body; the app sets them on the WebView2 cookie manager and the image `HttpClient`.

### 5.6 Local cache and offline behaviour

- Per-account SQLite database at `%LOCALAPPDATA%\InterlinedList\accounts\{accountId}\cache.db`.
- Cached: profile, settings, recent timeline pages, drafts, scheduled, bookmarks, list metadata + recently opened list rows, document tree + recently opened document Markdown (via `GET /v1/documents/sync?since=`), notifications.
- **Outbox:** writes made offline (draft edits, row edits, comments) are queued with their idempotency keys and `If-Match` values and replayed in order on reconnect. Document edits made offline are **Yjs updates** kept by the editor and persisted locally; on reconnect the app fetches `/state`, applies it, and sends the held updates (re-sending Yjs updates is safe). The outbox never replays offline document edits through `PUT /v1/documents/{id}/content`: live Yjs edits don't change a document's `version`, so a Markdown write can silently replace text others typed.
- Offline indicator in the title bar; actions that cannot queue (publishing, sharing, deleting) are disabled offline.

### 5.7 Editor bridge (WebView2)

The `InterlinedList.Editor` bundle is a small TypeScript app (Vite) embedded as content. It uses Tiptap with the **same extensions as the web editor**, so its schema matches `/v1/doc-schema.json` — nodes `doc, paragraph, heading, blockquote, bulletList, orderedList, listItem, taskList, taskItem, codeBlock, horizontalRule, hardBreak, image, table, tableRow, tableHeader, tableCell, text`; marks `bold, italic, strike, underline, code, link` — bound through the Collaboration extension (y-prosemirror) to `ydoc.getXmlFragment("default")`, with Yjs **v1** updates only.

- **Schema check:** the bundle is built for one `schema_version`. Before co-editing, the app compares it with `/v1/doc-schema.json` (and the document's `schema_version`). On a mismatch it doesn't open a live session: viewers get read-only, editors get Markdown mode (§7.3) until the app is updated. A CI job fails the build when the published `schema_version` changes (§16.1).
- C# → JS: `load {docId, state, watermark, role, theme, locale}`, `applyRemoteUpdate {update}`, `applyAwareness {update}`, `setTheme`, `insertImage {src, alt}`, `exec {command}`, `getSelection`.
- JS → C#: `localUpdate {update}` (batched ~100 ms, merged with `mergeUpdates`, split to stay ≤ 256 KB), `status {saving|saved|notSaved}`, `selectionChanged {text, hasSelection}`, `requestImageUpload`, `awareness {update, client}`, `commentQuote {quote}`.
- **Awareness:** local state `{user: {name, color}, cursor: {anchor, head}}` (Yjs relative positions), encoded with `encodeAwarenessUpdate` for our own client ID only, published to `doc/{id}/awareness` at most once a second while it changes; publish once when an unseen client appears; remove state and publish on close.
- **Gap check:** on `doc.update {update, watermark, prev_watermark, actor}`, if `prev_watermark` is ahead of the local watermark, re-fetch `/state`; otherwise apply and advance to the larger watermark.

The WebView2 is sandboxed: navigation outside the virtual host `app.interlinedlist.local` is cancelled and opened in the system browser; no remote scripts.

---

## 6. Messages

### 6.1 Timeline (Home)

- Tabs: **Following**, **Everything**, **Mine**, **Followers** (`GET /v1/timeline?tab=`), keyset-paged; page size from Preferences "Messages per page".
- Default tab and "Remember the last tab I open" from Preferences.
- Replies hidden unless "Show replies in timeline" is on.
- "N new messages" pill from realtime / `GET /v1/timeline/updates`; clicking it inserts them without losing scroll position.
- Message card: avatar, display name, `@handle`, relative time (absolute on hover in user's time zone), content warning (collapsed until "Show"), rendered Markdown (emphasis, inline code, links, lists, code blocks; auto-linked URLs, `@mentions`, `#hashtags`), media grid / video player (autoplay per preference, respects Reduced motion), link preview cards (if "Show link previews" on), edited badge, visibility icon, cross-post status badges, counts.
- Actions: Reply, **I Dig!** (toggle), Push / Unpush, Push & Comment (quote), Bookmark, Copy link, Copy embed code (public only), More actions (…).
- Hashtag pages (`GET /v1/tags/{tag}/messages`) with **Follow tag** (`PUT/DELETE /v1/me/tag-follows/{tag}`); followed tags list.
- Trending tags and Explore (`GET /v1/tags/trending`, `GET /v1/explore`) available from Search.

### 6.2 Composer

Available as an inline panel at the top of Home and as a standalone dialog/window (`Ctrl+N`). Fields and behaviour:

| Element | Behaviour |
|---|---|
| Text box | Lightweight Markdown, monospace-free; `@` opens people autocomplete (`GET /v1/search?type=people`), `#` opens tag autocomplete (`GET /v1/tags/autocomplete`) |
| Character counter | Shows length vs. the user's max (default 666, 100–5,000) **and** the tightest limit among selected cross-post targets, with a warning that longer messages are split into a thread there. The web's "auto-threads as N parts" count waits for a server preview endpoint ([#542](https://github.com/CompositeCode/interlinedlist_v2/issues/542)); the app doesn't guess the split |
| Media button | Up to 8 images **or** 1 video; drag-and-drop and paste supported; per-item alt text editor; AI alt-text suggestion (Standard) |
| Visibility menu | Public / Followers / Only me (`public`/`followers`/`private`); default from Preferences. `org` visibility isn't offered until organisations launch |
| Options → Extra tags | Comma-separated, ≤ 10 per message, for tags with spaces |
| Options → Schedule | Date-time picker in the user's time zone; button label changes to **Schedule**; respects 500 (Free: 2) pending |
| Options → Content warning | ≤ 200 chars |
| Options → Cross-post to | Connected accounts (Mastodon, Bluesky, LinkedIn incl. company pages, X) preselected from defaults; LinkedIn "link as first comment" option |
| Post / Schedule | `POST /v1/messages` with `Idempotency-Key` → `201` with one `pending` `syndication[]` entry per target; status updates arrive as `syndication.updated` (an `error_code` of `in_progress` is treated as pending) |

- **Autosave drafts** every 2 s of idle typing (`POST /v1/me/drafts`, then `PATCH /v1/me/drafts/{id}`); posting passes `draft_id` so the draft is consumed.
- Verified email required to post, reply, push or quote — composer disabled with an explanation otherwise.
- Reply composer: `kind: "reply"`, `parent_id`. Quote: `kind: "quote"`, `subject_id`. Replies cannot be scheduled (option hidden).
- Rate-limit (429) errors show the time until posting is allowed again, from `Retry-After`.
- Link preview cards: `GET /v1/link-previews` answers `200`, or `202` followed by `link_preview.ready`.

### 6.3 Threads

- `GET /v1/messages/{id}/thread` → ancestors, message, nested replies (depth ≤ 6). Beyond 6 levels, a **Continue thread →** link opens the sub-thread.
- `GET /v1/messages/{id}/replies` for paging long reply lists.
- Deleted messages render as a "deleted" placeholder with replies intact.

### 6.4 Editing and deleting

- **Edit** (own messages): content, content warning, visibility (narrowing only — wider options disabled), tags; `PATCH /v1/messages/{id}` with `If-Match`. If cross-posted, a checkbox "Also edit copies on networks that support editing" (`syndicate_edit`), with a note that Bluesky and X don't support edits.
- **Edit history:** edited badge opens a flyout from `GET /v1/messages/{id}/edits`.
- **Delete:** confirmation dialog; explains purge after 30 days and that replies stay under a placeholder. For cross-posted messages, the dialog explains that copies on other networks are always deleted too (confirmed by the API team; the help page has been corrected).
- Failed remote deletes: `GET /v1/me/syndication/failed-deletes` with **Retry**.

### 6.5 Drafts and scheduled

- **Drafts page:** list (`GET /v1/me/drafts`) with edit (opens composer), **Publish** (`POST /v1/me/drafts/{id}/publish`, optionally scheduled), delete.
- **Scheduled page:** list with date filters (`GET /v1/me/scheduled?from=&to=`), calendar/agenda toggle; change time and cross-post targets (`PATCH /v1/messages/{id}`), **Publish now** (`POST /v1/messages/{id}/publish-now`), **Cancel** → back to drafts (`POST /v1/messages/{id}/unschedule`). Shows Free-plan usage "1 of 2 scheduled".

### 6.6 Digs, pushes, bookmarks

- Dig: `PUT/DELETE /v1/messages/{id}/dig` (optimistic toggle). "Who dug" list for the author (`GET /v1/messages/{id}/diggers`).
- Push: `POST/DELETE /v1/messages/{id}/push` (public messages only; boosts remote copies where they exist).
- Push & Comment: opens composer in quote mode.
- Bookmark: `PUT/DELETE /v1/me/bookmarks/{messageId}`; Bookmarks page (`GET /v1/me/bookmarks`). Bookmark folders aren't a user feature and aren't offered.
- Copy link: the message's `route` on `https://interlinedlist.com`. **Copy embed code** (public only) produces the Links guide snippet: a `blockquote.interlinedlist-embed` with `data-id`, `cite`, the first 280 characters (HTML-escaped), author and dated link, plus `<script async src="https://interlinedlist.com/embed/widgets.js">`. oEmbed (`GET /oembed?url=`) is available if needed.

### 6.7 Cross-posting status

- Per-network badge on own messages (`GET /v1/messages/{id}/syndication`) with **Retry** (`POST /v1/messages/{id}/syndication/{jobId}/retry`).
- "Recent cross-post failures" view (`GET /v1/me/syndication/failures?days=`).
- Refresh external engagement counts (`POST /v1/messages/{id}/external-counts/refresh`, ≤ every 10 min) and link previews (`POST /v1/messages/{id}/link-previews/refresh`, ≤ every 5 min).
- Engagement summary (`GET /v1/me/engagement?window=day|week|month`) on the profile page.

### 6.8 Reporting

On others' messages: More actions → **Report** → reason (Spam, Harassment, Misinformation, Inappropriate, Illegal, Other) + optional details → `POST /v1/messages/{id}/report`. Re-reporting updates the existing report (dialog says so).

### 6.9 More actions menu (…)

| Own message | Others' message |
|---|---|
| Edit, Delete, Copy link, Copy embed code, Create list from message (§9), Pin to profile, View cross-post status | Report, Mute @handle, Block @handle, Copy link, Copy embed code, Create list from message |

---

## 7. Documents

### 7.1 Documents workspace

- Three-pane layout: **folder tree** (left), **document list** (middle, collapsible), **editor** (right).
- Tabs/filters: **My documents**, **Shared with me**, **Trash** (`GET /v1/documents?scope=mine|shared|trash`), plus Watching and All.
- Tree from `GET /v1/documents/tree`. Drag-and-drop to move documents/folders.
- **Search documents** by title and content (`GET /v1/documents?q=`, or `GET /v1/search?type=documents`).
- Badges: visibility (Private / Link / Public), **Blog** badge for published documents, shared indicator.
- Free-plan usage indicator "3 of 5 documents".

### 7.2 Creating documents

**New document** dialog: Title, Folder, Visibility (Private / Anyone with the link / Public), **Start from** (Blank or any template). `POST /v1/documents` or `POST /v1/documents/from-template`. Opens the new document immediately.

### 7.3 Editor

- WYSIWYG Markdown (shows formatting as you write) in WebView2 (§5.7).
- Toolbar: headings (H1–H6), bold, italic, strikethrough, inline code, link, quote, bulleted list, numbered list, task list, code block, horizontal rule, table (insert/add/remove rows and columns), undo, redo. All toolbar actions have keyboard shortcuts (`Ctrl+B`, `Ctrl+I`, `Ctrl+Shift+X`, `Ctrl+E`, `Ctrl+K`, `Ctrl+Alt+1…6`, `Ctrl+Z`, `Ctrl+Y`).
- Images: paste, drag in, or **Insert image** (file picker) → media upload with `purpose: document`.
- **No Save button.** Status next to the title: *Saving… / Saved / Not saved*.
- 2 MB Markdown limit enforced with a warning at 90 %.
- **Collaboration:** load `GET /v1/documents/{id}/state` (one binary Yjs v1 update; `ETag`/`X-Doc-Watermark` is the watermark); send local changes with `POST /v1/documents/{id}/updates` (≤ 256 KB, `application/octet-stream`) → `{watermark, prev_watermark}`; apply `doc.update` from `doc/{id}`; show others' cursors and selections with `name`/`color` from awareness (§5.7). `doc.version_created` refreshes the Versions pane.
- Read-only mode for viewers; comment-only mode for commenters.
- **Markdown mode** (schema mismatch, or realtime unavailable): edit Markdown and save with `PUT /v1/documents/{id}/content {markdown}` and `If-Match` set to the document **`version`** ETag from `GET /v1/documents/{id}` (not the `/state` watermark); `409 version_conflict` → reload and merge. Because live edits don't change `version`, the app re-reads the Markdown right before writing and warns when someone else has the document open. Markdown mode drops what doesn't round-trip (image sizes, link targets, ordered-list type, merged table cells, cell blocks — see the `markdown` section of `doc-schema.json`), and the UI says so before switching.

### 7.4 Comments

- Comments pane (toggle `Ctrl+Alt+M`): `GET /v1/documents/{id}/comments?include_resolved=`.
- Select text → **Comment** sends `anchor: {quote}` (the selected text, ≤ 500 characters) on a top-level comment; replies have no anchor. The anchor is a snapshot, not a position: the pane shows the quote and highlights it by searching the document, treating "not found" as normal. Reply, edit own, delete (author or manager), **Resolve** / **Reopen** (`POST …/comments/{cid}/resolve`), **Show resolved** toggle. `@mentions` with autocomplete.

### 7.5 Versions

- Versions pane: `GET /v1/documents/{id}/versions` (automatic snapshots + named versions).
- **Version name** + **Save** → `POST /v1/documents/{id}/versions`.
- **View** opens a read-only rendering with a diff toggle against current (`GET …/versions/{vid}`).
- **Restore this version** → `POST …/versions/{vid}/restore` (server keeps the current content as a "Before restore" version; the UI says so).

### 7.6 Folders

- **New folder** (names ≤ 80 chars, nested): `POST /v1/doc-folders`.
- Folder context menu: Add subfolder, Rename, Move, Share, Export (zip of Markdown — `POST /v1/doc-folders/{id}/export` → `202 {export_id}`, followed with `GET /v1/exports/{id}` or `export.ready`), Delete (documents move to parent — confirmation explains).
- Document context menu: Open, Open in new window, **Move…**, Rename, Share, Visibility, Export, Create from…, Publish/Blog post, Delete.

### 7.7 Trash

Deleted documents (`DELETE /v1/documents/{id}`, owner only) appear in **Trash** with **Restore** (`POST /v1/documents/{id}/restore`). Restoring counts against Free limits; the app checks first.

### 7.8 Templates

- Templates = documents in the `_templates` folder (`GET /v1/documents/templates`).
- **Add the default templates** (`POST /v1/documents/templates/seed-defaults`) — Recipe, Meeting Notes, Release Notes, Decision Record, Retrospective, etc.
- Templates appear under **Start from** in New document.

### 7.9 Visibility and sharing

- Visibility: Private, Anyone with the link, Public (public docs live at `/@handle/docs/…` and on the profile). `PATCH /v1/documents/{id}` (manager+), also slug.
- **Share dialog** (shared component with Lists and folders, §11): invite by handle or email with role Viewer / Commenter / Editor / Manager; manage existing grants; create share links (role viewer/commenter/editor, expiry never/1d/7d/30d, optional password ≥ 4 chars; token shown once with Copy); revoke links and invites; **Watch** toggle.

### 7.10 Export

**Export** → Markdown or HTML (save dialog), or **Print / PDF** (`GET /v1/documents/{id}/export?format=pdf` → `202 {export_id}`, then `GET /v1/exports/{id}` for a fresh 24-hour download URL; or print via WebView2 `PrintAsync` to the Windows print dialog / Microsoft Print to PDF).

### 7.11 Publishing to the blog (owner only)

Publishing is part of Documents (it is document editing on the web), even though the Blog tab itself is read-only.

- **Publish** button (owner, verified email) opens a dialog: Address (slug: lowercase, numbers, hyphens), Excerpt (≤ 500), Tags (≤ 10, comma-separated), Publish at (empty = now), Hero image (+ alt text), **Post an announcement message** → `POST /v1/documents/{id}/publish`. Any `announce` object makes the server post a "title + URL" message, so the app sends `announce` only when that box is ticked. **Cross-post the announcement** is hidden for now: the server keeps only `announce.syndication`, which the scheduler ignores (known API issue, gaps.md G33). Button reads **Schedule** when Publish at is in the future. The dialog warns that publishing makes the document public.
- On a published document the button reads **Blog post** → same dialog in update mode with **Update** and **Unpublish** (`DELETE /v1/documents/{id}/publish`, cancels schedule, document stays).

---

## 8. Lists

### 8.1 Lists workspace

- Filters: **My lists**, **Shared with me**, **Watching**, **Deleted**, **All** (`GET /v1/lists?scope=`), folder filter and text search.
- Overview modes: **Cards**, **Data grid**, **Tree** (parent/child hierarchy), **Entity diagram** (ERD of lists and connections from `GET /v1/lists/graph`, rendered with Win2D or a WebView2 diagram; pan/zoom, click to open).
- Folder pane: create, rename, move, delete (`?contents=keep` moves contents to parent, or delete — the dialog offers both, matching the API), share, watch.
- Free-plan usage "1 of 1 lists".

### 8.2 Creating a list

**New list** wizard with three tabs:

1. **Build fields** — add fields one by one in the field editor (§8.3).
2. **From a template** — gallery from `GET /v1/list-templates` (global + mine; "AI"/"Powered" badges), preview of fields and example rows.
3. **Describe it (AI)** — Standard only; "What do you want to track?" → **Suggest fields** (`POST /v1/ai/preview {feature: "generate_list", input, options}` → `202 {generation_id, channel}`; `ai.delta {seq, text}` streams, `ai.done {output}` or `ai.error {code}` finishes) fills the field builder plus title/description if empty. With a template selected first, the button reads **Adapt "template name"**. Remaining AI quota from `GET /v1/ai/status`. Previews are kept 24 h; preview and confirm each count as one action. Needs the realtime socket (no REST read of results yet, [#537](https://github.com/CompositeCode/interlinedlist_v2/issues/537)).

Then: Title, Description, Visibility (Private / Anyone with the link / Public), Folder, Parent list → **Create list** (`POST /v1/lists`, typed in the contract; or `POST /v1/ai/confirm {generation_id, edits}` for AI previews, with `edits` matching the published `AiEdits*` shape exactly — a wrongly shaped `edits` creates nothing yet still reports `ai.applied`, so the app validates against the generated model before sending and checks the returned IDs).

**Import CSV** on the Lists page creates a list from `.csv`/`.tsv` (upload with `purpose: import`, then `POST /v1/imports {kind: "list_csv", media_id}`; progress via `GET /v1/imports/{id}` (`queued|running|done|failed`) or `import.done`). Column mapping isn't sent there (`POST /v1/imports` drops `options.mapping`); mapping is only offered when importing into an existing list (§8.4).

### 8.3 Fields window (schema editor)

- Grid of fields with drag-to-reorder (`PUT /v1/lists/{id}/fields:order`), add (`POST …/fields` with `If-Match: W/"{schema_version}"`), edit (`PATCH …/fields/{key}`), archive (`DELETE …/fields/{key}`), restore from the **Archived fields** section (`POST …/fields/{key}/restore`; data kept 30 days).
- Field editor properties: label (≤ 120), key (auto-derived, editable only at creation: `^[a-z][a-z0-9_]{0,62}$`), type, Required, Hidden, placeholder, help text, default value or dynamic default (`now`, `today`, `current_user`), options (value, label, colour) for select/multiselect/priority, validation (min/max, integer, min_length/max_length, pattern, multiple + max_selections, currency code, target `list_id` for link-to-row).
- **Show this field when…** — visual rule builder producing `{"all"|"any": [...]}` groups with nested groups and conditions (`eq, neq, in, nin, gt, gte, lt, lte, contains, not_contains, empty, not_empty`) referencing other fields in the same list.
- **Type change safety:** changing type runs **Check rows** (`PATCH …?dry_run=true` → `FieldTypeCheckResult`, saves nothing) and shows the rows whose values won't fit before confirming; data is never rewritten.
- `schema.changed` on the list channel re-fetches the fields.
- Advanced: **View schema JSON** (read-only, copyable) for power users; matches the schema reference format (`schema_version`, `fields[]`).
- Up to 200 fields; unique keys enforced client-side before submit.

Supported field types and their native editors:

| Type | Cell editor |
|---|---|
| `text`, `textarea`, `markdown` | TextBox / multi-line TextBox / Markdown mini-editor |
| `number`, `currency` | NumberBox (currency symbol from `validation.currency`) |
| `boolean` | CheckBox (three-state: Yes/No/empty) |
| `date`, `datetime` | CalendarDatePicker / date + time picker with offset |
| `email`, `url`, `tel` | Validated TextBox, click-to-open |
| `select`, `multiselect`, `priority` | ComboBox / token picker with colour chips (priority defaults Low/Medium/High/Urgent) |
| `rating` | RatingControl (0–5 or min/max) |
| `duration` | h:m:s editor stored as seconds |
| `location` | Lat/long + label (`{lat, lng, label?}`), with "Open in Maps" (`bingmaps:` URI) |
| `user` | People picker; stores `u_…` (an array when `validation.multiple`) |
| `list_ref` | Row picker from the target list; stores `r_…` (array when multiple) |
| `image`, `file` | Upload (`purpose: list_cell`), stores `md_…`; thumbnails, open/save |

### 8.4 Rows

- **Table editing:** click a cell to edit; arrow keys/Tab move between cells; `Enter` commits; `Esc` cancels; `Alt+↑/↓` moves a row (`PUT …/rows/{rowId}/position` with `after_id`/`before_id`).
- **Add row** form with **Add another** checkbox (`POST …/rows`). Inserting at a position creates the row, then moves it with `PUT …/position` (`after_id` on create is ignored today).
- **Paste from spreadsheet:** tab-separated clipboard data fills cells; extra lines become new rows via `POST …/rows:batch` (≤ 500 per batch, all-or-nothing, `Idempotency-Key`); single **Undo paste** reverts (`rows:batch-delete`).
- **Import CSV** into an existing list: column-mapping dialog → `POST /v1/lists/{id}/import {media_id, mapping}`; all rows validated first, all-or-nothing. (This endpoint, not `POST /v1/imports`, is also the one that works on lists the user doesn't own.)
- **Multi-select + delete:** `POST …/rows:batch-delete` (≤ 500); deleted rows can be restored (`POST …/rows/{rowId}/restore`).
- **Row details pane** (opens from row header): **Details** (form view honouring visibility rules and required fields), **Comments** (CRUD with `@mentions`), **History** (`GET …/rows/{rowId}/history`, restore a version).
- **Conflict handling:** row edits send `{changes, expect}` + `If-Match: W/"{version}"` to `PATCH …/rows/{rowId}`. The server still accepts a stale `If-Match` when each changed key is unchanged on the server or matches `expect`. Otherwise `409 version_conflict` with `details.conflicts: RowConflict[]` (`{key, base, mine, theirs}`) and `details.current` opens **Resolve edit conflict** per field: Keep mine / Take theirs / Merge (text fields side-by-side).
- Live updates from collaborators (`row.*` events) re-fetch rows whose `version` is newer than the cached one and highlight them briefly. List **presence** (who's viewing, which row/field they're on) is shown on row headers (§5.4).
- Server-side filter/sort/search: `GET …/rows?view_id=&filter=<RuleGroup JSON, ≤ 8 levels>&sort=<field|position|created_at|updated_at>:asc|desc&q=`, keyset paging, or `offset` (0–10,000) with `include=total` (capped at 10,000) for the Data grid footer. Only **one sort key** is supported. Virtualised rendering for 50,000 rows.
- Contributors (`GET /v1/lists/{id}/contributors`) shown in the list header.

### 8.5 Views

Five kinds, each with its own filters, sort (one key), hidden fields and grouping, stored as the published `View`/`ViewConfig` schema (every `ViewConfig` key treated as optional):

| View | Native implementation |
|---|---|
| **Table** | Virtualised DataGrid, frozen first column, column resize/reorder, group headers |
| **Kanban** | Columns from a select/priority field; each column is its own filtered, paged request with `include=total` for the count; drag cards between columns (updates the field) and within columns (position) |
| **Calendar** | Month/week/day using a date or datetime field; drag to reschedule |
| **Gallery** | Card grid using an image field as cover |
| **Tree** | Hierarchy using a link-to-row (self-reference) field; expand/collapse; drag to re-parent |

- View switcher with personal vs. shared sections (`GET /v1/lists/{id}/views`).
- Create/update/delete views (`POST/PATCH/DELETE …/views`); shared views need manager+.
- **Fork to personal view** (`POST …/views/{viewId}/fork`).
- **Make my default** / **Make default for everyone** (`PUT …/views/prefs`, manager for everyone). `PUT …/views/prefs` can't clear a value today, so there's no "clear default" action.
- `view.changed` re-fetches the view.
- Filter builder reuses the rule-group component from the Fields window.

### 8.6 Organising lists

- **Folders** (names ≤ 80, unique within parent).
- **Child lists:** Parent list picker; **Add child list**; breadcrumbs in the list header.
- **Connections:** **Connect lists** dialog (source, target, label) → `POST /v1/list-connections`; remove; link-to-row fields also appear in the ERD.
- **More list actions** menu: **Settings…** (title, description, folder, parent, visibility — `PATCH /v1/lists/{id}`; `collaborative` and `searchable_rows` are stored but have no effect yet, so they're hidden), **Duplicate…** (`POST …/duplicate`), **Save as template…** (`POST …/save-as-template`, fields + up to 10 sample rows), **Transfer ownership…** (`POST …/transfer`; previous owner keeps manager), **Create from…** (§9), **Export**, **Delete list…** (soft, 30 days, restore from Deleted).

### 8.7 Sharing and publishing

- Shared Share dialog (§11) with roles Viewer / Commenter / Editor / Manager, share links, invites, **Revoke**.
- Public lists: show the public URL `/@handle/lists/…` and RSS URL (`GET /v1/lists/{id}/rss`) with Copy buttons.
- **Watch** / **Stop watching** (`PUT/DELETE /v1/lists/{id}/watch`).

### 8.8 GitHub-backed lists

- Requires GitHub connected (Settings → Integrations).
- Create: choose org/repo (`GET /v1/integrations/github/orgs`, `…/repos`) → fixed field set mirroring issues.
- **Refresh from GitHub** (`POST /v1/lists/{id}/sync`); result arrives as `list.synced` / `list.sync_failed`.
- Row actions map to issues: delete closes the issue, restore reopens; editing title/body/state/labels/assignees uses the GitHub issue endpoints (`PATCH /v1/integrations/github/issues/{o}/{r}/{n}`), new rows create issues (`POST /v1/integrations/github/issues`), comments map to issue comments. Label and assignee pickers come from the repo endpoints.

### 8.9 Export

**Export** → CSV, JSON or Markdown (`GET /v1/lists/{id}/export?format=`); small lists download inline, large ones answer `202` with an export ID, tracked with `GET /v1/exports/{id}` (`queued|running|ready|failed`) or `export.ready`, with a toast when ready.

---

## 9. Create from…

A shared wizard reachable from:

- a message's More actions → **Create list from message** (multi-select of messages in a timeline is also supported),
- a list's **More list actions → Create from…**,
- the document editor's **Create from…** (uses the current selection if any).

Steps:

1. **Choose result:** A list · A document · A list and a document · A message (draft).
2. **Preview** (`POST /v1/materialize/preview` with `source {type: messages|list|rows|document|selection, ids, list_id, selection.text}` and `target`).
3. **Edit preview:** title; for lists, rename fields, change type, show/hide, remove, **Add column**, edit cells (first 50 rows editable, rest included as-is); for documents/messages, edit Markdown directly. Type-mismatch values are flagged and must be fixed. **Back** returns to step 1.
4. **Create** (`POST /v1/materialize`, sending the edited preview as `preview`) → open the new list or document; a message lands in Drafts. Free-plan limits are checked before step 2. The preview creates nothing.

---

## 10. Settings

A settings window (or full page) with a left section list mirroring the web: **Profile, Account, Subscription, Preferences, Notifications, Privacy & Safety, Integrations, Developer, Data**, plus a client-only **App** section. Changes save on commit of each control (debounced), with an inline "Saved" indicator; destructive changes confirm first.

### 10.1 Profile — `PATCH /v1/me/profile`, `PUT /v1/me/handle`

- Display name (≤ 100); **Change avatar** (file upload flow `POST /v1/me/avatar/uploads` → S3 → `…/complete`; or from URL `POST /v1/me/avatar/from-url`; **Remove** `DELETE /v1/me/avatar`) with crop preview.
- **Upload header** (`POST /v1/me/header/uploads`). Hidden until the server bug where uploaded headers are never attached is fixed ([#533](https://github.com/CompositeCode/interlinedlist_v2/issues/533)).
- Bio (Markdown, ≤ 500, live preview).
- Up to 4 **Links** (URL + label ≤ 60), reorderable.
- **Pronouns** (≤ 40), **Location** (≤ 100).
- Up to 3 **Pinned items** (messages, lists or documents) with a picker.
- **Handle** (3–30): live availability; explains the once-per-30-days rule and the 90-day redirect. The date of the next allowed change is shown once `GET /v1/me` exposes it ([#535](https://github.com/CompositeCode/interlinedlist_v2/issues/535)); until then a `429` on `PUT /v1/me/handle` explains the cooldown.

### 10.2 Account

- **Email:** current + pending (`GET /v1/me/email`), **Change email** (`POST /v1/me/email`), verified status, **Resend verification email**.
- **Change password:** current + new (12–128) with strength meter (`POST /v1/me/password`; body typed in the contract).
- **Two-factor authentication:** status shown once `GET /v1/me` exposes it ([#535](https://github.com/CompositeCode/interlinedlist_v2/issues/535)); until then inferred from `mfa_not_enabled` responses. **Set up authenticator app** → QR code (rendered locally from the otpauth URI) + manual key → enter code → **Confirm** (`POST /v1/me/mfa/totp`, `…/confirm`) → show the **10 recovery codes once** with Copy / Save as file / Print. **Turn off** requires a code or recovery code (`…/disable`).
- **Sessions:** list (`GET /v1/me/sessions`) with device, location, last used; **Sign out** one; **Sign out all others** (`POST /v1/me/sessions/revoke-all`). The current device is marked.
- **Accounts on this device:** up to 5; **Switch**, **Add account**, **Sign out**.
- **Delete account:** explains that the profile is removed now, permanent after 7 days, content purged within 30 days, and a Standard subscription isn't cancelled. The intended flow is type handle → step-up (two-factor code) → `POST /v1/me/deletion`, with **Cancel deletion** (`DELETE /v1/me/deletion`). Both endpoints are broken today (they forward to a SubstratalApps path that doesn't exist, and step-up requires two-factor), so v1 opens `https://interlinedlist.com/settings/account` for deletion until fixed (gaps.md G32).
- All account endpoints here may answer `401 platform_session_required`; the page then asks the person to sign in again.
- **Account standing** display.

### 10.3 Subscription — `GET /v1/me/plan`, `GET /v1/me/subscription`

- Plan (Free/Standard), usage meters against each Free limit (lists, documents, scheduled), AI allowance.
- Free: **Upgrade** opens `upgrade_url` from `GET /v1/me/plan` in the system browser (native apps don't take payment). When the app is activated again, it re-reads `GET /v1/me/plan`; the new plan applies to the device token on its next request.
- Standard: renewal/end date; **Manage billing** → `POST /v1/me/subscription/portal` → opens the SubstratalApps billing portal in the browser.
- Organisation-provided Standard is labelled as such.

### 10.4 Preferences — `GET/PATCH /v1/me/settings`

`GET /v1/me/settings` returns `{resolved, overrides, global, projected}` (`Settings`, `AppSettings`, `GlobalSettings`, `ProjectedSettings`). `PATCH` takes any subset of keys.

| Setting | Key (scope) | Control |
|---|---|---|
| Theme | `theme` (global): `light` / `dark` / `system` | RadioButtons; also drives the native theme |
| Language | `locale` (global): BCP 47 | ComboBox; also drives app UI language where translations exist |
| Time zone | `timezone` (global): IANA | Searchable ComboBox (defaults from the Windows zone via `TimeZoneInfo`) |
| Default message visibility | `default_visibility`: `public` / `followers` / `private` | RadioButtons |
| Messages per page | `messages_per_page`: 10–100 (default 20) | NumberBox |
| Max message length | `message_soft_limit`: 100–5,000 (default 666) | NumberBox |
| Default timeline | `default_timeline_tab` | ComboBox |
| Remember the last tab I open | `remember_timeline_tab` | ToggleSwitch |
| Show replies in timeline | `show_replies_in_timeline` | ToggleSwitch |
| Default cross-posting targets | `default_syndication_targets` (integration IDs; per-integration form is `is_default` via `PATCH /v1/integrations/{id}`) | Checklist (+ LinkedIn targets via `PUT /v1/integrations/linkedin/defaults`) |
| Show link previews | `link_previews` | ToggleSwitch |
| Autoplay videos and GIFs | `autoplay` | ToggleSwitch |
| Reduced motion | `reduced_motion`: `system` / `on` / `off` | RadioButtons (`system` follows Windows "Animation effects") |

`theme`, `locale` and `timezone` are **SubstratalApps global settings**: changing them here also changes them in every other SubstratalApps app, and the page says so. Unknown keys returned by the server are preserved, not dropped.

### 10.5 Notifications — `GET/PUT /v1/me/notification-preferences`

- Grid: every category × **In-app / Push / Email** (`in_app`, `push`, `email: immediate|digest|off`). Rows, labels and defaults come from the `NotificationCategory` enumeration, not a hard-coded list. `PUT` replaces the **whole** matrix (omitted categories reset to defaults), so the app always sends every row. **Reset to defaults** uses the published defaults.
- **Push on this PC:** the server can't deliver push to Windows yet (no `wns` provider; `POST /v1/me/devices` accepts `apns`, `fcm`, `web_push` — [#557](https://github.com/CompositeCode/interlinedlist_v2/issues/557)). The app doesn't register a device; "push" for this PC means toasts raised from realtime `notification.created` while the app or its tray icon runs, honouring the push column, pause and quiet hours locally.
- **Pause push notifications** (`push_paused_until`; null clears) for 1 h / 8 h / 24 h / custom.
- **Quiet hours** (`notification_quiet_hours: {enabled, start: "HH:MM", end: "HH:MM"}`, local time). The server doesn't enforce them yet ([#534](https://github.com/CompositeCode/interlinedlist_v2/issues/534)); the app enforces them for its own toasts.
- **Daily digest time** (`digest_hour`, 0–23, default 8).
- Client-only: "Keep running in the notification area when the window is closed" (default off) and "Start with Windows" (default off; HKCU Run key, removed on uninstall).

### 10.6 Privacy & Safety — `PATCH /v1/me/settings` + block/mute endpoints

- **Private account** (written as `is_private`, read back as `private_account` / `projected.is_private`) with explanation of follow requests.
- **Who can message you** (`dm_policy`: People who follow each other / Anyone I follow / Anyone).
- **Who can mention you** (`mention_policy`: Anyone / People I follow / Nobody).
- **Suggest my account to others and show me in people search** (`discoverable`).
- **Ask search engines not to index my profile** (`noindex`).
- **Blocked accounts** (`GET /v1/me/blocks`, **Unblock**), **Muted accounts** (`GET /v1/me/mutes`, **Unmute**, optional mute expiry).
- **Muted words and hashtags** (`GET/POST/DELETE /v1/me/muted-words`): phrase or `#hashtag` (≤ 100), duration (24 h / 7 d / 30 d / forever), **Whole word**.
- **Follow requests** (incoming/outgoing, approve/reject) linked from here and from Profile.

### 10.7 Integrations — `/v1/integrations*`

- List connected accounts with `health` (`ok` / `expiring_soon` / `needs_reconnect` / `revoked`) from `GET /v1/integrations`: Mastodon, Bluesky, LinkedIn (+ company pages), X, GitHub.
- Per account: **Verify** (`POST …/{id}/verify`, async for X and Bluesky), **Reconnect**, **Disconnect** (`DELETE`, tokens destroyed), **Make default** / label (`PATCH`).
- **Connect / Reconnect** for `github`, `linkedin` (personal) and `mastodon`: `POST /v1/integrations/{provider}/link/start {return_to: "interlinedlist://oauth/{provider}", instance?}` → `{authorize_url, state, expires_at}` → open `authorize_url` in the default browser → the browser returns to `interlinedlist://oauth/{provider}?code=&state=` (or `error`), which Windows routes to the running instance → `POST /v1/integrations/{provider}/link {code, state}` within 10 minutes. A loopback `http://127.0.0.1:{port}/…` `return_to` is the fallback if the scheme isn't registered (portable/dev builds); `localhost` isn't accepted.
- **Bluesky and X** can't be connected from an app yet ([#539](https://github.com/CompositeCode/interlinedlist_v2/issues/539)): **Connect** opens `https://interlinedlist.com/settings/integrations` and the app re-reads `GET /v1/integrations` when activated again.
- LinkedIn: **Sync pages** (`POST /v1/integrations/linkedin/sync-pages`), target picker.
- Note that these accounts are never used for sign-in.

### 10.8 Developer

- **API tokens** (≤ 20): list with name, scopes, last used, expiry; **Create token** (name, scopes checklist — `profile:read/write, messages:read/write, lists:read/write, documents:read/write, dm:read/write, notifications:read, social:read/write, media:write, exports:run, webhooks:manage` — expiry 30/90/365) with step-up (two-factor code; the page explains two-factor is required); a **For a sync app or CLI** preset ticks `documents:read` + `documents:write`; the new `ilp_…` token is shown once with Copy and a warning. **Revoke**.
- **Webhooks** (≤ 5): add (URL + events: `message.created/updated/deleted, mention.created, follow.created, list.row.created/updated/deleted, list.updated, document.updated, document.published, share.granted, syndication.failed, export.ready`), step-up as for tokens, signing secret shown once, edit, pause/resume, delete, **Send test**, **Rotate secret**, delivery log (30 days) with **Redeliver**.
- **Usage** (`GET /v1/me/usage?since=&until=&group_by=token|route`): charts of API/AI/storage use. First-party traffic (this app's device token, the website) isn't counted; only personal access tokens are.
- Link to the API reference.

### 10.9 Data — `/v1/exports`, `/v1/imports`

- **Export:** What to include (Messages, Lists (schema), List rows, Documents, Follows, Bookmarks, Blog posts) with counts (`GET /v1/exports/counts`), Format (CSV / JSON / Markdown — Markdown disabled for follows/bookmarks), Scope (Mine / Shared with me / Everything), **Also include my SubstratalApps account data** → **Start export**. Recent exports list (status `queued|running|ready|failed`, **Get link** — each `GET /v1/exports/{id}` mints a fresh 24-hour URL — 7-day retention); when ready (`export.ready`), toast + **Download** to a chosen folder.
- **Import:** CSV/TSV → new list; zip of Markdown → documents; Mastodon archive (`.zip`, `.tar.gz`, `.tgz`) → messages; Bluesky CAR (`.car`) → messages. Upload with progress (`POST /v1/imports {kind: list_csv|markdown_zip|mastodon_archive|bluesky_car, media_id}`), then `import.done` or `GET /v1/imports/{id}` (`queued|running|done|failed`); import uploads stay `pending`, so the app doesn't wait for `media.ready` before starting. Result summary includes anything skipped due to Free limits. Imported messages are private by default (stated in the UI).

### 10.10 App (client-only)

- Check for updates (§15.5), **Clear local cache**, **Open logs folder**, diagnostics export (redacted), version/about, licences of third-party components.

---

## 11. Shared components

| Component | Used by |
|---|---|
| **ShareDialog** (`/{type}/{id}/access`, `grants`, `links`, `invites`, `watch`) for `lists`, `documents`, `list-folders`, `doc-folders` | Lists, Documents, folders |
| **PeoplePicker** (handle/email autocomplete) | Share, mentions, user fields |
| **RuleGroupBuilder** (all/any, nested, 12 operators) | Field visibility, view filters |
| **MarkdownView** (native for short, WebView2 for long) | Messages, bios, comments, blog |
| **MediaUploader** (presign → S3 → poll → alt text) | Composer, editor, list cells, profile, blog hero |
| **ConfirmDialog / DestructiveDialog** (type-to-confirm when required) | Deletes, account deletion |
| **LimitGate** (capability + plan check, upgrade CTA) | All create actions |
| **ReportDialog** | Messages, users |
| **ExportJobTracker** (job polling, toast, download) | Lists, documents, folders, Data |

Shared-link handling: a `https://interlinedlist.com/s/{token}` link resolves via `GET /v1/shared/{token}` (prompting for `X-Share-Password` when needed), shows the item, and offers **Add to my account** (`POST /v1/shared/{token}/claim`). Email invites: `GET /v1/invites/{token}` → **Accept** (`POST …/accept`).

---

## 12. Blog (read-only)

- **Blog** nav item with two sections: **InterlinedList Blog** (official: `GET /v1/blog`, `GET /v1/blog/{slug}`) and **Member blogs** (by handle: `GET /v1/users/{id}/blog`, `GET /v1/users/{handle}/blog/{slug}`; also reachable from any profile's Blog tab).
- Index: cards with hero image, title, excerpt, author, date, tags. Tag filter: server-side for the official blog (`GET /v1/blog?tag=`); for member blogs it filters loaded pages client-side until `GET /v1/users/{id}/blog` gains `?tag=` ([#545](https://github.com/CompositeCode/interlinedlist_v2/issues/545)).
- Post reader: WebView2 rendering of Markdown with hero image + alt text, reading-width typography, light/dark themes, **Open in browser**, **Copy link**, **Copy RSS/Atom feed URL**.
- **Subscribe by email** (`POST /v1/blog/subscribe`, double opt-in) is allowed as the only "write" action, because it doesn't edit content; it can be hidden by a build flag if strict read-only is preferred.
- No authoring, editing or comment UI in the Blog tab.

---

## 13. Supporting surfaces (minimum needed for the core features)

- **Notifications inbox** (`GET /v1/notifications`, hydrated with IL objects, up to 3 `actors`): grouped list, mark read/unread/archive, **Mark all read**, unread badge (`notification.unread_count`); clicking maps the notification's `route` to a native page (§4.4). Unknown categories render as generic notifications. Windows toasts mirror in-app notifications per preferences, with quiet hours and pause honoured.
- **Search** (`GET /v1/search?type=messages|people|tags|lists|documents`). Operators (`from:@h`, `#tag`, `has:media`, `before:`/`after:YYYY-MM-DD`, `"phrase"`) apply to messages only, and only messages page; other types return best matches, and `has_more: true` prompts "narrow your search".
- **Profiles** (`GET /v1/users/{idOrHandle}`): header, bio, counts, tabs (posts/replies/media, followers, following, public lists, public documents, blog); Follow / Request to follow / Unfollow; **Follows you** badge; More actions: Mute, Block, Report (`POST /v1/users/{id}/report`).
- **Follow requests:** approve/reject; remove follower.
- **Who to follow** (`GET /v1/users/suggestions`).

---

## 14. Non-functional requirements

### 14.1 Performance

| Metric | Target |
|---|---|
| Cold start to interactive timeline (cached) | ≤ 1.5 s on a mid-range PC |
| Timeline scroll | 60 fps with virtualisation; images decoded off the UI thread |
| Open a 50,000-row list | First page ≤ 1 s; scrolling never blocks the UI thread |
| Open a 2 MB document | ≤ 2 s to editable |
| Memory | ≤ 300 MB with one document and one large list open |

### 14.2 Accessibility

- Full keyboard operation; visible focus; logical tab order.
- UI Automation names/roles for all controls; Narrator tested on core flows.
- High-contrast themes; text scaling to 225 %; Reduced motion respected (Windows setting + app preference).
- Alt text prompted for every image upload (not blocking, but encouraged as on the web).

### 14.3 Localisation

- All strings in `.resw` resources; English (en-US) at launch; pseudo-localisation build for testing; dates/numbers via the user's InterlinedList time zone and Windows culture.

### 14.4 Security and privacy

- Tokens only in Credential Manager; per-account cache directory ACL'd to the user.
- TLS 1.2+ only; no certificate pinning (CDN/S3 rotation), but HSTS-equivalent strictness (no HTTP).
- WebView2 locked to local content; external links open in the default browser; `postMessage` contract validated on both sides.
- Logs redact tokens, emails and content; no third-party telemetry by default. Optional crash reporting is opt-in.
- Share-link tokens, webhook secrets, recovery codes and PATs are displayed once and never cached.
- Clipboard writes of secrets are cleared after 60 s (optional setting).

### 14.5 Reliability

- All network calls cancellable; timeouts 30 s (uploads: size-based).
- Retries: idempotent methods and keyed POSTs only, exponential backoff, respect `Retry-After` and the `RateLimit-*` headers.
- Crash-safe outbox (SQLite WAL).

---

## 15. Installation, update and uninstall (MSI)

### 15.1 Packaging model

- Build output: self-contained .NET 10 + Windows App SDK self-contained, unpackaged WinUI 3 app (`WindowsPackageType=None`).
- **WiX v6** `InterlinedList.Installer.wixproj` harvests the publish folder.
- Separate MSIs per architecture: `InterlinedList-{version}-x64.msi`, `InterlinedList-{version}-arm64.msi`.
- A WiX **Burn bundle** (`InterlinedList-Setup-{version}.exe`) chains the WebView2 Evergreen bootstrapper (only when WebView2 isn't detected) and the MSI. The plain MSI is still published for enterprise deployment (Intune/GPO/SCCM); it fails with a clear message if WebView2 is missing.

### 15.2 Install scope and locations

| Item | Value |
|---|---|
| Default scope | Per-machine (`ALLUSERS=1`), installs to `C:\Program Files\InterlinedList\` |
| Per-user option | `MSIINSTALLPERUSER=1` with `ALLUSERS=2` → `%LOCALAPPDATA%\Programs\InterlinedList\` (no admin) |
| Start menu | `InterlinedList` shortcut with AppUserModelID `CompositeCode.InterlinedList` (required for toasts from an unpackaged app) |
| Desktop shortcut | Optional checkbox, off by default |
| URI scheme | `interlinedlist:` registered under `HKCR` (or `HKCU\Software\Classes` per-user) |
| Toast activator | COM activator CLSID registered for `AppNotificationManager` |
| Apps & Features entry | Name, publisher "CompositeCode", version, icon, Help/About URLs, estimated size |
| Upgrade | Stable `UpgradeCode`; `MajorUpgrade` with `DowngradeErrorMessage`; every release bumps `ProductVersion` |

### 15.3 Uninstall

- Standard paths: Settings → Apps, Control Panel → Programs and Features, `msiexec /x {ProductCode}` or `msiexec /x InterlinedList-x64.msi`, `winget uninstall` once listed.
- Removes program files, shortcuts, URI scheme, COM activator registration, HKCU Run key (if "Start with Windows" was set).
- **User data** (`%LOCALAPPDATA%\InterlinedList\` cache/logs and Credential Manager entries) is left in place by default, which is normal Windows behaviour and protects multi-user machines. The app's **Settings → App → Sign out of all accounts and remove local data** clears it before uninstalling; a silent property `REMOVEUSERDATA=1` removes the current user's data during an interactive uninstall.
- Silent install/uninstall supported: `msiexec /i … /qn`, `/x … /qn`.

### 15.4 Code signing

- The EXE, DLLs and MSI/bundle are Authenticode-signed (SHA-256, RFC 3161 timestamp) with an OV/EV certificate or Azure Trusted Signing, in CI. Unsigned builds are dev-only.

### 15.5 Updates

- v1: in-app **Check for updates** queries the GitHub Releases API for `CompositeCode/il_windows`, compares versions, downloads the signed MSI, verifies the signature, and launches it (`MajorUpgrade` replaces the old version).
- Later: winget manifest submission (`CompositeCode.InterlinedList`).

---

## 16. Build, test and CI

### 16.1 GitHub Actions

- `build.yml` (every push/PR): restore → build (x64, arm64) → unit tests → editor bundle build (Node 22, Vite) → publish → WiX build (unsigned) → upload artifacts.
- `release.yml` (tag `v*`): same, plus signing, bundle creation, checksums, GitHub Release with MSIs, bundle and SHA-256 sums.
- Contract drift check: a scheduled job downloads `/v1/openapi.json`, `/v1/asyncapi.json` and `/v1/doc-schema.json`, regenerates the client, and opens an issue if any changed; a change in the editor `schema_version` fails the build until the editor bundle is updated.

### 16.2 Testing strategy

| Layer | Approach |
|---|---|
| Core (validation, limits, rule builder, schema JSON) | xUnit unit tests, property-based tests for rule groups |
| API client | WireMock.Net contract tests per endpoint used; error-envelope mapping; idempotency-key reuse on retry; If-Match conflict paths |
| Data | SQLite outbox replay, migrations, multi-account isolation |
| Editor | Vitest for the JS bundle; Yjs merge tests (offline edits converge) |
| UI | FlaUI/WinAppDriver smoke tests: sign-in, compose/edit/delete message, create/edit/delete document, create list + fields + rows + views, settings round-trips |
| Installer | CI installs MSI on a clean Windows runner, launches the app (`--smoke`), uninstalls, asserts files/registry removed |
| Manual | Narrator pass, high-contrast pass, 4K and 100 %/150 %/200 % scaling, ARM64 device |

Test accounts for client development are requested in [#546](https://github.com/CompositeCode/interlinedlist_v2/issues/546); until then, a personal account against a locally run API.

---

## 17. Milestones

| # | Milestone | Contents | Exit criteria |
|---|---|---|---|
| M0 | Foundations | Solution skeleton, DI, API client generated from the new contract, auth (login/MFA/refresh/logout, refresh serialisation), Credential Manager, AppSync realtime client with ticket refresh and catch-up, shell + navigation, theming, logging, CI, unsigned MSI install/uninstall | Sign in and out; realtime survives sleep/resume; MSI installs and uninstalls cleanly |
| M1 | Messages | Timeline tabs, message rendering, composer (media, visibility, CW, tags, schedule, cross-post), drafts, scheduled, threads, edit/delete/history, digs/pushes/quotes, bookmarks, reporting, realtime timeline | Full Messages parity checklist (§6) passes |
| M2 | Documents | Workspace, tree, folders, CRUD, trash, templates, WebView2 editor + Yjs collaboration, comments, versions, sharing, export, blog publishing | §7 checklist passes; two clients co-edit without loss |
| M3 | Lists | Workspace, overview modes, creation (build/template/AI/CSV), Fields window + rules, rows (grid/form/paste/import), conflicts, history, comments, five views, folders/hierarchy/connections, sharing, GitHub-backed lists, export | §8 checklist passes; 50k-row list performs per §14.1 |
| M4 | Create from…, Blog, Settings | Materialize wizard, blog reader, all settings sections, notifications inbox + toasts, search, profiles | §9, §10, §12, §13 checklists pass |
| M5 | Hardening & release | Offline outbox, accessibility, localisation readiness, performance, signing, Burn bundle, updater, docs | Signed v1.0.0 MSI on GitHub Releases |
| M6 (later) | Direct messages | Conversations, groups (≤ 32), Markdown (≤ 10,000), images (≤ 8), reply-quotes, reactions, typing/seen, edit (15 min), delete-for-me + trash/restore, rename/mute/leave/report | DM parity |

---

## 18. Open questions and risks

The native-app API contract (the [native-app hand-off](https://github.com/CompositeCode/interlinedlist_v2/blob/docs/api-contract-for-native-apps/new-docs-for-apps.md)) answered most of Draft 1's open questions: realtime, response schemas, list and view bodies, the editor schema, preference keys, step-up, errors, paging, concurrency and rate limits are now specified, and this document has been updated to use them. What's still open is tracked in [gaps.md](gaps.md) and, across all native apps, in [InterlinedList_API_Feature_Gaps.md](https://github.com/CompositeCode/interlinedlist_v2/blob/docs/api-contract-for-native-apps/InterlinedList_API_Feature_Gaps.md). The items that affect this plan:

1. **The contract isn't deployed yet** (PR #563). Client generation, contract tests and the editor schema check run against the branch or a locally run API until it is.
2. **Windows push (WNS)** — [#557](https://github.com/CompositeCode/interlinedlist_v2/issues/557). Toasts only fire while the app or tray icon runs.
3. **`client_kind: windows`** — [#556](https://github.com/CompositeCode/interlinedlist_v2/issues/556). Sends `desktop` meanwhile.
4. **Bluesky and X linking** — [#539](https://github.com/CompositeCode/interlinedlist_v2/issues/539). Opens the website meanwhile.
5. **In-app account deletion is broken server-side.** Links to the website meanwhile.
6. **Two-factor status and handle cooldown on `GET /v1/me`** — [#535](https://github.com/CompositeCode/interlinedlist_v2/issues/535).
7. **Member blog `?tag=`** — [#545](https://github.com/CompositeCode/interlinedlist_v2/issues/545).
8. **Auto-thread preview** — [#542](https://github.com/CompositeCode/interlinedlist_v2/issues/542).
9. **AI without realtime** — [#537](https://github.com/CompositeCode/interlinedlist_v2/issues/537).
10. **Known server bugs with workarounds in this spec:** header images not attached (#533), quiet hours not enforced (#534), blog announcement cross-posting ignored, `after_id` ignored on row create, `views/prefs` can't clear, wrongly shaped AI `edits` report success, Markdown writes can overwrite live edits.
11. **Test accounts** — [#546](https://github.com/CompositeCode/interlinedlist_v2/issues/546).

---

## Appendix A — Endpoint map by feature

All paths are relative to `https://interlinedlist.com`. Admin, webhook-receiver, sitemap and analytics endpoints are intentionally omitted.

**Auth & me:** `POST /v1/auth/{signup,login,mfa/verify,refresh,logout,password/forgot,password/reset,email/verify,email/verify/resend,reauthenticate,invitations/accept}`, `GET /v1/auth/access`, `GET /v1/me`, `GET /v1/me/{capabilities,plan,settings,email,sessions,subscription,devices}`, `PATCH /v1/me/{profile,settings}`, `PUT /v1/me/handle`, `GET /v1/handles/{handle}/availability`, `POST /v1/me/{email,password,header/uploads,avatar/uploads,avatar/from-url,mfa/totp,mfa/totp/confirm,mfa/totp/disable,sessions/revoke-all,subscription/portal,deletion,devices}`, `POST /v1/me/avatar/uploads/{id}/complete`, `DELETE /v1/me/{avatar,deletion,sessions/{id},devices/{id}}`, `GET /v1/limits`.

**Messages:** `POST /v1/messages`, `GET|PATCH|DELETE /v1/messages/{id}`, `GET /v1/messages/{id}/{edits,thread,replies,diggers,syndication}`, `PUT|DELETE /v1/messages/{id}/dig`, `POST|DELETE /v1/messages/{id}/push`, `POST /v1/messages/{id}/{publish-now,unschedule,report,external-counts/refresh,link-previews/refresh}`, `POST /v1/messages/{id}/syndication/{jobId}/retry`, `GET /v1/me/{drafts,scheduled,messages,bookmarks,engagement,syndication/failures,syndication/failed-deletes,tag-follows}`, `POST /v1/me/drafts`, `PATCH|DELETE /v1/me/drafts/{id}`, `POST /v1/me/drafts/{id}/publish`, `PUT|DELETE /v1/me/bookmarks/{messageId}`, `GET /v1/timeline`, `GET /v1/timeline/updates`, `GET /v1/tags/{trending,autocomplete}`, `GET /v1/tags/{tag}/messages`, `PUT|DELETE /v1/me/tag-follows/{tag}`, `GET /v1/link-previews`.

**Media:** `POST /v1/media/uploads`, `GET|PATCH /v1/media/{id}`, `POST /v1/media/{id}/alt-text:suggest`, `POST /v1/media/cookies`.

**Documents:** `GET|POST /v1/documents`, `GET /v1/documents/{tree,templates}`, `POST /v1/documents/{templates/seed-defaults,from-template}`, `GET|POST /v1/documents/sync`, `GET|PATCH|DELETE /v1/documents/{id}`, `GET /v1/documents/{id}/state`, `POST /v1/documents/{id}/updates`, `PUT /v1/documents/{id}/content`, `POST /v1/documents/{id}/restore`, `GET|POST /v1/documents/{id}/versions`, `GET /v1/documents/{id}/versions/{vid}`, `POST /v1/documents/{id}/versions/{vid}/restore`, `GET|POST /v1/documents/{id}/comments`, `PATCH|DELETE /v1/documents/{id}/comments/{cid}`, `POST /v1/documents/{id}/comments/{cid}/resolve`, `GET /v1/documents/{id}/export`, `POST|DELETE /v1/documents/{id}/publish`, `GET|POST /v1/doc-folders`, `PATCH|DELETE /v1/doc-folders/{id}`, `POST /v1/doc-folders/{id}/export`.

**Lists:** `GET|POST /v1/lists`, `GET /v1/lists/graph`, `GET|PATCH|DELETE /v1/lists/{id}`, `POST /v1/lists/{id}/{restore,duplicate,transfer,import,sync,save-as-template}`, `GET /v1/lists/{id}/{export,rss,contributors}`, `GET|POST /v1/lists/{id}/fields`, `PATCH|DELETE /v1/lists/{id}/fields/{key}`, `POST /v1/lists/{id}/fields/{key}/restore`, `PUT /v1/lists/{id}/fields:order`, `GET|POST /v1/lists/{id}/rows`, `POST /v1/lists/{id}/rows:batch`, `POST /v1/lists/{id}/rows:batch-delete`, `GET|PATCH|DELETE /v1/lists/{id}/rows/{rowId}`, `POST /v1/lists/{id}/rows/{rowId}/restore`, `PUT /v1/lists/{id}/rows/{rowId}/position`, `GET /v1/lists/{id}/rows/{rowId}/history`, `POST /v1/lists/{id}/rows/{rowId}/history/{version}/restore`, `GET|POST /v1/lists/{id}/rows/{rowId}/comments`, `PATCH|DELETE /v1/lists/{id}/rows/{rowId}/comments/{commentId}`, `GET|POST /v1/lists/{id}/views`, `PATCH|DELETE /v1/lists/{id}/views/{viewId}`, `POST /v1/lists/{id}/views/{viewId}/fork`, `PUT /v1/lists/{id}/views/prefs`, `GET|POST /v1/list-folders`, `PATCH|DELETE /v1/list-folders/{id}`, `GET|POST /v1/list-connections`, `DELETE /v1/list-connections/{id}`, `GET|POST /v1/list-templates`.

**Sharing (for `lists`, `documents`, `list-folders`, `doc-folders`):** `GET /v1/{type}/{id}/access`, `POST /v1/{type}/{id}/grants`, `PATCH|DELETE /v1/{type}/{id}/grants/{grantId}`, `POST /v1/{type}/{id}/links`, `DELETE /v1/{type}/{id}/links/{linkId}`, `POST /v1/{type}/{id}/invites`, `DELETE /v1/{type}/{id}/invites/{inviteId}`, `PUT|DELETE /v1/{type}/{id}/watch`, `GET /v1/shared/{token}`, `POST /v1/shared/{token}/claim`, `GET /v1/invites/{token}`, `POST /v1/invites/{token}/accept`, `GET /v1/shared-with-me`.

**Create from… & AI:** `POST /v1/materialize/preview`, `POST /v1/materialize`, `GET /v1/ai/status`, `POST /v1/ai/preview`, `POST /v1/ai/confirm`.

**Blog (read-only):** `GET /v1/blog`, `GET /v1/blog/{slug}`, `GET /v1/users/{id}/blog`, `GET /v1/users/{handle}/blog/{slug}`, `POST /v1/blog/subscribe` (optional).

**People, safety, search:** `GET /v1/users/{idOrHandle}`, `GET /v1/users/{id}/{messages,lists,documents,followers,following,mutuals}`, `GET /v1/users/suggestions`, `POST|DELETE /v1/users/{id}/follow`, `GET /v1/me/follow-requests{,/count}`, `POST /v1/me/follow-requests/{usr}/{approve,reject}`, `DELETE /v1/me/followers/{id}`, `POST /v1/users/{id}/report`, `GET /v1/me/{blocks,mutes,muted-words}`, `PUT|DELETE /v1/me/{blocks,mutes}/{id}`, `POST /v1/me/muted-words`, `DELETE /v1/me/muted-words/{id}`, `GET /v1/search`, `GET /v1/explore`.

**Notifications & realtime:** `POST /v1/realtime/ticket` + the AppSync Events socket (AsyncAPI), `GET /v1/notifications`, `GET /v1/notifications/unread-count`, `PATCH /v1/notifications/{id}`, `POST /v1/notifications/mark-read`, `GET|PUT /v1/me/notification-preferences`, `POST /v1/realtime/ticket`.

**Integrations:** `GET /v1/integrations`, `POST /v1/integrations/{id}/verify`, `PATCH|DELETE /v1/integrations/{id}`, `POST /v1/integrations/{provider}/link/start`, `POST /v1/integrations/{provider}/link`, `GET /v1/integrations/linkedin/targets`, `POST /v1/integrations/linkedin/sync-pages`, `PUT /v1/integrations/linkedin/defaults`, `GET /v1/integrations/github/{repos,orgs,issues}`, `GET /v1/integrations/github/repos/{o}/{r}/{labels,assignees,next-issue-number}`, `POST /v1/integrations/github/issues`, `PATCH /v1/integrations/github/issues/{o}/{r}/{n}`, `POST /v1/integrations/github/issues/{o}/{r}/{n}/comments`.

**Developer & data:** `GET|POST /v1/me/tokens`, `DELETE /v1/me/tokens/{id}`, `GET|POST /v1/me/webhooks`, `PATCH|DELETE /v1/me/webhooks/{id}`, `POST /v1/me/webhooks/{id}/{test,rotate-secret}`, `GET /v1/me/webhooks/{id}/deliveries`, `POST /v1/me/webhooks/{id}/deliveries/{did}/redeliver`, `GET /v1/me/usage`, `GET|POST /v1/exports`, `GET /v1/exports/{counts,{id}}`, `POST /v1/imports`, `GET /v1/imports/{id}`.

**Subscription:** `GET /v1/me/plan` (`upgrade_url`), `POST /v1/me/subscription/portal`. Not used: `/v1/subscribe/*` (native apps don't take payment).

**Links and embeds:** `GET /oembed?url=&maxwidth=` (optional).

**Contracts:** `GET /v1/openapi.json`, `GET /v1/asyncapi.json`, `GET /v1/doc-schema.json`.

**DMs (M6):** `GET|POST /v1/dm/conversations`, `GET|PATCH /v1/dm/conversations/{id}`, `POST /v1/dm/conversations/{id}/{leave,read,report}`, `GET|POST /v1/dm/conversations/{id}/messages`, `PATCH|DELETE /v1/dm/messages/{id}`, `GET /v1/dm/messages/deleted`, `POST /v1/dm/messages/{id}/restore`, `PUT|DELETE /v1/dm/messages/{id}/reactions/{emoji}`, `GET /v1/dm/{unread-count,recipients}`, `GET /v1/dm/eligibility/{userId}`.

---

## Appendix B — Keyboard shortcuts (initial set)

| Shortcut | Action |
|---|---|
| `Ctrl+K`, `/` | Focus search |
| `Ctrl+N` | New message |
| `Ctrl+Shift+D` | New document |
| `Ctrl+Shift+L` | New list |
| `Ctrl+Enter` | Post / Schedule (composer), commit row (lists) |
| `Ctrl+1…9` | Switch navigation items |
| `Ctrl+,` | Settings |
| `Ctrl+Shift+Enter` | Open current document/list in new window |
| `Alt+↑ / Alt+↓` | Move list row |
| `Ctrl+Alt+M` | Toggle document comments |
| `F5` | Refresh current view |
| `Ctrl+Tab` | Next timeline tab / view |
