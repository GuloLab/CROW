#!/bin/sh
# Construit le paquet Debian et Ubuntu de CROW : installer/out/crow_<version>_amd64.deb.
# À lancer sous Linux, avec le SDK .NET 10 et dpkg-deb. Rien n'est installé ni envoyé.
set -eu
here=$(cd "$(dirname "$0")" && pwd)
root=$(dirname "$(dirname "$here")")
out=$root/installer/out
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/Directory.Build.props")
grep -q "^## $version " "$root/CHANGELOG.md" || { echo "CHANGELOG.md ne dit rien de la version $version." >&2; exit 1; }

pkg=$out/deb
rm -rf "$pkg" # aucun reste d'une compilation précédente dans le paquet
dotnet publish "$root/src/Crow.Desktop" -c Release -r linux-x64 --self-contained -o "$pkg/usr/lib/crow" -v q -nologo
rm -f "$pkg"/usr/lib/crow/*.pdb "$pkg/usr/lib/crow/libcoreclrtraceptprovider.so" # traces LTTng, rarement installé
find "$pkg/usr/lib/crow" -type d -exec chmod 755 {} + -o -type f -exec chmod 644 {} +
chmod 755 "$pkg/usr/lib/crow/Crow.Desktop" "$pkg/usr/lib/crow/createdump"

mkdir -p "$pkg/usr/bin" "$pkg/usr/share/applications" "$pkg/usr/share/mime/packages" "$pkg/usr/share/doc/crow" "$pkg/DEBIAN"
ln -s ../lib/crow/Crow.Desktop "$pkg/usr/bin/crow"
install -m 644 "$here/crow.desktop" "$pkg/usr/share/applications/crow.desktop"
install -m 644 "$here/crow.xml" "$pkg/usr/share/mime/packages/crow.xml"
for size in 16 24 32 48 64 256; do
    install -D -m 644 "$root/branding/png/crow-$size.png" "$pkg/usr/share/icons/hicolor/${size}x$size/apps/crow.png"
    install -D -m 644 "$root/branding/png/crow-file-$size.png" "$pkg/usr/share/icons/hicolor/${size}x$size/mimetypes/application-x-crow.png"
done
install -m 644 "$here/copyright" "$pkg/usr/share/doc/crow/copyright"
gzip -9n < "$root/CHANGELOG.md" > "$pkg/usr/share/doc/crow/changelog.gz"
chmod 644 "$pkg/usr/share/doc/crow/changelog.gz"
install -m 644 "$here/THIRD-PARTY-NOTICES.txt" "$pkg/usr/share/doc/crow/THIRD-PARTY-NOTICES.txt"
net=$(grep -A1 '"Microsoft.NETCore.App"' "$pkg/usr/lib/crow/Crow.Desktop.runtimeconfig.json" | sed -n 's|.*"version": *"\([^"]*\)".*|\1|p')
nuget=${NUGET_PACKAGES:-$HOME/.nuget/packages}
install -m 644 "$nuget/microsoft.netcore.app.runtime.linux-x64/$net/THIRD-PARTY-NOTICES.TXT" "$pkg/usr/share/doc/crow/DOTNET-THIRD-PARTY-NOTICES.txt"
skia=$(sed -n 's:.*Include="SkiaSharp" Version="\([^"]*\)".*:\1:p' "$root/src/Crow.Core/Crow.Core.csproj")
install -m 644 "$nuget/skiasharp.nativeassets.linux/$skia/THIRD-PARTY-NOTICES.txt" "$pkg/usr/share/doc/crow/SKIA-THIRD-PARTY-NOTICES.txt"

size=$(du -sk "$pkg" | cut -f1)
sed -e "s/@VERSION@/$version/" -e "s/@SIZE@/$size/" "$here/control" > "$pkg/DEBIAN/control"
dpkg-deb --root-owner-group -Zxz -b "$pkg" "$out/crow_${version}_amd64.deb"
