# CROW — Recette de M1

Critères [Must du PRD](PRD.md#62-critères-dacceptation-des-must) pour la version 0.1. Commencée le 19/12/2026 sur la version `5772f7c`, compilée en Release.

**Poste** : Windows 11 26H2 (26300), trois écrans à 100 % : 2560 × 1440 à gauche (x = −2560), 3440 × 1440 principal en HDR, 2560 × 1440 à droite.

**États**
- **Réussi** : critère rejoué aujourd'hui en entier.
- **Acquis** : réussi lors d'une tâche précédente, non rejoué en entier aujourd'hui. La colonne dit ce qui a été refait.
- **À faire** : jamais vérifié en entier.

**Bilan** : 37 critères, 31 réussis, 4 acquis, 2 à faire. Aucun échec ouvert.

## Critères

| N° | État | Date | Preuve |
|---|---|---|---|
| TRG-01 | Acquis | 18/12 | 20 appuis physiques sur 20 devant des programmes administrateur (T-121). Aujourd'hui : 50 ouvertures sur 50 avec des appuis simulés |
| TRG-02 | Acquis | 18/12 | Accord, refus et fermeture sans choix (T-103). Aujourd'hui : CROW fermé, la touche ouvre l'Outil Capture |
| TRG-03 | Réussi | 19/12 | Menu de l'icône, réglages ouverts au clavier ; captures récentes et « Quitter » |
| TRG-04 | Réussi | 19/12 | Test : un raccourci déjà pris est refusé, l'ancien reste actif |
| TRG-06 | Réussi | 19/12 | Second lancement : une seule instance, projet transmis, fenêtre de CROW ouverte |
| TRG-08 | Réussi | 19/12 | Fenêtre absente des captures directes et différées, avec ou sans compte à rebours |
| CAP-01 | Réussi | 19/12 | 11 zones copiées sans un pixel d'écart avec la zone affichée |
| CAP-02 | Réussi | 19/12 | Fenêtres ordinaire, agrandie, en partie hors écran et Paramètres : dimensions exactes, sans ombre |
| CAP-03 | Réussi | 19/12 | 2560 × 1440 à gauche, 3440 × 1440 au centre |
| CAP-04 | Réussi | 19/12 | 8560 × 1440. Vides transparents vérifiés par test, les trois écrans ayant la même hauteur |
| CAP-06 | Acquis | 18/12 | Mire exacte avec un écran à 150 %, à gauche puis à droite (T-104). Aujourd'hui : mire exacte à 100 %, zones à cheval comprises |
| CAP-07 | Réussi | 19/12 | Sélection au clavier exacte au pixel ; traits relus sur trois fonds ([image](maquettes/1-selecteur-cadre.png)) ; aucun ne couvre la zone |
| CAP-08 | Réussi | 19/12 | Menu ouvert présent en entier dans l'image |
| CAP-09 | **À faire** | | 7 cas sur 7 sur des fenêtres d'essai. Restent le verrouillage, la demande d'autorisation et Netflix : essais 1 à 3 |
| CAP-10 | Réussi | 19/12 | Écran en HDR : mire identique au pixel près. Teinte gardée : test synthétique |
| OVL-01 | Réussi | 19/12 | Trois écrans couverts, `Échap` 50 fois sur 50 |
| WRT-01 | Réussi | 19/12 | Projet rouvert, annotation retrouvée ; déplacement, taille, style et suppression |
| WRT-02 | Réussi | 19/12 | Quatre formes, tracé en direct, `Maj` |
| WRT-03 | Réussi | 19/12 | Texte accentué sur deux lignes, éditeur et copie au même endroit |
| WRT-04 | Réussi | 19/12 | Deuxième étape supprimée : la troisième devient 2 |
| WRT-06 | Réussi | 19/12 | Masque exact, rien de l'original dans la copie ni le fichier |
| WRT-08 | Réussi | 19/12 | Recadrage, cadre rétabli, original identique |
| WRT-09 | Réussi | 19/12 | 200 modifications annulées puis rétablies (test) |
| WRT-10 | Réussi | 19/12 | Collage dans Word, Paint et Edge |
| WRT-11 | Réussi | 19/12 | PNG relu identique ; JPG enregistré |
| WRT-13 | Réussi | 19/12 | Réouverture identique ; projets abîmé et trop récent : message, fichier intact |
| LIB-01 | Réussi | 19/12 | Éditeur fermé sans enregistrer, capture rouverte avec son annotation |
| LIB-02 | Réussi | 19/12 | CROW tué : reprise proposée, annotation présente |
| LIB-03 | Réussi | 19/12 | 500 captures défilées, 19 ms de blocage au plus ; ouvrir, copier, glisser, supprimer |
| NFR-01 | Réussi | 19/12 | p95 135 ms sur 50 essais, 183 ms au plus (seuil 200) |
| NFR-02 | Réussi | 19/12 | 107 Mo une minute après dix captures (seuil 150) |
| NFR-05 | Acquis | 19/12 | Parcours complet au clavier (T-118, T-124). Refait : capture, tracé, recadrage, réglages et historique |
| NFR-06 | **À faire** | | Cinq thèmes : seuils tenus par calcul. Reste le contraste élevé de Windows : essai 4 |
| NFR-07 | Réussi | 19/12 | 0,001 % en une minute de repos ; 0,13 % sur 5 min pendant lesquelles CROW a servi, éditeur ouvert (seuil 0,5) |
| NFR-08 | Réussi | 19/12 | Aucune connexion, en capture comme au repos |
| NFR-09 | Réussi | 19/12 | p95 12,1 ms au plus avec 100 annotations (seuil 16) |
| NFR-10 | Réussi | 19/12 | Aucun texte hors ressources (test) |

Suite automatique : 211 tests, 207 réussis, aucun échec. Les 4 autres se lancent à la main ; ils ont réussi. Le test de mémoire a échoué lancé avec les trois autres, qui partagent sa mémoire, et réussi trois fois sur trois lancé seul.

## Essais qui demandent quelqu'un devant l'écran

| N° | Critère | À faire | Attendu |
|---|---|---|---|
| 1 | CAP-09 | Demander une capture pendant que la session est verrouillée | « Capture impossible » au retour |
| 2 | CAP-09 | Demander une capture pendant une demande d'autorisation de Windows | « Capture impossible » au retour |
| 3 | CAP-09 | Capturer Netflix dans Edge puis dans Brave, en fenêtre et en plein écran | Image visible, ou avertissement si elle est noire |
| 4 | NFR-06 | Activer le contraste élevé (Alt gauche + Maj gauche + Impr. écran) ; ouvrir la fenêtre de CROW, l'éditeur, les réglages et l'installeur | Tout est lisible, focus visible |
| 5 | CAP-07, T-122, T-125 | Mettre un écran à 150 %, puis à 200 % ; capturer une zone et ouvrir l'installeur | Traits et images nets, zone exacte |
| 6 | TRG-02, T-119 | Sur un compte Windows neuf : installer, capturer, désinstaller | Accord demandé ; `Impr. écran` rendue à Windows |

## Usage réel

Cinq jours avec la version installée. Noter ici chaque défaut : date, ce qui était fait, ce qui s'est passé.

| Jour | Date | Défauts |
|---|---|---|
| 1 | | |
| 2 | | |
| 3 | | |
| 4 | | |
| 5 | | |

## Défauts trouvés pendant la recette

Aucun dans CROW. Les écarts relevés pendant les essais venaient des scripts : boutons déplacés depuis T-124, lecture trop rapide du presse-papiers, autre fenêtre passée devant.

## Validation

La version 0.1 est validée quand les six essais et les cinq jours sont faits, sans échec ouvert, avec l'accord de l'utilisateur.
