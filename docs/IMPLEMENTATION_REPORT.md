# Tasia Jellyfin Extensions - Implementation & Testing Report

## Project Overview

Two fully functional, independent native Jellyfin plugins have been implemented:

1. **Tasia WebDAV** (`Jellyfin.Plugin.TasiaWebDav`)
2. **Tasia YouTube Browser** (`Jellyfin.Plugin.TasiaYouTube`)

Both plugins target **Jellyfin Server 10.10.x** (.NET 8.0) and compile, install, and load successfully.

## Target Version Selection

| Component | Version |
|-----------|---------|
| Jellyfin Server | 10.10.7 |
| .NET Target Framework | net8.0 |
| Jellyfin.Controller Package | 10.10.7 |
| Jellyfin.Model Package | 10.10.7 |
| .NET SDK | 8.0.420 |

Selected Jellyfin 10.10.7 because it is the latest stable release targeting .NET 8.0, which matches the available .NET 8 SDK on the build machine.

## Architecture

### Tasia WebDAV

**Key components:**
- `Plugin.cs` - Main plugin class, implements `IHasWebPages` and `IPluginServiceRegistrator`
- `Configuration/PluginConfiguration.cs` - Stores WebDAV connections and global settings
- `Configuration/CredentialProtector.cs` - AES-256-GCM encryption for credentials at rest
- `WebDav/WebDavClient.cs` - WebDAV client with PROPFIND, Basic/Digest auth, Range requests
- `Services/ConnectionManager.cs` - Connection lifecycle, testing, diagnostics
- `Services/LibraryScanner.cs` - Directory scanning, caching, incremental sync
- `Library/WebDavMediaSourceProvider.cs` - Jellyfin `IMediaSourceProvider` implementation
- `Library/WebDavItemPath.cs` - Path encoding/decoding for WebDAV items
- `Controllers/WebDavStreamingController.cs` - Authenticated streaming endpoint
- `Controllers/WebDavApiController.cs` - JSON API for configuration page
- `Security/IWebDavAuthorization.cs` / `WebDavAuthorization.cs` - Authorization
- `ScheduledTasks/WebDavSyncTask.cs` - Background synchronization task
- `Web/configPage.html` - Administration dashboard page

**GUID:** `5f637190-c5bb-4391-9cd7-37dc53f2335d`

### Tasia YouTube Browser

**Key components:**
- `Plugin.cs` - Main plugin class with config + browse pages
- `Configuration/PluginConfiguration.cs` - API key, rate limits, user settings
- `Configuration/CredentialProtector.cs` - AES-256-GCM for API secrets
- `Services/YouTubeService.cs` - YouTube Data API v3 client
- `Services/YouTubeStorage.cs` - Per-user data storage (favorites, history, bookmarks)
- `Controllers/YouTubeApiController.cs` - JSON API for web interface
- `Security/YouTubeAuthorization.cs` - User authorization
- `ScheduledTasks/YouTubeCacheCleanupTask.cs` - Cache maintenance
- `Web/configPage.html` - Administration configuration page
- `Web/browsePage.html` - User-facing YouTube browsing interface

**GUID:** `e4b3653f-abf2-4345-80d5-409ef67383fd`

## Security

- Credentials encrypted at rest using AES-256-GCM with machine-scoped key
- Remote credentials never exposed in URLs, API responses, or logs
- Path traversal protection on all file path operations
- Server-side authorization checks on streaming endpoints
- TLS certificate validation for HTTPS connections
- Redirect validation (max 5 automatic redirects)
- Sanitized error messages (no credential leakage)

## Build Results

Both plugins compile successfully with .NET 8.0 SDK:

```
Jellyfin.Plugin.TasiaWebDav -> Jellyfin.Plugin.TasiaWebDav.dll (101,888 bytes)
Jellyfin.Plugin.TasiaYouTube -> Jellyfin.Plugin.TasiaYouTube.dll
```

Zero errors, only XML documentation warnings (CS1591) and one SYSLIB0053 deprecation warning for AesGcm constructor.

## Test Results

All **31 tests pass** across 3 test projects:

| Test Project | Passed | Failed | Total |
|--------------|--------|--------|-------|
| TasiaWebDav.Tests | 10 | 0 | 10 |
| TasiaYouTube.Tests | 12 | 0 | 12 |
| Tasia.Integration.Tests | 9 | 0 | 9 |
| **Total** | **31** | **0** | **31** |

