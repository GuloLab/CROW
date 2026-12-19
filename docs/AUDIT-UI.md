# CROW — Audit d'interface

Snagit, ShareX et l'Outil Capture de Windows 11, comparés à CROW 0.1 le 19/12/2026. But : revoir le sélecteur, la fenêtre de l'application, l'historique et l'installeur.

## Méthode et limites

| Outil | Comment il a été étudié |
|---|---|
| Snagit 2026 (2026.4.0) | Documentation officielle seulement [S1 à S5]. Pas installé : son aspect exact n'est **pas vérifié** |
| ShareX 22.5.0 | Documentation, notes de version et code public [X1 à X3]. Pas lancé |
| Outil Capture 11.2610.23.0 | Documentation [W1, W2], et ouvert sur ce poste. Son aspect pendant le tracé n'est **pas vérifié** : il a ignoré le glisser simulé |
| CROW 0.1 | Code et captures de l'application |

Aucun code, texte ni dessin n'est repris. ShareX est sous licence GPL, Snagit est un produit commercial.

## 1. Sélecteur

| | Snagit | ShareX | Outil Capture | CROW |
|---|---|---|---|---|
| **Réticule** | Orange, avec une version simplifiée au choix [S1, S2] | Croix au centre de la zone. Lignes sur tout l'écran au choix, désactivées au départ, interrompues autour du pointeur [X3] | Non vérifié | Croix de Windows, sans ligne |
| **Loupe** | Oui ; `M` la masque, réglage pour la retirer [S1, S2] | Ronde ou carrée, 15 × 15 pixels dans 150 px au départ, taille et zoom à la molette, peut être retirée [X2, X3] | Aucune vue à l'ouverture, absente de la documentation [W1] | Carrée, 21 × 21 pixels, toujours affichée |
| **Traits** | Pointillé orange sur la fenêtre survolée [S1] | 1 px de couleur et tirets noirs par-dessus : visible sur tout fond [X3] | Non vérifié | 1 px ambre, sans contour |
| **Voile** | Non vérifié | 20 %, réglable [X3] | Oui, environ 60 % mesurés | 50 % |
| **Dimensions** | Absentes des pages lues | Position et taille de la zone ou de la fenêtre survolée [X2] | Absentes de la documentation | Sous la loupe |
| **Retouche** | Absente des pages lues | Poignées, si la capture immédiate est désactivée ; flèches de 1 ou 10 px [X1] | Non vérifié | `Alt` au relâchement, puis flèches de 1 ou 10 px |

**Décisions**
- **Garder** la capture dès le relâchement et le réglage au clavier : ShareX fait de même, et c'est le parcours le plus court.
- **Changer** les traits, parce qu'une seule couleur se perd sur un fond proche : cœur clair ou ambre, bord encre, comme le principe à deux tons de ShareX.
- **Ajouter** les lignes de repère, mais seulement avant le tracé : elles servent à aligner le premier coin, puis gênent la lecture de la zone.
- **Ajouter** des crochets aux quatre coins : ils reprennent le crochet du logo et montrent quel coin bouge.
- **Changer** la place des dimensions : sur la zone, là où l'on regarde, et non sous la loupe.
- **Ajouter** une grille et des axes dans la loupe, et `M` pour la masquer, choix mémorisé.

## 2. Fenêtre de l'application

| | Snagit | ShareX | Outil Capture | CROW |
|---|---|---|---|---|
| **Accès** | Fenêtre de capture, onglets Image, Vidéo et All-in-One, plus un onglet au bord de l'écran [S1, S2] | Fenêtre principale, liste ou vignettes [X2] | Barre en haut de l'écran : image ou vidéo, forme, outils [vu, W2] | Icône et `Impr. écran` seulement |
| **Modes** | Zone, fenêtre, plein écran, texte, menu, main levée [S1] | Zone, plein écran, écran actif, dernière zone [X1, X3] | Rectangle, fenêtre, plein écran, forme libre [W1] | Zone ou fenêtre, écran, tous, dernière zone |
| **Délai** | Compte à rebours, intervalle, horaire [S1] | Non relevé | 1 à 5 s [W1] | Aucun, prévu en M3 (CAP-13) |
| **Options visibles** | Ouvrir dans l'éditeur, copier, pointeur [S1] | Dans les réglages | Dans les réglages | Dans les réglages |

**Décisions**
- **Garder** `Impr. écran` comme chemin principal : la fenêtre ne s'interpose jamais.
- **Ajouter** une fenêtre unique. Chaque mode est un bouton qui capture aussitôt, sans choisir puis valider : un clic de moins que la fenêtre de Snagit.
- **Ajouter** le délai (3, 5 ou 10 s), utile pour les menus. CAP-13 passerait donc de M3 à M1.
- **Ajouter** « Capturer » dans l'éditeur, pour enchaîner les captures.
- **Ne pas montrer** la vidéo avant M2.

