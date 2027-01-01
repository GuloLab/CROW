# Wayland contre un faux portail (bureau.py) et un vrai flux PipeWire : ne dit rien de GNOME ni de KDE. Il faut pipewire, wireplumber, gst-plugin-pipewire, python3-dbus et python3-gi.
ecrans 2; bureau
xsetroot -solid '#336699'
mkdir -p "$dossier"; echo '{"FirstRunDone":true,"RecordSound":false,"RecordMicrophone":false,"ScreenCastToken":"ancien"}' > "$dossier/settings.json"
mkfifo "$PILOTE/ordres"; python3 "$(dirname "$2")/bureau.py" portail < "$PILOTE/ordres" > "$PILOTE/bureau.txt" 2>&1 & exec 7> "$PILOTE/ordres"
ordre() { echo "$1" >&7; dormir 300; }
dit() { verifie "$1" grep -q "$2" "$PILOTE/bureau.txt"; : > "$PILOTE/bureau.txt"; }
pipewire > "$PILOTE/pw.txt" 2>&1 & dormir 500; wireplumber > "$PILOTE/wp.txt" 2>&1 & dormir 1000
gst-launch-1.0 -q ximagesrc use-damage=0 ! video/x-raw,framerate=30/1 ! videoconvert ! video/x-raw,format=BGRx ! pipewiresink mode=provide stream-properties="p,media.class=Video/Source,media.role=Screen" > "$PILOTE/gst.txt" 2>&1 & dormir 2000
pw-dump | python3 -c "import json, sys; print(next(n['id'] for n in json.load(sys.stdin) if n['type'].endswith('Node') and 'Video/Source' in str(n['info']['props'].get('media.class'))))" > "$PILOTE/noeud"
export WAYLAND_DISPLAY=faux
lancer --show; fenetre CROW; xdotool windowclose $w; dormir 300

"$CROW" --capture all --output "$PILOTE/tout.png"; dormir 2000
dit "l'image vient du portail" "portail image"; verifie "toute l'image" [ "$(identify -format %wx%h "$PILOTE/tout.png")" = 2240x1080 ]
ordre refuse; lancer --capture all --output "$PILOTE/refus.png"; dormir 1500; verifie "refusée, rien n'est écrit" [ ! -e "$PILOTE/refus.png" ]; ordre accepte
lancer --record; dormir 2000; glisser 1200 100 1900 500; dormir 6500; "$CROW" --record; dormir 3000
dit "le partage gardé est redemandé" "jeton ancien"
verifie "une vidéo de la zone" bash -c "ffprobe -v error -show_entries stream=width,height -of csv=p=0 \"\$(find '$HOME' -name '*.mp4' | head -1)\" | grep -qx 700,400"
ordre "un écran"; lancer --record; dormir 2000; glisser 1200 100 1900 500; dormir 1500; dit "un écran non partagé est dit" "n'est pas partagé"
