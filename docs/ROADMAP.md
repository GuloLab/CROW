# CROW — Roadmap

Documents liés : [PRD](PRD.md), [ARCHITECTURE](ARCHITECTURE.md), [PLAN](PLAN.md).

Les jalons sont ordonnés par risque, puis par valeur. Pas de dates : la taille est relative (S, M, L, XL). Un jalon est terminé quand son critère de sortie a été démontré sur une machine réelle.

```mermaid
flowchart LR
    M0["M0 · Prototypes<br/>S"] --> M1["M1 · MVP<br/>Capture + Write<br/>L"]
    M1 --> M2["M2 · Record<br/>XL"]
    M1 --> M3["M3 · Overlay et<br/>capture complète<br/>L"]
    M2 -. OVL-04 .-> M3
    M1 --> M4["M4 · Write complet<br/>L"]
    M3 --> M5["M5 · Bibliothèque et<br/>automatisation<br/>L"]
    M4 --> M5
    M5 -. code commun .-> M6["M6 · Linux<br/>XL"]
```

| Jalon | Version | Ce que l'utilisateur peut faire |
|---|---|---|
| M0 | — | Rien : les risques techniques sont levés |
| M1 | 0.1 | Capturer, annoter, coller, retrouver ses captures |
| M2 | 0.2 | Filmer l'écran avec son, webcam, clics et touches |
| M3 | 0.3 | Épingler, dessiner à l'écran, capturer une page entière |
| M4 | 0.4 | Réaliser des schémas reliés, thèmes, exports WebP et PDF |
| M5 | 0.5, puis 1.0 | Classer, rechercher, automatiser, produire des guides |
| M6 | à fixer au lot 7 | Retrouver CROW sous Linux, avec les mêmes fichiers |

La 1.0 sort quand les critères de sortie des cinq jalons sont constatés sur le poste de l'utilisateur ; d'ici là, M5 porte le numéro 0.5. La 0.6, en préversion, est CROW réécrit en Rust ([PLAN-RUST](PLAN-RUST.md)), sans fonction nouvelle. M6 n'attend pas la 1.0 et ne change pas le numéro de la version Windows.

## M0 — Prototypes techniques (S)

**Objectif.** Obtenir une réponse mesurée aux questions que la documentation laisse ouvertes, avant d'écrire l'application.

| Prototype | Question | Réussite | Repli |
|---|---|---|---|
| P-01 | CROW peut-il prendre `Impr. écran` sans redémarrage ? | **Conclu** : oui, par hook clavier ; un relais administrateur est nécessaire devant les programmes administrateur | Autre raccourci, icône de notification |
| P-02 | L'écran est-il figé assez vite, menus compris ? | **Conclu** : oui, p95 de 163 ms sur trois écrans ; mire exacte à 100 % et 150 % | `BitBlt` si WGC échoue |
| P-03 | Le HDR est-il converti fidèlement ? | **Conclu** : oui, aucun écart sur une mire SDR ; teintes HDR gardées en FP16 | `BitBlt` avec avertissement |
| P-04 | Peut-on retirer la bordure et exclure nos fenêtres ? | **Conclu** : oui pour les deux, sans autorisation | Bordure acceptée, icône seule |
| P-05 | L'encodage est-il fiable, même interrompu ? | **Conclu** : oui, aucune image perdue en 10 min ni après arrêt forcé, en MP4 fragmenté | Encodage logiciel |
| P-06 | Le son reste-t-il synchronisé ? | **Conclu** : oui, 1,2 ms de dérive en 60 min, pause, silence et débranchement compris | Sans objet |

**Exigences préparées** : TRG-01, TRG-02, CAP-06, CAP-08, CAP-09, CAP-10, REC-04, REC-05, REC-06, OVL-08, NFR-01, NFR-03, NFR-04. Elles sont livrées dans les jalons suivants.

**Dépendances** : aucune. P-03 demande un écran HDR : l'écran principal du poste l'est.

**Critère de sortie** : `docs/SPIKES.md` contient pour chaque prototype la mesure, la décision et la correction éventuelle de l'architecture.

**Repoussé** : toute interface utilisateur.

## M1 — MVP : Capture + Write (L)

**Objectif.** Remplacer l'Outil Capture au quotidien.

**Exigences**
- Déclenchement : TRG-01, TRG-02, TRG-03, TRG-04, TRG-05, TRG-06, TRG-08
- Capture : CAP-01, CAP-02, CAP-03, CAP-04, CAP-05, CAP-06, CAP-07, CAP-08, CAP-09, CAP-10, CAP-13, CAP-14
- Overlay : OVL-01
- Write : WRT-01, WRT-02, WRT-03, WRT-04, WRT-05, WRT-06, WRT-07, WRT-08, WRT-09, WRT-10, WRT-11, WRT-12, WRT-13, WRT-14, WRT-27
- Bibliothèque : LIB-01, LIB-02, LIB-03
- Qualité : NFR-01, NFR-02, NFR-05, NFR-06, NFR-07, NFR-08, NFR-09, NFR-10

**Dépendances** : M0, en particulier P-01 à P-04.

**Critère de sortie** : après installation sur un compte Windows neuf, appuyer sur `Impr. écran`, capturer une fenêtre, poser une flèche, un texte et un masque, coller dans un navigateur, fermer, puis rouvrir la capture avec ses annotations. Cinq jours d'usage réel sans perte de capture.

**Présences justifiées hors du parcours minimal** : projet `.crow` et récupération (éviter une perte de données), purge (cohérence du masquage).

