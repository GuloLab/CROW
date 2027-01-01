# CROW — PRD

**Capture, Record, Overlay, Write.** Logiciel Windows de capture d'écran, d'enregistrement vidéo et d'annotation.

Documents liés : [ARCHITECTURE](ARCHITECTURE.md), [ROADMAP](ROADMAP.md), [PLAN](PLAN.md).
Les identifiants (`CAP-01`, `M1`, `T-101`…) sont communs aux quatre documents.

## 1. Problème

Expliquer quelque chose à l'écran demande aujourd'hui plusieurs outils : un pour capturer, un pour annoter, un pour filmer, un pour garder une image sous les yeux. Snagit réunit la plupart de ces fonctions, dans un produit commercial tourné vers le partage en ligne. L'Outil Capture de Windows couvre le geste de base, sans éditeur de schémas ni projet rouvrable.

CROW réunit les quatre gestes dans une application locale, déclenchée par la touche `Impr. écran`.

## 2. Utilisateurs cibles

| Profil | Besoin principal |
|---|---|
| Utilisateur quotidien | Capturer, entourer, coller dans une conversation en quelques secondes |
| Rédacteur de documentation | Étapes numérotées, style constant, reprise d'une capture plus tard |
| Support et formation | Filmer une manipulation avec la voix, les clics et les touches visibles |
| Développeur, testeur | Pixels exacts, capture épinglée, masquage sûr des secrets |

## 3. Principes produit

1. **Une touche suffit.** `Impr. écran`, un geste, l'image est dans le presse-papiers et dans l'éditeur.
2. **Tout reste modifiable.** Une annotation n'est jamais fondue dans l'image avant l'export.
3. **Ce qui est masqué l'est vraiment.** Un export ne permet pas de retrouver le contenu caché.
4. **Rien ne quitte la machine** sans action explicite.
5. **Un échec se voit.** CROW affiche une raison, jamais une image noire silencieuse.

## 4. Non-objectifs

- Compte, partage en ligne, synchronisation, collaboration, télémétrie.
- Montage vidéo multipiste, sous-titres ou résumés par IA.
- Mobile, Windows 10, Windows ARM64.
- Linux n'est plus écarté : jalon M6, décrit au § 13. macOS l'est de nouveau (20/12/2026) : sans Mac, ni la capture ni la vidéo ne peuvent y être écrites et essayées. L'éditeur, l'historique, la capture et la vidéo sous Linux existent en développement ; aucune version n'est distribuée.
- Contournement des protections de contenu (DRM, fenêtres protégées).
- Système d'extensions.
- Capture depuis une imprimante virtuelle, un scanner ou en accéléré (time-lapse).

## 5. Parité avec Snagit

