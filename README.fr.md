<p align="center"><a href="README.md">English</a> · <b>Français</b></p>

<p align="center">
  <img src="docs/images/banniere.png" alt="PacketWatch : je lance, je renseigne une destination, je vois immédiatement si le réseau est stable" width="100%">
</p>

<p align="center">
  <a href="https://github.com/Abriel-FR/PacketWatch/actions/workflows/ci.yml"><img src="https://github.com/Abriel-FR/PacketWatch/actions/workflows/ci.yml/badge.svg?branch=main" alt="État de la compilation et des tests"></a>
  <a href="https://github.com/Abriel-FR/PacketWatch/releases/latest"><img src="https://img.shields.io/github/v/release/Abriel-FR/PacketWatch?label=version&color=3FB950" alt="Dernière version"></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011%20%7C%20Server%202016%2B-0078D4" alt="Windows 10, 11, Server 2016+">
  <img src="https://img.shields.io/badge/Linux-x64%20(mode%20r%C3%A9duit)-E3B341" alt="Linux x64, mode réduit">
  <img src="https://img.shields.io/badge/langues-EN%20%7C%20FR-8957E5" alt="Langues : anglais et français">
  <img src="https://img.shields.io/badge/.NET-10-512BD4" alt=".NET 10">
  <a href="LICENSE"><img src="https://img.shields.io/badge/licence-GPL--3.0-58A6FF" alt="Licence GPL-3.0"></a>
</p>

<p align="center">
  <a href="https://github.com/Abriel-FR/PacketWatch/releases"><b>Télécharger</b></a> ·
  <a href="#fonctionnalités">Fonctionnalités</a> ·
  <a href="#démarrage-rapide">Démarrage rapide</a> ·
  <a href="#ligne-de-commande">Ligne de commande</a> ·
  <a href="#compiler">Compiler</a>
</p>

## Pourquoi PacketWatch ?

« Internet rame », « la visio coupe », « ça marche chez les autres » : une commande `ping` donne des chiffres qui défilent, mais ne montre ni quand la connexion a décroché, ni à quel endroit.

PacketWatch interroge une destination plusieurs fois par seconde et dessine chaque réponse sous forme d'un `|` coloré. Une coupure de deux secondes se voit d'un coup d'œil, avec son heure. L'outil aide ensuite à répondre aux deux questions suivantes : **où** les pertes commencent, et **pourquoi**.

| Vous vous demandez… | PacketWatch répond avec |
| --- | --- |
| Ma connexion est-elle stable ? | la grille de signal et le voyant |
| D'où viennent ces coupures de temps en temps ? | un test long, qui date chaque coupure |
| Où les pertes commencent-elles ? | la vue « Tous les points » et la synthèse d'un test |
| Un site ou un serveur ne répond pas : qu'est-ce qui bloque ? | la ligne « Service » d'un test |
| Est-ce mon poste ? | le suivi de la carte réseau |
| Mon changement a-t-il amélioré les choses ? | la comparaison de deux tests |
| Quelle carte ou quel Wi-Fi est le meilleur ? | deux onglets, deux cartes, la même destination |
| Comment le prouver au support ? | un rapport Excel horodaté |

L'interface est en anglais au premier lancement. L'interrupteur entre les deux drapeaux, en haut à droite, la passe en français et ce choix est conservé. PacketWatch ne modifie rien sur le poste ni sur le réseau, et ne change jamais de Wi-Fi.

## Fonctionnalités

### Un accueil prêt à tester

<img src="docs/images/accueil.png" alt="Accueil : barre de test, état de la connexion, appareils du réseau et derniers tests" width="100%">

Tapez une destination, ou cliquez sur votre box, un appareil du réseau ou un test récent. L'état de la connexion s'affiche dès l'ouverture.

### Une grille qui se lit d'un coup d'œil

<img src="docs/images/fenetre.png" alt="Fenêtre de test vers 8.8.8.8 : voyant et route en haut, grille de signal, récapitulatif et synthèse à droite" width="100%">

| Couleur | Signification | Réseau local | Internet |
| :---: | --- | --- | --- |
| 🟩 `\|` | bonne réponse | moins de 10 ms | moins de 50 ms |
| 🟨 `\|` | un peu lente | 10 à 49 ms | 50 à 149 ms |
| 🟧 `\|` | lente | 50 ms et plus | 150 ms et plus |
| 🟥 `\|` | ping perdu | sans réponse | sans réponse |