**Repoussé** : vidéo en M2 ; épingles et défilement en M3 ; connecteurs, calques et styles en M4.

## M2 — Record (XL)

**Objectif.** Filmer une manipulation complète, avec voix et gestes visibles.

**Exigences**
- Record : REC-01, REC-02, REC-03, REC-04, REC-05, REC-06, REC-07, REC-08, REC-09, REC-10, REC-11
- Overlay : OVL-05, OVL-06, OVL-07, OVL-08
- Qualité : NFR-03, NFR-04

**Dépendances** : M1 (sélecteur, raccourcis, stockage), P-04, P-05, P-06.

**Critère de sortie** : enregistrer 10 minutes en 1440p à 60 images/s avec son système, micro, webcam et clics, une pause, puis un passage coupé ; la vidéo est lisible et synchronisée. Un processus tué en cours d'enregistrement laisse une vidéo récupérable.

**Repoussé** : dessin en direct pendant l'enregistrement, en M3.

## M3 — Overlay et capture complète (L)

**Objectif.** Garder une capture sous les yeux, dessiner à l'écran, et couvrir tous les modes de capture.

**Exigences**
- Overlay : OVL-02, OVL-03, OVL-04
- Capture : CAP-11, CAP-12, CAP-15, CAP-16, CAP-17, CAP-18, CAP-19

**Dépendances** : M1 ; M2 pour OVL-04 seulement.

**Critère de sortie** : capturer une page web de cinq écrans de haut sans défaut visible, l'épingler à 50 % d'opacité et cliquer au travers ; dessiner une flèche à l'écran pendant un enregistrement et la retrouver dans la vidéo.

**Repoussé** : défilement horizontal, écarté au PRD.

## M4 — Write complet (L)

**Objectif.** Réaliser un schéma propre et réutilisable sans quitter CROW.

**Exigences** : WRT-15, WRT-16, WRT-17, WRT-18, WRT-19, WRT-20, WRT-21, WRT-22, WRT-23, WRT-25.

**Dépendances** : M1. Peut avancer avant ou après M3.

**Critère de sortie** : construire un schéma de cinq formes reliées, déplacer un groupe sans casser les liens, appliquer un thème, exporter en PDF et en WebP. Un projet créé en 0.1 s'ouvre sans perte.

**Repoussé** : modèles et détection des données sensibles, en M5.

## M5 — Bibliothèque et automatisation (L)

**Objectif.** Retrouver et produire en série.

**Exigences**
- Bibliothèque : LIB-04, LIB-05
- Capture : CAP-20, CAP-21
- Write : WRT-24, WRT-26
- Déclenchement : TRG-07, TRG-09

**Dépendances** : M3 (OCR, CAP-19) et M4 (incrustation d'images, WRT-21).

**Critère de sortie** : retrouver en moins de 10 s une capture ancienne par un mot qu'elle contient, parmi 1 000 ; produire un guide HTML de huit étapes ; remplacer l'image d'une capture annotée sans perdre ses annotations.

**Repoussé** : toute fonction en ligne (non-objectif), hors mise à jour.

## M6 — Linux (XL)

**Objectif.** Les mêmes gestes et les mêmes fichiers sous Linux, sans abîmer la version Windows. macOS n'est plus visé (20/12/2026) : il faudrait un Mac pour écrire et essayer la capture. Fonctions et replis : PRD § 13 ; construction : ARCH § 18.

| Lot | Contenu | Ce qu'il faut pour le conclure | Taille |
|---|---|---|---|
| 0 | Étude, prototypes P-07 et P-08 | **Fait** sous Windows | S |
| 1 | Code commun `Crow.Core` : document, historique, `.crow`, rendu, recherche, guides | **Fait**, testé sous Windows et Linux virtuel | L |
| 2 | Éditeur, historique et exports en Avalonia | **Fait**, testé sans écran sous Windows et Linux virtuel | XL |
| 3 | Capture | Linux : **écrite**, testée en virtuel. Reste un vrai Linux | L |
| 4 | Raccourcis, notification, démarrage, épingles, dessin | Linux : **écrit**, testé en virtuel. Reste un vrai Linux | L |
| 5 | Vidéo, son, webcam | Linux : **écrits**, testés en virtuel. Reste un vrai Linux | XL |
| 6 | Texte d'une image, données sensibles, défilement, guides, ligne de commande | Linux : **écrits**, testés en virtuel. Reste un vrai Linux | M |
| 7 | Paquets : AppImage, `.deb` | **Faits**, essayés dans un Ubuntu minimal | M |

**Dépendances** : le lot 1 d'abord. Les lots 1 et 2 se font sur ce poste ; à partir du lot 3, rien ne se conclut sans un vrai PC Linux.

**Critère de sortie**, sur un vrai PC Linux ([RECETTE-LINUX](RECETTE-LINUX.md)) : capturer, annoter, masquer, copier, fermer, rouvrir sans perte, filmer 30 secondes avec le son ; mesures du PRD § 8 relevées ; tableau du PRD § 13 sans point d'interrogation.

**Repoussé** : passage de la version Windows à Avalonia, seulement si elle égale WPF sur NFR-01, NFR-02 et NFR-09.

## Règles de conduite

1. Pas de jalon suivant tant que le critère de sortie n'est pas démontré.
2. Une exigence *Should* ou *Could* en retard glisse au jalon suivant ; les trois documents liés sont alors mis à jour.
3. Une fonction ajoutée à un jalon en retire une autre de taille comparable.
