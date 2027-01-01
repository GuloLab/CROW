#!/bin/sh
# Essaie les paquets Linux sur une machine jetable de GitHub : mise à jour depuis le .deb publié de la version donnée, puis ouverture sur un écran virtuel.
# Il remplace et retire le paquet installé : jamais sur un poste de travail.
set -eu
[ -n "${GITHUB_ACTIONS:-}" ] || { echo "Réservé à une machine jetable de GitHub." >&2; exit 1; }
old=$1
root=$(dirname "$(dirname "$(dirname "$(readlink -f "$0")")")")
out=$root/installer/out
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/Directory.Build.props")
work=$RUNNER_TEMP/essai
mkdir -p "$work"
sudo apt-get install -y --no-install-recommends xvfb x11-utils dbus

opens() { # une fenêtre nommée CROW apparaît, et le programme tient
    name=$1; shift
    rm -rf "$work/home"; mkdir -p "$work/home" "$work/run"; chmod 700 "$work/run"
    env -u XDG_DATA_HOME -u XDG_CONFIG_HOME HOME="$work/home" XDG_RUNTIME_DIR="$work/run" xvfb-run -a -s "-screen 0 1920x1080x24" dbus-run-session -- sh -c '
        "$@" & pid=$!
        for i in $(seq 60); do sleep 1; xwininfo -root -tree | grep -q "\"CROW\"" && break; done
        xwininfo -root -tree | grep "\"CROW\"" && sleep 3 && kill -0 $pid; ok=$?
        kill $pid 2>/dev/null || true
        exit $ok' sh "$@" || { echo "Non : $name ne s'ouvre pas." >&2; find "$work/home" -name crow.log -exec tail -n 40 {} +; exit 1; }
    echo "oui : $name s'ouvre"
}

gh release download "v$old" -R "$GITHUB_REPOSITORY" -p "crow_${old}_amd64.deb" -p SHA256SUMS.txt -D "$work" --clobber
(cd "$work" && grep "crow_${old}_amd64.deb" SHA256SUMS.txt | sha256sum -c)
sudo apt-get install -y --no-install-recommends "$work/crow_${old}_amd64.deb"
sudo apt-get install -y --no-install-recommends "$out/crow_${version}_amd64.deb"
test "$(dpkg-query -W -f '${Version}' crow)" = "$version"
test "$(ls /usr/lib/crow)" = Crow.Desktop || { echo "Non : des fichiers de $old restent." >&2; ls /usr/lib/crow >&2; exit 1; }
crow --help | grep -q -- --capture
opens "le paquet Debian" crow --show
sudo apt-get remove -y crow
test ! -e /usr/lib/crow
export APPIMAGE_EXTRACT_AND_RUN=1
opens "l'AppImage" "$out/CROW-$version-x86_64.AppImage" --show
