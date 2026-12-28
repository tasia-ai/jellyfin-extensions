# Tasia YouTube Browser 1.5.1

Install or update **Tasia YouTube Browser** in the [Tasia Jellyfin catalog](https://raw.githubusercontent.com/tasia-ai/jellyfin-extensions/main/repository/manifest.json). Restart Jellyfin and hard-refresh its bundled web client. Choose **▶ YouTube** on Home. Administrators can also use **Dashboard → Plugins → Tasia YouTube Browser → Open YouTube library**.

![YouTube library in Jellyfin Web](YouTube-1.1.0.jpg)

## Odtwarzanie w 1.5.1

W Jellyfin Web otwórz szczegóły filmu z prywatnej biblioteki i wybierz czerwony przycisk **▶ YouTube** obok standardowego odtwarzania. Otwiera osadzony odtwarzacz w Jellyfin Web, jeśli autor zezwala na osadzanie. Nie wymaga aktualizacji rozszerzenia przeglądarki 1.5.0.

Standardowy przycisk odtwarzania i natywny klient Android TV nadal wymagają dostępnego MP4. Wersja 1.5.1 rozpoznaje czas ważności w sekundach, minutach i daty GMT przesyłane przez Gifted. Przy błędach sprawdź **Test video stream** w ustawieniach wtyczki. Jeśli Gifted zwraca HTTP 503 z powodu weryfikacji po stronie YouTube, odczekaj co najmniej dwie minuty lub użyj działającej własnej instancji zgodnej z API.

## Automatyczna synchronizacja od 1.5.0

[Pobierz rozszerzenie 1.5.0 i sprawdź instrukcję](../tools/YouTubeChannels/README.md). Po aktualizacji serwera zaktualizuj również rozszerzenie na komputerze. W Jellyfin Web wybierz **My channels → Pair browser**. Na karcie subskrypcji YouTube wklej jednorazowy kod do rozszerzenia. Synchronizacja działa po sparowaniu i co 12 godzin przy uruchomionej przeglądarce. Nie wymaga OAuth. Automatyczne usuwanie jest opcjonalne. **Disconnect browser** wycofuje dostęp i usuwa zsynchronizowane kanały, zachowując ręczne importy.

## OAuth i import ręczny

**Po aktualizacji** administrator otwiera ustawienia wtyczki → **Google sign-in access**, zaznacza własny profil Jellyfina oraz pozostałe osoby dopuszczone do OAuth i klika **Save Google access**. Domyślnie lista jest pusta. Zapisane połączenia są wstrzymane do czasu zaznaczenia profilu. Odznaczenie użytkownika blokuje użycie jego połączenia we wtyczce. Cofnięcie zgody w Google jest osobną czynnością. Nadal obowiązują ograniczenia projektu Google.

Każdy uprawniony do wtyczki użytkownik może otworzyć **▶ YouTube → My channels** i zaimportować kanały bez OAuth. Użyj [rozszerzenia na komputerze](../tools/YouTubeChannels/README.md), pliku subscriptions.csv z Google Takeout lub wklej linki /channel/UC… po jednym w wierszu. Pojedynczy @handle wymaga klucza API serwera. Kliknij **Import privately**. Wyszukane kanały można też dodać przyciskiem **+ My channels**.

Lista jest prywatna dla profilu Jellyfin. Import obejmuje do 2000 kanałów i plik do 2 MB. Otwieranie kanału pobiera ostatnie publiczne filmy z YouTube, z pamięcią podręczną do 10 minut. Bez włączonej synchronizacji nowe subskrypcje wymagają kolejnego importu. Historia, polubienia i prywatne playlisty nie są częścią CSV.

## Prywatna biblioteka na telefonie, Android TV i PC

1. Administrator włącza **Enable native playback with Gifted** oraz **Show personal YouTube libraries** i zapisuje ustawienia. Do wyszukiwania po słowach potrzebny jest klucz YouTube Data API v3 na serwerze lub połączone konto Google użytkownika.
2. W lupie Jellyfina wpisz **yt NASA**. Otwórz wynik w sekcji filmów i naciśnij **Odtwórz**. Możesz też wpisać **yt** i po spacji pełny link do filmu bez klucza API. Zwykłe wyszukiwania globalne bez prefiksu pozostają w Jellyfinie.
3. Serce zapisuje film w **YouTube → Moje filmy** na Twoim koncie. Jeśli istnieje już wspólna biblioteka YouTube, prywatny kafelek ma nazwę **Moje YouTube**.
4. Jeśli administrator zezwolił na OAuth, połącz swoje konto Google w panelu **▶ YouTube** w Jellyfin Web. Na urządzeniach zalogowanych do tego samego konta Jellyfin otwórz **Subskrypcje Google → kanał**, **Playlisty** lub **Polubione na YouTube**.

![Widok poprzedniej wersji 1.3.0](YouTube-Personal-1.3.0.jpg)

Personal views use authenticated virtual items and direct MP4 playback without transcoding. They require playback permission, a profile without a parental rating ceiling and access to the plugin. Shared library permissions are separate. After a server restart or an expired item, reopen the folder or repeat the search to refresh the item. Saved IDs persist. The web panel still has a separate embedded player. Use the Jellyfin magnifying glass to play in the native player.

## Optional shared library for Android, Android TV and desktop

This optional feature is off by default. It creates a shared Jellyfin Home Videos library named **YouTube** for public videos that you are authorized to stream. Each entry is a local .strm shortcut. The original video stays remote. Normal library access permissions apply, including accounts with access to all folders. Check those permissions before publishing content. The separate web account interface remains personal.

1. In Dashboard → Plugins → Tasia YouTube Browser, enable **Enable native playback with Gifted**, choose a quality and click **Save playback settings**.
2. Enter a public video URL and a title. Use **Test video stream** to check the MP4 header and byte range support. The Google API key test is separate.
3. Click **Add to shared YouTube library**. Alternatively, administrators can use **+ Shared** on a video in the web search panel. Adding the first entry creates the library. Each new entry queues a library scan. An existing unrelated library named YouTube will never be overwritten.
4. After the scan, open **My Media → YouTube** in Jellyfin and play the title. Ordinary search covers indexed titles. Use the yt prefix for online search. Private histories and subscriptions are never published automatically.

![Settings tested with a local MP4 fixture](YouTube-Native-1.2.0.jpg)

### Provider and troubleshooting

Jellyfin sends the selected URL and preferred quality to [Gifted](https://yt.gifted.co.ke/) for tests and playback, including media probes. Google credentials are not forwarded. Expiring URLs are held in memory and renewed on demand. A 410 response triggers one refresh. A 429 or 503 during resolution pauses new requests for two minutes. Public providers can be unavailable, including when YouTube requests additional verification. The live provider returned 503 during release testing. A local compatible test service verified playback and byte ranges in Jellyfin Web. Android devices have not been tested.

A compatible self-hosted service can be selected with the Jellyfin server environment variable TASIA_YT_ORIGIN, using an HTTPS origin without a path. Restart Jellyfin after changing it. The provider must return same-origin MP4 links. The server must have local HTTP access to its own 127.0.0.1 address. Re-add shortcuts after a Jellyfin HTTP port or base path change. Keep shortcut URLs private. Disabling native playback stops access through the plugin and leaves existing library records in place.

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
5. In **Google sign-in access**, select authorized Jellyfin profiles and save. Each selected user chooses **Connect YouTube**, grants read-only access in the Google popup and returns to Jellyfin. Use **Refresh connection** if needed. A Jellyfin profile holds one account, so use separate Jellyfin profiles for private libraries.

**Google subscriptions** opens subscribed channels and their uploads. **Liked videos** and **My playlists** show the linked user's lists. **Disconnect YouTube** removes the saved tokens and requests Google revocation. Local history, favorites and bookmarks are separate. If revocation fails, remove the grant under [Google Account connections](https://myaccount.google.com/connections).

## History and privacy

**Recently opened in Jellyfin** records videos opened through this plugin, including attempts that did not play. **Search history** contains local searches. Pause history or clear either list individually. For the full account history, use the link to [YouTube history](https://www.youtube.com/feed/history). YouTube does not provide that list through its Data API.

The personal account panel runs inside Jellyfin Web. Only explicitly published videos appear in the shared library. Google receives search and account requests, and the browser contacts YouTube for images and playback. Treat the server data directory and backups as sensitive. The plugin stores encrypted credentials and a separate local key file under its data directory. Keep both when migrating. If credentials saved by an older version no longer work after a host change, enter them again.

[Google OAuth setup](https://developers.google.com/identity/protocols/oauth2/web-server) · [YouTube Data API history limitations](https://developers.google.com/youtube/v3/revision_history) · [YouTube embedded player](https://developers.google.com/youtube/player_parameters)
