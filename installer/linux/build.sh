#!/bin/sh
# Construit le paquet Debian et Ubuntu de CROW : installer/out/crow_<version>_amd64.deb.
# À lancer sous Linux, avec le SDK .NET 10 et dpkg-deb. Rien n'est installé ni envoyé.
# build.sh rust : avec le programme de rust/, qui n'est pas encore publié (docs/PLAN-RUST.md). Il faut alors cargo et PowerShell au lieu de .NET.
set -eu
here=$(cd "$(dirname "$0")" && pwd)
root=$(dirname "$(dirname "$here")")
out=$root/installer/out
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/Directory.Build.props")
grep -q "^## $version " "$root/CHANGELOG.md" || { echo "CHANGELOG.md ne dit rien de la version $version." >&2; exit 1; }

pkg=$out/deb
rm -rf "$pkg" # aucun reste d'une compilation précédente dans le paquet
if [ "${1:-}" = rust ]; then
    ! grep -q 'TRIAL: bool = true' "$root/rust/app/src/names.rs" || { echo "La version d'essai ne remplace pas CROW : passer names::TRIAL à false (docs/PLAN-RUST.md, L10)." >&2; exit 1; }
    cd "$root/rust" # rust-toolchain.toml y choisit le compilateur
    cargo build --locked --release -p crow-app
    target=${CARGO_TARGET_DIR:-$root/rust/target}
    install -D -m 755 "$target/release/Crow" "$pkg/usr/lib/crow/Crow.Desktop" # le nom attendu par la mise à jour, l'ouverture de session et les raccourcis du bureau déjà réglés
    cd "$root"
else
    dotnet publish "$root/src/Crow.Desktop" -c Release -r linux-x64 --self-contained -o "$pkg/usr/lib/crow" -v q -nologo
    rm -f "$pkg"/usr/lib/crow/*.pdb "$pkg/usr/lib/crow/libcoreclrtraceptprovider.so" # traces LTTng, rarement installé
    find "$pkg/usr/lib/crow" -type d -exec chmod 755 {} + -o -type f -exec chmod 644 {} +
    chmod 755 "$pkg/usr/lib/crow/Crow.Desktop" "$pkg/usr/lib/crow/createdump"
fi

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
if [ "${1:-}" = rust ]; then
    pwsh -NoProfile -File "$root/rust/tools/notices.ps1" "$pkg/usr/share/doc/crow/THIRD-PARTY-NOTICES.txt" x86_64-unknown-linux-gnu
    chmod 644 "$pkg/usr/share/doc/crow/THIRD-PARTY-NOTICES.txt"
    install -m 644 "$root/rust/notices/SKIA-THIRD-PARTY-NOTICES.txt" "$pkg/usr/share/doc/crow/SKIA-THIRD-PARTY-NOTICES.txt"
else
    install -m 644 "$here/THIRD-PARTY-NOTICES.txt" "$pkg/usr/share/doc/crow/THIRD-PARTY-NOTICES.txt"
    net=$(grep -A1 '"Microsoft.NETCore.App"' "$pkg/usr/lib/crow/Crow.Desktop.runtimeconfig.json" | sed -n 's|.*"version": *"\([^"]*\)".*|\1|p')
    nuget=${NUGET_PACKAGES:-$HOME/.nuget/packages}
    install -m 644 "$nuget/microsoft.netcore.app.runtime.linux-x64/$net/THIRD-PARTY-NOTICES.TXT" "$pkg/usr/share/doc/crow/DOTNET-THIRD-PARTY-NOTICES.txt"
    skia=$(sed -n 's:.*Include="SkiaSharp" Version="\([^"]*\)".*:\1:p' "$root/src/Crow.Core/Crow.Core.csproj")
    install -m 644 "$nuget/skiasharp.nativeassets.linux/$skia/THIRD-PARTY-NOTICES.txt" "$pkg/usr/share/doc/crow/SKIA-THIRD-PARTY-NOTICES.txt"
fi

size=$(du -sk "$pkg" | cut -f1)
sed -e "s/@VERSION@/$version/" -e "s/@SIZE@/$size/" "$here/control" > "$pkg/DEBIAN/control"
[ "${1:-}" != rust ] || sed -i "s/^Depends:.*/Depends: libc6, libgcc-s1, libstdc++6, libssl3t64 | libssl3, libfontconfig1, libfreetype6, libx11-6, libx11-xcb1, libxcb1, libxcursor1, libxi6, libxkbcommon0, libxkbcommon-x11-0/" "$pkg/DEBIAN/control" # celles de .NET ne servent plus
dpkg-deb --root-owner-group -Zxz -b "$pkg" "$out/crow_${version}_amd64.deb"
