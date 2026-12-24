#!/bin/sh
set -eu

here=$(cd "$(dirname "$0")" && pwd)
app="$HOME/.local/lib/mediasorter"
bin="$HOME/.local/bin"
launchers="${XDG_DATA_HOME:-$HOME/.local/share}/applications"

if [ "${1:-}" = "--uninstall" ]; then
    systemctl --user disable --now mediasorter-inbox.timer 2>/dev/null || true
    units="${XDG_CONFIG_HOME:-$HOME/.config}/systemd/user"
    rm -f "$units/mediasorter-inbox.timer" "$units/mediasorter-inbox.service"
    rm -f "$bin/mediasorter" "$launchers/mediasorter.desktop"
    rm -rf "$app"
    echo "MediaSorter removed."
    people="${XDG_DATA_HOME:-$HOME/.local/share}/MediaSorter/people"
    [ ! -d "$people" ] || echo "Saved faces and names are still in $people. Delete that folder if you don't need them."
    exit 0
fi

rm -rf "$app/app" "$app/cli"
mkdir -p "$app" "$bin" "$launchers"
cp -R "$here/app" "$here/cli" "$here/tools" "$app/"
ln -sf "$app/cli/mediasorter" "$bin/mediasorter"
cat > "$launchers/mediasorter.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=MediaSorter
Comment=Sort photos and videos by date, recover broken files
Exec="$app/app/MediaSorter" %F
Icon=$app/app/mediasorter.png
Categories=Graphics;Photography;
MimeType=inode/directory;
EOF

echo "Installed to $app. MediaSorter is in your app menu."
command -v ffmpeg >/dev/null || echo "ffmpeg not found: photo checks and recovery need it. Install it with your package manager, for example: sudo apt install ffmpeg"
