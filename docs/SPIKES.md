# CROW — Résultats des prototypes

P-01 à P-08 ont été faits pour la version C#. `spikes/Avalonia`, `spikes/Skia` et `spikes/SkiaReference` en compilent des fichiers : pour les relancer, partir de l'étiquette Git `csharp-final`.

## P-01 — Touche `Impr. écran` (T-002)

**Configuration** : Windows 11 24H2, build 26100.9711. Réglage `PrintScreenKeyForSnippingEnabled` absent à l'origine, rétabli après chaque essai. Frappes simulées par `keybd_event`. Programme : `spikes/PrintScreen`.

| Réglage | Méthode | Appuis reçus par CROW | Outil Capture ouvert |
|---|---|---|---|
| — | Témoin `Ctrl+Maj+F11`, `RegisterHotKey` | 5/5 | — |
| absent | `RegisterHotKey` réussi | 0/5 | oui |
| 1 | `RegisterHotKey` réussi | 0/5 | oui |
| 0 | `RegisterHotKey` réussi | 0/20, puis 0/5 | oui |
| 0, avec `WM_SETTINGCHANGE` | `RegisterHotKey` réussi | 0/5 | oui |
| absent | Hook `WH_KEYBOARD_LL`, touche consommée | 20/20, 20/20 | non |
| absent | Hook sur fil dédié, **touche physique**, terminal au premier plan | 20/20, 20/20 | non (0 processus lancé) |
| absent | Hook sur fil dédié, touche physique, navigateur (Brave) au premier plan | 5/5 | non (0 processus lancé) |
| absent | Hook sur fil dédié, `cmd` administrateur au premier plan (4 passages, jusqu'à 7 s) | 0, nombre d'appuis inconnu | non (0 processus lancé) |
| absent | Hook, fenêtre administrateur au premier plan, témoin élevé | **0/5** | non (0 processus lancé) |
| absent | Hook et `RegisterHotKey` ensemble, fenêtre administrateur, témoin élevé | **0/5** | non (0 processus lancé) |

Le premier essai devant `cmd` administrateur ne permettait pas de savoir si la touche avait été pressée. Les deux suivants utilisent un témoin : le même programme, lancé en administrateur, compte les appuis et les laisse passer.

Une première série avec hook, lancée juste après les essais en échec, avait reçu 20/20 avec une ouverture détectée. Elle ne s'est pas reproduite dans les deux séries isolées ; un reliquat de l'essai précédent est probable, non prouvé.

**Constats**
- `RegisterHotKey` annonce un succès alors que Windows garde la touche : son code retour ne prouve rien.
- Écrire le réglage dans le registre n'a aucun effet dans la session en cours.
- Le hook fonctionne immédiatement, sans modifier aucun réglage Windows.

- Le hook doit vivre sur un fil dédié qui ne fait que pomper les messages : Windows ignore puis retire un hook trop lent.
- Le hook n'agit que tant que CROW tourne ; à sa fermeture, Windows reprend la touche aussitôt.

- Devant un programme administrateur, CROW ne reçoit pas la touche.

**Devant une fenêtre administrateur.** Essai complémentaire : réglage à 0 puis Explorateur relancé, ce qui suffit à libérer la touche ; fenêtre administrateur au premier plan, sans autre hook que celui testé.

| Méthode | `Impr. écran` simulée | `Impr. écran` physique | Témoin `Ctrl+Maj+F11` |
|---|---|---|---|
| `RegisterHotKey`, fenêtre ordinaire | 5/5 | — | — |
| `RegisterHotKey`, fenêtre administrateur | **0/5** | **0/5** | 5/5 |
| Hook dans un programme administrateur, qui prévient CROW par message | 5/5 | 8/8 | — |

Windows traite `Impr. écran` à part : un raccourci ordinaire franchit la barrière administrateur, pas cette touche. Aucun réglage n'y change rien ; seul un programme administrateur la reçoit.

**Décision** : hook clavier `WH_KEYBOARD_LL`, sans modifier le réglage Windows, complété par un relais administrateur minimal (ARCH § 5).

**Réserves**
- Relais essayé pour la réception de la touche seulement ; ouverture du sélecteur et prise du clavier par-dessus une fenêtre administrateur vérifiées en T-121 (20/20), grâce à `AllowSetForegroundWindow` appelé par le relais.
- Jeu en plein écran vérifié en T-102 : CS2, 5 appuis physiques sur 5 reçus, plein écran sans bordure. Steam a pris lui aussi sa capture : le hook empêche Windows d'agir, pas un logiciel qui lit le clavier directement. Plein écran exclusif non testé.
- Application réelle, T-102 : 20 appuis physiques sur 20 au bureau ; 20 appuis simulés sur 20 avec l'interface bloquée ; `Alt+Impr. écran` garde son effet Windows.

## P-02 — Figer les écrans (T-003)

**Configuration** : Windows 11 24H2, RTX 4070 Ti SUPER. Trois écrans : 3440 × 1440 principal **en mode HDR**, 2560 × 1440 à gauche (x = −2560), 2560 × 1440 à droite. Programme : `spikes/Freeze`, compilé en Release.

**Délai** : du début de la capture à l'apparition sur les trois écrans, constatée en relisant un pixel témoin à l'écran. 50 essais, 20 pour les lignes marquées *. Valeurs en ms. Le temps d'acheminement de la touche n'est pas compris.

| Fenêtres | Capture | Première fois | p50 | p95 | Mémoire au repos |
|---|---|---|---|---|---|
| Gardées, cachées | WGC | 329 | 125 | 166 | 283 Mo |
| Gardées, masquées par DWM | WGC | 133 | 86 | 103 | 281 Mo |
| Créées à la demande * | WGC | 311 | 267 | 321 | 189 Mo |
| **Gardées, cachées et vidées** | **WGC** | **356** | **144** | **163** | **137 Mo** |
| Gardées, cachées et vidées | `BitBlt` | 174 | 152 | 168 | non mesurée |
| Cachées et vidées, rendu WPF logiciel | WGC | 365 | 171 | 183 | 136 Mo |

« Vidées » : entre deux captures, l'image est libérée et la fenêtre réduite à 1 × 1 pixel. Mémoire : plage de travail privée, celle du Gestionnaire des tâches, prototype seul.

**Exactitude**

| Vérification | Résultat |
|---|---|
| Mire aléatoire de 200 × 100 pixels, trois écrans à 100 % | 0 pixel faux, WGC et `BitBlt` |
| Même mire, écran de droite à 150 % | 0 pixel faux sur les trois écrans |
| Image affichée par l'overlay comparée à l'image capturée, à 100 % et 150 % | 0 pixel faux |
| Délai avec un écran à 150 %, 30 essais | p95 165 ms |
| Menu contextuel et infobulle (WPF, même processus) | Présents |
| Fenêtre d'un programme administrateur | Présente, WGC et `BitBlt` |

**Décision**
- WGC pour tous les écrans, `BitBlt` en repli. Les délais sont équivalents ; WGC donne accès au format HDR.
- Fenêtres de sélection WPF créées au démarrage, cachées et vidées entre deux captures.
- Au démarrage, périphérique et sessions WGC préparés **sans démarrer de capture**, et application publiée en ReadyToRun. La capture à blanc, envisagée d'abord, est abandonnée : voir ci-dessous.
- NFR-01 (200 ms) confirmée. NFR-02 (150 Mo) tenue par le prototype avec 13 Mo de marge seulement.

**Premier appui après le démarrage.** Processus neuf à chaque essai, 8 essais par ligne, fenêtres cachées et vidées. Délai jusqu'à l'image visible, en ms.

| Préparation au démarrage | Compilation à la volée, médiane / max | ReadyToRun, médiane / max |
|---|---|---|
| Aucune | 391 / 404 | 311 / 413 |
| Périphérique graphique | 247 / 253 | 199 / 208 |
| **Périphérique et sessions, sans capture** | 183 / 200 | **123 / 134** |
| Capture à blanc | 177 / 186 | 139 / 149 |
| Aucune, capture par `BitBlt` | 185 / 201 | 150 / 158 |

La préparation retenue prend environ 140 ms, une seule fois, au lancement de CROW. Aucune image de l'écran n'est prise.

**Réserves**
- Écran mis à l'échelle et en coordonnées négatives à la fois : non testé.
- Menus d'une autre application : non testés, à vérifier en T-105 avec la vraie touche.
- Bordure WGC : `IsBorderRequired = false` la supprime (P-04).

## P-03 — Conversion HDR (T-004)

**Configuration** : écran principal 3440 × 1440 en mode HDR. Blanc SDR lu par `DISPLAYCONFIG_SDR_WHITE_LEVEL`. Programme : `spikes/Hdr`.

**Contenu SDR.** Rampe de gris et 49 152 pixels aléatoires, aux réglages de 80, 144, 400 et 480 nits : **aucun pixel différent**, quelle que soit la méthode (`BitBlt`, WGC 8 bits, WGC FP16 converti). Cible : écart ≤ 3 sur 255.

**Contenu HDR.** Fenêtre en scRGB flottant, valeurs en multiples du blanc SDR. Résultat en RVB :

| Contenu | `BitBlt` et WGC 8 bits, 80 nits | Les mêmes, 400 nits | FP16, teinte gardée, tous réglages |
|---|---|---|---|
| Gris, 0,5 × | 188, 188, 188 | **255, 255, 255** | 188, 188, 188 |
| Orange, 3 ; 1,5 ; 0,3 | 255, 255, 149 | **255, 255, 255** | 255, 188, 89 |
| Bleu, 0,2 ; 1 ; 4 | 124, 255, 255 | **255, 255, 255** | 63, 137, 255 |
| Blanc, 1,5 × à 4 × | 255, 255, 255 | 255, 255, 255 | 255, 255, 255 |

En 8 bits, Windows écrête le contenu HDR à 80 nits sans tenir compte du réglage de luminosité : au-delà, l'image est délavée, puis entièrement blanche.

**Coût.** Capture des trois écrans, 50 essais, deux séries :

| Format | p50 | p95 |
|---|---|---|
| 8 bits partout | 31 et 68 ms | 37 et 76 ms |
| FP16 et conversion sur l'écran HDR | 80 et 80 ms | 91 et 90 ms |

**Décision**
- FP16 sur les écrans HDR, 8 bits sur les autres.
- Division par le blanc SDR, puis encodage sRGB par une table de 65 536 valeurs. Quand une composante dépasse 1, les trois sont divisées par la plus grande : la teinte est gardée.
- `BitBlt` ne convient pas comme repli pour un contenu HDR ; il reste exact pour le contenu SDR.

**Réserves**
- Les nuances entre blancs plus lumineux que le blanc SDR sont perdues. C'est le prix d'un contenu SDR exact : en 8 bits, le blanc SDR occupe déjà la valeur maximale.
- Délai complet avec FP16 non mesuré. Estimation : environ 180 ms au 95ᵉ centile, pour 200 ms visés. À mesurer en T-105.

## P-04 — Bordure, exclusion, protection (T-005)

**Configuration** : application non empaquetée, sans droits particuliers. Programme : `spikes/Affinity`.

**Bordure.** Pixels modifiés sur le pourtour de la cible, relus à l'écran pendant une session WGC :

| Cible | Réglage par défaut | `IsBorderRequired = false` |
|---|---|---|
| Écran | 23 964 | 0 |
| Fenêtre | 6 558 | 0 |

Le résultat est le même avant et après `RequestAccessAsync(Borderless)`, qui répond `Allowed` sans rien demander à l'utilisateur. La documentation exige pourtant une capacité de paquet.

**Exclusion par `WDA_EXCLUDEFROMCAPTURE`.** Fenêtre témoin en mouvement, sur un écran HDR et un écran ordinaire :

| Fenêtre | `BitBlt` | WGC | WGC continu |
|---|---|---|---|
| Ordinaire ou transparente, sans protection | Visible | Visible | Visible sur 303 images sur 303 |
| Ordinaire ou transparente, exclue | Absente, fond visible | Absente, fond visible | Absente des 303 images contrôlées |

**Lecture de la protection d'un autre processus.** `GetWindowDisplayAffinity` rend la valeur exacte dans les six cas : sans protection, `WDA_MONITOR` et `WDA_EXCLUDEFROMCAPTURE`, fenêtre ordinaire ou transparente. La restriction aux fenêtres *layered* indiquée par la documentation n'est pas constatée.

**Vidéo protégée.** Netflix, centre de la fenêtre observé toutes les 2 à 3 s, `BitBlt` et WGC identiques :

| Navigateur | Protection lue | Constat |
|---|---|---|
| Edge | 0x00 | Centre noir à 99–100 %, sans mouvement : vidéo bloquée |
| Brave | 0x00 | Jamais de centre noir, mouvement relevé : vidéo probablement visible, trop peu de mesures pour conclure |

**Décision**
- `IsBorderRequired = false` partout ; un refus éventuel est ignoré et la bordure acceptée.
- `WDA_EXCLUDEFROMCAPTURE` sur la barre de contrôle et le cadre de la zone filmée.
- Fenêtre protégée : `GetWindowDisplayAffinity`. Vidéo protégée : aucun signal de Windows, donc avertissement quand la moitié centrale de l'image est noire (0, 0, 0) à 98 % ou plus.

**Réserves**
- Constaté sur un seul poste. Un réglage de confidentialité ou une stratégie d'entreprise pourrait refuser le retrait de la bordure.
- Un terminal vide à fond noir pur déclenchera l'avertissement à tort ; il n'est pas bloquant.

## P-05 — Encodage et arrêt brutal (T-006)

**Configuration** : écran 2560 × 1440 filmé par WGC, animation de texte et de bruit renouvelée à chaque image, H.264 High à 24 Mbit/s, 60 images/s, une image clé toutes les 2 s. Chaque image porte son numéro, relu après décodage. Programme : `spikes/Encode`.

**Dix minutes en MP4 fragmenté**

| Encodeur | Images relues | Processeur | Mémoire |
|---|---|---|---|
| NVIDIA | 36 000 sur 36 000, toutes à leur place | 0,6 % | 294 Mo |
| Logiciel | 36 000 sur 36 000 ; numéro brouillé par la compression sur 2 d'entre elles | 4,0 % | 983 Mo |

**Fichier après un incident**

| Incident | MP4 fragmenté | MP4 classique |
|---|---|---|
| Processus tué | Après 5 min : 18 000 images sur 18 000, lisible | Après 1 min : **illisible** |
| Disque plein (volume de 300 Mo) | 5 940 images sur 5 959, lisible ; la finalisation échoue | 5 939 sur 5 959, lisible |
| Arrêt préventif à 100 Mo libres | 3 900 sur 3 900 | Non essayé |

**Pièges rencontrés**
- **Tampons réutilisés.** Garder un `IMFMediaBuffer` d'une image à l'autre ne gêne pas l'encodeur NVIDIA, mais l'encodeur logiciel reçoit l'image précédente : 95 % d'images fausses, sans aucune erreur signalée. Il faut un tampon neuf par image ; les textures, elles, peuvent resservir.
- **Images B.** L'encodeur logiciel en produit par défaut et la vidéo commence alors 33 ms trop tard. `CODECAPI_AVEncMPVDefaultBPictureCount = 0` supprime ce retard.
- **Cadence de WGC.** `MinUpdateInterval` vaut 16 ms par défaut : jusqu'à une image sur six était répétée. À 10 ms, plus aucune.
- **Durée annoncée.** Un MP4 fragmenté est annoncé environ 1 s trop court. Après un arrêt brutal, la durée est aberrante, alors que les images sont intactes.

**Vortice** couvre les appels nécessaires, sauf `MFCreateAttributes`, `MFCreateMediaType`, `MFCreateSample` et `MFCreateDXGISurfaceBuffer`, importés directement.

**Décision**
- Écriture en MP4 fragmenté. Les segments de 10 s sont abandonnés.
- Durée à corriger en recopiant les flux dans un MP4 classique, sans réencodage, à l'arrêt comme à la récupération.
- Un tampon neuf par image, aucune image B, `MinUpdateInterval` à 10 ms.
- Arrêt préventif conservé à 500 Mo libres.

**Réserves**
- Recopie vers un MP4 classique non essayée : à valider au début de M2. Elle demande temporairement autant d'espace que la vidéo.
- Arrêt du processus seulement : une coupure de courant peut perdre les données que Windows n'a pas encore écrites.
- Mémoire de l'encodeur logiciel proche de 1 Go en 1440p.
- Encodeurs Intel et AMD non essayés.

## P-06 — Synchronisation du son (T-007)

**Configuration** : métronome, un flash et un bip toutes les 2 s ; vidéo à 60 images/s et AAC dans un MP4 fragmenté ; encodeur NVIDIA. Trois sources lues ensemble : son d'une sortie Realtek, son d'un casque A50 X, micro d'une webcam BRIO. Seul le son de la sortie Realtek est écrit ; les deux autres servent à mesurer leur horloge. Programme : `spikes/AudioSync`.

**Une heure**, avec une pause de 10 s à la dixième minute, aucun son de la vingtième à la vingt-cinquième, et le micro débranché une vingtaine de secondes. Écart entre bip et flash relus dans le fichier :

| Période | Écart moyen |
|---|---|
| 0–5 min | −51,7 ms |
| 10–15 min, après la pause | −51,3 ms |
| 25–30 min, après le silence | −50,6 ms |
| 55–60 min | −50,5 ms |

**Dérive : 1,2 ms**, pour 40 autorisés. 216 000 images écrites, aucune abandonnée.

L'écart constant vient du banc d'essai : Windows affiche le flash 47 ms après l'heure prévue, et la vidéo l'enregistre à l'image suivante. Ces retards déduits, il reste environ 1 ms.

**Horloges des périphériques**, comparées à celle du processeur :

| Source | Dérive propre | Écart après correction, maximum |
|---|---|---|
| Sortie Realtek | Moins de 0,1 ms | 4,6 ms |
| Casque A50 X | Environ 25 ms par heure | 4,6 ms |
| Micro BRIO | **Environ 120 ms par heure** | 3,5 ms |

**Constats**
- Sans aucun son, le loopback ne livre **aucun bloc**. L'horodatage du bloc suivant permet de replacer le son exactement.
- Micro débranché : erreur 0x88890004 immédiate, enregistrement ininterrompu, réouverture automatique au rebranchement.

**Décision**
- Horloge unique `QueryPerformanceCounter`. Chaque bloc est placé d'après l'horodatage fourni par `IAudioCaptureClient::GetBuffer`, jamais d'après le nombre d'échantillons reçus.
- Correction par rééchantillonnage linéaire, limitée à 0,2 %. Au-delà de 50 ms d'écart : recalage, trou laissé en silence.
- Mixage avec 200 ms de marge : aucun échantillon arrivé trop tard.
- NAudio confirmé, paquet `NAudio.Wasapi` 3.3.0 seul, pour les périphériques et WASAPI. Le rééchantillonnage est écrit dans CROW, une vingtaine de lignes.

**Réserves**
- La source écrite dans le fichier ne dérive presque pas. La correction du micro est donc prouvée par ses horodatages, pas par un son relu dans la vidéo.
- Changement du périphérique par défaut pendant l'enregistrement non essayé.

## Bilan de M0 (T-008)

Les six prototypes ont une mesure et une décision. Aucun seuil du PRD n'est à réviser.

| Exigence | Seuil | Mesure sur prototype |
|---|---|---|
| NFR-01, délai d'ouverture | 200 ms | 163 ms ; environ 180 estimés avec la conversion HDR |
| NFR-02, mémoire au repos | 150 Mo | 137 Mo |
| NFR-03, images perdues | 1 % | 0 |
| NFR-04, dérive du son | 40 ms | 1,2 ms |

**Risques encore ouverts**

| Risque | Effet possible | Vérifié en |
|---|---|---|
| Mémoire au repos : 153 à 163 Mo mesurés en T-105, sans l'éditeur | NFR-02 dépassée | Réglé en T-118 |
| Autre logiciel lisant aussi `Impr. écran`, comme Steam en jeu | Deux captures pour un appui | Constaté ; changer la touche dans cet autre logiciel |
| Vidéo protégée dans Brave | Image noire sans avertissement | T-108 |
| Recopie du MP4 fragmenté vers un MP4 classique | Durée fausse dans les lecteurs | E-204, en premier |
| Son du micro relu dans la vidéo, changement de périphérique par défaut | Décalage ou coupure | E-202 |
| Encodeurs Intel et AMD ; AMD absent de ce poste | Repli logiciel, 1 Go de mémoire | E-201 |
| Mesures faites sur un seul poste | Comportement différent ailleurs | Avant toute diffusion |

## Mesures de M1 (T-118)

Application en Release, 19/12/2026, Windows 11 24H2 (26100.9711), trois écrans dont un HDR, RTX 4070 Ti SUPER. Tous les seuils sont tenus.

| Exigence | Seuil | Mesure |
|---|---|---|
| NFR-01, touche → sélecteur | p95 ≤ 200 ms | 183 à 189 ms, de l'envoi de la touche aux pixels affichés sur les trois écrans, deux séries de 50 essais et plus |
| NFR-02, mémoire privée une minute après dix captures | ≤ 150 Mo | 97 Mo ; 114 à 116 Mo lors d'un autre relevé, contre 471 avant |
| NFR-05, clavier | Parcours complet sans souris | Capture, pose, choix, déplacement, redimensionnement, recadrage, menu de l'icône et réglages |
| NFR-06, contraste | 4,5:1 texte, 3:1 icônes | Au moins 4,5:1 partout, cinq thèmes et barre du sélecteur (`ContrastTests`) |
| NFR-07, processeur au repos | ≤ 0,5 % sur 5 min | 0,001 % ; 109 ms de calcul en 301 s |
| NFR-08, réseau | Aucune connexion | 0, pendant dix captures et cinq minutes de repos |
| NFR-09, éditeur, 100 annotations en 3440 × 1440 | p95 ≤ 16 ms | 12,1 ms au plus, en déplacement, zoom et modification |
| NFR-10, textes | Aucun hors ressources | 0, recherche répétée à chaque test |

**Réserves**
- Contraste élevé essayé avec les styles correspondants de WPF, sans changer le réglage de Windows : à voir une fois en vrai à la recette (T-120).
- Refait après la mise à jour 26H2 (26300.10251) : délai p95 176 ms, puis 202 à 215 ms une heure plus tard, au-dessus du seuil, sans cause trouvée.
- Corrigé en T-119 (ARCH § 10) : p95 151 ms sur 20 essais, contre 205 pour l'ancienne version mesurée juste après. Mémoire 97 Mo, aucune connexion. Le premier appui après le lancement de la version de développement prend encore environ 200 ms.

# Prototypes de M6 (T-601)

Exécutés le 20/12/2026 sous Windows 11 (26300), SDK .NET 10.0.404. **Aucun essai sur un Mac ni sous Linux.** Planche : `docs/maquettes/28-portage.png`.

## P-07 — Dessiner un `.crow` sans WPF

**Configuration** : SkiaSharp 4.159.0, HarfBuzzSharp 15.0.0. `spikes/SkiaReference` écrit quinze projets avec le CROW actuel et leur image WPF ; `spikes/Skia`, sans aucun type Windows, les relit, les dessine et compare. Image fabriquée de 960 × 600.

**Tolérance** : un pixel est hors tolérance s'il s'écarte de plus de 48 sur 255 de tout pixel voisin de l'autre image ; 0,1 % au plus par scène.

| Scène | Pixels identiques | Écart de plus de 8 | Hors tolérance |
|---|---|---|---|
| Formes, pleines et tournées | 95,91 % | 1,130 % | 0,0040 % |
| Tirets et points | 98,46 % | 0,889 % | 0,0231 % |
| Flèches | 98,65 % | 0,436 % | 0,0033 % |
| Textes, cinq polices | 94,09 % | 3,210 % | 0,0776 % |
| Bulles | 98,22 % | 0,648 % | 0,0045 % |
| Dessin et surligneur | 98,07 % | 0,243 % | 0 |
| Étapes et tampons | 97,77 % | 0,708 % | 0,0057 % |
| **Flou, carreaux, masques** | **100 %** | 0 | 0 |
| Projecteurs | 99,98 % | 0,006 % | 0 |
| Loupes | 98,31 % | 0,512 % | 0,0012 % |
| Images, pointeur, zone remplie | 98,98 % | 0,011 % | 0 |
| Cadre et ombre | 92,11 % | 0,055 % | 0 |
| Sortie à 50 % | 90,25 % | 0,368 % | 0 |
| Image tournée, bande retirée, masque | 100 % | 0 | 0 |
| **Segoe UI en italique** | 99,12 % | 0,803 % | **0,3760 %, refusé** |

**Constats**
- `Annotations.cs`, `CrowDocument.cs`, `DocumentJson.cs` et `PixelRect.cs` compilent sans WPF **et sans une ligne changée**, avec des remplaçants de `Point`, `Vector`, `Color` et `BitmapSource`. Le calcul du flou et des carreaux a été recopié sans modification.
- Les quinze documents sont réécrits octet pour octet après lecture.
- Italique : WPF ne resserre pas les lettres de Segoe UI italique, HarfBuzz oui ; le texte est plus étroit de 3 pixels sur 260. Vérifié : sans ce resserrement, la scène passe. À accepter ou à reproduire au lot 1.
- Sans HarfBuzz, les scènes « Textes » (1,96 %) et « Sortie à 50 % » (0,43 %) étaient refusées.
- Les tirets d'un cadre arrondi doivent partir du même point que dans WPF, sinon ils sont décalés.
- De 1 à 30 ms par scène, sans aucun cache : mesure indicative, trop petite pour conclure sur NFR-09.

**Non essayé** : police absente du système, caractères hors de la police, écritures de droite à gauche, image avec profil de couleur, grandes images.

**Décision** : SkiaSharp est retenu pour le rendu commun. Les scènes deviennent des tests au lot 1.

## P-08 — Le sélecteur en Avalonia

**Configuration** : Avalonia et Avalonia.Headless 12.2.2, vrais pixels (`UseHeadlessDrawing = false`). `spikes/Avalonia` reprend `SelectionCursor.cs` et `PixelRect.cs` tels quels et redessine image figée, voile, cadre, repères, loupe et taille. Zone tracée de (500, 300) à (1299, 799) par des événements internes au programme.

| Échelle | Image rendue | Zone obtenue | Première image | Suivante |
|---|---|---|---|---|
| 100 % | 1920 × 1080 | 800 × 500, exacte | 826 à 887 ms, démarrage d'Avalonia compris | 1 ms |
| 150 % | 1920 × 1080 | exacte | 58 ms | 1 ms |
| 200 % | 1920 × 1080 | exacte | 57 ms | 2 ms |

**Constats**
- Le suivi de la souris et de la zone se réutilise sans changement ; seuls le dessin et la fenêtre sont à écrire.
- Avalonia 12.2.2, prévu pour SkiaSharp 3.119, fonctionne ici avec la 4.159.0 de CROW. Combinaison non annoncée par son éditeur : à surveiller à chaque mise à jour.
- Les deux prototypes compilent pour `linux-x64` et `osx-arm64`, bibliothèques natives comprises. **Compilé, pas exécuté.**
- Les durées sont celles d'un rendu sans écran : elles ne disent rien de NFR-01.
- À la compilation, Avalonia envoie des statistiques anonymes à son éditeur. Constaté après les premières compilations de ce prototype, puis coupé dans le projet (ARCH § 18.3).

**Non essayé** : plusieurs écrans, vraie fenêtre, vraie souris, clavier, lecteur d'écran.

**Décision** : Avalonia est retenu pour macOS et Linux. Le premier vrai affichage sera mesuré au lot 3.

# Prototypes de la version Rust (PLAN-RUST, lot L0)

Écrits et mesurés le 01/01/2027 : Rust 1.101, Windows 11 (26300), 32 processeurs logiques, RTX 4070 Ti SUPER. Tout s'est passé sur un **bureau Windows invisible** : ni les écrans, ni la souris, ni le micro de l'utilisateur n'ont servi. Ce que cela ne prouve pas est listé à la fin de chaque prototype.

## P-09 — Le sélecteur en winit et Skia (R-1)

**Configuration** : `spikes/RustSelector`, trois écrans (2560 × 1440, 3440 × 1440 HDR, 2560 × 1440, tous à 100 %), images fabriquées.

| Mesure | Seuil | Résultat |
|---|---|---|
| Ouverture sur trois écrans, 49 essais | ≤ 160 ms | 18 ms en médiane, 25 ms au 95ᵉ centile, **sans la capture des écrans** |
| Zone tracée, à rebours, écran entier, à cheval sur trois écrans | exacte au pixel | exacte dans les quatre cas |
| Suivi de la souris | – | 3,9 ms en médiane, 12,8 ms au 95ᵉ centile |
| Clics traversants, exclusion des captures | oui | oui |
| Mémoire privée, une minute après dix captures | ≤ 100 Mo | 3 Mo, sans le reste du programme |
| Taille du programme | – | 4,8 Mo |

**Non essayé** : capture des vrais écrans (`rust-selector reel`, à lancer avec l'accord de l'utilisateur), échelles différentes, vraie souris.

**Décision** : winit et Skia sont retenus pour les surfaces dessinées.

## P-10 — L'éditeur en Slint (R-2)

**Configuration** : `spikes/RustEditor`, image de 3440 × 1440 et 100 annotations, fenêtre de 3840 × 2160.

| Mesure | Seuil | Résultat |
|---|---|---|
| Redessin pendant un geste, moteur logiciel de Slint | ≤ 16 ms | 11,6 à 13,7 ms en médiane, 12,4 à 18,2 ms au 95ᵉ centile |
| Le même, moteur femtovg (carte graphique) | ≤ 16 ms | 11,4 à 14,1 ms en médiane, 14,1 à 16,3 ms au 95ᵉ centile |
| Clavier : tabulation, listes, curseurs, outils, annotations | complet | complet |
| Accents, touches mortes, AltGr, sélection et annulation dans une saisie | corrects | corrects |
| Nom, rôle et valeur lus par UI Automation | tous | tous |
| Taille du programme | – | 20,3 Mo |

**Constats**
- Une ombre portée coûtait 95 ms par image ; bornée à la zone modifiée, 8,3 ms.
- Les deux moteurs se valent : **le moteur logiciel est retenu**, il garde moins de mémoire au repos. Il ne rend pas une fenêtre transparente ; une liste qui dépasse d'une barre est donc une autre fenêtre.
- Slint 1.19 compile son moteur Skia avec une version plus ancienne que celle de CROW, et deux versions ne tiennent pas dans un programme. Ce moteur, inutilisé, est remplacé par une crate vide (`sans-skia`).
- Les contrôles livrés avec Slint ignorent le contraste élevé : CROW a les siens.
- Skia n'existe pas déjà compilé avec la bibliothèque C++ incluse : `MSVCP140.dll` et `VCRUNTIME140.dll` seront à livrer avec le programme.

**Non essayé** : Narrateur lui-même, thème de contraste réellement activé, saisie asiatique.

**Décision** : Slint est retenu pour les fenêtres à boutons. Le seuil est tenu en médiane ; au 95ᵉ centile, en plein écran 4K, le moteur logiciel le dépasse de 2 ms. À remesurer sur le vrai éditeur (L4).

## P-11 — La vidéo par Media Foundation (R-3)

**Configuration** : `spikes/RustVideo`, 2560 × 1440 à 60 images/s, H.264 High à 24 Mbit/s, AAC, MP4 fragmenté ; image et son fabriqués, horloge du son faussée de 100 ppm ; ordinateur occupé de 11 à 25 % par ailleurs.

| Mesure | Seuil | Résultat |
|---|---|---|
| Images perdues, NVIDIA, 10 min | ≤ 1 % | 10 sur 36 000, soit 0,03 % ; 0,25 % du processeur, 107 Mo |
| Images perdues, encodeur logiciel, 10 min | ≤ 1 % | 5 sur 36 000 ; 2,6 % du processeur, 768 Mo |
| Images perdues, Intel UHD 770, 2 min | ≤ 1 % | 0 sur 7 200 |
| Dérive du son | ≤ 40 ms en 60 min | −0,11 ms en 10 min (NVIDIA), +0,12 ms (logiciel) ; **0,7 ms en 60 min, par extrapolation** |
| Même essai sans correction | – | 29,5 ms en 5 min : l'essai voit bien une dérive |
| Processus tué | fichier relu | 17 982 images sur 18 000 (NVIDIA), 7 179 sur 7 200 (logiciel) |
| Repli logiciel | oui | oui, panne simulée |
| Taille du programme | – | 0,45 Mo |

**Constats**
- Huit des dix images perdues avec NVIDIA forment un seul trou d'environ 130 ms. L'encodeur n'a rien abandonné ; cause inconnue.
- À 128 × 96, Windows choisit un encodeur qui s'ouvre puis refuse la première image (`0xC00D36BB`) : le repli logiciel doit aussi couvrir les premières écritures.
- À 60 images/s, 4096 × 2304 et 3840 × 2400 sont refusés par NVIDIA et par l'encodeur logiciel (`0xC00D36B4`) ; 4096 × 2160 passe. C'est la limite du niveau 5.2.
- La durée annoncée vaut 0 après un processus tué : la recopie finale reste nécessaire.
- L'encodeur logiciel s'écarte de plus de 8 niveaux de couleur sur 491 images de 36 000, toujours les mêmes : c'est la compression.

**Non essayé** : vrai écran et vrai micro (`rust-video --reel f.mp4 600 materiel micro`, puis `verifie`, avec l'accord de l'utilisateur), synchronisation vue et entendue, AMD, disque plein, 60 minutes réelles.

**Décision** : Media Foundation, WGC et WASAPI par la crate `windows` sont retenus.

## Bilan de L0

Les seuils sont tenus partout où l'essai est possible sans toucher au poste de l'utilisateur, à la réserve du 95ᵉ centile de P-10. Restent, **avant la bascule** : les vrais écrans, le vrai son, le Narrateur et le contraste élevé. La migration continue (PLAN-RUST, L1).
