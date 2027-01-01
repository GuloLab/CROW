# CROW — Audit : faut-il passer à Rust ?

Audit du 01/01/2027 sur le commit `91772ad` (version 0.5.10), en lecture seule. Ni CROW, ni les essais, ni un compilateur Rust n'ont été lancés. Les numéros de ligne sont ceux de ce commit.

**Origine des faits** : [CODE] lu dans le dépôt ; [DOC] écrit dans `docs/` ; [MESURE] relevé pendant l'audit ; [WEB] lu en ligne le 01/01/2027 ; [HYPOTHÈSE] avis, non vérifié. « À mesurer » : aucun chiffre n'existe.

## 1. Verdict

**Rester en C#, et corriger ce qui suit (scénario A). Ne rien écrire en Rust.** Essayer ensuite, par un prototype court, une seule interface Avalonia pour les deux systèmes (scénario B).

1. **Aucun problème prouvé n'exige Rust.** Chacun a une correction en C#, le plus souvent de quelques lignes (§ 2 et 6).
2. **Les seuils sont déjà tenus** : sélecteur en 151 ms pour 200 permis, 97 Mo au repos pour 150, aucune image perdue sur 36 000 [DOC ARCHITECTURE § 10, SPIKES P-05].
3. **Le vrai coût est l'interface écrite deux fois**, environ 6 570 lignes en WPF et 5 370 en Avalonia. Rust obligerait à l'écrire une troisième fois.

**Confiance** : élevée contre une réécriture complète, moyenne sur le passage à Avalonia, qui dépend de mesures à faire.
**Ce qui changerait l'avis** : une perte d'images due au ramasse-miettes après la correction O-01, l'abandon d'une bibliothèque d'accès à Windows, ou l'échec du prototype P-1 joint à un besoin que WPF ne couvre plus.

## 2. Problèmes prouvés

| Problème | Preuve | Gravité | Solution C# la moins chère | Rust aiderait-il ? |
|---|---|---|---|---|
| Interface écrite deux fois | 9 des 19 commits qui touchent au code depuis l'arrivée de Linux modifient les deux versions [MESURE, historique Git] | Forte, durable | Partager davantage de `*.Logic.cs`, puis scénario B | Non : une interface de plus à écrire |
| Ressource native oubliée | Fuite de 160 Mo par réglage changé, corrigée par `5aca485` ; chaîne GStreamer non libérée si elle ne démarre pas [CODE Gst.cs:73] | Moyenne | Libérer avant de lever l'erreur | **Oui** : `Drop` évite ce type d'oubli |
| Mémoire retenue par WPF | Environ 280 Mo rendus par des contournements, dont un nettoyage forcé [DOC ARCHITECTURE § 10 ; CODE App.xaml.cs:672] | Contenue | Déjà fait : 471 → 97 Mo | C'est quitter WPF qui aide, pas le langage |
| Nettoyage forcé pendant une vidéo | `FreeImages` ne vérifie pas si CROW filme [CODE App.xaml.cs:672] | À mesurer | Une condition (O-01) | Oui, mais une ligne suffit |
| Interop écrite à la main | 95 déclarations sous Linux, 7 sous Windows ; positions mémoire de GStreamer calculées à la main [CODE Gst.cs, X11*.cs] | Moyenne | Envelopper dans des `SafeHandle` | Oui : bibliothèques typées existantes |
| Taille | 216 Mio installés, installeur de 63,5 Mo [MESURE] | Faible | O-07 : environ 5 Mio de moins à télécharger | Oui, gain non chiffré |

**Écartés, faute de preuve** : plantages dus à l'interop de l'application (le seul trouvé, `91772ad`, touche les essais), lenteur générale, pauses du ramasse-miettes en vidéo, processeur au repos (0,001 % [DOC SPIKES T-118]).

## 3. Cartographie des modules

Lignes totales, vides et XAML compris. Difficulté : effort d'un portage en Rust à fonctions égales, selon l'échelle S à XL de la ROADMAP [HYPOTHÈSE].

