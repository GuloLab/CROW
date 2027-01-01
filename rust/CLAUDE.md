# CROW en Rust — consignes

Le programme. Les règles du `CLAUDE.md` racine valent ici. Construction : [docs/ARCHITECTURE.md](../docs/ARCHITECTURE.md).

| Crate | Contenu |
|---|---|
| `core` | Document, `.crow`, rendu, édition, réglages, index, textes. Ni fenêtre, ni appel au système, ni `unsafe` |
| `media` | Filmer, relire, découper, exporter. Règles communes ; `windows/` et `linux/` ont les mêmes noms, atteints par `crow_media::system` |
| `app` | Le programme : fenêtres, surfaces, capture |
| `tools/Pilote` | Essaie les fenêtres sur un bureau invisible, d'après un scénario ([README](tools/Pilote/README.md)) |

## Le programme (`app`)
- `main.rs` lit la ligne de commande ; `app.rs` décide de ce que devient chaque capture, atteint partout par `app()`, sur le fil d'interface seulement.
- `ui.rs` : tâches (`spawn`, `job` pour un autre fil, `later`, `after`), fenêtres (`make` puis `dress` puis `open`), barres (`Floating`), surfaces Skia (`Pane`), menus (`menu`), questions (`ask`, `tell`), couleurs (`palette`).
- `app/ui/kit.slint` : tous les contrôles ; n'utiliser aucun widget de Slint, qui ignorent le contraste élevé. `crow.slint` exporte les fenêtres. Textes : `T.NomDuTexte` en Slint, `strings::NOM_DU_TEXTE` en Rust, tirés du même `Strings.resx`.
- `windows/` est seul à appeler Windows, et seul à contenir de l'`unsafe`. Ce qui touche l'écran, la souris, le presse-papiers, la Corbeille ou le registre y respecte `names::TEST`.
- Moteur de dessin : celui, logiciel, de Slint, seul compilé. Il ne sait pas rendre une fenêtre transparente ; ce qui dépasse d'une fenêtre est une autre fenêtre.
- Compilé normalement, c'est la version d'essai (`names::TRIAL`) : ses dossiers, ses noms, aucun raccourci par défaut. La feature `publie`, réservée aux scripts d'`installer/`, donne le programme livré, qui ouvre les vraies captures : ne pas le lancer pour un essai.

## Écrire
- Idiomes de Rust : `Option`, `enum`, emprunts. Pas de trait à une seule mise en œuvre, pas de couche « pour plus tard ».
- Essais dans `<crate>/tests/<sujet>.rs`, noms en anglais en forme de phrase.
- Un essai ne touche jamais `%LOCALAPPDATA%\CROW` : dossier provisoire (`tests/common::Folder`).
- Textes visibles dans `core/Strings.resx`, lus par `strings`.
- Nouvelle dépendance : version figée dans `Cargo.toml`, après accord de l'utilisateur.
- `core/tests/reference` : projets et images de la version C#, figés. Ils prouvent qu'un ancien `.crow` se rouvre et se dessine pareil ; ne pas les refaire pour qu'un essai passe.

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
Voir le `CLAUDE.md` racine. Les essais de `crow-media` filment et lisent en temps réel : un à la fois.
