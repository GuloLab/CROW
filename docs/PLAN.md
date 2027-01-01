# CROW — Plan d'exécution

Documents liés : [PRD](PRD.md), [ARCHITECTURE](ARCHITECTURE.md) (« ARCH »), [ROADMAP](ROADMAP.md).

**Les tâches cochées décrivent la version C#**, remplacée par celle en Rust à la 0.6 ([PLAN-RUST](PLAN-RUST.md)). Les fichiers qu'elles citent sont à l'étiquette Git `csharp-final`. Ce qui reste à vérifier vaut pour la version Rust.

## Mode d'emploi pour l'agent

1. Prendre la première tâche non cochée dont les dépendances sont terminées.
2. Lire les exigences liées dans le PRD et la section citée d'ARCH. Ne pas élargir la tâche.
3. Implémenter, exécuter la vérification, cocher, noter tout écart en une ligne sous la tâche.
4. Une mesure qui contredit un document impose de corriger ce document dans la même tâche.

**Définition de terminé commune** (complétée par chaque tâche)
- Les commandes de « Compiler et vérifier », dans `CLAUDE.md`, réussissent.
- L'application se lance et les fonctions des tâches précédentes marchent encore.
- Aucun texte d'interface en dur, aucune donnée sensible au journal.
- Aucune dépendance absente du tableau d'ARCH § 2.

Les commits, la publication et toute modification de réglages Windows hors de l'application demandent l'accord de l'utilisateur. **∥** signale les tâches réalisables en parallèle.

## Vue d'ensemble

```mermaid
flowchart LR
    T001 --> T002 & T003 & T005 & T006
    T003 --> T004
    T006 --> T007
    T002 & T004 & T005 & T007 --> T008
    T008 --> T101 & T109
    T101 --> T102 --> T103
    T102 & T105 --> T121
    T101 --> T104 --> T105 --> T106 & T107
    T102 --> T105
    T107 --> T108
    T109 --> T110 --> T111
    T105 --> T111
    T111 --> T112 & T113 & T114 & T115
    T111 & T114 --> T116
    T114 & T115 --> T117
    T103 & T106 & T108 & T112 & T113 & T116 & T117 & T121 --> T118 --> T119 --> T122 & T123 & T125
    T123 --> T124
    T122 & T124 --> T126 --> T127 --> T128 --> T129
    T125 & T129 --> T120
```

Groupes parallélisables : **T-002, T-003, T-005, T-006** ; **T-101 et T-109** ; **T-102 et T-104** ; **T-112 à T-115**, à condition d'isoler les écritures dans `Write/`.

---

# M0 — Prototypes

Les prototypes sont des programmes jetables dans `spikes/`. Leur code n'est pas repris tel quel. Chaque résultat va dans `docs/SPIKES.md` : configuration, mesure, décision.

### [x] T-001 — Créer la solution
- **Objectif** : base compilable avec une application vide et un projet de tests.
- **Exigences** : NFR-10.
- **Fichiers** : `Crow.slnx`, `.gitignore`, `global.json`, `src/Crow/` (`Crow.csproj`, `app.manifest`, `App.xaml`, `NativeMethods.txt`, `Resources/Strings.resx`), `tests/Crow.Tests/`.
- **Dépendances** : aucune.
- **Étapes** :
  1. Initialiser le dépôt Git avec l'accord de l'utilisateur.
  2. Fixer le SDK 10.0 dans `global.json` (le SDK 11 est aussi installé).
  3. Cibler `net10.0-windows10.0.26100.0`, WPF, `Nullable` activé ; manifeste `PerMonitorV2` et `asInvoker`.
  4. Ajouter CsWin32 et Vortice (Direct3D 11, DXGI), puis un test trivial.
- **Vérification** : `dotnet run --project src/Crow` ouvre une fenêtre vide ; `dotnet --version` affiche 10.0.x dans le dépôt.
- **Terminé** : définition commune.
- **Écart** : tests exécutés par Microsoft.Testing.Platform (déclaré dans `global.json`), car `dotnet test` sous .NET 10 refuse VSTest avec xUnit v3 ; la commande devient `dotnet test --solution Crow.slnx`.

### [x] T-002 — P-01 : touche `Impr. écran` ∥
- **Objectif** : savoir comment obtenir la touche de façon fiable.
- **Exigences** : TRG-01, TRG-02.
- **Fichiers** : `spikes/PrintScreen/`, `docs/SPIKES.md`.
- **Dépendances** : T-001. **Accord requis** : écrit un réglage clavier de l'utilisateur.
- **Étapes** :
  1. Relever l'état d'origine de `PrintScreenKeyForSnippingEnabled` (absent sur ce poste).
  2. Tester `RegisterHotKey(MOD_NOREPEAT, VK_SNAPSHOT)` avec la valeur absente, à 1, puis à 0, sans redémarrer.
  3. Refaire après redémarrage de l'Explorateur, puis après réouverture de session si nécessaire.
  4. Tester avec une fenêtre administrateur et un jeu en plein écran au premier plan.
  5. En cas d'échec seulement, tester `WH_KEYBOARD_LL`. Rétablir l'état d'origine.
- **Vérification** : 20 appuis, 20 réceptions, aucune ouverture de l'Outil Capture ; `reg query "HKCU\Control Panel\Keyboard" /v PrintScreenKeyForSnippingEnabled` redonne l'état initial.
- **Terminé** : stratégie retenue notée, ARCH § 5 ajustée.
- **Écart** : `RegisterHotKey` échoue, hook retenu. Essai complété le 17 décembre 2026 : devant un programme administrateur, seul un relais administrateur reçoit la touche, d'où T-121. Jeu en plein écran reporté en T-102.

### [x] T-003 — P-02 : figer les écrans ∥
- **Objectif** : choisir entre WGC et `BitBlt`, mesurer le délai réel.
- **Exigences** : CAP-06, CAP-08, CAP-09, NFR-01.
- **Fichiers** : `spikes/Freeze/`, `docs/SPIKES.md`.
- **Dépendances** : T-001.
- **Étapes** :
  1. Capturer tous les écrans par WGC, puis par `BitBlt`, à froid et à chaud.
  2. Afficher chaque image dans une fenêtre WPF par écran ; mesurer jusqu'au premier rendu, 50 fois.
  3. Répéter avec menu contextuel, infobulle et fenêtre administrateur.
  4. Afficher une mire de 200 × 100 pixels physiques sur chaque écran, l'un étant passé à 150 %.
- **Vérification** : tableau p50 et p95 par méthode ; comparaison pixel à pixel de la mire sans différence.
- **Terminé** : règle de décision d'ARCH § 4.1 tranchée ; NFR-01 confirmée ou révisée avec la mesure.
- **Écart** : menu et infobulle testés dans le processus du prototype seulement ; menus d'autres applications reportés en T-105.

### [x] T-004 — P-03 : conversion HDR
- **Objectif** : valider la formule de conversion.
- **Exigences** : CAP-10.
- **Fichiers** : `spikes/Hdr/`, `docs/SPIKES.md`.
- **Dépendances** : T-003.
- **Étapes** :
  1. Détecter les écrans HDR et lire leur blanc SDR.
  2. Capturer une mire SDR en HDR actif, au format FP16, pour trois réglages de luminosité SDR.
  3. Convertir selon ARCH § 4.3 ; comparer au résultat de `BitBlt`.
- **Vérification** : écart maximal par canal ≤ 3 sur 255 pour chaque réglage.
- **Terminé** : résultat noté. Sans écran HDR, test synthétique réalisé et risque marqué « ouvert ».

### [x] T-005 — P-04 : bordure, exclusion, protection ∥
- **Objectif** : établir ce que Windows autorise à une application non empaquetée.
- **Exigences** : OVL-08, CAP-09.
- **Fichiers** : `spikes/Affinity/`, `docs/SPIKES.md`.
- **Dépendances** : T-001.
- **Étapes** :
  1. Filmer un écran par WGC avec `IsBorderRequired = false`, avec et sans `RequestAccessAsync`.
  2. Appliquer `WDA_EXCLUDEFROMCAPTURE` à une fenêtre ordinaire et à une fenêtre transparente ; vérifier WGC et `BitBlt`.
  3. Lire `GetWindowDisplayAffinity` sur des fenêtres d'un autre processus, *layered* ou non.
  4. Capturer une vidéo DRM dans un navigateur.
- **Vérification** : la couleur témoin des fenêtres exclues est absente de toutes les images ; tableau des résultats rempli.
- **Terminé** : ARCH § 4.4 et § 6 mises à jour.
- **Écart** : vidéo protégée constatée dans Edge ; trop peu de mesures pour conclure dans Brave.

### [x] T-006 — P-05 : encodage et arrêt brutal ∥
- **Objectif** : choisir le format d'écriture résistant et vérifier les débits.
- **Exigences** : REC-05, REC-06, NFR-03.
- **Fichiers** : `spikes/Encode/`, `docs/SPIKES.md`.
- **Dépendances** : T-001.
- **Étapes** :
  1. Encoder 10 minutes d'une animation 2560 × 1440 à 60 images/s par Sink Writer matériel, puis logiciel. Incruster le numéro d'image.
  2. Vérifier que Vortice expose les appels Media Foundation nécessaires, sinon utiliser CsWin32.
  3. Écrire en MP4 fragmenté, tuer le processus à 5 minutes, lire le fichier. Refaire avec des segments de 10 s.
  4. Remplir un volume virtuel de petite taille pendant l'enregistrement.
- **Vérification** : ≤ 1 % d'images absentes d'après les numéros ; perte ≤ 10 s après arrêt ; fichier lisible dans le Lecteur multimédia Windows.
- **Terminé** : format retenu inscrit dans ARCH § 7.
- **Écart** : segments de 10 s non essayés, le MP4 fragmenté suffit. Recopie finale vers un MP4 classique à valider au début de M2.

### [x] T-007 — P-06 : synchronisation du son
- **Objectif** : valider l'horloge et le comblement des silences.
- **Exigences** : REC-04, NFR-04.
- **Fichiers** : `spikes/AudioSync/`, `docs/SPIKES.md`.
- **Dépendances** : T-006.
- **Étapes** :
  1. Enregistrer un métronome (flash et bip) 60 minutes : son système, puis micro.
  2. Insérer 5 minutes sans aucun son et une pause de 10 s.
  3. Débrancher puis rebrancher le périphérique.
- **Vérification** : écart flash/bip au début et à la fin ; différence ≤ 40 ms.
- **Terminé** : correction décrite dans ARCH § 7, choix de NAudio confirmé ou écarté.
- **Écart** : son du micro non relu dans la vidéo ; seule son horloge est mesurée, pour ne rien enregistrer. À vérifier en E-202.

### [x] T-008 — Conclure M0
- **Objectif** : aligner les quatre documents sur les mesures.
- **Exigences** : celles préparées par M0.
- **Fichiers** : `docs/*.md`.
- **Dépendances** : T-002, T-004, T-005, T-007.
- **Étapes** : relire `SPIKES.md` ; corriger décisions, seuils et replis ; lister les risques ouverts.
- **Vérification** : chaque P-0x a une mesure et une décision ; aucune mention « P-0x » d'ARCH ne reste sans réponse.
- **Terminé** : validation de l'utilisateur pour lancer M1.
- **État** : documents alignés, risques ouverts listés dans `SPIKES.md` (« Bilan de M0 ») . M0 validé par l'utilisateur le 17 décembre 2026.

---

# M1 — MVP

### [x] T-101 — Socle de l'application ∥
- **Objectif** : application résidente, réglages et journal.
- **Exigences** : TRG-03, TRG-06, NFR-07, NFR-08.
- **Fichiers** : `App.xaml.cs`, `Shell/TrayIcon.cs`, `Shell/Settings.cs`, `Shell/Log.cs`, `Shell/SettingsWindow.xaml`.
- **Dépendances** : T-008.
- **Étapes** :
  1. Mutex de session ; un second lancement demande à l'instance existante d'ouvrir les réglages, puis se ferme.
  2. Icône par `Shell_NotifyIcon`, menu complet, recréation si l'Explorateur redémarre.
  3. Réglages JSON, écriture atomique, reprise sur fichier illisible.
  4. Journal rotatif et interception des exceptions imprévues.
- **Vérification** : lancer deux fois, un seul `Crow.exe` ; corrompre `settings.json`, l'application démarre et crée un `.bak` ; redémarrer l'Explorateur, l'icône revient.
- **Terminé** : définition commune.
- **Écart** : un événement nommé remplace le mutex et sert aussi à ouvrir les réglages. Retour de l'icône vérifié en la retirant puis en envoyant `TaskbarCreated`, sans relancer l'Explorateur. « Capturer » et « Captures récentes » restent inactifs jusqu'à T-105 et T-117.

### [x] T-102 — Raccourcis globaux ∥
- **Objectif** : associer des raccourcis configurables à des actions.
- **Exigences** : TRG-01, TRG-04.
- **Fichiers** : `Trigger/HotkeyService.cs`, `Trigger/PrintScreenHook.cs`, `Trigger/Hotkey.cs`, page « Raccourcis » des réglages, `HotkeyTests.cs`.
- **Dépendances** : T-101.
- **Étapes** :
  1. Hook sur fil dédié pour `Impr. écran` et ses combinaisons, selon les règles d'ARCH § 5.
  2. `RegisterHotKey`, `UnregisterHotKey` et `MOD_NOREPEAT` pour les autres touches.
  3. Champ de saisie d'un raccourci ; nouvel enregistrement **avant** retrait de l'ancien.
  4. Refus des doublons internes et des raccourcis déjà pris, avec message.
- **Vérification** : tests de la décision du hook, de la sérialisation et des doublons ; 20 appuis physiques sur 20 reçus, interface bloquée 2 s comprise ; `Alt+Impr. écran` et `Win+Impr. écran` gardent leur effet Windows ; essai dans un jeu en plein écran ; un raccourci occupé laisse l'ancien actif.
- **Terminé** : réserves de P-01 levées ou confirmées dans `SPIKES.md`.
- **Écart** : thèmes de la charte ajoutés à la demande de l'utilisateur (`Shell/Theme.cs`, `PaletteTests.cs`). Tant que T-105 n'est pas fait, une action n'affiche qu'une notification. `Win+Impr. écran` vérifié par test automatique seulement.

### [x] T-103 — Premier lancement
- **Objectif** : donner `Impr. écran` à CROW avec l'accord de l'utilisateur.
- **Exigences** : TRG-01, TRG-02, TRG-05.
- **Fichiers** : `Shell/FirstRunWindow.xaml`, `Shell/Startup.cs`, `App.xaml.cs`.
- **Dépendances** : T-102.
- **Étapes** :
  1. Assistant à deux choix, puis essai guidé (ARCH § 5).
  2. Dans les réglages, état du relais administrateur : actif ou absent.
  3. Option de lancement au démarrage, désactivée par défaut.
- **Vérification** : parcours manuel d'acceptation, puis de refus ; CROW fermé, la touche ouvre l'Outil Capture ; `PrintScreenKeyForSnippingEnabled` inchangé.
- **Terminé** : CROW répond à `Impr. écran` sur le poste de développement.
- **Résultat** : essai de l'utilisateur avec la vraie touche, de l'accord jusqu'à « C'est prêt ». Appuis simulés : avant l'accord et après un refus, la touche ouvre l'Outil Capture et jamais CROW ; après l'accord, un appui ouvre un sélecteur ; après un refus, `Ctrl+Maj+F11` l'ouvre ; sans appui pendant 30 s, le remplacement est proposé ; fermé sans choix, l'assistant revient au lancement suivant. `PrintScreenKeyForSnippingEnabled` inchangé.
- **Écart** : plus aucun raccourci par défaut dans `Settings`, pour ne rien prendre avant l'accord. Le lancement au démarrage (clé `Run` de l'utilisateur) est testé sur une clé d'essai, pas par une vraie ouverture de session ; un refus fait dans le Gestionnaire des tâches est respecté et affiché. L'état du relais se lit par son mutex. Page « Général » rendue défilante.

