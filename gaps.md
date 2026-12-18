# API Gaps — from the il_windows project

> **Perspective: il_windows (InterlinedList for Windows).** This document is written by and for the [`CompositeCode/il_windows`](https://github.com/CompositeCode/il_windows) project, the native Windows desktop client. Every gap, severity rating and workaround below is judged by what *this Windows client* needs to build the features in its own [SPECIFICATION.md](SPECIFICATION.md). It is not a general review of the InterlinedList API, and other clients (web, iOS, macOS, Linux, Android, CLI, sync apps) may rate these gaps differently or not be affected by them at all.

This document tracks the gaps between what the il_windows client must implement and what the InterlinedList API provides. **Revision 2** takes into account the native-app API contract handed off on 2026-12-05. Most of Revision 1's gaps are now answered. This revision records where each one was answered and what's still needed.

| | |
|---|---|
| **Written from the perspective of** | The **il_windows** project — InterlinedList native Windows client (WinUI 3, .NET 10, MSI-installed) |
| **Repository** | https://github.com/CompositeCode/il_windows |
| **Revision** | 3 — 2026-12-18 (Revision 2: 2026-12-06; Revision 1: 2026-11-30, gap IDs G1–G30) |
| **Compared** | `SPECIFICATION.md` Draft 2 against the native-app hand-off [`new-docs-for-apps.md`](https://github.com/CompositeCode/interlinedlist_v2/blob/docs/api-contract-for-native-apps/new-docs-for-apps.md), the developer guides and contract sources on branch `docs/api-contract-for-native-apps` ([PR #563](https://github.com/CompositeCode/interlinedlist_v2/pull/563)), and production `https://interlinedlist.com` |
| **Cross-app tracking** | [InterlinedList_API_Feature_Gaps.md](https://github.com/CompositeCode/interlinedlist_v2/blob/docs/api-contract-for-native-apps/InterlinedList_API_Feature_Gaps.md) (il_windows items IL-W1–IL-W3) and [punch list #560](https://github.com/CompositeCode/interlinedlist_v2/issues/560) |

### Severity (as rated for il_windows)

Severity reflects the impact on the il_windows client and its milestones, not on the API in general.

| Level | Meaning |
|---|---|
| **Blocker** | An il_windows spec feature can't be built or shipped correctly without an answer or an API change |
| **High** | It can be built only with a workaround that loses parity with the website or is likely to break |
| **Medium** | A workaround exists with a noticeable cost in UX, effort or robustness |
| **Low** | Minor, cosmetic, or affects only a later milestone |

---

## 1. Summary: what's still needed

**Revision 3 (2026-12-18).** The native-app contract is deployed to production (G31 resolved), and the API team closed most of the remaining issues on 2026-12-07. Status, checked against production `openapi.json` on 2026-12-18:

| # | Gap | Status (2026-12-18) | Evidence | il_windows now (spec §) |
|---|---|---|---|---|
| G14 | No Windows push (WNS) | **Open** — Medium | [#557](https://github.com/CompositeCode/interlinedlist_v2/issues/557) open; `POST /v1/me/devices` providers are `apns`, `fcm`, `web_push` | Toasts from realtime while the app or tray icon runs (§5.4, §10.5) |
| G41 | Numbered paging and totals capped at 10,000 rows; one sort key | **Open** — Medium | `offset` max 10,000; `sort` is one key | Keyset paging past 10,000; single-key sort (§8.4, §8.5) |
| G38 | A Markdown write can overwrite live co-edits | **Open (by design)** — Medium | `PUT …/content` still checks the document `version` | Edit through Yjs; Markdown mode re-reads and warns (§5.6, §7.3) |
| G39 | Smaller known API issues | Partly open — Low | Hand-off §5 | Per item in §3 |
| G31 | Contract not deployed | **Resolved** | PR #563 merged 2026-12-06; `/v1/asyncapi.json`, `/v1/doc-schema.json` live | Client generated from production |
| G32 | In-app account deletion broken | **Resolved (per contract)** | `POST /v1/me/deletion` documented as scheduling deletion with step-up | In-app deletion with step-up (§10.2) |
| G33 | Blog announcement cross-posting ignored | **Resolved (per contract)** | `announce {text, syndication}` | Offer announcement text and cross-post targets (§7.11) |
| G16 | Bluesky and X can't be linked natively | **Resolved** | [#539](https://github.com/CompositeCode/interlinedlist_v2/issues/539) closed; `NativeLinkProvider` has `bluesky`, `twitter` | In-app linking for all five (§10.7) |
| G35 | AI results only over realtime | **Resolved** | [#537](https://github.com/CompositeCode/interlinedlist_v2/issues/537) closed; `GET /v1/ai/generations/{id}` | Poll when realtime is down (§8.2) |
| G36 | Header images never attached | **Resolved** | [#533](https://github.com/CompositeCode/interlinedlist_v2/issues/533) closed | **Upload header** shown (§10.1) |
| G20 | No member-blog `?tag=` | **Resolved** | [#545](https://github.com/CompositeCode/interlinedlist_v2/issues/545) closed; `tag` on `GET /v1/users/{id}/blog` | Server-side tag filter (§12) |
| G27 | Two-factor status and handle cooldown | **Resolved** | [#535](https://github.com/CompositeCode/interlinedlist_v2/issues/535) closed; `EmailState.mfa_enabled`, `Me.handle_change_available_at` | Shown on Account and Profile (§10.1, §10.2) |
| G40 | No test accounts | **Resolved** | [#546](https://github.com/CompositeCode/interlinedlist_v2/issues/546) closed | Use for manual testing; automated E2E uses the in-process fake API |
| G34 | No auto-thread preview | **Resolved** | [#542](https://github.com/CompositeCode/interlinedlist_v2/issues/542) closed; `POST /v1/messages:split-preview` | Composer shows "auto-threads as N parts" (§6.2) |
| G15 | No `windows` `client_kind` | **Resolved** | [#556](https://github.com/CompositeCode/interlinedlist_v2/issues/556) closed | Sends `client_kind: "windows"` (§5.2) |
| G37 | Quiet hours not enforced server-side | **Resolved** | [#534](https://github.com/CompositeCode/interlinedlist_v2/issues/534) closed | Still applied locally to app-raised toasts (§10.5) |

The detailed write-ups in §3 below are kept as written in Revision 2 for the record; where this table says **Resolved**, the table wins.

---

## 2. Status of Revision 1 gaps (G1–G30)

"Answered" means the hand-off or the developer guides now cover it, and SPECIFICATION.md Draft 2 uses the answer. Every "Answered" item still depends on **G31** (deployment) before it can be used against production.

| Gap | Revision 1 summary | Status | Where it's answered → what il_windows does now |
|---|---|---|---|
| G1 | Almost no response schemas | **Answered** | `openapi.json`: every client-facing operation declares its response; 214 `components.schemas`; stable `operationId`s; checked against real responses in CI → generate the client, no hand-written models (§2) |
| G2 | Realtime transport not documented | **Answered** | Realtime guide + `asyncapi.json`: AWS AppSync Events WebSocket, tickets, channels, wire names, events, client publish, catch-up → §5.4 rewritten |
| G3 | List schema, view and materialize bodies opaque | **Answered** | Typed in `openapi.json` (`View`, `ViewConfig`, `RuleGroup`, `postV1ListsBody_Def0`, …) → §8, §9 |
| G4 | Editor Yjs schema not published | **Answered** | Collaborative documents guide + `doc-schema.json`: root `XmlFragment "default"`, y-prosemirror, Yjs v1, nodes/marks, `schema_version` → §5.7 (editor uses the web's Tiptap extensions and checks `schema_version`) |
| G5 | Request bodies missing for account endpoints | **Answered** | Account endpoint bodies documented in `openapi.json` (strict validation of proxied bodies still tracked in [#531](https://github.com/CompositeCode/interlinedlist_v2/issues/531)) → §5.2, §10.2 |
| G6 | `If-Match`/`ETag` only in prose | **Answered** | Conventions guide; headers declared per operation; `409 version_conflict`, `428` for document content → §5.1, §7.3, §8.4 |
| G7 | Scopes not declared per operation | **Answered** | `security: [{bearer: [scopes]}]`; device tokens unscoped → §5.1, §10.8 |
| G8 | No error-code catalogue | **Answered** | Errors guide; declared 401/403/409/422/428/429 responses; `details.fields` → §5.1 |
| G9 | Rate-limit headers not documented | **Answered** | Conventions guide: classes, `RateLimit-*`, `Retry-After`, `x-rate-class` → §5.1, §14.5 |
| G10 | Pagination shape not documented | **Answered** | `{data, page: {next_cursor, has_more, total?}}` and exceptions → §5.1 (see G41 for the 10,000 cap) |
| G11 | Preference keys missing | **Answered** | `AppSettings`, `GlobalSettings` (theme/locale/timezone shared across SubstratalApps apps) → §10.4 table with keys |
| G12 | Pause, quiet hours, digest time had no endpoint | **Answered** | Settings keys `push_paused_until`, `notification_quiet_hours`, `digest_hour` → §10.5 (enforcement: G37) |
| G13 | Notification categories not enumerated | **Answered** | `NotificationCategory` with labels and defaults; `PUT` replaces the whole matrix → §10.5 |
| G14 | Push registration body; no WNS | **Partly** | Body documented (`{provider: apns\|fcm\|web_push, token, environment}`); WNS still open → **still needed** |
| G15 | No `windows` `client_kind` | **Open** | → **still needed** (low) |
| G16 | Bluesky/X native linking | **Open** | → **still needed** |
| G17 | Cross-post deletion: help vs API | **Answered** | Copies are always deleted; help corrected → §6.4 |
| G18 | No embed endpoint | **Answered** | Links guide: oEmbed `GET /oembed` and the embed snippet → §6.6 |
| G19 | Bookmark folders | **Answered (decision)** | Not a user feature; don't offer → §6.6 |
| G20 | Member blog tag filter | **Open** | → **still needed** |
| G21 | Media completion and status | **Answered** | No completion call by design; status lifecycle; `media.ready`/`media.failed` for images/videos → §5.5 |
| G22 | Async job responses | **Answered** | `Job`; `202 {export_id}`; `GET /v1/exports/{id}` / `GET /v1/imports/{id}`; `export.ready`, `import.done` → §7.10, §8.9, §10.9 |
| G23 | Checkout return path | **Not needed** | Native apps don't take payment; open `upgrade_url` from `GET /v1/me/plan` → §10.3 |
| G24 | Capability and limit keys | **Answered** | `Capabilities` (`can`, `denials` typed per action), `Limits`, `PlanStatus` → §5.3 |
| G25 | Comment `anchor` opaque | **Answered** | `CommentAnchor {quote}`, a snapshot ≤ 500 chars, never repositioned → §7.4 |
| G26 | AI `input`/result shapes | **Answered** | `AiPreview*`, `AiOutput*`, `AiEdits*`; `ai.delta/done/error/applied` → §8.2 (REST read: G35) |
| G27 | Two-factor status and handle cooldown | **Open** | → **still needed** |
| G28 | Step-up flow | **Answered** | `403 reauthentication_required` → `POST /v1/auth/reauthenticate {code \| recovery_code}`; 10-minute window; **needs two-factor** (`409 mfa_not_enabled`) → §5.1, §10.8 |
| G29 | Help vs API inconsistencies | **Answered** | Help fixed; DM delete-for-everyone is supported (offer it in M6); AI features from `GET /v1/ai/status`; preview and confirm each count as one action |
| G30 | Changelog and versioning | **Answered** | Changelog guide; additive changes within `/v1`; `/v2` for breaking changes with ≥ 12 months of `Deprecation`/`Sunset` → §1.3, §16.1 |

---

## 3. Still needed — details

### G31 — New API contract not deployed to production · Blocker (for release)

**What's missing.** The hand-off says the docs go live "once the documentation PR is merged and deployed". On 2026-12-06, PR #563 was still open, and production differed from the branch:

- `https://interlinedlist.com/v1/openapi.json` returned the old document (`components.schemas` empty).
- `/v1/asyncapi.json`, `/v1/doc-schema.json`, `/developers/conventions`, `/developers/realtime` and `/developers/native-apps` returned 404.

**Impact.** The client can be generated and built against the branch, but nothing can be verified against production. The editor `schema_version` check (§5.7) has nothing to read in production.

**Workaround.** Run the API locally from the branch for generation and contract tests. Pin the generated client to a recorded copy of the branch's `openapi.json`, `asyncapi.json` and `doc-schema.json` in `tools/contracts/`. Switch the drift job (§16.1) to production once the deploy lands.

**Ask.** Merge and deploy PR #563, and confirm when production serves all three contracts.

### G16 — Bluesky and X can't be linked from a native app · High

**Status.** Open: [#539](https://github.com/CompositeCode/interlinedlist_v2/issues/539). Native linking covers `github`, `linkedin` (personal) and `mastodon` only.

**Workaround.** **Connect** for Bluesky or X opens `https://interlinedlist.com/settings/integrations`; the app re-reads `GET /v1/integrations` when activated. Verify, make default and disconnect work in-app for all five.

### G32 — In-app account deletion is broken · High

**What's wrong.** `POST` and `DELETE /v1/me/deletion` forward to a SubstratalApps path that doesn't exist. Deletion also always needs step-up, which needs two-factor, so an account without two-factor can't delete in-app at all.

**Workaround.** Settings → Account → **Delete account** explains the consequences and opens `https://interlinedlist.com/settings/account`.

**Ask.** Fix the forwarding path, and decide whether deletion without two-factor should fall back to a password step-up. Give it an issue number.

### G14 — No Windows push (WNS) · Medium

**Status.** Open: [#557](https://github.com/CompositeCode/interlinedlist_v2/issues/557) (IL-W1). `POST /v1/me/devices` accepts `apns`, `fcm` and `web_push` only.

**Workaround.** The app doesn't register a device. Notifications appear as toasts from realtime `notification.created` while the app or its tray icon runs. Pause and quiet hours are honoured locally. Nothing arrives while the app isn't running.

**Ask.** Add a `wns` provider that registers a channel URI, and document the payload. The cross-app gap doc also asks whether a provider-less desktop registration is useful for the Sessions list (IL-L1); il_windows would use one for "this device" labelling.

### G33 — Blog announcement cross-posting is ignored · Medium

**What's wrong.** `POST /v1/documents/{id}/publish` stores only `announce.syndication`, which the scheduler ignores. Any `announce` object posts a plain "title + URL" message that isn't cross-posted.

**Workaround.** The Publish dialog offers **Post an announcement message** (sends `announce`) and hides **Cross-post the announcement to my connected accounts**.

**Ask.** Make `announce` take the same syndication shape as messages and honour it. Give it an issue number.

### G35 — AI results can only be read over realtime · Medium

**Status.** Open: [#537](https://github.com/CompositeCode/interlinedlist_v2/issues/537) (`GET /v1/ai/generations/{id}`).

**Workaround.** **Describe it (AI)** is disabled with an explanation while the socket is down. If the socket drops mid-generation, the preview is abandoned (previews are kept 24 h, but can't be fetched).

### G36 — Uploaded profile header images are never attached · Medium

**Status.** Server bug: [#533](https://github.com/CompositeCode/interlinedlist_v2/issues/533) (also adds header removal).

**Workaround.** **Upload header** is hidden behind a feature flag until fixed. Avatars work.

### G38 — A Markdown write can overwrite live co-edits · Medium

**What's wrong.** `PUT /v1/documents/{id}/content` checks the document `version`, which live Yjs edits don't change. A Markdown write can therefore replace text someone typed in the web editor after the client last read it.

**Workaround.** The app edits through Yjs whenever it can. Offline document edits are held as Yjs updates, never replayed through `PUT …/content`. Markdown mode (schema mismatch or no realtime) re-reads the Markdown right before writing and warns when others are in the document.

**Ask.** Make Markdown writes conflict-safe against live edits (for example, make `version` advance on Yjs updates, or accept the `/state` watermark in `If-Match`).

### G20 — Member blogs have no `?tag=` filter · Medium

**Status.** Open: [#545](https://github.com/CompositeCode/interlinedlist_v2/issues/545). The official blog has `?tag=`.

**Workaround.** Member blog tag pages filter the loaded pages client-side, with "load more" until enough matches are found.

### G27 — Two-factor status and handle cooldown not on `GET /v1/me` · Medium

**Status.** Open: [#535](https://github.com/CompositeCode/interlinedlist_v2/issues/535).

**Workaround.** The Account page shows two-factor as "unknown" until an action reveals it (`409 mfa_not_enabled` means off). The Profile page explains the 30-day handle rule and shows the date only after a `429` reveals it.

### G40 — No test accounts for client development · Medium

**Status.** Open: [#546](https://github.com/CompositeCode/interlinedlist_v2/issues/546).

**Workaround.** Contract and UI smoke tests run against a locally run API with seeded data. Manual testing uses a personal account. Free-plan, Standard, two-factor, restricted-standing and shared-content scenarios need dedicated accounts.

### G41 — Numbered paging and totals capped at 10,000; one sort key · Medium

**What's missing.** `GET /v1/lists/{id}/rows` takes `offset` from 0 to 10,000, and `include=total` is capped at 10,000. Lists hold up to 50,000 rows. `sort` takes a single key. There's no `group_by` with counts, so Kanban columns and calendar windows each need their own filtered request with `include=total`.

**Workaround.** The Data grid shows numbered pages up to 10,000 and continues with keyset paging past that, showing "10,000+" as the total. View sort is limited to one key, matching the API. Kanban issues one request per column.

**Ask.** Raise the caps to the 50,000-row limit, and consider `group_by` counts (already raised in the cross-app gap doc).

### G34 — No auto-thread ("N parts") preview · Low

**Status.** Open: [#542](https://github.com/CompositeCode/interlinedlist_v2/issues/542).

**Workaround.** The composer shows the tightest limit among the selected cross-post targets and warns that the message will be split into a thread there. It doesn't guess the number of parts.

### G15 — No `windows` `client_kind` · Low

**Status.** Open: [#556](https://github.com/CompositeCode/interlinedlist_v2/issues/556) (IL-W2). `device_label` is accepted but not stored either (signup side: [#532](https://github.com/CompositeCode/interlinedlist_v2/issues/532)).

**Workaround.** Send `client_kind: "desktop"` and `device_label: "<PC name> (Windows)"`. Sessions shows these as a generic desktop.

### G37 — Quiet hours aren't enforced server-side · Low (for Windows today)

**Status.** Server bug: [#534](https://github.com/CompositeCode/interlinedlist_v2/issues/534). This matters little to il_windows until WNS (G14) exists, because Windows toasts are raised by the app, which applies quiet hours itself.

### G39 — Smaller known API issues

These are from §5 of the hand-off. Each has a workaround already in the spec.

| Issue | il_windows workaround | Spec § |
|---|---|---|
| `after_id` on `POST /lists/{id}/rows` is ignored | Create, then `PUT …/position` | §8.4 |
| `PUT /lists/{id}/views/prefs` can't clear a value | No "clear default view" action | §8.5 |
| `POST /ai/confirm` with wrongly shaped `edits` creates nothing but reports `ai.applied` | Validate `edits` against the generated `AiEdits*` model; check returned IDs | §8.2 |
| `feature: alt_text` via `POST /ai/preview` always fails | Use `POST /media/{id}/alt-text:suggest` | §5.5 |
| `POST /imports` drops `options.mapping`, and importing into a list you don't own fails | Use `POST /lists/{id}/import` for existing lists | §8.2, §8.4 |
| Plain-file uploads get no `media.ready`; import uploads stay `pending` | Poll `GET /media/{id}` for files; don't wait on import uploads | §5.5, §10.9 |
| `syndication[].error_code` can be `in_progress` | Treat as pending | §6.2 |
| Search operators only apply to `type=messages` | Operators offered for messages only | §13 |
| `collaborative` and `searchable_rows` have no effect | Hidden from list settings | §8.6 |
| Web editor cursors can exhaust the 120-a-minute publish cap | Throttle awareness to ≤ 1 a second; drop refused publishes silently | §5.4, §5.7 |
| Reusing a rotated refresh token doesn't revoke the newer pair; a refresh while access has lapsed signs the device out | Serialised refresh; sign in again after renewing | §5.2 |
| Some routes accept a personal access token with any scope | None needed (the app uses device tokens) | — |
| DM attachment URLs expire after 1 hour; a malformed DM cursor can return 500 | Apply in M6 (DMs) | §17 |

---

## 4. Decisions il_windows took from the hand-off

These aren't gaps any more. They're choices recorded in SPECIFICATION.md Draft 2 because of what the API team decided:

- **Upgrading:** open `upgrade_url`; no in-app checkout (`/v1/subscribe/*` unused).
- **Bookmark folders and `org` visibility:** not offered.
- **Cross-posted copies:** always deleted with the message.
- **Step-up:** a two-factor or recovery code, not a password; actions that need it explain that two-factor must be on.
- **Theme, language and time zone:** global SubstratalApps settings, shared with other apps; the Preferences page says so.
- **Account linking return:** `interlinedlist://oauth/{provider}`, with loopback as a fallback.
- **Notification routing:** use the `route` field on messages and notifications.
- **DM delete for everyone:** supported, so it's offered when DMs ship (M6).

---

## 5. Requests from il_windows to the InterlinedList API team, in priority order

The order reflects what unblocks the il_windows milestones (M0–M5) soonest.

1. **Deploy the contract** (PR #563) — G31. Unblocks M0 verification against production.
2. **Fix account deletion** — G32. Needed for a complete Settings → Account (M4).
3. **Bluesky and X native linking** (#539) — G16 (M4).
4. **Conflict-safe Markdown writes** — G38 (M2).
5. **Blog announcement syndication** — G33 (M2).
6. **AI result REST read** (#537) — G35 (M3).
7. **Header image fix** (#533) — G36 (M4).
8. **Row paging caps and `group_by` counts** — G41 (M3).
9. **`GET /v1/me` two-factor and handle fields** (#535), **member blog `?tag=`** (#545), **test accounts** (#546) — G27, G20, G40.
10. **WNS push** (#557), **`windows` client kind** (#556), **auto-thread preview** (#542), **quiet-hours enforcement** (#534) — G14, G15, G34, G37.

---

## 6. Keeping this document current

- Gap IDs are permanent. When a gap closes, mark it **Resolved (date, API version or PR)** in §1 and §2 rather than deleting it, so references from issues and code comments stay valid.
- Workarounds in code reference the gap ID (for example `// API gap G36: header upload hidden until #533`) so they can be found and removed when the gap closes.
- The contract drift job (SPECIFICATION.md §16.1) re-checks `openapi.json`, `asyncapi.json` and `doc-schema.json`; any change triggers a review of this list.
