# Épingle (glisser, zoom, clics traversants), puis dessin à l'écran. COMPO=1 : avec un compositeur (xcompmgr), sans lequel rien n'est transparent.
ecrans 2; bureau
[ "${COMPO:-}" ] && { xcompmgr & dormir 500; }
mkdir -p "$dossier"
echo '{"FirstRunDone":true,"PinsHotkey":"Control+Shift+F9","DrawHotkey":"Control+Shift+F10"}' > "$dossier/settings.json"
python3 "$(dirname "$2")/page.py" 500x300+1500+600 & fenetre Page
lancer --show; fenetre CROW; xdotool windowclose $w; dormir 300
place() { xwininfo -id $w | awk '/Absolute/ { printf "%s ", $NF } /Width|Height/ { printf "%s ", $2 }'; }
sous() { xdotool mousemove $1 $2; dormir 100; xdotool getmouselocation --shell | sed -n 's/WINDOW=//p'; }

lancer --capture zone --to pin; dormir 1500; glisser 1450 560 2050 950; fenetre "Capture épinglée"
verifie "là où l'image a été prise" [ "$(place)" = "1448 558 605 395 " ]
glisser 1700 700 1000 300; dormir 300
verifie "suit la souris" [ "$(place)" = "748 158 605 395 " ]
touche shift+Right; dormir 200; verifie "suit les flèches" [ "$(place)" = "758 158 605 395 " ]
touche ctrl+shift+F9; dormir 400; verifie "laisse passer les clics" [ "$(sous 1000 300)" != $w ]
touche ctrl+shift+F9; dormir 400; verifie "les reprend" [ "$(sous 1001 301)" = $w ]
clic 1000 300 2; absente "Capture épinglée"

xdotool mousemove 1700 300; touche ctrl+shift+F10; fenetre "Dessin en direct"; dormir 500
touche r; glisser 1400 200 1700 400; dormir 300; rouge=$(couleur 1400 300); verifie "un rectangle ($rouge)" grep -Eqx 'e[3-6]3[6-b]3[2-7]' <<< "$rouge" # à peu près : un écran à 10 bits arrondit
touche ctrl+z; dormir 300; verifie "annulé" [ "$(couleur 1400 300)" != "$rouge" ]
touche ctrl+y; dormir 300; verifie "rétabli" [ "$(couleur 1400 300)" = "$rouge" ]
touche Escape; absente "Dessin en direct"; verifie "rien ne reste" [ "$(couleur 1400 300)" != "$rouge" ]
