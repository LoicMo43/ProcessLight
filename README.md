# ProcessLight

Choisis les cœurs du processeur programme par programme, comme avec Process Lasso, sans message au démarrage et sans toucher aux jeux protégés.

Télécharge `ProcessLight.exe` dans la [dernière version publiée](https://github.com/LoicMo43/ProcessLight/releases/latest) et ouvre-le : rien à installer, pas de droits administrateur. Internet ne sert qu'aux mises à jour.

## Utilisation

La barre de gauche sépare ce qui vaut pour un programme de ce qui vaut pour tout le PC :

- **Cœurs, par programme :** la liste des programmes et leurs règles.
- **Threads courts, tout le PC :** un seul réglage de Windows, pour tous les programmes. Un point rouge le signale si Windows n'utilise plus la valeur demandée.
- **Réglages :** démarrage avec Windows et version de ProcessLight.

Tu peux passer de l'une à l'autre sans perdre le programme choisi ni un choix pas encore enregistré.

1. Ouvre ProcessLight et lance ton jeu. Il apparaît en haut de la liste.
2. Choisis ses cœurs, puis **Enregistrer**.
3. Pour un jeu Steam, ProcessLight règle Steam tout seul. La première fois, Steam doit être fermé : clique sur **Redémarrer Steam maintenant**, ou ferme-le quand tu veux et ProcessLight le fera à ce moment-là.
4. Lance le jeu comme d'habitude, puis regarde « Constaté » dans ProcessLight : « Identique », en vert, veut dire que le jeu a été lancé avec les cœurs demandés.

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

## Threads courts, pour tout le PC

Dans la barre de gauche, **Threads courts** ouvre un réglage caché de Windows (`SHORTSCHEDPOLICY`) : sur quels cœurs vont les threads qui ne tournent que très peu de temps. Il vaut pour tous les programmes à la fois, et ProcessLight n'en ouvre aucun pour l'appliquer.

1. Choisis une des six valeurs, puis **Appliquer**. L'effet est immédiat, sans redémarrage.
2. Pour comparer en jeu, active **Comparer en jeu**. Alt+V alterne entre « Tous les processeurs », « Processeurs performants » et « Préférer les processeurs performants ». Alt+X parcourt les six valeurs. Le nombre de bips donne le numéro choisi, et un bip long et grave signale un refus de Windows.
3. **Remettre l'origine** rend à chaque mode d'alimentation les valeurs qu'il avait avant ProcessLight, sur secteur et sur batterie.

- **Constaté** est la valeur que Windows annonce en vigueur, pas celle que ProcessLight vient d'écrire.
- Chaque mode d'alimentation de Windows a sa propre valeur. Si tu changes de mode, ProcessLight le signale en rouge et attend que tu appliques à nouveau.
- Le réglage reste dans Windows quand ProcessLight est fermé. Les raccourcis, eux, ne marchent que s'il tourne, et ces deux combinaisons ne servent alors plus aux autres programmes.
- Microsoft prévoit ce réglage pour les processeurs qui mélangent plusieurs sortes de cœurs. L'auteur de [hsrtsp_power_plan_policy_switcher](https://github.com/sirbardo/hsrtsp_power_plan_policy_switcher), d'où vient l'idée, conseille « Tous les processeurs » pour le jeu et observe un effet surtout sur les AMD X3D avec PBO. À mesurer sur ton PC. Son code est réservé à un usage non commercial : ProcessLight n'en reprend aucune ligne.
- Ce réglage ne fait pas partie des règles exportées.

## Importer et exporter ses règles

Dans **Cœurs**, onglet **Règles**, **Exporter…** enregistre toutes tes règles dans un fichier, pour les garder, les passer sur un autre PC ou les partager. **Importer…** montre d'abord ce que contient un fichier, règle par règle : rien ne change avant que tu cliques sur **Importer**. Tes autres règles restent en place.

- **Autre processeur :** « Tous », « Sans cœur 0 », « Sans SMT » et « Sans SMT ni cœur 0 » sont adaptés à celui du PC. Des cœurs choisis un par un ne peuvent pas l'être : la règle arrive suspendue, et tu choisis ses cœurs.
- **Décochées d'office :** les règles qui demandent une décision, par exemple un jeu protégé ici mais présenté comme une simple appli dans le fichier.
- **Refusées :** Windows, anticheats, launchers et fichiers mal formés. Un jeu connu reste toujours un jeu protégé.
- Le fichier contient le nom des programmes, leurs cœurs et l'emplacement des launchers choisis avec « Autre… ». Ton nom de session Windows en est retiré s'il apparaît dans cet emplacement.

## Mises à jour

Quand une nouvelle version est publiée, **Mise à jour disponible** apparaît en bas à gauche, et dans le menu de l'icône près de l'horloge. Clique dessus pour lire ce qui change, puis sur **Installer et redémarrer**. Tes règles restent en place, et un jeu déjà lancé garde ses cœurs.

- ProcessLight cherche au démarrage, puis toutes les 10 minutes si sa fenêtre est ouverte, toutes les 6 heures sinon. **Chercher une mise à jour**, dans **Réglages**, cherche tout de suite.
- Rien n'est téléchargé avant que tu cliques sur **Installer et redémarrer**.
- Il refuse un fichier dont l'empreinte n'est pas celle annoncée par GitHub, ou qui n'est pas la version annoncée. L'ancienne version reste alors en place.
- Si Windows refuse d'ouvrir la nouvelle version, l'ancienne reprend sa place toute seule.
- Le dossier de ProcessLight doit être modifiable sans droits administrateur : le Bureau convient, pas `Program Files`.

## Ce que ProcessLight fait et ne fait pas

| | Appli | Launcher (hors Steam, Riot, Xbox) | Jeu protégé | Anticheat, Windows |
|---|---|---|---|---|
| Lit son nom et sa charge dans la liste globale de Windows | oui | oui | oui | oui, sans l'afficher |
| L'ouvre pour régler ses cœurs | seulement si tu lui donnes une règle | seulement si un de ses jeux a une règle | jamais | jamais |

- Aucun pilote, aucune injection, aucun overlay, rien de caché.
- Sur internet, il lit seulement la dernière version publiée sur GitHub. Il n'envoie rien sur ton PC, tes jeux ou tes règles.
- Dans Steam, ProcessLight ne modifie que les options de lancement des jeux qui ont une règle, et seulement quand Steam est fermé. Avant chaque modification, il copie le fichier dans `%APPDATA%\ProcessLight\sauvegarde-steam`.
- Dans Windows, ProcessLight ne modifie que le réglage des threads courts, seulement quand tu cliques sur **Appliquer** ou **Remettre l'origine**, ou que tu utilises ses raccourcis. La valeur d'avant est notée dans `%APPDATA%\ProcessLight\threads-courts.json`.
- Un programme est classé « jeu protégé » s'il est connu, ou s'il est lancé par Steam, Epic, BSG, Riot, etc. Il le reste si son launcher se ferme ensuite.
- Pour un jeu inconnu, ProcessLight doit avoir vu le launcher ouvert. Si tu ouvres ProcessLight après la fermeture du launcher, choisis « Jeu protégé » toi-même avant d'enregistrer.
- Un seul fichier du code ouvre d'autres programmes, `src\Affinity.cs`, et il refuse les jeux et anticheats connus.
- Un anticheat peut toujours voir que le jeu tourne sur moins de cœurs. Aucun éditeur d'anticheat ne garantit officiellement que c'est accepté.

## Est-ce que ça marche vraiment ?

Chaque programme réglé n'a qu'un statut, en haut de sa page : les threads **demandés** par la règle, et ceux qui ont été **constatés**, avec l'heure.

| Verdict | Ce que ça veut dire |
|---|---|
| **Identique** (vert) | constaté égal à demandé. Le vert ne sert à rien d'autre. |
| **En attente** (gris) | rien à comparer : programme fermé, ou jeu à relancer |
| **Pas de preuve** (gris) | le launcher est réglé, mais son lien avec le jeu n'a pas été vu |
| **Différent, Refusé, Suspendue, Sans effet** (rouge) | la règle n'est pas appliquée, avec la raison |

D'où vient le constat :

| | Ce qui est constaté | Quand |
|---|---|---|
| Applis | leurs cœurs réels, relus dans Windows, processus par processus | toutes les 1 à 3 secondes |
| Jeux Steam | les cœurs donnés au jeu, notés par le fichier qui le lance | à chaque lancement |
| Jeux des autres launchers | les cœurs réels du launcher, puis ceux que le jeu a reçus de lui, notés quand on le voit démarrer | à chaque lancement |

- Si un autre outil, comme Process Lasso, remet d'autres cœurs, ProcessLight les corrige trois fois, puis affiche les cœurs réels en rouge.
- Si le processeur change (SMT coupé dans le BIOS, par exemple), les règles sont suspendues au lieu de viser de mauvais cœurs.
- Le pourcentage sous chaque thread montre la charge du PC en direct. Pendant une partie, les cœurs décochés doivent être nettement plus calmes.

**Limite :** ProcessLight n'ouvre pas les jeux protégés, donc il ne peut pas voir si un jeu change ses propres cœurs après son lancement.

Et un réglage bien appliqué n'est pas forcément un gain : compare les FPS et les 0,1 % low avec et sans.

## Revenir en arrière

**Avant de supprimer ProcessLight, supprime ses règles de jeux.** Sinon Steam cherche un fichier absent et le jeu ne démarre pas.

1. Ferme Steam, puis supprime chaque règle de jeu dans ProcessLight : il remet les options de lancement d'avant. Si tu as collé une ligne à la main dans un jeu que ProcessLight ne sait pas régler, efface-la toi-même.
2. Si tu as changé les threads courts, clique sur **Remettre l'origine** dans leur page : ce réglage reste dans Windows même sans ProcessLight.
3. Désactive « Démarrer avec Windows, sans fenêtre » dans **Réglages**, puis quitte-le depuis l'icône près de l'horloge.
4. Supprime `ProcessLight.exe` et le dossier `%APPDATA%\ProcessLight`.

Supprimer seulement une règle est sans risque, même si Steam est ouvert : le jeu démarre alors avec tous ses cœurs.

## Si tu utilisais Winlight

ProcessLight est le nouveau nom de Winlight. Quitte l'ancienne version depuis son icône près de l'horloge, puis ouvre `ProcessLight.exe` : il reprend tes règles et le démarrage avec Windows.

- Les options de lancement Steam passent au nouveau nom dès que Steam est fermé. D'ici là, les jeux démarrent avec les cœurs choisis dans Winlight.
- Ne supprime `%APPDATA%\Winlight` qu'une fois Steam réglé.
- Si tu avais créé un raccourci « (Winlight) » pour un launcher, recrée-le depuis ProcessLight.

## Développement

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Test
```

Le script utilise le compilateur C# livré avec Windows (C# 5, .NET Framework 4.8). Les tests lancent de faux jeux et launchers, puis vérifient leurs cœurs réels.

| Fichier | Rôle |
|---|---|
| `src\ProcessScanner.cs` | liste des programmes, sans en ouvrir aucun |
| `src\Catalog.cs` | jeux, launchers et anticheats connus, et classement |
| `src\Affinity.cs` | seul endroit qui modifie un programme |
| `src\Rules.cs` | sauvegarde et fichiers de lancement |
| `src\RuleFile.cs` | import et export, contrôle des fichiers reçus |
| `src\Engine.cs` | boucle de surveillance |
| `src\Proof.cs` | compare demandé et constaté, seul endroit qui décide du verdict |
| `src\SteamConfig.cs` | réglage automatique des options de lancement Steam |
| `src\ShortThreads.cs` | threads courts : valeurs, choix, retour à l'origine |
| `src\PowerPlan.cs` | seul endroit qui modifie l'alimentation de Windows |
| `src\Hotkeys.cs` | Alt+V et Alt+X |
| `src\Updater.cs` | mises à jour, seul endroit qui va sur internet |
| `src\MainWindow.*`, `src\App.cs` | interface, icône, démarrage |

`--donnees <dossier>` range les règles ailleurs, `--fond` démarre sans fenêtre, `--steam <dossier>` règle un faux dossier Steam et `--maj <adresse>` cherche les mises à jour ailleurs que sur GitHub, pour les essais.

**Publier une version**, avec git et GitHub CLI (`gh`) installés et connectés :

```powershell
powershell -ExecutionPolicy Bypass -File .\publier.ps1 -Version 1.2.0 -Notes "- Ce qui change"
```

Le script change le numéro de version, lance les tests, envoie le code, publie le programme, puis vérifie ce que GitHub propose. Le dépôt est écrit dans `src\Updater.cs` et doit être public.
