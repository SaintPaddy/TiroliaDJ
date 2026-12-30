#!/usr/bin/env bash
# Builds the Debian/Ubuntu/Mint package from a published linux-x64 folder.
# Usage: installer/linux/build-deb.sh <version> <publish folder> <output folder>
# Built by .github/workflows/release.yml.
set -euo pipefail

version="${1:?version, for example 0.1.0}"
publish="${2:?folder with the published app}"
outdir="${3:?output folder}"

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
pkg="$(mktemp -d)/tiroliadj_${version}_amd64"

mkdir -p "$pkg/DEBIAN" "$pkg/opt/tiroliadj" "$pkg/usr/bin" \
         "$pkg/usr/share/applications" "$pkg/usr/share/icons/hicolor/256x256/apps"

cp -r "$publish"/. "$pkg/opt/tiroliadj/"
ln -s /opt/tiroliadj/TiroliaDJ.App "$pkg/usr/bin/tiroliadj"
cp "$here/tiroliadj.desktop" "$pkg/usr/share/applications/tiroliadj.desktop"
cp "$here/tiroliadj.png" "$pkg/usr/share/icons/hicolor/256x256/apps/tiroliadj.png"

find "$pkg" -type d -exec chmod 755 {} +
find "$pkg" -type f -exec chmod 644 {} +
chmod 755 "$pkg/opt/tiroliadj/TiroliaDJ.App"

size_kb="$(du -sk "$pkg/opt" | cut -f1)"
cat > "$pkg/DEBIAN/control" <<EOF
Package: tiroliadj
Version: ${version}
Section: sound
Priority: optional
Architecture: amd64
Installed-Size: ${size_kb}
Depends: libmp3lame0, libpulse0
Maintainer: SaintPaddy <19346329+SaintPaddy@users.noreply.github.com>
Homepage: https://github.com/SaintPaddy/TiroliaDJ
Description: Radio automation for DJs
 Two decks with crossfade, Auto DJ, microphone, music library and
 streaming to Icecast/Shoutcast.
EOF

mkdir -p "$outdir"
dpkg-deb --root-owner-group --build "$pkg" "$outdir/tiroliadj_${version}_amd64.deb"
