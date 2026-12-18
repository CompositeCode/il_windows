# InterlinedList for Windows

A native Windows desktop client for [InterlinedList](https://interlinedlist.com), built with WinUI 3 and .NET 10, and installed with a standard MSI.

It covers InterlinedList's three core features, **Messages**, **Documents** and **Lists**, with the same create, edit and delete capabilities as the website, plus a read-only **Blog** reader, notifications, search, profiles, sharing and the full **Settings** area.

- Specification: [SPECIFICATION.md](SPECIFICATION.md)
- API gaps, from this project's perspective: [gaps.md](gaps.md)

## Layout

| Path | What it is |
|---|---|
| `src/InterlinedList.Core` | Models generated from the API contract, plus pure logic (links, gating, list rules and field values) |
| `src/InterlinedList.Api` | HTTP client: device tokens with serialised refresh, error envelope, ETags, idempotency; one client per feature |
| `src/InterlinedList.Realtime` | AWS AppSync Events client: tickets, wire names, reconnect, catch-up, client publish |
| `src/InterlinedList.Data` | Per-account SQLite cache and offline outbox |
| `src/InterlinedList.Presentation` | View models for every page (cross-platform, so they're tested end to end) |
| `src/InterlinedList.App` | The WinUI 3 app (unpackaged, self-contained) |
| `src/InterlinedList.Editor` | Collaborative document editor (Tiptap + Yjs) hosted in WebView2 |
| `src/InterlinedList.Installer` | WiX MSI (x64, ARM64) and the setup bundle that adds WebView2 when missing |
| `tests/InterlinedList.FakeServer` | An in-process fake InterlinedList API with a fake AppSync realtime socket |
| `tests/InterlinedList.E2E` | End-to-end tests: real view models against the fake API over real HTTP and WebSockets |
| `tests/InterlinedList.{Core,Api,Realtime,Data}.Tests` | Unit tests |
| `tests/InterlinedList.UiTests` | FlaUI tests that drive the installed app (Windows only) |
| `tools/contracts` | Snapshots of the published `openapi.json`, `asyncapi.json` and `doc-schema.json` |
| `tools/gen_models.py` | Regenerates `Core/Models/Generated/Models.g.cs` from `tools/contracts/openapi.json` |

## Building and testing

Requires the .NET 10 SDK and Node.js 22+. The app and installer build only on Windows; everything else builds anywhere.

```sh
# Tests (any OS)
dotnet test --project tests/InterlinedList.E2E
dotnet test --project tests/InterlinedList.Core.Tests   # also Api, Realtime, Data

# Editor bundle
cd src/InterlinedList.Editor && npm ci && npm test && npm run build

# App (Windows)
dotnet publish src/InterlinedList.App/InterlinedList.App.csproj -c Release -p:Platform=x64 -o artifacts/app-x64
```

Building the MSI is described in [src/InterlinedList.Installer/README.md](src/InterlinedList.Installer/README.md).

To run the app against the fake API: `dotnet run --project tests/InterlinedList.FakeServer.Host -- --port 5199`, then start the app with `IL_TEST_MODE=1` and `IL_API_BASE_URL=http://127.0.0.1:5199/`. Sign in as `ada@example.com` / `correct horse battery`.

## Continuous integration

`.github/workflows/build.yml` runs on every push:

- **Linux:** every cross-platform test project.
- **Windows:** builds and publishes the app for x64 and ARM64, builds the MSIs and the setup bundle.
- **Install smoke test:** installs the x64 MSI per-machine, launches the app, runs the UI tests against it, uninstalls and checks that everything was removed. It then repeats the install and uninstall per-user.

`release.yml` builds a signed release for `v*` tags, and `contract-drift.yml` checks the published API contract weekly.
