# Ligne de commande, presse-papiers, et une seule instance.
ecrans 2; bureau
xsetroot -solid '#336699'
mkdir -p "$dossier"; echo '{"FirstRunDone":true}' > "$dossier/settings.json"
decrit() { convert "$1" -depth 8 -format '%wx%h %[fx:round(255*p{5,5}.r)],%[fx:round(255*p{5,5}.g)],%[fx:round(255*p{5,5}.b)]' info:; }
attendre() { for _ in $(seq 80); do [ -s "$1" ] && { sleep 0.2; return; }; sleep 0.1; done; }
cd "$PILOTE"
verifie "aide" bash -c '"$CROW" --help | grep -q -- "--preset NOM"'
"$CROW" --capture --to > faux.txt; verifie "un ordre faux rend 2" [ $? = 2 ]
lancer --capture all --output tout.png; attendre tout.png
verifie "tous les écrans, sans instance" [ "$(decrit tout.png)" = "2240x1080 51,102,153" ]
lancer --show; fenetre CROW
xdotool mousemove 1500 500; "$CROW" --capture screen --output "écran deux.png"; attendre "écran deux.png"
verifie "l'écran de la souris" [ "$(decrit "écran deux.png")" = "960x1080 51,102,153" ]
"$CROW" --capture all --to clipboard; dormir 1500; xclip -selection clipboard -t image/png -o > copie.png
verifie "l'image copiée se relit" [ "$(decrit copie.png)" = "2240x1080 51,102,153" ]
verifie "une seule instance" [ "$(pgrep -cx Crow)" = 1 ]
