# CROW — Recette sous Linux, sur un vrai PC

Ce qu'il faut essayer pour écrire « fonctionne sous Linux », au lieu de « testé dans un Linux virtuel » ([ROADMAP](ROADMAP.md), M6). Les essais en virtuel sont dans le [PLAN](PLAN.md), T-604 à T-608.

**À noter en tête** : la distribution, le bureau (GNOME, KDE…), le nombre d'écrans et leur mise à l'échelle, la carte graphique. Le diagnostic les relève.

**États** : **Réussi**, **Échec** (avec ce qui s'est passé), **Sans objet** (par exemple les essais X11 sous une session Wayland seule).

## 1. Préparer

1. Copier sur le PC, par une clé USB par exemple, le contenu de `installer/out/linux` : le paquet `.deb`, l'AppImage, `diagnostic.sh` et `SHA256SUMS`.
2. Vérifier les fichiers : `sha256sum -c SHA256SUMS`, qui doit répondre « OK » pour chacun.
3. Installer **une** des deux formes :
   - Debian, Ubuntu et dérivées : `sudo apt install ./crow_0.5.12_amd64.deb`. GStreamer et Tesseract viennent avec, comme paquets recommandés.
   - Autres distributions : `chmod +x CROW-0.5.12-x86_64.AppImage`, puis la lancer. Filmer demande GStreamer et ses modules « base », « good », « bad », « ugly » et « libav » ; lire le texte demande Tesseract et sa langue française.
4. Lancer `sh diagnostic.sh` une première fois, CROW fermé. Il écrit `crow-diagnostic.txt` sans rien modifier ni envoyer.

Ubuntu propose deux sessions à l'écran de connexion (roue dentée en bas à droite) : « Ubuntu » (Wayland) et « Ubuntu sur Xorg » (X11). Les essais marqués **X11** ne se font que dans la seconde ; les autres, dans les deux si possible.

## 2. Essais

| N° | Session | À faire | Attendu | État |
|---|---|---|---|---|
| L-01 | les deux | Lancer CROW depuis le menu des applications | Fenêtre d'accueil ; icône près de l'horloge si le bureau en montre (GNOME : extension « AppIndicator ») | |
| L-02 | X11 | Premier lancement : accepter `Impr. écran` | La touche ouvre le sélecteur, même devant une autre application | |
| L-03 | Wayland | Réglages : copier la commande proposée et la lier à une touche dans les réglages du bureau | La touche ouvre le sélecteur | |
| L-04 | les deux | Capturer une zone, une fenêtre, un écran, tous les écrans | Images nettes, aux bonnes dimensions, sur chaque écran et à chaque mise à l'échelle | |
| L-05 | les deux | Annoter (flèche, texte, numéro), masquer une adresse, copier, coller dans LibreOffice ou GIMP | Image collée identique à l'éditeur ; le masque ne laisse rien voir | |
| L-06 | les deux | Fermer l'éditeur, rouvrir la capture depuis l'historique | Annotations et masque retrouvés, modifiables | |
| L-07 | les deux | Ouvrir sous Windows un `.crow` fait sous Linux, et l'inverse | Rien ne manque ; une police absente peut changer la largeur d'un texte | |
| L-08 | les deux | Filmer 30 secondes une vidéo avec du son, micro allumé, avec une pause | MP4 lisible ; son de l'ordinateur et voix synchrones avec l'image ; pause sans saut | |
| L-09 | X11 | Filmer en cliquant et en tapant, clics et touches affichés | Clics et touches dans la vidéo, au bon endroit | |
| L-10 | les deux | Webcam dans une vidéo, si vous le souhaitez | Image de la webcam dans le coin choisi | |
| L-11 | les deux | Copier le texte d'une zone (touche `X` du sélecteur) | Texte collé juste, accents compris | |
| L-12 | les deux | Page qui défile (touche `R`) sur une longue page de Firefox | X11 : CROW demande « Automatique » ou « Manuel » ; essayer les deux, et `Entrée` pour arrêter. Wayland : faire défiler à la main, sans question. Page entière, sans ligne doublée ni perdue | |
| L-13 | X11 | Guide d'étapes : trois clics dans les Paramètres ou le gestionnaire de fichiers, puis ✓ | Une étape par clic, nommée d'après le bouton ou le menu ; barre absente des images | |
| L-14 | X11 | Sélecteur, touche `I`, survoler un bouton puis cliquer | Le bouton seul est capturé | |
| L-15 | les deux | Épingler une capture, régler l'opacité, cliquer au travers | L'épingle reste devant ; le clic passe à la fenêtre du dessous | |
| L-16 | les deux | Dessiner sur l'écran, puis effacer | Trait visible par-dessus les fenêtres, ou sur l'image figée si le bureau ne sait pas faire | |
| L-17 | les deux | Créer un préréglage, le lancer depuis le menu de l'icône ou par `crow --preset NOM` | Capture faite selon le préréglage | |
| L-18 | les deux | Cocher le lancement à l'ouverture de session, redémarrer | CROW présent après la connexion | |
| L-19 | les deux | Dix captures fermées, CROW au repos, puis `sh diagnostic.sh mesure` (5 min sans toucher l'ordinateur) | Processeur ≤ 0,5 % ; mémoire ≤ 150 Mo ; aucune connexion réseau | |
| L-20 | les deux | Désinstaller : `sudo apt remove crow`, ou supprimer l'AppImage | CROW disparaît du menu ; vos captures restent dans `~/.local/share/CROW` | |
| L-21 | les deux | Quand une version plus récente est publiée avec son AppImage : Réglages, « Chercher une nouvelle version », puis « Télécharger et installer » depuis l'AppImage | CROW se ferme, puis se rouvre dans la nouvelle version, réglages et captures gardés. Avec le `.deb` : la version est annoncée, avec le lien vers GitHub | |
| L-22 | les deux | Dans la découpe d'une vidéo, « Exporter… » : un fichier par format proposé, avec l'encodeur « Carte graphique » s'il n'est pas grisé | Chaque fichier s'ouvre dans un lecteur ; le poids est proche de celui annoncé | |
| L-23 | Wayland, deux écrans | Filmer « Tous les écrans » en ne partageant qu'un écran ; recommencer et partager les deux ; recommencer encore | 1 : message « Un écran n'est pas partagé ». 2 : le bureau repose la question, les deux écrans sont dans la vidéo. 3 : plus de question, les deux écrans y sont | |

## 3. Ce qu'il faut renvoyer

- `crow-diagnostic.txt`, après l'avoir relu : le dossier personnel et le nom de la machine y sont masqués, mais le journal de CROW peut citer des noms de fichiers.
- Pour chaque essai, son état et, en cas d'échec, ce qui s'est passé.
- Aucune capture qui montre une information privée.

Le résultat met à jour le tableau du [PRD § 13](PRD.md) et les mesures de l'[ARCHITECTURE § 18](ARCHITECTURE.md).