| Module | Rôle | Lignes | Lié à | Essais | Équivalent Rust | Difficulté | Risque principal |
|---|---|---|---|---|---|---|---|
| Capture | Figer écrans et fenêtres, défilement, texte | 1 213 | WGC, D3D11, OCR, UI Automation ; WPF pour les images | Bons, sauf `ElementFinder` ; capture réelle à la main | `windows`, `windows-capture`, `uiautomation` | M | HDR, écrans mélangés |
| Trigger | Raccourcis et `Impr. écran` | 368 | Hook clavier, `RegisterHotKey` | Règles seulement | `windows` | S | Hook retiré par Windows |
| Overlay | Sélecteur, épingles, barres, dessin | 1 946 | WPF, très fort | Partiels | Aucun direct | L | Délai, échelles, clics traversants |
| Record | Vidéo, son, webcam, export | 3 833 | D3D11, Media Foundation, WASAPI | Bons ; matériel à la main | `windows`, `wasapi` | L | Réglages trouvés par mesure |
| Write | Document, rendu, éditeur | 4 889 | WPF ; 2 816 lignes communes | Très bons sur le modèle, aucun sur la fenêtre WPF | `skia-safe`, `parley` | XL | Texte, masques, fluidité |
| Library | `.crow`, index, historique | 1 433 | WPF pour l'historique | Bons | `zip`, `serde_json` | M | Compatibilité des fichiers |
| Shell et racine | Démarrage, réglages, icône, mise à jour | 3 078 | WPF, registre, canal nommé | Partiels | `windows`, interface | L | Mise à jour des versions installées |
| Relay | `Impr. écran` devant un programme administrateur | 45 + 153 partagées | Hook clavier | Règles partagées | `windows` | S | Sécurité, sans gain |
| Crow.Core | Code commun compilé sans WPF | 1 835 hors lignes vides | SkiaSharp, HarfBuzz, GStreamer | 20, plus 25 fichiers rejoués | `skia-safe`, `gstreamer` | L | Rendu identique |
| Crow.Desktop | Interface et capture de Linux | 5 929 hors lignes vides | Avalonia, X11, D-Bus | 65, sans écran | `x11rb`, `ashpd`, interface | XL | Portails, bureaux réels |

- **Déjà commun** : 65 fichiers, 6 571 lignes non vides sur 14 037 de C# dans `src/Crow` [MESURE].
- **Essais** : 421 méthodes, dont 23 qui utilisent le vrai matériel [MESURE].
- **Relay** : il partage `PrintScreenHook` avec CROW et tient déjà en 1,65 Mo de code natif. En Rust, la règle du clavier serait écrite deux fois.

## 4. Points durs et bibliothèques Rust

### 4.1 Verdict par point

| Point dur | Verdict | Fait |
|---|---|---|
| WGC, HDR, exclusion des fenêtres | Mûr | `windows` couvre WGC ; `windows-capture` propose `Rgba16F`, bordure et cadence [WEB, sources 2.1.0] |
| Hook clavier, relais | Mûr | Mêmes appels Win32 |
| Media Foundation, MP4 fragmenté, son | Possible avec réserves | Media Foundation est dans `windows`, mais le MP4 fragmenté et la correction de dérive seraient à récrire et à remesurer |
| OCR, UI Automation | Mûr | `Media_Ocr` dans `windows` ; `uiautomation` sait partir d'une fenêtre, comme `ElementFinder` |
| Sélecteur sur plusieurs écrans, clics traversants | Possible avec réserves | Dépend de la bibliothèque d'interface (§ 4.2) |
| Rendu et texte | Possible avec réserves | `skia-safe` donne le moteur de SkiaSharp ; P-07 montre qu'un italique suffit à dépasser la tolérance |
| Édition de texte, accessibilité, contraste élevé | Possible avec réserves | Le plus incertain, selon la bibliothèque |
| X11, portails, PipeWire, GStreamer | Mûr | `x11rb`, `ashpd`, `pipewire`, `gstreamer`, tous publiés depuis juillet 2026 |

Aucun point n'est bloquant à lui seul. L'interface réunit presque toutes les réserves.

### 4.2 Interface

