# PacketWatch 0.4.0 — Recette V3 (lot 33)

Version à recetter : **0.4.0** (V3 : onglets de test multiples + choix de la carte, multi-cibles, événements du poste + corrélation,
export étendu). Référence : `claude/plan-v3.md`, suivi `claude/ETAT-V3.md`. La recette 0.3.0 reste dans `RECETTE-V2.md`.
Poste disponible : **Windows 11 25H2, PC fixe en Ethernet uniquement, Excel FR installé** (ni Wi-Fi, ni VPN, ni Windows Server).
Colonne « Où » : **Poste** = à faire sur le PC avec `publish\0.4.0\win-x64\PacketWatch.exe` · **Linux** = fait dans le conteneur de Claude
(Ubuntu 24.04, SDK 10.0.113, Xvfb) · **Non mesuré** = aucun poste disponible (voir §8).
Résultat : ✅ conforme · ⚠️ anomalie (décrire en bas) · ⬜ à faire. « dév. ✅ » = déjà validé sur le poste pendant le développement
(build Debug, lots 24 à 32), à reconfirmer sur l'exe publié.

Journal : `%TEMP%\PacketWatch\PacketWatch-aaaammjj.log`. Lignes utiles à la recette :
`PacketWatch 0.4.0` (en-tête), `relevé du poste démarré / arrêté (Id)`, `poste (carte) : <événement>`,
`Bilan (bilan|fin du test|fermeture) : …` (une ligne par onglet actif toutes les 10 min ; multi-cibles : `(multi-cibles) … tours n, couloirs k · verdict : …`),
`PacketWatch : export (Excel|CSV) · …` (une ligne par export), `PacketWatch : tout exporter · onglet « … » · …` (une ligne par fichier + bilan).

## 0. Compilation et tests

| N° | Cas | Où | Attendu | Résultat |
|---|---|---|---|---|
| 0.1 | Lots 24 à 32 | Poste | Sans erreur, 1372/1372 (lot 32) | ✅ 26/10 |
| 0.2 | Après le lot 33 (version 0.4.0) : `dotnet build` Debug et Release | Linux | Sans avertissement (`TreatWarningsAsErrors`) | ✅ |
| 0.3 | Après le lot 33 : `dotnet test` | Linux | 1372/1372 (aucun test ajouté au lot 33 : pas de changement de code) | ✅ |
| 0.4 | Après le lot 33 : `dotnet build` puis `dotnet test` | Poste | Sans erreur, **1372/1372** | ⬜ |

## 1. Publication 0.4.0

