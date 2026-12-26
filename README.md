# ProcessLight

Choisis les cœurs du processeur programme par programme, comme avec Process Lasso, sans message au démarrage et sans toucher aux jeux protégés.

Télécharge `ProcessLight.exe` dans la [dernière version publiée](https://github.com/LoicMo43/ProcessLight/releases/latest) et ouvre-le : rien à installer, pas de droits administrateur. Internet ne sert qu'aux mises à jour. Tu peux [vérifier d'où vient le programme](#vérifier-le-programme-téléchargé).

## Utilisation

La barre de gauche sépare ce qui vaut pour un programme de ce qui vaut pour tout le PC :

- **Cœurs, par programme :** la liste des programmes et leurs règles.
- **Threads courts, tout le PC :** un seul réglage de Windows, pour tous les programmes.
- **Ce PC, alimentation :** le nom de ton processeur, et le mode d'alimentation de Windows.
- **Processus, tout le PC :** ce que consomme chaque programme, comme dans le gestionnaire des tâches.
- **Réglages :** démarrage avec Windows, mode sombre ou clair, version de ProcessLight et retour en arrière.

Un point rouge apparaît là où quelque chose ne marche pas. Tu peux passer d'une page à l'autre sans perdre le programme choisi ni un choix pas encore enregistré.

1. Ouvre ProcessLight et lance ton jeu. Il apparaît en haut de la liste.
2. Choisis ses cœurs, puis **Enregistrer**. Un message montre la règle avant et après : rien ne change tant que tu ne confirmes pas. Il s'affiche pour une nouvelle règle comme pour une règle modifiée.
3. Pour un jeu Steam, ProcessLight règle Steam tout seul. La première fois, Steam doit être fermé : clique sur **Redémarrer Steam maintenant**, ou ferme-le quand tu veux et ProcessLight le fera à ce moment-là.
4. Lance le jeu comme d'habitude, puis regarde « Constaté » dans ProcessLight : « Identique au lancement », en vert, veut dire que le jeu a été lancé avec les cœurs demandés.

Ensuite, tu peux changer les cœurs sans redémarrer Steam. Tes options de lancement existantes (`-novid`…) sont gardées.

Si ProcessLight ne peut pas régler un jeu tout seul, il affiche la ligne à coller dans Steam : clic droit sur le jeu > Propriétés > Options de lancement.

**Autres launchers (BSG, Epic, EA, Ubisoft, Battle.net, GOG, Rockstar) :** ProcessLight règle le launcher dès qu'il s'ouvre, et le jeu hérite de ses cœurs.

- ProcessLight doit tourner près de l'horloge quand tu ouvres le launcher et que tu lances le jeu : active « Démarrer avec Windows, sans fenêtre » dans **Réglages**.
- Le launcher peut se fermer dès que le jeu démarre : le jeu garde les cœurs reçus.
- Un launcher n'a qu'un réglage à la fois. Si deux jeux du même launcher ont des cœurs différents, choisis le jeu et clique sur « Régler le launcher pour ce jeu » avant de le lancer.
- Les autres jeux lancés depuis ce launcher auront aussi ces cœurs.
- « Autre… » permet de choisir un launcher absent de la liste.
- Riot n'est pas réglé, par prudence envers Vanguard. Les jeux de l'appli Xbox ne le sont pas non plus, car Windows les démarre par un service.

**Applis ordinaires (Discord, navigateur) :** le réglage s'applique tout de suite, puis à chaque ouverture tant que ProcessLight tourne près de l'horloge.

## Laisser la place au jeu

Un programme lourd ouvert pendant une partie (encodage, compression, compilation…) prend du temps de processeur au jeu. Avec **Seulement quand un jeu est ouvert**, ProcessLight le met pendant la partie sur les cœurs que le jeu n'utilise pas, puis lui rend les siens.

1. Donne d'abord une règle à ton jeu, avec au moins un cœur décoché, par exemple **Sans cœur 0**. Ce cœur servira au programme lourd.
2. Choisis le programme lourd dans la liste, active **Seulement quand un jeu est ouvert**, puis **Enregistrer**.

Pendant la partie, « Demandé » montre les cœurs laissés libres, et « Constaté » ceux que le programme a vraiment. Hors partie, il est « En attente » : ProcessLight relit ses cœurs, sans les changer.

- **Le programme devient plus lent pendant la partie** : c'est le but. Évite cette option pour ce qui doit rester fluide pendant que tu joues, comme la voix ou un enregistrement.
- Compte environ trois secondes après l'ouverture ou la fermeture du jeu.
- Un jeu sans règle, ou réglé sur « Tous », ne laisse aucun cœur libre : rien ne change. Si plusieurs jeux réglés sont ouverts, seuls les cœurs qu'aucun d'eux n'utilise comptent.
- Ce que le programme ouvre pendant la partie le suit, puis est libéré avec lui. Ce qu'il avait ouvert avant sous un autre nom n'est pas touché.
- Si tu quittes ProcessLight pendant la partie, il rend les cœurs avant de se fermer. S'il est arrêté de force, il les rend à sa prochaine ouverture.
- Le jeu n'est pas ouvert ni modifié : ProcessLight voit seulement son nom dans la liste des programmes.

Mesuré sur un portable (i7-9750H, CS2 en local avec le verrou, 7-Zip qui compresse sur 12 threads, 2 passages avec l'option et 2 sans) : 185 FPS en moyenne au lieu de 123, et 84 au lieu de 65 pour le pire 1 %. En échange, 7-Zip n'avait plus que 1,8 cœur au lieu de 7. Sans programme lourd ouvert, avec un autre jeu ou sur un autre processeur, rien n'a été mesuré.

## Verrouiller les cœurs d'un jeu

Un jeu peut reprendre lui-même les cœurs que tu as décochés. Avec **Verrouiller ces cœurs**, Windows le lui refuse. L'option se règle jeu par jeu et elle est éteinte au départ.

Sur la page du jeu, sous « Lancement du jeu », active **Verrouiller ces cœurs**, puis **Enregistrer**. La suite dépend du launcher.

**Jeu Steam :** relance le jeu depuis Steam. « Constaté » doit alors indiquer « avec le verrou ».

**Autre launcher (BSG, Epic, EA, Ubisoft, Battle.net, GOG, Rockstar ou « Autre… ») :**

1. Ferme complètement le launcher, même près de l'horloge.
2. Clique sur **Ouvrir BSG avec le verrou** (le nom du launcher change). Le même choix est dans le menu de l'icône de ProcessLight, près de l'horloge, avec un clic droit.
3. Lance le jeu comme d'habitude. « Constaté » doit alors indiquer « avec le verrou ».

ProcessLight trouve le launcher tout seul : celui qu'il a déjà vu ouvert, sinon celui que Windows dit installé, sinon celui qu'ouvre une icône du Bureau ou du menu Démarrer. Il ne te demande où il est que s'il ne trouve rien, et une seule fois. Il ne crée pas de raccourci et ne change pas ton icône habituelle : ouvert avec elle, le launcher n'a pas le verrou.

Comment ça marche :

- Un petit programme, `ProcessLight.Verrou.exe`, entre dans un groupe Windows (un « job ») limité aux cœurs choisis, démarre le jeu ou le launcher, puis se ferme. Ce qu'il a démarré reste dans ce groupe et ne peut pas en sortir, et ce que ça ouvre y reste aussi.
- Le verrou tient jusqu'à la fermeture du jeu, même si ProcessLight est fermé.
- Si le verrou échoue, le jeu ou le launcher démarre quand même, une seule fois, mais les cœurs décochés peuvent être repris. ProcessLight affiche « Sans verrou », en rouge, avec la raison.
- L'option n'apparaît que si elle a un effet : au moins un cœur décoché, et un launcher que ProcessLight peut régler. Riot et Xbox restent exclus.

Avec un launcher autre que Steam :

- **Le verrou vaut pour tout ce qui sort du launcher** : ses autres jeux, et le navigateur s'il en ouvre un, jusqu'à la fermeture de chacun.
- Un launcher verrouillé garde les mêmes cœurs jusqu'à sa fermeture. Pour un jeu réglé sur d'autres cœurs, ferme le launcher, puis rouvre-le depuis la page de ce jeu.
- Quand le verrou ne prend pas, ProcessLight affiche « Sans verrou », avec la raison :
  - **le launcher était déjà ouvert** quand tu as demandé le verrou : ferme-le complètement, puis recommence ;
  - **un autre programme a démarré le jeu**, un service par exemple : il est nommé si ProcessLight l'a vu. Si ça se reproduit alors que tu lances bien le jeu depuis son launcher, le verrou ne peut pas marcher pour ce jeu ;
  - **le launcher réclame les droits administrateur** : ProcessLight ne les demande jamais, donc le verrou ne peut pas marcher.
- La raison reste affichée une fois le jeu fermé, jusqu'à la partie suivante.
- S'il ne peut pas savoir si le verrou a pris, il affiche « verrou pas constaté », en gris, et jamais de vert.
- ProcessLight voit le verrou en lisant la liste des programmes du groupe. S'il est fermé ou relancé pendant que le launcher est ouvert, le verrou tient toujours, mais il ne peut plus le lire : il affiche « verrou pas constaté ». Ferme le launcher et rouvre-le depuis ProcessLight pour avoir la preuve.
- Si le nombre de threads du PC change (SMT coupé dans le BIOS, par exemple), la règle est « Suspendue » : le launcher s'ouvre avec tous ses cœurs et sans verrou, jusqu'à ce que tu enregistres à nouveau.

Ce qui a été essayé :

- **Counter-Strike 2, avec Steam**, en local, sur un portable à 12 threads, avec « Sans cœur 0 » : pendant une minute, chargement compris, aucun thread du jeu n'a eu droit au cœur 0.
- **Counter-Strike 2, ouvert par un faux launcher verrouillé**, en local et sans VAC (`-insecure`), sur le même portable : le jeu est resté dans le groupe pendant les 18 secondes mesurées, puis après la fermeture du launcher. Le deuxième thread du cœur 0 était occupé à 10 %, contre 63 % dans la même partie sans verrou. Le reste vient des autres programmes.
- **BSG, le vrai launcher**, sur un 9800X3D, avec « Sans SMT » : il s'est ouvert avec le verrou, sans droits administrateur. Aucun jeu n'a encore été lancé depuis lui avec le verrou.
- **Tous les launchers de la liste, avec de faux programmes**, sur le portable, avec « Sans cœur 0 », « Sans SMT » et « Sans SMT ni cœur 0 » :
  - BSG, Epic, EA, Ubisoft, Battle.net, GOG, Rockstar et « Autre… », tous ouverts en même temps : aucun faux jeu n'a pu reprendre un cœur décoché.
  - Le cas d'Escape from Tarkov : le launcher ouvre un anticheat, qui ouvre le jeu, puis les deux premiers se ferment. Le jeu reste verrouillé.
- **Aucun vrai launcher Epic, EA, Ubisoft, Battle.net, GOG ou Rockstar n'a été ouvert avec le verrou.** L'un d'eux peut mal le supporter, par exemple pour se mettre à jour.
- **Pas essayé :** FACEIT, EasyAntiCheat et BattlEye, ni aucun jeu verrouillé sur le 9800X3D. Un anticheat peut voir que le jeu est dans un groupe Windows. Dans le doute, laisse l'option éteinte.
- **Gain de FPS : des résultats contraires, donc rien de promis.** Tout vient de Counter-Strike 2 sur le portable, avec « Sans cœur 0 » :
  - Sur une map de benchmark du Workshop, 3 passages verrouillés et 3 sur tous les cœurs, alternés : 194,9 contre 179,0 FPS de moyenne, soit +8,8 % (entre +6,1 et +11,6 %). Pas de différence démontrée sur le pire 1 %.
  - En parties locales, 6 verrouillées et 6 sur tous les cœurs : l'écart restait dans la marge d'erreur.

## Threads courts, pour tout le PC

Dans la barre de gauche, **Threads courts** ouvre un réglage caché de Windows (`SHORTSCHEDPOLICY`) : sur quels cœurs vont les threads qui ne tournent que très peu de temps. Il vaut pour tous les programmes à la fois, et ProcessLight n'en ouvre aucun pour l'appliquer.

1. Choisis une des six valeurs, puis **Appliquer**. L'effet est immédiat, sans redémarrage.
2. Pour comparer en jeu, active **Comparer en jeu**. Alt+V alterne entre « Tous les processeurs », « Processeurs performants » et « Préférer les processeurs performants ». Alt+X parcourt les six valeurs. Le nombre de bips donne le numéro choisi, et un bip long et grave signale un refus de Windows.
3. **Remettre l'origine** rend à chaque mode de gestion de l'alimentation les valeurs qu'il avait avant ProcessLight, sur secteur et sur batterie.

- **Constaté** est la valeur que Windows annonce en vigueur, pas celle que ProcessLight vient d'écrire.
- Chaque mode de gestion de l'alimentation (« Utilisation normale », « Performances élevées »…) a sa propre valeur. Si tu en changes, même depuis **Ce PC**, ProcessLight le signale en rouge et attend que tu appliques à nouveau.
- Le réglage reste dans Windows quand ProcessLight est fermé. Les raccourcis, eux, ne marchent que s'il tourne, et ces deux combinaisons ne servent alors plus aux autres programmes.
- Microsoft prévoit ce réglage pour les processeurs qui mélangent plusieurs sortes de cœurs. L'auteur de [hsrtsp_power_plan_policy_switcher](https://github.com/sirbardo/hsrtsp_power_plan_policy_switcher), d'où vient l'idée, conseille « Tous les processeurs » pour le jeu et observe un effet surtout sur les AMD X3D avec PBO. À mesurer sur ton PC. Son code est réservé à un usage non commercial : ProcessLight n'en reprend aucune ligne.
- Ce réglage ne fait pas partie des règles exportées.

## Ce PC : processeur et mode d'alimentation

Dans la barre de gauche, **Ce PC** affiche le nom du processeur, son nombre de cœurs et de threads, puis le mode d'alimentation choisi dans Windows.

1. Choisis un mode, puis **Appliquer**. L'effet est immédiat, sans redémarrage ni droits administrateur.
2. **Remettre l'origine** rend le mode qui était choisi avant ton premier changement dans ProcessLight.

- La liste montre les trois modes de Windows 11 (« Meilleure efficacité d'alimentation », « Équilibre », « Performances élevées »), sous leurs noms de la version 24H2, puis les autres modes de gestion que Windows propose sur ce PC. L'un d'eux s'appelle aussi « Performances élevées » : il est suivi de « (mode de gestion) ». Windows 10 n'a que les modes de gestion.
- Sur un portable, un des trois modes de Windows 11 ne vaut que pour la source du moment : choisi sur secteur, il ne change rien sur batterie. Un autre mode de gestion vaut pour les deux.
- ProcessLight montre ce qui est **choisi** dans Windows, qui peut s'en écarter un moment. Le cas le plus courant est l'économiseur d'énergie : tant qu'il est activé, Windows n'applique pas le mode choisi, même sur secteur. La page le signale alors. ProcessLight ne le désactive pas à ta place.
- Le choix reste dans Windows quand ProcessLight est fermé. Changé ailleurs, il est simplement relu : ProcessLight ne le remet pas de force.
- **ProcessLight PowerPlan** est un profil orienté performances, livré avec ProcessLight (`src\ProcessLight.pow`). Il n'est ajouté à Windows que si tu le choisis, et **Remettre l'origine** ou **Tout remettre comme avant** l'en retire. Si tu l'avais déjà ajouté toi-même, ProcessLight utilise le tien et ne le retire pas.
  - Sur secteur, il garde le processeur à pleine vitesse, n'éteint plus l'écran ni l'USB, et le bouton d'alimentation arrête le PC. Il consomme et chauffe davantage.
  - Sur batterie, Windows garde presque partout ses valeurs par défaut.
- Aucun gain de FPS n'est promis : compare avec et sans.

## Processus : ce que consomme chaque programme

Dans la barre de gauche, **Processus** montre tout ce qui est ouvert, Windows et anticheats compris, à la façon du gestionnaire des tâches de Windows 11. Le tableau est mesuré chaque seconde.

- **Trier :** clique sur le titre d'une colonne, puis encore une fois pour inverser l'ordre. Plus une case est colorée, plus le programme consomme.
- **Déplier :** la flèche, un double-clic ou les touches fléchées montrent les processus d'un programme un par un, avec leur numéro.
- **Chercher :** par nom ou par numéro de processus.
- **Choisir ses cœurs :** ouvre la page du programme sélectionné. Le bouton est éteint pour Windows, les anticheats et ce qui tourne en dehors de ta session.

| Colonne | Ce qu'elle montre |
|---|---|
| Cœurs | les cœurs que demande la règle du programme, ou son verdict en rouge si elle ne marche pas |
| Processeur | sa part de tout le processeur |
| Mémoire | celle que le programme est seul à utiliser |
| Lu et écrit | tout ce qu'il lit et écrit : ses fichiers, même ceux que Windows garde en mémoire, et ses échanges avec d'autres programmes. C'est donc souvent plus que l'activité du disque |
| GPU, Moteur GPU | la partie de la carte graphique qu'il occupe le plus, et son nom. Dans une fenêtre étroite, le nom est masqué |

- **Le disque et le réseau ne sont donnés que pour tout le PC**, sous le titre : le disque le plus occupé et la carte réseau la plus occupée. Windows réserve le détail par programme aux administrateurs, et ProcessLight ne demande jamais ces droits.
- Rien n'est mesuré quand la page n'est pas affichée ou que la fenêtre est réduite ou fermée. Si elle reste affichée derrière un jeu, elle continue.
- ProcessLight ne ferme aucun programme et ne change pas leur priorité.

## Importer et exporter ses règles

Dans **Cœurs**, onglet **Règles**, **Exporter…** enregistre toutes tes règles dans un fichier, pour les garder, les passer sur un autre PC ou les partager. **Importer…** montre d'abord ce que contient un fichier, règle par règle : rien ne change avant que tu cliques sur **Importer**. Tes autres règles restent en place.

- **Autre processeur :** « Tous », « Sans cœur 0 », « Sans SMT » et « Sans SMT ni cœur 0 » sont adaptés à celui du PC. Des cœurs choisis un par un ne peuvent pas l'être : la règle arrive suspendue, et tu choisis ses cœurs.
- **Décochées d'office :** les règles qui demandent une décision, par exemple un jeu protégé ici mais présenté comme une simple appli dans le fichier.
- **Refusées :** Windows, anticheats, launchers et fichiers mal formés. Un jeu connu reste toujours un jeu protégé.
- **Verrou :** il suit la règle du jeu, et l'import l'annonce avec « avec verrou ».
- Le fichier contient le nom des programmes, leurs cœurs et l'emplacement des launchers choisis avec « Autre… ». Ton nom de session Windows en est retiré s'il apparaît dans cet emplacement.

## Mises à jour

Quand une nouvelle version est publiée, **Mise à jour disponible** apparaît en bas à gauche, et dans le menu de l'icône près de l'horloge. Clique dessus pour lire ce qui change, puis sur **Installer et redémarrer**. Tes règles restent en place, et un jeu déjà lancé garde ses cœurs.

- ProcessLight cherche au démarrage, puis toutes les 10 minutes si sa fenêtre est affichée, toutes les 6 heures si elle est réduite ou fermée. **Chercher une mise à jour**, dans **Réglages**, cherche tout de suite.
- Rien n'est téléchargé avant que tu cliques sur **Installer et redémarrer**.
- Il refuse un fichier dont l'empreinte n'est pas celle annoncée par GitHub, ou qui n'est pas la version annoncée. L'ancienne version reste alors en place.
- Si Windows refuse d'ouvrir la nouvelle version, l'ancienne reprend sa place toute seule.
- Le dossier de ProcessLight doit être modifiable sans droits administrateur : le Bureau convient, pas `Program Files`.

## Vérifier le programme téléchargé

Chaque version publiée après la 1.4.0 est compilée par GitHub, à partir du code visible ici, et accompagnée d'une **preuve d'origine**. Avec [GitHub CLI](https://cli.github.com), depuis le dossier du téléchargement :

```powershell
gh attestation verify ProcessLight.exe --repo LoicMo43/ProcessLight
```

- La commande échoue si le fichier a été modifié ou s'il vient d'ailleurs.
- La preuve dit d'où vient le programme. Elle ne garantit pas qu'il est sans défaut.
- Ce n'est pas une signature Windows : au premier lancement, Windows peut afficher « Éditeur inconnu ».

## Ce que ProcessLight fait et ne fait pas

| | Appli | Launcher (hors Steam, Riot, Xbox) | Jeu protégé | Anticheat, Windows |
|---|---|---|---|---|
| Lit son nom et sa charge dans la liste globale et les compteurs de Windows, sans l'ouvrir | oui | oui | oui | oui, montrés seulement dans **Processus**, ou s'il a démarré un jeu réglé |
| Demande à Windows dans quel dossier il est rangé, sans l'ouvrir | oui | oui | oui | non |
| Lit l'icône de son fichier `.exe` sur le disque, pour la liste | oui | oui | jamais | jamais |
| L'ouvre pour régler ses cœurs | seulement si tu lui donnes une règle\* | seulement si un de ses jeux a une règle\* | jamais | jamais |

\* Ou s'il a été ouvert, pendant une partie, par une appli réglée avec **Seulement quand un jeu est ouvert** : il est né avec ses cœurs réduits, et ProcessLight l'ouvre pour lui rendre les siens.

- L'icône d'un jeu est la petite image que Steam garde dans son propre dossier : aucun fichier du jeu n'est lu. Un jeu que Steam ne connaît pas sur ce PC garde la première lettre de son nom.
- Aucun pilote, aucune injection, aucun overlay, rien de caché.
- Sur internet, il lit seulement la dernière version publiée sur GitHub. Il n'envoie rien sur ton PC, tes jeux ou tes règles.
- Dans Steam, ProcessLight ne modifie que les options de lancement des jeux qui ont une règle, et seulement quand Steam est fermé. Avant chaque modification, il copie le fichier dans `%APPDATA%\ProcessLight\sauvegarde-steam`.
- Dans Windows, ProcessLight ne modifie que trois réglages : son démarrage avec Windows, avec le bouton de **Réglages**, le mode d'alimentation, avec les boutons de **Ce PC**, qui ajoutent aussi son profil si tu le choisis, et les threads courts, seulement quand tu cliques sur **Appliquer** ou **Remettre l'origine**, que tu utilises ses raccourcis ou que tu remets tout comme avant.
- Un seul fichier du code ouvre d'autres programmes, `src\Affinity.cs`, et il refuse les anticheats connus et tout programme reconnu comme un jeu, même si sa règle dit « Appli ».
- Le verrou, si tu l'actives, démarre le jeu à la place de Steam, ou le launcher à la place de son icône habituelle, et n'agit que sur lui-même. Il n'ouvre ni ne modifie le jeu ensuite. Pour un launcher, ProcessLight garde seulement le droit de lire la liste des programmes du groupe.
- Un anticheat peut toujours voir que le jeu tourne sur moins de cœurs. Aucun éditeur d'anticheat ne garantit officiellement que c'est accepté.

### Comment un jeu est reconnu

Un programme est classé « Jeu protégé » dans un de ces trois cas :

- **ProcessLight le connaît**, comme Counter-Strike 2 ou Escape from Tarkov. Ce classement ne se change pas.
- **Un launcher l'a lancé** : Steam, Epic, BSG, Riot, etc. Il le reste si le launcher se ferme ensuite.
- **Il est rangé avec les jeux d'un launcher**, même si ce launcher n'a jamais été vu ouvert. ProcessLight lit pour ça la liste que Steam, Epic, GOG et Ubisoft tiennent sur ton PC. Pour un jeu Steam, il y prend aussi son nom et son numéro.

EA, Battle.net, Rockstar, Riot, BSG et Xbox n'ont pas de liste que ProcessLight puisse lire à coup sûr. Leurs jeux qu'il ne connaît pas ne sont reconnus que s'il a vu leur launcher ouvert. Sinon, choisis « Jeu protégé » toi-même avant d'enregistrer.

- Pour un jeu reconnu, « Appli » ne se choisit pas. Une ancienne règle « Appli » n'a plus d'effet sur lui : sa page affiche « Sans effet » et propose de l'enregistrer en « Jeu protégé ». S'il était déjà réglé et ouvert, il garde ses cœurs jusqu'à sa fermeture.
- Les dossiers de jeux contiennent aussi des logiciels, et un launcher peut ouvrir un navigateur. « Appli » reste possible pour ceux que ProcessLight connaît : navigateurs, Discord, Spotify, OBS, Wallpaper Engine, Lossless Scaling, SteamVR, Blender, etc. (liste `Software` dans `src\Catalog.cs`). Un autre logiciel rangé avec les jeux est traité comme un jeu.
- Un fichier rangé avec les jeux ne peut pas être choisi comme launcher avec « Autre… ».
- Pendant qu'un jeu Steam tourne, un programme dont ProcessLight n'a pas vu l'origine est aussi classé « Jeu protégé ». Ce n'est qu'un doute : tu peux choisir « Appli ».
- Beaucoup de programmes s'appellent `Launcher.exe`. Il n'est pris pour celui de Rockstar que dans le dossier `Rockstar Games\Launcher`. Ailleurs, c'est un programme comme un autre, et sa règle ne vaut que pour celui de ce dossier.

## Est-ce que ça marche vraiment ?

Chaque programme réglé n'a qu'un statut, en haut de sa page : les threads **demandés** par la règle, et ceux qui ont été **constatés**, avec l'heure.

| Verdict | Ce que ça veut dire |
|---|---|
| **Identique** (vert) | appli : constaté égal à demandé, relu sans cesse |
| **Identique au lancement** (vert) | jeu protégé : il a reçu les cœurs demandés en démarrant. Il n'est pas relu pendant la partie. |
| **En attente** (gris) | rien à comparer : programme fermé, jeu à relancer, ou appli limitée seulement pendant une partie |
| **Pas de preuve** (gris) | le launcher est réglé, mais son lien avec le jeu ou son verrou n'a pas pu être vu ; ou un autre programme que le fichier de lancement a démarré le jeu Steam |
| **Différent, Refusé, Suspendue, Sans effet, Bloqué** (rouge) | la règle n'est pas appliquée, avec la raison |
| **Sans verrou** (rouge) | le jeu ou son launcher a démarré sans le verrou que tu voulais, avec la raison si elle est connue. Reste affiché après la partie, jusqu'à la suivante |

Un verdict rouge se voit aussi sans ouvrir la page du programme :

- dans la liste, avec un point rouge et le mot du verdict ;
- sur l'icône près de l'horloge, qui prend un point rouge même si la fenêtre est fermée. Si les notifications de Windows sont activées, l'une d'elles l'annonce, une seule fois par problème. Clique dessus pour ouvrir la bonne page.

D'où vient le constat :

| | Ce qui est constaté | Quand |
|---|---|---|
| Applis | leurs cœurs réels, relus dans Windows, processus par processus | toutes les 1 à 3 secondes |
| Jeux Steam | les cœurs donnés au jeu, et si le verrou a pris, notés par le fichier qui le lance | à chaque lancement |
| Jeux des autres launchers | les cœurs réels du launcher, puis ceux que le jeu a reçus de lui, notés quand on le voit démarrer. Pour le verrou, la liste que Windows tient des programmes du groupe | à chaque lancement |

- Si un autre outil, comme Process Lasso, remet d'autres cœurs, ProcessLight les corrige trois fois, puis affiche les cœurs réels en rouge.
- Si le processeur change (SMT coupé dans le BIOS, par exemple), les règles sont suspendues au lieu de viser de mauvais cœurs.
- Le pourcentage sous chaque thread montre la charge du PC en direct. Pendant une partie, les cœurs décochés doivent être nettement plus calmes.

**Limites :**

- ProcessLight n'ouvre pas les jeux protégés, donc il ne peut pas voir si un jeu change ses propres cœurs après son lancement. C'est pour ça qu'il écrit « pas relu pendant la partie ». Le verrou, lui, empêche le jeu de le faire.
- Pour un jeu Steam, il regarde quel programme l'a démarré. Si ce programme s'est fermé avant d'être vu, il ne reste que l'heure : le jeu doit s'être ouvert dans les trois minutes après le lancement noté.

Et un réglage bien appliqué n'est pas forcément un gain : compare les FPS et les 0,1 % low avec et sans.

## Quand quelque chose ne marche pas

- Si ProcessLight n'arrive pas à lire ou à écrire un fichier, il continue avec le reste. La raison est affichée dans **Réglages**, sous « Problèmes détectés », et disparaît dès que c'est réglé.
- Une erreur imprévue est aussi notée dans `journal.txt`, avec les détails qui permettent de la corriger. Ce fichier reste sur ton PC et ne dépasse pas 200 Ko.

ProcessLight range tout dans `%APPDATA%\ProcessLight` :

| Fichier | Contenu |
|---|---|
| `regles.json` | tes règles |
| `lancement\` | les fichiers que Steam ou ProcessLight appelle pour lancer un jeu ou un launcher avec ses cœurs, la trace du dernier lancement, et `ProcessLight.Verrou.exe` si une règle utilise le verrou |
| `launchers.json` | où sont les launchers de tes règles, pour les rouvrir sans te le demander |
| `sauvegarde-steam\` | les fichiers de Steam, copiés avant chaque modification |
| `coeurs-origine.json` | les cœurs qu'avaient les programmes ouverts avant leur règle |
| `threads-courts.json` | ton choix pour les threads courts, et les valeurs d'origine |
| `alimentation.json` | le mode d'alimentation d'origine, tant qu'il n'est pas remis |
| `tout-remettre.json` | « Tout remettre comme avant », tant que ce n'est pas terminé |
| `alertes.txt` | les problèmes déjà annoncés |
| `journal.txt` | les erreurs imprévues |

## Revenir en arrière

**Avant de supprimer ProcessLight, clique sur « Tout remettre comme avant… » dans Réglages.** Sinon Steam cherche un fichier absent et le jeu ne démarre pas.

1. La page montre ce qui va changer, et propose d'exporter tes règles. Rien n'est fait avant que tu confirmes.
2. ProcessLight supprime tes règles et rend leurs cœurs aux programmes ouverts. Il remet les threads courts et le mode d'alimentation d'origine, coupe Alt+V et Alt+X, supprime les raccourcis qu'il a créés sur le Bureau, et retire sa ligne des options de lancement Steam. Il désactive le démarrage avec Windows en dernier.
3. Si Steam est ouvert, clique sur **Redémarrer Steam maintenant**, ou ferme-le quand tu veux : ProcessLight termine à ce moment-là, même s'il a été relancé entre-temps. D'ici là, tes jeux démarrent avec tous leurs cœurs.
4. Quand plus rien ne dépend de lui, la page annonce « Vous pouvez supprimer ProcessLight » et donne les emplacements à supprimer.

- Un jeu protégé déjà ouvert garde ses cœurs jusqu'à sa fermeture, car ProcessLight ne l'ouvre pas. Un launcher verrouillé aussi, avec tout ce qu'il a ouvert, car un verrou ne se retire pas : la page te demande de le fermer.
- ProcessLight ne sait pas modifier une ligne que tu as changée toi-même, ni un jeu que tu as ajouté à Steam à la main. La page les cite et explique quoi effacer.
- Une étape refusée s'affiche en rouge avec la raison. ProcessLight la retente tout seul.
- Si tu enregistres une règle ou que tu règles à nouveau les threads courts ou le mode d'alimentation avant la fin, tu continues avec ProcessLight : il garde ce choix et le démarrage avec Windows.
- Un raccourci « (ProcessLight) » que tu as déplacé hors du Bureau reste à supprimer à la main.

### Supprimer une seule règle

Sur sa page, clique sur **Supprimer la règle**, puis confirme : rien ne part avant. C'est sans risque, même si Steam est ouvert. Une appli ouverte retrouve les cœurs qu'elle avait avant la règle, même si ProcessLight a été relancé ou mis à jour depuis. S'il ne les connaît pas, il lui rend tous les cœurs.

Les fichiers de la règle partent avec elle : la trace du dernier lancement, son raccourci sur le Bureau, l'icône gardée pour une appli, l'emplacement du launcher et `ProcessLight.Verrou.exe` si aucune autre règle ne s'en sert, et ce qui était noté sur ses programmes. Ceux que les versions d'avant laissaient sont effacés aussi, à l'ouverture de ProcessLight.

- **Un jeu Steam garde son fichier de lancement jusqu'à la fermeture de Steam.** Steam l'appelle encore : l'effacer plus tôt empêcherait le jeu de démarrer. D'ici là, le jeu démarre avec tous ses cœurs.
- Si tu as collé la ligne de ProcessLight à la main d'une façon qu'il ne reconnaît pas, ou dans un jeu ajouté à Steam à la main, il te demande de l'effacer, puis fait le reste.
- Si une ancienne ligne de ProcessLight revient dans Steam, par exemple avec une copie de `sauvegarde-steam` remise à la main, ProcessLight remet le fichier qu'elle appelle pour que le jeu démarre avec tous ses cœurs, puis retire la ligne dès que Steam est fermé. Il doit être ouvert pour le faire.
- `sauvegarde-steam` reste : ce sont les copies de tes fichiers Steam entiers, avec les options de tous tes jeux, pas seulement celui de la règle.

## Si tu utilisais Winlight

ProcessLight est le nouveau nom de Winlight. Quitte l'ancienne version depuis son icône près de l'horloge, puis ouvre `ProcessLight.exe` : il reprend tes règles et le démarrage avec Windows.

- Les options de lancement Steam passent au nouveau nom dès que Steam est fermé. D'ici là, les jeux démarrent avec les cœurs choisis dans Winlight.
- Ne supprime `%APPDATA%\Winlight` qu'une fois Steam réglé.
- Si tu avais créé un raccourci « (Winlight) » pour un launcher, supprime-le : ProcessLight ouvre le launcher lui-même.

## Développement

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Test
```

Le script utilise le compilateur C# livré avec Windows (C# 5, .NET Framework 4.8). Les tests lancent de faux jeux et launchers, puis vérifient leurs cœurs réels.

| Fichier | Rôle |
|---|---|
| `src\ProcessScanner.cs` | liste des programmes et leur emplacement, sans en ouvrir aucun |
| `src\Catalog.cs` | jeux, launchers et anticheats connus, et classement |
| `src\GameFolders.cs` | jeux reconnus à leur dossier |
| `src\Affinity.cs` | seul endroit qui ouvre ou modifie un autre programme |
| `src\Engine.cs` | lit les programmes ouverts et leur applique les règles |
| `src\Icons.cs` | icônes de la liste, sans lire aucun fichier de jeu |
| `src\Usage.cs` | ce que consomme chaque programme, entre deux mesures |
| `src\Counters.cs` | compteurs de Windows : carte graphique, disque et réseau |
| `src\ProcessPage.cs` | la page « Processus » : tri, recherche, lignes dépliées |
| `src\Originals.cs` | cœurs d'origine, gardés sur le disque |
| `src\Rules.cs` | sauvegarde et fichiers de lancement |
| `src\verrou\Verrou.cs` | le verrou, petit programme à part, rangé dans `ProcessLight.exe` |
| `src\LockGroups.cs` | groupes où entrent les launchers verrouillés, et lecture de ce qu'ils contiennent |
| `src\RuleFile.cs` | import et export, contrôle des fichiers reçus |
| `src\Proof.cs` | compare demandé et constaté, seul endroit qui décide du verdict |
| `src\Watch.cs` | un passage de surveillance, fenêtre ouverte ou fermée |
| `src\Alerts.cs` | décide quand prévenir, une seule fois par problème |
| `src\Journal.cs` | erreurs imprévues, dans un fichier de taille limitée |
| `src\Reset.cs` | tout remettre comme avant |
| `src\Steam.cs` | où est Steam, ses jeux installés, son redémarrage |
| `src\SteamConfig.cs` | réglage automatique des options de lancement Steam |
| `src\ShortThreads.cs` | threads courts : valeurs, choix, retour à l'origine |
| `src\Processor.cs` | nom du processeur |
| `src\PowerModes.cs` | mode d'alimentation : liste, choix, retour à l'origine |
| `src\PowerPlan.cs` | seul endroit qui modifie l'alimentation de Windows |
| `src\ProcessLight.pow` | le profil d'alimentation « ProcessLight PowerPlan » |
| `src\Hotkeys.cs` | Alt+V et Alt+X |
| `src\Updater.cs` | mises à jour, seul endroit qui va sur internet |
| `src\Disk.cs` | lit et écrit les petits fichiers, jamais à moitié |
| `src\Tray.cs` | icône près de l'horloge et notifications |
| `src\Theme.cs` | couleurs du mode sombre et du mode clair, et choix gardé |
| `src\MainWindow.*`, `src\App.cs` | interface, démarrage |

Pour les essais, sans toucher aux vrais réglages : `--donnees <dossier>` range tout ailleurs (règles, cœurs d'origine, journal), `--steam <dossier>` règle un faux dossier Steam sans jamais regarder le vrai, `--fond` démarre sans fenêtre et `--maj <adresse>` cherche les mises à jour ailleurs que sur GitHub. Les threads courts et le mode d'alimentation, eux, sont toujours ceux du PC.

Pour voir tous les écrans sans ouvrir ProcessLight :

```powershell
.\build.ps1 -SansLivrer
.\obj\ProcessLightTests.exe --apercu .\obj\ecrans
.\obj\ProcessLightTests.exe --apercu .\obj\ecrans-clairs clair
```

**Publier une version**, avec git et GitHub CLI (`gh`) installés et connectés :

```powershell
powershell -ExecutionPolicy Bypass -File .\publier.ps1 -Version 1.4.0 -Notes "- Ce qui change"
```

Le script change le numéro de version, lance les tests et envoie le code. GitHub compile et teste à son tour (`.github\workflows\compiler.yml`), puis crée la preuve d'origine. Le script contrôle cette preuve, publie le programme compilé par GitHub, puis vérifie ce que GitHub propose. Le dépôt est écrit dans `src\Updater.cs` et doit être public.

## Licence

[MIT](LICENSE) : chacun peut utiliser, modifier et redistribuer ProcessLight, même dans un produit payant, à condition de garder le texte de la licence. Il est fourni sans garantie.