## 3. Historique

| | Snagit | ShareX | Outil Capture | CROW |
|---|---|---|---|---|
| **Emplacement** | Bandeau dans l'éditeur [S3] | Fenêtre à part, plus les tâches récentes dans la fenêtre principale [X2, X3] | Dossier Captures d'écran [W1] | Dix captures, menu de l'icône |
| **Masquer** | Bouton « Show Recent / Hide Recent » [S3] | Aperçu masquable [X2] | — | — |
| **Vignettes** | Petites, moyennes, grandes ; 1 à 200 [S2, S3] | 250 × 150, 500 chargées puis la suite [X3] | — | Très petites |
| **Actions** | Épingler, retirer du bandeau, supprimer, détails [S3] | Ouvrir, copier, dossier, favori, étiquette, renommer, supprimer [X3] | — | Ouvrir |

**Décisions**
- **Ajouter** le bandeau de Snagit dans l'éditeur, masquable par un bouton et `Ctrl+H`, choix mémorisé.
- **Ajouter** le même historique en grand dans la fenêtre de CROW, rangé par jour.
- **Garder** une seule liste, celle du dossier. Snagit distingue « retirer » et « supprimer » : deux notions pour un même geste. CROW n'aura que « Supprimer », avec confirmation.
- **Ajouter** au survol : copier, ouvrir le dossier, supprimer. Glisser une vignette dépose l'image.
- **Laisser en M5** la recherche, les étiquettes et les favoris (LIB-04, LIB-05). Les vignettes (LIB-03) passeraient en M1.

## 4. Installeur

Aujourd'hui, seule l'icône du titre est celle de CROW. Inno Setup 6.7.3 permet un thème sombre, une couleur de fond et des images sans outil supplémentaire [I1, I2].

**Décisions**
- **Changer** le fond pour l'encre et ajouter un panneau ambre avec le logo à l'accueil et à la fin.
- **Changer** la barre de progression pour l'ambre, à l'installation comme à la désinstallation.
- **Changer** l'étape « Prêt à installer », presque vide, pour un accueil avec le bouton « Installer » : toujours un seul clic.
- **Garder** tout le fonctionnement, testé en T-119.
- **Limites** : les boutons et la case cochée restent bleutés, sauf à fabriquer un style complet. En contraste élevé, Windows reprend ses propres couleurs [I1], ce qui est voulu.

## 5. Éditeur complet, barre du sélecteur et pointeur

Deuxième lot, demandé le 19/12/2026. Paint et la barre de l'Outil Capture ont été ouverts sur ce poste ; leurs menus n'ont pas été parcourus en entier.

| Fonction | Paint | Outil Capture | CROW | Décision |
|---|---|---|---|---|
| Recadrer | Oui | — | Oui | Garder |
| Redimensionner, pivoter, retourner | Oui | — | Non | **Ajouter** (WRT-19) |
| Ajouter ou coller une image | Oui | — | Non | **Ajouter** (WRT-21) |
| Sélectionner un morceau d'image | Oui | — | Non | **Ajouter** : il devient un objet, l'original reste intact |
| Crayon | Oui, et pinceaux à texture | — | Oui | Garder. **Écarter** les textures : sans usage sur une capture |
| Surligneur, étapes, masque, flou | Non vus dans le ruban | Non vérifié | Oui | Garder |
| Gomme | Oui | Non vérifié | Non | **Ajouter** : objets et morceaux de trait, jamais l'image |
| Remplissage | Oui | — | Fond des formes seulement | **Ajouter** : une forme, ou une zone de couleur unie sous forme d'objet |
| Pipette | Oui | Oui | Non | **Ajouter** (CAP-18, sans la règle) |
| Texte | Oui | — | Police et taille | **Ajouter** gras, italique, alignement |
| Formes | Plus de vingt | Non vérifié | Quatre | **Ajouter** huit formes, dont les bulles (WRT-14) |
| Épaisseur, opacité | Deux curseurs | — | Épaisseur | **Ajouter** opacité, tirets, pointillés, ombre |
| Contour et fond | Deux couleurs | — | Une couleur, fond léger | **Ajouter** deux couleurs |
| Couleurs | 20, plus dix libres et une roue | — | 8 | **Ajouter** 16 couleurs et une couleur libre avec code |
| Ordre, alignement, groupes | Par calques | — | Non | **Ajouter** (WRT-17) |
| Calques | Panneau | — | Non | **Attendre M4** (WRT-18) : chaque annotation est déjà un objet séparé |
| Zoom | Curseur et loupe | — | Molette, 100 %, ajuster | **Ajouter** curseur et loupe |
| Positions et tailles en bas | Pointeur, sélection, image | — | Image | **Ajouter** pointeur et sélection |
| Copilot | Oui | — | Non | **Écarter** : rien ne quitte la machine |
| Photo ou vidéo | — | Oui | Photo | **Ajouter** la vidéo avec M2 ; pas de bouton avant |
| Type de capture | — | Menu | Touches et trois boutons | **Ajouter** cinq boutons visibles |
| Délai dans la barre | — | Pas dans la barre | Fenêtre de CROW | **Ajouter** |
| Pointeur dans l'image | — | Non, d'après un guide [W3] | Non | **Ajouter** (CAP-14), désactivé au départ |
| Lire le texte | — | Oui | Non | **Attendre M3** (CAP-19) |

