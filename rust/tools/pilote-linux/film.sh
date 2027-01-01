# Filme une fenêtre déplacée, puis recouverte : ni ce qui la couvre ni sa place ne paraissent dans la vidéo. Il faut GStreamer et ffmpeg.
ecrans 2; bureau
mkdir -p "$dossier"
echo '{"FirstRunDone":true,"RecordHotkey":"Control+Shift+F9","RecordSound":false,"RecordMicrophone":false}' > "$dossier/settings.json"
xmessage -xrm '*background: #22aa55' -geometry 400x300+200+300 "Ma fenetre" & dormir 500
m=$(xdotool search --onlyvisible --name xmessage | tail -1)
lancer --show; fenetre CROW; xdotool windowclose $w; dormir 300
touche ctrl+shift+F9; dormir 1500; clic 400 450; dormir 5000
xdotool windowmove $m 1000 500; dormir 800
xmessage -xrm '*background: #cc2222' -geometry 500x400+950+450 "Dessus" & dormir 1200
touche ctrl+shift+F9; dormir 3000
video=$(find "$HOME" -name '*.mp4' | head -1); verifie "une vidéo" [ -s "$video" ]
ffmpeg -v error -y -sseof -0.3 -i "$video" -frames:v 1 "$PILOTE/fin.png"
verifie "la fenêtre seule, à la fin" bash -c "convert '$PILOTE/fin.png' -crop 100x100+150+150 -scale 1x1 -depth 8 -format '%[fx:p.g>p.r+0.2]' info: | grep -qx 1"