### [x] T-104 — Moteur de capture ∥
- **Objectif** : fournir des images figées exactes de tous les écrans.
- **Exigences** : CAP-06, CAP-08, CAP-10.
- **Fichiers** : `Capture/PixelRect.cs`, `Capture/Displays.cs`, `Capture/ScreenCapturer.cs`, `Capture/FrozenDesktop.cs`, `Capture/HdrToSdr.cs`, tests associés.
- **Dépendances** : T-101.
- **Étapes** :
  1. `PixelRect` et énumération des écrans (position, échelle, HDR, blanc SDR).
  2. Capture WGC, en FP16 sur les écrans HDR et en 8 bits sur les autres ; conversion selon ARCH § 4.3 ; repli `BitBlt`.
  3. Recadrage à cheval sur plusieurs écrans, vides transparents.
  4. Libération complète par `Dispose` ; gestion d'un écran débranché.
- **Vérification** : tests de géométrie avec écran à x = −2560 ; tests HDR synthétiques ; 100 captures successives sans croissance durable de la mémoire.
- **Terminé** : mire exacte sur les trois écrans, celui de gauche étant à 150 %.
- **Résultat** : mire de 200 × 100 exacte au pixel, WGC et `BitBlt`, sur les trois écrans et deux zones à cheval, avec l'écran de gauche puis celui de droite à 150 % (10 et 5 essais), et 150 essais à 100 %. Écran débranché absent du résultat. 100 captures : mémoire stable ; les handles se stabilisent après environ 300 captures (préparation interne de Windows). Trois écrans figés en 39 ms (p50) et 86 ms (p95) ; première capture 370 ms sans préparation, que T-105 ajoute.
- **Écart** : HDR et blanc SDR lus par `DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2`, sans DXGI ; images figées en mémoire native, une image WPF n'étant créée que pour l'affichage et la découpe (ARCH § 10). Essais sur écrans réels : `LiveCaptureTests`, à lancer avec `-explicit only`.

### [x] T-105 — Overlay de sélection et zone libre
- **Objectif** : `Impr. écran`, glisser, image copiée.
- **Exigences** : OVL-01, CAP-01, CAP-08, NFR-01.
- **Fichiers** : `Overlay/SelectionSession.cs`, `Overlay/SelectionWindow.cs`.
- **Dépendances** : T-104 ; T-102 pour le déclenchement.
- **Étapes** :
  1. Une fenêtre opaque par écran, créée à l'avance, cachée et vidée entre deux captures ; périphérique et sessions WGC préparés au lancement, sans capture (P-02).
  2. Voile sombre, sélection claire, glisser entre écrans, `Échap` pour fermer.
  3. Seconde pression de `Impr. écran` ignorée tant que le sélecteur est ouvert.
  4. Transitoirement, copier le résultat dans le presse-papiers.
- **Vérification** : 50 ouvertures mesurées avec l'écran HDR en FP16, p95 ≤ seuil de NFR-01 ; menus contextuels de l'Explorateur et d'un navigateur présents dans l'image ; mémoire au repos ≤ 150 Mo après dix captures ; sélection à cheval sur deux écrans exacte.
- **Terminé** : capture collée dans Paint, aux dimensions affichées.
- **Résultat** : 50 ouvertures en Release, écran HDR en FP16 : p50 129 ms, p95 141 ms, max 152 ms ; premier appui après lancement 164 ms. 60 glissers simulés, dont certains à cheval sur l'écran de gauche à 150 % : image copiée identique au pixel près à la zone affichée. `Échap` : 50 fermetures sur 50. Essai de l'utilisateur avec la vraie touche : menus de l'Explorateur et de Brave présents dans l'image, collage dans Paint aux bonnes dimensions. **Mémoire au repos : 153 à 163 Mo** une minute après dix captures, pour 150 visés ; reporté en T-118.
- **Écart** : `SelectionWindow` écrite en code, sans XAML. À la fermeture, le clavier revient à la fenêtre active d'avant, le périphérique graphique est rendu et le ramasse-miettes forcé (270 → environ 160 Mo, +10 ms à l'ouverture suivante). Position lue dans l'événement souris, pas par `GetCursorPos` (zone trop petite sinon). Un clic sans glisser est ignoré jusqu'à T-107. `SetProcessWorkingSetSize` essayé puis écarté : chiffre trompeur et +30 ms.

### [x] T-121 — Relais administrateur
- **Objectif** : `Impr. écran` fonctionne aussi devant les programmes administrateur.
- **Exigences** : TRG-01, TRG-02.
- **Fichiers** : `src/Crow.Relay/` (`Crow.Relay.csproj`, `Program.cs`), `Trigger/RelayTarget.cs`, `installer/relay.ps1`, `Crow.slnx`.
- **Dépendances** : T-102, T-105. **Accord requis** : crée une tâche planifiée et un dossier dans `Program Files`.
- **Étapes** :
  1. Relais selon ARCH § 5, en réutilisant la décision du hook de T-102 ; une seule instance.
  2. Fenêtre de messages de CROW et combinaisons publiées.
  3. Sélecteur au premier plan avec le clavier, même par-dessus une fenêtre administrateur.
  4. Script d'installation et de retrait, repris ensuite par l'installeur.
- **Vérification** : 20 appuis physiques sur 20 devant un terminal administrateur et le Gestionnaire des tâches ; `Échap` ferme le sélecteur ; CROW fermé, la touche revient à Windows ; un seul sélecteur par appui ; relais ≤ 10 Mo ; `/security-review` sans constat bloquant ; retrait complet.
- **Terminé** : définition commune.
- **Résultat** : essai de l'utilisateur, 20 appuis physiques sur 20 devant un terminal administrateur et le Gestionnaire des tâches, `Échap` compris ; le journal ne montre aucun appui ayant ouvert deux sélecteurs. Appuis simulés devant une application ordinaire : 10 sur 10 transmis par le relais, clavier rendu au sélecteur puis à l'application d'avant, p50 131 ms. Relais : 1,6 Mo sur disque, 3,5 à 3,8 Mo de mémoire privée. CROW fermé, relais actif : l'Outil Capture s'ouvre. Retrait puis réinstallation : tâche, processus et dossier retirés. Revue de sécurité indépendante : aucun constat bloquant (ARCH § 11) ; tâche planifiée non modifiable sans droits (accès refusé).
- **Écart** : pas de `RelayTarget.cs` ; la publication des combinaisons (`SetProp`) et la réception du message tiennent dans `HotkeyService`. Le relais compile le même `PrintScreenHook.cs` (constante `RELAY`). La compilation en code natif exige `vswhere.exe` dans le `PATH`. Constat pendant l'essai : sans le réglage `PrintScreenKeyForSnippingEnabled`, Windows s'était mis à copier l'écran au lieu d'ouvrir l'Outil Capture, que CROW et le relais tournent ou non ; l'utilisateur a réactivé l'option dans Paramètres, qui l'a écrite à 1.

### [x] T-106 — Précision : loupe et clavier ∥
- **Objectif** : sélectionner au pixel, sans souris si besoin.
- **Exigences** : CAP-07, NFR-05.
- **Fichiers** : `Overlay/Magnifier.cs`, `Overlay/SelectionCursor.cs`, `SelectionTests.cs`.
- **Dépendances** : T-105.
- **Étapes** :
  1. Loupe sans lissage, coordonnées et dimensions en pixels, repositionnée près des bords.
  2. Curseur au clavier, `Entrée` pour fixer un coin puis valider, flèches et `Maj+flèches`.
  3. Ajustement de la sélection avant validation si `Alt` est maintenu au relâchement.
- **Vérification** : tests des déplacements et des limites ; capture complète sans souris.
- **Terminé** : définition commune.
- **Résultat** : touches et souris simulées dans l'application en Release, image copiée comparée à la zone affichée : aucun pixel d'écart. Capture au clavier seul 3 fois sur 3, zone à cheval sur l'écran de gauche 20 fois sur 20, `Alt` au relâchement puis ajustement des deux coins, glisser à la souris. Loupe vérifiée aux bords des écrans. Ouverture : p50 173 ms, p95 179 ms ; la version précédente, mesurée le même jour, donne 173 à 177 ms et 177 à 182 ms. La loupe ne ralentit donc rien ; l'écart avec les 141 ms de T-105 vient du poste, cause non cherchée.
- **Écart** : `SelectionCursor.cs` porte l'état commun à la souris et au clavier. `Tab` passe à l'autre coin. Pendant l'ajustement, la souris saisit le coin le plus proche. Le pointeur suit les flèches ; ses événements en retard sont ignorés, car ils annulaient des pas. `Alt+F4` ferme le sélecteur au lieu de détruire une de ses fenêtres.

### [x] T-107 — Fenêtre, écran, tous, dernière zone ∥
- **Objectif** : couvrir les modes courants dans le même sélecteur.
- **Exigences** : CAP-02, CAP-03, CAP-04, CAP-05.
- **Fichiers** : `Capture/WindowSnapshot.cs`, `Overlay/SelectionToolbar.xaml`, `Overlay/SelectionSession.cs`, `WindowHitTests.cs`.
- **Dépendances** : T-105.
- **Étapes** :
  1. Relever les fenêtres visibles au moment du gel, dans l'ordre Z.
  2. Survol : surbrillance ; clic sans glisser : capture de la fenêtre.
  3. Barre de modes avec touches `E` (écran), `T` (tous), `D` (dernière zone).
  4. Dernière zone mémorisée ; si elle n'est plus visible, message et ouverture du sélecteur.
- **Vérification** : tests de sélection sur liste de fenêtres fictive ; essai sur fenêtre maximisée, partiellement hors écran et de l'application Paramètres.
- **Terminé** : `Maj+Impr. écran` refait la dernière zone sans afficher le sélecteur.
- **Résultat** : souris et touches simulées dans l'application en Release. Dimensions exactes pour une fenêtre (clic, `Entrée` deux fois), une fenêtre agrandie, une fenêtre en partie hors écran à 150 %, Paramètres, `E`, `T`, `D`, les boutons Écran et Tous les écrans de la barre et `Maj+Impr. écran`. Aucun pixel d'écart sur les fenêtres agrandie et hors écran ; sur l'écran principal, la comparaison est faussée par la photo témoin, qui éclaircit Discord, et par ce qui bouge à l'écran. Zone jamais prise ou hors des écrans : message et sélecteur ouvert. Ouverture : p50 147 ms, p95 188 ms.
- **Écart** : défaut antérieur corrigé : après le lancement de CROW, Windows refusait le clavier au sélecteur et les touches allaient à l'application du dessous (5 fois sur 5, puis 0 sur 5). `TakeKeyboard` envoie un mouvement de souris nul puis redemande le premier plan. Devant une fenêtre administrateur, ce mouvement est bloqué : il est envoyé par le relais, avant `AllowSetForegroundWindow` (clavier refusé, puis `Échap` confirmé par l'utilisateur, T-108). Un refus est noté au journal et le clic droit annule aussi. Sur le bureau, le clic prend l'écran. Les surcouches qui laissent passer les clics sont ignorées. `E` et `T` ne remplacent pas la dernière zone.

### [ ] T-108 — Contenus refusés
- **Objectif** : ne jamais livrer une image noire sans explication.
- **Exigences** : CAP-09.
- **Fichiers** : `Capture/CaptureDiagnostics.cs`, `CaptureDiagnosticsTests.cs`.
- **Dépendances** : T-107.
- **Étapes** :
  1. `GetWindowDisplayAffinity`, puis avertissement si la moitié centrale de l'image est noire (0, 0, 0) à 98 % ou plus (P-04).
  2. Message non bloquant ; l'image reste disponible.
  3. Échec sur bureau sécurisé ou session verrouillée : message au retour.
- **Vérification** : tests sur images noires et sombres (une image sombre ne déclenche rien) ; fenêtre de test protégée ; Netflix dans Edge et Brave, en fenêtre et en plein écran.
- **Terminé** : définition commune.
- **Résultat** : en cours. Fenêtres de test, dans l'application en Release, 7 cas sur 7 : fenêtre protégée noire ou absente signalée, au clic et en écran entier ; rien si elle est hors de la zone ; centre noir signalé ; image presque noire (1, 1, 1) et image ordinaire sans message. Netflix : image visible selon l'utilisateur, navigateur non précisé, aucun avertissement.
- **À faire**, au plus tard à la recette de M1 (T-120) : 1. capture pendant le verrouillage, puis pendant une demande d'autorisation, message « Capture impossible » attendu au retour ; 2. Netflix dans Edge et dans Brave, en fenêtre et en plein écran, avec avertissement si l'image est noire. La tâche reste ouverte jusque-là.
- **Écart** : une fenêtre protégée cachée par une autre ne déclenche rien. Le message attend le retour au bureau. Le seuil de noir ignore les vides entre écrans.

### [x] T-109 — Modèle du document et historique ∥
- **Objectif** : document immuable, sérialisable, annulable.
- **Exigences** : WRT-01, WRT-09.
- **Fichiers** : `Write/CrowDocument.cs`, `Write/Annotations.cs`, `Write/History.cs`, `Write/DocumentJson.cs`, tests associés.
- **Dépendances** : T-008.
- **Étapes** :
  1. Types d'ARCH § 8.1 nécessaires à M1 seulement.
  2. Historique : ajouter, annuler, rétablir, vider.
  3. JSON polymorphe avec `formatVersion = 1`.
- **Vérification** : 200 annulations et rétablissements redonnent des états égaux ; aller-retour JSON de chaque type ; type inconnu refusé proprement.
- **Terminé** : définition commune.
- **Résultat** : 24 cas de test ajoutés. 200 modifications mêlant ajouts, remplacements et suppressions, annulées puis rétablies : chaque état intermédiaire est retrouvé à l'octet près. Aller-retour des 7 types ; un type ajouté au modèle sans l'être au test le fait échouer. Type inconnu, champ manquant, nombre infini, cadre hors de l'image, identifiant en double ou fichier tronqué : refus par `InvalidDataException`. Version plus récente : `NotSupportedException`, pour un message distinct.
- **Écart** : un champ inconnu est refusé, car il serait perdu à l'enregistrement ; tout champ ajouté impose donc une nouvelle version du format. Un test fige le texte JSON de la version 1. Date et étiquettes du projet viendront avec T-117.

### [x] T-110 — Moteur de rendu
- **Objectif** : un rendu commun à l'écran et à l'export.
- **Exigences** : WRT-02, WRT-11, NFR-09.
- **Fichiers** : `Write/DocumentRenderer.cs`, `Write/EditorCanvas.cs`, `RendererTests.cs`, images de référence.
- **Dépendances** : T-109.
- **Étapes** :
  1. `Draw` pour l'image source, la flèche, la ligne, le rectangle et l'ellipse.
  2. Surface d'édition : zoom de 10 à 800 %, déplacement, ajustement à la fenêtre.
  3. Rendu aplati à 96 ppp, à l'échelle 1.
