#!/bin/sh
set -eu

rid=$1
version=${2#v}
root=$(cd "$(dirname "$0")/.." && pwd)
name="MediaSorter-v$version-$rid"
out="$root/dist/$name"

rm -rf "$out"
mkdir -p "$out/tools"
cp "$root/tools/download-models.sh" "$out/tools/"

publish() {
    dotnet publish "$root/src/$1" -c Release -r "$rid" --self-contained -p:DebugType=none -o "$2"
}

case "$rid" in
linux-*)
    publish MediaSorter.App "$out/app"
    publish MediaSorter.Cli "$out/cli"
    rm -r "$out/cli/faces"
    cp "$root/src/MediaSorter.App/Assets/app.png" "$out/app/mediasorter.png"
    cp "$root/packaging/linux/install.sh" "$root/README.md" "$root/LICENSE" "$root/THIRD-PARTY-NOTICES.md" "$out/"
    chmod +x "$out/install.sh" "$out/app/MediaSorter" "$out/cli/mediasorter"
    tar -C "$root/dist" -czf "$root/dist/$name.tar.gz" "$name"
    ;;
osx-*)
    bundle="$out/MediaSorter.app"
    mkdir -p "$bundle/Contents/MacOS" "$bundle/Contents/Resources"
    publish MediaSorter.App "$bundle/Contents/MacOS"
    publish MediaSorter.Cli "$out/cli"
    sed "s/VERSION/$version/" "$root/packaging/macos/Info.plist" > "$bundle/Contents/Info.plist"
    icons="$root/dist/MediaSorter.iconset"
    mkdir -p "$icons"
    for size in 16 32 128 256; do
        sips -z $size $size "$root/src/MediaSorter.App/Assets/app.png" --out "$icons/icon_${size}x${size}.png" >/dev/null
    done
    iconutil -c icns "$icons" -o "$bundle/Contents/Resources/MediaSorter.icns"
    rm -rf "$icons"
    codesign --force --deep --sign - "$bundle"
    cp "$root/README.md" "$root/LICENSE" "$root/THIRD-PARTY-NOTICES.md" "$out/"
    ditto -c -k --keepParent "$out" "$root/dist/$name.zip"
    ;;
*)
    echo "Unknown system: $rid" >&2
    exit 1
    ;;
esac
