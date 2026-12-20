#!/bin/sh
# Ce que CROW trouve sur ce PC Linux, pour la recette (docs/RECETTE-LINUX.md).
#   sh diagnostic.sh          état du système, écrit dans crow-diagnostic.txt
#   sh diagnostic.sh mesure   en plus, CROW ouvert et au repos : processeur et mémoire pendant 5 min, connexions réseau
# Lecture seule : rien n'est installé, modifié ni envoyé. Le dossier personnel et le nom de la machine sont masqués ;
# relisez le fichier avant de le transmettre.
out=${OUT:-crow-diagnostic.txt}
has() { command -v "$1" >/dev/null 2>&1; }
yes_no() { if "$@" >/dev/null 2>&1; then echo oui; else echo NON; fi; }
bus() { gdbus call --session --timeout 3 "$@" 2>/dev/null; }
property() { bus -d "$1" -o "$2" -m org.freedesktop.DBus.Properties.Get "$3" "$4"; }
or() { v=$("$@" 2>/dev/null); echo "${v:-?}"; } # « ? » : rien appris

report() {
    echo "== CROW, diagnostic du $(date '+%d/%m/%Y %H:%M')"
    if dpkg-query -W -f '${Version}' crow >/dev/null 2>&1; then echo "paquet .deb : $(dpkg-query -W -f '${Version}' crow)"; fi
    pid=$(pgrep -x Crow.Desktop | head -1)
    echo "CROW ouvert : $([ -n "$pid" ] && echo oui || echo non)"

    echo; echo "== Système"
    . /etc/os-release 2>/dev/null && echo "distribution : $PRETTY_NAME"
    echo "noyau : $(uname -r), $(uname -m)"
    echo "bureau : ${XDG_CURRENT_DESKTOP:-?} ; session : ${XDG_SESSION_TYPE:-?} ; WAYLAND_DISPLAY=${WAYLAND_DISPLAY:-} DISPLAY=${DISPLAY:-}"
    echo "processeurs : $(nproc) ; mémoire : $(awk '/MemTotal/ {printf "%.1f Go", $2 / 1048576}' /proc/meminfo)"
    if has xrandr && [ -n "${DISPLAY:-}" ]; then echo "écrans (vus par X11) :"; xrandr --listmonitors 2>/dev/null | tail -n +2 | sed 's/^ */  /'; fi
    if [ -n "${DISPLAY:-}" ] && has xdpyinfo; then xdpyinfo 2>/dev/null | grep -m1 'resolution:' | sed 's/^ */X11 /'; fi
    echo "échelle GNOME : $(gsettings get org.gnome.desktop.interface scaling-factor 2>/dev/null || echo ?) ; texte : $(gsettings get org.gnome.desktop.interface text-scaling-factor 2>/dev/null || echo ?)"
    echo "carte graphique : $(or sh -c "lspci | grep -iE 'vga|3d|display' | cut -d: -f3 | tr '\n' ';'")"

    echo; echo "== Bibliothèques demandées au démarrage"
    for lib in libX11.so.6 libXext.so.6 libXfixes.so.3 libXrandr.so.2 libXcomposite.so.1 libXi.so.6 libXcursor.so.1 libXtst.so.6 libICE.so.6 libSM.so.6 libglib-2.0.so.0 libfontconfig.so.1; do
        ldconfig -p 2>/dev/null | grep -q "$lib" || echo "MANQUE $lib"
    done
    ldconfig -p 2>/dev/null | grep -q 'libicuuc.so' && echo "ICU : oui" || echo "ICU : NON (CROW ne démarre pas)"
    echo "FUSE pour l'AppImage : $(yes_no has fusermount3)"

    echo; echo "== Filmer (GStreamer)"
    if has gst-inspect-1.0; then
        for e in nvh264enc vah264enc x264enc openh264enc avenc_aac voaacenc mp4mux h264parse pipewiresrc pulsesrc v4l2src videoconvert; do
            printf '  %-12s %s\n' "$e" "$(yes_no gst-inspect-1.0 --exists "$e")"
        done
    else echo "gst-inspect-1.0 absent : installer gstreamer1.0-tools pour le détail"; fi
    echo "son : $(or sh -c "LC_ALL=C pactl info | grep '^Server Name' | cut -d: -f2-")"

    echo; echo "== Lire le texte (Tesseract)"
    if has tesseract; then echo "$(tesseract --version 2>&1 | head -1) ; langues : $(tesseract --list-langs 2>/dev/null | tail -n +2 | tr '\n' ' ')"
    else echo "absent"; fi

    echo; echo "== Services du bureau"
    echo "portail : $(yes_no bus -d org.freedesktop.portal.Desktop -o /org/freedesktop/portal/desktop -m org.freedesktop.DBus.Peer.Ping)"
    for p in Screenshot ScreenCast GlobalShortcuts; do
        v=$(property org.freedesktop.portal.Desktop /org/freedesktop/portal/desktop "org.freedesktop.portal.$p" version | sed -n 's/.*uint32 \([0-9]*\).*/\1/p')
        if [ -n "$v" ]; then echo "  $p : version $v"; else echo "  $p : absent"; fi
    done
    v=$(bus -d org.freedesktop.Notifications -o /org/freedesktop/Notifications -m org.freedesktop.Notifications.GetServerInformation | cut -d, -f1-3)
    echo "notifications : ${v:-absent}"
    echo "icônes près de l'horloge : $(yes_no bus -d org.kde.StatusNotifierWatcher -o /StatusNotifierWatcher -m org.freedesktop.DBus.Peer.Ping)"
    echo "accessibilité (guides) : $(property org.a11y.Bus /org/a11y/bus org.a11y.Status IsEnabled || echo absente)"
    echo "webcams : $(ls /dev/video* 2>/dev/null | wc -l)"

    data=${XDG_DATA_HOME:-$HOME/.local/share}/CROW
    echo; echo "== Journal de CROW (dernières lignes)"
    if [ -f "$data/logs/crow.log" ]; then tail -n 60 "$data/logs/crow.log"; else echo "aucun"; fi
    echo "captures : $(ls "$data/Library" 2>/dev/null | wc -l)"
    echo "lancement à l'ouverture de session : $(yes_no test -f "${XDG_CONFIG_HOME:-$HOME/.config}/autostart/crow.desktop")"
}

