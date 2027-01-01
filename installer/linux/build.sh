#!/bin/sh
# Construit le paquet Debian et Ubuntu de CROW : installer/out/crow_<version>_amd64.deb.
# À lancer sous Linux, avec Rust, PowerShell et dpkg-deb. Rien n'est installé ni envoyé.
set -eu
here=$(cd "$(dirname "$0")" && pwd)
root=$(dirname "$(dirname "$here")")
out=$root/installer/out
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/Directory.Build.props")
grep -q "^## $version " "$root/CHANGELOG.md" || { echo "CHANGELOG.md ne dit rien de la version $version." >&2; exit 1; }

pkg=$out/deb
rm -rf "$pkg" # aucun reste d'une compilation précédente dans le paquet
cd "$root/rust" # rust-toolchain.toml y choisit le compilateur
cargo build --locked --release -p crow-app --features publie
target=${CARGO_TARGET_DIR:-$root/rust/target}
install -D -m 755 "$target/release/Crow" "$pkg/usr/lib/crow/Crow.Desktop" # le nom attendu par la mise à jour, l'ouverture de session et les raccourcis du bureau déjà réglés
cd "$root"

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
pwsh -NoProfile -File "$root/rust/tools/notices.ps1" "$pkg/usr/share/doc/crow/THIRD-PARTY-NOTICES.txt" x86_64-unknown-linux-gnu
chmod 644 "$pkg/usr/share/doc/crow/THIRD-PARTY-NOTICES.txt"
install -m 644 "$root/rust/notices/SKIA-THIRD-PARTY-NOTICES.txt" "$pkg/usr/share/doc/crow/SKIA-THIRD-PARTY-NOTICES.txt"

size=$(du -sk "$pkg" | cut -f1)
sed -e "s/@VERSION@/$version/" -e "s/@SIZE@/$size/" "$here/control" > "$pkg/DEBIAN/control"
dpkg-deb --root-owner-group -Zxz -b "$pkg" "$out/crow_${version}_amd64.deb"
