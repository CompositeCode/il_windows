# InterlinedList for Windows

A native Windows desktop client for [InterlinedList](https://interlinedlist.com), built with WinUI 3 and .NET, and distributed as a standard MSI installer.

The app covers InterlinedList's three core features, **Messages**, **Documents** and **Lists**, with the same create, edit and delete capabilities as the website. It also includes a read-only **Blog** reader and the full **Settings** area.

## Status

Planning. The full product and technical specification is in [SPECIFICATION.md](SPECIFICATION.md).

## Planned stack

- .NET 10, C#, WinUI 3 (Windows App SDK, unpackaged, self-contained)
- MVVM with CommunityToolkit.Mvvm
- WebView2 + Yjs for the collaborative Markdown document editor
- SQLite local cache and offline outbox
- WiX Toolset v6 MSI installer (x64 and ARM64)

## References

- InterlinedList Help Center: https://interlinedlist.com/help
- API reference: https://interlinedlist.com/developers
- OpenAPI document: https://interlinedlist.com/v1/openapi.json
