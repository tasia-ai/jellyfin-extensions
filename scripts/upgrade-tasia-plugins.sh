#!/bin/bash
# upgrade-tasia-plugins.sh - Upgrade Tasia Jellyfin Extensions
set -euo pipefail

JELLYFIN_PLUGIN_DIR="${JELLYFIN_PLUGIN_DIR:-/var/lib/jellyfin/plugins}"
WEBDAV_ZIP="${1:-./repository/Tasia.WebDav.1.0.0.zip}"
YOUTUBE_ZIP="${2:-./repository/Tasia.YouTube.1.0.0.zip}"

echo "=== Tasia Jellyfin Extensions - Upgrader ==="

# Backup existing plugins
BACKUP_DIR="$JELLYFIN_PLUGIN_DIR/.backup-tasia-$(date +%Y%m%d%H%M%S)"
mkdir -p "$BACKUP_DIR"

if [ -d "$JELLYFIN_PLUGIN_DIR/TasiaWebDav" ]; then
    cp -r "$JELLYFIN_PLUGIN_DIR/TasiaWebDav" "$BACKUP_DIR/"
fi
if [ -d "$JELLYFIN_PLUGIN_DIR/TasiaYouTube" ]; then
    cp -r "$JELLYFIN_PLUGIN_DIR/TasiaYouTube" "$BACKUP_DIR/"
fi

echo "Backup created at: $BACKUP_DIR"

# Remove old plugin files
rm -rf "$JELLYFIN_PLUGIN_DIR/TasiaWebDav"
rm -rf "$JELLYFIN_PLUGIN_DIR/TasiaYouTube"

# Install new versions
mkdir -p "$JELLYFIN_PLUGIN_DIR/TasiaWebDav"
mkdir -p "$JELLYFIN_PLUGIN_DIR/TasiaYouTube"

unzip -o "$WEBDAV_ZIP" -d "$JELLYFIN_PLUGIN_DIR/TasiaWebDav/"
unzip -o "$YOUTUBE_ZIP" -d "$JELLYFIN_PLUGIN_DIR/TasiaYouTube/"

echo ""
echo "=== Upgrade complete ==="
echo "Please restart the Jellyfin server."
echo "Backup available at: $BACKUP_DIR"