- **Vérification** : comparaison aux images de référence ; mesure avec 100 annotations sur 3440 × 1440, p95 ≤ 16 ms.
- **Terminé** : rendu à 100 % et rendu aplati identiques sur le test.
- **Résultat** : images de référence des flèches et des formes relues à l'œil puis comparées à chaque test ; éditeur à 100 % et export identiques hors écran, sur un affichage à 100 et 150 %. Fenêtre réelle de 3440 × 1400, 100 annotations : p95 de 6,1 à 12,1 ms selon le cas (déplacement de 50 à 300 %, zoom continu, forme modifiée à chaque image). Export de la même image : p95 95,5 ms.
- **Écart** : comparé à l'écran réel sur trois écrans, dont un HDR, l'image est identique mais le bord des formes diffère : 877 et 934 pixels sur 64 000, 47 niveaux au plus, car la carte graphique lisse autrement. Le rendu par le processeur les rendrait identiques mais prendrait environ 92 ms par image, contre 16 visés. Écart accepté par l'utilisateur, WRT-11 précisé. Molette et bouton du milieu à essayer avec la fenêtre de T-111.

### [x] T-111 — Éditeur, sélection et formes
- **Objectif** : ouvrir la capture et y poser des formes modifiables.
- **Exigences** : WRT-01, WRT-02, WRT-09, WRT-10.
- **Fichiers** : `Write/EditorWindow.xaml`, `Write/Tools/` (sélection, formes), `Write/StylePanel.xaml`, `HitTestTests.cs`.
- **Dépendances** : T-105, T-110.
- **Étapes** :
  1. Ouverture après capture ; copie automatique immédiate, désactivable.
  2. Sélection, poignées, déplacement, suppression, duplication ; flèches du clavier.
  3. Flèche, ligne, rectangle, ellipse, contrainte par `Maj`.
  4. Couleur, épaisseur, remplissage ; dernier style mémorisé.
  5. `Ctrl+Z`, `Ctrl+Y`, une étape par geste.
- **Vérification** : tests de sélection sur formes fines et superposées ; parcours manuel des outils ; `Ctrl+C` puis collage dans Paint.
- **Terminé** : premier parcours complet capture, flèche, collage.
- **Résultat** : application en Release, souris et touches simulées. Capture copiée aussitôt, éditeur au premier plan, image à 100 % identique au pixel près. Flèche tracée, déplacée à la souris et aux flèches du clavier, rectangle carré avec `Maj`, douze annulations rendant l'image d'origine puis douze rétablissements. Style mémorisé, molette, bouton du milieu, copie en pleine définition d'un écran de 3440 × 1440, copie automatique désactivée, thèmes Encre, Plume, Ambre et Encre seule. `Maj+Impr. écran` ouvre aussi l'éditeur. Ouverture du sélecteur : p50 142 ms, p95 152 ms.
- **Écart** : `EditorSession.cs` et `AnnotationEditing.cs` remplacent `Write/Tools/` ; couleurs, épaisseur et remplissage sont dans la barre, sans `StylePanel.xaml`. Avec un outil de forme, un simple clic choisit l'annotation, et celle qui est choisie se déplace sans changer d'outil. Huit couleurs et des épaisseurs paires, pour des bords nets. Une seule annotation choisie à la fois. Jusqu'à T-117, fermer l'éditeur perd les annotations, sans avertissement. Poser une forme au clavier seul reste à faire en T-118.

### [x] T-112 — Texte et étapes ∥
- **Objectif** : expliquer et numéroter.
- **Exigences** : WRT-03, WRT-04.
- **Fichiers** : `Write/Tools/TextTool.cs`, `Write/Tools/StepTool.cs`, `Write/DocumentRenderer.cs`, `StepNumberingTests.cs`.
- **Dépendances** : T-111.
- **Étapes** :
  1. Saisie sur place dans une zone de texte positionnée sur l'image, multiligne.
  2. Police, taille, couleur, fond optionnel.
  3. Étapes numérotées d'après leur ordre ; contraste du chiffre automatique.
- **Vérification** : test de renumérotation ; « Éléphant œuvre ça » sur deux lignes identique dans l'éditeur et l'export.
- **Terminé** : définition commune.
- **Résultat** : application en Release, frappe simulée. « Éléphant œuvre ça » sur deux lignes : la saisie tombe au même pixel que le texte final ; l'éditeur et la copie ne diffèrent que par le lissage des bords (33 niveaux au plus). Les lettres qui servent de raccourcis s'écrivent normalement. Reprise par double-clic, une seule étape d'annulation par saisie. Trois étapes posées, la deuxième supprimée : la troisième devient 2. Chiffre noir ou blanc, 4,5:1 au moins sur 4 096 couleurs. Image de référence ajoutée.
- **Écart** : texte et étapes sont dans `EditorSession`, sans `TextTool.cs` ni `StepTool.cs`. Le texte est dessiné par le contour de ses lettres, pour être le même à tous les zooms. Seules les polices installées sont acceptées : un nom de police peut désigner un fichier du réseau, et un projet peut venir d'ailleurs. Sur un fond plein, le texte passe en noir ou en blanc. Barre à largeur réservée : si elle changeait de hauteur avec l'outil, l'image bougerait sous la souris.

### [x] T-113 — Surligneur et dessin libre ∥
- **Objectif** : marquer rapidement.
- **Exigences** : WRT-05.
- **Fichiers** : `Write/Tools/StrokeTool.cs`, `Write/DocumentRenderer.cs`, `StrokeTests.cs`.
- **Dépendances** : T-111.
- **Étapes** : tracé simplifié au relâchement ; surligneur semi-transparent sans accumulation sur un même trait ; stylet et souris.
- **Vérification** : un trait qui se croise garde une teinte uniforme ; un tracé de 5 000 points reste fluide.
- **Terminé** : définition commune.
- **Résultat** : teinte identique au croisement, à l'angle et sur un trait repassé. Tracé de 5 000 points, aussi serrés que ceux d'une souris, sur 3440 × 1440 : p95 12,1 ms par image, au stylo comme au surligneur. Cas extrême mesuré aussi : 5 000 points répartis sur toute l'image, avec de très nombreux croisements, p95 30 ms. Application en Release, gestes simulés : un cercle tracé en 0,2 s reste rond ; trait complet avec un stylet simulé. Aucun vrai stylet essayé. Image de référence ajoutée.
- **Écart** : les outils sont dans `EditorSession`, sans `StrokeTool.cs`. Simplification à un demi-pixel près. Ces deux outils dessinent toujours et ne choisissent rien : en écrivant, les traits se croisent. Le surligneur garde sa couleur et sa largeur à part. `Maj` trace droit. Changer d'outil désélectionne, sauf vers Sélection : la barre montre les réglages du nouvel outil.

### [x] T-114 — Masquage, flou et pixellisation ∥
- **Objectif** : cacher réellement, ou atténuer visuellement.
- **Exigences** : WRT-06, WRT-07.
- **Fichiers** : `Write/Tools/RedactTool.cs`, `Write/PixelEffects.cs`, `Write/DocumentRenderer.cs`, `RedactionTests.cs`.
- **Dépendances** : T-111.
- **Étapes** :
  1. Masque opaque aligné sur les pixels entiers, dessiné en dernier, sans transparence possible.
  2. Flou et pixellisation avec cache ; mention « effet visuel, ne protège pas un secret ».
- **Vérification** : test sur motif aléatoire, chaque pixel masqué égal à la couleur du masque, bords compris, à plusieurs positions fractionnaires.
- **Terminé** : le test échoue si l'ordre de rendu est modifié.
- **Résultat** : sur un motif aléatoire, chaque pixel masqué a la couleur du masque, bords compris, à six positions dont des fractionnaires, et même si une flèche est ajoutée après. Le test échoue bien quand l'ordre de rendu est modifié (essayé). Deux images qui ne diffèrent que sous le masque donnent le même résultat à travers un flou ou une pixellisation. Essai en Release : masque exact, reste de l'image intact. Effet redimensionné en continu : p95 6,1 ms sur 800 × 300 ; sur 3400 × 1400, 12,2 ms pour la pixellisation et 36,4 ms pour le flou.
- **Écart** : outils dans `EditorSession`, sans `RedactTool.cs`. Un effet est calculé après la pose des masques : sinon, un flou étalerait autour d'un masque la couleur de ce qu'il cache. Corrigé grâce au test : avec des coordonnées démesurées, possibles dans un projet venu d'ailleurs, le masque disparaissait. Le flou et la pixellisation partagent un outil (`P`) ; le masque (`M`) garde sa couleur à part. L'image calculée n'est gardée que tant qu'elle est affichée, pour ne pas gonfler l'historique.

### [x] T-115 — Recadrage ∥
- **Objectif** : recadrer sans perdre l'original.
- **Exigences** : WRT-08.
- **Fichiers** : `Write/Tools/CropTool.cs`, `CropTests.cs`.
- **Dépendances** : T-111.
- **Étapes** : poignées, dimensions affichées, `Entrée` pour valider, action « Rétablir le cadre » ; les annotations gardent leur position.
- **Vérification** : recadrer, annuler, rétablir ; dimensions de l'export égales au cadre.
- **Terminé** : définition commune.
- **Résultat** : application en Release, gestes simulés. Cadre réglé par les poignées : l'image copiée fait 400 × 350, comme le cadre, et ses pixels, flèche comprise, sont ceux de l'image entière. Annuler, rétablir et « Rétablir le cadre » rendent les bonnes dimensions ; l'image d'origine est retrouvée à l'identique. À 381 % de zoom, l'image ne bouge pas quand on entre dans le recadrage. Le cadre est gardé par le format de projet ; l'enregistrement et la réouverture viennent avec T-117.
- **Écart** : outil dans `EditorSession`, sans `CropTool.cs`. Changer d'outil, copier ou annuler valide d'abord le cadre, comme une saisie de texte ; `Échap` l'abandonne. Les flèches du clavier déplacent le cadre ; le redimensionner sans souris est à voir dans T-118.

### [x] T-116 — Copie, export, glisser-déposer
- **Objectif** : sortir l'image vers toute application.
- **Exigences** : WRT-06, WRT-10, WRT-11, WRT-12.
- **Fichiers** : `Write/ImageExporter.cs`, `Write/ClipboardWriter.cs`, `ExportTests.cs`.
- **Dépendances** : T-111, T-114.
- **Étapes** :
  1. PNG et JPG sans métadonnée, qualité JPG réglable, écriture atomique.
  2. Presse-papiers : formats standard et PNG, nouvelles tentatives, `CanUploadToCloudClipboard = 0`.
  3. Glisser depuis un bouton dédié, fichier temporaire aplati.
  4. Nom proposé : `CROW_AAAA-MM-JJ_HHMMSS`, sans titre de fenêtre.
- **Vérification** : tests sur les blocs PNG et segments JPG autorisés ; relecture PNG identique au rendu ; collage dans Word, Paint et un navigateur ; dépôt dans l'Explorateur.
- **Terminé** : aucun octet de l'original masqué dans les sorties testées.
- **Résultat** : deux captures qui ne diffèrent que sous un masque donnent des fichiers PNG et JPG identiques à l'octet près ; seuls des blocs et segments de pixels sont écrits, même si l'image source portait un commentaire. PNG relu identique au rendu. Application en Release : collage dans Edge, Paint et Word (une image insérée) ; dépôt depuis le bouton dans l'Explorateur et dans Edge ; presse-papiers bloqué 0,6 s par un autre programme, copie réussie quand même ; écran 3440 × 1440 dans le presse-papiers 121 à 134 ms après le choix.
- **Écart** : qualité JPG dans les réglages, 90 % au départ. Les vides entre deux écrans, transparents en PNG, sont blancs là où la transparence n'existe pas. Le fichier glissé reste dans `temp` jusqu'au prochain démarrage de CROW, car l'autre application peut le lire bien après le dépôt ; un glissement abandonné est effacé aussitôt. Windows propose Documents la première fois, parfois synchronisé par OneDrive : le choix du dossier revient à l'utilisateur.

### [x] T-117 — Projet, sauvegarde, récupération, purge
- **Objectif** : ne jamais perdre une capture, ni conserver un secret malgré soi.
- **Exigences** : WRT-13, WRT-27, LIB-01, LIB-02.
- **Fichiers** : `Library/CrowFile.cs`, `Library/AutoSave.cs`, `Library/RecentCaptures.cs`, `Library/Purge.cs`, `Shell/TrayIcon.cs`, tests associés.
- **Dépendances** : T-109, T-114, T-115.
- **Étapes** :
  1. Lecture et écriture `.crow` avec les contrôles d'ARCH § 9.1.
  2. Sauvegarde automatique après 2 s, remplacement atomique, dernière écriture à la fermeture.
  3. Dix captures récentes dans le menu de l'icône, vignettes aplaties.
  4. Marqueur de session et proposition de reprise.
  5. Purge confirmée : pixels masqués ou hors du cadre supprimés, historique vidé.
- **Vérification** : aller-retour complet ; archive tronquée, image géante et version 99 refusées sans plantage ; `taskkill /f` 3 s après une annotation, puis reprise ; après purge, l'ancienne image est absente de l'archive.
- **Terminé** : définition commune.
- **Résultat** : application en Release. CROW tué moins de 3 s après une annotation : reprise proposée au redémarrage, annotation retrouvée. Sur une capture de 2000 × 1200, l'annotation est sur le disque en 1,7 s, et fermer l'éditeur en sauvegardant prend 55 ms. Éditeur fermé sans enregistrer, puis rouvert depuis « Captures récentes » : image copiée identique. Quitter CROW avec un éditeur ouvert garde la dernière annotation et ne déclenche pas de reprise. Projet abîmé ou en version 99 : message, fichier intact. En test : archive tronquée tous les 997 octets, un bit changé dans l'image, document trop gros une fois décompressé, image de 900 mégapixels annoncée, tous refusés.
- **Écart** : la purge fond tout ce qui est visible dans une image neuve ; les annotations ne sont plus modifiables ensuite. Garder des annotations laisserait dans le projet un texte placé sous un masque ou hors du cadre. Elle est dans `EditorWindow` et `AutoSave`, sans `Purge.cs`. Les deux secondes courent depuis la première modification : annoter sans pause n'empêche pas d'enregistrer. Le marqueur est un fichier `.open` à côté de chaque projet ouvert. Aucune capture n'est effacée d'office : le menu propose d'ouvrir le dossier. La sauvegarde lors d'une exception imprévue est écrite, mais n'a pas été provoquée.

### [x] T-118 — Accessibilité, textes et mesures
- **Objectif** : atteindre les seuils de qualité de M1.
- **Exigences** : NFR-01, NFR-02, NFR-05, NFR-06, NFR-07, NFR-08, NFR-09, NFR-10.
- **Fichiers** : `Resources/`, fenêtres existantes, `ContrastTests.cs`, `docs/SPIKES.md`.
- **Dépendances** : T-103, T-106, T-108, T-112, T-113, T-116, T-117, T-121.
- **Étapes** :
  1. Thèmes de la charte (faits en T-102) appliqués à toutes les fenêtres, contraste élevé ; noms d'automatisation sur les boutons à icône.
  2. Ordre de tabulation, focus visible, raccourcis d'outils affichés en infobulle.
  3. Mesurer chaque NFR de M1 ; corriger les dépassements.
  4. Mémoire au repos : 471 Mo mesurés le 18/12/2026, une minute après dix captures, pour 150 visés. Les versions de T-103 à T-108, recompilées, donnent la même valeur ; T-105 avait relevé 153 à 163 Mo. Cause inconnue ; des mises à jour de Windows ont été installées ce jour-là. Remesurer d'abord après la mise à jour 26H2. Les gros blocs ont la taille des images d'écran.
  5. Poser et choisir une annotation sans souris, redimensionner le cadre de recadrage.