**Décisions**
- **Changer** la barre de l'éditeur en six groupes nommés. Les actions permanentes (capturer, annuler, enregistrer, copier) passent au-dessus, toujours à la même place.
- **Garder** la largeur du groupe Style quand il devient Texte : aucun outil ne bouge.
- **Replier** les groupes en menus quand la fenêtre rétrécit, au lieu de passer à la ligne.
- **Garder** Zone choisie à l'ouverture du sélecteur : une capture simple ne demande aucun geste de plus.
- **Changer** les quatre tuiles de la fenêtre de CROW pour la même largeur.

## Maquettes

1. Sélecteur : [variantes](maquettes/1-selecteur-variantes.png) et [recommandation](maquettes/1-selecteur-recommande.png)
2. [Fenêtre de CROW](maquettes/2-fenetre.png)
3. [Éditeur avec historique](maquettes/3-editeur.png), barre d'outils simplifiée : les outils actuels restent tous
4. [Installeur](maquettes/4-installeur.png) : vraies captures d'un installeur d'essai, qui n'a rien installé dans Windows
5. [Éditeur complet](maquettes/5-editeur.png), à trois largeurs et dans deux thèmes
6. [Barre du sélecteur](maquettes/6-barre-selecteur.png), sans et avec la vidéo
7. [Fenêtre de CROW](maquettes/7-fenetre.png), tuiles égales et pointeur

## Risques à mesurer

- Les lignes sur tout l'écran obligent à redessiner plus de surface à chaque mouvement. Seuil : pas plus de retard qu'aujourd'hui, environ 40 ms.
- Les vignettes de l'historique pèsent en mémoire : chargées à la demande, rendues quand la fenêtre se ferme (NFR-02).
- La fenêtre de CROW doit se cacher avant de figer les écrans, sans allonger l'ouverture du sélecteur (NFR-01).

## Sources

Consultées le 19/12/2026. La date de la page est donnée quand elle est affichée.

- S1 : [Capturer une image](https://www.techsmith.com/learn/tutorials/snagit/image-capture/)
- S2 : [Préférences de Snagit](https://www.techsmith.com/learn/tutorials/snagit/preferences/)
- S3 : [Bandeau des captures récentes](https://www.techsmith.com/learn/tutorials/snagit/recent-captures-tray/)
- S4 : [Modes de capture](https://support.techsmith.com/hc/en-us/articles/360002743452-Capture-Modes-in-Snagit-Windows), 23/08/2024
- S5 : [Versions de Snagit 2026](https://support.techsmith.com/hc/en-us/articles/42674936732685-Snagit-Windows-2026-Version-History), 06/10/2026
- X1 : [Capture de zone de ShareX](https://getsharex.com/docs/region-capture)
- X2 : [Notes de version de ShareX](https://getsharex.com/changelog), 22.1.0 à 22.5.0 (26/11/2026)
- X3 : [Code de ShareX 22.5.0](https://github.com/ShareX/ShareX/tree/v22.5.0) : `RegionCaptureOptions.cs`, `RegionSelectionOverlay.cs`, `ImageHistorySettings.cs`, `ImageHistoryWindow.axaml`
- W1 : [Utiliser l'Outil Capture](https://support.microsoft.com/en-us/windows/apps/use-snipping-tool-to-capture-screenshots)
- W2 : [Guide de l'Outil Capture](https://www.microsoft.com/en-us/windows/learning-center/how-to-use-snipping-tool-on-windows-screenshots-shortcuts-and-screen-recordings), 26/02/2026
- W3 : [Captures d'écran et enregistrements](https://www.thurrott.com/books/windows-11-field-guide/productivity-apps/338768/screenshots-and-screen-recordings-2), guide Windows 11 de Paul Thurrott, lu par un résumé de recherche
- I1 : [WizardStyle](https://jrsoftware.org/ishelp/topic_setup_wizardstyle.htm)
- I2 : [WizardBackColor](https://jrsoftware.org/ishelp/topic_setup_wizardbackcolor.htm)
