# CROW en Rust — consignes

La version publiée de CROW depuis la 0.6.2, portée de `src/`. Plan et état : [docs/PLAN-RUST.md](../docs/PLAN-RUST.md). Les règles du `CLAUDE.md` racine valent ici.

| Crate | Contenu |
|---|---|
| `core` | Document, `.crow`, rendu, édition, réglages, index, textes. Ni fenêtre, ni appel au système, ni `unsafe` |
| `media` | Filmer, relire, découper, exporter. Règles communes ; `windows/` et `linux/` ont les mêmes noms, atteints par `crow_media::system` |
| `app` | Le programme : fenêtres, surfaces, capture |
| `tools/Reference` | Outil C# qui dessine et relit les projets de comparaison |
| `tools/Pilote` | Essaie les fenêtres sur un bureau invisible, d'après un scénario ([README](tools/Pilote/README.md)) |

## Le programme (`app`)
- `main.rs` lit la ligne de commande ; `app.rs` décide de ce que devient chaque capture (`App.xaml.cs`), atteint partout par `app()`, sur le fil d'interface seulement.
- `ui.rs` : tâches (`spawn`, `job` pour un autre fil, `later`, `after`), fenêtres (`make` puis `dress` puis `open`), barres (`Floating`), surfaces Skia (`Pane`), menus (`menu`), questions (`ask`, `tell`), couleurs (`palette`).
- `app/ui/kit.slint` : tous les contrôles ; n'utiliser aucun widget de Slint, qui ignorent le contraste élevé. `crow.slint` exporte les fenêtres. Textes : `T.NomDuTexte` en Slint, `strings::NOM_DU_TEXTE` en Rust, tirés du même `Strings.resx`.
- `windows/` est seul à appeler Windows, et seul à contenir de l'`unsafe`. Ce qui touche l'écran, la souris, le presse-papiers, la Corbeille ou le registre y respecte `names::TEST`.
- Moteur de dessin : celui, logiciel, de Slint, seul compilé. Il ne sait pas rendre une fenêtre transparente ; ce qui dépasse d'une fenêtre est une autre fenêtre.
- Compilé normalement, c'est la version d'essai (`names::TRIAL`) : ses dossiers, ses noms, aucun raccourci par défaut. La feature `publie`, réservée aux scripts d'`installer/`, donne le programme livré, qui ouvre les vraies captures : ne pas le lancer pour un essai.

## Porter un module
- Même comportement que le C#, mêmes constantes, mêmes limites. Un défaut trouvé dans le C# se note dans le rapport ; il ne se recopie pas en silence, et se corrige dans `src/` à part, avec son essai.
- Les essais du module sont portés avec lui, dans `<crate>/tests/<sujet>.rs`, noms en anglais en forme de phrase. Ce qui ne dépend que de WPF ne se porte pas.
- Idiomes de Rust, pas une traduction mot à mot : `Option`, `enum`, emprunts. Pas de trait à une seule mise en œuvre, pas de couche « pour plus tard ».
- Un essai ne touche jamais `%LOCALAPPDATA%\CROW` : dossier provisoire (`tests/common::Folder`).
- Commentaires en français, courts, sur la raison. Textes visibles dans `Strings.resx`, lus par `strings`.
- Aucune dépendance hors de PLAN-RUST § 2.3.

## Pièges
- `geom::round` arrondit au pair, comme `Math.Round` ; `f64::round` décale d'un pixel d'anciens projets.
- Longueur d'un texte limitée par le format : `document::utf16_len`, pas `len()`.
- `serde_json` : la fonction `float_roundtrip` est nécessaire ; un champ inconnu est refusé (`deny_unknown_fields`).
- Un nom de police venu d'un projet passe par `text::INSTALLED` : Skia s'arrête net sur un caractère nul.
- Skia : seules certaines combinaisons de fonctions existent déjà compilées ; changer la liste peut lancer une compilation d'une heure.
- Slint : `forward-focus` ne prend pas de condition ; un composant sans `inherits Rectangle` a une taille nulle ; `icon` et `title` appartiennent déjà à la fenêtre ; un nom d'élément peut en cacher un du langage (`list`, `row`).
- Une fenêtre Slint cachée n'est pas détruite : garder la poignée, ou lâcher tous les `Rc` pour la détruire.
- GStreamer (`media/src/linux/gst.rs`) est chargé à l'exécution, jamais lié : sans lui, CROW démarre et dit quoi installer. Un chemin passe par `Chain::file`, jamais par le texte de la chaîne.
- `windows` 0.101 : une fonction n'existe que si les features des types de ses paramètres sont actives.
- Caches par fil (`thread_local`) dans `render`, `effects` et `text` : appeler `render::forget()` à la fermeture d'un éditeur.

## Vérifier
```powershell
cargo test --workspace
cargo clippy --workspace --all-targets -- -D warnings
```