Colonne Snagit : fonctions relevées en décembre 2026 sur la [page des fonctions](https://www.techsmith.com/snagit/features/) et l'[historique des versions Windows 2026](https://support.techsmith.com/hc/en-us/articles/42674936732685-Snagit-Windows-2026-Version-History). « À vérifier » : absent de ces pages, sans preuve que la fonction n'existe pas.

| Fonction | Snagit | CROW | Jalon |
|---|---|---|---|
| Zone, fenêtre, écran | Oui | CAP-01 à CAP-04 | M1 |
| Dernière zone | À vérifier | CAP-05 | M1 |
| Élément d'interface | Oui | CAP-11 | M3 |
| Défilement | Oui | CAP-12 | M3 |
| Capture retardée | Oui | CAP-13 | M1 |
| Préréglages et raccourcis | Oui | TRG-04, CAP-16 | M1, M3 |
| Vidéo, son système, micro | Oui | REC-01, REC-02 | M2 |
| Webcam incrustée | Oui | OVL-05 | M2 |
| Clics et curseur mis en valeur | Oui | OVL-06 | M2 |
| Touches pressées affichées | À vérifier | OVL-07 | M2 |
| Découpe vidéo, GIF, réglages d'export | Oui | REC-08, REC-09, REC-12 | M2 |
| Dessin à l'écran pendant l'enregistrement | Oui | OVL-04 | M3 |
| Capture épinglée au premier plan | À vérifier | OVL-02 | M3 |
| Flèches, formes, texte, étapes | Oui | WRT-02 à WRT-04 | M1 |
| Flou, masquage | Oui | WRT-06, WRT-07 | M1 |
| Bulles | Oui | WRT-14 | M1 |
| Tampons, loupe | Oui | WRT-15 | M4 |
| Projecteur | Mac seulement | WRT-15 | M4 |
| Connecteurs entre formes | À vérifier | WRT-16 | M4 |
| Suppression d'une bande | Oui | WRT-20 | M4 |
| Styles et thèmes | Oui | WRT-22 | M4 |
| Export WebP, PDF | Oui | WRT-23 | M4 |
| Reconnaissance de texte | Oui | CAP-19 | M3 |
| Masquage automatique | Oui | WRT-24 | M5 |
| Bibliothèque, étiquettes, recherche | Oui | LIB-03, LIB-04 | M1, M5 |
| Capture d'étapes | Oui | CAP-20 | M5 |
| Modèles de mise en page | Oui | WRT-26 | M5 |
| Déplacement intelligent, simplification, arrière-plan supprimé | Oui | Écarté (§ 10) | — |
| Partage en ligne, Camtasia, IA vidéo | Oui | Non-objectif | — |

## 6. Exigences

**Priorités.** *Must* : le jalon n'est pas livrable sans elle. *Should* : prévue dans le jalon, peut glisser au suivant. *Could* : seulement si le reste est terminé.

### 6.1 Liste

| ID | Exigence | Priorité | Jalon |
|---|---|---|---|
| TRG-01 | `Impr. écran` ouvre le sélecteur depuis toute application, programmes administrateur compris | Must | M1 |
| TRG-02 | Touche prise à l'Outil Capture avec accord, sans modifier Windows, rendue à la fermeture | Must | M1 |
| TRG-03 | Icône de zone de notification avec menu des actions | Must | M1 |
| TRG-04 | Raccourcis reconfigurables par action, conflits signalés | Must | M1 |
| TRG-05 | Lancement au démarrage de Windows, en option, désactivé par défaut | Should | M1 |
| TRG-06 | Une seule instance par session | Must | M1 |
| TRG-07 | Ligne de commande pour automatiser les captures | Could | M5 |
| TRG-08 | Fenêtre de CROW : modes de capture, vidéo, délai, historique, réglages | Must | M1 |
| TRG-09 | Mise à jour depuis GitHub, avec accord ; vérification au lancement en option, désactivée par défaut | Should | M5 |
| CAP-01 | Zone libre | Must | M1 |
| CAP-02 | Fenêtre, avec surbrillance au survol | Must | M1 |
| CAP-03 | Un écran au choix | Must | M1 |
| CAP-04 | Tous les écrans | Must | M1 |
| CAP-05 | Dernière zone | Should | M1 |
| CAP-06 | Exactitude au pixel sur écrans multiples, échelles mixtes et coordonnées négatives | Must | M1 |
| CAP-07 | Lignes de repère, loupe masquable, dimensions en pixels, ajustement au clavier | Must | M1 |
| CAP-08 | Image figée avant l'overlay ; menus et infobulles capturables | Must | M1 |
| CAP-09 | Message explicite pour les contenus refusés par Windows | Must | M1 |
| CAP-10 | Conversion HDR vers SDR fidèle | Must | M1 |
| CAP-11 | Élément d'interface sous le curseur | Should | M3 |
| CAP-12 | Défilement vertical, automatique ou manuel | Must | M3 |
| CAP-13 | Capture retardée (3, 5 ou 10 s) | Should | M1 |
| CAP-14 | Pointeur inclus ou non, objet séparé, déplaçable ou supprimable après capture | Should | M1 |
| CAP-15 | Ratio ou taille fixe | Should | M3 |
| CAP-16 | Préréglages : mode, options, destination, raccourci | Should | M3 |
| CAP-17 | Fenêtre complète même partiellement recouverte, coins propres | Should | M3 |
| CAP-18 | Règle en pixels ; la pipette de couleur est déjà dans l'éditeur (M1) | Could | M3 |
| CAP-19 | Copier le texte d'une zone (OCR local) | Should | M3 |
| CAP-20 | Capture d'étapes, exportée en guide Markdown ou HTML | Could | M5 |
| CAP-21 | Recapturer : remplacer l'image d'un projet en gardant ses annotations | Could | M5 |
| REC-01 | Enregistrer une zone, une fenêtre ou un écran en MP4 | Must | M2 |
| REC-02 | Son système et micro, séparément ou ensemble | Must | M2 |
| REC-03 | Compte à rebours, pause, reprise | Must | M2 |
| REC-04 | Son et image synchronisés sur la durée | Must | M2 |
| REC-05 | Encodage matériel, repli logiciel automatique | Must | M2 |
| REC-06 | Vidéo récupérable après arrêt brutal ou disque plein | Must | M2 |
| REC-07 | Indicateur d'enregistrement toujours visible | Must | M2 |
| REC-08 | Découpe du début, de la fin et d'un passage | Must | M2 |
| REC-09 | Export GIF | Should | M2 |
| REC-10 | Poursuite après changement ou débranchement d'un périphérique audio | Should | M2 |
| REC-11 | Choix de la cadence (30 ou 60) et de la qualité (3 niveaux) | Should | M2 |
| REC-12 | Export réglable d'une vidéo : format, compression, taille d'image, cadence, encodeur, son | Should | M2 |
| OVL-01 | Overlay de sélection couvrant tous les écrans | Must | M1 |
| OVL-02 | Capture épinglée : premier plan, opacité, zoom, clic traversant | Must | M3 |
| OVL-03 | Dessin en direct sur l'écran | Must | M3 |
| OVL-04 | Dessin en direct inclus dans la vidéo | Should | M3 |
| OVL-05 | Webcam incrustée, position, taille et forme réglables | Should | M2 |
| OVL-06 | Clics et curseur mis en valeur | Should | M2 |
| OVL-07 | Touches pressées affichées, sur activation | Should | M2 |
| OVL-08 | Barre de contrôle d'enregistrement absente de la vidéo | Must | M2 |
| WRT-01 | Sélectionner, déplacer, redimensionner, restyler, supprimer toute annotation | Must | M1 |
| WRT-02 | Flèche, ligne, rectangle, ellipse | Must | M1 |
| WRT-03 | Texte | Must | M1 |
| WRT-04 | Étapes numérotées automatiquement | Must | M1 |
| WRT-05 | Surligneur et dessin libre | Should | M1 |
| WRT-06 | Masquage opaque irréversible à l'export | Must | M1 |
| WRT-07 | Flou et pixellisation, présentés comme effets visuels | Should | M1 |
| WRT-08 | Recadrage non destructif | Must | M1 |
| WRT-09 | Annulation et rétablissement sans limite pendant la session | Must | M1 |
| WRT-10 | Copie dans le presse-papiers | Must | M1 |
| WRT-11 | Export PNG et JPG | Must | M1 |
| WRT-12 | Glisser-déposer vers une autre application | Should | M1 |
| WRT-13 | Projet `.crow` rouvrable avec ses annotations | Must | M1 |
| WRT-14 | Bulles | Should | M1 |
| WRT-15 | Tampons, loupe, projecteur | Should | M4 |
| WRT-16 | Connecteurs qui suivent les formes reliées | Must | M4 |
| WRT-17 | Aimantation ; l'alignement et les groupes sont déjà dans l'éditeur (M1) | Must | M4 |
| WRT-18 | Calques : visibilité, verrouillage ; l'ordre est déjà dans l'éditeur (M1) | Should | M4 |
| WRT-19 | Redimensionnement de l'image, bordure et ombre autour d'elle ; la rotation est déjà dans l'éditeur (M1) | Should | M4 |
| WRT-20 | Suppression d'une bande horizontale ou verticale | Should | M4 |
| WRT-21 | Nouvelle capture depuis le presse-papiers ; l'ajout d'images est déjà dans l'éditeur (M1) | Should | M4 |
| WRT-22 | Styles et thèmes réutilisables | Should | M4 |
| WRT-23 | Export WebP et PDF | Should | M4 |
| WRT-24 | Données sensibles détectées localement et proposées au masquage | Could | M5 |
| WRT-25 | Canevas vierge pour un schéma sans capture | Could | M4 |
| WRT-26 | Modèles combinant plusieurs captures | Could | M5 |
| WRT-27 | Purge définitive des pixels masqués ou hors cadre d'un projet | Should | M1 |
| LIB-01 | Sauvegarde automatique et liste des captures récentes | Must | M1 |
| LIB-02 | Récupération après plantage | Must | M1 |
| LIB-03 | Historique en vignettes, que l'on peut masquer | Must | M1 |
| LIB-04 | Recherche et étiquettes | Should | M5 |
| LIB-05 | Recherche dans le texte des captures | Could | M5 |

### 6.2 Critères d'acceptation des Must

#### Déclenchement

- **TRG-01** — Étant donné CROW installé et lancé, quand j'appuie sur `Impr. écran` devant une application ordinaire ou un programme administrateur, alors le sélecteur s'ouvre, répond au clavier, et l'Outil Capture ne s'ouvre pas. L'écran d'autorisation de Windows reste hors de portée.
- **TRG-02** — Étant donné un premier lancement, quand j'accepte la proposition, alors `Impr. écran` ouvre CROW. Quand je refuse, la touche reste à Windows et un raccourci de remplacement m'est proposé. Quand CROW est fermé ou désinstallé, la touche ouvre de nouveau l'Outil Capture. Dans tous les cas, aucun réglage Windows n'est modifié.
- **TRG-03** — Étant donné CROW lancé, quand j'ouvre le menu de l'icône, alors je peux capturer, ouvrir une capture récente, la fenêtre de CROW ou les réglages, et quitter.
- **TRG-04** — Étant donné les réglages ouverts, quand je choisis un raccourci déjà pris, alors CROW le refuse, le dit, et l'ancien raccourci reste actif.
- **TRG-06** — Étant donné CROW lancé, quand je le relance, alors aucun second processus ne subsiste et la fenêtre de CROW s'ouvre dans l'instance existante.
- **TRG-08** — Étant donné la fenêtre de CROW ouverte, quand je choisis un mode, alors la capture se fait sans autre validation et la fenêtre n'y figure pas. Elle ne s'ouvre ni au démarrage de Windows ni sur `Impr. écran`.

#### Capture

- **CAP-01** — Étant donné le sélecteur ouvert, quand je trace un rectangle puis relâche, alors l'image contient exactement les pixels du rectangle affiché.
- **CAP-02** — Étant donné le sélecteur ouvert, quand je survole une fenêtre puis clique, alors son cadre visible est mis en évidence puis capturé, sans l'ombre ni la bordure invisible.
- **CAP-03** — Étant donné plusieurs écrans, quand je choisis « Écran » sur l'un d'eux, alors l'image a la définition native de cet écran.
- **CAP-04** — Étant donné plusieurs écrans, quand je choisis « Tous », alors l'image couvre le bureau virtuel et les zones hors écran sont transparentes.
- **CAP-06** — Étant donné des écrans à 100 % et 150 %, dont un à gauche du principal, quand je capture une mire de 200 × 100 pixels physiques sur chacun, alors chaque image fait 200 × 100 et correspond à la mire pixel pour pixel.
- **CAP-07** — Étant donné une sélection en cours, quand j'utilise les flèches, alors le bord actif bouge de 1 pixel, ou de 10 avec `Maj` ; la loupe et les dimensions se mettent à jour. Les traits se distinguent sur un fond clair, sombre ou chargé, et aucun ne couvre la zone choisie. `M` masque la loupe, et ce choix est gardé.
- **CAP-08** — Étant donné un menu contextuel ouvert, quand j'appuie sur `Impr. écran`, alors le menu figure dans l'image figée.
- **CAP-09** — Étant donné une fenêtre signalée par Windows comme protégée, quand je la capture, alors CROW indique qu'elle est protégée au lieu de livrer une image noire sans explication. Pour un contenu protégé non signalé par Windows, comme une vidéo en ligne, une image dont la moitié centrale est noire à 98 % ou plus déclenche un avertissement.
- **CAP-10** — Étant donné un écran en mode HDR affichant une mire SDR, quand je la capture, alors chaque canal diffère d'au plus 3 sur 255 de la mire source. Un contenu HDR plus lumineux que le blanc SDR garde sa teinte au lieu de virer au blanc.
- **CAP-12** — Étant donné une page web de cinq hauteurs d'écran avec en-tête fixe, quand je lance la capture par défilement, alors l'image contient toute la page, sans ligne dupliquée ni manquante, et l'en-tête une seule fois. En cas d'échec d'assemblage, la partie réussie est conservée et l'interruption annoncée. Avant de commencer, CROW demande si le défilement est automatique ou manuel ; `Entrée` l'arrête et ouvre l'image.

#### Record

- **REC-01** — Étant donné une zone, une fenêtre ou un écran choisi, quand j'enregistre 30 secondes puis arrête, alors un MP4 H.264 lisible dans le Lecteur multimédia Windows est produit, d'une durée de 30 s ± 0,2 s.
- **REC-02** — Étant donné les sources système et micro, quand j'active l'une, l'autre, les deux ou aucune, alors la vidéo contient exactement les sources choisies.
- **REC-03** — Étant donné un enregistrement, quand je mets en pause 10 s puis reprends, alors ces 10 s sont absentes et le son reste synchronisé.
- **REC-04** — Étant donné un métronome audiovisuel filmé 60 minutes, quand je mesure l'écart au début et à la fin, alors la dérive ne dépasse pas 40 ms.
- **REC-05** — Étant donné un encodeur matériel indisponible, quand je lance un enregistrement, alors il démarre en logiciel et CROW le signale.
- **REC-06** — Étant donné un enregistrement de 5 minutes, quand le processus est tué, alors CROW propose au lancement suivant une vidéo lisible à laquelle il manque au plus 10 s. Quand le disque passe sous 500 Mo libres, l'enregistrement s'arrête proprement et le fichier est lisible.
- **REC-07** — Étant donné un enregistrement ou une pause, quand je regarde l'écran, alors la barre de contrôle ou, si elle est masquée, l'icône de notification indique l'état.
- **REC-08** — Étant donné une vidéo, quand je retire le début, la fin et un passage puis exporte, alors le résultat respecte les repères à une image près et l'original est conservé.
- **REC-12** — Étant donné une vidéo, découpée ou non, quand je choisis « Exporter… », un format, une compression, une taille d'image, une cadence et un son, alors le fichier a exactement ces caractéristiques et la durée gardée à une image près, l'image n'est jamais agrandie et l'original est conservé. Un format que l'ordinateur ne sait pas encoder est grisé et dit pourquoi. La taille annoncée avant l'export est juste à 15 % près ; une taille de fichier demandée n'est pas dépassée : si elle est intenable, CROW le dit et n'écrit rien.

#### Overlay

- **OVL-01** — Étant donné plusieurs écrans, quand le sélecteur s'ouvre, alors chacun est couvert par son image figée ; `Échap` ferme tout sans rien modifier.
- **OVL-02** — Étant donné une capture épinglée, quand je change l'opacité ou le zoom, alors elle reste au premier plan. Quand j'active le clic traversant, les clics atteignent l'application dessous et un raccourci permet de désactiver ce mode.
- **OVL-03** — Étant donné le dessin en direct actif, quand je trace puis appuie sur `Échap`, alors les traits disparaissent et l'application dessous retrouve souris et clavier.
- **OVL-08** — Étant donné un enregistrement d'écran, quand la barre de contrôle est dans la zone filmée, alors elle n'apparaît sur aucune image de la vidéo.

#### Write

- **WRT-01** — Étant donné un projet rouvert, quand je clique sur une annotation, alors je peux la déplacer, la redimensionner, changer son style ou la supprimer.
- **WRT-02** — Étant donné l'outil flèche, ligne, rectangle ou ellipse, quand je glisse sur l'image, alors la forme apparaît en direct ; `Maj` contraint l'angle ou les proportions.
- **WRT-03** — Étant donné l'outil texte, quand je saisis du texte accentué sur plusieurs lignes, alors il est rendu à l'identique dans l'éditeur et dans l'export.
- **WRT-04** — Étant donné trois étapes posées, quand je supprime la deuxième, alors la troisième devient 2.
- **WRT-06** — Étant donné un texte recouvert d'un masque, quand j'exporte ou copie l'image, alors tous les pixels de la zone ont la couleur du masque et le fichier ne contient ni original, ni vignette, ni métadonnée textuelle.
- **WRT-08** — Étant donné une image recadrée et enregistrée en projet, quand je la rouvre, alors je peux rétablir le cadre d'origine.
- **WRT-09** — Étant donné 200 modifications, quand j'annule 200 fois puis rétablis 200 fois, alors les états initial et final sont retrouvés à l'identique.
- **WRT-10** — Étant donné une image annotée, quand je fais `Ctrl+C` sans sélection, alors elle se colle dans Word, Paint et un navigateur.
- **WRT-11** — Étant donné une image annotée, quand j'exporte en PNG, alors le fichier relu est identique au rendu de l'éditeur à 100 % ; seul le lissage du bord des annotations peut différer, l'écran étant dessiné par la carte graphique. En JPG, la qualité est réglable.
- **WRT-13** — Étant donné un projet enregistré, quand je le rouvre, alors image, annotations, recadrage et ordre sont identiques. Un fichier corrompu ou trop récent produit un message, sans plantage ni écrasement.
- **WRT-16** — Étant donné deux formes reliées, quand j'en déplace une, alors le connecteur suit. Quand j'en supprime une, son extrémité devient libre.
- **WRT-17** — Étant donné plusieurs formes, quand je les aligne ou les groupe, alors elles s'alignent au pixel et le groupe se déplace d'un bloc.

#### Bibliothèque

- **LIB-01** — Étant donné une capture réalisée, quand je ferme l'éditeur sans enregistrer, alors elle figure dans « Récentes » et se rouvre avec ses annotations.
- **LIB-02** — Étant donné une annotation posée depuis plus de 3 s, quand le processus est tué puis relancé, alors CROW propose de rouvrir le projet avec cette annotation.
- **LIB-03** — Étant donné 500 captures, quand j'affiche l'historique, alors il défile sans à-coup. Je peux rouvrir une capture avec ses annotations, la copier, la glisser dans une autre application, ouvrir son dossier ou la supprimer après confirmation. Masqué, il le reste au lancement suivant. Les vidéos y figurent avec leur durée et les mêmes actions.

## 7. Parcours clés

**Premier lancement.** CROW démarre dans la zone de notification. Une fenêtre propose *Utiliser Impr. écran avec CROW* ou *Choisir un autre raccourci*. Une capture d'essai termine le parcours.

**Capture annotée puis collée.** `Impr. écran` → l'écran se fige → glisser pour une zone ou cliquer pour une fenêtre → l'image est copiée et l'éditeur s'ouvre → flèche et texte → `Ctrl+C` → coller ailleurs. Le projet est déjà sauvegardé.

**Enregistrement.** `Ctrl+Impr. écran` → choix de la zone, du son et de la webcam → compte à rebours de 3 s → barre de contrôle → arrêt → aperçu avec découpe → MP4 ou GIF, ou « Exporter… » pour choisir ses réglages.

**Capture épinglée.** Depuis le sélecteur ou l'éditeur, *Épingler* → l'image flotte à son emplacement d'origine → molette pour zoomer, `Ctrl+molette` pour l'opacité → double-clic pour l'éditer, clic du milieu pour fermer.

### Raccourcis par défaut

| Raccourci | Action | Jalon |
|---|---|---|
| `Impr. écran` | Sélecteur | M1 |
| `Maj+Impr. écran` | Dernière zone | M1 |
| `Ctrl+Impr. écran` | Démarrer ou arrêter l'enregistrement | M2 |
| `Ctrl+Maj+Impr. écran` | Dessin en direct | M3 |
| `Ctrl+Maj+F8` | Mettre la vidéo en pause, ou la reprendre | M2 |
| `Ctrl+Maj+F9` | Captures épinglées : laisser passer les clics, ou les reprendre | M3 |
| `Alt+Impr. écran`, `Win+Impr. écran`, `Win+Maj+S` | Laissés à Windows | — |

## 8. Exigences non fonctionnelles

Les seuils sont des cibles ; une cible intenable est révisée ici, avec la mesure. Les prototypes de M0 tiennent NFR-01 à NFR-04 ; chaque jalon les remesure sur l'application.

| ID | Exigence | Seuil | Mesure | Jalon |
|---|---|---|---|---|
| NFR-01 | Délai entre la touche et l'overlay | p95 ≤ 200 ms, trois écrans | `Stopwatch` de la réception de la touche par le hook au premier rendu, 50 essais | M1 |
| NFR-02 | Mémoire privée au repos | ≤ 150 Mo, 1 min après dix captures fermées | Gestionnaire des tâches | M1 |
| NFR-03 | Images perdues en vidéo | ≤ 1 % en 1440p à 60 images/s pendant 10 min | Compteur interne, contrôlé sur le fichier | M2 |
| NFR-04 | Dérive audio/image | ≤ 40 ms après 60 min | Métronome audiovisuel | M2 |
| NFR-05 | Clavier | Capture, outils, export et réglages utilisables sans souris ; focus visible | Parcours de recette sans souris | M1 |
| NFR-06 | Contraste | ≥ 4,5:1 pour le texte, ≥ 3:1 pour les icônes, les cinq thèmes de la charte et contraste élevé | Calcul sur les couleurs du thème | M1 |
| NFR-07 | Processeur au repos | ≤ 0,5 % en moyenne sur 5 min | Analyseur de performances | M1 |
| NFR-08 | Réseau | Aucune connexion ouverte, sauf vers GitHub pour une mise à jour demandée ou une vérification activée (TRG-09) | Connexions du programme relevées pendant la recette | M1 |
| NFR-09 | Fluidité de l'éditeur | p95 ≤ 16 ms par rendu, image 3440 × 1440, 100 annotations | `Stopwatch` autour du rendu | M1 |
| NFR-10 | Langue | Aucun texte d'interface hors fichier de ressources | Recherche dans le code | M1 |

## 9. Améliorations évaluées

| Idée | Décision | Justification |
|---|---|---|
| OCR d'une zone | M3 (CAP-19) | Forte valeur, moteur fourni par Windows |
| Recherche dans le texte | M5 (LIB-05) | Utile seulement avec la bibliothèque |
| Détection des données sensibles | M5 (WRT-24) | Dépend de l'OCR ; aide au masquage, jamais une garantie |
| Capture d'étapes | M5 (CAP-20) | Vrai gain pour la documentation, mais assemble des briques à stabiliser d'abord |
| Pipette et règle | Pipette en M1, dans l'éditeur ; règle en M3 (CAP-18) | Peu coûteux, la loupe existe déjà |
| Comparaison avant/après | Rejet | Deux images côte à côte (WRT-21) couvrent le besoin |
| Réédition du texte reconnu | Rejet | Retrouver la police et le fond est coûteux et peu fiable ; masque et texte suffisent |
| Modèles de mise en page | M5 (WRT-26) | Confort, après l'incrustation d'images |
| Ligne de commande | M5 (TRG-07) | Petit public, faible effort une fois les modes stables |

**Propositions supplémentaires**

| Proposition | Décision | Avantage |
|---|---|---|
| Recapturer en gardant les annotations | M5 (CAP-21) | Met à jour une documentation sans tout redessiner |
| Masquage opaque distinct du flou | M1 (WRT-06, WRT-07) | Évite de croire qu'un flou protège un mot de passe |
| Canevas vierge | M4 (WRT-25) | Schéma sans capture, coût presque nul après les connecteurs |
| Copie exclue du presse-papiers infonuagique | M1 (WRT-10) | Tient la promesse locale même si Windows synchronise le presse-papiers |

## 10. Fonctions écartées

| Fonction | Raison |
|---|---|
| Déplacement intelligent, simplification, suppression d'arrière-plan | Nécessitent des modèles de vision ; hors du geste « capturer, annoter, partager » |
| Export d'un guide d'étapes en PDF | Le guide HTML s'imprime en PDF depuis un navigateur ; WRT-23 couvre les images |
| Défilement horizontal | Cas rare ; à reconsidérer après CAP-12 |

## 11. Risques

| Risque | Effet | Réponse |
|---|---|---|
| Windows retire le hook clavier, ou un antivirus le bloque | Le geste principal échoue | Hook minimal, réinstallé régulièrement ; autre raccourci proposé |
| `Impr. écran` non livrée à CROW devant un programme administrateur (constaté, P-01) | Geste inopérant dans ce cas | Relais administrateur minimal, reçu 13 fois sur 13 en prototype |
| Synchronisation audio dérivante | Enregistrements longs inutilisables | Correction continue, 1,2 ms de dérive en 60 min (P-06) ; micro à revérifier en M2 |
| Vidéo perdue lors d'un plantage | Perte de données | Écriture en MP4 fragmenté, validée par P-05 |
| Windows impose de nouveau sa bordure de capture | Gêne visuelle | Retirée aujourd'hui sans autorisation (P-04) ; acceptée si cela change |
| Assemblage du défilement peu fiable | Images défectueuses | Mode manuel, résultat partiel conservé |
| Périmètre trop large | Rien d'utilisable | M1 utilisable seul ; aucun ajout sans retrait |

## 12. Hypothèses et questions ouvertes

**Hypothèses**
- Usage personnel, un seul utilisateur, Windows 11 24H2 ou ultérieur, x64.
- L'image est copiée automatiquement dès la capture ; réglage désactivable.
- Des captures qui s'enchaînent s'ouvrent dans le même éditeur, le dernier utilisé ; les précédentes restent dans l'historique. Pour en voir deux à la fois, ouvrir la seconde depuis la fenêtre de CROW.
- Le son système et le micro sont mixés sur une seule piste.

**Questions ouvertes** (ne bloquent ni M0 ni M1)
- Linux : sur quelle machine réelle essayer ? Sans elle, cette version reste « testée en virtuel », jamais « compatible ».
- Le logiciel sera-t-il distribué à d'autres personnes ? Si oui, une signature de code payante devient nécessaire.

## 13. Linux (M6)

**Objectif.** Les mêmes gestes et les mêmes fichiers `.crow` qu'avec Windows, dont la version ne change pas.

**État.** L'éditeur, l'historique, la capture d'image, les raccourcis, l'icône de notification, les épingles, le dessin à l'écran, la vidéo, le texte d'une image, la page qui défile, les guides et les préréglages fonctionnent dans un Linux virtuel (X11, GNOME et Sway sans écran ; la vidéo n'a pas pu l'être sous Sway). Pour le reste, le tableau dit ce que la documentation permet d'attendre ; **rien n'a été essayé sur une vraie machine Linux**. macOS n'est pas visé.

**oui** : attendu comme sur Windows. **accord** : oui, après une autorisation demandée par le système. **réduit** : repli indiqué. **non** : impossible sans contourner le système. **?** : à prouver au lot indiqué.

| Fonction | Linux X11 | Wayland GNOME | Wayland KDE | Repli ou condition |
|---|---|---|---|---|
| Éditeur, schémas, masques, exports, `.crow`, historique, recherche, guides | oui | oui | oui | Code commun. Une police absente est remplacée : le texte change de largeur |
| Zone, écran, tous les écrans, dernière zone (CAP-01, 03 à 05) | oui | accord | accord | Wayland : le portail du système fournit l'image |
| Fenêtre au survol (CAP-02) | oui | réduit | réduit | Wayland ne donne pas la liste des fenêtres : zone à tracer |
| Fenêtre recouverte (CAP-17) | réduit | réduit | réduit | Linux : ce qui est visible |
| Élément d'interface (CAP-11) | oui | non | non | X11 : par l'accessibilité du bureau ; une application qui ne la fournit pas ne montre que sa fenêtre. Wayland : zone libre, et le sélecteur le dit avec `I` |
| Défilement (CAP-12) | oui | réduit | réduit | X11 : automatique ou manuel, la barre est effacée de l'image si elle est sur la zone. Wayland : l'utilisateur fait défiler ; la barre se tient hors de la zone, sinon CROW refuse avant la question du bureau |
| Guide d'étapes (CAP-20) | oui | non | non | X11 : chaque clic est une étape, nommée par l'accessibilité (bouton, menu). Wayland ne dit pas où l'on clique : « Guide d'étapes » grisé, avec la raison |
| Préréglages (CAP-16) | oui | réduit | réduit | Wayland : `crow --preset NOM` à lier à une touche dans les réglages du bureau |
| Pointeur à part (CAP-14) | oui | non | non | Wayland : sans pointeur, et CROW le dit |
| HDR (CAP-10) | non | non | non | Image SDR du système |
| Contenus protégés signalés (CAP-09) | non | non | non | Zone noire sans message |
| Texte d'une zone, données sensibles (CAP-19, WRT-24) | oui | oui | oui | Tesseract et ses langues à installer ; sans lui, CROW dit quoi installer et cache la lecture des captures |
| Touche par défaut (TRG-01) | oui | réduit | réduit | X11 : si le bureau garde la touche, `Ctrl+Maj+F11` la remplace. Wayland : commande à lier dans les réglages du bureau ; le portail de raccourcis reste à faire |
| Épingles, opacité, clic traversant (OVL-02) | oui | oui | ? | Par XWayland ; KDE à essayer. Sway : toujours au centre de l'écran |
| Dessin à l'écran (OVL-03) | oui | oui | ? | KDE à essayer. Sans transparence, ou sous Sway, i3 et Hyprland : dessin sur l'image figée |
| Vidéo MP4, GIF, découpe, export réglable (REC-01, 08, 09, 12) | oui | accord | accord | GStreamer à installer sous Linux ; CROW dit ce qui manque. Wayland : la fenêtre à filmer se choisit dans la question du bureau |
| Son de l'ordinateur, micro (REC-02) | oui | oui | oui | — |
| Webcam (OVL-05) | oui | oui | oui | Linux : aperçu pendant le compte à rebours seulement, et pas sous Wayland |
| Clics et touches montrés (OVL-06, OVL-07) | oui | non | non | Wayland réserve ces informations à l'application active. X11 : un appui plus court qu'une image n'est pas vu |
| Barre absente de la vidéo (OVL-08) | réduit | réduit | réduit | Linux : barre hors de la zone ; sans place, l'icône, le raccourci ou `crow --record` arrêtent la vidéo |
| Lancement à l'ouverture de session (TRG-05) | oui | oui | oui | — |
| Mise à jour depuis GitHub (TRG-09) | oui | oui | oui | AppImage remplacée puis rouverte depuis les réglages ; paquet `.deb` : nouvelle version annoncée, à installer à la main |

Autres bureaux Wayland : au cas par cas. Sans portail de raccourcis, la ligne de commande de CROW se lie à une touche dans les réglages du bureau. Le relais administrateur n'existe que sur Windows.

**Règles du portage**
- Un projet `.crow` s'ouvre sous Windows et Linux sans perdre une annotation ; il n'est jamais réécrit seulement parce qu'une police manque.
- Un masque reste irréversible dans tous les exports, sur les deux systèmes.
- Une fonction absente est cachée ou expliquée, jamais en échec silencieux.
- « Compatible Linux » s'écrit après un essai sur une vraie machine, pas après une compilation.

**Version la plus ancienne visée** : Ubuntu 24.04, confirmé en virtuel.

**Coûts extérieurs** : un PC Linux pour la recette ; éventuellement des compilations sur GitHub, payantes au-delà du forfait pour un dépôt privé (0,006 dollar la minute sous Linux, [tarif](https://docs.github.com/en/billing/reference/actions-runner-pricing)).
