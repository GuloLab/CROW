# Versions de CROW

Le deuxième nombre suit les jalons de la [feuille de route](docs/ROADMAP.md) ; le troisième avance à chaque mise à jour installée.

## 0.6.5 — 02/01/2027

- Avec plusieurs écrans, le sélecteur reste fluide quand la souris passe d'un écran à l'autre : avant, celui où l'on avait appuyé accaparait le dessin.
- Un second appui sur `Impr. écran`, sélecteur ouvert, ne lance plus l'Outil Capture de Windows. La touche échappait à CROW dès qu'une de ses fenêtres avait le clavier, depuis la 0.6.0.

## 0.6.4 — 02/01/2027

- Quand Windows refuse le clavier au sélecteur à son ouverture, CROW insiste, puis le redemande dès que la souris bouge. Vu une fois : `C`, `W` ou `Échap` risquaient alors d'aller à l'application du dessous.

## 0.6.3 — 01/01/2027

- Rien ne change à l'usage. L'ancien programme en C# a quitté le projet, et l'installeur joint de nouveau la licence des composants de .NET, absente depuis la 0.6.0.

## 0.6.2 — 01/01/2027

- CROW réécrit en Rust devient la version conseillée, et la mise à jour intégrée la propose. Ce qui change depuis la 0.5.12 est aussi décrit sous la 0.6.0 et la 0.6.1.
- Le PNG d'une grande image se fait d'une fois et demie à quatre fois plus vite : on attend moins pour copier, glisser ou enregistrer une capture.

## 0.6.1 — 01/01/2027 (préversion)

- Filmer une zone d'un ou deux pixels de haut ou de large, par exemple après un clic où la souris a glissé, ne ferme plus CROW.
- L'icône des fichiers `.crow` est redessinée.

## 0.6.0 — 01/01/2027 (préversion)

- CROW est entièrement réécrit, en Rust. Il fait la même chose, avec les mêmes fichiers, réglages et raccourcis, mais l'installeur est bien plus petit et le programme demande moins de mémoire. C'est une préversion : la mise à jour intégrée ne la propose pas.
- Page qui défile : CROW demande d'abord qui fait défiler, lui (automatique) ou vous (manuel), et propose votre dernier choix. `Entrée` arrête la capture et ouvre l'image.
- Éditeur : un bouton « Réglages », en haut à droite.
- Les messages, les questions et les barres flottantes (vidéo, page qui défile, guide) suivent le thème de CROW, clair ou sombre.
- CROW ne nettoie plus sa mémoire pendant une vidéo, ce qui pouvait la ralentir.
- Une capture ouverte et souvent modifiée n'est plus relue après chaque retouche pour la recherche dans les textes, ce qui occupait le processeur. Elle l'est à la fermeture de l'éditeur ; dès qu'un masque, un flou ou le cadre change, son ancien texte quitte la recherche.
- Demander la webcam pendant le choix de la zone à filmer ne fige plus l'écran quand Windows tarde à répondre.
- Un dossier que Windows ou le bureau refuse d'ouvrir donne un message, au lieu d'une erreur.
- Linux : supprimer une vidéo ouverte ferme sa fenêtre, et la suppression est refusée tant qu'un export la lit.
- Linux : garder `Entrée` enfoncée ne pose plus qu'une annotation, au lieu d'une série.
- Linux, sous X11 : la position d'une fenêtre filmée est lue en une fois, pour éviter un décalage quand on la déplace.
- Données sensibles : si l'image est tournée ou rognée pendant la recherche, elle est relue, et les masques tombent au bon endroit. Les chiffres d'autres écritures, comme l'arabe, sont compris.
- Éditeur : changer l'ordre des annotations ne perd plus celles qui viennent d'être masquées ou verrouillées, et une annotation masquée n'attire plus ni flèche ni alignement.
- Éditeur : aligner ou répartir ne détache plus une flèche déjà à sa place.
- Éditeur : `Échap` pendant le déplacement d'une annotation ne fait plus revenir un ancien recadrage.
- Filmer un écran plus grand que la 4K à 60 images par seconde : la vidéo est un peu réduite, au lieu d'échouer.
- Fermer la fenêtre d'une vidéo pendant son export protège toujours la vidéo : ni suppression ni mise à jour avant la fin.
- Un guide demandé deux fois de suite ne s'ouvre qu'une fois, et un modèle ne crée qu'un projet.
- Des réglages abîmés à la main n'arrêtent plus CROW : ce qui manque reprend sa valeur d'origine.

