<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="branding/svg/crow-logo-horizontal-couleur-fond-sombre.svg">
    <img src="branding/svg/crow-logo-horizontal.svg" alt="CROW" width="340">
  </picture>
</p>

<p align="center">
  <strong>Capturer, filmer, annoter son écran. Sans compte, sans cloud, avec une seule touche.</strong><br>
  Pour Windows 11, en français.
</p>

<p align="center">
  <a href="#installer">Installer</a> ·
  <a href="#ce-que-crow-sait-faire">Fonctions</a> ·
  <a href="#les-raccourcis">Raccourcis</a> ·
  <a href="#compiler-crow">Compiler</a> ·
  <a href="CHANGELOG.md">Versions</a>
</p>

![L'éditeur de CROW : deux étapes numérotées, une bulle, une ligne surlignée et un mot de passe masqué](docs/images/annoter.png)

Expliquer quelque chose à l'écran demande souvent quatre outils : un pour capturer, un pour annoter, un pour filmer, et un dernier pour garder une image sous les yeux. CROW fait les quatre.

Vous appuyez sur `Impr. écran`, l'écran se fige, vous tracez une zone. L'image est déjà dans le presse-papiers, et l'éditeur est ouvert si vous voulez y ajouter une flèche. Si vous fermez sans enregistrer, rien n'est perdu : la capture vous attend dans l'historique, avec ses annotations.

Le nom vient de là : **C**apture, **R**ecord, **O**verlay, **W**rite.

## Ce que CROW sait faire

### Capturer

![Le sélecteur : une fenêtre entourée, ses dimensions, la loupe et la barre des modes](docs/images/selecteur.png)

- Une zone, une fenêtre, un bouton ou un panneau précis, un écran, tous les écrans, ou la même zone que la dernière fois.
- Une page plus haute que l'écran : CROW la fait défiler et l'assemble en une seule image.
- Une fenêtre entière, même si une autre la recouvre.
- Les menus ouverts et les infobulles, puisque l'écran est figé avant que vous ne touchiez à la souris.
- Le texte d'une zone, copié comme du texte. Ou juste une mesure en pixels, sans prendre d'image.

### Annoter

Flèches, formes, bulles, texte, étapes qui se renumérotent toutes seules, surligneur, tampons, loupe, projecteur. Tout reste modifiable : une flèche posée hier se déplace encore aujourd'hui.

Pour les schémas, les flèches s'accrochent aux formes et les suivent quand vous les bougez. On peut aussi partir d'une page blanche, sans capture.

![Un schéma dans l'éditeur : cinq formes reliées par des flèches](docs/images/schema.png)

L'image s'exporte en PNG, JPG, WebP ou PDF, ou se glisse directement dans une autre application.

### Filmer

![La découpe d'une vidéo : le début, la fin et un passage retirés sont hachurés](docs/images/decoupe.png)

- Une zone, une fenêtre ou un écran, à 30 ou 60 images par seconde, avec le son de l'ordinateur, le micro et la webcam.
- Les clics et les raccourcis clavier peuvent s'afficher dans la vidéo, pour qu'on comprenne ce que vous faites. Le texte que vous tapez, lui, n'est pas affiché.
- Ensuite, vous coupez le début, la fin ou un passage raté, puis vous enregistrez en MP4 ou en GIF. « Exporter… » règle le format, le poids et la taille de l'image, par exemple pour rester sous 10 Mo.
- Si l'ordinateur s'arrête en plein enregistrement, CROW récupère la vidéo au lancement suivant.

### Montrer

![Le dessin en direct : un bouton entouré, une flèche, une ligne surlignée et deux étapes, par-dessus une application](docs/images/dessin.png)

Dessinez par-dessus n'importe quelle application, par exemple pendant une démonstration. Ou épinglez une capture : elle reste au premier plan, plus ou moins transparente, et peut laisser passer les clics.

### Documenter et retrouver

![Un guide en trois étapes : une capture et une phrase pour chaque clic](docs/images/guide.png)

- **Guide d'étapes** : faites la manipulation une fois. CROW prend une capture à chaque clic et écrit un début de texte. Vous relisez, puis vous exportez en page HTML ou en Markdown.
- **Recherche** : retrouvez une capture par un mot qui apparaît *dans* l'image, une étiquette ou une date.
- **Mise à jour** : l'application que vous documentez a changé ? Remplacez l'image, les annotations restent.

## Vos captures restent chez vous

CROW n'envoie rien : ni compte, ni statistiques. Il ne se connecte à Internet que pour sa propre mise à jour, sur GitHub, quand vous cliquez sur « Chercher une nouvelle version ». Il peut aussi vérifier une fois par jour, à son lancement ; cette case des réglages est décochée au départ. La lecture du texte dans les images se fait sur votre ordinateur, et les images et les textes copiés depuis vos captures sont exclus de la synchronisation du presse-papiers de Windows.

Trois choses à savoir avant de partager une capture :

- **Pour cacher un mot de passe, utilisez le masque opaque**, pas le flou. Le masque remplace vraiment les pixels dans l'image exportée ; un flou est un effet visuel, qui peut parfois se deviner.
- **Un projet `.crow` contient l'image d'origine**, y compris ce que vous avez masqué : c'est ce qui permet de revenir en arrière. Partagez plutôt l'export, ou utilisez « Purger » d'abord. La purge est définitive : elle efface ce qui est caché, mais les annotations ne sont plus modifiables.
- **La recherche de données sensibles est une aide, pas une garantie.** Elle repère les e-mails, téléphones, IBAN, cartes ou mots de passe que Windows arrive à lire. Il lui arrive d'en manquer : relisez l'image.

## Installer

Il vous faut **Windows 11 24H2 ou plus récent**, en 64 bits (x64).

[Téléchargez l'installeur](https://github.com/GuloLab/CROW/releases/latest) ou [compilez-le](#compiler-crow) en une commande. Il contient tout le nécessaire, y compris .NET.

- **Windows demande un accord administrateur.** Il sert à un petit programme séparé, sans lequel `Impr. écran` ne répondrait pas devant un logiciel lancé en administrateur. CROW lui-même tourne avec des droits ordinaires.
- **SmartScreen peut afficher un avertissement**, car l'installeur n'est pas signé.
- **Au premier lancement, CROW demande s'il peut utiliser `Impr. écran`.** Si vous refusez, il propose un autre raccourci. Aucun réglage de Windows n'est modifié : CROW fermé, la touche rouvre l'Outil Capture.

**Pour mettre à jour**, ouvrez les réglages de CROW et cliquez sur « Chercher une nouvelle version ». Rien n'est téléchargé ni installé sans votre clic. CROW contrôle le fichier reçu, Windows demande votre accord, puis CROW se rouvre à jour avec vos réglages et vos captures. Les versions 0.5.6 et antérieures n'ont pas ce bouton : installez la suivante par-dessus, avec l'installeur.

**Une préversion 0.6.1 est à l'essai** sur la [page des versions](https://github.com/GuloLab/CROW/releases). CROW y est réécrit en Rust : mêmes fonctions et mêmes fichiers, en plus léger. Elle remplace la version installée et garde vos réglages et vos captures ; pour revenir en arrière, réinstallez la précédente par-dessus. La mise à jour intégrée ne la propose pas.

À la désinstallation, vous choisissez de garder ou de supprimer vos réglages et votre historique. Vos vidéos et les images que vous avez exportées ne sont jamais effacées.

## Les raccourcis

| Touche | Action |
|---|---|
| `Impr. écran` | Capturer |
| `Maj` + `Impr. écran` | Reprendre la dernière zone |
| `Ctrl` + `Impr. écran` | Filmer, puis arrêter |
| `Ctrl` + `Maj` + `F8` | Mettre la vidéo en pause, ou la reprendre |
| `Ctrl` + `Maj` + `Impr. écran` | Dessiner à l'écran |
| `Ctrl` + `Maj` + `F9` | Laisser passer les clics à travers les épingles, ou les reprendre |

Tous se changent dans les réglages. `Win` + `Maj` + `S`, `Win` + `Impr. écran` et `Alt` + `Impr. écran` restent à Windows.

<details>
<summary><strong>Les touches du sélecteur</strong></summary>

<br>

| Touche | Action |
|---|---|
| `Z` `F` `I` | Choisir une zone, une fenêtre, un élément |
| `E` `T` `D` | Prendre l'écran, tous les écrans, la dernière zone |
| `V` `A` `R` | Filmer, épingler, capturer une page qui défile (automatique ou à la main ; `Entrée` arrête) |
| `X` `G` | Copier le texte, mesurer |
| `P` `M` | Afficher ou non le pointeur, la loupe |
| Flèches | Déplacer d'un pixel, de dix avec `Maj` |
| `Entrée` `Échap` | Valider, annuler |

Pendant le choix d'une vidéo : `S` pour le son, `C` pour le micro, `W` pour la webcam, `L` pour les clics, `K` pour les touches.

</details>

<details>
<summary><strong>Lancer une capture depuis un script</strong></summary>

<br>

```powershell
$crow = "$env:ProgramFiles\CROW\Crow.exe"

# Tous les écrans, dans un fichier
& $crow --capture all --output C:\Captures\bureau.png

# L'écran où se trouve la souris, dans 5 secondes, vers le presse-papiers
& $crow --capture screen --delay 5 --to clipboard

# Un préréglage créé dans les réglages
& $crow --preset "Image du blog"
```

`& $crow --help` donne la liste complète.

</details>

## Ce que CROW ne fait pas

- Pas de version pour Windows 10, ARM ou macOS. La version Linux jointe aux [versions publiées](https://github.com/GuloLab/CROW/releases) est à l'essai : elle n'a encore tourné que dans un Linux virtuel.
- Pas de partage en ligne ni de montage vidéo à plusieurs pistes.
- Les contenus protégés, comme certains films en streaming, ne se capturent pas. L'image est noire ou incomplète, et CROW vous prévient.
- Certains logiciels lisent le clavier directement, comme Steam en jeu : ils réagiront aussi à `Impr. écran`.

## Compiler CROW

Avec le [SDK .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0), sous Windows 11 :

```powershell
git clone https://github.com/GuloLab/CROW.git
cd CROW
dotnet run --project src/Crow
```

Si CROW est déjà installé, quittez-le d'abord depuis son icône, près de l'horloge. Sinon, cette commande ouvre la version installée, pas la vôtre.

Les tests :

```powershell
dotnet test --solution Crow.slnx
```

L'installeur demande en plus [Inno Setup 6](https://jrsoftware.org/isinfo.php) et les outils C++ de Visual Studio. Il est créé dans `installer/out` :

```powershell
powershell -ExecutionPolicy Bypass -File installer\build.ps1
```

Le paquet pour Debian et Ubuntu, encore à l'essai, se construit sous Linux avec le SDK .NET 10 ; il est créé dans `installer/out` :

```sh
sh installer/linux/build.sh
```

L'AppImage se construit ensuite avec [appimagetool](https://github.com/AppImage/appimagetool) et le [runtime](https://github.com/AppImage/type2-runtime) du projet AppImage :

```sh
APPIMAGETOOL=/chemin/appimagetool RUNTIME=/chemin/runtime-x86_64 sh installer/linux/appimage.sh
```

Pour que CROW sous Linux trouve une nouvelle version, joindre `CROW-<version>-x86_64.AppImage` et le `.deb` à la version publiée sur GitHub.

La préversion écrite en Rust est dans [`rust`](rust). Avec [Rust](https://rustup.rs) et les outils C++ de Visual Studio, la commande suivante ouvre une version d'essai, qui a son propre dossier et ne touche pas à vos captures :

```powershell
cd rust
cargo run --release
```

Son installeur se crée avec `installer\build.ps1 -Rust`, et son paquet Linux avec `installer/linux/build.sh rust`.

La version publiée est écrite en C# avec WPF, dans un seul programme. Chaque lettre du nom a son dossier dans [`src/Crow`](src/Crow) : `Capture`, `Record`, `Overlay` et `Write`.

| Pour savoir… | Lire |
|---|---|
| ce que le logiciel doit faire, et pourquoi | [PRD](docs/PRD.md) |
| comment il est construit | [Architecture](docs/ARCHITECTURE.md) |
| ce qui a été mesuré avant d'écrire la première ligne | [Prototypes](docs/SPIKES.md) |
| où en est le projet | [Feuille de route](docs/ROADMAP.md) |
| ce qui change à chaque version | [Journal des versions](CHANGELOG.md) |

## Un problème, une idée ?

Écrivez à [crow@gulolab.fr](mailto:crow@gulolab.fr) ou [ouvrez un ticket](https://github.com/GuloLab/CROW/issues) en indiquant votre version de Windows, le nombre d'écrans et leur mise à l'échelle : avec les captures d'écran, c'est souvent là que tout se joue. Pensez à vérifier qu'aucune image jointe ne montre une information privée.

## Licence

CROW est un projet de [GuloLab](https://github.com/GuloLab) ([gulolab@gulolab.fr](mailto:gulolab@gulolab.fr)). Aucune licence n'a encore été choisie : tous droits réservés pour l'instant. Les composants tiers et leurs licences sont listés dans [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

Les fenêtres de la version en Rust sont faites avec [Slint](https://slint.dev) :

<a href="https://slint.dev">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/slint-sombre.svg">
    <img src="docs/images/slint-clair.svg" alt="Fait avec Slint" width="106">
  </picture>
</a>
