#!/bin/bash
# install-tasia-plugins.sh - Manual installation script for Tasia Jellyfin Extensions
set -euo pipefail

JELLYFIN_PLUGIN_DIR="${JELLYFIN_PLUGIN_DIR:-/var/lib/jellyfin/plugins}"
WEBDAV_ZIP="${1:-./repository/Tasia.WebDav.1.0.0.zip}"
YOUTUBE_ZIP="${2:-./repository/Tasia.YouTube.1.0.0.zip}"

echo "=== Tasia Jellyfin Extensions - Installer ==="

# Check for ZIP files
if [ ! -f "$WEBDAV_ZIP" ]; then
    echo "ERROR: WebDAV ZIP not found: $WEBDAV_ZIP"
    exit 1
fi
if [ ! -f "$YOUTUBE_ZIP" ]; then
    echo "ERROR: YouTube ZIP not found: $YOUTUBE_ZIP"
    exit 1
fi

# Create plugin directories
mkdir -p "$JELLYFIN_PLUGIN_DIR/TasiaWebDav"
mkdir -p "$JELLYFIN_PLUGIN_DIR/TasiaYouTube"

# Extract WebDAV plugin
echo "Installing Tasia WebDAV..."
unzip -o "$WEBDAV_ZIP" -d "$JELLYFIN_PLUGIN_DIR/TasiaWebDav/"

# Extract YouTube plugin
echo "Installing Tasia YouTube Browser..."
unzip -o "$YOUTUBE_ZIP" -d "$JELLYFIN_PLUGIN_DIR/TasiaYouTube/"

echo ""
echo "=== Installation complete ==="
echo "Please restart the Jellyfin server to load the plugins."
echo ""
echo "WebDAV plugin: $JELLYFIN_PLUGIN_DIR/TasiaWebDav/"
echo "YouTube plugin: $JELLYFIN_PLUGIN_DIR/TasiaYouTube/"
