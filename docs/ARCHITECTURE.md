# CROW — Architecture

Documents liés : [PRD](PRD.md), [ROADMAP](ROADMAP.md), [PLAN](PLAN.md).

**Conventions.** « P-0x » : point que la documentation ne tranche pas, mesuré par un prototype de M0 ; résultats dans [SPIKES](SPIKES.md). « À vérifier » : non confirmé dans une source officielle.

## 1. Vue d'ensemble

Un seul exécutable WPF et un seul processus, aucun service. Seule exception : un relais administrateur de quelques dizaines de lignes pour `Impr. écran` (§ 5). Les quatre piliers sont des dossiers et des espaces de noms, pas des projets séparés.

```mermaid
flowchart TD
    Shell["Shell<br/>démarrage, icône, réglages, journal"]
    Trigger["Trigger<br/>raccourcis, conflit Impr. écran"]
    Capture["Capture<br/>image figée, écrans, fenêtres"]
    Overlay["Overlay<br/>sélection, épingles, dessin, incrustations"]
    Record["Record<br/>vidéo, audio, encodage"]
    Write["Write<br/>document, rendu, éditeur, export"]
    Library["Library<br/>projets, récentes, récupération"]

    Shell --> Trigger
    Shell --> Overlay
    Shell --> Record
    Shell --> Write
    Shell --> Library
    Overlay --> Capture
    Overlay --> Write
    Record --> Capture
    Record --> Overlay
    Library --> Write
```

| Module | Responsabilité | Ne fait pas |
|---|---|---|
| Shell | Cycle de vie, instance unique, icône, réglages, journal ; relie les autres modules | Aucune logique de capture ni de rendu |
| Trigger | Hook pour `Impr. écran`, `RegisterHotKey` pour le reste, conflits | N'ouvre aucune fenêtre métier |
| Capture | Énumère écrans et fenêtres, produit des images en pixels physiques | N'affiche rien |
| Overlay | Fenêtres superposées et textures à incruster dans la vidéo | N'encode rien |
| Record | Horloge, mixage, composition, encodage, découpe | Ne gère pas la sélection de zone |
| Write | Modèle du document, rendu unique écran et export, éditeur | N'accède pas aux écrans |
| Library | Fichiers `.crow`, sauvegarde automatique, récupération, recherche | Ne rend rien |

Les dépendances vont dans le sens des flèches, sans cycle. Les appels sont directs : pas de bus d'événements, pas de conteneur d'injection, pas d'interface à implémentation unique.

## 2. Pile technique

| Critère | **.NET 10 + WPF (retenu)** | WinUI 3 + Win2D | Electron |
|---|---|---|---|
| Accès aux API Windows | Direct par interop et WinRT | Direct | Module natif à écrire |
| Fenêtres superposées, transparentes, traversantes | Pris en charge de longue date | Interop supplémentaire | Possible, mise à l'échelle mixte délicate |
| Éditeur vectoriel et texte | `DrawingContext`, texte WPF | Win2D, très adapté | Canvas ou SVG |
| Mémoire au repos (NFR-02) | Compatible avec la cible, à mesurer | Comparable | Un moteur de navigateur complet |
| Dépendances de base | Aucune hors SDK | Windows App SDK, Win2D | Chromium, Node |

**Choix : .NET 10 et WPF**, cible `net10.0-windows10.0.26100.0`. .NET 10 (LTS) et .NET 11 (STS) sont pris en charge jusqu'à la même date, le 14 novembre 2028 ([politique de support](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)) ; .NET 11 n'apporte rien dont CROW ait besoin.

**Critère de révision, vérifié par P-02** : l'overlay WPF apparaît en 163 ms au 95ᵉ centile pour 200 ms visés (NFR-01). WPF est conservé ; le passage en Direct2D n'est pas nécessaire.

### Dépendances et licences

