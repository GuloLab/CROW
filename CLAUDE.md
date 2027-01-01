# CROW — consignes pour l'agent

Capture, vidéo et annotation d'écran. La version publiée est en Rust, dans `rust/` : lire [rust/CLAUDE.md](rust/CLAUDE.md). L'ancienne, en C# et .NET 10 (WPF sous Windows, Avalonia sous Linux), reste dans `src/` jusqu'au lot L11 de [docs/PLAN-RUST.md](docs/PLAN-RUST.md) et ne reçoit que des corrections.
Dépôt **public** : aucune donnée personnelle ni détail exploitable d'une faille dans un fichier, un commit ou un ticket.

## Où regarder
- [docs/PRD.md](docs/PRD.md) : ce que CROW doit faire. Les codes `CAP-21`, `REC-06`, `NFR-03` du code y renvoient.
- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) : comment c'est construit. Lire la section concernée, pas le fichier entier.
- [docs/PLAN.md](docs/PLAN.md) : tâches et ce qui reste à vérifier. Une case cochée est faite **et** vérifiée.
- `spikes/` : prototypes clos. Ne pas les modifier ni s'en servir comme modèle.

## Projets
| Dossier | Contenu |
|---|---|
| `src/Crow` | Version Windows, et les fichiers communs aux deux systèmes |
| `src/Crow.Core` | Ces fichiers communs compilés sans WPF ; `Wpf/` remplace ses types |
| `src/Crow.Desktop` | Fenêtres Avalonia de Linux ; compile aussi les `*.Logic.cs` de `src/Crow` |
| `src/Crow.Relay` | Relais administrateur, natif et minimal : y toucher demande une relecture de sécurité |

- Avant de modifier un fichier de `src/Crow`, chercher son nom dans `Crow.Core.csproj` et `Crow.Desktop.csproj` : il est peut-être commun.
- Un défaut corrigé d'un côté existe souvent de l'autre : `App.xaml.cs` et `App.cs`, `SelectionSession.cs` et `Selector.cs`, les deux `EditorWindow`.
- Ce qui est propre à Windows dans un fichier commun va entre `#if WINDOWS` et `#endif`.

## Compiler et vérifier
```powershell
dotnet build Crow.slnx -warnaserror
dotnet test --solution Crow.slnx --no-build
dotnet test --project tests/Crow.Tests --filter-class Crow.Tests.SettingsTests
```
- Terminé veut dire : les deux premières commandes passent, un essai couvre le défaut corrigé, la documentation touchée est à jour.
- Les essais `Explicit` filment le vrai écran, ou allument le micro et la webcam. Un seul à la fois, et seulement s'il est utile : `--explicit only --filter-method '*Nom*'`.
- Interface de Linux : `tests/Crow.Desktop.Tests` la pilote sans écran, aussi sous Windows.
- Vrai programme Linux depuis Windows : `dotnet publish src/Crow.Desktop -r linux-x64 --self-contained`, puis WSL avec `xvfb-run` et `dbus-run-session`. L'ouvrir avec `--show` : sans argument, la question du premier lancement bloque la fenêtre.
- « Fonctionne sous Linux » ne s'écrit qu'après un essai sur un vrai PC ([docs/RECETTE-LINUX.md](docs/RECETTE-LINUX.md)). Sinon : « testé en virtuel ».

## À ne pas abîmer
- `%LOCALAPPDATA%\CROW` contient les vrais réglages et les vraies captures de l'utilisateur. `dotnet run --project src/Crow` s'en sert et prend ses raccourcis : demander avant. Un outil d'essai doit détourner ce dossier.
- Les essais automatiques restent invisibles : ni fenêtre, ni souris, ni clavier sur l'écran de l'utilisateur.
- Un `.crow` déjà enregistré doit toujours se rouvrir : ajouter un cas à `SchemaTests` pour tout changement de format.
- Un masque remplace les pixels dans l'export. Ne jamais l'assouplir, même pour un essai.
- Le réseau n'est utilisé que par `Shell/Updates.cs`, et sur demande.
- Le journal ne contient ni chemin, ni titre de fenêtre, ni texte lu, ni message d'exception.

## Écrire
- Textes de l'interface dans `src/Crow/Resources/Strings.resx`, jamais dans le code.
- Commentaires en français, courts, sur la raison et non sur ce que fait la ligne. Noms d'essais en anglais, en forme de phrase.
- Nouvelle fonction de Windows : l'ajouter à `src/Crow/NativeMethods.txt` (CsWin32) ; `DllImport` seulement si CsWin32 ne la connaît pas.
- Nouvelle dépendance : accord de l'utilisateur, puis tableau d'ARCHITECTURE § 2 et `THIRD-PARTY-NOTICES.txt`.
- Changement visible : une ligne sous « À venir » dans `CHANGELOG.md`, du point de vue de l'utilisateur.
- Commits en français : un titre court qui dit le résultat, sans préfixe.

## Publier, seulement sur demande
- Le numéro de version n'est que dans `Directory.Build.props` ; les scripts refusent un numéro absent de `CHANGELOG.md`.
- Le workflow « Paquets » fabrique les quatre fichiers, avec le programme en Rust, sans rien publier ; le lancer sur `main`, au commit de la version.
- Joindre à la version GitHub `CROW-<version>.exe`, `CROW-<version>-x86_64.AppImage`, le `.deb` et `SHA256SUMS.txt`. La mise à jour intégrée cherche les deux premiers sous ces noms exacts.