- **Vérification** : parcours complet sans souris ; test de contraste ; aucun texte français trouvé dans les fichiers XAML et C# hors ressources ; tableau des mesures.
- **Terminé** : tous les seuils sont atteints, ou l'écart est accepté par l'utilisateur.
- **Résultat** : tous les seuils de M1 sont tenus, tableau dans [SPIKES.md](SPIKES.md#mesures-de-m1-t-118). Mémoire au repos 97 Mo au lieu de 471, causes dans ARCH § 10. Application en Release, sans souris : capture d'une zone, rectangle, étape et texte posés, choisis, déplacés et redimensionnés, recadrage, copie, réglages depuis le menu de l'icône. Relu à l'image : focus visible, cinq thèmes et styles de contraste élevé. Cases cochées à la couleur du thème et non plus de Windows.
- **Écart** : touches ajoutées sur l'image : Entrée pose l'annotation au centre, Page suivante et Page précédente les parcourent, Ctrl+flèches redimensionnent ; elles sont rappelées dans l'infobulle de l'outil Sélection. Glisser vers une autre application reste un geste de souris ; au clavier, copier ou enregistrer. `PaletteTests.cs` devient `ContrastTests.cs`. Contraste élevé de Windows à voir en vrai en T-120.

### [ ] T-119 — Installeur
- **Objectif** : installer et désinstaller sans trace indésirable.
- **Exigences** : TRG-02, TRG-05.
- **Fichiers** : `installer/crow.iss`, `THIRD-PARTY-NOTICES.txt`.
- **Dépendances** : T-118. **Accord requis** : installation d'Inno Setup.
- **Étapes** :
  1. Publication autonome `win-x64`, `PublishReadyToRun` activé.
  2. Installation dans `Program Files` avec le relais et sa tâche planifiée, association `.crow`, mise à jour par-dessus avec fermeture de l'instance.
  3. Désinstallation : fermeture de l'instance, retrait du relais, de sa tâche et du démarrage automatique, question sur la bibliothèque.
- **Vérification** : sur un compte Windows neuf, installer, capturer, désinstaller ; `Impr. écran` ouvre de nouveau l'Outil Capture ; bibliothèque conservée par défaut.
- **Terminé** : définition commune.
- **Résultat** : sur ce poste, en 26H2. Installation en 5 s, 276 fichiers ; relais lancé avec ses droits administrateur, CROW avec des droits ordinaires. Projet ouvert par double-clic. Mise à jour par-dessus avec un éditeur ouvert : CROW fermé, annotation gardée. Désinstallation avec CROW ouvert : fichiers, relais, tâche, association et lancement au démarrage retirés, capture et réglages gardés, `Impr. écran` ouvre l'Outil Capture. Version installée réinstallée pour l'usage courant.
- **Écart** : CROW accepte maintenant un projet au lancement, ce que l'association demandait. Le lancement au démarrage ne se choisit que dans CROW ; l'installeur corrige seulement son chemin. Le relais n'est installé que pour l'utilisateur qui installe. `installer/relay.ps1` est supprimé. L'essai a montré un délai d'ouverture du sélecteur de 202 à 215 ms, pour 200 permis : ramené à 151 ms (ARCH § 10, SPIKES).
- **Reste à faire** : essai sur un compte Windows neuf, au plus tard à la recette (T-120). Réponse « Oui » et dossier vide vérifiés avec T-125.

### [x] T-122 — Sélecteur : repères, crochets et loupe
- **Objectif** : viser et tracer sans hésiter, sur tout fond.
- **Exigences** : CAP-07, OVL-01, NFR-01.
- **Fichiers** : `Overlay/SelectionMarks.cs`, `Overlay/Magnifier.cs`, `Overlay/SelectionWindow.cs`.
- **Dépendances** : T-119. Maquettes validées le 19/12/2026 : [AUDIT-UI](AUDIT-UI.md).
- **Étapes** :
  1. Lignes sur tout l'écran avant le tracé, pointeur en croix à deux tons.
  2. Cadre à deux tons, crochets d'angle, coin actif marqué pendant l'ajustement.
  3. Dimensions posées sur la zone. Loupe avec grille et axes, masquée par `M`.
- **Vérification** : contraste des traits sur fond clair, sombre et chargé ; aucun pixel de la zone couvert ; retard du cadre et délai d'ouverture mesurés avant et après.
- **Terminé** : définition commune.
- **Résultat** : application en Release, rendu relu sur les trois fonds ([image](maquettes/1-selecteur-realise.png)). Retard sur la souris, p95 : lignes 41 ms, cadre 46 ms, contre 41 ms pour l'ancien cadre. Ouverture : p95 134 ms sur 20 essais. Mémoire 98 Mo après dix captures. Parcours au clavier refait en entier.
- **Écart** : le pointeur est un fichier `Resources/selector.cur`, à quatre tailles : dessiné par CROW, il aurait suivi la souris avec retard. Les lignes ne traversent que l'écran du pointeur.
- **Retouche du 19/12/2026**, demandée à l'usage : partie blanche du cadre en pointillés sur l'encre continue, et un repère ambre au milieu de chaque côté ([image](maquettes/1-selecteur-cadre.png)). Côté de moins de 80 pixels : pas de repère, il toucherait les crochets. Retard du cadre, p95 : 46 ms, inchangé.
- **Reste à faire**, au plus tard en T-120 : voir le sélecteur sur un écran à 150 % ou 200 %, vérifié ici par les tests seulement.

### [x] T-123 — Historique en vignettes
- **Objectif** : retrouver une capture d'un coup d'œil.
- **Exigences** : LIB-03, NFR-02, NFR-05.
- **Fichiers** : `Library/HistoryView.xaml`, `Library/RecentCaptures.cs`, `Write/EditorWindow.xaml`.
- **Dépendances** : T-119.
- **Étapes** :
  1. Liste lue dans le dossier des captures, vignettes chargées à la demande.
  2. Bandeau dans l'éditeur, masquable par un bouton et `Ctrl+H`, choix mémorisé.
  3. Ouvrir, copier, glisser, ouvrir le dossier, supprimer avec confirmation.
- **Vérification** : 500 captures défilées sans à-coup ; mémoire rendue à la fermeture ; parcours au clavier.
- **Terminé** : définition commune.
- **Résultat** : application en Release, rendu relu en clair et en sombre ([image](maquettes/3-editeur-realise.png)). 500 captures de 800 × 500 défilées d'un bout à l'autre : fenêtre bloquée 11 ms au plus, aucune vignette vide sur les images prises en route. Mémoire : 209 Mo au plus haut, 132 à 136 Mo après chacun de cinq cycles ouvrir, défiler, fermer ; 100 Mo après dix captures ordinaires. Ouvrir, copier, glisser vers l'Explorateur, supprimer et parcours au clavier vérifiés.
- **Écart** : un clic remplace la capture dans la même fenêtre, après l'avoir enregistrée, au lieu d'ouvrir une fenêtre de plus. Son historique d'annulation est alors perdu, comme à la fermeture. Supprimer met à la Corbeille. Les captures sont rangées par date de prise : en annoter une ne la déplace pas. « Tout voir », présent sur la maquette, est venu avec T-124.

### [x] T-124 — Fenêtre de CROW
- **Objectif** : donner accès à toutes les fonctions au même endroit.
- **Exigences** : TRG-08, CAP-13, NFR-01.
- **Fichiers** : `Shell/MainWindow.xaml`.
- **Dépendances** : T-123.
- **Étapes** :
  1. Quatre modes qui capturent aussitôt, délai, copie dès la capture, réglages.
  2. Historique de T-123, rangé par jour et masquable.
  3. Fenêtre cachée avant de figer les écrans.
- **Vérification** : la fenêtre n'apparaît dans aucune capture ; délai d'ouverture du sélecteur inchangé ; parcours au clavier.
- **Terminé** : définition commune.
- **Résultat** : application en Release, rendu relu en clair et en sombre ([image](maquettes/2-fenetre-realisee.png)). Douze captures directes sur un fond uni : aucun pixel de la fenêtre, ni du compte à rebours après 3 s d'attente, et un menu ouvert pendant l'attente y figure en entier. Sélecteur : 135 ms au 95ᵉ centile. 500 captures défilées : fenêtre bloquée 27 ms au plus, 165 Mo au plus haut, 136 Mo après fermeture ; 105 Mo au repos après dix captures. Modes, annulation, `Impr. écran` pendant l'attente, suppression et parcours au clavier vérifiés.
- **Écart** : relancer CROW ouvre cette fenêtre au lieu des réglages, qui y ont leur bouton (TRG-06 précisée). Elle s'ouvre aussi quand l'utilisateur lance CROW lui-même ; le lancement par Windows porte `--startup` et reste muet. « Capturer » dans l'éditeur réutilise la même fenêtre. Corrigés au passage : une fenêtre invisible de CROW prenait le clavier au lancement, et un bouton de l'éditeur pouvait décaler l'image d'une fraction de pixel.

### [ ] T-125 — Installeur aux couleurs de CROW
- **Objectif** : reconnaître CROW dès l'installation.
- **Exigences** : TRG-02, TRG-05, NFR-06.
- **Fichiers** : `installer/crow.iss`, `branding/`.
- **Dépendances** : T-119.
- **Étapes** : accueil et fin avec panneau ambre, fond encre, barre ambre à l'installation et à la désinstallation.
- **Vérification** : cycle complet de T-119 refait, images nettes de 100 à 200 %.
- **Terminé** : définition commune.
- **Résultat** : les six écrans photographiés avec une variante sans droits administrateur, tirée du vrai script ([image](maquettes/4-installeur-realise.png)). Installation et désinstallation silencieuses réussies avec la même variante, données conservées. Images de 430 × 824 et 248 × 248 : plus grandes que leur place à 200 %.
- **Écart** : la fin n'invite plus à appuyer tout de suite sur `Impr. écran`, que CROW ne prend qu'avec l'accord donné au premier lancement. Boutons, case et icônes de question restent ceux de Windows, bleutés.
- **Cycle réel** : mise à jour avec un éditeur ouvert (6 s), annotation gardée, lancement au démarrage corrigé avec `--startup` ; désinstallation avec CROW ouvert et réponse « Oui » : programme, relais, tâche, association, démarrage et données retirés, aucun dossier vide ; réinstallation, CROW ouvert avec des droits ordinaires.
- **Reste à faire** : contraste élevé et écrans à 150 et 200 %, au plus tard à la recette (T-120).

### [ ] T-126 — Tuiles égales et barre du sélecteur
- **Objectif** : choisir quoi capturer, et quand, sans connaître les touches.
- **Exigences** : CAP-02, CAP-03, CAP-04, CAP-13, TRG-08, NFR-01, NFR-06.
- **Fichiers** : `Shell/MainWindow.xaml`, `Overlay/SelectionToolbar.xaml`, `Overlay/SelectionSession.cs`, `Overlay/SelectionCursor.cs`.
- **Dépendances** : T-122, T-124. Maquettes validées le 19/12/2026 : [AUDIT-UI](AUDIT-UI.md).
- **Étapes** :
  1. Quatre tuiles de même taille à toutes les largeurs.
  2. Barre : Zone, Fenêtre, Écran, Tous les écrans, Dernière zone, Délai, Pointeur, Réglages, Fermer ; touche rappelée et infobulle partout.
  3. Mode Fenêtre : un clic ou une fois Entrée, aucun tracé. Délai : le sélecteur se ferme, attend et se rouvre.
- **Vérification** : rendus à 100, 150 et 200 % et sur un écran étroit ; une capture simple ne demande aucun geste de plus ; délai d'ouverture du sélecteur mesuré.
- **Terminé** : définition commune.
- **Résultat** : rendus hors écran relus ([image](maquettes/8-tuiles-barre-pointeur-realise.png)). Tuiles égales au pixel près de 680 à 1 300 de large, dans les cinq thèmes. Sur un écran étroit, la barre passe à la ligne.
- **Écart** : Zone a aussi sa touche, `Z`, absente de la maquette. Au-dessus de la barre, la loupe et les lignes s'effacent. « Photo ou vidéo » est venu avec T-202. Depuis, à la demande de l'utilisateur, la barre n'a plus que des icônes : nom, touche et explication sont dans l'infobulle ; une phrase n'apparaît que si une touche reste sans effet visible ([image](maquettes/15-video-realisee.png)).
- **Reste à faire** : essai à l'écran (clics, infobulles, délai) et mesure de l'ouverture, repoussés pour ne pas gêner l'utilisateur.

### [ ] T-127 — Pointeur dans l'image
- **Objectif** : montrer où est la souris, sans toucher à l'image d'origine.
- **Exigences** : CAP-14, WRT-13.
- **Fichiers** : `Capture/PointerShot.cs`, `Write/Annotations.cs`, `Write/DocumentRenderer.cs`, `Write/DocumentJson.cs`.
- **Dépendances** : T-126.
- **Étapes** :
  1. Un seul réglage, désactivé au départ : fenêtre de CROW, barre (`P`), réglages.
  2. Relevé de la forme et de la position avant le gel des écrans.
  3. Objet séparé : déplacer, redimensionner, supprimer, présent dans la copie immédiate.
- **Vérification** : comparaison avec le pointeur dessiné par Windows ; anciens projets ouvrables ; fichier piégé refusé.
- **Terminé** : définition commune.
- **Résultat** : flèche et trait de saisie identiques au dessin de Windows sur une mire, à 2 niveaux sur 255 près. Sur l'écran HDR du poste, place et forme exactes du trait de saisie. Relevé : moins de 0,1 ms.
- **Écart** : en HDR, Windows inverse le fond sous le trait de saisie un peu autrement (239 au lieu de 214 sur fond sombre). Un projet avec pointeur est en version 2 : les versions précédentes de CROW le refusent avec un message.
- **Reste à faire**, au plus tard en T-120 : pointeur agrandi ou coloré, écrans à 150 et 200 %.

### [ ] T-128 — Barre de l'éditeur
- **Objectif** : trouver chaque outil sans chercher.
- **Exigences** : WRT-01, NFR-05, NFR-06.
- **Fichiers** : `Write/EditorWindow.xaml`.
- **Dépendances** : T-127. Maquette validée : [éditeur complet](maquettes/5-editeur.png).
- **Étapes** : actions permanentes en haut ; six groupes nommés ; groupes repliés en menus quand la fenêtre rétrécit ; aucun bouton pour un outil qui n'existe pas encore.
- **Vérification** : cinq thèmes, trois largeurs, parcours au clavier, 16 ms par image.
- **Terminé** : définition commune.
- **Résultat** : rendus hors écran relus dans les cinq thèmes ([image](maquettes/9-editeur-barre-realisee.png)). Tous les groupes sont ouverts dès 820 pixels ; à 640, Formes, Style et Couleurs sont des menus. Calcul d'un glisser : 0,4 ms au 95ᵉ centile ; replier la barre : 1,2 ms. En bas, position du pointeur, taille de l'élément choisi et curseur de zoom.
- **Écart** : aucun emplacement vide pour les outils à venir, qui rempliront les groupes avec T-129. Image et Organiser, plus étroits que leur bouton de menu, ne se replient pas. Sous 1 000 pixels, le bas de la fenêtre garde la taille de l'image et les boutons.
- **Reste à faire** : essai à l'écran des menus repliés, à la souris et au clavier.

### [ ] T-129 — Outils de l'éditeur, par lots
- **Objectif** : couvrir les outils retenus dans [AUDIT-UI](AUDIT-UI.md) § 5.
- **Exigences** : WRT-01, WRT-13, WRT-14. Avancés de M3 et M4 : pipette (CAP-18), alignement et groupes (WRT-17), ordre (WRT-18), rotation (WRT-19), ajout d'images (WRT-21).
- **Fichiers** : `Write/`.
- **Dépendances** : T-128.
- **Étapes** : 1. couleurs, opacité, traits, contour et fond ; 2. formes et bulles, ombre, gras, italique et alignement du texte ; 3. gomme, remplissage, pipette ; 4. ordre, alignement, rotation, images ajoutées.
- **Vérification** : aller-retour du projet, rendu identique à l'export, anciens projets ouvrables.
- **Terminé** : définition commune, accord de l'utilisateur après chaque lot.
- **Lot 1, résultat** : 16 couleurs et une couleur libre (nuancier ou code), contour et fond séparés, opacité propre à chacun, traits pleins, tirets ou pointillés ([image](maquettes/10-editeur-couleurs-realise.png)). Rendus hors écran relus dans les cinq thèmes et à quatre largeurs ; calcul d'un glisser : 1,4 ms au 95ᵉ centile. Un projet sans tirets garde son ancienne version de format.
- **Lot 1, écarts** : « fond léger » et « fond plein » sont remplacés par la couleur du fond et son opacité. Le nuancier n'offre pas les teintes grisées, à saisir par leur code. Ni opacité pour le masque, toujours opaque, ni pour le surligneur, toujours transparent. Tous les groupes sont ouverts dès 1 040 pixels, contre 820 avant.
- **Lot 1, ajout** : l'opacité se règle avec une jauge, de 5 à 100 %, à la place de la liste de cinq valeurs ([image](maquettes/14-jauge-opacite.png)). L'image suit le geste, qui n'est qu'une étape d'annulation.
- **Lot 1, reste à faire** : essai à l'écran du nuancier à la souris.
- **Lot 2, résultat** : huit formes de plus, soit douze (flèche double, rectangle arrondi, triangle, losange, hexagone, étoile, bulle, bulle ovale) ; ombre ; gras, italique et alignement ([image](maquettes/11-editeur-formes-realise.png)). Une bulle se trace de ce qu'elle désigne vers son texte et suit sa taille ; geste et texte sont une seule étape d'annulation. Rendus hors écran relus. Calcul d'un glisser : 2,4 ms au 95ᵉ centile pour une bulle ombrée.
- **Lot 2, écarts** : le contour d'une bulle suit la taille de son texte et prend sa couleur. L'ombre est un empilement de formes pâles, pas un flou calculé ; un fond transparent n'en fait pas. L'export avec 100 ombres prend 0,65 s. Tous les groupes sont ouverts dès 1 220 pixels ; la fenêtre en fait 1 240 au départ.
- **Lot 2, reste à faire** : essai à l'écran d'une bulle à la souris, du tracé à la frappe.
- **Lot 3, résultat** : gomme, remplissage et pipette ([image](maquettes/12-editeur-gomme-remplissage-realise.png)). La gomme efface les dessins par morceaux et retire d'un clic toute autre annotation ; l'image n'est jamais effacée. Le remplissage colore une annotation, ou une zone unie de l'image sous forme d'objet à déplacer, recolorer ou supprimer. La pipette prend la couleur affichée, jamais celle qu'un masque cache. Rendus hors écran relus dans les cinq thèmes. Sur une image de 3440 × 1440 : remplir une grande zone, 56 ms ; pipette, 3 ms ; gomme sur 60 dessins, 1,9 ms au 95ᵉ centile.
- **Lot 3, écarts** : la pipette passe de M3 à M1 ; la règle reste en M3 (CAP-18). L'écart de couleur admis dans une zone unie est fixe. Un projet qui contient une zone remplie porte la version 5 du format. Tous les groupes sont ouverts dès 1 260 pixels ; la fenêtre en fait 1 280 au départ.
- **Lot 3, reste à faire** : essai à l'écran des trois outils à la souris.
- **Lot 4, résultat** : sélection de plusieurs annotations, premier et arrière-plan, alignement, répartition, groupes ; rotation libre d'une forme, d'un texte, d'un dessin ou d'une image ajoutée ; image entière pivotée ou retournée sans perte ; images ajoutées par fichier, collage ou glisser-déposer ; morceau de l'image changé en objet ([image](maquettes/13-editeur-organiser-realise.png)). Rendus hors écran relus dans les cinq thèmes et à quatre largeurs. Sur une image de 3440 × 1440 : glisser 100 annotations, 12 ms au 95ᵉ centile ; pivoter l'image, 0,1 s ; lire une photo de 48 mégapixels, 0,25 s.
- **Lot 4, écarts** : quand l'image pivote, les textes, les étapes et le pointeur restent droits. Passer une étape au premier plan change son numéro. Le flou et la pixellisation n'agissent que sur la capture, pas sur une image ajoutée ; le masque couvre tout. Une image ajoutée est réduite à 4 096 pixels de côté. Ni groupe dans un groupe, ni changement de la taille de la capture (WRT-19, M4). Tous les groupes de la barre sont ouverts dès 1 380 pixels ; la fenêtre en fait 1 420 au départ.
- **Lot 4, reste à faire** : essai à l'écran à la souris, et collage depuis un navigateur.

### [ ] T-120 — Recette de M1
- **Objectif** : démontrer le critère de sortie.
- **Exigences** : toutes les exigences Must de M1.
- **Fichiers** : `docs/RECETTE-M1.md`.
- **Dépendances** : T-125, T-129.
- **Étapes** : dérouler chaque critère d'acceptation Must du PRD, noter le résultat, corriger les échecs, puis cinq jours d'usage réel. Y ajouter le contraste élevé de Windows en vrai (Alt gauche+Maj gauche+Impr. écran).
- **Vérification** : chaque critère est marqué réussi avec sa date ; aucun échec ouvert.
- **Terminé** : validation de l'utilisateur, version 0.1.
- **Résultat** : en cours, détail dans [RECETTE-M1](RECETTE-M1.md). 37 critères : 31 réussis et 4 acquis d'une tâche précédente, aucun échec.
- **Reste à faire** : six essais devant l'écran (verrouillage, autorisation, Netflix, contraste élevé, écrans à 150 et 200 %, compte Windows neuf), puis cinq jours d'usage réel.

---

# Jalons suivants — épopées

À détailler au même format au lancement de chaque jalon, après relecture des mesures du précédent.

## M2 — Record

| Épopée | Contenu | Exigences |
|---|---|---|
| E-201 | Horloge, boucle vidéo, encodage matériel et repli, cadence et qualité | REC-01, REC-05, REC-11, NFR-03 |
| E-202 | Son système, micro, mixage, silences, périphériques | REC-02, REC-04, REC-10, NFR-04 |
| E-203 | Choix des sources, compte à rebours, pause, barre de contrôle, indicateur | REC-03, REC-07, OVL-08 |
| E-204 | Écriture résistante, disque plein, récupération | REC-06 |
| E-205 | Composition : webcam, clics, touches | OVL-05, OVL-06, OVL-07 |
| E-206 | Aperçu, découpe, export GIF, export réglable | REC-08, REC-09, REC-12 |

Ordre : E-201 → E-202 → E-203 → E-204 ; E-205 et E-206 ensuite, parallélisables.

La recopie du MP4 fragmenté (T-201) et le son du micro relu dans la vidéo (T-203), réserves de M0, sont levés. L'encodeur Intel reste à essayer, sur un autre ordinateur.

### [x] T-201 — E-201 : moteur d'enregistrement
- **Objectif** : filmer une zone, un écran ou une fenêtre dans un MP4 à cadence constante, sans le son.
- **Exigences** : REC-01, REC-05, REC-11, NFR-03.
- **Fichiers** : `src/Crow/Record/`, `VideoFileTests.cs`, `LiveRecordTests.cs`.
- **Étapes** : composition sur la carte graphique (plusieurs écrans, HDR, bandes) ; écriture en MP4 fragmenté puis recopie ; encodeur matériel et repli ; cadence et qualité ; fenêtre redimensionnée ou fermée.
- **Vérification** : numéro et couleurs de chaque image relus dans le fichier, avec les deux encodeurs ; vidéo comparée à une image fixe du même instant ; durée et images perdues sur les vrais écrans.
- **Résultat** : 30,02 s filmées, 30,03 s dans le fichier, 1 802 images, aucune perdue en 3440 × 1440 à 60 images/s ; processeur 0,2 % avec NVIDIA, 2,1 % en logiciel. Sur deux essais, une image de la vidéo a entre 97,8 et 100 % de ses pixels à moins de 5 niveaux sur 255 de l'image fixe, écran HDR, zone à cheval et fenêtre compris ; l'écran n'était pas figé entre les deux prises. Fin de la vidéo en 0,1 à 0,4 s, copie comprise.
- **Écarts** : CROW convertit lui-même les couleurs en BT.709 : laissée à Windows, la conversion change de norme avec la taille de l'image, et les petites zones sortaient fausses. Windows ne signale pas la fermeture d'une fenêtre filmée : CROW le vérifie à chaque image.
- **Reste à faire** : mémoire dix secondes après deux vidéos, fenêtres fermées : environ 200 Mo, dont 64 pour les fenêtres du sélecteur, gardées pour qu'il s'ouvre vite (mesure du 20/12/2026 ; les 350 à 430 Mo relevés avant venaient du programme d'essai, resté en rendu accéléré, et d'une mesure trop tôt) ; coupure en cours de vidéo (carte graphique réinitialisée, disque plein, écran débranché), codée, essayée en T-205 pour le disque seulement ; encodeurs Intel et AMD.

### [ ] T-202 — E-201 : filmer depuis le sélecteur
- **Objectif** : choisir, démarrer et arrêter une vidéo.
- **Exigences** : REC-01, REC-05, REC-07, REC-11, OVL-08.
- **Fichiers** : `src/Crow/Overlay/`, `src/Crow/App.xaml.cs`, `src/Crow/Shell/`.
- **Étapes** : choix Photo ou Vidéo dans la barre du sélecteur ; `Ctrl+Impr. écran` ; compte à rebours de 3 s ; barre avec durée et arrêt, en icônes, absente de la vidéo comme ses infobulles ; icône rouge ; réglages ; message final.
- **Résultat** : parcours complet essayé sur un bureau caché : renoncer, filmer 2 s et arrêter, dossier interdit ([image](maquettes/15-video-realisee.png)). Un clic sur une fenêtre la fait suivre ; une zone tracée reste en place. Les vidéos vont dans `Vidéos\CROW`.
- **Écarts** : le compte à rebours et une première barre, prévus en E-203, sont faits ici : sans eux, rien n'indiquerait le départ ni l'arrêt.
- **Reste à faire** : essai à l'écran ; un démarrage plus rapide, environ 0,8 s après le compte à rebours.

### [ ] T-203 — E-202 : son de l'ordinateur et du micro
- **Objectif** : entendre dans la vidéo ce que fait l'ordinateur, la voix, les deux ou rien.
- **Exigences** : REC-02, REC-04, REC-10, NFR-03, NFR-04.
- **Fichiers** : `src/Crow/Record/SoundSource.cs`, `SoundTrack.cs`, `Recorder.cs`, `VideoFile.cs`, `SoundTests.cs`, `LiveSoundTests.cs`.
- **Étapes** : capture par WASAPI ; placement d'après l'heure de chaque bloc ; mixage sur une piste AAC ; recopie des deux pistes ; choix dans le sélecteur (`S`, `C`) et les réglages ; périphérique absent, débranché, remplacé ou muet.
- **Vérification** : horloges fausses fabriquées ; bips joués dans une sortie audio inutilisée, à des heures connues, relus dans le fichier ; bruit du micro comparé à une seconde écoute.
- **Résultat** : dix minutes en 3440 × 1440 à 60 images/s, son compris : 36 302 images, aucune perdue ; processeur 0,3 %, mémoire 317 Mo ; bips à 0,1 ms de leur place du début à la fin ; vidéo finie en 6 s, copie comprise. Le son du micro BRIO relu dans la vidéo est identique à une écoute faite en parallèle, sans décalage. Périphérique introuvable : silence, vidéo de la bonne durée et message. Le micro est désactivé au départ ([image](maquettes/16-son-realise.png)).
- **Écarts** : le choix des sources, prévu en E-203, est fait ici.
- **Reste à faire** : essai à l'écran ; changement de périphérique par défaut en cours de vidéo, non essayé pour ne pas toucher aux réglages de Windows ; choix d'un micro précis, à décider.

### [ ] T-204 — E-203 : pause et cadre de la zone filmée
- **Objectif** : suspendre une vidéo sans la couper en deux, et voir ce qui est filmé.
- **Exigences** : REC-03, REC-07, OVL-08.
- **Fichiers** : `src/Crow/Record/RecordClock.cs`, `Recorder.cs`, `src/Crow/Overlay/RecordingFrame.cs`, `RecordingBar.cs`, `src/Crow/Shell/TrayIcon.cs`.
- **Étapes** : horloge commune à l'image et au son, pauses déduites ; bouton de la barre, menu et icône de pause ; pause au verrouillage de la session ; cadre ambre avant le départ et en pause, rouge pendant la vidéo.
- **Vérification** : bips joués à travers une pause et relus dans le fichier ; arrêt pendant une pause ; place du cadre au bord d'un écran et à cheval ; parcours complet sur un bureau caché.
- **Résultat** : après 2,6 s de pause, les bips joués pendant la pause manquent et les suivants sont à 0,1 ms de leur place ; la durée ne compte pas la pause. Les quatre bandes du cadre sont exclues de la capture, au-dessus des fenêtres et traversées par les clics ([image](maquettes/17-pause-cadre-realise.png)).
- **Écarts** : une fenêtre filmée est encadrée par Windows, en jaune, sans changement de couleur en pause ; ce cadre est absent de la vidéo.
- **Complément (0.5.3)** : `Ctrl+Maj+F8` met en pause et reprend ; modifiable dans les réglages, jamais affiché dans la vidéo.
- **Essai de bout en bout (0.5.3, bureau caché)** : vidéo lancée par la tuile de l'onglet Vidéos, puis par « Filmer » dans l'éditeur ; le raccourci fige la durée, puis la reprend ; 181 images, 3,02 s, 0 perdue à chaque fois.
- **Reste à faire** : essai à l'écran ; verrouillage de la session, non essayé.

### [ ] T-205 — E-204 : protection des vidéos
- **Objectif** : ne pas perdre une vidéo quand CROW, l'ordinateur ou le disque s'arrête.
- **Exigences** : REC-06.
- **Fichiers** : `src/Crow/Record/LostVideos.cs`, `Recorder.cs`, `VideoFile.cs`, `src/Crow/App.xaml.cs`, `LostVideoTests.cs`, `LiveLostVideoTests.cs`.
- **Étapes** : place libre contrôlée avant et pendant la vidéo, réserve de 500 Mo ; copie finale sous un nom provisoire ; reprise des `.part.mp4` au démarrage ; messages qui disent pourquoi la vidéo s'est arrêtée et ce qui reste à faire.
- **Vérification** : vidéos coupées à six endroits, fin tronquée ou remplie de zéros, avec et sans son ; processus tué pendant une vraie vidéo ; place libre simulée ; écriture refusée par un verrou sur le fichier, avec et sans place pour la copie ; parcours sur un bureau caché.
- **Résultat** : processus tué après 8,0 s en 3440 × 1440 à 60 images/s : 7,5 s récupérées en moins de 0,2 s. Écriture refusée : la vidéo est gardée, avec environ 0,6 s de moins que ce qui était filmé. Disque presque plein : arrêt en moins d'une seconde, vidéo complète.
- **Écarts** : Windows refuse de lire une vidéo dont la fin n'est que des zéros, cas typique d'une coupure de courant ; CROW coupe cette fin. Les vidéos sont reprises sans poser de question, contrairement aux captures.
- **Reste à faire** : vrai disque plein avec cette version, sur un petit volume virtuel (il faut l'accord de Windows) ; vraie coupure de courant, non essayée ; message vu à l'écran.

### [ ] T-206 — E-206 : aperçu, découpe et GIF
- **Objectif** : revoir une vidéo, en retirer le début, la fin ou un passage, l'enregistrer en MP4 ou en GIF.
- **Exigences** : REC-08, REC-09.
- **Fichiers** : `src/Crow/Record/VideoWindow.xaml`, `Timeline.cs`, `VideoPlayer.cs`, `VideoSession.cs`, `VideoCut.cs`, `VideoExport.cs`, `GifWriter.cs`, `App.xaml.cs`, `MainWindow.xaml` ; `VideoCutTests.cs`, `VideoExportTests.cs`.
- **Étapes** : fenêtre ouverte à la fin d'une vidéo, ou par « Ouvrir une vidéo » ; lecture qui saute les passages retirés ; poignées de début et de fin, sélection à la souris ou au clavier, annulation ; export à côté de l'original, avec avancement et annulation ; un export en cours se termine même fenêtre fermée.
- **Vérification** : images numérotées et bips relus après découpe, avec les deux encodeurs et deux cadences ; GIF relu par le décodeur de Windows ; image montrée comparée à l'image demandée ; fenêtre maniée sur un bureau caché.
- **Résultat** : chaque image gardée est à sa place, aucune en trop ; son à 0,04 ms de sa place ; original inchangé au bit près. Lecture d'une vidéo de 3440 × 1440 : 59 images/s, environ 1 % du processeur. Export de 353 images de cette taille : 1,4 s en MP4, 1,2 s en GIF ([image](maquettes/18-decoupe-realisee.png)).
- **Écarts** : la découpe réencode toute la vidéo, avec la qualité choisie dans les réglages : sans cela, elle ne pourrait commencer que toutes les 2 s. Le message « Vidéo enregistrée » ne s'affiche plus qu'en cas de problème, la fenêtre le remplace.
- **Reste à faire** : essai à l'écran, souris comprise ; mémoire : voir T-202.

### [ ] T-207 — E-206 : vidéos dans la fenêtre de CROW
- **Objectif** : filmer et retrouver ses vidéos sans passer par le raccourci ni par l'Explorateur.
- **Exigences** : REC-08 ; prolonge la fenêtre et l'historique livrés en M1.
- **Fichiers** : `MainWindow.xaml`, `HistoryView.xaml`, `RecentCaptures.cs`, `VideoPreview.cs`, `ClipboardWriter.cs`, `App.xaml.cs` ; `LibraryTests.cs`, `VideoExportTests.cs`.
- **Étapes** : tuile « Filmer », qui respecte le délai et devient « Arrêter la vidéo » ; vidéos mêlées aux captures par date, avec image, durée et taille ; ouvrir, copier le fichier, le glisser, voir son dossier, le mettre à la Corbeille.
- **Vérification** : tri et fichiers de travail écartés ; vignette comparée à la vidéo, vidéo abîmée ou absente ; parcours de la tuile à la fenêtre de découpe sur un bureau caché, première vidéo et dossier créé en route ; cinq thèmes, deux largeurs.
- **Résultat** : la vidéo paraît dans l'historique dès son arrêt ; une découpe se range à côté de l'originale, avec la mention « coupée » ([image](maquettes/19-videos-historique.png)).
- **Écarts** : largeur minimale de la fenêtre portée de 680 à 820, pour cinq tuiles lisibles. Les GIF ne figurent pas dans l'historique.
- **Reste à faire** : essai à l'écran, dont copier, glisser et supprimer.

### [ ] T-208 — E-205 : clics et raccourcis dans la vidéo
- **Objectif** : montrer une manipulation sans avoir à la raconter.
- **Exigences** : OVL-06, OVL-07.
- **Fichiers** : `src/Crow/Record/InputMarks.cs`, `MarkPainter.cs`, `Compositor.cs`, `Recorder.cs` ; `SelectionToolbar.xaml`, `SettingsWindow.xaml`, `Hotkey.cs` ; `InputMarksTests.cs`, `LiveRecordTests.cs`.
- **Étapes** : boutons Clics (`L`) et Raccourcis clavier (`K`) dans la barre du sélecteur en mode vidéo, et cases dans les réglages, inactifs par défaut ; halo autour du pointeur, disque au clic gauche, anneau au clic droit ou du milieu ; raccourci affiché en bas, avec le nombre de répétitions.
- **Vérification** : souris et clavier simulés : texte, `AltGr` et codes de caractères jamais lus ou montrés, pause, autre fenêtre, clic plus court qu'une image ; couleurs relues dans l'image ; vraie vidéo de l'écran principal avec clic et raccourci simulés.
- **Résultat** : 3440 × 1440 à 60 images/s, aucune image perdue, 0,2 % du processeur ([image](maquettes/20-clics-raccourcis.png)).
- **Écarts** : lecture de l'état des touches à chaque image au lieu de Raw Input : CROW ne reçoit ainsi aucune suite de frappes. Pas de mode montrant toutes les touches. Le pointeur est toujours filmé avec les clics. Noms des touches corrigés partout : `Ctrl+←` s'affichait « 4 (PAVE NUM.) ».
- **Reste à faire** : essai à l'écran avec une vraie souris, dont l'accord entre halo et pointeur en mouvement rapide ; comportement devant un programme administrateur.

### [ ] T-209 — E-205 : webcam dans la vidéo
- **Objectif** : montrer la personne qui explique, sans autre logiciel.
- **Exigences** : OVL-05.
- **Fichiers** : `src/Crow/Record/Webcam.cs`, `WebcamLook.cs`, `Compositor.cs`, `Recorder.cs` ; `src/Crow/Overlay/WebcamPreview.cs`, `RecordingBar.cs`, `SelectionToolbar.xaml` ; `SettingsWindow.xaml` ; `WebcamTests.cs`, `LiveRecordTests.cs`.
- **Étapes** : bouton Webcam (`W`) dans la barre du sélecteur en mode vidéo, inactif par défaut ; choix de la webcam, du coin, de la taille et de la forme dans les réglages ; aperçu à l'écran dès le compte à rebours, en miroir et absent de la vidéo ; avertissement si la webcam manque, sans arrêter la vidéo.
- **Vérification** : image simulée : place dans des zones de toutes proportions, recadrage sans déformation, arrondi et liseré relus dans l'image, perte et retour de la webcam ; vraie vidéo de l'écran principal.
- **Résultat** : avec une image simulée fixe, 3440 × 1440 à 60 images/s, aucune image perdue, 0,3 % du processeur ([image](maquettes/21-webcam.png)). Avec une BRIO : première image en 1,3 s, 1280 × 720, aucune image de la vidéo perdue, 0,5 % du processeur.
- **Cadence de la webcam** : 15 à 24 images/s au lieu de 30, quel que soit le codage demandé (YUY2, NV12, 30 ou 60 images/s). La BRIO allonge la pose quand la lumière manque ; compensation coupée, elle donne 30,0 images/s. CROW ne la coupe pas : l'image serait plus sombre, et le réglage appartient à la webcam, donc à tous les logiciels.
- **Reste à faire** : aspect de l'image d'une vraie webcam, jugé par une personne ; débranchement, webcam prise par un autre programme, accès refusé par Windows ; synchronisation de l'image et de la voix.

### [ ] T-210 — E-206 : export réglable d'une vidéo
- **Objectif** : choisir le format, le poids et la taille du fichier à partager, sans autre logiciel.
- **Exigences** : REC-12.
- **Fichiers** : `src/Crow/Record/VideoExportOptions.cs`, `ExportWindow.cs`, `ExportWindow.Logic.cs`, `Scaler.cs`, `VideoRules.cs`, `VideoExport.cs`, `VideoFile.cs`, `VideoWindow.Logic.cs`, `src/Crow/Shell/VideoSettings.cs` ; `src/Crow.Core/Record/VideoExport.cs`, `VideoFile.cs`, `Gst.cs` ; `src/Crow.Desktop/Record/ExportWindow.cs` ; `VideoExportOptionsTests.cs`, `ExportWindowTests.cs`, `VideoExportTests.cs`, `VideoTests.cs`, `FilmTests.cs`.
- **Étapes** : bouton « Exporter… » (`Ctrl+E`) dans la fenêtre de découpe ; H.264, HEVC, AV1, GIF ou son seul ; qualité constante, débit ou taille de fichier ; encodeur, taille d'image, cadence, son ; quatre réglages tout prêts ; taille prévue à chaque changement ; derniers réglages repris par « Enregistrer la découpe ».
- **Vérification** : chaque format relu (codec, dimensions, cadence, son, durée) avec les encodeurs NVIDIA et logiciels de Windows, et x264, x265 et SVT-AV1 dans le Linux virtuel ; taille prévue comparée au fichier ; réglages d'une ancienne version relus ; fenêtre pilotée sans être montrée, sur les deux systèmes.
- **Écarts** : pas de WebM, qui demanderait une bibliothèque de plus. Sous Windows, l'AV1 demande une carte graphique qui l'encode, et le son s'arrête à 192 kbit/s. Le bouton « Enregistrer en GIF » reste, avec ses trois tailles.
- **Reste à faire** : encodeurs Intel et AMD ; sous Linux, essai sur un vrai PC et encodeurs de carte graphique.

## M3 — Overlay et capture complète

| Épopée | Contenu | Exigences |
|---|---|---|
| E-301 | Captures épinglées | OVL-02 |
| E-302 | Dessin en direct, à l'écran puis en vidéo | OVL-03, OVL-04 |
| E-303 | Défilement automatique et manuel | CAP-12 |
| E-304 | Élément d'interface, fenêtre complète | CAP-11, CAP-17 |
| E-305 | Taille fixe, préréglages | CAP-15, CAP-16 |
| E-306 | OCR de zone, règle | CAP-18, CAP-19 |

### [ ] T-301 — E-301 : captures épinglées
- **Objectif** : garder une capture sous les yeux pendant que l'on travaille dessous.
- **Exigences** : OVL-02.
- **Fichiers** : `src/Crow/Overlay/PinWindow.cs`, `SelectionSession.cs`, `SelectionToolbar.xaml` ; `App.xaml.cs`, `EditorWindow.xaml`, `TrayIcon.cs`, `Hotkey.cs`, `Settings.cs` ; `PinTests.cs`, `HotkeyTests.cs`.
- **Étapes** : mode Épingler (`A`) du sélecteur, bouton (`Ctrl+E`) de l'éditeur ; zoom sous le pointeur, opacité de 20 à 100 %, déplacement, clavier et menu ; clics traversants, repris par `Ctrl+Maj+F9` (`Ctrl+Maj+Impr. écran` en 0.3.0, rendu depuis au dessin en direct) ou le menu de CROW ; projet gardé dans l'historique.
- **Vérification** : place et zoom calculés ; parcours sur un bureau caché avec une image fabriquée : place exacte, fenêtre réellement touchée par un clic avant, pendant et après le mode traversant, taille gardée au changement d'échelle, retour après un écran débranché, sélecteur au-dessus des épingles.
- **Résultat** : conforme ([image](maquettes/22-epingles.png)).
- **Choix** : une capture d'un écran entier est épinglée réduite, sinon elle cacherait tout. Le bord est ambre, blanc quand les clics passent. Les épingles restent dans les captures et les vidéos, et ne reviennent pas après un redémarrage de CROW.
- **Reste à faire** : essai à l'écran avec une vraie souris (déplacement, molette, double-clic), épingle sur des écrans d'échelles différentes, mémoire au repos avec une épingle.

### [ ] T-302 — E-302 : dessin en direct, à l'écran puis en vidéo
- **Objectif** : montrer quelque chose à l'écran sans passer par une capture.
- **Exigences** : OVL-03, OVL-04.
- **Fichiers** : `src/Crow/Overlay/DrawWindow.cs`, `DrawBar.cs` ; `App.xaml`, `App.xaml.cs`, `Foreground.cs`, `WindowSnapshot.cs`, `EditorCanvas.cs`, `TrayIcon.cs`, `Hotkey.cs`, `Settings.cs`, `Recorder.cs` ; `DrawTests.cs`, `HotkeyTests.cs`, `LiveRecordTests.cs`.
- **Étapes** : fenêtre transparente sur l'écran du pointeur, gestes et rendu de l'éditeur ; crayon, surligneur, flèche, ligne, rectangle, ellipse, étapes, gomme, six couleurs, trois épaisseurs, annulation ; `Ctrl+Maj+Impr. écran` ou le menu de CROW pour commencer, puis pour rendre la souris en gardant les traits ; `Échap` efface tout et rend la main.
- **Vérification** : parcours sur un bureau caché, sur un écran de 3440 × 1440 : fenêtre réellement touchée par un clic pendant le dessin, en mode traversant et après `Échap` ; barre absente des captures ; dessin jamais proposé comme fenêtre à capturer en mode traversant ; barre de la vidéo devant le dessin. Un mouvement se dessine en 1 ms, 10 ms pour un trait qui couvre tout l'écran (p95). Vidéo d'un écran : flèche retrouvée, constaté à l'écran le 20/12/2026 (critère de sortie M3). Vidéo d'une fenêtre : trait et surligneur commencés en cours de route, à leur place et à la bonne teinte, 181 images sans perte, puis disparus avec le dessin.
- **Résultat** : conforme ([image](maquettes/23-dessin-en-direct.png)).
- **Choix** : on dessine sur un écran à la fois, les autres restent libres. Une capture garde les traits et rend la souris. Rien n'est enregistré ; l'outil et les couleurs sont repris jusqu'à la fermeture de CROW. Pas de texte : l'éditeur le fait.
- **Reste à faire** : essai avec une vraie souris et un stylet.

### [ ] T-303 — E-303 : capture avec défilement
- **Objectif** : une page plus haute que l'écran, en une seule image.
- **Exigences** : CAP-12.
- **Fichiers** : `src/Crow/Capture/Stitcher.cs`, `ScrollCapture.cs`, `ScreenCapturer.cs` ; `src/Crow/Overlay/ScrollBar.cs`, `CaptureRequest.cs`, `SelectionSession.cs` ; `App.xaml.cs`, `MainWindow.xaml` ; `StitcherTests.cs`.
- **Étapes** : mode « Page qui défile » (`R`) du sélecteur et tuile de la fenêtre de CROW ; molette envoyée à la zone, attente de la fin de l'animation, raccord ligne à ligne ; en-tête et pied fixes gardés une fois ; barre avec la hauteur atteinte, terminer et abandonner.
- **Vérification** : pages fabriquées de plus de cinq hauteurs, avec en-tête, pied, barre de défilement, grands blancs, curseur qui clignote et animation : chaque ligne présente une fois, pour trois vitesses de molette ; raccord perdu : partie réussie gardée ; défilement à la main avec retour en arrière ; fenêtre qui ne bouge pas : main rendue.
- **Résultat** : conforme sur pages fabriquées.
- **Choix** : molette seule, sans `ScrollPattern` : une seule voie, valable partout. `Échap` et la touche de capture terminent en gardant l'image ; seul le bouton « Abandonner » la jette.
- **Reste à faire** : essai sur une vraie page web, car il faut piloter la vraie souris (critère de sortie M3).

### [x] T-304 — E-304 : élément d'interface et fenêtre complète
- **Objectif** : capturer exactement un bouton, un panneau ou une fenêtre recouverte.
- **Exigences** : CAP-11, CAP-17.
- **Fichiers** : `src/Crow/Capture/ElementFinder.cs`, `ScreenCapturer.cs` ; `SelectionSession.cs` ; `LiveRecordTests.cs`.
- **Étapes** : touche `I`, recherche hors du fil d'interface en 200 ms au plus, la fenêtre étant proposée d'ici là ; touche `F`, fenêtre prise seule par Windows.
- **Vérification** : bouton, panneau et fenêtre retrouvés au pixel près en 2 à 6 ms ; fenêtre dont un seul pixel est à l'écran prise en entier, couleur exacte, coins transparents.
- **Résultat** : conforme.
- **Choix** : en mode Zone, un clic garde l'image figée, menus compris ; seul le mode Fenêtre prend la fenêtre entière.

### [x] T-305 — E-305 : proportions et préréglages
- **Objectif** : refaire la même capture, à la même taille, d'une touche.
- **Exigences** : CAP-15, CAP-16.
- **Fichiers** : `src/Crow/Overlay/ZoneShape.cs`, `CaptureRequest.cs`, `SelectionCursor.cs`, `SelectionToolbar.xaml` ; `src/Crow/Shell/PresetsView.cs`, `Settings.cs`, `SettingsWindow.xaml`, `TrayIcon.cs` ; `SelectorTests.cs`.
- **Vérification** : proportions tenues dans les quatre sens sans quitter l'écran ; taille exacte arrêtée au bord ; préréglages relus du fichier, raccourcis décalés quand l'un d'eux est supprimé.
- **Résultat** : conforme ([image](maquettes/24-captures-completes.png)).
- **Choix** : cinq préréglages au plus. Les proportions ne durent que le temps d'une capture ; un préréglage les garde. Toute capture reste dans l'historique, même envoyée ailleurs.

### [x] T-306 — E-306 : texte et mesure
- **Objectif** : copier le texte d'une image, mesurer à l'écran.
- **Exigences** : CAP-18, CAP-19.
- **Fichiers** : `src/Crow/Capture/ScreenText.cs` ; `SelectionSession.cs`, `SelectionWindow.cs`, `ClipboardWriter.cs` ; `SelectorTests.cs`.
- **Étapes** : touche `X`, texte lu par Windows sur l'image agrandie deux fois, par bandes pour une longue page ; touche `G`, largeur, hauteur et diagonale, sans image.
- **Vérification** : quatre lignes d'une page de 5 000 pixels lues une fois, dans l'ordre, dont deux à la jonction des bandes ; mesure sur un bureau caché.
- **Résultat** : conforme. Le texte copié ne part pas dans le presse-papiers en ligne de Windows.

## M4 — Write complet

| Épopée | Contenu | Exigences |
|---|---|---|
| E-401 | Connecteurs, aimantation, canevas vierge | WRT-16, WRT-17, WRT-25 |
| E-402 | Calques | WRT-18 |
| E-403 | Tampons, loupe, projecteur | WRT-15 |
| E-404 | Taille, bordure, ombre, suppression d'une bande, ouverture depuis le presse-papiers | WRT-19, WRT-20, WRT-21 |
| E-405 | Styles et thèmes | WRT-22 |
| E-406 | Export WebP et PDF ; migration du format de projet | WRT-23 |

### [x] T-401 — E-401 : liens, aimantation, canevas vierge
- **Objectif** : dessiner un schéma qui se tient quand on le déplace.
- **Exigences** : WRT-16, WRT-17, WRT-25.
- **Fichiers** : `src/Crow/Write/Connectors.cs`, `Annotations.cs`, `History.cs`, `EditorSession.cs`, `EditorCanvas.cs` ; `MainWindow.xaml`, `App.xaml.cs` ; `ConnectorTests.cs`.
- **Étapes** : bout posé sur une forme : relié ; « Relier » (`Ctrl+L`) entre deux formes choisies ; repères d'alignement sur les bords et les milieux ; `Ctrl` maintenu suspend les deux ; canevas blanc par « Nouveau » (`Ctrl+N`).
- **Vérification** : schéma de cinq formes et quatre flèches, groupe déplacé : les huit bouts restent reliés et suivent à l'écran ; rotation, redimensionnement, suppression, annulation.
- **Résultat** : conforme ([image](maquettes/25-schemas-et-mise-en-forme.png)).
- **Choix** : une flèche vise le centre de la forme ; pas de points d'ancrage à choisir, ni de ligne coudée.

### [x] T-402 — E-402 : calques
- **Objectif** : retrouver et protéger chaque annotation d'une image chargée.
- **Exigences** : WRT-18.
- **Fichiers** : `src/Crow/Write/EditorWindow.Panels.cs`, `EditorSession.cs`, `DocumentRenderer.cs` ; `SchemaTests.cs`.
- **Vérification** : une annotation cachée est absente de la copie, des exports et de la vignette ; verrouillée, aucun geste ne l'atteint ; essai clavier et clair ou sombre sur un bureau caché.
- **Résultat** : conforme.
- **Choix** : un masque caché ne masque plus : il est montré barré dans la liste.

### [x] T-403 — E-403 : tampons, loupe, projecteur
- **Objectif** : attirer l'œil sans quitter CROW.
- **Exigences** : WRT-15.
- **Fichiers** : `src/Crow/Write/Annotations.cs`, `DocumentRenderer.cs`, `PixelEffects.cs`, `EditorWindow.xaml` ; `SchemaTests.cs`.
- **Vérification** : huit signes dessinés par CROW ; loupe posée sur un masque : aucun pixel caché n'y réapparaît ; projecteur à l'assombrissement réglable.
- **Résultat** : conforme.

### [x] T-404 — E-404 : taille, cadre, bande retirée, presse-papiers
- **Objectif** : mettre l'image en forme pour un document.
- **Exigences** : WRT-19, WRT-20, WRT-21.
- **Fichiers** : `src/Crow/Write/CrowDocument.cs`, `AnnotationEditing.cs`, `PatchMask.cs`, `PictureImport.cs`, `EditorWindow.Panels.cs` ; `SchemaTests.cs`.
- **Vérification** : bande retirée en lignes et en colonnes, sur une image tournée, avec des zones remplies ; taille finale égale à celle annoncée ; image collée devenue capture.
- **Résultat** : conforme.
- **Choix** : rien n'est perdu avant la purge ; une bande ne se recolle que par l'annulation.

### [x] T-405 — E-405 : thèmes
- **Objectif** : la même allure d'une capture à l'autre.
- **Exigences** : WRT-22.
- **Fichiers** : `src/Crow/Write/StyleTheme.cs`, `EditorWindow.Panels.cs`, `Settings.cs` ; `SchemaTests.cs`.
- **Vérification** : thème appliqué à la sélection, ou à tout, d'un seul geste annulable ; thèmes de l'utilisateur relus du fichier de réglages.
- **Résultat** : conforme. Dix thèmes personnels au plus.

### [x] T-406 — E-406 : exports et format
- **Objectif** : sortir en WebP et en PDF, rouvrir les anciens projets.
- **Exigences** : WRT-23.
- **Fichiers** : `src/Crow/Write/ImageExporter.cs`, `DocumentJson.cs` ; `SchemaTests.cs`, `DocumentJsonTests.cs`.
- **Vérification** : WebP relu au pixel près ; PDF d'une page à la taille de l'image ; projet au format 1 relu sans perte et réécrit au format 1 s'il n'utilise rien de récent.
- **Résultat** : conforme. Le schéma d'essai sort en PNG, JPG, WebP et PDF.
- **Choix** : WebP sans perte, refusé au-delà de 16 383 pixels par côté, limite du format.

## M5 — Bibliothèque et automatisation

| Épopée | Contenu | Exigences |
|---|---|---|
| E-501 | Recherche, étiquettes, texte des captures | LIB-04, LIB-05 |
| E-502 | Capture d'étapes et guides | CAP-20 |
| E-503 | Recapture et modèles | CAP-21, WRT-26 |
| E-504 | Détection des données sensibles | WRT-24 |
| E-505 | Ligne de commande | TRG-07 |

### [x] T-501 — E-501 : recherche et étiquettes
- **Objectif** : retrouver une capture ancienne par un mot qu'elle contient.
- **Exigences** : LIB-04, LIB-05.
- **Fichiers** : `src/Crow/Library/CaptureIndex.cs`, `TagsDialog.cs`, `HistoryView.xaml` ; `MainWindow.xaml`, `SettingsWindow.xaml`, `App.xaml.cs` ; `CaptureIndexTests.cs`.
- **Étapes** : champ de recherche (`Ctrl+F`) au-dessus de l'historique, sans accents ni majuscules, tous les mots à la fois ; étiquettes par clic droit ; textes lus en arrière-plan.
- **Vérification** : mot unique trouvé parmi 1 000 captures en moins de 3 s, index relu du disque compris ; seules les captures nouvelles ou modifiées sont relues ; index abîmé refait ; texte masqué absent ; lecture refusée : textes effacés du disque.
- **Résultat** : conforme ([image](maquettes/26-bibliotheque-et-guides.png)).

### [ ] T-502 — E-502 : guide d'étapes
- **Objectif** : documenter une manipulation en la faisant.
- **Exigences** : CAP-20.
- **Fichiers** : `src/Crow/Capture/StepRecorder.cs`, `ElementFinder.cs` ; `src/Crow/Library/Guides.cs`, `GuideWindow.cs` ; `src/Crow/Overlay/StepBar.cs` ; `AutomationTests.cs`.
- **Étapes** : « Nouveau », « Guide d'étapes » ; une capture par clic, clic entouré, texte tiré du nom du bouton ; barre avec le nombre d'étapes, retirer la dernière, terminer ; titre, textes, ordre ; export HTML ou Markdown ; reprise d'un guide.
- **Vérification** : guide de huit étapes exporté ; textes piégés échappés ; fenêtre d'une autre application reconnue sur un bureau caché, bouton nommé, clic dans CROW ignoré ; ordre et titre relus des fichiers.
- **Résultat** : conforme, clics simulés.
- **Reste à faire** : essai avec une vraie souris dans une application courante, menus compris.

### [ ] T-503 — E-503 : reprise d'une image et assemblage
- **Objectif** : mettre une documentation à jour sans tout redessiner ; réunir plusieurs captures.
- **Exigences** : CAP-21, WRT-26.
- **Fichiers** : `src/Crow/Write/AnnotationEditing.cs`, `Templates.cs`, `TemplateWindow.cs`, `EditorWindow.xaml.cs` ; `App.xaml.cs` ; `AutomationTests.cs`.
- **Vérification** : image de même taille : annotations, cadre et bandes gardés ; plus petite : annotations ramenées à l'intérieur ; cinq modèles, images jamais agrandies, jamais superposées ; projet assemblé relu du fichier.
- **Résultat** : conforme.
- **Choix** : les captures sont assemblées aplaties : ce qu'un masque cache reste dans la capture d'origine.
- **Reste à faire** : reprise avec le vrai sélecteur.

### [x] T-504 — E-504 : données sensibles
- **Objectif** : ne pas oublier un numéro avant de partager.
- **Exigences** : WRT-24.
- **Fichiers** : `src/Crow/Write/SensitiveText.cs`, `EditorWindow.xaml.cs` ; `AutomationTests.cs`.
- **Vérification** : douze formes reconnues, cinq textes ordinaires laissés ; sur une fiche fabriquée lue par Windows, cinq données sur six masquées. La sixième, une carte `4111 1111 1111 1111`, n'est pas lue du tout par Windows.
- **Résultat** : conforme à l'exigence, qui n'est pas une garantie ; l'interface le dit à chaque fois.

### [x] T-505 — E-505 : ligne de commande
- **Objectif** : capturer depuis un script.
- **Exigences** : TRG-07.
- **Fichiers** : `src/Crow/Shell/CommandLine.cs`, `OpenRequests.cs`, `App.xaml.cs` ; `AutomationTests.cs`.
- **Vérification** : aide et refus essayés avec le vrai programme (codes 0 et 2) ; arguments contrôlés des deux côtés du canal.
- **Résultat** : conforme.
- **Choix** : le code de sortie dit que l'ordre est transmis, pas que l'image est prise. Pas de vidéo en ligne de commande.

### [ ] T-506 — Images et vidéos en deux onglets
- **Objectif** : photographier et filmer avec les mêmes gestes, sans mélanger les deux.
- **Exigences** : aucune nouvelle ; demande du 20/12/2026.
- **Étapes** : deux onglets dans la barre de titre ; tuiles communes, « Page qui défile » pour les images seulement ; options de la vidéo, les mêmes que dans le sélecteur ; historique, recherche, compteur et dossier propres à l'onglet ; bouton « Filmer » dans l'éditeur.
- **Fichiers** : `src/Crow/Shell/MainWindow.xaml(.cs)`, `Theme.cs`, `Settings.cs` ; `Library/HistoryView.xaml(.cs)` ; `Write/EditorWindow.xaml(.cs)` ; `App.xaml.cs` ; `LibraryTests.cs`, `SettingsTests.cs`.
- **Vérification** : tri et recherche par onglet, onglet retenu (tests) ; sur un bureau caché, demande faite par chaque tuile dans chaque onglet, boutons de Windows et zone de déplacement retrouvés par Windows à leur place, onglets lus comme tels, cinq thèmes, fenêtre agrandie.
- **Résultat** : conforme sur le bureau caché. Planche : `docs/maquettes/27-onglets.png`.
- **Choix** : `WindowChrome` de WPF, qui laisse à Windows ses boutons, le déplacement et l'ancrage. « Copier dès la capture » et « Nouveau » ne concernent que les images. Afficher l'onglet n'allume ni la webcam ni le micro.
- **Retour de l'utilisateur (20/12/2026)** : onglets et bouton « Filmer » confirmés bons. Aucune vidéo de la 0.5.2 n'était alors au journal ni dans le dossier : à recouper avec la prochaine vidéo.
- **Correction (0.5.4)** : largeur la plus petite ramenée de 1 000 à 960, celle d'un écran 1920 × 1080 à 200 % ; les autres fenêtres se réduisent à leur écran (`Foreground.Fit`).
- **Reste à faire** : essai sur le vrai bureau : ancrage par `Win` + flèches et par le bouton « Agrandir », contraste élevé.

### [x] T-507 — Mise à jour depuis GitHub
- **Objectif** : passer à la version suivante sans aller chercher l'installeur (TRG-09).
- **Fichiers** : `Shell/Updates.cs`, `Shell/SettingsWindow.Updates.cs`, `App.Updates.cs`, `installer/crow.iss`.
- **Choix** : vérification au lancement coupée au départ ; une réponse de GitHub par jour au plus ; rien d'affiché en cas d'échec au lancement. Refus pendant une vidéo, filmée ou exportée.
- **Vérification** : Crow.Tests : 24 tests de `UpdateTests` (faux serveur HTTP). Bac à sable Windows, contrôle de compte allumé, CROW sans droits administrateur. Vrai GitHub : 0.5.4 d'essai trouve et installe la 0.5.6 publiée, réglages gardés ; vérification coupée, aucune connexion relevée en 40 s ; connexion coupée en plein téléchargement, et demande d'autorisation fermée sans accord : message, CROW reste ouvert en 0.5.4. Faux GitHub dans la VM : 0.5.7 → 0.5.8 avec CROW ouvert, rouvert sans droits administrateur, relais actif, réglages, captures et lancement avec Windows gardés ; empreinte fausse et envoi coupé à la moitié refusés ; installation interrompue en route : CROW revient. Non automatisé : le clic sur « Non » (Windows protège la demande contre les programmes).

## M6 — Linux

macOS, prévu au départ, est écarté le 20/12/2026 : sans Mac, ni sa capture ni sa vidéo ne peuvent être écrites et essayées. Ce qui le concernait a été retiré du code ; les tâches déjà faites gardent leur compte rendu d'origine.

Lots : ROADMAP, M6. Un lot ne commence que si le précédent est accepté. Tests sans fenêtre visible, sans son, sans souris ni clavier pilotés ; images et sons fabriqués.

### [x] T-601 — Lot 0 : étude et prototypes
- **Objectif** : savoir si le portage est possible, à quel prix et avec quelles pertes, sans toucher à `src/`.
- **Fichiers** : `spikes/Skia`, `spikes/SkiaReference`, `spikes/Avalonia` ; les cinq documents.
- **Vérification** : quinze projets `.crow` dessinés par WPF puis par SkiaSharp ; sélecteur Avalonia à 100, 150 et 200 % ; compilation pour Linux et macOS ; suite Windows.
- **Résultat** : 14 scènes sur 15 dans la tolérance, masques identiques ; sélecteur conforme aux trois échelles ; suite inchangée. Planche : `docs/maquettes/28-portage.png`.
- **Limites** : rien n'a été exécuté sur un Mac ni sous Linux.

### [x] T-602 — Lot 1 : `Crow.Core`
- **Objectif** : un seul modèle, un seul format et un rendu commun, sans changer la version Windows.
- **Fichiers** : `src/Crow.Core`, `src/Crow`, `tests/Crow.Core.Tests`.
- **Choix** : au lieu de déplacer le modèle et d'écrire un second rendu, `Crow.Core` compile les mêmes fichiers sur une couche qui remplace les types de WPF (ARCH § 18.5). Rien n'est en double, et les tests existants jugent la couche.
- **Vérification** : suite Windows inchangée ; 245 tests passent aussi sur `Crow.Core`. Les onze scènes de référence restent dans la tolérance de l'ARCH § 18.4 ; les masques sont contrôlés dans tous les exports.
- **Défauts trouvés et corrigés dans la couche** : pointe très aiguë supprimée par Skia, hauteur d'un texte vide, arrondi de l'opacité dans les PNG.
- **Sous Linux virtuel** (Ubuntu 24.04 dans WSL, pendant le lot 3) : 250 tests passent. Police Selawik embarquée à la place de Segoe UI ; cinq scènes avec texte ont leur propre référence.
- **Limites** : compilé pour macOS, jamais exécuté. Restent propres à Windows : presse-papiers et relecture d'un PDF. Temps de rendu non mesurés.

### [x] T-603 — Lot 2 : éditeur, historique et exports
- **Objectif** : annoter et retrouver ses captures avec les gestes de Windows.
- **Fichiers** : `src/Crow.Desktop`, `tests/Crow.Desktop.Tests` ; parts communes sorties de `EditorWindow`, `EditorCanvas`, `HistoryView`, `ToolGroup`, `SelectionMarks` et `Settings`.
- **Étapes** : mettre en commun ce qui ne touche à aucun bouton ; écrire les fenêtres en C# avec Avalonia ; essayer sans écran.
- **Vérification** : 32 tests sans écran. Dessin, texte, masque, recadrage, calques, couleurs, copier et coller, zoom net à 100, 150 et 200 %, fenêtre de 640 à 1 800 pixels, historique et recherche, étiquettes, corbeille de Linux, nom de chaque bouton, contraste des textes d'au moins 4,5. Planche : `docs/maquettes/29-portage-editeur.png`.
- **Défauts trouvés et corrigés** : image copiée libérée avant le collage ; textes blancs sur l'ambre.
- **Absents exprès** : capturer, filmer, épingler, reprendre l'image, données sensibles, fenêtre des réglages. Ils viennent avec leur lot. Une vidéo s'ouvre dans le lecteur du système.
- **Sous Linux virtuel** : les mêmes tests passent ; le vrai programme copie une image dans le presse-papiers de l'écran virtuel.
- **Limites** : jamais exécuté sur un Mac ni sur un vrai bureau Linux. Corbeille de macOS, glisser vers une autre application, fenêtres d'ouverture et d'enregistrement, lecteurs d'écran : non essayés.

### [ ] T-604 — Lot 3 : capture
- **Objectif** : zone, fenêtre, écran, tous les écrans, dernière zone, mesure, délai et pointeur, avec les gestes de Windows.
- **Fichiers** : `src/Crow.Desktop/Capture`, `src/Crow.Desktop/Overlay`, `App.cs`, `HomeWindow.cs` ; parts communes sorties de `Settings`, `CaptureRequest` et `SelectionMarks`.
- [x] Linux X11 : image, écrans, fenêtres avec leur cadre, pointeur, sélecteur, tuiles, bouton de l'éditeur.
- [x] Wayland : image par le portail du bureau.
- [ ] Vrai bureau Linux.
- **Vérification** : 13 tests sans écran. Vrai programme dans un Linux virtuel à deux écrans, à 100 et 150 % : six sortes de capture sans un pixel d'écart avec l'écran. GNOME 46 et Sway sans écran : zone à cheval sur deux écrans, autorisation refusée puis donnée. Planche : `docs/maquettes/30-portage-capture.png`.
- **Défauts trouvés et corrigés** : sélecteur décalé sous la barre de GNOME ; mauvais écran montré sous Sway ; page qui défile coupée après un grand blanc quand elle a un pied fixe (aussi sous Windows).
- **Non essayés** : KDE, vrai matériel, écrans de tailles différentes sous Wayland, carte graphique, lecteurs d'écran.

### [ ] T-605 — Lot 4 : raccourcis, notification, démarrage, épingles, dessin
- **Objectif** : CROW reste à portée de main sous Linux comme sous Windows.
- **Fichiers** : `src/Crow.Desktop/Trigger`, `Overlay/PinWindow.cs`, `Overlay/DrawWindow.cs`, `Tray.cs`, `Startup.cs`, `SettingsWindow.cs`, `App.cs` ; parts communes `HotkeySettings.cs`, `PinWindow.Logic.cs`, `DrawWindow.Logic.cs`, `Keys.cs`.
- [x] Raccourcis X11, avec accord avant de prendre Impr. écran et repli si le bureau la garde.
- [x] Icône de notification et son menu, messages du bureau, lancement à l'ouverture de session, une seule instance.
- [x] Épingles : zoom, opacité, clic traversant, bouton de l'éditeur, touche `A` du sélecteur.
- [x] Dessin en direct ; sur l'image figée quand le bureau ne sait pas montrer une fenêtre transparente.
- [x] Réglages. Ordres `--capture`, `--draw`, `--pins`, `--show`.
- [ ] Portail de raccourcis de Wayland : il faut GNOME 48 ou KDE.
- [ ] Vrai bureau Linux, KDE.
- **Vérification** : 20 tests sans écran de plus. Vrai programme en Linux virtuel, avec et sans transparence : raccourcis, refus d'une touche déjà prise, clics comptés dans la fenêtre du dessous, menu de l'icône choisi ligne par ligne sur un bureau simulé, arrêt brutal. GNOME 46 et Sway sans écran. Planche : `docs/maquettes/31-portage-epingles-dessin.png`.
- **Défauts trouvés et corrigés** : souris bloquée après un clic très bref sur une épingle ; menu des captures récentes en retard ; écran noir pendant le dessin sous Sway ; aucun raccourci de capture si le bureau garde Impr. écran.

### [ ] T-606 — Lot 5 : vidéo, son, webcam
- **Objectif** : filmer sous Linux avec les mêmes gestes que sous Windows.
- **Fichiers** : `src/Crow.Core/Record`, `src/Crow.Desktop/App.Film.cs`, `Capture/X11.Film.cs`, `Capture/Portal.cs`, `Overlay/RecordingBar.cs`, `Record/VideoWindow.cs` ; parts communes `Recording.cs`, `VideoRules.cs`, `VideoWindow.Logic.cs`, `WebcamLayer.cs`, `App.Videos.cs`, `VideoSettings.cs`.
- [x] Zone, fenêtre, écran, tous les écrans ; compte à rebours, barre, cadre, pause, raccourcis.
- [x] Son de l'ordinateur et micro, webcam, clics et touches (X11).
- [x] Reprise après un arrêt brutal, disque presque plein, pause au verrouillage de la session.
- [x] Découpe, GIF, onglet Vidéos, vignettes, réglages. Ordres `--record` et `--pause`.
- [ ] Vrai bureau Linux : encodeur de la carte graphique, vrai micro, vraie webcam, KDE, Sway.
- **Vérification** : 36 tests de plus, dont 31 pour le moteur vidéo, lancés dans le Linux virtuel avec des images et des sons fabriqués. Vrai programme en Linux virtuel, avec un son joué dans une sortie virtuelle : zone, fenêtre recouverte, déplacée, agrandie puis fermée, plein écran, verrouillage, arrêt brutal, disque plein, changement de sortie ; sous GNOME 46, par le vrai portail. Mesures : ARCH § 18.8. Planche : `docs/maquettes/32-portage-video.png`.
- **Défauts trouvés et corrigés** : son en retard de 21 ms ; jusqu'à 2 s perdues après un arrêt brutal ; fenêtre filmée dans un grand cadre noir sous GNOME ; départ retardé par l'essai des encodeurs ; `Ctrl+Tab` sans effet dans la fenêtre de CROW ; copie finale bloquée, et vidéo plus rapide que la réalité, quand l'ordinateur ne suit pas.

### [ ] T-607 — Lot 6 : texte, données sensibles, défilement, guides, préréglages
- **Objectif** : les outils de capture de Windows sous Linux.
- **Fichiers** : `src/Crow.Desktop/App.Tools.cs`, `Capture/X11.Steps.cs`, `Capture/Accessible.cs`, `Overlay/CaptureBar.cs`, `GuideWindow.cs`, `TemplateWindow.cs`, `src/Crow.Core/Capture/ScreenText.Tesseract.cs` ; parts communes `ScreenText.cs`, `StepRecorder.cs`, `GuideWindow.Logic.cs`, `TemplateWindow.Logic.cs`, `Stitcher.cs`, `ScrollCapture.cs`.
- [x] Texte d'une zone copié, lecture des captures, données sensibles masquées d'un clic (Tesseract).
- [x] Page qui défile : CROW fait défiler sous X11, l'utilisateur sous Wayland.
- [x] Guide d'étapes et élément d'interface sous X11 ; reprise d'une image sous ses annotations.
- [x] Préréglages : réglages, icône de notification, `crow --preset`. Accueil : bouton « Nouveau ».
- [ ] Vrai bureau Linux, KDE.
- **Vérification** : 15 essais de plus, dont 11 de l'interface sans écran et une vraie lecture par Tesseract. Vrai programme en Linux virtuel, avec et sans compositeur : page de 120 lignes assemblée au pixel près (même image dans les deux cas), tout l'écran avec la barre effacée, adresse lue puis collée, guide de 4 étapes nommées (bouton, menu, élément de menu), élément « Enregistrer » pris seul ; sous GNOME 46, défilement à la main et refus sans place. Planche : `docs/maquettes/33-portage-outils.png`.
- **Défauts trouvés et corrigés** : en prenant tout l'écran sur une fenêtre aux lignes semblables, la page était mal assemblée (aussi sous Windows) ; sous Wayland, le refus faute de place venait après la question du bureau.

### [x] T-608 — Lot 7 : paquets
- **Objectif** : installer CROW sous Linux comme un logiciel ordinaire.
- **Fichiers** : `installer/linux/` (`build.sh`, `appimage.sh`, `AppRun`, `control`, `crow.desktop`, `crow.xml`, `copyright`, `THIRD-PARTY-NOTICES.txt`), `.gitattributes`.
- [x] Paquet `.deb` pour Debian et Ubuntu : CROW et .NET dans `/usr/lib/crow`, commande `crow`, menu, icônes, type de fichier `.crow`. GStreamer et Tesseract recommandés, pas imposés.
- [x] AppImage pour les autres distributions, avec les mêmes fichiers ; `appimagetool` et le runtime du projet AppImage sont donnés par leurs chemins.
- [x] Recette sur un vrai PC : [RECETTE-LINUX](RECETTE-LINUX.md), 21 essais, et `installer/linux/diagnostic.sh`, qui relève le système, ce qui manque à CROW et les mesures au repos, sans rien modifier ni envoyer.
- **Vérification** : lintian ; dans un Ubuntu 24.04 minimal à part, installation par `apt` sans les paquets recommandés (28 paquets tirés, aucune bibliothèque manquante), `crow --help`, fenêtre ouverte dans un écran virtuel, second lancement passé au premier, `.crow` associé à CROW, désinstallation sans reste. Noms des paquets recommandés vérifiés dans Ubuntu 24.04. AppImage dans le même Ubuntu : sans `fusermount`, repli tout seul sur l'image extraite ; avec `fuse3`, montée puis démontée à la fermeture, `APPIMAGE` posée pour le lancement à l'ouverture de session.
- **Défauts trouvés et corrigés** : sur un compte neuf, sans `~/.local/share`, CROW plantait au démarrage et aurait rangé ses réglages et sa corbeille dans le dossier courant. Quand le système ne permet plus de surveiller un dossier de plus (limite `inotify`), CROW plantait aussi : il démarre désormais, et le note au journal.

### [x] T-609 — Mise à jour sous Linux
- **Objectif** : la mise à jour depuis GitHub de la version 0.5.7 (T-507, TRG-09), aussi sous Linux.
- **Fichiers** : `Shell/Updates.cs`, désormais compilé dans `Crow.Core` ; `Crow.Desktop/App.Updates.cs`, `Crow.Desktop/SettingsWindow.Updates.cs`.
- **Choix** : mêmes boutons et même case que sous Windows, vérification au lancement coupée au départ. AppImage : téléchargée à côté de l'ancienne, empreinte contrôlée, puis mise à sa place par un renommage ; CROW se ferme et la rouvre. Paquet `.deb` : la nouvelle version est annoncée, à installer à la main, car remplacer un paquet demande le mot de passe administrateur. Refus pendant une vidéo.
- **Vérification** : Crow.Core.Tests sous Linux, Crow.Tests sous Windows : nom de l'AppImage reconnu ; fichier abîmé refusé, ancienne AppImage intacte ; fichier remplacé, exécutable, rien laissé à côté. Réglages dans Avalonia.Headless : version annoncée, consigne du paquet, bouton d'installation absent sans AppImage. Relance dans WSL : le nouveau programme démarre dès l'arrêt de l'ancien, pas avant.
- **Limites** : jamais essayée de bout en bout, faute de version plus récente publiée avec son AppImage. Il faut joindre `CROW-numéro-x86_64.AppImage` à chaque version publiée sur GitHub ; à essayer sur un vrai PC (RECETTE-LINUX, L-21).
