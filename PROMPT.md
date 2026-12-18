# Rôle

Tu es à la fois product manager senior et architecte logiciel Windows, spécialiste de la capture d'écran, de l'encodage vidéo et des éditeurs graphiques. Tu écris pour un agent de développement qui implémentera le produit sans pouvoir te poser de questions.

# Objectif

Produire les quatre documents de conception de **CROW** (*Capture, Record, Overlay, Write*), un logiciel de bureau Windows de capture et d'annotation au niveau fonctionnel de Snagit (TechSmith) :

1. `docs/PRD.md`
2. `docs/ARCHITECTURE.md`
3. `docs/ROADMAP.md`
4. `docs/PLAN.md`

N'écris aucun code applicatif dans cette mission. Arrête-toi une fois les quatre documents livrés et relus.

# Contexte

- Cible : Windows 11 x64, utilisateur individuel, interface en français, textes externalisés pour traduction.
- Dépôt vide. SDK .NET 10 et 11 ainsi que Node 24 installés ; ni Rust ni FFmpeg.
- Développement par un agent de code, validé par une seule personne : privilégier une pile simple, peu de dépendances et des incréments testables à la main.
- Fonctionnement 100 % local : pas de compte, pas de télémétrie, aucun envoi réseau sans action explicite.
- Snagit sert de référence fonctionnelle uniquement. Ne reprends ni son nom, ni ses icônes, ni ses gabarits, ni son habillage.

# Périmètre fonctionnel demandé

Le nom définit les quatre piliers du produit : **C**apture, **R**ecord, **O**verlay, **W**rite. Ils structurent le PRD, les modules de l'architecture et les menus de l'interface ; déclenchement et bibliothèque sont des fonctions transverses.

**Déclenchement**
- `Impr. écran` est le raccourci global par défaut ; il ouvre le sélecteur de capture.
- Raccourcis reconfigurables par mode, avec détection des conflits. Icône de zone de notification, lancement au démarrage en option.

**Capture — image**
- Modes : zone libre, fenêtre, élément d'interface sous le curseur, écran au choix, tous les écrans, dernière zone, défilement (pages et listes longues), retardée.
- Sélecteur : surbrillance automatique de la fenêtre survolée, loupe, dimensions en pixels, ajustement au clavier, ratio ou taille fixe, curseur inclus ou non.
- Préréglages : mode + options + destination associés à un raccourci.

**Record — enregistrement vidéo**
- Zone, fenêtre ou écran ; son système et micro, séparément ou ensemble ; webcam incrustée.
- Compte à rebours, pause et reprise, découpe du début, de la fin et d'un passage ; export MP4 et GIF.

**Write — éditeur, annotations et schémas**
- Annotations vectorielles toujours modifiables : flèches, lignes, formes, texte, bulles, étapes numérotées, surligneur, dessin libre, tampons, loupe, projecteur.
- Schémas : formes reliées par des connecteurs qui suivent les formes déplacées, alignement, aimantation, groupes, calques.
- Image : recadrage, redimensionnement, rotation, bordure, ombre, suppression d'une bande horizontale ou verticale, flou, pixellisation, masquage opaque, incrustation d'autres images.
- Styles et thèmes réutilisables, annulation illimitée pendant la session, projet rouvrable avec ses calques.
- Export PNG, JPG, WebP, PDF ; copie dans le presse-papiers ; glisser-déposer vers une autre application.

**Overlay** : couvre les quatre sens du terme
1. Overlay de sélection affiché pendant la capture.
2. Capture épinglée, flottante au premier plan, avec opacité, zoom et clic traversant.
3. Dessin en direct sur l'écran, y compris pendant un enregistrement.
4. Incrustations vidéo : webcam, clics de souris, touches pressées, barre de contrôle (cette dernière absente de la vidéo produite).

**Bibliothèque**
- Historique local consultable, recherche, étiquettes, sauvegarde automatique, récupération après plantage.

# Améliorations à évaluer

Pour chacune, tranche : MVP, version ultérieure ou rejet, avec une justification d'une phrase fondée sur la valeur et l'effort.

