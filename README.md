# Tasia Jellyfin Extensions

Three independent Jellyfin plugins

1. **Tasia WebDAV** - Native WebDAV client plugin for accessing media on remote WebDAV servers
2. **Tasia YouTube Browser** - YouTube media discovery and browsing integration
3. **[Tasia Library Groups](docs/Library-Groups.md)** - Nested My Media groups in Jellyfin Web

**[Download the YouTube Channels add-on for Chrome and Edge (1.5.0 ZIP)](https://raw.githubusercontent.com/tasia-ai/jellyfin-extensions/main/repository/Tasia.YouTube.Channels.1.5.0.zip)** · [Installation and automatic sync](#youtube-channels-browser-add-on)

![My Media groups](docs/Library-Groups.jpg)

## Repository Structure

```
Tasia.Jellyfin.Extensions/
├── Tasia.Jellyfin.Extensions.sln
├── Directory.Build.props
├── src/
│   ├── Jellyfin.Plugin.TasiaGroups/      # My Media groups
│   ├── Jellyfin.Plugin.TasiaWebDav/     # WebDAV client plugin
│   │   ├── Configuration/
│   │   ├── Controllers/
│   │   ├── Library/
│   │   ├── Models/
│   │   ├── ScheduledTasks/
│   │   ├── Security/
│   │   ├── Services/
│   │   ├── Web/
│   │   └── WebDav/
│   └── Jellyfin.Plugin.TasiaYouTube/     # YouTube Browser plugin
│       ├── Configuration/
│       ├── Controllers/
│       ├── Models/
│       ├── ScheduledTasks/
│       ├── Security/
│       ├── Services/
│       ├── Storage/
│       └── Web/
├── tools/YouTubeChannels/               # Chrome and Edge browser add-on
├── tests/
│   ├── TasiaGroups.Tests/
│   ├── TasiaWebDav.Tests/
│   ├── TasiaYouTube.Tests/
│   └── Integration.Tests/
├── docker/
├── scripts/
├── docs/
├── repository/
│   ├── manifest.json
│   ├── Tasia.WebDav.1.0.0.zip
│   └── Tasia.YouTube.1.5.0.zip
├── .github/workflows/
├── README.md
└── LICENSE
```

## Target Jellyfin Version

- **Jellyfin Server**: 12.x (net10.0)
- **Packages**: Jellyfin.Controller 12.4.0, Jellyfin.Model 12.4.0
- **Target Framework**: .NET 10.0

## Building

### Prerequisites

- .NET 8.0 SDK

### Build both plugins

```bash
cd /home/marty/jelly/Tasia.Jellyfin.Extensions
dotnet build Tasia.Jellyfin.Extensions.sln -c Release
```

### Publish individual plugins

```bash
dotnet publish src/Jellyfin.Plugin.TasiaWebDav/Jellyfin.Plugin.TasiaWebDav.csproj -c Release -o ./publish/webdav
dotnet publish src/Jellyfin.Plugin.TasiaYouTube/Jellyfin.Plugin.TasiaYouTube.csproj -c Release -o ./publish/youtube
```

## Installation

### Manual Installation

1. Download the ZIP package from the [repository](repository/manifest.json) or GitHub Releases.
2. Extract the contents to your Jellyfin plugins folder:
   - **Linux**: `/var/lib/jellyfin/plugins/TasiaWebDav/` and `/var/lib/jellyfin/plugins/TasiaYouTube/`
   - **Docker**: `/config/plugins/TasiaWebDav/` and `/config/plugins/TasiaYouTube/`
   - **Windows**: `%LOCALAPPDATA%\Jellyfin\Plugins\TasiaWebDav\` and `%LOCALAPPDATA%\Jellyfin\Plugins\TasiaYouTube\`
3. Restart the Jellyfin server.

### Plugin Repository Installation

1. In Jellyfin Dashboard, go to **Plugins** > **Plugin Repositories**.
2. Add the repository URL:
   `https://raw.githubusercontent.com/tasia-ai/jellyfin-extensions/main/repository/manifest.json`
3. Browse the plugin catalog and install **Tasia WebDAV** and/or **Tasia YouTube Browser**.
4. Restart the Jellyfin server.

### Docker Installation

```bash
# Add to your docker-compose.yml jellyfin service volumes:
volumes:
  - ./repository/Tasia.WebDav.1.0.0.zip:/tmp/Tasia.WebDav.1.0.0.zip
  - ./repository/Tasia.YouTube.1.5.0.zip:/tmp/Tasia.YouTube.1.5.0.zip

# Then in the container, extract to the plugins folder:
# unzip /tmp/Tasia.WebDav.1.0.0.zip -d /config/plugins/TasiaWebDav/
# unzip /tmp/Tasia.YouTube.1.5.0.zip -d /config/plugins/TasiaYouTube/
```

## Configuration

### Tasia WebDAV

1. Go to Jellyfin Dashboard > **Tasia WebDAV** configuration page.
2. Add WebDAV connections (server URL, credentials, auth type).
3. Test each connection.
4. Create libraries pointing to WebDAV paths (e.g., `webdav://{connection-id}/movies/`).
5. Configure background synchronization.

### Tasia YouTube Browser

Open **▶ YouTube** on Jellyfin Web Home. Paste a video link, configure an API key for search or connect a personal Google account for subscriptions, liked videos and playlists.

[Setup, account linking and history](docs/YouTube.md)

### YouTube Channels browser add-on

[Download the add-on ZIP](https://raw.githubusercontent.com/tasia-ai/jellyfin-extensions/main/repository/Tasia.YouTube.Channels.1.5.0.zip) · [Source and Polish instructions](tools/YouTubeChannels/README.md)

Sync your YouTube subscriptions to **My channels** on your own Jellyfin profile without importing CSV files each time. Install **Tasia YouTube Browser 1.5.0** on the server first. Install and update the browser add-on separately on a desktop computer.

1. Extract the add-on ZIP. Open `chrome://extensions` in Chrome or `edge://extensions` in Edge. Enable **Developer mode**, choose **Load unpacked** and select the folder containing `manifest.json`.
2. Sign in to Jellyfin Web over HTTPS. Open **▶ YouTube → My channels → Pair browser**. Copy the private, single-use code. It expires after 10 minutes.
3. Open [YouTube subscriptions](https://www.youtube.com/feed/channels) in the same browser profile. Check the YouTube account, open the add-on, paste the code and select **Połącz i synchronizuj**. Check the server address before confirming.
4. Reopen **My channels** in Jellyfin Web. With personal libraries and native playback enabled, the same channels appear under **YouTube → Moje kanały** on your phone and TV.

The add-on syncs immediately and every 12 hours while the browser is running. It opens a temporary YouTube tab and sends channel names and IDs to your paired Jellyfin server. YouTube login cookies stay in the browser. Use a separate browser profile per person. Pairing another browser replaces the previous pairing.

By default, sync adds channels and updates names. Optional removal requires two complete scans at least six hours apart. **Disconnect browser** in Jellyfin revokes access and clears synced channels. Manual imports remain.

## Plugin Independence

Each plugin can be installed independently.
- Installing one does not require the other.
- Each has its own GUID, namespace, configuration, and release package.
- Each can be uninstalled independently without affecting the other.

## License

GPLv3 (due to linking against Jellyfin's GPLv3-licensed libraries).
