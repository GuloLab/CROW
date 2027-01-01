# CROW — consignes pour l'agent

Capture, vidéo et annotation d'écran. En Rust, avec Slint et Skia, pour Windows et Linux : [rust/CLAUDE.md](rust/CLAUDE.md) avant d'y toucher.
Dépôt **public** : aucune donnée personnelle ni détail exploitable d'une faille dans un fichier, un commit ou un ticket.

## Où regarder
- [docs/PRD.md](docs/PRD.md) : ce que CROW doit faire. Les codes `CAP-21`, `REC-06`, `NFR-03` du code y renvoient.
- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) : comment c'est construit. Lire la section concernée, pas le fichier entier.
- [docs/PLAN.md](docs/PLAN.md) : tâches et ce qui reste à vérifier. Une case cochée est faite **et** vérifiée.
- `spikes/` : prototypes clos. Ne pas les modifier ni s'en servir comme modèle.
- Étiquette Git `csharp-final` : la version C#, retirée le 01/01/2027. PLAN, SPIKES et les audits citent ses fichiers.

## Dossiers
| Dossier | Contenu |
|---|---|
| `rust/` | CROW : crates `core`, `media` et `app` |
| `src/Crow.Relay` | Relais administrateur de Windows, en C#, natif et minimal : y toucher demande une relecture de sécurité |
| `tests/Crow.Relay.Tests` | Ses essais |
| `installer/` | Installeur de Windows ; `linux/` : `.deb` et AppImage |

## Compiler et vérifier
Dans `rust/` :
```powershell
cargo clippy --workspace --all-targets -- -D warnings
cargo test --workspace --exclude crow-media
cargo test -p crow-media -- --test-threads=1
```
Relais : `dotnet test --project tests/Crow.Relay.Tests`.
- Terminé veut dire : ces commandes passent, un essai couvre le défaut corrigé, la documentation touchée est à jour.
- Interface : `rust/tools/Pilote` joue un scénario sur le vrai programme, dans un bureau invisible ; `rust/tools/pilote-linux` fait de même sous WSL.
- « Fonctionne sous Linux » ne s'écrit qu'après un essai sur un vrai PC ([docs/RECETTE-LINUX.md](docs/RECETTE-LINUX.md)). Sinon : « testé en virtuel ».

## À ne pas abîmer
- `%LOCALAPPDATA%\CROW` contient les vrais réglages et les vraies captures de l'utilisateur. Le programme compilé avec `--features publie` s'en sert et prend ses raccourcis : demander avant. Un outil d'essai doit détourner ce dossier.
- Les essais automatiques restent invisibles : ni fenêtre, ni souris, ni clavier sur l'écran de l'utilisateur.
- Un `.crow` déjà enregistré doit toujours se rouvrir : ajouter un cas aux essais de `core` pour tout changement de format.
- Un masque remplace les pixels dans l'export. Ne jamais l'assouplir, même pour un essai.
- Le réseau n'est utilisé que par `rust/app/src/update.rs`, et sur demande.
- Le journal ne contient ni chemin, ni titre de fenêtre, ni texte lu, ni message d'exception.

## Écrire
- Textes de l'interface dans `rust/core/Strings.resx`, jamais dans le code.
- Commentaires en français, courts, sur la raison et non sur ce que fait la ligne. Noms d'essais en anglais, en forme de phrase.
- Nouvelle dépendance : accord de l'utilisateur, puis tableau d'ARCHITECTURE § 2. Les avis des crates se réunissent seuls ; les autres vont dans `THIRD-PARTY-NOTICES.txt`.
- Changement visible : une ligne sous « À venir » dans `CHANGELOG.md`, du point de vue de l'utilisateur.
- Commits en français : un titre court qui dit le résultat, sans préfixe.

## Publier, seulement sur demande
- Le numéro de version n'est que dans `Directory.Build.props` ; les scripts refusent un numéro absent de `CHANGELOG.md`.
- Le workflow « Paquets » fabrique les quatre fichiers sans rien publier ; le lancer sur `main`, au commit de la version.
- Joindre à la version GitHub `CROW-<version>.exe`, `CROW-<version>-x86_64.AppImage`, le `.deb` et `SHA256SUMS.txt`. La mise à jour intégrée cherche les deux premiers sous ces noms exacts.
