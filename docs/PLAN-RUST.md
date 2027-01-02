# CROW — Plan de migration vers Rust

Écrit le 01/01/2027 sur la version 0.5.12 (`d33dc90`). **Migration décidée et commencée le même jour** ; l'avancement est au § 11. L'audit qui précède, [AUDIT-RUST](AUDIT-RUST.md), conseillait de rester en C#. **Terminée le même jour** : la version C# est retirée, l'étiquette Git `csharp-final` la garde.

## 1. En bref

- **Méthode** : une version Rust naît à côté de la version C#, dans `rust/`, et la remplace d'un coup quand elle sait tout faire. La version C# reste celle qui est publiée jusque-là.
- **Pas de mélange des deux langages** dans un même programme : la frontière coûterait plus cher que ce qu'elle épargne (AUDIT § 5, scénarios C et D).
- **Douze lots**, de L0 à L11. L0 ne sert qu'à décider : trois prototypes jetables, avec des seuils. Un seuil manqué arrête tout, à peu de frais.
- **Ce qui est visé** : installeur sous 20 Mo (63,5 aujourd'hui), moins de 50 Mio installés (216), et aucun recul ailleurs.

| Mesure | C# aujourd'hui | À tenir en Rust |
|---|---|---|
| Ouverture du sélecteur, 95ᵉ centile, trois écrans | 151 ms | ≤ 160 ms |
| Mémoire au repos après dix captures | 97 Mo | ≤ 100 Mo |
| Images perdues, 1440p à 60 images/s, 10 min | 0 | ≤ 1 % |
| Dérive du son en 60 min | 1,2 ms | ≤ 40 ms |
| Éditeur, 100 annotations en 3440 × 1440 | 12,1 ms | ≤ 16 ms |
| Processeur au repos | 0,001 % | ≤ 0,5 % |
| Exigences du PRD | 82 | 82, plus NFR-01 à NFR-10 |

## 2. Architecture visée

### 2.1 Quatre crates

| Crate | Contenu | Remplace |
|---|---|---|
| `crow-core` | Document, `.crow`, rendu, réglages, index, guides, assemblage, données sensibles | `Crow.Core` et les fichiers communs |
| `crow-media` | Enregistrement, son, webcam, lecture, export, GIF | `Record` |
| `crow-app` | Le programme : fenêtres, sélecteur, capture, raccourcis, icône | `Crow` et `Crow.Desktop` |
| `crow-relay` | `Impr. écran` devant un programme administrateur | `Crow.Relay` |

Windows et Linux sont séparés par des dossiers `windows/` et `linux/` choisis à la compilation. Pas de couche générale entre les deux : une fonction de même nom de chaque côté suffit.

### 2.2 Choix

| N° | Sujet | Choix | Raison |
|---|---|---|---|
| R-01 | Fenêtres à boutons : accueil, éditeur, réglages, export | Slint 1.19 | Seule bibliothèque étudiée en version 1.x avec lecteur d'écran, style Fluent et icône de notification |
| R-02 | Surfaces dessinées : sélecteur, épingles, dessin, cadre, barres | winit et Skia, sans Slint | Maîtrise du délai, des clics traversants et de l'exclusion des vidéos. Les barres, elles, sont en Slint : leurs boutons sont les mêmes |
| R-03 | Boucle d'événements | Une seule, celle de Slint, qui laisse voir les événements de winit | Accès marqué `unstable` par Slint : à figer sur une version exacte |
| R-04 | Rendu | `skia-safe` 0.159, écran et export ; les fenêtres Slint avec son moteur logiciel (SPIKES P-10) | Même Skia (m159) que SkiaSharp 4.159 de CROW : le rendu de Linux actuel sert de modèle au pixel près |
| R-05 | Windows | Crate `windows`, appels directs | Couvre WGC, D3D11, Media Foundation, OCR, UI Automation et WASAPI |
| R-06 | Vidéo sous Linux | GStreamer, dans une bibliothèque chargée à la demande | Reliée au programme, elle empêcherait CROW de démarrer sur un PC sans GStreamer ; aujourd'hui il démarre et le dit |
| R-07 | Textes | `Strings.resx` reste la seule source, lue à la compilation pour Rust et pour Slint | 732 textes, jamais en double pendant la cohabitation |
| R-08 | Shaders | Les fichiers HLSL actuels, compilés une fois à la construction | Aucun à réécrire |
| R-09 | Fils d'exécution | Fils et canaux de la bibliothèque standard | Pas de moteur asynchrone, sauf celui qu'imposent les portails sous Linux |
| R-10 | `unsafe` | Interdit dans `crow-core` ; ailleurs, seulement dans les dossiers d'accès au système | Limite ce qui est à relire |

### 2.3 Dépendances directes à approuver

`windows`, `winit`, `softbuffer`, `slint`, `skia-safe`, `serde`, `serde_json`, `zip`, `sha2`, `ureq` ; sous Linux `x11rb`, `zbus` (au lieu d'`ashpd`, inutile), et GStreamer chargé sans crate. `cargo deny` contrôle licences et failles à chaque passage de la CI.

**Licence de Slint** : gratuite pour un programme de bureau si CROW affiche sa mention dans « À propos » ou sur une page publique. Sinon, CROW passerait en GPL-3.0.

## 3. Ce qui ne doit pas changer

La nouvelle version remplace l'ancienne chez des utilisateurs déjà installés.

| Contrat | Valeur | Qui en dépend |
|---|---|---|
| Fichiers `.crow` | Versions 1 à 7, champ inconnu refusé | Toutes les captures existantes |
| `settings.json` | Mêmes champs, noms de touches de WPF compris | Réglages de l'utilisateur |
| Programme | `Crow.exe` dans `Program Files\CROW` | Raccourcis, association `.crow`, démarrage |
| Une seule instance | `Local\CROW.ShowSettings`, canal `CROW.Open.<session>` | Installeur, ouverture d'un projet |
| Fermeture demandée | `Local\CROW.Quit` | Installeur |
| Relais | Mutex `Local\CROW.Relay`, fenêtre `CROW raccourcis`, propriété `CROW.Taken`, message `CROW.Relay` | Relais C# déjà installé |
| Installeur | Inno Setup, même `AppId`, options `/SILENT … /reopen` | Mise à jour intégrée |
| Fichiers publiés | `CROW-<version>.exe`, `CROW-<version>-x86_64.AppImage`, `.deb`, `SHA256SUMS.txt`, étiquette `v<version>` | Mise à jour intégrée |

**Règle de retour arrière** : aucun champ nouveau dans `.crow` ni `settings.json` avant L11, fait depuis. Le premier champ ajouté rendra le retour à la 0.5.12 risqué : le dire alors dans le journal des versions. La version C# refuserait le premier et effacerait le second.

## 4. Prouver que c'est pareil

| Modèle | Comparaison |
|---|---|
| Jeu de `.crow` écrit par le C# : 12 types d'annotations, 7 versions, images ajoutées, fichiers abîmés | Rust lit tout, refuse les mêmes, et **le C# relit tout ce que Rust écrit** |
| 16 images de référence des essais, et `Crow.Core` sur les mêmes documents | Même Skia : 0,1 % de pixels hors tolérance au plus ; masques identiques au pixel près |
| 421 méthodes d'essai | Chaque lot porte celles de son module avant son code |
| Vidéos | Relues par les essais du C# : nombre d'images, durée, couleurs, son |
| Mesures du § 1 | Même PC, C# et Rust l'un après l'autre |

Les octets de `document.json` ne seront pas identiques : le C# écrit `1` là où `serde_json` écrit `1.0`. Le contrat est la relecture, pas l'égalité.

## 5. Les lots

Tailles selon l'échelle de la [ROADMAP](ROADMAP.md). Chaque lot laisse `rust/` compilé et testé sous Windows et Linux par la CI.

### L0 — Décider (S)

Prototypes jetables dans `spikes/`, jamais repris tels quels.

| N° | Question | Seuil |
|---|---|---|
| R-1 | Un sélecteur winit et Skia tient-il sur trois écrans d'échelles différentes, avec un écran HDR ? | ≤ 160 ms, ≤ 100 Mo au repos, zone exacte au pixel, exclu des captures, clics traversants |
| R-2 | Une fenêtre Slint peut-elle porter l'éditeur ? | 100 annotations ≤ 16 ms ; tout au clavier ; Narrateur, accents et contraste élevé corrects |
| R-3 | La vidéo tient-elle ? | ≤ 1 % d'images perdues, dérive ≤ 40 ms, fichier relu après un processus tué, repli logiciel |

Mesurer aussi la taille du programme et la durée de compilation, et vérifier qu'il démarre sur un Windows neuf, sans composant Visual C++ à installer.

**Arrêt** : un seul seuil manqué et la migration s'arrête. Pour R-2 seulement, un second essai avec egui est permis.

### L1 — Socle et format (M)

- Dossier `rust/`, CI, règles de compilation, `cargo deny`, journal sans message d'exception.
- Document, annotations, historique d'annulation, `.crow`, réglages, liens, assemblage du défilement, données sensibles, choix d'export, horloge et découpe : tout ce qui n'a ni fenêtre ni système.

**Réussite** : le jeu de `.crow` passe dans les deux sens ; essais communs portés.

### L2 — Rendu (M)

Exigences : WRT-06, WRT-07.

- `DocumentRenderer`, flou, pixellisation, loupe, texte par HarfBuzz, Selawik sous Linux.
- Sous Windows, le texte passe de WPF à Skia. L'italique de Segoe UI, refusé par P-07, se règle ici.

**Réussite** : scènes dans la tolérance, masques exacts, NFR-09 tenue hors écran.
**Arrêt** : un masque qui diffère d'un pixel bloque le lot.

### L3 — Capturer sous Windows (L)

Exigences : TRG-01, TRG-02, TRG-03, TRG-06, CAP-01 à CAP-11, CAP-13, CAP-14, CAP-15, CAP-17, CAP-18, OVL-01, WRT-10.

- WGC, HDR, repli `BitBlt`, sélecteur, UI Automation, raccourcis, icône, presse-papiers.
- Le relais C# en place sert tel quel, par le contrat du § 3.

**Réussite** : premier programme utilisable, « capturer puis copier ». NFR-01, NFR-02 et NFR-07 mesurées.

### L4 — Éditeur (XL)

Exigences : WRT-01 à WRT-05, WRT-08, WRT-09, WRT-11 à WRT-22, WRT-25, WRT-27.

En quatre livraisons : poser et modifier ; texte, bulles et étapes ; calques, liens et styles ; recadrage, export et purge.

**Réussite** : parcours complet au clavier, lecteur d'écran, NFR-05, NFR-06 et NFR-09.
**Point de décision** : c'est le lot le plus risqué. Si le texte ou le clavier restent en dessous du C#, arrêter ici plutôt qu'après la vidéo.

### L5 — Fenêtre de CROW (L)

Exigences : LIB-01 à LIB-04, TRG-04, TRG-05, TRG-08, TRG-09.

Accueil, historique, réglages, thèmes, premier lancement, sauvegarde automatique, reprise après plantage, mise à jour.

**Réussite** : bibliothèque de 1 000 captures ouverte et cherchée sous 3 s ; NFR-08 et NFR-10. La version Rust peut servir tous les jours pour les images.

### L6 — Filmer sous Windows (L)

Exigences : REC-01 à REC-07, REC-10, REC-11, OVL-08.

WGC, composition, Media Foundation, WASAPI, dérive, pause, disque plein, récupération.

**Réussite** : NFR-03 et NFR-04 mesurées, avec NVIDIA et en logiciel.

### L7 — Travailler une vidéo (L)

Exigences : REC-08, REC-09, REC-12, OVL-05, OVL-06, OVL-07.

Aperçu, découpe, export, GIF, webcam, clics et touches.

**Réussite** : aperçu exact à l'image, taille annoncée tenue, aucune mémoire gardée après un export interrompu.

### L8 — Compléments (L)

Exigences : CAP-12, CAP-16, CAP-19, CAP-20, CAP-21, OVL-02, OVL-03, OVL-04, WRT-23, WRT-24, WRT-26, TRG-07, LIB-05.

**Réussite** : les 82 exigences sont tenues sous Windows.

### L9 — Linux (XL)

Exigences : celles que la version Linux actuelle tient déjà.

X11, portails, GStreamer, Tesseract, raccourcis, icône, paquets.

**Réussite** : [RECETTE-LINUX](RECETTE-LINUX.md) passée sur un vrai PC. Sans cela, seule la version Windows bascule et Linux reste en C#. **Non suivi** : les fichiers Linux de la 0.6.2 sont en Rust, essayés en virtuel seulement, comme l'étaient ceux en C#.

### L10 — Relais, installeur, bascule (M)

1. Relais en Rust, avec relecture de sécurité. Il peut aussi rester en C# : il est déjà natif et pèse 1,65 Mo.
2. Installeur : retirer les 263 fichiers de la version C#. Rien ne le fait aujourd'hui, car il n'a pas de section `[InstallDelete]`.
3. Essai de mise à jour depuis les cinq dernières versions C#, avec un éditeur ouvert, puis désinstallation.
4. Version d'essai publiée en « prerelease » : la mise à jour intégrée ne la propose à personne.
5. Quatre semaines d'usage réel, puis publication sous un numéro plus élevé. **Abrégé par décision de l'utilisateur** : la 0.6.2 est devenue la version conseillée dès le 01/01/2027, sous son numéro.

**Retour arrière** : republier la version C# sous un numéro encore plus élevé. Les captures et les réglages restent lisibles grâce au § 3.

### L11 — Retirer le C# (S)

Deux versions après la bascule, sans retour en arrière : suppression de `src/`, des essais C# et de leur CI, mise à jour d'ARCHITECTURE, `CLAUDE.md` et des avis de licence. Une étiquette Git garde la dernière version C#.

## 6. Ordre et points d'arrêt

```mermaid
flowchart LR
    L0{{L0 décider}} --> L1[L1 format] --> L2[L2 rendu] --> L3[L3 capture] --> L4{{L4 éditeur}}
    L4 --> L5[L5 fenêtre] --> L8[L8 compléments]
    L2 --> L6[L6 filmer] --> L7[L7 vidéo] --> L8
    L8 --> L9{{L9 Linux}} --> L10{{L10 bascule}} --> L11[L11 retrait]
```

- L6 et L7 peuvent avancer en même temps que L4 et L5 : ils touchent une autre crate.
- **Quatre points d'arrêt** : L0, L4, L9 et L10. Avant L10, arrêter ne coûte que le travail fait, car l'utilisateur garde la version C#.

## 7. Pendant la cohabitation

- La version Rust d'essai a son dossier, « CROW Rust », et ses propres noms de mutex et de canal. Elle ne prend aucun raccourci par défaut et ne touche ni aux vraies captures ni aux vrais réglages.
- La version C# ne reçoit que des corrections. Une fonction nouvelle attend L11, sinon elle est à écrire deux fois.
- Chaque correction du C# faite après le début d'un lot est notée, puis portée.
- `src/`, `spikes/` clos et `Crow.slnx` ne changent pas. La CI du C# continue.

## 8. Risques

| Risque | Effet | Parade |
|---|---|---|
| Slint ne convient pas à l'éditeur | Lot XL perdu | R-2 avant tout, point de décision en L4 |
| Accès `unstable` à winit cassé par une mise à jour de Slint | Sélecteur à reprendre | Version figée, surfaces isolées de Slint |
| Texte différent de WPF | Annotations anciennes déplacées | Scènes en L2, essai sur de vrais `.crow` copiés |
| Erreur Rust non rattrapée dans une fonction appelée par Windows | Programme arrêté sans sauvegarde | Fonctions de rappel minimales ; sauvegarde des éditeurs avant l'arrêt, comme aujourd'hui |
| Réglages trouvés par mesure perdus en route (encodeur, minuterie, dérive) | Vidéos saccadées ou décalées | Relire SPIKES et ARCHITECTURE § 7 au début de L6 |
| Mise à jour qui laisse d'anciens fichiers | Programme mélangé | Étape 2 de L10, essayée depuis cinq versions |
| Crates en version 0.x | Reprises régulières | Versions figées, Renovate sans fusion automatique |
| Migration jamais finie | Deux versions à entretenir | Points d'arrêt, C# limité aux corrections |

## 9. Durée

- **Repère réel** : la version C# est passée du premier commit à la 0.5.12 en 14 jours, du 18/12/2026 au 01/01/2027, en 90 commits. 27 de ses tâches attendent encore une vérification.
- **Écriture par l'agent** : environ 31 000 lignes à porter, essais compris, soit de l'ordre d'une heure de génération pure (estimation). C'est un plancher : lectures, compilations et reprises s'y ajoutent, et rien ne permet de les chiffrer avant L0.
- **Ce qui décide du calendrier** : les essais sur de vrais écrans, un vrai micro et un vrai PC Linux, et les quatre semaines d'usage de L10.

## 10. À décider avant L0

| N° | Décision | Conseil |
|---|---|---|
| 1 | Installer Rust 1.101 sur le poste | Oui, seulement pour L0. L'éditeur de liens de Visual Studio et Ubuntu sous WSL sont déjà là. **Fait, dans un dossier provisoire : rien n'est installé sur le poste** |
| 2 | Laisser R-1 et R-3 filmer le vrai écran et le micro | Oui, à un moment choisi |
| 3 | Mention de Slint dans « À propos » | Oui |
| 4 | Geler les nouvelles fonctions du C# | Après L0 seulement, si ses seuils sont tenus |
| 5 | Garder le relais en C# | Oui : aucun gain à le réécrire |

## 11. Avancement

État au 01/01/2027. **Fait** veut dire écrit et essayé sans toucher au poste de l'utilisateur : sur un bureau Windows invisible, avec un faux écran, et dans un Linux virtuel.

| Lot | État | Mesuré | Reste |
|---|---|---|---|
| L0 | Fait, seuils tenus ([SPIKES](SPIKES.md), P-09 à P-11) | | Vrais écrans, vrai son, Narrateur, contraste élevé |
| L1 | Fait | 15 projets écrits par Rust relus à l'identique par le C# ; essais verts sous Windows et Linux virtuel | |
| L2 | Fait | 15 scènes dans la tolérance, masques exacts ; 100 annotations en 2560 × 1440 : 7,0 ms en médiane, 8,6 ms au 95ᵉ centile | |
| L3 | Fait | Version optimisée, faux écran de 8560 × 1440 : sélecteur affiché en 36 à 58 ms, 12 Mo après dix captures, 0,02 % d'un cœur au repos pendant 5 min | Mesures sur les vrais écrans ; raccourcis, relais et icône, qui n'existent pas sur un bureau invisible |
| L4 | Fait | Gestes sur une image 3840 × 2160 : rectangle 4,6 ms, loupe 3,8 ms, flou 8,6 ms en médiane (flou à 15,6 ms au 95ᵉ centile) | Vraie saisie IME, glisser vers une autre application, lecteur d'écran réel |
| L5 | Fait | Historique de 2 000 captures ouvert en 46 ms, 18 à 23 Mo | Vrai glisser-déposer, ancrage des fenêtres |
| L6 | Fait | 120 s en 2560 × 1440 à 60 images/s : aucune image perdue, avec la carte graphique comme sans ; son calé à moins de 15 ms ; 39,3 s retrouvées après un arrêt brutal | Calage des lèvres et de la voix plus fin qu'un dixième de seconde ; longue vidéo sur un vrai écran |
| L7 | Fait | Découpe à l'image près, tous les codecs et le GIF essayés | Autres cartes graphiques |
| L8 | Fait ; les 82 exigences du PRD comparées une à une avec la version C#, sans manque | Trait à main levée : 0,2 ms en médiane | Vrai stylet |
| L9 | Écrit et testé en virtuel : X11, faux portail avec un vrai flux PipeWire, `.deb`, AppImage ouverte sur un écran virtuel | 27 suites et 4 scénarios verts ; `.deb` de 15 Mo, AppImage de 19 Mo | Recette sur un vrai PC : portails de GNOME et KDE, encodeurs de carte graphique, vrai son |
| L10 | Fait : 0.6.0 en préversion, puis 0.6.2 conseillée, le 01/01/2027. Sur des machines de GitHub : mise à jour depuis les versions 0.5.8 à 0.5.12 avec un éditeur ouvert, retour à la 0.5.12, première installation, désinstallation (`installer/essai.ps1`) | Installeur de 14,1 Mo au lieu de 63,6 ; 9 fichiers installés | Usage réel prolongé. Retour à la 0.5.12 : l'installer par-dessus |
| L11 | Fait le 01/01/2027, dès la 0.6.2 à la demande de l'utilisateur : `src/Crow`, `src/Crow.Core`, `src/Crow.Desktop`, leurs essais et leur CI retirés. Restent le relais et ses six essais, en C# | | |

**Essais** : 336 sous Windows, 27 suites sous Linux, et 55 scénarios joués sur le vrai programme, dans un bureau invisible (`rust/tools/Pilote/jouer.ps1`).

**Essai sur un vrai poste Windows**, le 01/01/2027 : captures, éditeur, puis la 0.6.0 installée. Filmer avec le son du PC y marche, en plein écran à 60 images/s sans image perdue ; une zone d'un pixel de haut fermait CROW, corrigé dans la 0.6.1. Avec la 0.6.3, une vidéo de 65 s en plein écran, son, micro et webcam, a été relue : 3 904 images régulières à 60 par seconde, aucune perdue, webcam sans arrêt de plus de 67 ms ; le micro coupé à la main se tait à moins d'un dixième de seconde du geste filmé. La 0.6.5 est validée par l'utilisateur le 02/01/2027, sur trois écrans : le sélecteur y reste fluide d'un écran à l'autre, et `Impr. écran` ne lance plus l'Outil Capture quand il est ouvert. Reste ouvert : le clavier refusé au sélecteur, vu une fois avec la 0.6.3 et jamais reproduit.

**Relais** : il reste en C# (§ 10, décision 5).

**Mention de Slint** : affichée dans le README et sur la page de la 0.6.0.

## 12. Défauts vus dans la version C#

Trouvés en portant, évités en Rust, puis corrigés dans `src/` avec un essai chacun (voir « À venir » dans `CHANGELOG.md`) : masques après une rotation, réglages à `null`, `Échap` et ancien cadre, ordre des annotations masquées, aimant et flèches vers ce qui est masqué, flèche détachée par l'alignement, chiffres non latins, vidéo au-delà du niveau 5.2, export dont la fenêtre est fermée, guide et modèle en double, zone à proportions fixes sur une fenêtre qui dépasse de l'écran.

Laissé tel quel dans le C# : si l'encodeur de la carte graphique s'ouvre puis refuse les premières images, la vidéo échoue. En Rust, elle reprend avec celui de Windows. Aucun cas connu depuis que la taille respecte le niveau 5.2.
