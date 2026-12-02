#!/bin/sh
# Installs All2Play Audio for the current user (no root needed for the program itself):
#   program     ~/.local/opt/all2play-audio
#   menu entry  ~/.local/share/applications/all2play-audio.desktop
# It also checks what the program needs on this distribution (pactl / parec, a tray that shows its icon) and offers
# to install what is missing with the package manager of the system.
# Usage: sh install.sh            (asks before installing packages)
#        sh install.sh --yes      (installs missing packages without asking)
set -e
here="$(cd "$(dirname "$0")" && pwd)"
dest="$HOME/.local/opt/all2play-audio"
icons="$HOME/.local/share/icons/hicolor/256x256/apps"
apps="$HOME/.local/share/applications"
assume_yes=0
[ "$1" = "--yes" ] || [ "$1" = "-y" ] && assume_yes=1

# ------------------------------------------------------------------ system

# processor: the program file is made for one of them
machine="$(uname -m)"
built_for="$(cat "$here/ARCH" 2>/dev/null || echo x86_64)"
if [ "$machine" != "$built_for" ]; then
    echo "This package is for $built_for, but this computer is $machine."
    echo "Download the matching file (linux-x64 for x86_64, linux-arm64 for aarch64)."
    exit 1
fi

# distribution family, from /etc/os-release (ID / ID_LIKE)
family=unknown
if [ -r /etc/os-release ]; then
    . /etc/os-release
    for id in $ID $ID_LIKE; do
        case "$id" in
            debian|ubuntu|linuxmint|kali|pop|raspbian|elementary|zorin) family=debian; break ;;
            fedora|rhel|centos|rocky|almalinux|nobara) family=fedora; break ;;
            arch|manjaro|endeavouros|garuda) family=arch; break ;;
            opensuse*|suse|sles) family=suse; break ;;
        esac
    done
fi
echo "System: ${PRETTY_NAME:-unknown} ($family, $machine)"

# package names per family: tools for the sound server, tray icons in GNOME, notifications
case "$family" in
    debian) install_cmd="sudo apt-get install -y"; pkg_pulse=pulseaudio-utils; pkg_tray=gnome-shell-extension-appindicator; pkg_notify=libnotify-bin ;;
    fedora) install_cmd="sudo dnf install -y"; pkg_pulse=pulseaudio-utils; pkg_tray=gnome-shell-extension-appindicator; pkg_notify=libnotify ;;
    arch)   install_cmd="sudo pacman -S --needed --noconfirm"; pkg_pulse=libpulse; pkg_tray=gnome-shell-extension-appindicator; pkg_notify=libnotify ;;
    suse)   install_cmd="sudo zypper install -y"; pkg_pulse=pulseaudio-utils; pkg_tray=gnome-shell-extension-appindicator; pkg_notify=libnotify-tools ;;
    *)      install_cmd=""; pkg_pulse=pulseaudio-utils; pkg_tray=gnome-shell-extension-appindicator; pkg_notify=libnotify ;;
esac

missing=""
if ! command -v pactl >/dev/null 2>&1 || ! command -v parec >/dev/null 2>&1; then
    missing="$missing $pkg_pulse"
fi
if ! command -v notify-send >/dev/null 2>&1; then
    missing="$missing $pkg_notify"
fi

# GNOME shows tray icons only with the AppIndicator extension (Cinnamon, KDE, XFCE, MATE show them anyway)
gnome_tray=0
case "$XDG_CURRENT_DESKTOP" in
    *GNOME*|*gnome*)
        if ! gnome-extensions list --enabled 2>/dev/null | grep -qi -e appindicator -e ubuntu-appindicators; then
            gnome_tray=1
            if ! gnome-extensions list 2>/dev/null | grep -qi -e appindicator -e ubuntu-appindicators; then
                missing="$missing $pkg_tray"
            fi
        fi
        ;;
esac

if [ -n "$missing" ]; then
    echo
    echo "Needed but not installed:$missing"
    if [ -n "$install_cmd" ]; then
        answer=n
        if [ $assume_yes = 1 ]; then
            answer=y
        elif [ -t 0 ]; then
            printf "Install now with \"%s%s\"? [Y/n] " "$install_cmd" "$missing"
            read -r answer || answer=n
            [ -z "$answer" ] && answer=y
        fi
        case "$answer" in
            y|Y|j|J|yes|ja|д|Д)
                [ "$family" = debian ] && sudo apt-get update -qq || true
                # shellcheck disable=SC2086
                $install_cmd $missing || echo "Could not install them; please do it by hand."
                ;;
            *) echo "Later: $install_cmd$missing" ;;
        esac
    else
        echo "Please install them with the package manager of your system."
    fi
fi

# ------------------------------------------------------------------ program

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

echo
echo "All2Play Audio is installed in $dest"
if [ $gnome_tray = 1 ]; then
    echo
    echo "GNOME: the tray icon needs the AppIndicator extension. After installing it, log out and in again, then:"
    echo "    gnome-extensions enable appindicatorsupport@rgcjonas.gmail.com"
fi
echo "Starting it now; later: menu -> All2Play Audio (start at login: its menu -> Settings)."
nohup "$dest/all2play-audio" >/dev/null 2>&1 &
