# Pilote

Joue un scénario sur le vrai programme, dans un **bureau Windows invisible** : rien ne s'affiche, et ni la souris, ni le clavier, ni le presse-papiers, ni les réglages de l'utilisateur ne sont touchés. Le programme reconnaît un essai à la variable `CROW_ESSAI` (`app/src/names.rs`) ; son écran est alors une fausse page dessinée par `app/src/windows/fake.rs`.

```powershell
dotnet build rust/tools/Pilote -c Release -o <dossier>
<dossier>/Pilote.exe Crow.exe scenario.txt [dossier d'essai]
```
Sans dossier d'essai, il en crée un et l'efface. Code de sortie : nombre d'échecs.

`scenarios/` garde ceux qui couvrent CROW, avec leurs fichiers ; `jouer.ps1` compile et les rejoue tous, `jouer.ps1 -Only editeur/a1` un seul. Il demande Python pour la fausse page de mise à jour.

Une commande par ligne, `#` pour un commentaire affiché, `{essai}` pour le dossier d'essai.

| Commande | Effet |
|---|---|
| `lancer [arguments]` | Lance CROW ; les fois suivantes, une seconde instance qui lui passe son ordre. Laisser ensuite `dormir 1000` |
| `dormir ms`, `fenetres`, `memoire`, `journal` | Attendre ; lister les fenêtres ; mémoire ; lignes du journal |
| `fenetre Titre` ou `fenetre Titre \| 1` | Attend cette fenêtre (la deuxième de ce nom) et lui donne le clavier |
| `absente Titre`, `fermer`, `fini` | La fenêtre a disparu ; clic sur sa croix ; CROW s'est arrêté de lui-même |
| `taille largeur hauteur` | Taille du contenu de la fenêtre |
| `retiree Titre` | La fenêtre est encore ouverte, mais retirée de l'écran le temps d'une capture |
| `copier fichier \| {essai}/clic` | Le fichier contient « x y » : un clic à cet endroit de la fausse page, pour un guide en cours |
| `fin-session` | Windows se ferme : les fenêtres sont prévenues, puis CROW est arrêté. `lancer` en rouvre un |
| `icone`, `icone menu` | Clic sur l'icône de la barre des tâches ; son menu |
| `verrouiller` | La session de Windows est verrouillée |
| `tuer` | CROW est arrêté sans être prévenu, comme par une panne. `lancer` en rouvre un |
| `lancer panne.crow`, puis `panne` | Erreur imprévue dans CROW (compilation de mise au point) ; ferme son message et vérifie qu'il s'arrête. `lancer` en rouvre un |
| `arbre` | Ce que lit un lecteur d'écran, avec les places |
| `voir texte`, `pas-voir texte`, `vaut Nom = valeur`, `clavier Nom`, `tabulation` | Vérifications sur cet arbre |
| `bouton Nom`, `viser Nom`, `ecrire Nom = texte` | Action, clavier ou valeur par le lecteur d'écran |
| `touche ctrl+maj+z entree f2`, `texte Bonjour` | Clavier de la fenêtre (français) |
| `tenir maj`, `lacher maj` | Touche tenue pendant ce que fait la souris |
| `clic x y` ou `clic Nom`, `clic-droit`, `clic-milieu`, `double-clic`, `survol`, `glisser x1 y1 x2 y2` (`glisser-milieu` : bouton du milieu), `molette x y crans` | Souris de la fenêtre, en pixels de son contenu |
| `image fichier.png` | Ce que dessine la fenêtre |
| `contient fichier = texte`, `reglage Presets.0.Name = valeur` | Contenu d'un fichier ; valeur dans `settings.json` |
| `raccourci 4` | Impr. écran arrive à CROW, avec ces modificateurs (1 Alt, 2 Ctrl, 4 Maj), par la voie du relais administrateur |
| `fichier motif`, `pas-fichier motif`, `copier de \| vers` | Fichiers, `*` accepté |

## Sous Linux

`rust/tools/pilote-linux/pilote.sh` joue un scénario sur le vrai programme, dans un **écran X11 virtuel** (Xvfb), avec un dossier personnel et un bus D-Bus provisoires. `CROW_ESSAI` n'y sert pas : tout est isolé, CROW y fait donc ce qu'il ferait sur un vrai bureau. Il n'utilise jamais `:0`, qui est le bureau de l'utilisateur, WSL compris.

```sh
cargo build -p crow-app
bash tools/pilote-linux/pilote.sh target/debug/Crow tools/pilote-linux/commandes.sh [dossier d'essai]
```
Les autres scénarios livrés : `dessus.sh` (épingle et dessin ; `COMPO=1` avec un compositeur), `film.sh` (fenêtre déplacée et recouverte), `portail.sh` (Wayland contre un faux portail, `bureau.py`, et un vrai flux PipeWire).

Il demande `xvfb`, `dbus-daemon`, `openbox`, `xdotool`, `xclip`, `imagemagick`, `x11-utils` et `x11-xserver-utils`. Le scénario est un script : aux commandes du système s'ajoutent celles-ci. Code de sortie : nombre d'échecs.

| Commande | Effet |
|---|---|
| `ecrans 2`, `bureau` | Simule deux écrans de tailles différentes (1 : un seul) ; ouvre un gestionnaire de fenêtres |
| `lancer [arguments]` | Lance CROW, sans l'attendre |
| `fenetre Titre`, `absente Titre` | Attend qu'elle se montre, son numéro est dans `$w` ; ou qu'elle disparaisse |
| `touche ctrl+shift+F11`, `clic x y [bouton]`, `glisser x1 y1 x2 y2` | Clavier et souris de l'écran virtuel |
| `image fichier.png [fenêtre]`, `couleur x y` | Ce que montre l'écran ; couleur d'un pixel |
| `verifie "ce qui est vérifié" commande…` | Réussi si la commande l'est |
| `journal`, `dormir ms`, `note texte` | Journal de CROW ; attendre ; commentaire |

`$dossier` est celui des réglages et des captures, `$PILOTE` celui de l'essai. `PROFONDEUR=30` donne un écran à 10 bits par couleur. Un réglage mal écrit dans `settings.json` remet tous les autres à leur valeur d'origine.
