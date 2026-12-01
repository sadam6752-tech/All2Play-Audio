#!/bin/sh
# Installs All2Play Audio for the current user (no root needed):
#   program     ~/.local/opt/all2play-audio
#   menu entry  ~/.local/share/applications/all2play-audio.desktop
# Usage: sh install.sh
set -e
here="$(cd "$(dirname "$0")" && pwd)"
dest="$HOME/.local/opt/all2play-audio"
icons="$HOME/.local/share/icons/hicolor/256x256/apps"
apps="$HOME/.local/share/applications"

# a running copy is asked to end (it puts the sound outputs back), and waited for up to 5 s
if pkill -x all2play-audio 2>/dev/null; then
    for i in 1 2 3 4 5 6 7 8 9 10; do
        pgrep -x all2play-audio >/dev/null 2>&1 || break
        sleep 0.5
    done
    pkill -9 -x all2play-audio 2>/dev/null || true
fi
mkdir -p "$dest" "$icons" "$apps" "$HOME/.local/bin"

# copy beside it and rename: works even while the old file is still in use ("Text file busy")
cp "$here/all2play-audio" "$dest/all2play-audio.new"
chmod 755 "$dest/all2play-audio.new"
mv -f "$dest/all2play-audio.new" "$dest/all2play-audio"
for f in README.md README.ru.md LICENSE THIRD-PARTY-NOTICES.md uninstall.sh; do
    [ -f "$here/$f" ] && cp "$here/$f" "$dest/"
done
cp "$here/all2play-audio.png" "$icons/all2play-audio.png"
ln -sf "$dest/all2play-audio" "$HOME/.local/bin/all2play-audio"

cat > "$apps/all2play-audio.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=All2Play Audio
Comment=Stream the sound of this computer to AirPlay speakers
Exec="$dest/all2play-audio"
Icon=all2play-audio
Terminal=false
Categories=AudioVideo;Audio;
EOF
update-desktop-database "$apps" 2>/dev/null || true

echo "All2Play Audio is installed in $dest"
if ! command -v pactl >/dev/null 2>&1 || ! command -v parec >/dev/null 2>&1; then
    echo
    echo "Missing: pactl / parec. Install them with:"
    echo "    sudo apt install pulseaudio-utils"
fi
echo "Starting it now; later: menu -> All2Play Audio (start at login: its menu -> Settings)."
nohup "$dest/all2play-audio" >/dev/null 2>&1 &