## 0.5.12 — 01/01/2027

- Des captures qui s'enchaînent s'ouvrent dans l'éditeur déjà ouvert, au lieu d'en ouvrir un de plus à chaque fois. Les précédentes restent dans l'historique, avec leurs annotations.
- Page qui défile : tourner la molette en même temps que CROW n'arrête plus la capture au bout de quelques lignes. CROW remonte chercher la suite et reprend.
- Page qui défile : des lignes ne manquent plus dans un tableau aux lignes semblables, et une barre des tâches prise dans la zone n'est plus répétée tout au long de l'image.

## 0.5.11 — 30/12/2026

- Exporter une vidéo ne ferme plus CROW d'un coup sur certains ordinateurs à carte graphique Intel.
- Vidéo : quand l'ordinateur trop chargé saute des images, les suivantes restent à leur heure, en accord avec le son. Sur certaines versions de Windows, des passages étaient aussi décalés d'un dixième de seconde.
- Guide : sur un ordinateur chargé, les étapes gardent le nom du bouton cliqué.
- Plusieurs projets ouverts ensemble depuis l'Explorateur arrivent tous, même sur un ordinateur chargé.

## 0.5.10 — 23/12/2026

- Linux, sous Wayland : filmer « Tous les écrans » ne laisse plus un écran noir sans rien dire. Si un écran de la zone n'est pas partagé, CROW repose la question du bureau, puis vous prévient s'il en manque encore un.
- Découpe d'une vidéo : il arrivait encore, surtout sur un ordinateur chargé, que l'image suivante s'affiche à la place de celle du repère. CROW s'en aperçoit et remet la bonne.

## 0.5.9 — 23/12/2026

- Vidéo : « Exporter… » (`Ctrl+E`) permet de choisir le format (H.264, HEVC, AV1, GIF ou son seul), la compression (qualité, débit ou taille de fichier à ne pas dépasser), la taille de l'image, la cadence et le son. La taille du fichier est annoncée avant l'export, et quatre réglages tout prêts évitent de chercher. « Enregistrer la découpe » reprend vos derniers choix.
- Annuler l'export d'une vidéo ne laisse plus de mémoire occupée.

## 0.5.8 — 22/12/2026

- Des réglages que CROW n'a pas pu lire à son lancement, parce qu'un antivirus ou une sauvegarde tenait le fichier, ne sont plus jamais remplacés par ceux d'origine.
- Une grande capture recadrée, agrandie, puis remise en entier se rouvre normalement. Celles que CROW disait abîmées pour cette raison s'ouvrent à nouveau.
- Pendant une vidéo, l'ordinateur ne se met plus en veille et l'écran reste allumé, même sans toucher à rien. Sous Windows, une pause le laisse de nouveau s'endormir.
- « Quitter » respecte votre réponse : si une capture n'a pas pu être enregistrée et que vous choisissez de la garder, CROW reste ouvert. Les derniers mots tapés dans un guide sont enregistrés avant l'arrêt.
- Mesurer une zone ne change plus la « dernière zone ».
- Un service audio ou webcam de Windows arrêté ne ferme plus CROW quand vous choisissez le micro ou la webcam.
- Découpe d'une vidéo : l'image affichée est toujours celle du repère. Il arrivait que Windows ne l'envoie pas, et l'ancienne restait à l'écran.
- Linux : démarrage et mise à jour plus sûrs, et un message quand les réglages n'ont pas pu être lus.
- Linux : après une erreur imprévue, les captures ouvertes sont enregistrées et un message le dit. « Quitter » n'est plus sans effet quand un guide vient d'être modifié. Un préréglage ne change plus le choix habituel du pointeur.

## 0.5.7 — 20/12/2026

- CROW se met à jour depuis ses réglages : il cherche une nouvelle version sur GitHub, la télécharge, la contrôle, l'installe avec votre accord, puis se rouvre.
- Il peut aussi vérifier à son lancement, une fois par jour au plus. C'est décoché au départ : sans votre demande, CROW n'ouvre aucune connexion.