| N° | Cas | Où | Attendu | Résultat |
|---|---|---|---|---|
| 1.1 | `.\publish.ps1` (ou `-RefreshVendors` avant diffusion) | Poste | « Tests : 1372/1372 réussis » (lu dans le rapport TRX), `publish\0.4.0\win-x64\PacketWatch.exe` seul, fiche `publish\0.4.0\publication-win-x64.txt` ; `publish\0.3.0\` et `publish\0.2.0\` intacts | ⬜ |
| 1.2 | Taille de l'exe win-x64 et ligne « Écart » | Poste | ≈ 47,4 Mo ; écart par rapport à `publish\0.3.0\win-x64\PacketWatch.exe` attendu entre **+0,1 et +0,4 Mo** (conteneur : +0,25 Mo) | ⬜ |
| 1.3 | Taille win-x64 (publication croisée depuis Linux, même base) | Linux | 0.4.0 : **47,4 Mo (49 740 738 octets)** ; 0.3.0 : 49 479 959 → **+260 779 octets** (+0,2 Mo affiché) | ✅ |
| 1.4 | Taille linux-x64 (même base) | Linux | 0.4.0 : **47,1 Mo (49 409 016 octets)** ; 0.3.0 : 49 145 229 → **+263 787 octets** (+0,3 Mo affiché) | ✅ |
| 1.5 | `publish.ps1 -ExpectedTests 1370` (nombre volontairement faux) | Linux | Publication faite, ligne jaune « Attention : 1372 tests exécutés, 1370 attendus… », fiche « 1372/1372 réussis (attendu : 1370) » | ✅ |
| 1.6 | Propriétés de l'exe (clic droit → Détails) | Poste | Version 0.4.0, description, icône | ⬜ |
| 1.7 | Exe copié seul dans un dossier vierge, lancé | Poste | Fenêtre en < 3 s, onglet « Réseaux à proximité » affiché, aucune installation | ⬜ |
| 1.8 | Aide `PacketWatch.exe --help` | Poste | Message « Aide de la ligne de commande : survolez ce message. » ; infobulle avec `--interface`, `--no-path`, `--no-host` (`--ping-dotnet` caché) | ⬜ |

## 2. Journal

| N° | Cas | Où | Attendu | Résultat |
|---|---|---|---|---|
| 2.1 | En-tête au lancement | Linux | `PacketWatch 0.4.0` | ✅ |
| 2.2 | En-tête au lancement de l'exe publié | Poste | Idem, ligne `Fabricants : base embarquée (…)` | ⬜ |
| 2.3 | Bilans pendant plusieurs onglets | Linux | Une ligne par onglet actif (test et multi-cibles) toutes les N min, puis « fermeture » (banc §9) | ✅ |
| 2.4 | Deux onglets sur la même carte | Poste | Une seule ligne `relevé du poste démarré (Id)` | dév. ✅ 25/10 · ⬜ |
| 2.5 | Aucune ligne ERREUR / FATAL après la recette complète | Poste | Seulement INFO / AVERT. ; les erreurs **provoquées** (export vers un dossier interdit, etc.) donnent les lignes ERREUR attendues | ⬜ |

## 3. Onglets de test et choix de la carte (A1, lots 25–26)

| N° | Cas | Où | Attendu | Résultat |
|---|---|---|---|---|
| 3.1 | Lancement sans argument | Poste | Onglet « Réseaux à proximité » seul, sélectionné, relevés lancés ; « + » à droite | ⬜ |
| 3.2 | « + » → « Nouveau test » ×3 vers 8.8.8.8, 192.168.1.254, 1.1.1.1 | Poste | 3 onglets « destination · Automatique » dans l'ordre d'ouverture, pastille de couleur, tests en parallèle sans effacer les précédents | dév. ✅ 25/10 · ⬜ |
| 3.3 | Limite : 6 onglets actifs (tests + multi-cibles) | Poste | « + » grisé, infobulle « 6 onglets de test au plus… » ; fermer un onglet le réactive | dév. ✅ 25/10 · ⬜ |
| 3.4 | Fermeture d'un test en cours | Poste | Bandeau « Exporter » / « Fermer sans exporter » / « Annuler » ; « Exporter » ferme seulement après enregistrement | dév. ✅ 25/10 · ⬜ |
| 3.5 | « Démarrer » sur un test terminé | Poste | Remplacé dans l'onglet sans confirmation (§6.3 supprimée) | ⬜ |
| 3.6 | Liste « Interface » | Poste | « Automatique (route) » puis « Ethernet (index n, 192.168.1.50) · Ethernet », VirtualBox en « virtuelle » ; filtres NDIS absents ; modifiable test arrêté seulement | ⬜ |
| 3.7 | Carte Ethernet imposée, 10 min vers 8.8.8.8 | Poste | IP source / interface = Ethernet ; pertes et latences identiques à « Automatique » (envoi natif) | dév. ✅ 25/10 · ⬜ |
| 3.8 | Carte VirtualBox imposée vers 8.8.8.8 | Poste | Message propre « pas de route » (ou pertes si Windows accepte la source) — jamais d'erreur brute | ⬜ |
| 3.9 | Carte imposée désactivée pendant le test, puis réactivée | Poste | « Réseau indisponible » (non compté en perte), reprise au retour | ⬜ |
| 3.10 | « Réseaux à proximité » → « Tester » une cible | Poste | Nouvel onglet avec la carte de la route ; même cible + même carte → bascule sur l'onglet existant (« Voir le test ») | dév. ✅ 25/10 · ⬜ |
| 3.11 | Ligne de commande `PacketWatch.exe 8.8.8.8 --interface Ethernet --interval 500` | Poste | Onglet ouvert et démarré, carte imposée, 500 ms ; `--interface Inconnue` → avertissement + automatique | dév. ✅ 25/10 · ⬜ |
| 3.12 | `--ping-dotnet` + carte imposée | Poste | Accepté (la route automatique sort par l'Ethernet) | dév. ✅ 25/10 · ⬜ |
| 3.13 | Linux : liste « Interface » | Linux | Réduite à « Automatique », grisée, infobulle « Choix de la carte non disponible sous Linux » | ✅ |
| 3.14 | Fermeture de la fenêtre avec 4 onglets actifs | Linux | Toutes les sessions arrêtées, une ligne « Bilan (fermeture) » par onglet (banc §9) | ✅ |

## 4. Poste et corrélation (A3, lots 27–28)

Points « À vérifier sur le poste » du lot 28 (correctif 28a) encore ouverts : 4.1 à 4.7.

| N° | Cas | Où | Attendu | Résultat |
|---|---|---|---|---|
| 4.1 | `ipconfig /release` + `/renew`, puis carte désactivée / réactivée, pendant un test vers 8.8.8.8 | Poste | Deux séries de pertes liées, encart **« Cause probable : lien réseau »** (et non « adresse / DHCP ») | ⬜ |
| 4.2 | Carte désactivée / réactivée deux fois (≥ 30 s d'écart) | Poste | Marquages **bleus** dans la grille + infobulle (catégorie, durée, « n pertes dans les 5 s ») ; segment « Poste » : badge, événements, compteurs ; encart « Cause probable : lien réseau » ; indicateur « … · cause probable : lien réseau » | ⬜ |
| 4.3 | 100 Mb/s forcé (propriétés de la carte), si disponible | Poste | « Vitesse changée : 1 Gb/s → 100 Mb/s » (sinon : « non disponible », comme au lot 24) | ⬜ |
| 4.4 | Gigue | Poste | Colonne « Gigue » dans la barre des statistiques (« 2,4 ms », « — » avant deux réponses) et dans le résumé `.txt` | ⬜ |
| 4.5 | `--no-path` | Poste | Segment « Chemin réseau » grisé (infobulle), « Poste » affiché | ⬜ |
| 4.6 | `--no-host` | Poste | « Relevé du poste désactivé (--no-host) », pas de légende « ◆ », mention dans l'infobulle de l'intervalle | ⬜ |
| 4.7 | Segment choisi, largeur et « Masquer » communs à tous les onglets | Poste | Changer de segment dans un onglet le change dans les autres | ⬜ |
| 4.8 | Veille de 30 s pendant un test | Poste | Un seul « Retour de veille », aucun « Bail DHCP renouvelé » | dév. ✅ 25/10 · ⬜ |
| 4.9 | État actuel (segment « Poste ») | Poste | Carte, lien + vitesse, adresses, passerelle + MAC + fabricant de la box, DNS, DHCP « serveur … », VPN « non », Wi-Fi absent (carte Ethernet) | ⬜ |
| 4.10 | Linux : segment « Poste » | Linux | Sans DHCP ni Wi-Fi, compteurs lisibles affichés (carte `lo` : 0), aucune erreur ; `--no-path` et `--no-path --no-host` corrects | ✅ (lot 28) |

## 5. Multi-cibles (A2, lots 29–30)

| N° | Cas | Où | Attendu | Résultat |
|---|---|---|---|---|
| 5.1 | « + » → « Nouveau diagnostic multi-cibles » vers 8.8.8.8 | Poste | Puces Passerelle (· DNS si la box est aussi DNS), Opérateur (si trouvé), Internet 1.1.1.1, Destination ; couloirs alignés en blocs de 60 tours | dév. ✅ 26/10 · ⬜ |
| 5.2 | Câble WAN de la box débranché ~1 min | Poste | Après ~20 s à 200 ms : « Pertes à partir de : accès opérateur », chaîne orange vers « Opérateur » | dév. ✅ 26/10 · ⬜ |
| 5.3 | Câble du PC débranché | Poste | Réseau indisponible (non compté au verdict) ; au retour, « réseau local » seulement si la passerelle a perdu | dév. ✅ 26/10 · ⬜ |
| 5.4 | « + Ajouter » 192.168.1.1 / un FQDN, retrait par « × » | Poste | Placé selon la portée, tours antérieurs vides ; erreurs propres (doublon, nom inconnu, 6 couloirs) | dév. ✅ 26/10 · ⬜ |
| 5.5 | « Ouvrir la destination dans un onglet de test » | Poste | Nouvel onglet (même carte) ou bascule sur l'onglet existant | dév. ✅ 26/10 · ⬜ |
| 5.6 | Un test et un multi-cibles en parallèle, 10 min | Poste | Aucune interférence, deux lignes « Bilan » | dév. ✅ 26/10 · ⬜ |
| 5.7 | Multi-cibles avec carte Ethernet imposée | Poste | Couloirs envoyés par l'Ethernet, mêmes résultats qu'en automatique | ⬜ |
| 5.8 | Linux : multi-cibles vers 127.0.0.1 | Linux | Couloirs Internet + destination (pas de passerelle dans le conteneur), ajout / retrait, onglet de test, fermeture (lot 30) ; 1 h sans erreur (banc §9) | ✅ |

## 6. Export (A4, lots 31–32)

| N° | Cas | Où | Attendu | Résultat |
|---|---|---|---|---|
| 6.1 | Export Excel d'un test avec événements du poste | Poste | Titre « Exporter : 8.8.8.8 · Ethernet » ; Récap : ligne « Carte », « Gigue (ms) », colonne « Origine », lignes bleues, cause probable ; onglet « Poste » (états début / export, compteurs, événements, corrélation) | dév. ✅ 26/10 · ⬜ |
| 6.2 | Export Excel avec `--no-host` | Poste | Onglet « Poste » : « Relevé du poste désactivé (--no-host) » en clair | ⬜ |
| 6.3 | CSV d'un test | Poste | 12 colonnes V2 inchangées + `origine` en 13ᵉ ; lignes `poste` | dév. ✅ 26/10 · ⬜ |
| 6.4 | Export d'un multi-cibles : Excel (Récap, Couloirs, Poste, Données) puis CSV français et international | Poste | Fichiers ouverts dans Excel FR : verdict + chaîne, tableau, couloirs colorés ; CSV avec colonne `cible` | dév. ✅ 26/10 · ⬜ |
| 6.5 | Fermeture d'un multi-cibles en cours → « Exporter » | Poste | Onglet fermé après enregistrement ; annulé → conservé | dév. ✅ 26/10 · ⬜ |
| 6.6 | « Tout exporter… » avec 2 tests + 1 multi-cibles | Poste | 3 fichiers (suffixes `_2` sans écrasement), « Réseaux à proximité » dans les 2 tests (un seul relevé au journal), bilan, une ligne de journal par fichier | dév. ✅ 26/10 · ⬜ |
| 6.7 | Annulation pendant « Tout exporter » | Poste | Fichiers déjà écrits conservés, aucun `.tmp`, bilan « annulé » | dév. ✅ 26/10 · ⬜ |
| 6.8 | Exports pendant 1 h avec 4 onglets (test Excel, multi-cibles Excel + Données, multi-cibles CSV, « Tout exporter » Excel et CSV) | Linux | Tous réussis, retard UI < 250 ms (banc §9) | ✅ |
| 6.9 | Rapport d'un test d'une heure vers 8.8.8.8 (Ethernet imposé) ouvert dans Excel FR | Poste | Aucune réparation, onglets complets, durée d'export < 3 s | ⬜ |

## 7. Non-régression V2 (rapide, sur l'exe 0.4.0)

| N° | Cas | Où | Attendu | Résultat |
|---|---|---|---|---|
| 7.1 | Grille, symboles, indicateur, statistiques V1 | Poste | Inchangés (`|`, `:`, `-`, `X`), pause / reprise | ⬜ |
| 7.2 | Panneau chemin + séparateur (glisser, double-clic, largeur commune) | Poste | Comme en 0.3.0 | ⬜ |
| 7.3 | « Réseaux à proximité » (cibles, Wi-Fi « service arrêté ») | Poste | Comme en 0.3.0 | ⬜ |
| 7.4 | Destination inconnue, FQDN impossible à résoudre | Poste | Messages propres dans l'onglet, aucune erreur brute | ⬜ |

## 8. Non mesuré

| Cas | Risque | Couverture actuelle | Pour le mesurer |
|---|---|---|---|
| **Wi-Fi réel / clés USB 2,4 / 5 GHz** : choix d'une carte Wi-Fi, ping lié à une clé (sort-il par la bonne clé ?), deux clés en parallèle, `WifiAccessPointChanged`, signal faible (< −75 dBm 10 s), ligne Wi-Fi de l'état et de l'export | Source acceptée mais sortie par une autre carte ; lecture `current_connection` / RSSI réelle jamais exécutée | Envoi natif validé sur l'Ethernet et une carte virtuelle (lot 24 : source acceptée, pas une sortie réelle) ; règles Wi-Fi testées sur faux lecteur (lot 27) ; export Wi-Fi sur fixtures (lot 31) | Portable avec deux clés : `tools/PacketWatch.V3Check cards` puis `icmp <passerelle clé> --source <ip clé>` ; deux onglets « Tester la passerelle » en parallèle ; `host --seconds 300` en changeant de point d'accès |
| **VPN** : `VpnUp` / `VpnDown`, interface de sortie changée, carte VPN imposée, chemin dans le tunnel | Type de carte non reconnu (`Ppp` / `Tunnel`), route vers la cible mal déduite (heuristique sans `GetBestRoute2`) | Classification `Vpn` (V1), suivi de route et événements VPN testés sur faux (lots 25, 27) | Poste avec client VPN : test automatique puis connexion / déconnexion du VPN pendant le test ; carte VPN imposée |
| **Windows Server 2016 / 2019** (service WLAN absent, `IcmpSendEcho2Ex`) | Code d'ouverture WLAN, comportement de l'envoi natif | `ServiceMissing` testé sur faux ; API ICMP présente depuis Vista | Server : test 8.8.8.8 automatique et carte imposée, onglet « Réseaux à proximité », journal |
| **Windows 10** | Rendu, manifeste, API | Manifeste compatible Win10 (V1) | Poste Windows 10 : §3 et §6 |
| **Erreurs de carte réelles** (compteurs ≠ 0), MAC de passerelle changée | Deltas réels, rafales | Compteurs à 0 sur le poste (lot 24) ; règles testées sur faux | Poste avec câble défectueux / changement de box |
| **Linux en mode dégradé** | Rendu sur un vrai bureau (pas seulement Xvfb), ping sans droits | **Vérifié sous Xvfb seulement** (conteneur, `127.0.0.1` / `localhost`, ping .NET autorisé dans le conteneur) : 4 onglets 1 h, multi-cibles (sans passerelle), choix de carte grisé, segment « Poste » sans DHCP ni Wi-Fi, exports Excel et CSV, « Tout exporter ». Non vérifié : bureau réel (GNOME / KDE), Wi-Fi, DHCP, `ping_group_range` restrictif, IPv6 temporaires (signalées comme « adresse changée ») | Machine Linux de bureau : `publish\0.4.0\linux-x64\PacketWatch` (après `chmod +x`) |

## 9. Résultats du banc lot 33 (Linux, Xvfb)

Banc du 26/10/2026 13:56 → 14:56 (60 min), hors dépôt (projet jetable référençant l'App, sous le nom de l'assemblage de tests pour
l'accès aux membres internes). `App` réelle (avec son `RunMonitor` à 10 min) et `MainWindow` réelle sous Xvfb 1600×900, publication
Release 0.4.0. Second `RunMonitor` à 5 min pour le banc. Échantillonnage du retard UI toutes les 20 ms (message posté sur le thread UI
depuis un autre thread ; 10 premières secondes exclues). Exports par la vraie `ExportWindow` (boîte d'enregistrement remplacée par
un chemin fixe, « Exporter » cliqué 1,5 s après l'ouverture) ; « Tout exporter » par `ExportAllToAsync` (dossier fixe à la place de la boîte).

Onglets ouverts à 0:04 (+ « Réseaux à proximité ») :

| Onglet | Réglages | Bilan (fermeture, 59 min 55 s) |
|---|---|---|
| Test `127.0.0.1` | 100 ms, chemin réel (1 saut) | 35 952 pings, 0,00 % de perte, 3 596 tours de chemin |
| Test `127.0.0.1` | 200 ms, chemin réel | 17 978 pings, 0,00 % |
| Multi-cibles `127.0.0.1` | 200 ms ; couloirs Internet 1.1.1.1 + destination (pas de passerelle ni d'opérateur dans le conteneur) | 17 971 tours, 2 couloirs, « Aucune perte à localiser » |
| Test `localhost` | 200 ms, **chemin désactivé** (réglage commun `--no-path` basculé juste avant ce 4ᵉ onglet) | 17 977 pings, 0,00 %, « chemin désactivé » |

| Temps | Export | Journal (lignes · taille · durée) | Fichier |
|---|---|---|---|
| 0:05 | Test 100 ms, Excel (défaut) | Récap, Chemin réseau, Réseaux à proximité · 162 lignes · 17 ko · 75 ms | 17 852 o (+ onglet Poste) |
| 0:10 | Multi-cibles, Excel + Données | Récap, Couloirs, Poste, Données · 2 980 tours · 6 181 lignes · 251 ko · 141 ms | 257 767 o |
| 0:15 | **Tout exporter** (Excel) | 4 fichiers, 0 échec, 178 ms ; relevé « Réseaux à proximité » partagé par 3 fichiers de test ; suffixe `_2` pour le 2ᵉ test vers 127.0.0.1 | 21 à 33 ko chacun |
| 0:30 | Test `--no-path`, Excel + Données | 9 234 lignes · 456 ko · 140 ms ; onglet « Chemin réseau » : « Relevé du chemin désactivé pour ce test (option --no-path) » | 467 706 o |
| 0:40 | Multi-cibles, CSV français | 11 980 tours · 23 960 lignes · 1,8 Mo · 57 ms | 1 895 533 o |
| 0:50 | Test 200 ms, CSV + résumé .txt (format CSV mémorisé depuis 0:40) | 17 982 lignes · 1,4 Mo · 29 ms | 1 497 691 o + 20 301 o |
| 0:55 | **Tout exporter** (CSV, format commun) | 4 fichiers, 0 échec, 171 ms (16 477 à 36 249 lignes, 26 à 64 ms par fichier) | 1,3 à 2,9 Mo |

- **Exports** : 7 sur 7 réussis (temps fenêtre comprise ≈ 1,6–1,7 s, dont 1,5 s d'attente du banc) ; onglets relus par openpyxl (test :
  Récap, Chemin réseau, Réseaux à proximité, Poste [+ Données] ; multi-cibles : Récap, Couloirs, Poste [+ Données]) ; segment « Poste »
  exporté avec la carte `lo` (« boucle locale », lien établi).
- **Fluidité** : 177 076 échantillons de 20 ms, retard max **196 ms**, 8 ≥ 100 ms (ouvertures de la fenêtre d'export à 5:00 et 10:00,
  10:35, 57:02), **0 ≥ 250 ms**. Lignes « Bilan » du `RunMonitor` du banc : `à-coups ≥ 250 ms : 0` sur toutes les lignes. `RunMonitor`
  de l'App : 2 à-coups (max 745 ms) sur son premier bilan à 10 min, **avant** le début de l'échantillonnage — création de la fenêtre et
  ouverture des 4 onglets au démarrage (le `RunMonitor` du banc, créé 4 s après, n'en voit aucun) ; 0 sur tous les bilans suivants.
- **Mémoire** (privée / tas GC) : début 230 Mo / 3 Mo (fenêtre seule), 250 Mo / 15 Mo (4 onglets démarrés), 297 Mo à 5 min,
  312–321 Mo de 10 à 20 min, **329–339 Mo de 30 à 60 min (palier)**, fin 338 Mo / 12 Mo (342 Mo / 19 Mo à la fermeture, après les
  exports). Croissance attendue : magasins de résultats (≈ 90 000 pings + 36 000 tours sur l'heure). GC gen2 ≈ 4,4/s (rendu
  logiciel X11, déjà constaté aux lots 18 et 23 : propre à Xvfb).
- **Journal** : en-tête `PacketWatch 0.4.0 — lancement`, une ligne « Bilan » par onglet actif (test et multi-cibles) toutes les 5 min
  (banc) et 10 min (App), « fermeture » ×4 ; **aucune ligne ERREUR / FATAL**.
- Non couvert par le banc : pertes réelles, événements du poste réels (carte `lo` stable), carte imposée (Linux).

## Anomalies

| N° | Description | Statut |
|---|---|---|
| — | Aucune à ce jour | |