measure() {
    pid=$(pgrep -x Crow.Desktop | head -1)
    [ -n "$pid" ] || { echo; echo "== Mesure : CROW n'est pas ouvert"; return; }
    s=${DUREE:-300}
    echo; echo "== Mesure au repos, $s secondes (CROW ouvert, sans y toucher)"
    t0=$(awk '{print $14 + $15}' "/proc/$pid/stat"); sleep "$s"; t1=$(awk '{print $14 + $15}' "/proc/$pid/stat")
    awk -v a="$t0" -v b="$t1" -v hz="$(getconf CLK_TCK)" -v n="$(nproc)" -v s="$s" 'BEGIN {printf "processeur : %.3f %% d'"'"'un cœur (seuil NFR-07 : 0,5 %%) ; %d cœurs\n", (b - a) / hz / s * 100, n}'
    awk '/^VmRSS/ {printf "mémoire : %.0f Mo (seuil NFR-02 : 150 Mo, une minute après dix captures fermées)\n", $2 / 1024}' "/proc/$pid/status"
    echo "connexions réseau de CROW (NFR-08 : aucune) : $(ss -tunp 2>/dev/null | grep -c "pid=$pid,")"
}

{ report; [ "${1:-}" = mesure ] && measure; } 2>&1 | sed -e "s|$HOME|~|g" -e "s|$(hostname)|machine|g" > "$out"
echo "Écrit dans $out : relisez-le avant de le transmettre."