| Composant | Usage | Jalon | Licence | Obligation |
|---|---|---|---|---|
| .NET 10, WPF | Exécution, interface | M0 | MIT | Joindre les avis de licence du runtime distribué |
| [CsWin32](https://github.com/microsoft/CsWin32) | Génération des appels Win32, à la compilation | M0 | MIT | Aucune à l'exécution |
| [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows) | Direct3D 11, DXGI ; Media Foundation depuis M2 | M0 | MIT | Joindre l'avis |
| xUnit | Tests | M0 | Apache 2.0 | Non distribué |
| [NAudio](https://github.com/naudio/NAudio) | Paquet `NAudio.Wasapi` : WASAPI, périphériques (P-06) | M2 | MIT | Joindre l'avis |
| [SkiaSharp](https://github.com/mono/SkiaSharp) | Export WebP et PDF uniquement : Windows lit le WebP sans l'écrire, et n'écrit un PDF que par une imprimante | M4 | MIT ; avis de Skia à joindre | Joindre les avis |
| [Inno Setup](https://jrsoftware.org/files/is/license.txt) | Installeur | M1 | Licence Inno Setup, usage commercial permis | Conserver les mentions |

Les encodeurs H.264 et AAC sont ceux de Windows ou du pilote graphique, appelés par Media Foundation : CROW ne redistribue aucun codec. FFmpeg n'est pas utilisé. L'OCR est celui de Windows.

Les dépendances étudiées pour Linux sont au § 18 ; aucune n'est dans CROW.

Une nouvelle dépendance doit être ajoutée à ce tableau avec la raison pour laquelle Windows ou .NET ne suffit pas.

## 3. Séquences principales

### 3.1 De `Impr. écran` à l'éditeur

```mermaid
sequenceDiagram
    actor U as Utilisateur
    participant T as Trigger
    participant C as Capture
    participant O as Overlay
    participant W as Write
    participant L as Library
    U->>T: Impr. écran
    T->>C: Freeze()
    par Avant tout affichage
        C->>C: une image par écran
        C->>C: liste des fenêtres (ordre Z, cadres)
    end
    C-->>O: FrozenDesktop
    O->>O: affiche une fenêtre par écran
    U->>O: glisse (zone) ou clique (fenêtre)
    O->>C: Crop(rectangle physique)
    C-->>W: image source
    W->>W: copie dans le presse-papiers
    W->>L: crée le projet
    W-->>U: éditeur ouvert
    Note over C: FrozenDesktop libéré à la fermeture du sélecteur
```

L'image est prise **avant** que CROW affiche ou active une fenêtre : les menus et infobulles y figurent même s'ils se ferment ensuite (CAP-08).

### 3.2 Enregistrement

```mermaid
sequenceDiagram
    actor U as Utilisateur
    participant O as Overlay
    participant R as Recorder
    participant G as Fil vidéo
    participant A as Fil audio
    participant M as Sink Writer
    U->>O: zone et sources
    O->>R: Start(options)
    R->>M: ouvre le fichier (matériel, sinon logiciel)
    R->>O: compte à rebours, barre de contrôle
    par Jusqu'à l'arrêt
        loop Chaque période de 1/30 ou 1/60 s
            G->>G: dernière image WGC + incrustations
            G->>M: WriteSample(vidéo, temps)
        end
    and
        loop Chaque bloc audio
            A->>A: mixe, comble les silences
            A->>M: WriteSample(audio, temps)
        end
    end
    U->>R: Pause
    R->>R: mémorise l'instant
    U->>R: Reprise
    R->>R: décale l'horloge de la durée de pause
    U->>R: Stop
    R->>M: Finalize
    R->>R: recopie en MP4 classique
    R-->>U: aperçu et découpe
```

## 4. Capture

### 4.1 Source des images

| Usage | Méthode | Raison |
|---|---|---|
| Image figée | `Windows.Graphics.Capture` (WGC), un `GraphicsCaptureItem` par écran via `IGraphicsCaptureItemInterop.CreateForMonitor` | Prend en charge le format HDR |
| Repli image | `BitBlt` depuis le bureau | Sans bordure ni session, SDR uniquement |
| Vidéo d'écran ou de zone | WGC sur l'écran, recadrage sur GPU | — |
| Vidéo de fenêtre, capture CAP-17 | WGC `CreateForWindow` | Image de la fenêtre seule, même recouverte |

**Décision P-02** : WGC pour tous les écrans, `BitBlt` seulement si WGC échoue. En 8 bits, les deux tiennent NFR-01 avec des délais équivalents et une mire exacte au pixel. Le format FP16 des écrans HDR ajoute de 15 à 50 ms (P-03) ; délai complet à mesurer en T-105. Au lancement, CROW crée le périphérique graphique et prépare les sessions sans les démarrer : le premier appui prend alors environ 125 ms au lieu de 310, sans qu'aucune image ne soit prise.

**Échecs** : un écran en échec n'empêche pas les autres. S'il a été débranché ou modifié entre sa lecture et la capture, il est absent du résultat ; sinon, repli sur `BitBlt`. Une erreur n'est signalée que si aucun écran n'a pu être capturé.

Points d'attention WGC : la surface peut dépasser le contenu, seul le rectangle `ContentSize` est valide ([documentation](https://learn.microsoft.com/en-us/windows/apps/develop/media-authoring-processing/screen-capture)) ; un changement de taille impose `Recreate` sur le pool.

### 4.2 Coordonnées et mise à l'échelle

- Le processus est déclaré `PerMonitorV2` dans le manifeste.
- **Toute coordonnée interne est en pixels physiques du bureau virtuel**, de type `PixelRect` (entiers, négatifs admis). Les unités WPF n'existent que dans les fenêtres, converties à leur frontière.
- Une fenêtre de sélection **par écran**, positionnée par `SetWindowPos` en pixels physiques. Une fenêtre unique étirée sur des écrans d'échelles différentes serait floue ou décalée.
- Une sélection peut traverser plusieurs écrans : elle est assemblée à partir des images figées.
- Les cadres de fenêtre viennent de `DwmGetWindowAttribute(DWMWA_EXTENDED_FRAME_BOUNDS)`, sans la bordure invisible. Les fenêtres masquées par le système (`DWMWA_CLOAKED`) sont ignorées.

### 4.3 HDR

1. Pool en `R16G16B16A16Float` sur un écran HDR, `B8G8R8A8UIntNormalized` sinon.
2. En scRGB, la valeur 1,0 vaut 80 nits sur un écran HDR ([documentation](https://learn.microsoft.com/en-us/windows/win32/direct3darticles/high-dynamic-range)). Le blanc SDR de l'écran vaut `SDRWhiteLevel / 1000` dans cette échelle ([DISPLAYCONFIG_SDR_WHITE_LEVEL](https://learn.microsoft.com/en-us/windows/win32/api/wingdi/ns-wingdi-displayconfig_sdr_white_level)).
3. Division par ce blanc, puis encodage sRGB par une table de 65 536 valeurs, une par valeur `Half`.
4. Si une composante dépasse 1, les trois sont divisées par la plus grande : un orange très lumineux reste orange au lieu de virer au jaune ou au blanc.

Mesures P-03 ([SPIKES](SPIKES.md)) : contenu SDR restitué sans aucun écart, de 80 à 480 nits. En 8 bits, Windows écrête le contenu HDR à 80 nits et peut le rendre entièrement blanc : le format FP16 est donc obligatoire sur un écran HDR.

**Limite assumée** : les détails entre blancs plus lumineux que le blanc SDR sont perdus. Les conserver obligerait à assombrir le contenu SDR, ce que CAP-10 interdit.

### 4.4 Cas refusés par Windows

| Cas | Détection | Réponse |
|---|---|---|
| Fenêtre protégée par son application | `GetWindowDisplayAffinity`, interrogeable depuis un autre processus | Message nommant la cause |
| Vidéo DRM | Aucun signal de Windows ; moitié centrale de l'image noire (0, 0, 0) à 98 % ou plus | Avertissement « contenu probablement protégé » |
| Fenêtre élevée (administrateur) | Niveau d'intégrité du processus | Image capturée normalement (P-02) ; défilement automatique refusé avec message |
| Bureau sécurisé (UAC), session verrouillée | Échec de capture, notification de session | Message ; un enregistrement est mis en pause au verrouillage |

Mesures P-04 ([SPIKES](SPIKES.md)) : `GetWindowDisplayAffinity` rend la bonne valeur pour toute fenêtre d'un autre processus, *layered* ou non. Netflix dans Edge donne un centre noir à 99–100 %, sans protection déclarée : le seuil de 98 % vient de là.

### 4.5 Défilement (CAP-12)

- **Question** (`Overlay/ScrollChoice`) : une fois la zone choisie, d'où que vienne la demande, CROW ou l'utilisateur fait défiler. Le dernier choix est gardé (`ScrollByHand`) et proposé d'abord.
- **Automatique** (`Capture/ScrollCapture`) : molette simulée au tiers supérieur de la zone, là où un survol ne marque que ce qui est déjà pris. Le nombre de crans est réglé sur le premier déplacement mesuré, pour garder les deux tiers de l'image en commun.
- **Manuel** : s'il est choisi, dès que la souris s'éloigne, ou si rien ne bouge (programme administrateur), l'utilisateur fait défiler et CROW assemble. Même algorithme.
- **Arrêt** : `Entrée` est réservée par `RegisterHotKey` le temps du défilement, pour que la page ne suive pas un lien ; elle l'est une fois relâchée, car c'est souvent elle qui a validé la zone. `Échap` et la touche de capture arrêtent aussi.
- Chaque image attend deux vues identiques de suite, un tiers de seconde au plus : la page finit son animation.
- Assemblage (`Capture/Stitcher`) : chaque ligne est découpée en 16 cellules résumées par une empreinte. Seules les cellules qui ont changé votent pour un déplacement ; ce qui est fixe ne compte donc pas, ni une cellule pareille à celle du dessus, comme dans une barre de défilement. Un recouvrement mince demande plus de cellules retrouvées : les lignes d'un tableau se ressemblent.
- Chaque image reprend aussi le bas de la précédente, d'un huitième de sa hauteur au moins : un pied fixe, une barre des tâches qui change ou un bouton flottant ne restent qu'au bout de la page.
- Sans recouvrement sûr, par exemple parce que l'utilisateur tourne aussi la molette : CROW remonte jusqu'à retrouver ce qui est déjà pris, puis repart ; sinon, arrêt et résultat partiel. Deux vues identiques trois fois de suite : bas de la page.
- L'assemblage ne dépend pas de Windows ; il est testé sur des pages fabriquées. Hauteur limitée à 30 000 pixels.

### 4.6 Élément d'interface et fenêtre entière (CAP-11, CAP-17)

`ElementFromPoint` renverrait l'overlay de CROW. `Capture/ElementFinder` part donc de la fenêtre mémorisée au moment du gel (`AutomationElement.FromHandle`), puis descend vers le plus petit enfant contenant le point, hors du fil d'interface et pendant 200 ms au plus. D'ici là, la fenêtre entière est proposée.

En mode Fenêtre, l'image vient de WGC sur la fenêtre seule (`ScreenCapturer.Shoot`) : entière même recouverte, coins transparents. Elle est prise à la validation, et non au gel. En cas de refus, la partie visible de l'image figée est gardée.

### 4.7 Demande de capture

`CaptureRequest` réunit ce qu'il faut capturer, ce qu'il faut en faire (photo, vidéo, épingle, défilement, texte, mesure), la contrainte de taille, le pointeur et la destination. Les boutons, les raccourcis et les préréglages produisent tous cette demande ; le sélecteur rend un `Shot`, que `App.Use` distribue. Une image destinée à l'éditeur remplace celle du dernier éditeur utilisé, une fois celle-ci enregistrée ; une nouvelle fenêtre ne s'ouvre que s'il n'y en a pas, si elle attend une réponse, ou si l'utilisateur refuse de quitter une capture qui n'a pas pu être enregistrée.

**Ligne de commande (TRG-07)** : `Shell/CommandLine` traduit les arguments en la même demande. L'instance lancée les contrôle et les transmet à celle qui tourne par le canal nommé de `OpenRequests`, réservé au même utilisateur ; celle-ci les contrôle de nouveau. Code de sortie : 0 si l'ordre est transmis, 2 s'il est mal écrit.

### 4.8 Guide d'étapes (CAP-20)

`Capture/StepRecorder` relève les boutons de la souris toutes les 8 ms, comme pour les clics d'une vidéo : ni hook, ni lecture du clavier. À l'appui, il demande à UI Automation le nom de l'élément, capture la fenêtre cliquée (avec la fenêtre active de la même application, d'où vient un menu) ou l'écran pour le bureau et la barre des tâches, puis rend la main. Un double-clic compte pour une étape, un clic dans CROW pour aucune.

Chaque étape est une capture ordinaire qui porte `GuideStep` : identifiant du guide, titre, numéro, texte. Un guide n'a donc pas de fichier à lui ; `Library/Guides` le retrouve dans la bibliothèque, et une étape retirée reste une capture. L'export HTML tient en une page, images comprises, textes échappés, sans script.

## 5. Trigger : la touche `Impr. écran`

Windows 11 attribue par défaut cette touche à l'Outil Capture. Mesures P-01 sur 24H2, détaillées dans [SPIKES](SPIKES.md) :

| Méthode | Application ordinaire | Programme administrateur au premier plan |
|---|---|---|
| `RegisterHotKey`, réglage Windows absent, à 1 ou à 0 | Aucun appui reçu, malgré un enregistrement annoncé réussi | Aucun appui reçu |
| Hook `WH_KEYBOARD_LL` sur fil dédié | Tous les appuis reçus, Outil Capture jamais lancé | Aucun appui reçu |
| Même hook dans un programme administrateur | — | **Tous les appuis reçus** |

**Choix** : `Impr. écran` et ses combinaisons passent par le hook, les autres raccourcis par `RegisterHotKey` avec `MOD_NOREPEAT`. **CROW ne modifie aucun réglage Windows** : à sa fermeture, la touche revient d'elle-même à l'Outil Capture.

```mermaid
flowchart TD
    A[Appui sur une touche] --> B{"Impr. écran ?"}
    B -- non --> P[Laisser passer]
    B -- oui --> C{"Combinaison affectée<br/>à une action CROW ?"}
    C -- non --> P
    C -- oui --> D[Poster l'action au fil d'interface]
    D --> E[Consommer la touche]
```

**Règles du hook**
- Fil dédié qui ne fait que pomper les messages. La fonction de rappel compare, poste et rend la main : ni fichier, ni allocation notable, ni attente. Windows limite le délai de réponse et peut retirer sans prévenir un hook trop lent ([documentation](https://learn.microsoft.com/en-us/windows/win32/winmsg/lowlevelkeyboardproc)).
- Comme ce retrait n'est pas détectable, le hook est réinstallé au déverrouillage de la session, à la sortie de veille et toutes les 5 minutes.
- Le relâchement est consommé comme l'appui. `Alt+Impr. écran` et `Win+Impr. écran` passent à Windows.
- La fonction ne lit que le code de la touche et l'état des modificateurs. Les autres touches ne sont ni mémorisées ni journalisées.
- Si l'utilisateur affecte `Impr. écran` à « Aucune action », le hook n'est pas installé.

**Relais administrateur.** Devant un programme administrateur, Windows ne livre `Impr. écran` qu'à un autre programme administrateur (P-01). `Crow.Relay.exe` tient ce rôle :
- Il pose le même hook, limité à `Impr. écran`, et prévient CROW par `PostMessage`. Rien d'autre : ni fichier, ni réseau, ni réglage lu, ni commande acceptée.
- CROW publie sur une fenêtre de messages les combinaisons qu'il veut recevoir (`SetProp`). Le relais les lit à chaque appui, sans attendre CROW. Sans cette fenêtre, CROW est fermé et la touche est laissée à Windows.
- Les deux hooks coexistent : le premier servi consomme la touche, l'autre ne la voit pas. Sans relais, CROW fonctionne partout sauf devant les programmes administrateur.
- Il est lancé à l'ouverture de session par une tâche planifiée « autorisations maximales », créée par l'installeur. L'accord administrateur n'est demandé qu'à l'installation.
- Compilé en code natif (Native AOT) et placé dans `Program Files` : un programme ordinaire ne peut ni le remplacer, ni y injecter du code par les variables d'environnement de .NET.

**Limites restantes.** Un logiciel qui lit le clavier directement, comme Steam en jeu, réagit aussi à la touche : CROW ne peut pas l'en empêcher sans s'injecter dans le jeu, ce qui est exclu. L'écran d'autorisation de Windows (UAC) et l'écran verrouillé restent inaccessibles. Sur un compte sans droits administrateur, le relais n'a pas d'effet ; l'icône de notification permet de capturer.

**Rejetés** : CROW entier en administrateur, droits inutiles et glisser-déposer compromis ; `uiAccess`, qui exige une signature de confiance ; réglage Windows à 0, sans effet devant un programme administrateur.

**Premier lancement.** Aucun raccourci n'existe par défaut : `Impr. écran` n'est prise qu'après accord dans l'assistant, ou par un choix explicite dans les réglages. En cas de refus, CROW propose `Ctrl+Maj+F11`, reçu 5 fois sur 5 par `RegisterHotKey`. Un essai guidé demande ensuite d'appuyer sur le raccourci retenu ; sans réception en 30 s, CROW propose ce même remplacement. Fermé sans choix, l'assistant revient au lancement suivant.

## 6. Overlay

| Fenêtre | Particularités | Visible dans les captures |
|---|---|---|
| Sélection | Opaque, affiche l'image figée ; une par écran, créée au démarrage, cachée et vidée entre deux captures | Non, capture déjà faite |
| Barre de contrôle | Premier plan, ne prend pas le focus | Non |
| Cadre de la zone filmée | Transparent et traversant, dessiné à l'extérieur de la zone | Non |
| Épingle | Premier plan ; `WS_EX_TRANSPARENT` en mode traversant | Oui, comme une fenêtre ordinaire |
| Dessin en direct | Transparente, plein écran ; devient traversante hors dessin | Oui, en image comme en vidéo. Sur une fenêtre filmée seule, `Record` la capture à part et la pose par-dessus, à sa place. Sa barre n'y figure jamais |

**Règle unique en vidéo** : aucune fenêtre de commande de CROW n'est filmée, et les incrustations (webcam, clics, touches, dessin) sont composées par `Record`. Le résultat est ainsi identique pour une zone, un écran ou une fenêtre.

L'exclusion utilise `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` ([documentation](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowdisplayaffinity)). Vérifiée par P-04 pour WGC et `BitBlt`, fenêtre ordinaire ou transparente, écran HDR ou non : la fenêtre est absente et le fond reste visible. Si l'appel échoue, la barre est réduite à l'icône de notification.

**Bordure système.** Windows encadre par défaut l'élément capturé par WGC. `IsBorderRequired = false` la supprime sans demande à l'utilisateur ni empaquetage (P-04), alors que la [documentation](https://learn.microsoft.com/en-us/uwp/api/windows.graphics.capture.graphicscapturesession.isborderrequired) mentionne une capacité de paquet. Ce comportement peut changer : si la bordure réapparaît, elle est acceptée. Elle n'est gardée que pour une fenêtre filmée : Windows la fait suivre la fenêtre et ne la met pas dans l'image. Si elle disparaît, la barre et l'icône restent. Pour une zone ou un écran, CROW dessine son propre cadre (`RecordingFrame`) : quatre bandes exclues de la vidéo, que les clics traversent.

## 7. Record

| Sujet | Choix |
|---|---|
| Conteneur et codecs | MP4, H.264, AAC 48 kHz stéréo, par `IMFSinkWriter`. À l'export seulement : HEVC, AV1, ou le son seul en M4A |
| Encodage matériel | `MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS = TRUE` : le Sink Writer ne l'utilise pas par défaut ([documentation](https://learn.microsoft.com/en-us/windows/win32/medfound/mf-readwrite-enable-hardware-transforms)). En cas d'échec, réouverture à `FALSE` et message. Coût mesuré en 1440p à 60 images/s : 0,6 % du processeur et 0,3 Go avec NVIDIA, 4 % et 1 Go en logiciel |
| Cadence | Constante. WGC ne livre une image que si l'écran change ; CROW répète la dernière |
| Horloge | `QueryPerformanceCounter` unique pour image et son (`RecordClock`) |
| Pause | Retirée de l'horloge : les images ne sont plus écrites, et un bloc de son capté pendant la pause est jeté. Automatique si la session est verrouillée |
| Veille | Empêchée tant que des images sont écrites, écran compris (`SetThreadExecutionState`) ; permise de nouveau pendant une pause |
| Taille | Figée au départ, dimensions paires. Une fenêtre redimensionnée est ajustée avec bandes. Réduite au-delà de 4096 pixels de côté ou de ce que permet le niveau 5.2 de H.264 (4096 × 2304 à 30 images/s, environ 3950 × 2220 à 60) ; au moins 160 × 96, avec des bandes |
| Couleurs | Composition en RVB, puis conversion en NV12 BT.709 (16 à 235) par les shaders de `Compositor`. Laissée à Windows, la conversion passe en BT.601 pour les petites images, sans le dire. Écran HDR : mêmes règles que pour une image fixe (§ 4.3) |
| Qualité | 0,05, 0,1 ou 0,2 bit par pixel et par image : environ 11, 22 ou 44 Mbit/s en 1440p à 60 images/s |
| Fin | Arrêt demandé, fenêtre fermée (`IsWindow` à chaque image : `GraphicsCaptureItem.Closed` n'arrive pas sans fil à messages), ou écran débranché, contrôlé chaque seconde |
| Son système | WASAPI loopback, mode partagé. Chaque bloc est placé d'après son horodatage QPC, jamais d'après le nombre d'échantillons reçus |
| Silences | Sans aucun son, le loopback ne livre aucun bloc (P-06) ; le trou reste en silence, selon l'horloge |
| Dérive | Écart entre position audio et horloge mesuré en continu, corrigé par rééchantillonnage linéaire limité à 0,2 % ; recalage au-delà de 50 ms. Un micro de webcam dérive de 120 ms par heure sans correction (P-06) |
| Mixage | 200 ms après le temps réel, pour attendre les blocs en retard |
| Conversion du son | Par Windows (`AUTOCONVERTPCM`), vers 48 kHz stéréo : un son 5.1 garde sa voie centrale |
| Fin du son | Exactement celle de l'image ; l'arrêt attend les 200 ms du mixage |
| Micro muet | Signalé dans la barre si rien n'a dépassé −94 dB en 5 s : micro coupé, ou casque posé sur sa base |
| Changement de périphérique | Périphérique par défaut comparé toutes les 500 ms, rouvert s'il change. Erreur 0x88890004 : silence, nouvelle tentative toutes les 500 ms, message (REC-10). Débranchement vérifié par P-06 |
| Webcam | `MediaCapture` et `MediaFrameReader`, capteur couleur en 720p environ ; regardée sans être réglée si un autre programme s'en sert ; redemandée toutes les 1,5 s si elle manque. Allumée du compte à rebours à la fin de la vidéo, jamais avant |
| Clics et raccourcis | État lu à chaque image (`GetAsyncKeyState`), seulement si l'option est active : ni hook, ni suite de frappes reçue par CROW (`InputMarks.cs`). Dessinés par `Compositor`, à la place qu'avait le pointeur quand l'image a été prise. Pour une fenêtre filmée, seulement ce qui lui est destiné |
| Aperçu | `MediaPlayer` de Windows, images copiées dans une texture de la taille de la fenêtre (`VideoPlayer.cs`) ; il montre exactement l'image demandée |
| Découpe | Source Reader vers Sink Writer avec réencodage, précis à l'image ; son fondu sur 5 ms à chaque coupe (`VideoExport.cs`) |
| GIF | Écrit par CROW (`GifWriter.cs`) : seuls les pixels changés sont écrits, palette calculée pour chaque image ; 480 ou 800 pixels à 10 images/s, 1 200 à 15, ou au choix dans la fenêtre d'export, comme la lecture en boucle. L'encodeur WIC écrit des images entières et sa palette fait des bandes dans les dégradés |
| Export réglable (REC-12) | `VideoExportOptions` décide sans rien lire ni écrire : taille, cadence, débit, limites, réglages tout prêts. Commun à Windows et Linux, comme la fenêtre (`ExportWindow.Logic.cs`). Les derniers réglages servent au bouton « Enregistrer la découpe » ; tant qu'il n'y en a pas, la découpe garde la qualité d'enregistrement |
| Encodeurs proposés | Chacun écrit quelques images à la première ouverture de la fenêtre : un encodeur annoncé n'a pas toujours sa carte. Windows n'a pas d'encodeur AV1 logiciel, et son AAC s'arrête à 192 kbit/s : ces choix sont grisés |
| Compression | Qualité constante : `CODECAPI_AVEncCommonRateControlMode` = 3 et `AVEncCommonQuality`, donnés avec le format d'entrée. Taille de fichier : débit déduit de la durée gardée, son et table compris ; si le fichier dépasse, il est réencodé plus bas, trois fois au plus. Un encodeur a un plancher (celui de Windows, en logiciel, le premier) : si le fichier dépasse encore, l'export est refusé et CROW conseille une image plus petite |
| Réduction de l'image | `Scaler.cs`, par la carte graphique : moyenne des pixels couverts, car un simple échantillonnage abîme le texte |
| Taille annoncée | Trois extraits de 2 s sont vraiment encodés, dans le dossier provisoire, puis étendus à la durée ; une vidéo de 8 s ou moins est encodée en entier. La première image d'un GIF, la seule entière, n'est comptée qu'une fois |
| Dimensions en HEVC | Media Foundation donne la taille codée, multiple de 16 ; la vraie est dans `MF_MT_MINIMUM_DISPLAY_APERTURE` |

**Arrêt brutal (REC-06).** Écriture en MP4 fragmenté (`MFTranscodeContainerType_FMPEG4`) : après un processus tué à 5 minutes, les 18 000 images sont relues, alors qu'un MP4 classique est illisible (P-05). La durée annoncée par un fichier fragmenté est fausse ; à l'arrêt comme à la récupération, les flux sont recopiés sans réencodage dans un MP4 classique. La copie ne prend le nom final qu'une fois relue, et l'original n'est supprimé qu'ensuite. Si la place manque, l'original bien fermé prend le nom final, avec une durée annoncée environ 1 s trop courte ; mal fermé, il reste en `.part.mp4`.

**Reprise au démarrage.** Les `.part.mp4` de `Vidéos\CROW` sont remis en état en arrière-plan, sans question, puis un message le dit. Une coupure de courant peut laisser des zéros à la fin du fichier, que Windows refuse alors de lire : le fichier est coupé avant le dernier fragment entamé. Une vidéo sans image est effacée, une vidéo illisible est gardée sous le nom `_abîmée` et n'est plus essayée, et une vidéo inaccessible ou sans place pour sa copie attend le démarrage suivant.

**Images.** Un `IMFMediaBuffer` neuf par image, seules les textures sont réutilisées : sinon l'encodeur logiciel reçoit l'image précédente. Aucune image B (`CODECAPI_AVEncMPVDefaultBPictureCount = 0`) : elles retardent la vidéo de 33 ms. `MinUpdateInterval` à 60 % de la durée d'une image, soit 10 ms pour 60 images/s. L'heure de chaque image vient d'une minuterie de haute précision (`CREATE_WAITABLE_TIMER_HIGH_RESOLUTION`) : les autres se relâchent quand aucune fenêtre de CROW n'est visible.

**Disque plein.** Espace libre contrôlé chaque seconde, hors du fil de la vidéo ; départ refusé et arrêt propre sous 500 Mo. La copie finale ne passe pas sous cette réserve.

**File d'attente.** Douze textures au plus en cours d'encodage, nombre utilisé sans perte par P-05. Une treizième garde la dernière image jusqu'à la suivante, pour écrire sa vraie durée. Si aucune n'est libre, l'image est abandonnée et comptée (NFR-03) ; le son n'est jamais abandonné.

## 8. Write

### 8.1 Modèle du document

```mermaid
classDiagram
    class CrowDocument {
        int FormatVersion
        ImageRef Source
        PixelRect Crop
        ImmutableList~Annotation~ Items
        Finish Finish
        Tags
        GuideStep Guide
    }
    class Annotation {
        <<abstract>>
        Guid Id
        Style Style
    }
    class Arrow
    class Shape
    class TextNote
    class Step
    class Stroke
    class Redaction
    class Effect
    class Patch
    class Picture
    class Stamp
    class Lens
    CrowDocument *-- Annotation
    Annotation <|-- Arrow
    Annotation <|-- Shape
    Annotation <|-- TextNote
    Annotation <|-- Step
    Annotation <|-- Stroke
    Annotation <|-- Redaction
    Annotation <|-- Effect
    Annotation <|-- Patch
    Annotation <|-- Picture
    Annotation <|-- Stamp
    Annotation <|-- Lens
```

- Enregistrements (`record`) **immuables**. Coordonnées en pixels de l'image source, en `double`.
- L'ordre de la liste est l'ordre d'affichage. Le numéro d'une étape est calculé depuis cet ordre, jamais stocké.
- **Lien** : pas de type à part. Une flèche ou une ligne garde l'identifiant de la forme reliée à chaque bout (`Span.Start`, `Span.End`). `History.Add` recalcule les bouts à chaque modification (`Connectors.Relinked`) : il vise le centre de la forme et s'arrête à son contour. Forme supprimée : bout libre, sur place.
- **Bande retirée** : `ImageRef.Cuts` note les lignes ou colonnes enlevées ; l'image d'origine reste entière dans le fichier, jusqu'à la purge.
- **Cadre, ombre, taille** : `Finish`, appliqué seulement en sortie par `DocumentRenderer.Final`.
- **Image pivotée** : `ImageRef` garde le sens (quarts de tour, retournement) ; le fichier d'origine ne change pas et les coordonnées du document sont celles de l'image tournée.
- **Image ajoutée** : `Picture` ne garde que l'empreinte ; ses pixels, réencodés sans métadonnées, sont une entrée `images/` du projet.

### 8.2 Annulation

L'historique est une liste de `CrowDocument`. Les versions partagent leurs éléments inchangés : une étape coûte quelques références. Un glisser ne produit qu'une étape, au relâchement. Pas de classe de commande par action.

Retirer une bande ou changer la taille (WRT-19, WRT-20) ne crée pas d'image : le document note l'opération, le rendu l'applique. Deux actions remplacent vraiment l'image d'origine et vident l'historique, après confirmation : la purge et la reprise de l'image (CAP-21), qui garde les annotations, le cadre et les bandes si la taille est la même, et ramène au bord ce qui tomberait dehors.

### 8.3 Rendu unique

`DocumentRenderer.Draw(DrawingContext, CrowDocument, BitmapSource)` sert à l'écran et à l'export ; l'image d'origine est passée à part, le document n'en garde que l'empreinte. L'export passe par `RenderTargetBitmap` à 96 ppp, à l'échelle 1 : une unité vaut un pixel.

À l'écran, la carte graphique lisse les bords des formes un peu autrement que le processeur à l'export : environ 1,5 % des pixels du test, 47 niveaux d'écart au plus, aucun sur l'image elle-même (T-110). Un type d'annotation sans rendu lève une exception au lieu d'être omis : un masque oublié livrerait le secret.

Ordre : image source, effets (flou, pixellisation) et zones remplies, projecteurs, annotations, **masques opaques en dernier**. Un masque ne peut donc pas être recouvert par un contenu situé en dessous de lui, et son rectangle est aligné sur des pixels entiers, sans lissage des bords.

Les effets sont calculés une fois par zone puis mis en cache. Les masques sont posés avant ce calcul : un flou voisin ne laisse donc rien ressortir de ce qu'ils cachent (T-114). Une loupe agrandit de même l'image déjà masquée, pixel par pixel.

### 8.4 Export et masquage

1. Rendu aplati dans une image neuve.
2. Encodage sans métadonnée ni vignette.
3. Écriture dans un fichier temporaire, puis remplacement.

Garanties de WRT-06 : l'original n'est jamais transmis à l'encodeur. Le flou et la pixellisation peuvent parfois être inversés ; l'interface le précise et recommande le masque.

**Purge (WRT-27)** : remplace l'image source par l'image aplatie et vide l'historique ; il ne reste ni pixel masqué ou hors du cadre, ni texte d'annotation, ni ancienne image. Les annotations ne sont plus modifiables. Action confirmée, irréversible. Elle vise les fichiers de CROW, pas les sauvegardes ni les copies faites ailleurs.

**Données sensibles (WRT-24)** : `SensitiveText` cherche dans le texte lu par Windows, sur l'image entière déjà masquée, des formes connues : e-mail, téléphone, carte (clé de Luhn ou quatre groupes de quatre), IBAN, sécurité sociale, adresse IP, jeton, « mot de passe : … ». Les lettres lues pour des chiffres sont acceptées. Chaque donnée reçoit un vrai masque, annulable d'un geste. L'interface dit que la lecture peut en manquer : un numéro que Windows ne lit pas n'est pas masqué.

**Presse-papiers** : formats image standard et PNG, avec nouvelles tentatives si le presse-papiers est occupé. `CanUploadToCloudClipboard = 0` évite la synchronisation entre appareils sans retirer l'image de l'historique local ([documentation](https://learn.microsoft.com/en-us/windows/win32/dataxchg/clipboard-formats)).

## 9. Format de projet et stockage

### 9.1 Fichier `.crow`

Archive ZIP lue et écrite avec `System.IO.Compression` et `System.Text.Json` :

| Entrée | Contenu |
|---|---|
| `document.json` | `formatVersion`, date, annotations, recadrage, étiquettes, place dans un guide |
| `images/<sha256>.png` | Image source et images ajoutées, une fois chacune |
| `preview.png` | Vignette **aplatie**, masques compris |

- **Version** : entier, 1 au départ ; 2 pour un projet qui contient un pointeur, 3 s'il contient des tirets ou des pointillés, 4 avec une ombre, une bulle, un texte mis en forme ou une forme ajoutée depuis, 5 avec une zone remplie, 6 avec une image ajoutée ou pivotée, une annotation tournée ou un groupe, 7 avec un lien, un tampon, une loupe, un projecteur, un calque caché ou verrouillé, une bande retirée, un cadre, une étiquette ou une étape de guide. Le fichier porte la plus ancienne version qui sait le lire. Une version plus récente que celle de l'application est refusée avec un message, sans écriture.
- **Migration** : aucune à faire jusqu'ici. Chaque version ne fait qu'ajouter des champs, dont l'absence a un sens ; les versions 1 à 7 se lisent avec le même code. Le premier changement qui casserait cette règle ajoutera une conversion à l'ouverture.
- **Contrôles à la lecture** : seules les entrées attendues sont lues, sans extraction sur disque ; document limité à 50 Mo, image à 32 768 pixels par côté et 200 mégapixels ; une zone remplie ne dépasse pas l'image qu'elle recouvre ; images ajoutées limitées à 200 mégapixels et 1 Go en tout.

### 9.2 Emplacements

| Donnée | Emplacement |
|---|---|
| Projets et vidéos | `%LOCALAPPDATA%\CROW\Library\`, modifiable |
| Réglages | `%LOCALAPPDATA%\CROW\settings.json` |
| Journaux | `%LOCALAPPDATA%\CROW\logs\`, 5 fichiers de 1 Mo |
| Temporaires | `%LOCALAPPDATA%\CROW\temp\`, vidé au démarrage après récupération |

Le dossier Images n'est pas utilisé par défaut : OneDrive peut le synchroniser, ce qui contredirait la promesse locale.

- **Sauvegarde automatique** : 2 s après la dernière modification, dans un fichier temporaire, qui remplace ensuite le projet. Nouvel essai pendant 0,2 s si un autre programme, ou l'historique, lit le fichier à cet instant.
- **Récupération** : un fichier `.open` à côté de chaque projet ouvert ; présent au démarrage, il déclenche la proposition de reprise.
- **Bibliothèque** : les fichiers `.crow` font foi. L'index (`CaptureIndex`) est en mémoire, avec un cache JSON reconstruisible, `%LOCALAPPDATA%\CROW\index.json`. Plafond visé : 10 000 éléments ; au-delà, SQLite.
- **Texte des captures (LIB-05)** : lu par Windows hors du fil d'interface, une capture à la fois, les plus récentes d'abord, jamais pendant une vidéo ou une capture ; relu seulement si le fichier change, et, pour une capture ouverte, une fois l'éditeur fermé : seules ses étiquettes sont suivies d'ici là. Dès que change ce qui cache l'image (masque, flou, retouche, image posée, cadre, bande retirée), ou l'image elle-même (purge, reprise), l'index oublie son texte jusqu'à la fermeture : le fichier, enregistré jusqu'à 2 s plus tard, le montrerait encore. C'est l'image finale qui est lue : ce qu'un masque cache n'entre pas dans l'index. Un réglage arrête cette lecture et efface les textes déjà lus. Une recherche parmi 1 000 captures prend moins de 3 s, chargement de l'index compris.
- **Historique** : `Library/HistoryView` lit les dossiers des captures et des vidéos et les suit (`FileSystemWatcher`) tant qu'il est visible. Seules les vignettes à l'écran existent ; celle d'une capture vient de `preview.png`, lue hors du fil d'interface ; celle d'une vidéo, avec sa taille et sa durée, est demandée à Windows, qui la garde comme pour l'Explorateur. Fermé, il ne garde rien. Dans la fenêtre de CROW, les captures sont mises en rangées par jour : WPF ne sait rendre à la demande que des rangées, pas une grille. La fenêtre calcule sa hauteur d'après elles (`MainWindow.Fit`), sans `SizeToContent`, qui déferait l'ancrage aux bords de Windows. Ses deux onglets, images et vidéos, partagent les mêmes tuiles et la même vue, filtrée (`HistoryKind`) ; ils sont posés dans la barre de titre par `WindowChrome`, sous laquelle Windows dessine toujours ses propres boutons.
- **Suppression** : vers la Corbeille de Windows, après confirmation. Un projet ouvert laisse sa place à son voisin et n'est plus enregistré ; la fenêtre d'une vidéo se ferme, sauf pendant un export, où la suppression est refusée.
- **Vidéos** : MP4 dans `Vidéos\CROW`, hors de la bibliothèque ; `.part.mp4` pendant l'enregistrement.
- **Réglages illisibles** : fichier renommé en `.bak`, valeurs par défaut, message.
- **Réglages tenus par un autre programme** au démarrage : nouveaux essais pendant 1 s, puis valeurs par défaut et message ; la session n'écrit alors rien, et le fichier est gardé tel quel.

## 10. Fils d'exécution et ressources

| Fil | Travail | Règle |
|---|---|---|
| Interface (STA) | Fenêtres, raccourcis, éditeur | Aucune attente de plus de 50 ms |
| Pool .NET | Encodage d'images, sauvegarde, OCR, UI Automation | Reçoit des données immuables ou des images gelées (`Freeze()`) |
| Vidéo | Images WGC (`CreateFreeThreaded`), composition, envoi | Contexte D3D immédiat partagé avec les rappels WGC, protégé par `SetMultithreadProtected` |
| Audio | Un par source, plus le mixage | Jamais bloqué par la vidéo |

**Ressources GPU**
- Un `ID3D11Device` par processus, créé à la première utilisation et recréé après `DEVICE_REMOVED`.
- Chaque image WGC est libérée dès sa copie ; toute ressource native est en `using`.
- L'image figée de trois écrans (2560 × 1440, 3440 × 1440, 2560 × 1440) pèse environ 49 Mo en 32 bits. Elle est libérée à la fermeture du sélecteur.
- À la fermeture aussi, chaque fenêtre de sélection perd son image et passe à 1 × 1 pixel.
- Les pixels figés sont en mémoire native (`FrozenScreen`), rendue dès la fermeture du sélecteur sans attendre le ramasse-miettes. Une image WPF n'est créée que pour l'affichage et pour la zone découpée.
- Quand le sélecteur est fermé et l'application inactive, la mémoire graphique est rendue (`IDXGIDevice3::Trim`) et le ramasse-miettes forcé : les images WPF ne rendent leur mémoire native qu'à leur finalisation. Le périphérique, lui, est gardé.
- Délai d'ouverture (NFR-01), 205 ms au 95ᵉ centile avant ces choix, 151 après, sur le même poste et au même moment :
  - les `GraphicsCaptureItem` des écrans sont gardés d'une capture à l'autre, environ 35 ms gagnées. Un écran déplacé ou redimensionné est redemandé, un échec aussi ;
  - le périphérique est gardé, environ 18 ms ;
  - le voile est une seconde image, assombrie en parallèle dès la capture, et non un calque dessiné par WPF ;
  - la liste des fenêtres est lue pendant la capture.
- Capture demandée depuis une fenêtre de CROW (`App.Capture`) : elles sont toutes retirées de l'écran par `DWMWA_CLOAK`, sans animation ni changement d'état, puis deux `DwmFlush` attendent que l'écran ne les montre plus. Les cacher ou les réduire laisserait une trace dans l'image. Avec un délai, le clavier passe à l'application du dessous ; sans délai, non, car elle pourrait le reprendre au sélecteur. Le raccourci, lui, ne retire rien : c'est le moyen de capturer CROW.
- Le compte à rebours ne prend pas le clavier, pour qu'un menu ouvert le reste, et quitte l'écran avant l'image.
- Traits du sélecteur (`SelectionMarks.cs`) : cœur clair et bord d'encre, pour se voir sur tout fond, et tous à l'extérieur de la zone. Les lignes de repère sont dessinées une fois puis déplacées : redessinées à chaque mouvement, elles coûteraient à un rendu par le processeur.
- Mémoire au repos (NFR-02), 471 Mo avant T-118, 97 après. Quatre causes, chacune mesurée :
  - les tampons du rendu accéléré de WPF, environ 250 Mo. Le sélecteur est dessiné par le processeur, ce qui ajoute environ 25 ms à son ouverture ; le cadre suit la souris aussi vite. Le rendu accéléré n'est actif que tant qu'un éditeur est ouvert ;
  - ceux que WPF garde après le dernier éditeur, environ 30 Mo : une fenêtre hors de l'écran provoque l'affichage qui les rend ;
  - ceux que le pilote garde après une capture, même périphérique abandonné, environ 80 Mo : `IDXGIDevice3::Trim` les rend ;
  - une image par copie dans le presse-papiers, jamais libérée par `DataObject.SetImage` : CROW dépose lui-même un DIB.
- Perte du périphérique pendant un enregistrement : finalisation du fichier, message, pas de reprise automatique.

## 11. Erreurs, journal et sécurité

**Erreurs.** Une opération échouée est interceptée au niveau de l'action (capturer, exporter, enregistrer) : message en français avec cause et geste possible, détail technique au journal. Une exception imprévue déclenche une sauvegarde du document ouvert avant la fermeture. « Quitter » ferme d'abord les éditeurs : si l'un n'a pas pu être enregistré et que l'utilisateur le garde, CROW reste ouvert.

**Thème.** Cinq thèmes tirés de `branding/charte.html` : Plume, Encre, Ambre, et deux à une seule couleur. « Automatique », par défaut, choisit Plume ou Encre selon Windows. Chacun pose une dizaine de couleurs (`Shell/Theme.cs`) sur les styles Windows 11 fournis par `ThemeMode`, API de WPF encore marquée expérimentale. Le contraste élevé de Windows passe avant la charte. Les messages et les questions (`Shell/Dialog`), le compte à rebours et les barres flottantes suivent le thème ; le sélecteur et le dessin à l'écran gardent les couleurs de la charte, car ils sont posés sur l'image de l'écran. La boîte de Windows ne sert plus que si WPF ne peut pas montrer l'erreur imprévue.

**Journal.** Le message des exceptions est omis, car il contient souvent un chemin ou un nom de document ; restent le type, le code et la pile d'appels. Version, configuration des écrans, durées, codes d'erreur. Jamais de titre de fenêtre, chemin utilisateur, texte reconnu, touche ni image.

| Menace | Réponse |
|---|---|
| Secret retrouvé dans un export masqué | Aplatissement et tests sur les octets (WRT-06) |
| Secret conservé dans le projet | Vignette aplatie, purge proposée, avertissement au partage d'un `.crow` |
| Frappe d'un mot de passe filmée | Option inactive par défaut. Seules les combinaisons avec `Ctrl`, `Alt` ou `Win` et les touches de fonction sont affichées ; sans ces touches, les lettres ne sont pas lues. `AltGr`, `Ctrl+Alt` avec un chiffre ou un signe, et les codes `Alt+pavé numérique` écrivent du texte : écartés, comme une lettre déjà enfoncée quand `Ctrl` arrive. Pas de mode complet. Rien n'est écrit sur disque hors de la vidéo |
| Hook clavier perçu comme un espion, ou détourné | Seule `Impr. écran` est examinée ; aucune touche conservée ; code isolé dans un seul fichier |
| Relais administrateur détourné pour obtenir des droits | Aucune entrée hors des combinaisons autorisées, code natif, dossier protégé en écriture ; s'il est compromis par un bogue, le § 5 borne ce qu'il sait faire |
| Programme ordinaire se faisant passer pour CROW auprès du relais (fenêtre du même nom, mutex pris d'avance) | Il ne reçoit qu'un numéro de combinaison et le droit de passer au premier plan ; au pire `Impr. écran` cesse de marcher. Accepté (revue T-121) |
| Relais remplacé par un autre programme | Posé par l'installeur dans `Program Files`, modifiable en administrateur seulement ; dossier d'installation imposé |
| Enregistrement à l'insu de l'utilisateur | Indicateur permanent, pas de démarrage sans action ; verrouiller la session annule le compte à rebours ou met la vidéo en pause ; webcam fermée dès la dernière image |
| Fichier `.crow` piégé | Contrôles du § 9.1, aucun code ni chemin dans le format |
| Faux programme posé à côté d'un projet | L'Explorateur est lancé par son chemin complet ; CROW quitte le dossier du projet dès son démarrage |
| Projet qui coûterait des minutes ou des gigaoctets à dessiner | L'index ne le dessine pas (`DocumentRenderer.IsHeavy`) ; l'ouvrir reste un choix de l'utilisateur, car un refus rendrait illisible une capture très annotée |
| Texte d'une capture relu dans l'index | Même dossier et mêmes droits que les captures ; masques respectés ; lecture désactivable, textes effacés avec elle |
| Ordre piégé sur le canal de CROW | Canal réservé au même utilisateur, arguments contrôlés à la réception, fichier de sortie limité aux extensions d'images |
| Nom de bouton piégé dans un guide | Textes échappés en HTML et en Markdown, aucun script dans la page |
| Vidéo piégée, aux images plus petites qu'annoncé | Taille réelle contrôlée avant toute lecture |
| Fuite réseau | Un seul fichier parle au réseau, `Shell/Updates.cs`, et seulement sur demande (NFR-08) ; aucun code réseau dans le relais |
| Fausse mise à jour | HTTPS ; adresse construite par CROW, jamais reprise de la réponse ; numéro de forme stricte, plus récent que le sien ; tailles bornées ; empreinte SHA-256 contrôlée sur le fichier écrit, gardé ouvert jusqu'à la fin de l'installation. **Limite** : l'empreinte vient de GitHub, comme le fichier. Elle ne protège pas d'un compte GitHub piraté ; il faudrait signer les programmes |

## 12. Dépôt

```text
CROW/
├─ Crow.slnx
├─ Directory.Build.props  version de CROW, du relais et de l'installeur
├─ CHANGELOG.md           ce qui change à chaque version
├─ CLAUDE.md              consignes pour l'agent de développement
├─ docs/                  PRD, ARCHITECTURE, ROADMAP, PLAN, SPIKES
├─ installer/crow.iss
├─ spikes/                prototypes M0, hors de l'application
├─ src/Crow/
│  ├─ Crow.csproj         app.manifest, NativeMethods.txt
│  ├─ App.xaml(.cs)
│  ├─ Shell/  Trigger/  Capture/  Overlay/  Write/  Library/
│  ├─ Record/             vidéo : `Recorder`, `Compositor`, `VideoFile`, `RecordClock`, `SoundSource`, `SoundTrack`, `Mf`
│  └─ Resources/          Strings.resx, thèmes, icônes
├─ src/Crow.Relay/        relais administrateur, Native AOT
├─ src/Crow.Core/         fichiers communs de src/Crow, sans WPF (§ 18.5)
├─ src/Crow.Desktop/      fenêtres Avalonia de Linux, distribuées à l'essai (§ 18.10)
└─ tests/                 Crow.Tests, Crow.Core.Tests, Crow.Desktop.Tests
```

## 13. Distribution

- **Publication** : `win-x64`, autonome, ReadyToRun (premier appui plus court, P-02), sans élagage (non pris en charge par WPF, à vérifier pour .NET 10).
- **Installeur** : Inno Setup, dans `Program Files`, avec accord administrateur : le relais l'exige. CROW lui-même tourne sans droits particuliers.
- **Signature** : aucune pour l'usage personnel ; SmartScreen peut avertir à l'installation. Certificat nécessaire avant toute diffusion.
- **Compilation** : `installer/build.ps1`, avec Inno Setup 6. Résultat : `installer/out/CROW-<version>.exe`, environ 64 Mo.
- **Version** : un seul numéro, dans `Directory.Build.props`. Le deuxième nombre suit le jalon, le troisième avance à chaque mise à jour installée. Étiquette Git `v<version>` sur le commit installé. `build.ps1` refuse un numéro absent de `CHANGELOG.md`, ou déjà étiqueté sur un autre commit.
- **Habillage** : thème sombre d'Inno Setup, fond encre, `cote.png` et `coin.png` tirés de `branding/svg`. Deux bandes remplacent la barre de progression de Windows, qui n'accepte pas de couleur. En contraste élevé, la barre de Windows reste.
- **Mise à jour** : nouvelle installation par-dessus, à la main ou depuis les réglages (TRG-09). `Shell/Updates` lit la dernière version publiée, télécharge l'installeur dans `temp\update` et le lance avec `/SILENT /reopen` : il rouvre CROW par la tâche `CROW ouverture`, donc sans droits administrateur, même si l'installation échoue après l'avoir fermé. Refusée pendant une vidéo. La vérification au lancement attend 20 s et n'insiste pas en cas d'échec. Un fichier publié sous un autre nom que `CROW-<version>.exe`, ou une étiquette autre que `v<version>`, ne sera pas trouvé. L'installeur signale `Local\CROW.Quit` : CROW s'arrête comme par « Quitter », éditeurs enregistrés.
- **Fichiers `.crow`** : associés à CROW. Si CROW tourne déjà, la seconde instance lui donne le chemin par un canal nommé réservé au même utilisateur (`OpenRequests`), puis s'arrête.
- **Désinstallation** : retire le relais, sa tâche planifiée et le lancement au démarrage, demande s'il faut conserver la bibliothèque (oui par défaut).

## 14. Décisions

| N° | Contexte | Choix | Rejeté | Conséquence |
|---|---|---|---|---|
| D-01 | Pile | .NET 10 + WPF | WinUI 3, Electron | Interop pour la capture et la vidéo |
| D-02 | Structure | Un exécutable, un projet | Un projet par pilier | Discipline de dépendances par convention |
| D-03 | Contenu éphémère | Figer puis afficher | Overlay transparent sur l'écran vivant | Environ 49 Mo le temps du choix |
| D-04 | Annulation | Versions immuables | Patron Commande | Le modèle doit rester immuable |
| D-05 | Rendu | Un seul, WPF, pour écran et export | Skia pour l'export | Export sur processeur, acceptable pour une image |
| D-06 | Vidéo | Media Foundation | FFmpeg | Pas de codec à distribuer, API plus verbeuse |
| D-07 | Incrustations | Composées par CROW | Filmées à l'écran | Résultat identique pour fenêtre, zone et écran |
| D-08 | Stockage | Fichiers `.crow` | Base SQLite | Recherche limitée à environ 10 000 éléments |
| D-09 | Empaquetage | Inno Setup | MSIX | Aucune sur la bordure WGC, retirée sans MSIX (P-04) |
| D-10 | Masquage | Masque opaque distinct du flou | Flou présenté comme protection | Deux outils à expliquer |
| D-11 | `Impr. écran` | Hook clavier, réglage Windows intact | `RegisterHotKey` et modification du registre | Relais nécessaire devant un programme administrateur |
| D-12 | Format pendant l'enregistrement | MP4 fragmenté, recopié à l'arrêt | MP4 classique, segments de 10 s | Espace doublé le temps de la recopie |
| D-13 | Fenêtres administrateur | Relais séparé, minimal | CROW en administrateur, `uiAccess` | Installation avec accord administrateur, second processus |

## 15. Tests

**Automatisés** (`dotnet test --solution Crow.slnx`)
- Géométrie : coordonnées négatives, sélections sur plusieurs écrans, conversions d'échelle.
- Document : 200 annulations et rétablissements, numérotation, aller-retour JSON, migrations, fichiers corrompus.
- Rendu : comparaison à des images de référence, avec tolérance pour le texte.
- **Masquage** : après export, chaque pixel de la zone vaut la couleur du masque ; les blocs PNG et segments JPG sont limités à une liste autorisée.
- Conversion HDR sur valeurs synthétiques ; assemblage du défilement sur images enregistrées.
- Horloge d'enregistrement : pauses, silences et périphérique qui dérive, sur blocs audio synthétiques, sans matériel.
- Décision du hook (consommer, laisser passer, action) : fonction pure testée pour chaque combinaison de modificateurs.

**Manuels, sur matériel réel**

| Vérification | Configuration |
|---|---|
| Échelles mixtes, écran à gauche | Trois écrans du poste, l'un passé à 150 % |
| HDR | Écran principal du poste, à deux réglages de luminosité SDR |
| Encodage matériel et repli | NVIDIA, Intel, puis matériel désactivé |
| Dérive audio | 60 minutes, métronome |
| Menus, UAC, vidéo DRM, fenêtre administrateur | Windows 11 24H2 |
| Arrêt brutal, disque plein | Processus tué ; volume virtuel de petite taille |

## 16. Couverture des dix contraintes

| Contrainte | Section | Prototype | Repli |
|---|---|---|---|
| 1. `Impr. écran` | 5 | P-01, conclu | Autre raccourci, icône de notification |
| 2. Écrans multiples | 4.2 | P-02, conclu | Sans objet |
| 3. HDR | 4.3 | P-03, conclu | `BitBlt` avec avertissement, exact pour le contenu SDR seulement |
| 4. WGC, bordure, curseur, exclusion | 4.1, 6 | P-04, conclu | Bordure acceptée, icône seule |
| 5. Cas refusés | 4.4 | P-02 et P-04, conclus | Avertissement sur image noire |
| 6. Contenu éphémère | 3.1 | P-02, conclu | Capture retardée |
| 7. Vidéo | 7 | P-05 et P-06, conclus | Encodage logiciel |
| 8. Masquage irréversible | 8.4 | Tests automatisés | — |
| 9. Vie privée | 6, 11 | — | — |
| 10. Licences | 2 | — | — |

**Curseur** : WGC permet de l'inclure ou non (`IsCursorCaptureEnabled`). Pour l'image, CROW capture sans curseur et relève sa forme et sa position avant d'ouvrir le sélecteur (`Capture/PointerShot`) ; il devient une annotation, jamais des pixels de l'image d'origine (CAP-14). Windows le dessine sur du noir puis sur du blanc : l'écart donne sa transparence, et les pixels qui inversent le fond sont calculés d'après l'image figée.

## 17. Hypothèses

- Windows 11 24H2 (build 26100) est la version minimale testée.
- Configuration de référence : RTX 4070 Ti SUPER, Intel UHD 770, trois écrans à 100 %, dont un en coordonnées négatives (x = −2560) et le principal en mode HDR.
- L'OCR Windows fonctionne sans empaquetage : constaté sur ce poste (français et anglais installés, limite de 10 000 pixels par côté).

## 18. Linux (M6)

État : `Crow.Core`, l'éditeur Avalonia et la capture sous Linux passent leurs tests sous Windows et dans un **Linux virtuel** (Ubuntu 24.04 dans WSL, écrans simulés). Aucun essai sur une vraie machine Linux. macOS n'est plus visé. Le lot 6 (texte, défilement, guides, préréglages) est écrit pour Linux. Résultats des prototypes : [SPIKES](SPIKES.md), P-07 et P-08.

```mermaid
flowchart TD
    Src["Fichiers communs de src/Crow<br/>document, annulation, .crow, rendu,<br/>recherche, guides, décisions de l'éditeur"]
    Core["Crow.Core (net10.0)<br/>types de remplacement, SkiaSharp"]
    Win["Crow (WPF)<br/>Windows"]
    Desk["Crow.Desktop (Avalonia)<br/>fenêtres de Linux"]
    Lin["Linux<br/>X11, portails xdg, PipeWire, GStreamer, Tesseract"]
    Win -->|compile| Src
    Core -->|compile| Src
    Desk --> Core
    Desk --> Lin
```

### 18.1 Choix

| Sujet | Choix | Écarté | Raison |
|---|---|---|---|
| Interface de Linux | Avalonia 12 | .NET MAUI ; interface native ; moteur de navigateur | MAUI ne couvre pas Linux ; Avalonia reprend XAML, C# et SkiaSharp, déjà là |
| Interface de Windows | WPF conservé | Avalonia partout | Version en service, mesurée et réglée (NFR-01, 02, 09) |
| Code commun | Les mêmes fichiers source, compilés deux fois : avec WPF par `Crow`, avec ses remplaçants par `Crow.Core` | Deux copies du modèle ; réécrire le modèle sur de nouveaux types | Une correction vaut pour les deux systèmes, et la version Windows ne change pas (§ 18.5) |
| Rendu | SkiaSharp et HarfBuzz sous Linux, à l'écran comme à l'export | Dessin par Avalonia | Export sans fenêtre, même résultat partout |
| Rendu de Windows | WPF, comparé à SkiaSharp par les scènes de P-07 devenues des tests | Bascule immédiate | Un seul rendu est le but ; la bascule attend NFR-09 mesurée et un accord |
| Accès au système | Une interface C# par besoin, dans `Crow.Desktop` seulement | Couche générale pour les deux | Une seule implémentation, Linux : la règle du § 1 est respectée, et Windows garde ses appels directs |
| Linux | X11 d'abord, puis Wayland par les portails | Wayland seul | X11 permet presque tout ; Wayland passe par l'accord du système |

### 18.2 Ce que fournit Linux

| Besoin | Linux |
|---|---|
| Image de l'écran | X11 direct ; portail [Screenshot](https://flatpak.github.io/xdg-desktop-portal/docs/doc-org.freedesktop.portal.Screenshot.html) |
| Vidéo | X11 ou portail [ScreenCast](https://flatpak.github.io/xdg-desktop-portal/docs/doc-org.freedesktop.portal.ScreenCast.html) et PipeWire ; GStreamer |
| Exclure ses propres fenêtres | Aucun moyen général |
| Raccourcis | `XGrabKey` ; portail [GlobalShortcuts](https://flatpak.github.io/xdg-desktop-portal/docs/doc-org.freedesktop.portal.GlobalShortcuts.html), complet [depuis GNOME 48](https://release.gnome.org/48/developers/), présent dans KDE |
| Fenêtre au-dessus des autres, à une place donnée | X11 oui ; Wayland : seulement par [layer-shell](https://wayland.app/protocols/wlr-layer-shell-unstable-v1), présent dans KDE, noté absent de GNOME |
| Texte d'une image | Tesseract |

**Wayland dans Avalonia** : facultatif depuis la 12.1 et [annoncé à un stade précoce](https://docs.avaloniaui.net/docs/platform-specific-guides/linux). Par défaut, Avalonia passe par XWayland : les fenêtres s'affichent, mais la capture doit quand même utiliser les portails.

### 18.3 Dépendances étudiées

| Composant | Version | Licence | Usage | Remarque |
|---|---|---|---|---|
| [Avalonia](https://www.nuget.org/packages/Avalonia) | 12.2.2 | MIT | Fenêtres | Demande SkiaSharp 3.119.4 ou plus ; essayé avec la 4.159.0 de CROW |
| Avalonia.Headless | 12.2.2 | MIT | Tests sans écran | Non distribué |
| SkiaSharp | 4.159.0 | MIT | Rendu | Déjà dans CROW |
| SkiaSharp.HarfBuzz, HarfBuzzSharp | 4.159.0, 15.0.0 | MIT | Crénage du texte | Sans lui, les textes s'élargissent |
| [Selawik](https://github.com/microsoft/Selawik) | 1.01 | SIL OFL 1.1 | Remplacer Segoe UI, absente de Linux | Adoptée : mêmes largeurs, interligne de Segoe UI imposé, italique obtenu par inclinaison |
| [GStreamer](https://gstreamer.freedesktop.org/documentation/frequently-asked-questions/licensing.html) | celle du système | LGPL | Vidéo sous Linux | Utilisé s'il est installé, non distribué avec CROW |
| [Tesseract](https://github.com/tesseract-ocr/tesseract) | celle du système | Apache 2.0 | Texte sous Linux | Idem |

**H.264 sous Linux** : CROW n'en distribue pas l'encodeur. Il prend celui du système et dit ce qui manque s'il n'y en a pas (§ 18.8).

**Statistiques d'Avalonia** : le paquet `Avalonia.BuildServices` envoie des données anonymes à son éditeur à chaque compilation, jamais depuis l'application. Il est exclu du projet (`ExcludeAssets="all"`), sans effet constaté sur le résultat. Sans licence Avalonia, ce refus est permis par son éditeur. Les modules payants d'Avalonia ne sont pas utilisés.

### 18.4 Tests

| Niveau | Moyen | Prouve |
|---|---|---|
| Rendu et fichiers | Scènes de P-07 | Un `.crow` se lit et se dessine sans WPF |
| Interface | Avalonia.Headless, événements simulés dans le programme | Le dessin et les gestes |
| Système virtuel | Xvfb ou bureau Wayland sans écran | Les appels du système répondent |
| Vraie machine | L'utilisateur | Seul niveau qui autorise à écrire « compatible » |

**Tolérance de rendu** : 0,1 % des pixels au plus peuvent s'écarter de plus de 48 sur 255, voisins immédiats compris. Elle laisse passer un bord lissé autrement, pas un trait déplacé de deux pixels. Les masques n'ont aucune tolérance : identiques au pixel près.

### 18.5 Code commun

`Crow.Core` ne contient presque aucune logique. Il compile des fichiers de `src/Crow` et leur donne, dans `Wpf/`, des types qui portent les mêmes noms que ceux de WPF : `Point`, `Rect`, `Geometry`, `DrawingContext`, `BitmapSource`, `FormattedText`. Ces types dessinent avec SkiaSharp. Seul ce que CROW emploie y est écrit.

| Part | Où | Compilée par |
|---|---|---|
| Document, rendu, `.crow`, recherche, guides | `src/Crow` | `Crow` et `Crow.Core` |
| Décisions de l'éditeur et de l'historique, sans bouton | `EditorWindow.Logic.cs`, `EditorCanvas.View.cs`, `ToolFolding.cs`, `HistoryItems.cs` | `Crow` et `Crow.Desktop`, en classes partielles |
| Boutons, souris, clavier, presse-papiers | `EditorWindow.xaml.cs` pour WPF, `src/Crow.Desktop` pour Avalonia | Chacun la sienne |

- **Propre à Windows** dans un fichier commun : entre `#if WINDOWS` et `#endif`.
- **À respecter** : un fichier commun n'appelle que les types présents dans `Wpf/`. Sinon `Crow.Core` ne compile plus, et la suite le dit tout de suite.
- **Surface de l'éditeur** : le document est enregistré dans le fil de l'interface, puis rejoué tel quel par celui du rendu. À 100 %, un pixel de l'image vaut un pixel de l'écran, aussi à 150 et 200 %.
- **Presse-papiers** : l'image copiée n'est pas libérée. Linux ne la demande qu'au moment du collage, et elle disparaît quand CROW se ferme, sauf si le bureau la conserve.
- **Corbeille** : celle du dossier personnel, selon freedesktop.org, testée sur un dossier d'essai.
- **Polices** : une police absente garde son nom dans le document. Selawik, embarquée, remplace Segoe UI ; le système remplace les autres. Cinq des onze scènes de référence contiennent du texte : leur version Selawik est dans `tests/Crow.Tests/References/Selawik`.
- **Sous Windows**, `Crow.Desktop` ne sert qu'à la mise au point. Il a son propre dossier, « CROW Desktop », et ne touche ni aux captures ni aux réglages de CROW.

### 18.6 Capture sous Linux

```mermaid
flowchart TD
    Ask["App.Capture<br/>cache les fenêtres de CROW"] --> Kind{"Session Wayland ?"}
    Kind -->|non| X["X11.cs<br/>image, écrans, fenêtres, pointeur"]
    Kind -->|oui| P["Portal.cs<br/>le bureau fournit l'image"]
    X --> Desk["Desk<br/>le bureau figé"]
    P --> Desk
    Desk --> Sel["Selector<br/>une fenêtre par écran"]
    Sel --> Ed["Éditeur"]
```

- **Un seul objet** : `Desk` réunit l'image figée, les écrans, les fenêtres et le pointeur. Le sélecteur ne connaît que lui ; les essais lui en donnent un fabriqué.
- **Code commun** : `SelectionCursor`, `ZoneShape`, `CaptureRequest` et le tracé du cadre (`Mark.Frame`) viennent de `src/Crow`. Les gestes et les touches sont donc ceux de Windows.
- **X11** : bibliothèques du système appelées directement (`libX11`, `libXfixes`, `libXrandr`), sans dépendance nouvelle. CROW lit, sans rien installer ni écouter.
- **Wayland** : le portail `Screenshot` écrit un fichier ; CROW le lit, puis l'efface. GNOME demande une autorisation la première fois. Un refus affiche un message et rend la fenêtre.
- **Écran agrandi sous Wayland** : l'image peut avoir plus de pixels que la place donnée aux fenêtres. `Desk.Scale` tient ce rapport ; la capture garde tous les pixels.
- **XWayland nécessaire** : sans lui, Avalonia ne démarre pas.

| Limite | Cause | Effet |
|---|---|---|
| Fenêtres inconnues sous Wayland | Le bureau ne les donne pas | Un clic prend l'écran ; le sélecteur le dit avec `F` |
| Pointeur absent sous Wayland | Le portail ne le donne pas à part | Le sélecteur le dit avec `P` |
| Un seul écran montré sous Sway | Ce bureau place lui-même les fenêtres | Zone dans l'écran actif ; « Tous les écrans » reste possible |
| Fenêtre recouverte | Non cherchée | Ce qui est visible |
| Attente fixe de 0,25 s avant l'image | Aucun signal ne dit que l'écran est redessiné | À régler sur une vraie machine |

### 18.7 Raccourcis, notification, épingles et dessin sous Linux

```mermaid
flowchart TD
    K["X11Keys<br/>touches prêtées par le bureau"] --> H["HotkeyService"]
    T["Tray<br/>menu de l'icône"] --> A["App"]
    C["Second lancement<br/>ou ligne de commande"] -->|OpenRequests| A
    H --> A
    A --> Cap["Capture"]
    A --> D["DrawWindow"]
    Cap -->|épingler| P["PinWindow"]
```

- **Raccourcis X11** : `XGrabKey`, sur une connexion à part. CROW ne reçoit que les touches qu'il a prises, jamais le reste du clavier. Le serveur les rend si CROW s'arrête brutalement.
- **Wayland** : aucune touche ne peut être prise ainsi. Les réglages donnent les commandes à lier dans ceux du bureau.
- **Une seule instance** : un fichier verrouillé dans le dossier de CROW ; un second lancement transmet sa demande par `OpenRequests`, à une adresse que seul l'utilisateur peut ouvrir.
- **Bus du bureau** : présence de la zone de notification et messages, avec la bibliothèque qu'Avalonia apporte déjà. Sans zone de notification, CROW s'arrête avec sa dernière fenêtre.
- **Démarrage** : `crow.desktop` dans le dossier `autostart` de l'utilisateur. Le choix fait dans le bureau est respecté.
- **Clic traversant** : zone sensible de la fenêtre vidée par `XFixes`. Au dessin rendu, le clavier retourne à l'application qui l'avait.
- **Transparence** : sans elle, le dessin se fait sur l'image figée et l'opacité des épingles est grisée.

| Limite | Cause | Effet |
|---|---|---|
| Raccourci muet pendant qu'un menu est ouvert (X11) | Le menu tient le clavier | Délai avant la capture, ou ligne de commande |
| Épingle au centre sous Sway | Ce bureau place lui-même les fenêtres | À déplacer à la souris |
| Image copiée perdue à l'arrêt de CROW | Sous X11, elle reste dans le programme qui la copie | CROW reste allumé après une copie par la ligne de commande |
| Disposition du clavier changée en cours de route | Non suivie | Relancer CROW |

### 18.8 Vidéo sous Linux

```mermaid
flowchart LR
    X["X11.Film<br/>mémoire partagée"] --> S["IScene"]
    P["Portal.Film<br/>portail et PipeWire"] --> S
    S --> R["Recorder<br/>horloge, pause, marques, webcam"]
    A["SoundSource<br/>PulseAudio ou PipeWire"] --> R
    R --> F["VideoFile<br/>H.264 et AAC, MP4 fragmenté"]
    F --> L["LostVideos<br/>MP4 ordinaire, ou reprise"]
```

- **Commun avec Windows** : l'horloge, la pause, le mixage, la place sur le disque, la reprise après un arrêt brutal, les marques, la place de la webcam, la découpe et les textes. Seuls changent la prise de vue, l'encodage et les fenêtres.
- **GStreamer**, appelé directement, sans bibliothèque de liaison. Les chemins ne passent jamais par le texte de la chaîne. Encodeurs essayés dans l'ordre : carte graphique, puis x264 ou OpenH264 ; celui de la carte doit d'abord encoder trois images, pendant le compte à rebours.
- **Export réglable** (REC-12) : mêmes choix que sous Windows, plus l'AV1 logiciel et l'AAC à 256 kbit/s. Les choix grisés dépendent des modules GStreamer installés. Qualité constante : `crf`, quantificateur fixe ou `cqp` selon l'encodeur.

| Format | Carte graphique | Logiciel |
|---|---|---|
| H.264 | `nvh264enc`, VA-API | `x264enc`, `openh264enc` |
| HEVC | `nvh265enc`, `vah265enc` | `x265enc` |
| AV1 | `nvav1enc`, `vaav1enc` | `svtav1enc`, `av1enc` |

Testé en virtuel avec x264, x265 et SVT-AV1. Les encodeurs de carte graphique n'ont pas pu l'être.

- **X11** : l'image est lue par mémoire partagée. Une fenêtre est lue dans son image à part (`XComposite`) : recouverte ou déplacée, elle reste filmée seule. Les clics et les touches sont relevés à chaque image, sans écouter la frappe.
- **Wayland** : portail ScreenCast. L'accord pour les écrans est gardé, et demandé de nouveau s'il manque un des écrans de la zone. S'il en manque encore un, CROW le dit : cet écran sera noir. GNOME donne une fenêtre dans un coin d'une image de la taille de l'écran : CROW la retrouve par sa transparence.
- **Barre et cadre** : Linux ne sait pas les retirer de l'image. Ils se tiennent hors de la zone.
- **Veille** : empêchée du compte à rebours à la fin de la vidéo, pauses comprises, par `org.freedesktop.ScreenSaver`. Un bureau qui ne le propose pas peut éteindre l'écran ; le journal le note.
- **Son** : la sortie par défaut est suivie si elle change. L'encodeur AAC ajoute un silence au début ; il est mesuré et retranché.

| Mesure en virtuel | Résultat |
|---|---|
| Son et image, dans le moteur | 0,04 ms d'écart |
| Son et image, vidéo jouée à l'écran puis filmée | 25 ms, constants sur 10 s et après un changement de sortie |
| Perdu après un arrêt brutal | 1 s au plus |
| 1080p à 60 images par seconde, sans carte graphique | aucune image perdue ; 0,8 cœur, 670 Mo de mémoire |
| 4K, sans carte graphique | 39 images par seconde ; durée juste, et CROW signale les images perdues |

| Limite | Cause | Effet |
|---|---|---|
| Plein écran sur un seul écran : ni barre ni cadre | Ils seraient filmés | Raccourci, icône ou `crow --record` pour arrêter |
| Pas de cadre sous Wayland | Aucune place garantie pour une fenêtre | La barre reste ; l'indicateur du bureau aussi |
| Les 21 premières millisecondes de son manquent | Silence de l'encodeur, retranché | Inaudible |
| Barre de dessin visible dans la vidéo | Comme la barre de la vidéo | La poser hors de la zone |
| Écran X11 à distance refusé | Pas de mémoire partagée | CROW le dit |

### 18.9 Texte, défilement, guides et préréglages sous Linux

- **Code commun** : l'assemblage d'une page (`Stitcher`, `ScrollCapture`), les étapes d'un guide (`StepRecorder`), le repérage des données sensibles, la fenêtre des guides et celle des modèles (`*.Logic.cs`) viennent de `src/Crow`. Seules changent les sources d'images et de clics.
- **Texte** : Tesseract, lancé comme un programme. L'image lui est donnée par l'entrée standard, jamais par un fichier ; un seul fil, langues de l'utilisateur puis français et anglais. Absent, CROW dit quoi installer.
- **Défilement sous X11** : la molette est envoyée par XTest au centre de la zone ; CROW s'arrête dès que la souris est déplacée de plus de 60 pixels, et l'utilisateur continue à la main. `Entrée` est réservée le temps du défilement, comme les raccourcis (`XGrabKey`), une fois relâchée ; `Échap` est lue au vol : la page la reçoit aussi. Si la barre ne trouve pas de place hors de la zone, elle se pose dessus et est effacée de chaque image en recomposant les fenêtres du dessous (`XComposite`).
- **Défilement sous Wayland** : images du portail ScreenCast ; la molette d'une autre application est interdite, l'utilisateur fait défiler, sans question ; le bouton de la barre termine. La place de la barre est vérifiée avant la question du bureau.
- **Assemblage** : un raccord presque parfait l'emporte sur un raccord à moitié juste qui recouvrirait plus de lignes, et le pas de la molette se règle sur la hauteur qui défile vraiment. Trouvé en prenant tout l'écran sur une fenêtre aux lignes semblables ; corrigé dans le code commun, donc aussi sous Windows.
- **Guides et élément d'interface** : les clics viennent de la même lecture que pour la vidéo ; la fenêtre cliquée est trouvée par X11, le nom de l'élément par l'accessibilité du bureau (AT-SPI, par D-Bus, sans dépendance nouvelle). CROW ne l'active pas si le bureau l'a éteinte. Les champs de mot de passe ne sont jamais nommés.

| Limite | Cause | Effet |
|---|---|---|
| Pas de guide ni d'élément d'interface sous Wayland | Le bureau ne dit ni où l'on clique ni ce qu'il y a sous la souris | Menu grisé ; le sélecteur le dit avec `I` |
| Élément d'interface absent | L'application ne fournit pas l'accessibilité | La fenêtre entière ; une étape « Cliquez à l'endroit indiqué » |
| Tout l'écran sur une fenêtre qui défile | Seule la fenêtre bouge | Le décor autour se répète : prendre la fenêtre |
| Image de l'étape prise juste après le clic | Le clic est lu après que l'application l'a reçu | Un menu ouvert par ce clic est déjà dans l'image |

### 18.10 Paquets

- **`.deb`** : construit par `installer/linux/build.sh` sous Linux, sans outil de plus que `dpkg-deb`. CROW et .NET (autonome, 106 Mo, 34 Mo compressés) dans `/usr/lib/crow`, lien `/usr/bin/crow`, entrée de menu, icônes `hicolor`, type `application/x-crow`. Les caches du menu et des types de fichier sont mis à jour par les déclencheurs de Debian : aucun script d'installation.
- **AppImage** : `installer/linux/appimage.sh` reprend les fichiers préparés pour le `.deb`, avec un `AppRun` qui lance CROW. `appimagetool` et son runtime viennent du projet AppImage ; leur chemin est donné, rien n'est téléchargé pendant la construction. CROW lit `APPIMAGE` pour se relancer à l'ouverture de session depuis le fichier, et non depuis son montage temporaire. 43 Mo.
- **Dépendances** : imposées, les bibliothèques chargées au démarrage (X11, ICU, fontconfig, GLib) ; recommandées, GStreamer, Tesseract et le portail du bureau, dont l'absence est dite par CROW.
- **Même numéro que la version Windows**, lu dans `Directory.Build.props`, et refusé s'il manque au journal des versions.
- **Essai** : dans un Ubuntu 24.04 minimal créé par `debootstrap`, à part du système. Il a trouvé un défaut qu'aucun essai n'avait vu, faute de compte neuf : un dossier de données relatif quand `~/.local/share` n'existe pas encore.
- **Sur un vrai PC** : [RECETTE-LINUX](RECETTE-LINUX.md) et `installer/linux/diagnostic.sh`, en lecture seule.
- **Mise à jour** (TRG-09) : `Shell/Updates` sert aussi sous Linux, avec les mêmes contrôles. L'AppImage `CROW-numéro-x86_64.AppImage` de la version publiée est écrite à côté de celle qui tourne, contrôlée, rendue exécutable, puis renommée à sa place : le fichier en cours reste lisible jusqu'à l'arrêt. `/bin/sh` attend la fin de CROW pour rouvrir la nouvelle, sinon elle confierait son ouverture à l'ancienne. Un dossier où l'on ne peut pas écrire est dit, et rien n'est changé. Le `.deb` n'est jamais remplacé par CROW : la nouvelle version est annoncée, avec le lien vers GitHub.
- **Limite `inotify`** : chaque surveillance de dossier en compte une, 128 par utilisateur sous Ubuntu. Si elles sont toutes prises, CROW démarre quand même, mais l'historique et les captures récentes du menu de l'icône ne se mettent plus à jour d'eux-mêmes ; l'historique se relit quand sa fenêtre est rouverte.
- **lintian** : restent les remarques propres à une application qui embarque .NET (bibliothèques intégrées, fichiers non épurés) et l'absence de page de manuel.
