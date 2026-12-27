# Tasia Library Groups 1.0.1

Organize existing Jellyfin libraries into clickable groups on the **My Media** row in Jellyfin Web. Open a group, follow its subgroups, or use **All groups** to return. Ungrouped libraries stay on the main row.

![Polish Jellyfin Web Home with group shortcuts and My Media](Library-Groups-PL.jpg)

On Home, group shortcuts replace matching primary links in the modern desktop toolbar. Favorites, More and other pages keep their native navigation. The My Media heading stays in your chosen language.

After updating, restart Jellyfin and hard-refresh the browser. Check the settings status for **Web script 1.0.1 loaded** and the number of assigned libraries. If the count is zero or no assigned libraries are visible to your account, Jellyfin keeps the original row. AIO Adult matches the AIO prefix. Move it manually to For Older if desired.

## Set up

1. Use the [Tasia plugin repository](https://raw.githubusercontent.com/tasia-ai/jellyfin-extensions/main/repository/manifest.json) in Dashboard → Plugins → Repositories. Skip this step if you already use it for WebDAV.
2. Install **Tasia Library Groups** from the catalog, restart Jellyfin and reload the bundled web client. This plugin targets Jellyfin 12.4.0.
3. Open its settings under Dashboard → Plugins. Select **Create starter groups** and review the matches. This action only assigns unassigned libraries whose names start with the listed words. Run it again to pick up newly added libraries.
4. Choose **Enable groups** and **Save layout**, then return home.

| Group | Matched prefixes | Examples |
|---|---|---|
| AIO | AIO | AIO Series, AIO Movies |
| Marty | Marty | Marty Series, Marty Movies |
| For Older | For Older, Older | Older Movies |

![Group editor](Library-Groups-Editor.jpg)

Use **+ Subgroup** to nest a group. Drag libraries onto a group or select them from its list. Each library belongs to one group. Use arrows to change order. You can rename groups, choose an emoji and color, or upload a cover. Empty groups disappear from Home.

## Access and compatibility

**Set content permissions in Dashboard → Users → Access.** Disable access to all libraries for restricted accounts and grant only the libraries they may use. The For Older starter tile initially appears only for its creator. Group visibility applies to descendants and controls navigation only. A user with library access can still see an individual library outside a hidden group, including in search and other clients.

The plugin uses the original library links. It does not move files, start scans, edit installed web files, or depend on WebDAV. It adds a script to the bundled web entry page at request time. Native apps, separately hosted web clients and other home sections keep their normal layout. If groups are missing, check that My Media is enabled and reload the web page without cache.

To restore the standard row, clear **Enable groups** and save. The layout stays in TasiaLibraryGroups.json in the plugin configuration directory.
