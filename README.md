# InterlinedList for Windows

A native Windows desktop client for [InterlinedList](https://interlinedlist.com), built with WinUI 3 and .NET, and distributed as a standard MSI installer.

The app covers InterlinedList's three core features, **Messages**, **Documents** and **Lists**, with the same create, edit and delete capabilities as the website. It also includes a read-only **Blog** reader and the full **Settings** area.

## Status

Planning. The full product and technical specification is in [SPECIFICATION.md](SPECIFICATION.md) (Draft 2, updated for the native-app API contract). Remaining API gaps, from this project's perspective, are tracked in [gaps.md](gaps.md).

## Planned stack

- .NET 10, C#, WinUI 3 (Windows App SDK, unpackaged, self-contained)
- MVVM with CommunityToolkit.Mvvm
- WebView2 + Yjs for the collaborative Markdown document editor
- AWS AppSync Events realtime (per the InterlinedList AsyncAPI contract)
- SQLite local cache and offline outbox
- WiX Toolset v6 MSI installer (x64 and ARM64)

## References

- InterlinedList Help Center: https://interlinedlist.com/help
- API reference: https://interlinedlist.com/developers
- OpenAPI document: https://interlinedlist.com/v1/openapi.json
- AsyncAPI (realtime) and editor schema: https://interlinedlist.com/v1/asyncapi.json, https://interlinedlist.com/v1/doc-schema.json (live once interlinedlist_v2 PR #563 deploys)
- Native-app hand-off: https://github.com/CompositeCode/interlinedlist_v2/blob/docs/api-contract-for-native-apps/new-docs-for-apps.md
