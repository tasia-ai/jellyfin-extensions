# Tasia YouTube Browser 1.1.1

Install or update **Tasia YouTube Browser** in the [Tasia Jellyfin catalog](https://raw.githubusercontent.com/tasia-ai/jellyfin-extensions/main/repository/manifest.json). Restart Jellyfin and hard-refresh its bundled web client. Choose **▶ YouTube** on Home. Administrators can also use **Dashboard → Plugins → Tasia YouTube Browser → Open YouTube library**.

![YouTube library in Jellyfin Web](YouTube-1.1.0.jpg)

## Search and play

- Paste a YouTube watch, Shorts, live, embed or youtu.be URL into the search field. Direct playback needs no Data API key.
- For keyword searches without personal sign-in, enable **YouTube Data API v3** in [Google Cloud](https://console.cloud.google.com/apis/library/youtube.googleapis.com), create a restricted API key for that API and save it in the plugin settings. Select **Test saved API key**. Requests come from the server.
- Alternatively, users can search with their own connected account when no server key is configured. Without either method, use **Search on YouTube** and paste a video link.
- The player uses YouTube's official embed. If embedding is blocked or Google requires a login, choose **Open on YouTube**. Allow frames from www.youtube.com in your web proxy policy.

## Automatic API check

The server checks whether a test is due at startup and daily at 04:00 server time. With the plugin enabled and an API key saved, it makes one metadata request on the first due check and every 30 days after success. After failure it retries at the next check at least 24 hours later. The last result persists across restarts. A manual **Test saved API key** runs immediately and also updates the schedule.

View the last actual API response status under **Settings** or clear **Test the saved API key every 30 days** and save settings to opt out. The scheduled task can complete without a network request. This check uses no personal Google accounts and does not renew OAuth grants. It cannot guarantee that Google will leave quotas or credentials unchanged.

## Optional account linking

1. Open plugin settings using the public HTTPS address of Jellyfin. Copy the full redirect URI shown there, including any base path. Localhost is supported for testing.
2. In Google Cloud, enable YouTube Data API v3. Configure the OAuth consent screen and read-only YouTube scope. Add test users if the application is in testing.
3. Create a **Web application** OAuth client under [Google Auth Platform](https://console.cloud.google.com/auth/clients). Register the exact redirect URI from step 1. Behind a reverse proxy, preserve the public Host header.
4. Save the client ID and client secret in the plugin settings. Keep the secret on the server. An API key alone does not enable sign-in.
5. Each user selects **Connect YouTube**, grants read-only access in the Google popup and returns to Jellyfin. Use **Refresh connection** if needed. A Jellyfin profile holds one account, so use separate Jellyfin profiles for private libraries.

**Subscriptions** opens subscribed channels and their uploads. **Liked videos** and **My playlists** show the linked user's lists. **Disconnect YouTube** removes the saved tokens and requests Google revocation. Local history, favorites and bookmarks are separate. If revocation fails, remove the grant under [Google Account connections](https://myaccount.google.com/connections).

## History and privacy

**Recently opened in Jellyfin** records videos opened through this plugin, including attempts that did not play. **Search history** contains local searches. Pause history or clear either list individually. For the full account history, use the link to [YouTube history](https://www.youtube.com/feed/history). YouTube does not provide that list through its Data API.

The library runs inside Jellyfin Web. It does not create a native server library or import content into the Jellyfin catalog. Google receives search and account requests, and the browser contacts YouTube for images and playback. Treat the server data directory and backups as sensitive. The plugin stores encrypted credentials and a separate local key file under its data directory. Keep both when migrating. If credentials saved by an older version no longer work after a host change, enter them again.

[Google OAuth setup](https://developers.google.com/identity/protocols/oauth2/web-server) · [YouTube Data API history limitations](https://developers.google.com/youtube/v3/revision_history) · [YouTube embedded player](https://developers.google.com/youtube/player_parameters)
