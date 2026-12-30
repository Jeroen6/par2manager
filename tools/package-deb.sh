#!/usr/bin/env bash
# Builds a .deb from a linux-x64 publish folder: the app in /opt/par2manager, a par2manager command, a menu entry.
# Usage: tools/package-deb.sh <publish folder> <version> <output folder>
set -euo pipefail

publish="$(cd "$1" && pwd)"; version="$2"; out="$3"
repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
# Debian versions sort "~" before a release: 0.1.0-3 (a pre-release build) becomes 0.1.0~3.
debversion="${version//-/\~}"
pkg="$(mktemp -d)/par2manager"
trap 'rm -rf "$(dirname "$pkg")"' EXIT

mkdir -p "$pkg/DEBIAN" "$pkg/opt/par2manager" "$pkg/usr/bin" "$pkg/usr/share/applications" \
         "$pkg/usr/share/icons/hicolor/256x256/apps" "$pkg/usr/share/icons/hicolor/scalable/apps" \
         "$pkg/usr/share/doc/par2manager"
cp -a "$publish/." "$pkg/opt/par2manager/"
chmod 755 "$pkg/opt/par2manager/Par2Manager" "$pkg/opt/par2manager/par2/par2"
ln -s /opt/par2manager/Par2Manager "$pkg/usr/bin/par2manager"
cp "$repo/src/Par2Manager.App/Assets/icon-256.png" "$pkg/usr/share/icons/hicolor/256x256/apps/par2manager.png"
cp "$repo/src/Par2Manager.App/Assets/icon.svg" "$pkg/usr/share/icons/hicolor/scalable/apps/par2manager.svg"
cp "$repo/LICENSE" "$pkg/usr/share/doc/par2manager/copyright"

cat > "$pkg/usr/share/applications/par2manager.desktop" <<DESKTOP
[Desktop Entry]
Type=Application
Name=Par2 Manager
Comment=Create, verify and repair PAR2 parity against bitrot
Exec=par2manager
Icon=par2manager
Categories=Utility;Archiving;
Terminal=false
DESKTOP

size="$(du -sk "$pkg" | cut -f1)"
# Self-contained .NET still needs the C/C++ runtime, ICU for culture formatting, OpenSSL for MD5 and HTTPS, and X11/fontconfig for Avalonia.
cat > "$pkg/DEBIAN/control" <<CONTROL
Package: par2manager
Version: $debversion
Architecture: amd64
Maintainer: Jeroen Lodder <lodderj@gmail.com>
Installed-Size: $size
Depends: libc6, libstdc++6, libgcc-s1, zlib1g, libssl3t64 | libssl3, libfontconfig1, libx11-6, libice6, libsm6, libicu72 | libicu74 | libicu76 | libicu78
Section: utils
Priority: optional
Homepage: https://github.com/Jeroen6/par2manager
Description: Create, verify and repair PAR2 parity against bitrot
 Par2 Manager indexes a folder or drive, shows which files have PAR2 parity and
 when it was last verified, and creates, verifies and repairs parity sets with
 par2cmdline-turbo, which it includes.
CONTROL

mkdir -p "$out"
dpkg-deb --build --root-owner-group "$pkg" "$out/par2manager_${debversion}_amd64.deb"