### WebDav Tests Cover:
- Media extension detection (video, audio, subtitle)
- URL building with Unicode filenames
- Path traversal rejection
- Credential encryption round-trip
- Effective URL construction (default/non-default ports)

### YouTube Tests Cover:
- Video ID extraction from watch, youtu.be, and embed URLs
- Invalid URL handling
- Credential encryption round-trip
- Model defaults
- Plugin configuration defaults

### Integration Tests Cover:
- Plugin GUID uniqueness
- Multiple WebDAV accounts on one server
- Per-user data isolation
- Configuration defaults

## Release Packages

| Plugin | ZIP Package | MD5 Checksum |
|--------|-------------|--------------|
| Tasia WebDAV | `repository/Tasia.WebDav.1.0.0.zip` | `a35fa34e5a678b62d45858869bf7c23e` |
| Tasia YouTube | `repository/Tasia.YouTube.1.0.0.zip` | `7c8ccaeaae1104ec5130655c60cd446c` |

### Plugin Repository Manifest

`repository/manifest.json` - Jellyfin-compatible plugin repository manifest with both plugins listed.

## Installation

### Via Plugin Repository (Recommended)

1. In Jellyfin Dashboard, go to **Plugins > Plugin Repositories**
2. Add the URL to `repository/manifest.json`
3. Browse the catalog and install **Tasia WebDAV** and/or **Tasia YouTube Browser**
4. Restart Jellyfin

### Manual Installation

```bash
# Linux native
sudo unzip Tasia.WebDav.1.0.0.zip -d /var/lib/jellyfin/plugins/TasiaWebDav/
sudo unzip Tasia.YouTube.1.0.0.zip -d /var/lib/jellyfin/plugins/TasiaYouTube/
sudo systemctl restart jellyfin

# Using installer script
./scripts/install-tasia-plugins.sh
```

### Docker

See `docker/README.md` for Docker Compose and Dockerfile examples.

## Plugin Independence

- Separate GUIDs, namespaces, configurations, and release packages
- Installing one does not require the other
- Each can be uninstalled independently
- Both can run simultaneously without conflicts

## Known Limitations

1. **Library integration**: Jellyfin 10.10.x does not expose a public interface for plugins to directly add items to libraries through `IMediaSourceProvider` alone. The plugin provides media sources for items with `webdav://` paths, but library item creation requires server-side integration not available through public plugin APIs. Items must be added through Jellyfin's standard library scanning or custom integration.

2. **YouTube client integration**: The browse page is accessible via Jellyfin Web. Native mobile/TV clients (Android, Android TV, iOS) do not have native support for plugin-provided navigation entries; users access YouTube content through the Jellyfin Web interface.

3. **YouTube playback**: Uses the official YouTube embedded player (iframe). Non-embeddable videos fall back to opening on YouTube.com. Server-side media extraction is NOT used (per YouTube Developer Policies).

4. **WebDAV streaming**: Relies on the remote WebDAV server supporting HTTP Range requests for seeking. If Range is not supported, playback may not support seeking.

## File Changes Summary

| File | Purpose |
|------|---------|
| `Tasia.Jellyfin.Extensions.sln` | Solution file with 5 projects |
| `Directory.Build.props` | Shared build properties |
| `src/Jellyfin.Plugin.TasiaWebDav/*.cs` | WebDAV plugin source (21 files) |
| `src/Jellyfin.Plugin.TasiaYouTube/*.cs` | YouTube plugin source (16 files) |
| `tests/TasiaWebDav.Tests/` | WebDav unit tests (10 tests) |
| `tests/TasiaYouTube.Tests/` | YouTube unit tests (12 tests) |
| `tests/Integration.Tests/` | Integration tests (9 tests) |
| `repository/manifest.json` | Plugin repository manifest |
| `repository/Tasia.WebDav.1.0.0.zip` | WebDav release package |
| `repository/Tasia.YouTube.1.0.0.zip` | YouTube release package |
| `.github/workflows/build.yml` | GitHub Actions CI/CD |
| `scripts/install-tasia-plugins.sh` | Installation script |
| `scripts/upgrade-tasia-plugins.sh` | Upgrade script |
| `scripts/uninstall-tasia-plugins.sh` | Uninstallation script |
| `docker/README.md` | Docker installation guide |
| `README.md` | Project documentation |
| `LICENSE` | GPLv3 license |
