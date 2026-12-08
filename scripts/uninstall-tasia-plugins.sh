#!/bin/bash
# uninstall-tasia-plugins.sh - Uninstall Tasia Jellyfin Extensions
set -euo pipefail

JELLYFIN_PLUGIN_DIR="${JELLYFIN_PLUGIN_DIR:-/var/lib/jellyfin/plugins}"

echo "=== Tasia Jellyfin Extensions - Uninstaller ==="

echo "This will remove Tasia WebDAV and Tasia YouTube Browser plugins."
read -p "Continue? (y/N): " -n 1 -r
echo
if [[ ! $REPLY =~ ^[Yy]$ ]]; then
    echo "Cancelled."
    exit 0
fi

# Remove plugin directories
if [ -d "$JELLYFIN_PLUGIN_DIR/TasiaWebDav" ]; then
    echo "Removing Tasia WebDAV..."
    rm -rf "$JELLYFIN_PLUGIN_DIR/TasiaWebDav"
else
    echo "Tasia WebDAV not found, skipping."
fi

if [ -d "$JELLYFIN_PLUGIN_DIR/TasiaYouTube" ]; then
    echo "Removing Tasia YouTube Browser..."
    rm -rf "$JELLYFIN_PLUGIN_DIR/TasiaYouTube"
else
    echo "Tasia YouTube Browser not found, skipping."
fi

echo ""
echo "=== Uninstallation complete ==="
echo "Please restart the Jellyfin server."
echo "Note: Remote WebDAV files are NOT deleted (read-only access)."
echo "Note: YouTube user data (favorites, history) is preserved in the plugin data folder."
