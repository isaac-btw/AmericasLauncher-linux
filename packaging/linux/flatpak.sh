#!/usr/bin/env bash
# Builds dist/AmericasLauncher-v<version>-linux-x64.flatpak from the .tar.gz that build.sh made.
# Needs flatpak and ImageMagick. Usage: packaging/linux/flatpak.sh 3.6.5
set -euo pipefail
version=${1:?version, e.g. 3.6.5}
root=$(cd "$(dirname "$0")/../.." && pwd)
here=$root/packaging/linux
out=$root/dist
name=AmericasLauncher-v$version-linux-x64
id=io.github.isaac_btw.AmericasLauncher
runtime=26.08
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
app=$work/app

# What "flatpak build-init" would write; it wants the runtime installed for that, which building this does not need.
mkdir -p "$app/files/launcher"
printf '[Application]\nname=%s\nruntime=org.freedesktop.Platform/x86_64/%s\nsdk=org.freedesktop.Platform/x86_64/%s\n' \
  "$id" "$runtime" "$runtime" >"$app/metadata"
tar -C "$app/files/launcher" --strip-components=1 -xzf "$out/$name.tar.gz"
# The launcher's folder cannot be written in a system-wide install: ship the marker it would write on first start.
cp "$app/files/launcher/Data/runners.json" "$app/files/launcher/Data/runners.json.shipped"

install -Dm755 "$here/flatpak-start.sh" "$app/files/bin/americas-launcher"
install -d "$app/files/share/applications" "$app/files/share/icons/hicolor/256x256/apps"
sed -e 's/^Exec=.*/Exec=americas-launcher/' -e "s/^Icon=.*/Icon=$id/" \
  "$here/americas-launcher.desktop" >"$app/files/share/applications/$id.desktop"
"$(command -v magick || command -v convert)" "$root/src/AmericasLauncher/assets/logo.png" \
  -resize 256x256 -background none -gravity center -extent 256x256 "$app/files/share/icons/hicolor/256x256/apps/$id.png"

# org.freedesktop.Flatpak is what lets the launcher start outside the sandbox (see flatpak-start.sh).
flatpak build-finish "$app" --command=americas-launcher --talk-name=org.freedesktop.Flatpak
# The icon check runs in its own sandbox, which some CI runners do not allow; the icon is the repository's own.
export_flags=
if flatpak build-export --help | grep -q -- --disable-sandbox; then export_flags=--disable-sandbox; fi
flatpak build-export $export_flags "$work/repo" "$app" stable
flatpak build-bundle --runtime-repo=https://dl.flathub.org/repo/flathub.flatpakrepo \
  "$work/repo" "$out/$name.flatpak" "$id" stable
echo "Built $out/$name.flatpak"