Le voyant résume la dernière minute. Les statistiques couvrent tout le test : pertes, latences, gigue et pire série de pertes. Jusqu'à six tests tournent en parallèle, chacun dans son onglet et avec la carte réseau de votre choix.

En haut, la **route** montre chaque équipement jusqu'à la destination. À droite, **« Ce qui s'est passé »** date les coupures et une **synthèse** dit où le problème commence et quoi vérifier.

### Des motifs qui parlent

<img src="docs/images/motifs.png" alt="Quatre motifs de la grille : micro-coupure, latence en rafales, pertes périodiques, pertes précédées d'un événement du poste" width="100%">

### Localiser les pertes

À chaque ping vers la destination, PacketWatch interroge aussi, au même instant, la box, l'opérateur et un repère Internet (`1.1.1.1`, sauf pour une destination du réseau local). La vue **« Tous les points »** les montre l'un sous l'autre : la première ligne rouge dit où la coupure commence.

<img src="docs/images/tous-les-points.png" alt="Vue « Tous les points » : la box répond, l'opérateur et tout ce qui suit perdent en même temps" width="100%">

Le **chemin réseau** suit chaque équipement traversé, et distingue une vraie perte d'un routeur qui limite simplement ses réponses.

<img src="docs/images/chemin.png" alt="Chemin réseau : à gauche de vraies pertes à partir du saut 3, à droite un routeur qui limite ses réponses" width="100%">

### Savoir si le poste est en cause

<table>
<tr>
<td width="50%"><img src="docs/images/poste.png" alt="Suivi du poste : cause probable, état de la carte réseau et événements" width="100%"></td>
<td width="50%">

PacketWatch relit l'état de la carte réseau chaque seconde :

- câble débranché, vitesse du lien qui chute ;
- changement de borne Wi-Fi, signal faible ;
- adresse, passerelle ou bail DHCP modifié ;
- VPN monté ou tombé ;
- sortie de veille, erreurs de la carte.

Un clic sur « Ce poste », au début de la route, ouvre ce détail. Chaque événement apparaît en bleu dans la grille. Quand ils expliquent la plupart des pertes, une **cause probable** s'affiche.

</td>
</tr>
</table>

### Trouver ce qui bloque un service

Ajoutez un port à un test, ou collez une adresse `https://` : la ligne **Service** vérifie dans l'ordre le nom (DNS), la machine (ping), le port, puis le site (HTTPS et certificat). Elle s'arrête à l'étape qui bloque et propose une piste.

<img src="docs/images/service.png" alt="Ligne Service : en haut, toutes les étapes répondent ; en bas, le port 443 ne répond pas, un pare-feu est probable" width="100%">

Si le port est bloqué, une seconde ligne sous la route montre **à quel niveau** : un équipement de la route (pare-feu, microsegmentation) ou le serveur lui-même. Sous Windows, un bouton facultatif autorise la lecture des réponses des routeurs, que le pare-feu du poste cache par défaut.

<img src="docs/images/blocage.png" alt="Le ping va jusqu'à la destination ; la connexion au port 1433 s'arrête après le deuxième équipement" width="100%">

PacketWatch signale aussi une route de retour peut-être différente de l'aller. C'est une piste, pas une preuve.

### Choisir le bon Wi-Fi

L'onglet **Wi-Fi** dessine les réseaux Wi-Fi autour de vous, canal par canal, et vous dit si un autre canal est moins chargé que le vôtre (Windows, avec une carte Wi-Fi).

<img src="docs/images/wifi.png" alt="Onglet Wi-Fi : le canal 6 est partagé avec quatre autres réseaux, le canal 11 est presque libre" width="100%">

| Autour de vous | Réglage de départ sur la box |
| --- | --- |
| Immeuble, beaucoup de voisins | 5 GHz (ou 6 GHz), canal le moins occupé, largeur 40 MHz ou 20 MHz |
| Maison isolée | 5 GHz en 80 MHz près de la box, 2,4 GHz pour les pièces éloignées |
| Pièce éloignée, objets connectés | 2,4 GHz, canal 1, 6 ou 11, largeur 20 MHz |
| Visio ou jeu dans la pièce de la box | 5 GHz, canaux 36 à 48, ou 6 GHz |
| Micro-ondes, nombreux appareils Bluetooth | 5 GHz |

