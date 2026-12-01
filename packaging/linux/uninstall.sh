#!/bin/sh
# Removes All2Play Audio of the current user. With --purge also its settings and log (~/.config/All2PlayAudio).
pkill -x all2play-audio 2>/dev/null || true
rm -rf "$HOME/.local/opt/all2play-audio"
rm -f "$HOME/.local/bin/all2play-audio" \
      "$HOME/.local/share/applications/all2play-audio.desktop" \
      "$HOME/.local/share/icons/hicolor/256x256/apps/all2play-audio.png" \
      "$HOME/.config/autostart/all2play-audio.desktop"
# the virtual output, in case the program did not end normally
if command -v pactl >/dev/null 2>&1; then
    pactl list short modules | awk '$2 == "module-null-sink" && /sink_name=all2play/ { print $1 }' |
        while read -r id; do pactl unload-module "$id"; done
fi
if [ "$1" = "--purge" ]; then
    rm -rf "$HOME/.config/All2PlayAudio"
fi
echo "All2Play Audio removed."
