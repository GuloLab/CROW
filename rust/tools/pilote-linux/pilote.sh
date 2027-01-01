#!/bin/bash
# Joue un scénario sur le vrai programme de Linux, sur un écran virtuel : voir « Sous Linux » dans Pilote/README.md.
set -u
if [ -z "${PILOTE:-}" ]; then
  [ $# -ge 2 ] || { echo "pilote.sh <Crow> <scénario.sh> [dossier d'essai]"; exit 2; }
  n=90; while [ -e /tmp/.X11-unix/X$n ] || [ -e /tmp/.X$n-lock ]; do n=$((n + 1)); done # jamais :0, celui de l'utilisateur
  export PILOTE=${3:-$(mktemp -d)} CROW; CROW=$(realpath "$1"); scenario=$(realpath "$2")
  mkdir -p "$PILOTE"/{home,run}; chmod 700 "$PILOTE/run"
  Xvfb :$n -screen 0 2240x1080x${PROFONDEUR:-24} -nolisten tcp -noreset 2> "$PILOTE/xvfb.log" & x=$!
  trap 'kill $x 2>/dev/null; wait $x 2>/dev/null; [ $# -ge 3 ] || rm -rf "$PILOTE"' EXIT
  for _ in $(seq 50); do [ -e /tmp/.X11-unix/X$n ] && break; sleep 0.1; done
  env -u WAYLAND_DISPLAY -u PULSE_SERVER -u XDG_DATA_HOME -u XDG_CONFIG_HOME -u DBUS_SESSION_BUS_ADDRESS DISPLAY=:$n HOME="$PILOTE/home" LC_CTYPE=C.UTF-8 XDG_RUNTIME_DIR="$PILOTE/run" XDG_SESSION_TYPE=x11 \
    dbus-run-session -- bash "$0" "$CROW" "$scenario"
  exit $?
fi

echecs=0
dossier="$HOME/.local/share/CROW Rust"
note() { echo "# $*"; }
bon() { echo "ok    $*"; }
rate() { echo "RATÉ  $*"; echecs=$((echecs + 1)); }
verifie() { local quoi=$1; shift; if "$@" > /dev/null 2>&1; then bon "$quoi"; else rate "$quoi"; fi; }
dormir() { sleep "$(awk "BEGIN { print $1 / 1000 }")"; }
# Deux écrans côte à côte : 1280 x 1024, puis 960 x 1080. « ecrans 1 » : un seul.
ecrans() {
  xrandr --delmonitor gauche 2>/dev/null; xrandr --delmonitor droite 2>/dev/null
  [ "$1" = 1 ] || { xrandr --setmonitor '*gauche' 1280/340x1024/270+0+0 screen; xrandr --setmonitor droite 960/254x1080/286+1280+0 none; }
}
bureau() { openbox > /dev/null 2>&1 & for _ in $(seq 50); do xprop -root _NET_SUPPORTING_WM_CHECK | grep -q window && return; sleep 0.1; done; rate "gestionnaire de fenêtres"; }
lancer() { "$CROW" "$@" >> "$PILOTE/sortie.txt" 2>&1 & }
# Fenêtres affichées dont le titre est exactement celui-ci. Xvfb n'a pas de quoi comparer les lettres accentuées.
trouver() { xdotool search --onlyvisible --name "^$(printf %s "$1" | LC_ALL=C sed 's/[^ -~]\+/.*/g; s/[?()]/./g')\$" 2>/dev/null; }
# Attend cette fenêtre ; son numéro est ensuite dans $w
fenetre() { for _ in $(seq 100); do w=$(trouver "$1" | tail -1); [ -n "$w" ] && { bon "fenêtre $1"; return; }; sleep 0.1; done; rate "fenêtre $1"; }
absente() { for _ in $(seq 50); do [ -z "$(trouver "$1")" ] && { bon "absente $1"; return; }; sleep 0.1; done; rate "absente $1"; }
touche() { xdotool key --clearmodifiers "$@"; }
clic() { xdotool mousemove "$1" "$2"; sleep 0.05; xdotool click "${3:-1}"; }
glisser() { xdotool mousemove "$1" "$2"; sleep 0.05; xdotool mousedown 1; xdotool mousemove $((($1 + $3) / 2)) $((($2 + $4) / 2)); sleep 0.05; xdotool mousemove "$3" "$4"; sleep 0.05; xdotool mouseup 1; }
# image fichier.png [numéro de fenêtre] : ce que montre l'écran, ou cette fenêtre
image() { import -window "${2:-root}" "$PILOTE/$1" && echo "image $PILOTE/$1"; }
couleur() { import -window root -crop 1x1+$1+$2 -depth 8 rgb:- | od -An -tx1 | tr -d ' \n'; }
journal() { cat "$dossier"/logs/*.log 2>/dev/null; }

mkdir -p "$HOME/.config"
. "$2"
pkill -TERM -P $$ 2>/dev/null
for _ in $(seq 30); do pgrep -P $$ -x Crow > /dev/null || break; sleep 0.1; done # il enregistre avant de partir, et l'écran doit l'attendre
exit $echecs