Le [guide utilisateur](docs/guide-utilisateur.html) explique la démarche pas à pas : regarder, choisir la bande, choisir le canal, puis vérifier en comparant deux tests.

### Garder un test et comparer

**Enregistrer** garde un test dans un fichier `.pwtest`. Le dossier, à droite de **+**, le rouvre plus tard ou sur un autre poste, avec sa grille, son chemin et ses événements. C'est un instantané en lecture seule.

<img src="docs/images/test-rouvert.png" alt="Barre des onglets : le dossier rouvre un test enregistré, affiché en lecture seule" width="100%">

Vous avez changé de canal Wi-Fi, de câble ou de box ? Les deux colonnes, à droite du dossier, comparent deux tests enregistrés, une **référence** et un test **comparé** :

- une conclusion en une phrase, avec les mesures qui ont changé ;
- les deux courbes de latence sur le même graphique, et les pertes en dessous ;
- un zoom : glissez la souris sur les courbes, et tous les chiffres suivent la période choisie ;
- l'endroit où ça change : box, opérateur, Internet ou destination ;
- les deux chemins côte à côte, avec les équipements remplacés, disparus ou apparus.

<img src="docs/images/comparaison.png" alt="Comparaison de deux tests : conclusion, courbes de latence superposées, endroit où ça change et chemins côte à côte" width="100%">

### Et aussi

- **Accueil** : état de la connexion (box et Internet), derniers tests à relancer, appareils du réseau à tester en un clic. Imprimantes, télés, enceintes ou NAS qui s'annoncent sur le réseau sont reconnus, avec leur nom, sans balayage d'adresses. Un appareil déjà vu puis devenu muet reste affiché en gris, avec le temps écoulé.
- **Export Excel ou CSV**, même pendant un test : récapitulatif, grille en couleurs, chemin, événements et données brutes.
- **Tests longs** : l'outil peut tourner des heures pour attraper une coupure intermittente.

<sub>Les images sont des illustrations tirées du guide utilisateur. Leurs données sont fictives.</sub>

## Démarrage rapide

1. Récupérez `PacketWatch-<version>-win-x64.exe` dans les [releases](https://github.com/Abriel-FR/PacketWatch/releases), ou [compilez-le](#compiler). Il n'y a rien à installer et aucun droit administrateur n'est nécessaire.
2. Lancez-le. L'**accueil** dit si la connexion va bien et liste ce que vous pouvez tester.
3. Cliquez sur **Tester** à côté d'une cible, ou sur **+** puis **Nouveau test**, et tapez une destination (`8.8.8.8`, `192.168.1.1`, un nom d'hôte).
4. Regardez la grille se remplir, puis cliquez sur **Exporter les données** si vous avez besoin d'un rapport.

> [!TIP]
> Testez d'abord votre box. Si elle répond mal, le problème est chez vous (Wi-Fi, câble, carte). Si elle répond bien mais pas `8.8.8.8`, regardez du côté de l'accès Internet.

> [!NOTE]
> L'exécutable n'est pas encore signé : Windows SmartScreen peut afficher un avertissement au premier lancement, comme pour tout programme peu connu. Vérifiez l'empreinte SHA-256 du fichier, puis cliquez sur « Informations complémentaires » et « Exécuter quand même ». Voir [Signature du code](#signature-du-code-code-signing-policy).

Le guide utilisateur détaille chaque écran. Le bouton **?** de l'application l'ouvre dans votre navigateur, en français ou en anglais selon la langue choisie, même sans Internet. Il est aussi dans le dépôt : [français](docs/guide-utilisateur.html), [English](docs/user-guide.html). GitHub n'affiche pas les pages HTML : téléchargez le fichier, puis ouvrez-le dans un navigateur.

## Compatibilité

| Système | État |
| --- | --- |
| Windows 11 | testé, sur un PC fixe, en Ethernet et avec une clé Wi-Fi 2,4 / 5 GHz |
| Windows 10, Windows Server 2016 et plus récent | prévu, pas encore testé |
| Linux x64 | mode réduit, sans Wi-Fi ni choix de la carte ; testé en environnement virtuel seulement |

