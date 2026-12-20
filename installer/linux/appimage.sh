#!/bin/sh
# Construit l'AppImage de CROW : installer/out/CROW-<version>-x86_64.AppImage, après build.sh qui prépare les fichiers.
# Il faut appimagetool et le runtime du projet AppImage : APPIMAGETOOL et RUNTIME donnent leurs chemins. Rien n'est envoyé.
set -eu
here=$(cd "$(dirname "$0")" && pwd)
root=$(dirname "$(dirname "$here")")
out=$root/installer/out
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/Directory.Build.props")
[ -x "$out/deb/usr/lib/crow/Crow.Desktop" ] || { echo "Lancer d'abord build.sh." >&2; exit 1; }

app=$out/CROW.AppDir
rm -rf "$app"
mkdir -p "$app"
cp -a "$out/deb/usr" "$app/usr"
rm -rf "$app/usr/bin" # le lien vers /usr/lib : AppRun lance CROW
install -m 755 "$here/AppRun" "$app/AppRun"
install -m 644 "$here/crow.desktop" "$app/crow.desktop"
install -m 644 "$root/branding/png/crow-256.png" "$app/crow.png"
ARCH=x86_64 "${APPIMAGETOOL:-appimagetool}" --no-appstream --runtime-file "${RUNTIME:?chemin du runtime AppImage}" "$app" "$out/CROW-$version-x86_64.AppImage"