## 0.5.6 — 20/12/2026

- Page qui défile : un grand blanc dans une page à pied fixe ne fait plus perdre la suite.
- Découpe d'une vidéo : après une pause, l'image affichée est toujours celle du repère. Elle pouvait avoir une image de retard, et la flèche « image suivante » ne rien changer.

## 0.5.5 — 20/12/2026

- L'adresse d'assistance, crow@gulolab.fr, est dans les réglages, sous le numéro de version. Un clic ouvre un message dans votre messagerie.
- .NET 10.0.16, qui corrige des failles de sécurité, remplace la version livrée jusqu'ici.

## 0.5.4 — 20/12/2026

- Sur un écran 1920 × 1080 réglé à 200 %, les fenêtres de CROW ne dépassent plus de l'écran : accueil, vidéo, réglages, guide et assemblage.

## 0.5.3 — 20/12/2026

- `Ctrl+Maj+F8` met la vidéo en pause, puis la reprend. Le raccourci se change ou se retire dans les réglages, et n'apparaît jamais dans la vidéo.

## 0.5.2 — 20/12/2026

- La fenêtre de CROW a deux onglets, « Images » et « Vidéos », dans sa barre de titre. Chacun a ses tuiles, ses options et son historique ; `Ctrl+Tab` passe de l'un à l'autre, et le dernier choisi est retenu.
- La tuile « Filmer » disparaît : l'onglet « Vidéos » filme une zone, une fenêtre, un écran, tous les écrans ou la dernière zone, avec le son, le micro, la webcam, les clics et les touches à portée de clic.
- Bouton « Filmer » dans l'éditeur, à droite de « Capturer ». Il arrête aussi la vidéo en cours.

## 0.5.1 — 20/12/2026

Corrections de la deuxième relecture de sécurité.

- « Reprendre l'image » pouvait garder l'ancienne image dans le fichier, et « Purger » aussi, dans les deux secondes après une capture : elles sont maintenant toujours remplacées.
- Après « Reprendre l'image », une loupe ne montre plus l'ancienne image.
- Décocher la lecture du texte des captures l'arrête aussitôt, même en cours. Le texte d'une capture masquée, purgée ou supprimée sort plus tôt de la recherche.
- Un IBAN suivi d'un autre mot est masqué en entier.
- Un texte lu à l'écran n'est plus recopié dans la notification de Windows.
- Copie, glisser, guide et assemblage s'arrêtent si les derniers masques n'ont pas pu être enregistrés.
- Un projet piégé ne peut plus fermer CROW pendant une recherche, ni occuper l'ordinateur en arrière-plan.
- Un guide de plus de 200 étapes n'abîme plus les captures suivantes.

## 0.5.0 — 20/12/2026

Retrouver, documenter, automatiser.

- Recherche (`Ctrl+F`) dans l'historique : un mot lu dans l'image, une étiquette, un nom ou une date. La lecture se fait sur l'ordinateur et se coupe dans les réglages ; un texte masqué n'y entre jamais.
- Étiquettes sur les captures, par clic droit.
- Guide d'étapes, dans « Nouveau » : une capture à chaque clic, le texte déjà écrit, puis un export en page HTML unique ou en Markdown.
- Assembler des captures : côte à côte, l'une sous l'autre, en grille, avant et après, grille numérotée.
- Reprendre l'image d'une capture annotée en gardant ses annotations.
- Chercher les données sensibles : e-mails, téléphones, cartes, IBAN, numéros de sécurité sociale, adresses IP, mots de passe et clés sont cachés d'un clic. C'est une aide, pas une garantie.
- Ligne de commande : `Crow.exe --help`.
- La fenêtre de CROW prend la hauteur de son historique, jusqu'aux quatre cinquièmes de l'écran ; au-delà, il défile. Une hauteur réglée à la main est gardée.
- L'installeur demande de nouveau s'il faut ouvrir CROW à la fin : case « Ouvrir CROW maintenant », cochée d'avance.

## 0.4.0 — 20/12/2026

Schémas et mise en forme. Version sortie avec la 0.5.0.