Le Wi-Fi 6 GHz et les VPN n'ont été vérifiés que par des tests automatisés, pas encore en conditions réelles. Vos retours sont bienvenus dans les [issues](https://github.com/Abriel-FR/PacketWatch/issues).

## Ligne de commande

```powershell
PacketWatch.exe 8.8.8.8 --interval 100 --interface "Wi-Fi 2"
```

| Option | Rôle |
| --- | --- |
| `destination` | IPv4, IPv6 ou nom : le test démarre aussitôt |
| `--interval 100\|200\|500\|1000` | intervalle entre deux pings, en ms (200 par défaut) |
| `--timeout <ms>` | attente maximale d'une réponse, de 1 à 60000 (1000 par défaut) |
| `-4` / `-6` | force l'IPv4 ou l'IPv6 |
| `--interface <nom\|index>` | impose la carte réseau (Windows) |
| `--no-path` | désactive le relevé du chemin réseau |
| `--no-host` | désactive le relevé du poste |

## Compiler

Il faut le [SDK .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
git clone https://github.com/Abriel-FR/PacketWatch.git
cd PacketWatch
dotnet test PacketWatch.sln
dotnet run --project src/PacketWatch.App
```

Les exécutables des releases sont compilés par GitHub Actions : publier une release `vX.Y.Z` y joint automatiquement les versions Windows et Linux, avec leurs empreintes SHA-256. Chaque envoi sur `main` produit aussi un `PacketWatch.exe` de test, téléchargeable depuis l'onglet [Actions](https://github.com/Abriel-FR/PacketWatch/actions).

Pour produire l'exécutable autonome sur votre machine, dans `publish\<version>\win-x64` :

```powershell
powershell -ExecutionPolicy Bypass -File .\publish.ps1
```

Ajoutez `-Runtime linux-x64` pour Linux.

| Dossier | Contenu |
| --- | --- |
| `src/PacketWatch.Core` | mesures, chemin réseau, Wi-Fi, statistiques, exports |
| `src/PacketWatch.App` | interface [Avalonia](https://avaloniaui.net) |
| `tests/PacketWatch.Core.Tests` | tests xUnit |
| `tools` | outils de vérification et générateurs de données |

## Signature du code (Code signing policy)

Une signature gratuite par [SignPath Foundation](https://signpath.org/) est envisagée plus tard, quand le projet sera plus connu. En attendant, vérifiez votre téléchargement avec le fichier `SHA256SUMS.txt` joint à chaque release :

```powershell
Get-FileHash .\PacketWatch-<version>-win-x64.exe -Algorithm SHA256
```

Analyse antivirus de `PacketWatch.exe` 2.0.0 : [aucune détection sur 68 antivirus, sur VirusTotal](https://www.virustotal.com/gui/file/e944a3945270ba7dc903c1dd2e797f5a1fb46d2ab64192be095b27bb2a465b96) (23/12/2026). Elle ne vaut que pour ce fichier, pas pour les autres versions.

Les règles de signature, les rôles et la politique de confidentialité sont décrits dans [CODE_SIGNING.md](CODE_SIGNING.md) (en anglais).

## Données personnelles

Les tests enregistrés (`.pwtest`), les exports, le journal (`%TEMP%\PacketWatch`) et les captures des outils de `tools` peuvent contenir des adresses IP et MAC, des noms de réseaux Wi-Fi et le nom du poste. Relisez-les avant de les joindre à une issue publique.

Les réglages d'affichage (langue, intervalle, format d'export, taille de la fenêtre et du panneau) sont conservés dans `%APPDATA%\PacketWatch\settings.json`, sous Linux dans `~/.config/PacketWatch`. Ce fichier ne contient ni adresse, ni nom de réseau. Supprimez-le pour revenir aux valeurs de départ. Les dix derniers tests (destination, date, durée, perte) sont dans `recent-tests.json`, à côté : ce fichier ne quitte pas le poste, et « Effacer la liste » à l'accueil le supprime. Les appareils déjà vus (adresses IP et MAC, nom, date) sont dans `known-devices.json`, sur le poste aussi : ils sont oubliés après 7 jours, ou avec « Les oublier » à l'accueil.

## Licence

PacketWatch est distribué sous licence [GPL-3.0](LICENSE). La base des fabricants est générée à partir du registre public de l'IEEE.
