# PacketWatch 0.3.0 — Recette V2 / V2.1 (lots 18 et 23)

Version à recetter : **0.3.0** (V2.1 : séparateur grille / chemin, rapport Excel, fenêtre d'export). Les cases du lot 18
restées ouvertes en 0.2.0 sont reprises sur l'exe 0.3.0.
Poste disponible : **Windows 11 25H2, PC fixe en Ethernet uniquement, Excel FR installé** (ni Wi-Fi, ni VPN, ni Windows Server).
Colonne « Où » : **Poste** = à faire sur le PC · **Linux** = fait dans le conteneur de Claude (Ubuntu 24.04, Xvfb) · **Non mesuré** = aucun poste disponible.
Résultat : ✅ conforme · ⚠️ anomalie (décrire en bas) · ⬜ à faire. **Recette 0.3.0 sur le poste : tous les cas conformes le 25/10/2026.** « dév. ✅ » = déjà validé sur le poste pendant le développement
(build Debug), à reconfirmer sur l'exe publié.

Journal : `%TEMP%\PacketWatch\PacketWatch-aaaammjj.log`. Lignes utiles à la recette :
`Fabricants : base embarquée (…)` (en-tête), `base des fabricants chargée : N préfixes`, `cibles relevées : N`,
`Wi-Fi (analyse|balayage) : <disponibilité>, N réseau(x)`, `Bilan (bilan|fin du test|fermeture) : …` (toutes les 10 min pendant un test),
`PacketWatch : export (Excel|CSV) · …` (une ligne par export : onglets, origine des relevés, période, lignes, taille, durée, issue).

## 0. Compilation et tests

| N° | Cas | Où | Attendu | Résultat |
|---|---|---|---|---|
| 0.1 | `dotnet build` / `dotnet test` (lot 17 + retouches) | Poste | Sans erreur, 645/645 | ✅ 24/10 |
| 0.2 | Idem après le lot 18 | Linux | Sans avertissement, 645/645 | ✅ |
| 0.3 | Idem après le lot 18 | Poste | Sans erreur, 645/645 | ✅ 25/10 (implicite : lots 19 à 22 validés sur le poste) |
| 0.4 | Lots 19 à 22 | Poste | Sans erreur, 795/795 | ✅ 25/10 |
| 0.5 | Après le lot 23 (version 0.3.0) | Linux | Debug et Release sans avertissement, 795/795 | ✅ |
| 0.6 | Après le lot 23 (version 0.3.0) | Poste | Sans erreur, 795/795 | ✅ 25/10 |

## 1. Publication

| N° | Cas | Où | Attendu | Résultat |
|---|---|---|---|---|
| 1.1 | `publish.ps1 -RefreshVendors` | Poste | Registre IEEE téléchargé (~40 000 préfixes MA-L), « Tests : 795/795 réussis » (lu dans un rapport TRX : plus de « réussis » sans nombre comme dans la fiche 0.2.0), `publish\0.3.0\win-x64\PacketWatch.exe` seul, fiche `publish\0.3.0\publication-win-x64.txt` ; `publish\0.2.0\` intact | ✅ 25/10 |
| 1.2 | Taille de l'exe win-x64 | Poste | ≈ 47 Mo ; ligne « Écart » par rapport à `publish\0.2.0\win-x64\PacketWatch.exe` (47,1 Mo, 49 436 059 octets) : attendu entre −0,2 et +0,3 Mo | ✅ 25/10 |
| 1.3 | Taille win-x64 (publication croisée depuis Linux, même base) | Linux | 0.3.0 : **47,2 Mo (49 479 959 octets)** ; 0.2.0 : 49 558 644 → −78 685 octets | ✅ |
| 1.4 | Taille linux-x64 (même base) | Linux | 0.3.0 : **46,9 Mo (49 145 229 octets)** ; 0.2.0 : 49 226 203 → −80 974 octets ; écart affiché par `publish.ps1` | ✅ |
| 1.5 | Propriétés de l'exe (clic droit → Détails) | Poste | Version 0.3.0, description, icône | ✅ 25/10 |
| 1.6 | Exe copié seul dans un dossier vierge, lancé | Poste | Fenêtre en < 3 s, aucune installation | ✅ 25/10 |
| 1.7 | `publish.ps1 -ExpectedTests 790` (nombre volontairement faux) | Linux | Publication faite, ligne jaune « 795 tests exécutés, 790 attendus », fiche « 795/795 réussis (attendu : 790) » | ✅ |

## 2. Journal

| N° | Cas | Où | Attendu | Résultat |
|---|---|---|---|---|
| 2.1 | En-tête au lancement | Linux | `PacketWatch 0.3.0`, ligne `Fabricants : base embarquée (351 197 octets compressés)` | ✅ |
| 2.2 | En-tête au lancement de l'exe publié | Poste | Idem (taille de la base rafraîchie) | ✅ 25/10 |
| 2.3 | Onglet « Réseaux à proximité » ouvert | Poste | `base des fabricants chargée`, `cibles relevées`, `Wi-Fi (analyse) : NoAdapter` (ou `ServiceStopped`) | ✅ 25/10 |
| 2.4 | Bilans pendant un test | Linux | Une ligne toutes les N min + « fin du test » / « fermeture » | ✅ |
| 2.5 | Aucune ligne ERREUR / FATAL après la recette complète | Poste | Seulement INFO (et AVERT. Avalonia éventuels) ; les erreurs **provoquées** par 9.8 donnent des lignes ERREUR attendues | ✅ 25/10 |
| 2.6 | Lignes d'export | Linux | Une ligne INFO par export (Excel / Excel + Données / CSV + résumé), origine des relevés « relevé du test » ou « relevé à l'export » | ✅ |
| 2.7 | Lignes d'export | Poste | Idem, plus une ligne par annulation ou erreur (9.7, 9.8) | ✅ 25/10 |

## 3. Test d'une heure — panneau chemin (§V2.2, plan lot 14)

| N° | Cas | Où | Attendu | Résultat |
|---|---|---|---|---|
| 3.1 | Banc d'endurance 62 min : vraie fenêtre, ping réel 127.0.0.1 à 100 ms, chemin simulé de 9 sauts (saut muet, routeur limité à 10 %, répondant du saut 5 changé toutes les 10 min), bascule d'onglet toutes les 5 min | Linux | Retard UI < 250 ms, mémoire stable, chemin suivi sans interruption | ✅ voir § Résultats |
| 3.2 | `8.8.8.8`, 200 ms, 1 h, fenêtre au premier plan puis en arrière-plan | Poste | Bilans : retard UI max < 250 ms (hors premier bilan), 0 à-coup ; mémoire privée stable (± 30 Mo entre le bilan de 10 min et celui de 60 min) ; survol et défilement fluides à la fin ; « stable depuis » cohérent | ✅ 25/10 |
| 3.3 | Exports à la fin du test d'une heure | Poste | Rapport Excel : 8.1 à 8.11 ; CSV : 9.6 | ✅ 25/10 |
| 3.4 | `2001:4860:4860::8888` (IPv6) 10 min | Poste | Chemin découvert en IPv6, sauts nommés | ✅ 25/10 |
| 3.5 | `--no-path` | Poste | Panneau absent, bilan « chemin désactivé » | ✅ 25/10 |
| 3.6 | Câble Ethernet débranché 30 s puis rebranché, pendant un test | Poste | Grille : pertes/réseau indisponible ; chemin : « réseau indisponible » puis redécouverte ; aucune erreur brute | ✅ 25/10 |
| 3.7 | Banc lot 23 (4 min) : vraie fenêtre, ping réel 127.0.0.1 à 100 ms, 5 exports par la vraie fenêtre d'export pendant le test | Linux | Exports réussis, 0 à-coup ≥ 250 ms dans les bilans | ✅ voir § Résultats lot 23 |

## 4. Onglets et « Réseaux à proximité »

| N° | Cas | Où | Attendu | Résultat |
|---|---|---|---|---|
| 4.1 | Cibles : passerelle (box), DNS, DHCP, voisins, repères | Poste | Rôles fusionnés, fabricants renseignés (base rafraîchie), « Vu il y a … » | ✅ 25/10 |
| 4.2 | Retouche : « Actualiser » des cibles, « relevé à HH:mm:ss » | Poste | Nouveau relevé sans balayage Wi-Fi ; bouton grisé pendant le relevé | ✅ 25/10 |
| 4.3 | Retouche : nom d'hôte en titre de carte | Poste | Nom si DNS inverse abouti, sinon IP ; « Tester » garde l'IP | ✅ 25/10 |
| 4.4 | « Tester » une cible pendant un test non exporté | Poste | Confirmation §6.3, puis bascule sur l'onglet Test | ✅ 25/10 |
| 4.5 | Section Wi-Fi sur PC sans carte | Poste | « Aucune carte Wi-Fi sur cette machine. » (ou « Service Wi-Fi arrêté. »), jamais d'erreur | ✅ 25/10 |
| 4.6 | Section Wi-Fi sous Linux | Linux | « Wi-Fi non disponible sous Linux. », cibles relevées | ✅ |
| 4.7 | Cible sur interface virtuelle (VirtualBox host-only `192.168.56.1` si présente) | Poste | IP source et interface de la carte virtuelle | ✅ 25/10 |

## 5. Retouche du panneau chemin (24/10)

| N° | Cas | Où | Attendu | Résultat |
|---|---|---|---|---|
| 5.1 | Chemin long (≥ 10 sauts, ex. `1.1.1.1` ou un site lointain) avec barre de défilement | Poste | La colonne « Perte » reste visible à gauche de la barre | ✅ 25/10 |

## 6. Non mesuré (aucun poste disponible)

| Cas | Risque | Couverture actuelle | Pour le mesurer |
|---|---|---|---|
| Wi-Fi réel : liste BSS, éléments d'information, débit, occupation des canaux | Disposition mémoire `wlanapi`, éléments réels non prévus | 169 tests sur fixtures synthétiques conformes à la norme ; plage des éléments contrôlée ; aucune exception possible (indisponibilité `Failed`) | Portable Windows 10/11 : onglet « Réseaux à proximité » + `tools/PacketWatch.V2Check wifi` (captures à copier dans `tests/…/Wifi/Fixtures/<nom>/`) |
| Refus de l'autorisation de localisation (Windows 11 24H2+) | Code d'erreur différent de l'hypothèse (5 ou liste vide) | Testé sur faux `wlanapi` | Portable : Paramètres → Confidentialité → Localisation désactivée ; journal `Wi-Fi (analyse) : …` |
| Balayage `WlanScan` (notifications ACM) | Attente trop longue / trop courte | Repli à 4 s fixes, plafond 10 s | Portable : « Actualiser », durée lue au journal |
| VPN (IP source / interface, chemin à travers le tunnel) | Sauts muets dans le tunnel, interface mal nommée | V1 : classification `Vpn` testée ; chemin : sauts muets gérés | Poste avec client VPN |
| Windows Server 2016 (ping à TTL, service WLAN absent) | Code d'ouverture WLAN différent (1062 / DLL absente) | `ServiceMissing` sur `DllNotFoundException` et code 1060, testé sur faux | Server 2016 : test 8.8.8.8 + onglet Réseaux, journal |
| Windows 10 | Rendu, manifeste | Manifeste compatible Win10 (V1) | Poste Windows 10 |

## 7. Séparateur grille / chemin (V2.1, lot 19)

Pendant un test vers `8.8.8.8` (100 ms pour voir la grille bouger), panneau chemin affiché.

| N° | Cas | Où | Attendu | Résultat |
|---|---|---|---|---|
| 7.1 | Glisser le séparateur lentement vers la gauche puis vers la droite | Poste | Curseur ↔, poignée bleue au survol et pendant le glisser ; grille réorganisée par groupes de 10 (60 → 20 symboles par ligne), ligne « direct » toujours complète ; mini-grilles du chemin plus longues (titre « −N s ») quand le panneau s'élargit ; aucune saccade | ✅ 25/10 |
| 7.2 | Butées | Poste | La grille ne descend pas sous ≈ 360 px ; le panneau ne descend pas sous ≈ 560 px (30 tours et la colonne « Équipement » lisibles) | ✅ 25/10 |
| 7.3 | Double-clic sur le séparateur | Poste | Panneau remis à 600 px ; un simple clic sans déplacement ne change rien | ✅ 25/10 |
| 7.4 | Largeur conservée | Poste | Gardée après « Arrêter » + nouveau test, « Masquer » / « Chemin réseau », passage par l'onglet « Réseaux à proximité » ; revient à 600 px au relancement de l'exe | ✅ 25/10 |
| 7.5 | Fenêtre rétrécie puis agrandie | Poste | Le panneau cède la place pour garder ≈ 360 px de grille, puis reprend sa largeur choisie ; fenêtre non rétrécissable sous ≈ 960 px panneau affiché | ✅ 25/10 |
| 7.6 | Glisser hors direct (grille remontée dans l'historique) | Poste | Le premier ping visible reste en haut pendant et après le glisser | ✅ 25/10 |
| 7.7 | Bilan du journal après une minute de va-et-vient | Poste | « à-coups ≥ 250 ms : 0 » | ✅ 25/10 |
| 7.8 | Banc lot 19 (glisser lent, va-et-vient rapide, butées, double-clic, fenêtre 1 100 / 700 / 1 600) | Linux | 0 à-coup ≥ 250 ms, largeurs et tours cohérents | ✅ (lot 19) |

## 8. Rapport Excel (V2.1, lots 20 à 22)

À faire **à la fin du test d'une heure vers `8.8.8.8` (3.2)**, test en cours (non arrêté), avec au moins une pause / reprise
pendant le test, et si possible le câble débranché 30 s (3.6). Fichiers ouverts dans **Excel FR**.

| N° | Cas | Où | Attendu | Résultat |
|---|---|---|---|---|
| 8.1 | « Exporter les données » → Excel (par défaut) → « Exporter… » | Poste | Estimation « ≈ 300 lignes de grille · n événements · n sauts · environ 50–60 ko » ; export < 5 s ; fichier ouvert **sans message de réparation** | ✅ 25/10 |
| 8.2 | Onglets | Poste | « Récap », « Chemin réseau », « Réseaux à proximité » (+ « Données » si cochée), dans cet ordre | ✅ 25/10 |
| 8.3 | Récap — en-tête | Poste | Destination, IP cible, IP source, interface (Ethernet + description), profil Internet et seuils, intervalle 200 ms + timeout, Début, « Fin (instantané) », Durée, État « En cours (rapport exporté pendant le test) », version 0.3.0, nom du poste | ✅ 25/10 |
| 8.4 | Récap — mesures et indicateur | Poste | Envoyés / réponses / perdus / taux / min / moy / max cohérents avec la fenêtre au moment de l'export ; pire série « à HH:mm:ss » ; indicateur = celui de la barre d'état, avec explication et règles | ✅ 25/10 |
| 8.5 | Récap — grille colorée | Poste | 60 cases par ligne en 6 groupes de 10 séparés par une colonne étroite, couleurs et symboles de la légende de l'appli (vert / jaune / orange / rouge, gris pour un saut muet), heure de début de ligne en colonne A, ≈ 300 lignes pour 1 h ; ligne de marquage fusionnée (« Pause de … · reprise à … », « Réseau perdu ») à l'endroit de la pause / coupure ; quadrillage masqué | ✅ 25/10 |
| 8.6 | Format des dates (Excel FR) | Poste | Début / Fin `jj/mm/aaaa hh:mm:ss` ; heures de la grille `hh:mm:ss` ; Durée `[h]:mm:ss` (ex. `1:00:12`) ; onglet « Données » : horodatage `jj/mm/aaaa hh:mm:ss,000` (virgule) ; taux en `0,00 %` | ✅ 25/10 |
| 8.7 | Récap — événements | Poste | Pause / reprise, « Coupure · n pings perdus consécutifs (…) » si câble débranché, changements de chemin, chacun avec son heure | ✅ 25/10 |
| 8.8 | Chemin réseau | Poste | Un saut par ligne (n°, IP, nom DNS, fabricant du saut 1 = box, rôle, profil, envoyés, perdus, perte cumulée, perte dernière minute, latences, état « Muet » / « n adresses ») ; bloc « Analyse » = explications de l'encart ; « Stable depuis », « Redécouvertes » ; liste des changements de chemin | ✅ 25/10 |
| 8.9 | Réseaux à proximité **pendant le test** : ouvrir l'onglet « Réseaux à proximité » pendant le test, revenir sur « Test », exporter | Poste | Cibles : « relevé à HH:mm:ss (pendant le test) » ; Wi-Fi : « Aucune carte Wi-Fi sur cette machine. » (ou « Service Wi-Fi arrêté. ») écrit en clair ; journal `proximité (cibles : relevé du test, Wi-Fi : relevé du test)` | ✅ 25/10 |
| 8.10 | Réseaux à proximité **à l'export** : nouveau test sans passer par l'onglet, exporter | Poste | « relevé à HH:mm:ss (au moment de l'export) » ; barre « Relevé des réseaux à proximité… » brève (< 4 s) ; journal `relevé à l'export` | ✅ 25/10 |
| 8.11 | « Données brutes » cochée | Poste | Onglet « Données » : mêmes colonnes que le CSV, filtre automatique, volets figés sous l'en-tête, horodatage ms (8.6) ; ≈ 50 000 lignes, ≈ 2 Mo pour 1 h ; export < 10 s | ✅ 25/10 |
| 8.12 | Limite d'Excel (onglet « Données » > 1 048 575 lignes) | Linux | Bandeau « L'onglet « Données » dépasserait la limite d'Excel… », « Exporter » grisé, réactivé en réduisant la période ou en décochant ; `TooManyRows` au retour → fenêtre laissée ouverte (tests `ExportViewModelTests`, rendu Xvfb du lot 22). Non reproductible sur le poste en temps raisonnable (≈ 19 h à 200 ms avec 10 sauts) | ✅ (lot 22) |
| 8.13 | Rapport d'un test court arrêté (2 min), puis rapport d'un test en pause | Poste | État « Terminé » / « En pause » ; « Fin » au lieu de « Fin (instantané) » pour le test arrêté | ✅ 25/10 |

## 9. Fenêtre d'export (V2.1, lot 22)

| N° | Cas | Où | Attendu | Résultat |
|---|---|---|---|---|
| 9.1 | Première ouverture après le lancement | Poste | Carte « Rapport Excel (.xlsx) » sélectionnée ; « Données brutes » décochée ; cases du contenu grisées (« seulement pour l'onglet « Données » ») ; liste des onglets à la place de l'aperçu ; ni résumé .txt ni « Format du CSV » | ✅ 25/10 |
| 9.2 | Format mémorisé | Poste | Choisir CSV puis fermer (exporter **ou** annuler) → réouverture en CSV ; relancer l'exe → Excel | ✅ 25/10 |
| 9.3 | Boîte d'enregistrement Windows | Poste | Titre « Exporter le rapport Excel » / « Exporter les données du test (CSV) » ; type « Classeur Excel (*.xlsx) » / « Fichier CSV (*.csv) » ; nom proposé `PacketWatch_<destination>_<aaaammjj-HHmm>.xlsx` ; nom saisi sans extension → extension ajoutée | ✅ 25/10 |
| 9.4 | Contenu conservé d'un format à l'autre | Poste | Décocher « Chemin » en CSV, passer en Excel puis revenir en CSV : choix conservé ; période commune aux deux formats | ✅ 25/10 |
| 9.5 | CSV inchangé par rapport à 0.2.0 | Poste | Aperçu, description des colonnes, « Joindre un résumé lisible (.txt) », format français / international, bandeau et découpage au-delà de la limite d'Excel | ✅ 25/10 |
| 9.6 | Export CSV à la fin du test d'une heure (≈ 18 000 pings + ≈ 3 600 tours × sauts) | Poste | Estimation affichée, export < 10 s, CSV + résumé ouverts dans Excel FR (horodatage affiché `mm:ss,0` : anomalie A2 connue) | ✅ 25/10 |
| 9.7 | Annulation | Poste | « Annuler » dans la boîte d'enregistrement → fenêtre d'export toujours ouverte, rien d'écrit ; « Annuler » ou croix **pendant** l'export (« Données brutes » cochée pour qu'il dure) → fenêtre fermée, aucun fichier ni `~*.tmp` dans le dossier, aucun message d'erreur ; journal « annulé » | ✅ 25/10 |
| 9.8 | Erreurs | Poste | (a) rapport réexporté sous le même nom alors qu'il est **ouvert dans Excel** → « Export impossible : erreur d'écriture du fichier (ouvert dans Excel ?). » (ou « accès refusé ») dans la barre d'état, le fichier ouvert n'est pas abîmé, aucun `~*.tmp` laissé ; (b) export vers `C:\Windows\` → « accès refusé » ; détail au journal, aucune fenêtre d'erreur brute | ✅ 25/10 |
| 9.9 | Le test continue pendant l'export | Poste | La grille avance pendant l'export ; bouton « Exporté » 2,5 s ; message « Export enregistré : x.xlsx (N lignes) » (chemin en infobulle) ; « + résumé .txt » seulement en CSV | ✅ 25/10 |
| 9.10 | Période « De … à » | Poste | Plage par défaut = tout le test (correctif du lot 22) ; période partielle (ex. 10 min) → Récap « Période exportée », grille et mesures limitées à la période | ✅ 25/10 |
| 9.11 | Banc lot 23 : Excel, Excel + Données, CSV + résumé, Excel après passage par l'onglet, Excel + Données en pause | Linux | 5 exports réussis, fichiers relus (onglets, formats), origine des relevés correcte, 0 à-coup | ✅ voir § Résultats lot 23 |

## Résultats du banc lot 23 (Linux, 3.7 et 9.11) — 25/10/2026 09:57 → 10:02

Banc hors dépôt (projet jetable référençant l'App) : `App` réelle (avec son `RunMonitor` à 10 min) et `MainWindow` réelle sous Xvfb
1600×900, test réel `127.0.0.1 --interval 100` (chemin réel : 1 saut), second `RunMonitor` à 30 s pour le banc, échantillonnage du
retard UI toutes les 20 ms (8 premières secondes exclues). Les exports passent par la vraie `ExportWindow` (boîte d'enregistrement
remplacée par un chemin fixe), clic sur « Exporter… » 1,5 s après l'ouverture.

| Temps | Export | Estimation affichée | Durée (journal) | Fichier | Retard UI max fenêtre ouverte |
|---|---|---|---|---|---|
| 0:40 | Excel (défaut) | 7 lignes de grille · 0 événement · 1 saut · ≈ 9 ko | 112 ms (relevé à l'export compris) | 9 346 o | 168 ms (première ouverture de la fenêtre) |
| 1:20 | Excel + Données | 14 lignes · 1 saut · Données : 890 lignes · ≈ 48 ko | 27 ms | 51 477 o (Données : 907 lignes) | 59 ms |
| 2:00 | CSV + résumé .txt | 1 331 lignes · ≈ 97 ko | 13 ms | 101 445 o + 2 853 o | 79 ms |
| 2:50 | Excel après passage par l'onglet (2:30–2:40) | 29 lignes · ≈ 13 ko | 14 ms | 12 937 o | 55 ms |
| 3:30 | Excel + Données, test en pause | 37 lignes · 1 événement · Données : 2 324 lignes · ≈ 113 ko | 45 ms | 117 014 o | 69 ms |

- **Fluidité** : 12 475 échantillons de 20 ms, retard max 168 ms (une seule fois ≥ 100 ms, première ouverture de la fenêtre d'export),
  **0 ≥ 250 ms** ; toutes les lignes « Bilan » : `à-coups ≥ 250 ms : 0`. Retard max des bilans : 2 à 167 ms (240 ms sur le bilan
  « fin du test » du `RunMonitor` de l'App, qui couvre aussi le démarrage).
- **Relevés « Réseaux à proximité »** : avant le passage par l'onglet → `relevé à l'export` ; après → `relevé du test` (« relevé à
  10:00:21 (pendant le test) » dans le rapport). Wi-Fi : « Wi-Fi non disponible sous Linux. ».
- **Fichiers relus** (openpyxl) : onglets Récap / Chemin réseau / Réseaux à proximité (+ Données), Récap 0.3.0 « En pause (rapport
  exporté pendant le test) », « Fin (instantané) », durée `[h]:mm:ss` ; Données : horodatage `dd/mm/yyyy hh:mm:ss.000`, filtre
  `A1:L2325`, volets `A2`.
- Barre d'état finale : « Export enregistré : excel-donnees-pause.xlsx (2441 lignes) », aucune erreur ; journal sans ERREUR / FATAL
  (AVERT. Avalonia de Xvfb : DBus, GLX, AT-SPI).
- Mémoire privée 271 → 280 Mo, tas GC 3 → 12 Mo ; GC gen2 ≈ 5/s (rendu logiciel X11, voir lot 18).
- Données volumineuses (rapport d'une heure, 1 M cellules) : mesurées aux lots 20 et 21 (≈ 1 s) ; mesure réelle : 8.1 / 8.11 sur le poste.

## Résultats du banc d'endurance (Linux, 3.1) — 24/10/2026 22:02 → 23:05

Banc hors dépôt (projet jetable référençant l'App) : `App` réelle, `MainWindow` réelle sous Xvfb 1600×900, `RunMonitor` à 5 min.

| Temps | Pings | Tours chemin | Mémoire privée | Tas GC | Retard UI max | À-coups ≥ 250 ms |
|---|---|---|---|---|---|---|
| 5 min | 3 004 | 289 | 293 Mo | 6 Mo | 228 ms (démarrage) | 0 / 601 |
| 10 min | 6 005 | 579 | 297 Mo | 6 Mo | 51 ms | 0 / 600 |
| 20 min | 12 005 | 1 158 | 320 Mo | 6 Mo | 16 ms | 0 / 600 |
| 30 min | 18 006 | 1 737 | 337 Mo | 6 Mo | 5 ms | 0 / 600 |
| 45 min | 27 007 | 2 606 | 338 Mo | 6 Mo | 25 ms | 0 / 600 |
| 60 min | 36 009 | 3 474 | 346 Mo | 10 Mo | 4 ms | 0 / 600 |
| 62 min (fermeture) | 37 206 | 3 590 | 342 Mo | 10 Mo | 21 ms | 0 / 239 |

- **Fluidité** : aucun à-coup en 62 min (7 400 tics) ; retard max 51 ms après le démarrage. Grille et panneau rafraîchis à 10 pings/s + 1 tour/s, 12 bascules d'onglet.
- **Mémoire** : tas managé stable (6 → 10 Mo) ; mémoire privée +50 Mo sur les 30 premières minutes puis palier (337 → 346 Mo) : caches natifs du rendu logiciel Skia/X11, pas de fuite managée. Sur Windows (rendu matériel) la valeur absolue sera bien plus basse : critère = palier après 30 min.
- **Chemin** : état `Tracking` à chaque bilan, 9 sauts, ≈ 0,97 tour/s (tours retardés par le timeout de 1 s du saut muet).
- **GC gen2 ≈ 12/s** (raison « induit non forcé ») : pression mémoire du tampon d'image du rendu logiciel Avalonia sous X11, ≈ 1/s fenêtre inactive. Propre à Xvfb, sans effet visible (tas de 6 Mo). À vérifier sur le poste : compteur `GC gen2` du bilan Windows.
- Journal : 12 relevés de cibles (1–105 ms), 12 analyses Wi-Fi `UnsupportedPlatform` (0–1 ms), aucune ligne ERREUR / FATAL.

## Anomalies

| N° | Gravité | Description | Statut |
|---|---|---|---|
| A1 | Faible | Sous Linux, « Actualiser » (Wi-Fi) reste visible alors que le Wi-Fi n'y est jamais disponible (lot 17) | Connue, laissée en l'état |
| A2 | Faible | Excel FR affiche l'horodatage du CSV au format `mm:ss,0` (lot 15) | Réglée par le rapport Excel (0.3.0, format `jj/mm/aaaa hh:mm:ss,000`) ; inchangée en CSV (décision du 24/10) |