- Flèches et lignes reliées aux formes : elles suivent quand une forme bouge. Aimantation avec repères ; `Ctrl` la suspend.
- Calques : choisir, cacher ou verrouiller chaque annotation.
- Tampons, loupe et projecteur.
- Retirer une bande de l'image, la redimensionner, l'entourer d'un cadre ou d'une ombre.
- Thèmes : cinq fournis, et les vôtres.
- Export WebP et PDF.
- « Nouveau » dans la fenêtre de CROW : canevas vierge (`Ctrl+N`), image du presse-papiers (`Ctrl+V`) ou d'un fichier.

## 0.3.4 — 20/12/2026

Fin de la capture complète.

- Page qui défile (`R`) : CROW fait défiler la page et l'assemble en une seule image, en-tête et pied fixes une seule fois. Reprendre la souris laisse défiler à la main.
- Élément (`I`) : choisir un bouton, une image ou un panneau dans une fenêtre.
- Fenêtre (`F`) : elle est prise en entier, même recouverte, avec ses coins arrondis transparents.
- Proportions ou taille exacte, de 1:1 à 1920 × 1080.
- Copier le texte (`X`) d'une zone, lu sur l'ordinateur ; mesurer (`G`) une largeur, une hauteur ou une distance.
- Préréglages : jusqu'à cinq captures préparées, chacune avec son raccourci, envoyées vers l'éditeur, le presse-papiers ou un fichier.

## 0.3.3 — 20/12/2026

- Le dessin en direct apparaît aussi dans la vidéo d'une seule fenêtre.

## 0.3.2 — 20/12/2026

- L'installeur ouvre toujours CROW à la fin : la case « Ouvrir CROW », déjà cochée, se décochait d'un clic.

## 0.3.1 — 20/12/2026

Dessin en direct sur l'écran.

- `Ctrl+Maj+Impr. écran`, ou « Dessiner à l'écran » dans le menu de CROW : crayon, surligneur, flèche, formes, étapes et gomme par-dessus toutes les applications.
- La même touche rend la souris en gardant le dessin ; `Échap` l'efface.
- Captures épinglées : le raccourci des clics qui passent au travers devient `Ctrl+Maj+F9`.
- Une épingle traversante rend le clavier à l'application du dessous, et non à la barre des tâches.
- L'installeur ouvre CROW autrement à la fin : la demande passait parfois inaperçue.

## 0.3.0 — 20/12/2026

Captures épinglées.

- Mode Épingler dans la barre de sélection (`A`), et bouton dans l'éditeur (`Ctrl+E`) : l'image reste au premier plan, là où elle a été prise.
- Molette pour zoomer, `Ctrl+molette` pour l'opacité, double-clic pour éditer, clic du milieu pour fermer.
- Clics qui passent au travers ; `Ctrl+Maj+Impr. écran` ou le menu de CROW pour les reprendre.
- Une capture épinglée est aussi gardée dans l'historique.

## 0.2.0 — 20/12/2026

Filmer l'écran.

- Vidéo d'une zone, d'une fenêtre ou d'un écran, à 30 ou 60 images par seconde, en MP4.
- Son de l'ordinateur et du micro.
- Webcam dans un coin de la vidéo : place, taille et forme au choix.
- Clics et raccourcis clavier visibles dans la vidéo.
- Pause, et cadre autour de la zone filmée. Verrouiller la session met la vidéo en pause ou annule le départ.
- Aperçu, découpe et export en GIF.
- Vidéo reprise après un arrêt brutal, et gardée si le disque se remplit.
- Vidéos dans l'historique, et bouton Filmer dans la fenêtre de CROW.
- Sécurité : un faux programme posé à côté d'un projet ne peut plus être lancé ; une vidéo piégée ne peut plus faire lire hors de l'image ; la tâche administrateur ne dépend plus d'un nom trafiqué.

## 0.1.0 — 19/12/2026

Capturer et annoter.

- Capture d'une zone, d'une fenêtre, d'un écran ou de tous, avec `Impr. écran`, même devant un programme administrateur.
- Loupe, sélection au clavier, pointeur dans l'image, écrans HDR.
- Éditeur : formes, texte, étapes, surligneur, flou, gomme, remplissage, ordre, groupes, rotation et images ajoutées.
- Copie, export, projets `.crow`, sauvegarde automatique et historique.
- Installeur, cinq thèmes.
