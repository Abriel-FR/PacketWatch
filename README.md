# PacketWatch

**Je lance, je renseigne une destination, je vois immédiatement si le réseau est stable.**

PacketWatch envoie un ping à une destination plusieurs fois par seconde et dessine chaque réponse sous forme d'un symbole coloré. Vous voyez en quelques secondes si la connexion est saine, si elle perd des paquets, et à quel moment. L'outil aide aussi à trouver où et pourquoi : chemin réseau, événements de la carte réseau, comparaison de plusieurs cibles.

```
14:02:00  |||||||||| |||||||||| ||||:||||| |||||||||| |||||||||| ||||||||||
14:02:12  |||||||||| |||:|||||| |||||XXXX| |||||||||| ||||-||||| ||||||||||
```

| Symbole | Signification | Réseau local | Internet |
| --- | --- | --- | --- |
| `\|` vert | bonne réponse | moins de 10 ms | moins de 50 ms |
| `:` jaune | un peu lente | 10 à 49 ms | 50 à 149 ms |
| `-` orange | lente | 50 ms et plus | 150 ms et plus |
| `X` rouge | ping perdu | sans réponse | sans réponse |

Version actuelle : **0.4.0**. L'interface et la documentation sont en français.

## Fonctions

- **Tests en parallèle** : jusqu'à 6 onglets, chacun avec sa destination et sa carte réseau.
- **Voyant de stabilité** sur la dernière minute, et statistiques depuis le début : pertes, latences, gigue, pire série.
- **Chemin réseau** : chaque équipement traversé, relevé en continu, avec ses pertes et sa latence.
- **Poste** : lien coupé, veille, DHCP, VPN ou Wi-Fi, avec une cause probable quand ces événements expliquent les pertes.
- **Diagnostic multi-cibles** : passerelle, opérateur, Internet et destination interrogés au même instant, pour situer l'endroit où les pertes commencent.
- **Réseaux à proximité** : cibles à tester, réseaux Wi-Fi captés et occupation des canaux.
- **Export** en rapport Excel ou en CSV, y compris pendant un test.

PacketWatch ne modifie rien sur le poste ni sur le réseau et ne change jamais de Wi-Fi.

## Compatibilité

| Système | État |
| --- | --- |
| Windows 11 | testé, sur un PC fixe en Ethernet |
| Windows 10, Windows Server 2016 et plus récent | prévu, pas encore testé |
| Linux x64 | mode réduit : pas de Wi-Fi ni de choix de la carte ; testé en environnement virtuel seulement |

La partie Wi-Fi et les VPN n'ont été vérifiés que par des tests automatisés, pas encore sur du matériel réel. Les retours sont bienvenus dans les [issues](https://github.com/Abriel-FR/PacketWatch/issues).

L'application ne demande ni installation ni droits administrateur.

## Démarrage rapide

1. Lancez `PacketWatch.exe`. L'onglet « Réseaux à proximité » liste ce que vous pouvez tester.
2. Cliquez sur **Tester** à côté d'une cible, ou sur **+** puis **Nouveau test**, et tapez une destination (`8.8.8.8`, `192.168.1.1`, un nom d'hôte).
3. Appuyez sur **Entrée** et regardez la grille se remplir.
4. **Exporter les données** enregistre un rapport à joindre à un ticket.

Testez d'abord votre box. Si elle répond mal, le problème est chez vous (Wi-Fi, câble, carte). Si elle répond bien mais pas `8.8.8.8`, regardez du côté de l'accès Internet.

L'exécutable n'est pas signé : Windows SmartScreen peut afficher un avertissement au premier lancement.

Le [guide utilisateur 0.4.0](PacketWatch%20%E2%80%94%20Guide%20utilisateur%200.4.0.html) détaille chaque écran. GitHub n'affiche pas les pages HTML : téléchargez le fichier, puis ouvrez-le dans un navigateur.

## Ligne de commande

```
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
dotnet build PacketWatch.sln
dotnet test PacketWatch.sln
dotnet run --project src/PacketWatch.App
```

Pour produire l'exécutable autonome, après les tests :

```powershell
powershell -ExecutionPolicy Bypass -File .\publish.ps1
```

Le résultat est dans `publish\<version>\win-x64\PacketWatch.exe`. Ajoutez `-Runtime linux-x64` pour Linux.

| Dossier | Contenu |
| --- | --- |
| `src/PacketWatch.Core` | mesures, chemin réseau, Wi-Fi, statistiques, exports |
| `src/PacketWatch.App` | interface Avalonia |
| `tests/PacketWatch.Core.Tests` | tests xUnit |
| `tools` | outils de vérification et générateurs de données |

## Données personnelles

Les exports, le journal (`%TEMP%\PacketWatch`) et les captures des outils de `tools` peuvent contenir des adresses IP et MAC, des noms de réseaux Wi-Fi et le nom du poste. Relisez-les avant de les joindre à une issue publique.

## Licence

[GPL-3.0](LICENSE). La base des fabricants est générée à partir du registre public de l'IEEE.