| Besoin de CROW | Slint 1.19.1 | egui 0.38.1 | iced 0.14.0 | GPUI 0.3.0 |
|---|---|---|---|---|
| Clics traversants | Par la fenêtre winit, fonction marquée `unstable` | Oui, `with_mouse_passthrough` | Oui, `enable_mouse_passthrough` | Non trouvé |
| Toujours au-dessus | Oui | Oui | Oui | Fenêtre `PopUp` |
| Lecteur d'écran | AccessKit | AccessKit | **Absent** ; [demande #552](https://github.com/iced-rs/iced/issues/552) ouverte | AccessKit |
| Stabilité annoncée | Version 1.x | Prévient que les mises à jour cassent | Avant 1.0 | Prévient de changements cassants |
| Aspect natif | Style Fluent fourni | Dit ne pas viser l'aspect natif | Non évalué | Non évalué |
| Licence | GPL-3.0, ou [gratuite pour un programme de bureau](https://github.com/slint-ui/slint/blob/master/LICENSES/LicenseRef-Slint-Royalty-free-2.0.md) avec mention de Slint | MIT ou Apache 2.0 | MIT | Apache 2.0 |

Lu dans les sources publiées sur crates.io [WEB]. **Slint serait le premier choix.** Restent non vérifiés : son délai d'ouverture sur trois écrans, le contraste élevé de Windows, le texte mis en forme et 100 annotations en 16 ms. iced ferait perdre le lecteur d'écran.

### 4.3 Autres crates

| Crate | Version | Publiée le | Licence |
|---|---|---|---|
| `windows` | 0.101.0 | 30/11/2026 | MIT ou Apache 2.0 |
| `windows-capture` | 2.1.0 | 30/12/2026 | MIT |
| `wasapi` | 0.29.0 | 28/12/2026 | MIT |
| `uiautomation` | 0.26.0 | 12/12/2026 | Apache 2.0 |
| `skia-safe` | 0.159.0 | 13/12/2026 | MIT |
| `parley` | 0.14.0 | 02/12/2026 | Apache 2.0 ou MIT |
| `x11rb` | 0.14.0 | 16/07/2026 | MIT ou Apache 2.0 |
| `ashpd` | 0.14.3 | 21/11/2026 | MIT |
| `pipewire` | 0.10.1 | 19/08/2026 | MIT |
| `gstreamer` | 0.25.4 | 21/09/2026 | MIT ou Apache 2.0 |

Presque toutes sont en version 0.x : une mise à jour peut demander des changements dans CROW.

## 5. Comparaison des scénarios

| Critère | A. C# optimisé | B. Avalonia partout | C. Rust ciblé | D. Cœur en Rust | E. Tout en Rust |
|---|---|---|---|---|---|
| Gain visible | Moyen, vite | Faible au début | Presque nul | Nul | Incertain |
| Coût | S à M | L à XL | M à L | XL | XL, plusieurs fois |
| Risque de régression | Faible | Moyen à fort | Moyen | Fort | Très fort |
| Entretien par une personne | Inchangé, deux interfaces | **Meilleur** : une seule | Pire : deux langages | Pire : deux langages, deux interfaces | Un langage, tout à réapprendre |
| Taille et mémoire | Un peu mieux | À mesurer | Presque inchangées | Un peu pires | Meilleures, non chiffré |
| Essais existants | Gardés | Gardés, sauf WPF | Un module à récrire | Modèle et rendu à récrire | Tous à récrire |
| Retour arrière | Par commit | Oui, tant que WPF reste | Oui | Difficile | Non |

**A. C# optimisé.** Tout le § 6 y tient, sans décision d'architecture.

**B. Avalonia partout.** C'est la seule réponse au doublon. À refaire pour Windows : capture, icône, raccourcis, exclusion des fenêtres de CROW, fenêtre recouverte capturée entière, presse-papiers complet, thèmes, points du stylet. Le rendu deviendrait unique, but déjà écrit dans ARCHITECTURE § 18.1. Trois freins :
- les réglages de délai et de mémoire visent WPF : tout est à remesurer ;
- la compilation native n'est pas acquise. Avalonia la [documente](https://docs.avaloniaui.net/docs/deployment/native-aot), mais Windows y perd le [COM intégré](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/), utilisé en [CODE ScreenCapturer.cs:254,261] ;
- `ElementFinder` passe par une bibliothèque livrée avec WPF et devrait appeler UI Automation directement.

**C. Rust ciblé.** Candidats examinés :
- *Relay* : déjà natif et minuscule, aucun gain ;
- *Record sous Windows* : aucun défaut de performance mesuré, et une frontière à travers des textures D3D11 partagées ;
- *Vidéo et X11 sous Linux* : le meilleur candidat, car `gstreamer` et `x11rb` remplaceraient 95 déclarations écrites à la main. Mais les fuites trouvées se corrigent en quelques lignes, et les copies d'images viennent de la conception, pas du langage.

**D. Cœur en Rust.** Il résoudrait un problème déjà résolu : le modèle, le rendu et le format sont communs aux deux systèmes. Sous Windows, il ajouterait une copie d'image vers WPF, des erreurs à traduire et une seconde chaîne de compilation. Le format `.crow` est strict et serait à reproduire exactement : 12 types d'annotations, 7 versions, champs inconnus refusés, empreintes vérifiées.

**E. Tout en Rust.** Environ 22 800 lignes et 421 essais à refaire, sans version livrable avant longtemps. Le PLAN compte déjà 27 tâches ouvertes, dont la vérification de Linux.

**Règle de décision** : C, D et E échouent à la première condition, car chaque problème prouvé a une solution C# moins chère. E échoue aussi à la troisième : il n'est pas réversible.

## 6. Optimisations sans Rust

### 6.1 Quinze constats, du plus rentable au moins rentable

Aucun gain n'a été mesuré, sauf O-07.

| N° | Constat | Preuve | Correction | À mesurer | Effort | Risque |
|---|---|---|---|---|---|---|
| O-01 | Fermer un éditeur ou un sélecteur force un nettoyage complet et bloquant de la mémoire, même pendant une vidéo | [CODE App.xaml.cs:672 ; SelectionSession.cs:316 ; EditorWindow.xaml.cs:164] | Ne rien faire si `IsFilming` ; déjà rappelé à la fin (App.xaml.cs:297) | Images perdues | S | Faible |
| O-02 | Historique visible, chaque sauvegarde automatique relit, redessine et relit par OCR la capture en cours | [CODE HistoryView.xaml.cs:139,175 ; CaptureIndex.cs:76,96] | Sauter une capture ouverte ; elle est déjà relue à la fermeture | Processeur en édition | S | La purge doit continuer d'effacer l'ancien texte |
| O-03 | Copier, épingler, glisser ou enregistrer dessine l'image finale sur le fil d'interface | [CODE EditorWindow.Logic.cs:196 ; EditorWindow.xaml.cs:511,515,557,580] | `Task.Run`, comme la sauvegarde automatique | Blocage, 50 ms permis | S | Faible |
| O-04 | Chaîne GStreamer jamais libérée si elle ne démarre pas, par exemple pour un encodeur absent | [CODE Gst.cs:73 ; VideoFile.cs:88] | Libérer dans `Go` avant de lever l'erreur | Mémoire après les essais d'encodeurs | S | Faible |
| O-05 | La touche `W` bloque le sélecteur pendant la recherche des webcams ; Linux attend sans bloquer | [CODE SelectionSession.cs:174 ; Selector.cs:183] | `await` | Durée du blocage | S | Faible |
| O-06 | Renommer un préréglage écrit les réglages sur le disque, vidage compris, à chaque lettre | [CODE PresetsView.cs:38 ; EditorSettings.cs:109-114] | Écrire quand le champ perd le focus | Écritures par nom | S | Faible |
| O-07 | La projection Windows, précompilée, pèse 55,8 Mio contre 25,1 sans | [CODE build.ps1:17] [MESURE] | L'exclure de ReadyToRun | **Environ 31 Mio installés et 5 téléchargés en moins** ; délai du premier appui à contrôler | S | Premier appui plus lent |
| O-08 | Défilement et guides capturent l'écran entier, puis le rognent, avec une session neuve à chaque prise | [CODE ScreenCapturer.cs:105-109,174-190 ; App.xaml.cs:506] | Copier la seule zone, garder la session | Durée d'un défilement | M | HDR, zone sur deux écrans |
| O-09 | Valider une fenêtre peut bloquer l'interface jusqu'à 1 s, et la zone déjà découpée est jetée | [CODE SelectionSession.cs:282-284 ; ScreenCapturer.cs:20] | Fin asynchrone, découpe en repli seulement | Délai de validation | M | Ordre de fermeture |
| O-10 | Linux : chaque vignette vidéo parcourt toute l'image et tout le son du fichier | [CODE Crow.Core/Record/VideoPlayer.cs:127 ; VideoExport.cs:6-17] | Demander la durée à GStreamer | Ouverture de l'onglet Vidéos | S | Faible |
| O-11 | Linux : déplacer un flou convertit toute l'image à chaque mouvement | [CODE PixelEffects.cs:38 ; Crow.Core/Wpf/Imaging.cs:93-101] | Découper avant de convertir | Durée d'un rendu | S | Faible |
| O-12 | Le menu de l'icône lit et décode les vignettes récentes sur le fil d'interface | [CODE TrayIcon.cs:86-89] | Charger en arrière-plan | Ouverture du menu | S | Faible |
| O-13 | Linux : chaque image filmée alloue un tampon neuf et y est recopiée | [CODE Crow.Core/Record/Recorder.cs:58,94 ; Gst.cs:120-128] | Réserve de tampons | Processeur en 1080p60 | M | Durée de vie des tampons |
| O-14 | GIF : table de 2 Mio recréée à chaque image, et toutes les couleurs comptées alors que 255 suffisent | [CODE GifWriter.cs:60-69,142] | Réutiliser la table, arrêter le compte à 256 | Durée d'un export | S | Faible |
| O-15 | Écrit deux fois : `WhyUnreadable`, `RemovePreset`, une partie de `SoundSource` | [CODE App.xaml.cs:238,594 ; App.Tools.cs:242 ; App.cs:378] | Partager en `*.Logic.cs`, comme ailleurs | Lignes retirées | S | Faible |

### 6.2 Défauts trouvés en chemin

Lus dans le code, non reproduits.

| N° | Défaut | Preuve | Correction |
|---|---|---|---|
| F-01 | Linux : une vidéo peut être supprimée pendant son export, et sa fenêtre reste ouverte. Windows refuse et la ferme | [CODE Crow.Desktop/App.cs:423 ; App.xaml.cs:603-611] | Reprendre le contrôle de Windows |
| F-02 | Linux : maintenir `Entrée` pose plusieurs annotations. Windows l'empêche | [CODE Crow.Desktop/EditorWindow.cs:363 ; EditorWindow.xaml.cs:593] | Ignorer la répétition de la touche |
| F-03 | Linux : deux lignes du journal contiennent un message d'exception, ce que la règle du projet interdit | [CODE Crow.Core/Record/VideoFile.cs:91 ; Portal.cs:183] | Garder le type de l'erreur seulement |
| F-04 | Linux, X11 : une fenêtre filmée peut paraître décalée pendant son déplacement, car deux positions sont lues à des moments différents | [CODE X11.Film.cs:59-70] | Lire les deux ensemble |
| F-05 | Un dossier que Windows refuse d'ouvrir ferme CROW, depuis les réglages ou le menu de l'icône | [CODE SettingsWindow.xaml.cs:234-235 ; TrayIcon.cs:97] | Même garde que MainWindow.xaml.cs:146 |
| F-06 | ARCHITECTURE § 13 annonce un installeur de 54 Mo ; celui de la 0.5.10 en fait 63,5 | [MESURE] | Mettre à jour |

## 7. Plan du scénario retenu

| Étape | Contenu | Réussite | Abandon | Retour arrière |
|---|---|---|---|---|
| 1. Corrections courtes | O-01, O-02, O-04 à O-06, F-01 à F-06 | Un essai par défaut corrigé, toute la suite passe | Correction qui dépasse son fichier et son essai : à replanifier | Un commit par point |
| 2. Fil d'interface | O-03, O-09, O-12 | Aucun blocage de plus de 50 ms sur ces gestes | Pas de blocage mesurable avant correction | Idem |
| 3. Linux en vrai | T-604 à T-607, `RECETTE-LINUX.md`, puis O-10, O-11, O-13 | Recette passée sur un vrai PC | — | — |
| 4. Taille et capture | O-07, O-08, O-14, O-15 | Installeur sous 59 Mo, délai d'ouverture ≤ 200 ms | O-07 retirée si le premier appui ralentit de plus de 20 ms | Une ligne de `build.ps1` |
| 5. Décision sur Avalonia | P-1 et P-2 | Seuils du § 8 tenus | Un seul seuil manqué : WPF reste | Prototypes hors de `src/` |

L'étape 3 passe avant la décision sur Avalonia : si Linux déçoit sur un vrai PC, étendre Avalonia à Windows n'a plus de sens. O-08 touche des fichiers en cours de modification au moment de l'audit : attendre la fin de ce travail.

## 8. Prototypes avant tout engagement

| N° | Question | Mesure | Seuil |
|---|---|---|---|
| P-0 | Le ramasse-miettes fait-il perdre des images ? | 10 min en 1440p60, vingt captures et fermetures d'éditeur pendant la vidéo, avant et après O-01 | ≤ 1 % d'images perdues (NFR-03). **Dépassé après O-01 : rouvrir la question de Rust pour Record** |
| P-1 | Un sélecteur Avalonia tient-il sous Windows ? | 50 ouvertures sur trois écrans d'échelles différentes, puis mémoire au repos après dix captures | p95 ≤ 200 ms et ≤ 150 Mo (NFR-01, NFR-02) |
| P-2 | `Crow.Desktop` se compile-t-il en code natif pour Linux ? | Publication en Native AOT, scènes de rendu, taille, mémoire et démarrage | Démarre, scènes dans la tolérance, plus petit que l'AppImage 0.5.7 (42,9 Mo) |

P-0 utilise le vrai écran : à lancer seulement avec l'accord de l'utilisateur.

## 9. Arguments contraires

**« Le projet est jeune, c'est le moment le moins cher pour changer. »** Vrai : les 84 commits datent tous de décembre 2026, et le coût ne fera que monter. Mais un coût plus bas ne crée pas de gain. Aujourd'hui, l'utilisateur n'y gagnerait rien de mesuré et attendrait plus longtemps la fin de Linux. L'argument vaut en revanche pour B : si P-1 réussit, mieux vaut décider tôt.

**« Rust empêche les fuites déjà rencontrées. »** C'est le meilleur argument. Une fuite a été livrée puis corrigée, une autre existe encore (O-04). Mais elles tiennent à quelques classes : une enveloppe `SafeHandle` y suffit. Et `unsafe` resterait courant en Rust pour D3D11, Media Foundation et X11. Si d'autres fuites apparaissent après O-04, la vidéo de Linux est le premier module à reconsidérer.

**« WPF n'a pas d'avenir. »** En partie vrai : sa [feuille de route](https://github.com/dotnet/wpf/blob/main/roadmap.md) ne place la compilation native que dans une vision à long terme, sans date. La réponse est de quitter WPF, pas C# : Avalonia est déjà dans le dépôt, avec 65 essais.

Aucun ne renverse le verdict ; le premier et le troisième renforcent l'intérêt de P-1.

## 10. Ce qui n'a pas pu être vérifié

- Les gains de temps ou de mémoire du § 6, sauf la taille d'O-07, estimée en comprimant ce seul fichier avec LZMA : la compression groupée d'Inno Setup peut donner un peu moins.
- Les défauts du § 6.2, non reproduits.
- Le délai, la mémoire et la fluidité d'Avalonia sous Windows.
- La compatibilité de Vortice, NAudio et SkiaSharp avec la compilation native : aucun des paquets examinés ne l'annonce, Avalonia compris, ce qui ne prouve rien.
- Les bibliothèques Rust à l'usage : sources lues, rien compilé ni exécuté.
- La taille et la mémoire d'un CROW en Rust.
- L'état actuel des essais, non lancés.
- L'absence de clics traversants dans GPUI : cherchée dans la crate principale seulement.