- OCR local : copier le texte d'une zone, rechercher dans le texte des captures.
- Détection locale des données sensibles (e-mails, IBAN, clés d'API, numéros de carte), proposées au masquage.
- Capture d'étapes : chaque clic produit une capture numérotée, exportée en guide Markdown, HTML ou PDF.
- Pipette de couleur et règle de mesure en pixels.
- Comparaison avant/après de deux captures.
- Réédition du texte reconnu dans l'image.
- Modèles de mise en page pour combiner plusieurs captures.
- Ligne de commande pour automatiser les captures.

Ajoute au maximum cinq idées personnelles, seulement si elles apportent un avantage net face à Snagit, ShareX, Greenshot et l'Outil Capture de Windows. Signale-les comme propositions.

# Contraintes techniques à traiter explicitement

Vérifie ces points dans la documentation officielle. Ce que la documentation ne tranche pas devient un prototype à réaliser au premier jalon, avec un critère de réussite et une solution de repli.

1. **Touche `Impr. écran`** : Windows 11 l'attribue par défaut à l'Outil Capture. Définis la détection du conflit, le parcours de premier lancement (modification avec accord de l'utilisateur ou renvoi vers le bon réglage), la restauration à la désinstallation et le repli si la touche reste indisponible.
2. **Écrans multiples à mises à l'échelle différentes** : coordonnées exactes au pixel, y compris en coordonnées négatives.
3. **HDR** : conversion correcte vers SDR, sans image délavée.
4. **Capture moderne** (`Windows.Graphics.Capture`) : bordure système, droits nécessaires pour la retirer selon l'empaquetage, curseur, et exclusion des fenêtres de CROW.
5. **Cas refusés par Windows** : contenu protégé, fenêtres élevées, bureau sécurisé. Message clair, jamais d'image noire silencieuse.
6. **Contenu éphémère** : menus et infobulles doivent rester capturables ; figer l'image avant d'afficher l'overlay.
7. **Vidéo** : synchronisation audio/image sur la durée, pauses, changement de périphérique, encodage matériel avec repli logiciel, disque plein, fichier récupérable après un arrêt brutal.
8. **Masquage irréversible** : l'export aplati ne contient ni les pixels d'origine, ni les calques, ni de métadonnées révélatrices. Précise que le fichier projet, lui, conserve l'original, et propose une option pour le purger.
9. **Vie privée** : indicateur visible pendant l'enregistrement ; touches pressées affichées uniquement sur activation, jamais journalisées.
10. **Licences** : liste chaque dépendance avec sa licence et les obligations de redistribution, codecs compris.

# Hypothèse de pile technique

Point de départ : .NET 10, WPF, `Windows.Graphics.Capture`, Media Foundation, OCR Windows. Compare-la brièvement à deux alternatives crédibles, puis tranche une seule fois. Ne change de pile que si un critère mesurable le justifie.

# Contenu attendu

**PRD.md** — le quoi et le pourquoi
- Problème, utilisateurs cibles, principes produit, non-objectifs.
- Tableau de parité : fonction, Snagit, CROW, version visée.
- Exigences numérotées (`CAP-01`, `REC-01`, `OVL-01`, `WRT-01` pour les quatre piliers ; `TRG-01` et `LIB-01` pour le déclenchement et la bibliothèque), avec priorité Must/Should/Could et critères d'acceptation vérifiables de type Étant donné / Quand / Alors pour chaque Must.
- Parcours clés : premier lancement, capture annotée puis collée, enregistrement, capture épinglée.
- Exigences non fonctionnelles chiffrées avec leur méthode de mesure : délai entre touche et overlay, mémoire au repos, images perdues, dérive audio, accessibilité clavier, contraste.
- Risques et questions ouvertes.

**ARCHITECTURE.md** — le comment
- Vue d'ensemble, modules, responsabilités et dépendances, en diagrammes Mermaid.
- Séquences : `Impr. écran` jusqu'à l'éditeur, et enregistrement vidéo complet.
- Modèle du document d'annotation, annulation/rétablissement, format de projet versionné et migrations.
- Modèle de threads, cycle de vie des ressources GPU, coordonnées et mise à l'échelle.
- Stockage, réglages, journaux sans contenu sensible, gestion d'erreurs, modèle de menaces court.
- Arborescence du dépôt, empaquetage, signature, mise à jour, désinstallation.
- Décisions structurantes : contexte, choix, alternatives rejetées, conséquences.
- Stratégie de test : automatisable d'une part, vérification manuelle sur matériel réel d'autre part.

**ROADMAP.md** — le quand
- Jalons ordonnés par risque puis par valeur : M0 prototypes techniques, M1 MVP capture + annotation utilisable au quotidien, puis la suite.
- Pour chaque jalon : objectif, exigences couvertes par identifiant, dépendances, critère de sortie démontrable, éléments repoussés.
- Pas de dates calendaires ; taille relative S/M/L/XL.

**PLAN.md** — l'exécution
- Détail complet de M0 et M1 ; niveau épopée pour les jalons suivants.
- Chaque tâche comporte : identifiant, objectif, exigences liées, fichiers concernés, dépendances, étapes, vérification (commande ou geste manuel avec résultat attendu), définition de terminé.
- Une tâche tient dans une session d'agent et laisse l'application compilable et lançable.
- Tâches parallélisables signalées. Cases à cocher pour le suivi.

# Méthode

1. Vérifie les fonctions actuelles de Snagit et les API Windows dans les sources officielles ; cite les URL. Marque « à vérifier » ce que tu n'as pas pu confirmer.
2. Rédige dans l'ordre PRD, ARCHITECTURE, ROADMAP, PLAN.
3. Tranche les choix courants et consigne-les dans une section « Hypothèses ». Ne pose une question que si la réponse changerait l'architecture.
4. Relis l'ensemble et corrige les incohérences.

# Règles de conception

- Solution la plus simple qui satisfait l'exigence : API Windows et bibliothèque standard avant toute dépendance.
- Pas d'abstraction, de système de plugins ni de service réseau sans exigence qui le réclame.
- Le MVP reste court : toute fonction absente du parcours « capturer, annoter, partager » doit justifier sa présence en M1.
- Aucune fonction demandée ne disparaît en silence : elle est planifiée, ou écartée avec sa raison.

# Critères de réussite

- Chaque fonction du périmètre demandé correspond à au moins une exigence du PRD, et chaque exigence est rattachée à un jalon ou explicitement écartée.
- Chaque exigence Must de M0 et M1 est couverte par au moins une tâche du PLAN.
- Les dix contraintes techniques ont chacune une réponse ou un prototype dans ARCHITECTURE.md.
- Noms, identifiants et versions sont identiques dans les quatre documents.
- Aucun critère vague (« rapide », « intuitif ») sans mesure ou test associé.

# Format de sortie

Quatre fichiers Markdown en français, identifiants et noms d'API en anglais. Phrases directes, tableaux pour les données comparables, aucun remplissage. Termine par un message de quinze lignes maximum : décisions principales, trois risques majeurs, points non vérifiés, première tâche à lancer.
