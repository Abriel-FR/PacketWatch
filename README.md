## Présentation

PacketWatch vous dit en quelques secondes si une connexion réseau est stable. Vous indiquez une destination (une adresse IP ou un nom), l'outil l'interroge en continu et affiche chaque réponse sous forme d'un symbole coloré. Il suit aussi chaque équipement traversé pour l'atteindre, et liste les réseaux autour de votre poste. Ce guide décrit la version 0.3.0.

Sa devise : **je lance, je renseigne une destination, je vois immédiatement si le réseau est stable.**

À quoi il sert :

- Vérifier si une coupure ou un ralentissement vient du réseau (Wi-Fi faible, câble défectueux, box saturée, VPN…).
- Laisser tourner un test pendant des heures pour attraper une coupure intermittente.
- Voir **à quel endroit** du chemin les problèmes commencent : chez vous, chez votre fournisseur d'accès ou plus loin.
- Repérer les équipements et les réseaux Wi-Fi proches de votre poste, et les tester en un clic.
- Joindre à un ticket un **rapport Excel** clair et horodaté.

Ce qu'il faut savoir :

- Un seul fichier `PacketWatch.exe`, rien à installer, aucune connexion Internet nécessaire.
- Fonctionne sans droits administrateur, sur Windows 10, Windows 11 et Windows Server 2016 ou plus récent. Une version Linux existe aussi (sans la partie Wi-Fi).
- PacketWatch ne modifie rien sur votre poste ni sur le réseau : il se contente d'envoyer des « pings » (de petites demandes de réponse) et de mesurer le temps de retour. Il ne change jamais de réseau Wi-Fi.

## Démarrage rapide

1. Double-cliquez sur `PacketWatch.exe`.
2. Tapez la destination à tester, par exemple `8.8.8.8` (un serveur sur Internet), `192.168.1.1` (souvent votre box) ou un nom comme `google.fr`.
3. Appuyez sur **Entrée** (ou cliquez sur **Démarrer**).
4. Regardez la grille se remplir et le voyant en bas à gauche : vert, tout va bien ; jaune, orange ou rouge, il y a un souci. Le panneau **Chemin réseau**, à droite, montre où le problème apparaît.
5. Quand vous avez vu ce qu'il vous fallait, cliquez sur **Arrêter**, puis éventuellement sur **Exporter les données** pour enregistrer un rapport Excel.

Quelle destination choisir ?

| Vous voulez savoir si… | Destination à tester |
| --- | --- |
| votre Wi-Fi ou votre câble fonctionne bien | votre box ou routeur (souvent `192.168.1.1` ou `192.168.1.254`) |
| Internet fonctionne bien | `8.8.8.8` ou `1.1.1.1` |
| un serveur ou une imprimante précise répond | son adresse IP ou son nom |

Astuce : si Internet est lent, testez d'abord la box. Si la box répond mal, le problème est chez vous (Wi-Fi, câble). Si la box répond bien mais pas `8.8.8.8`, le problème est plutôt du côté de l'accès Internet.

## Fonctionnement et utilisation

### La fenêtre, de haut en bas

1. **Onglets** : « Test » (la fenêtre de test décrite ici) et « Réseaux à proximité ». L'onglet Test affiche la destination, la pastille du voyant et l'état du test (en cours, en pause, terminé). Le test continue quel que soit l'onglet affiché.
2. **Barre de contrôle** : destination, intervalle, boutons Démarrer, Pause et Arrêter.
3. **Informations de connexion** : l'adresse testée, l'adresse de votre poste utilisée pour la joindre, la carte réseau empruntée (Ethernet, Wi-Fi, VPN…) et l'heure de démarrage. Survolez la carte réseau pour voir son nom complet.
4. **Grille de signal** : un symbole par ping, la partie principale de l'écran.
5. **Chemin réseau** : à droite de la grille, une ligne par équipement traversé. Un séparateur entre les deux permet de régler leur largeur.
6. **Légende** : la signification des symboles et le profil utilisé.
7. **Statistiques** : le bilan chiffré depuis le début du test.
8. **Barre d'état** : le voyant de stabilité, les messages et le bouton Exporter les données.

*Diagram: La fenêtre PacketWatch pendant un test vers 8.8.8.8 (fenêtre principale · les 6 zones numérotées)*

Exemple d'écran pendant un test, dans sa première version (sans les onglets ni le panneau Chemin réseau) : les zones gardent la même disposition, et le bouton Copier les résultats y est devenu Exporter les données.

### Lire la grille

Chaque ping donne un symbole, de gauche à droite. Une ligne compte jusqu'à 60 symboles, par groupes de 10, et commence par son heure. Si la grille est étroite (fenêtre réduite ou panneau Chemin réseau élargi), elle passe à 50, 40… jusqu'à 10 symboles par ligne, sans rien perdre.

| Symbole | Couleur | Signification |
| --- | --- | --- |
| `\|` | vert | bonne réponse, rapide |
| `:` | jaune | réponse correcte mais un peu lente |
| `-` | orange | réponse lente |
| `X` | rouge | aucune réponse (ping perdu) |
| `·` | gris | équipement muet (dans le panneau Chemin réseau seulement) : il ne répond pas aux pings, ce n'est pas une perte |

*Diagram: Une minute de test : les problèmes sautent aux yeux (exemple de grille · 6 lignes commentées)*

Ce qu'il faut retenir : une grille pleine de `|` verts, c'est une connexion saine. Des `X` isolés sont des pertes ponctuelles. Des blocs de `X` sont des coupures.

Ce qui est « rapide » dépend de la destination. PacketWatch choisit tout seul le bon profil, affiché dans la légende :

| Profil | Utilisé pour | Bon | Moyen | Lent |
| --- | --- | --- | --- | --- |
| LAN | votre réseau local (box, imprimante, serveur interne) | moins de 10 ms | 10 à 49 ms | 50 ms et plus |
| Internet | tout le reste | moins de 50 ms | 50 à 149 ms | 150 ms et plus |

Au-delà de 150 ms, les appels audio et la visioconférence commencent à se dégrader.

Dans la grille, vous pouvez aussi :

- **Survoler un symbole** : heure exacte, temps de réponse ou cause de l'échec.
- **Survoler l'heure d'une ligne** : résumé de la ligne (pertes, moyenne, maximum).
- **Remonter** avec la molette ou les flèches du clavier : la grille ne bouge plus. Le bouton **Revenir au direct** (ou la touche Fin) vous ramène en bas.
- **Utiliser la bande colorée à droite** : elle résume tout le test en miniature. Les zones rouges montrent d'un coup d'œil où ont eu lieu les problèmes ; cliquez dessus pour y aller.

Des **lignes d'événement** s'intercalent dans la grille : pause et reprise, perte ou retour du réseau, changement de carte réseau (par exemple quand un VPN s'active) et, en orange, changement de chemin (« Chemin modifié · saut 5 : A → B »).

### Le voyant de stabilité

Il résume la **dernière minute**, pas tout le test. Un problème ancien disparaît donc du voyant au bout d'une minute, mais reste visible dans la grille et les statistiques.

| Voyant | Signification |
| --- | --- |
| Vert, Connexion stable | aucune perte, aucune réponse lente |
| Jaune, Instabilité légère | quelques pertes isolées ou réponses lentes |
| Rouge, Instabilité forte | plus de 2 % de pertes, 3 pertes d'affilée ou plus, ou beaucoup de réponses lentes |
| Gris, Coupure en cours | au moins 5 pings perdus d'affilée : la destination ne répond plus |

*Diagram: Les quatre états du voyant, tels qu’ils s’affichent (barre d'état · 4 états du voyant)*

Une courte explication chiffrée s'affiche à côté du voyant (par exemple « 2 pertes sur 1 min ») ; survolez-le pour le détail.

### Les statistiques

- **Envoyés, reçus, perdus** et **taux de perte**.
- **Min, Moy, Max** : temps de réponse le plus court, moyen et le plus long. « < 1 ms » signifie moins d'une milliseconde.
- **Pire série** : le plus grand nombre de pings perdus d'affilée, avec son heure. C'est le meilleur indicateur de la plus longue coupure.

### Pause, arrêt et nouveau test

- **Pause** suspend le test ; **Reprendre** le relance. Les statistiques sont figées pendant la pause.
- **Arrêter** termine le test : les résultats restent affichés.
- **Démarrer** à nouveau lance un nouveau test. Si le précédent n'a pas été exporté, un bandeau vous demande de confirmer son effacement.
- L'**intervalle** (temps entre deux pings : 100, 200, 500 ou 1000 ms, 200 par défaut) ne se change que lorsque le test est arrêté. 100 ms détecte les micro-coupures ; 1000 ms convient aux tests de plusieurs heures.
- PacketWatch ne se ferme jamais tout seul : fermez la fenêtre quand vous avez fini.

### Le chemin réseau

Le panneau **Chemin réseau**, à droite de la grille, montre chaque équipement (« saut ») que vos pings traversent pour atteindre la destination : votre box, les routeurs de votre fournisseur, puis ceux d'Internet. Il est relevé en continu, un tour par seconde, pendant tout le test.

Chaque ligne indique :

- le **numéro du saut** et son **adresse IP** ;
- son **rôle** quand il est connu : Passerelle (le premier, souvent votre box), Destination (le dernier), Réseau privé ;
- son **nom** quand il en a un, et le **fabricant** de votre box pour le saut 1 ;
- une **mini-grille** des derniers tours, avec les mêmes symboles et couleurs que la grille principale, alignée dans le temps (la colonne de droite = maintenant) ;
- la **latence moyenne** et la **perte de la dernière minute** (en orange à partir de 5 %).

Survolez un symbole pour l'heure et la latence, ou une ligne pour les statistiques complètes du saut. L'en-tête donne le nombre de sauts et l'heure depuis laquelle le chemin est stable.

Comment le lire :

- **Les pertes apparaissent à un saut et continuent jusqu'à la destination** : le problème commence à cet endroit. Si c'est le saut 1, il est chez vous (Wi-Fi, câble, box).
- **Un saut perd des pings mais pas ceux d'après** : ce routeur limite simplement ses réponses aux pings. Ce n'est pas une vraie perte, vous pouvez l'ignorer.
- **Un saut muet** (`·` gris, badge « Muet ») ne répond jamais aux pings. C'est courant et sans gravité : il n'est jamais compté comme une perte.
- **« 2 adresses »** : plusieurs routeurs se partagent ce saut à tour de rôle (répartition de charge).

Un **encart d'explication** sous les sauts traduit tout cela en clair, par exemple « pertes à partir du saut 3 » ou « le routeur limite ses réponses, pas une perte réelle ». Quand le chemin change durablement, une ligne orange « Chemin modifié » s'ajoute aussi dans la grille principale.

Commandes du panneau :

- **Relancer** refait une découverte complète du chemin. Elle se fait aussi toute seule toutes les 30 secondes et à chaque changement de réseau.
- **Masquer** cache le panneau et rend toute la largeur à la grille ; le bouton **Chemin réseau**, dans la légende, le réaffiche.
- **Le séparateur** entre la grille et le panneau se glisse à la souris (curseur ↔). Plus le panneau est large, plus ses mini-grilles remontent loin dans le temps (leur titre indique la durée couverte, par exemple « −45 s »). Un double-clic sur le séparateur remet la largeur par défaut. La largeur choisie est gardée d'un test à l'autre, jusqu'à la fermeture de PacketWatch.

Pour un test sans relevé du chemin (il ajoute quelques pings par seconde), lancez PacketWatch avec l'option `--no-path`.

### L'onglet Réseaux à proximité

Cet onglet montre ce qu'il y a autour de votre poste, pour savoir quoi tester. Il ne fait qu'informer : seul le bouton **Tester** agit, et PacketWatch ne change jamais de réseau. Il se met à jour à chaque ouverture de l'onglet ; le test en cours continue pendant ce temps.

**Cibles à tester** : une carte par équipement utile.

| Cible | Ce que c'est |
| --- | --- |
| Passerelle | votre box ou routeur, la porte de sortie de votre réseau |
| DNS, DHCP | les serveurs qui traduisent les noms et distribuent les adresses (souvent la box elle-même) |
| Équipements voisins | les appareils de votre réseau local vus récemment par votre poste (imprimante, NAS, autre PC…) |
| Repères Internet | `8.8.8.8`, `1.1.1.1` et `9.9.9.9`, pour tester l'accès à Internet |

Chaque carte affiche le nom de l'appareil (sinon son adresse IP), son fabricant, depuis quand il a été vu et le profil LAN ou Internet. **Tester** lance un test vers cette cible et vous ramène sur l'onglet Test ; si le test en cours n'a pas été exporté, une confirmation vous est demandée. La cible testée porte la mention « Test en cours ». Le bouton **Actualiser** de cette section refait le relevé (l'heure du relevé est affichée). « Adresse aléatoire possible » signifie que l'appareil masque sa vraie adresse matérielle : son fabricant ne peut pas être identifié.

**Wi-Fi à proximité** (Windows, poste équipé d'une carte Wi-Fi) : un tableau des réseaux captés.

| Colonne | Signification |
| --- | --- |
| SSID | le nom du réseau ; « (réseau masqué) » s'il ne le diffuse pas |
| Signal | en dBm : −60 ou mieux = bon, −60 à −70 = moyen, −70 à −80 = faible, en dessous = très faible |
| Bande · canal | 2,4, 5 ou 6 GHz, et le canal utilisé |
| Sécurité | Ouvert (en orange), WEP, WPA, WPA2, WPA3, Entreprise… |
| Largeur, norme | 20 à 160 MHz ; Wi-Fi 4, 5, 6 ou 6E |
| Débit max | débit théorique annoncé par le point d'accès, pas votre débit réel |
| Fabricant, modèle | quand le point d'accès les indique |

Le réseau auquel vous êtes connecté est surligné (« Connecté »), avec un bouton **Tester la passerelle**. Les autres réseaux ne peuvent pas être testés depuis votre poste ; le bouton **Paramètres Wi-Fi de Windows** ouvre les réglages si vous voulez en changer. **Actualiser** relance une recherche des réseaux (quelques secondes).

**Occupation des canaux** : le nombre de points d'accès qui se gênent sur chaque canal, en 2,4 et 5 GHz, avec votre canal en bleu. Une phrase de synthèse dit avec combien d'autres points d'accès vous partagez votre canal et lequel est le plus libre : une information utile pour régler votre box.

Si la partie Wi-Fi est vide, un message en donne la raison : pas de carte Wi-Fi, service Wi-Fi arrêté ou absent (fréquent sur Windows Server), autorisation de localisation refusée (voir la FAQ), ou Linux, où cette partie n'est pas disponible.

### Exporter les résultats

Le bouton **Exporter les données**, dans la barre d'état, enregistre le test dans un fichier à joindre à un e-mail ou un ticket. Il fonctionne aussi pendant un test en cours ou en pause : le fichier décrit le test à l'instant du clic, et le test continue pendant l'export.

Deux formats au choix, en haut de la fenêtre d'export :

- **Rapport Excel (.xlsx)**, par défaut : un classeur prêt à lire, à ouvrir dans Excel.
- **CSV** : toutes les mesures brutes, une ligne par mesure, pour un traitement dans un tableur ou un autre outil.

Le dernier format choisi est repris au prochain export, jusqu'à la fermeture de PacketWatch. Le nom proposé est de la forme `PacketWatch_8.8.8.8_20261025-1402.xlsx`.

Le rapport Excel contient trois onglets, plus un quatrième en option :

| Onglet | Contenu |
| --- | --- |
| Récap | destination, adresses, carte réseau, début, fin et durée ; statistiques ; état du voyant et son explication ; liste horodatée des événements (pauses, pertes de réseau, changements de chemin, coupures d'au moins 5 pings) ; la grille complète en cases colorées, 60 par ligne |
| Chemin réseau | un saut par ligne (adresse, nom, fabricant, rôle, pertes, latences, état), l'analyse de l'encart d'explication et la liste des changements de chemin |
| Réseaux à proximité | les cibles et les réseaux Wi-Fi, avec l'heure du relevé et s'il date du test ou du moment de l'export |
| Données (case **Données brutes**, décochée par défaut) | chaque ping, chaque mesure du chemin et chaque événement, une ligne chacun, filtrables |

La fenêtre d'export permet aussi de :

- choisir la **période** : tout le test, ou une plage horaire « De … à … » (au format HH:mm:ss) ; statistiques et grille du rapport sont alors calculées sur cette plage seulement ;
- choisir le **contenu** des données brutes : pings, chemin, événements (en Excel, ces cases ne concernent que l'onglet Données) ;
- voir une **estimation** du nombre de lignes et de la taille du fichier avant d'exporter.

En CSV, deux options de plus : le **format** (Excel français, avec `;` et virgule décimale, par défaut, ou International) et un **résumé lisible** `.txt` du même nom, à coller dans un message. Le résumé reprend l'ancien texte de Copier les résultats, avec une section Chemin réseau.

Une fois l'export terminé, le bouton affiche « Exporté » et la barre d'état « Export enregistré : … » (survolez pour voir le chemin du fichier). **Annuler** ou la croix arrêtent l'export sans laisser de fichier incomplet. Excel est limité à environ 1 million de lignes : un test très long avec les données brutes peut dépasser cette limite. Un bandeau vous propose alors de réduire la période ou de décocher Données brutes. En CSV, vous pouvez aussi découper le fichier en plusieurs parties.

### Lancer depuis un raccourci ou une invite de commande

Vous pouvez démarrer un test directement, sans rien taper dans la fenêtre :

```
PacketWatch.exe 8.8.8.8 --interval 100
```

| Option | Rôle |
| --- | --- |
| `--interval 100\|200\|500\|1000` | intervalle entre deux pings, en ms |
| `--timeout 2000` | temps d'attente maximal d'une réponse, en ms (1000 par défaut) |
| `-4` ou `-6` | force l'IPv4 ou l'IPv6 |
| `--no-path` | désactive le relevé du chemin réseau pour ce lancement (le panneau Chemin réseau n'apparaît pas) |

Une option mal écrite n'empêche pas le lancement : un message orange s'affiche dans la barre d'état et la valeur par défaut est utilisée. Astuce : créez un raccourci avec la destination déjà renseignée pour tester votre box en un double-clic.

## FAQ et erreurs fréquentes

### Messages à l'écran

| Message ou situation | Ce que ça veut dire | Que faire |
| --- | --- | --- |
| Le test ne démarre pas, message sous le champ | la destination est vide ou mal écrite | vérifiez la saisie ; une adresse IPv4 s'écrit en entier, par exemple `192.168.1.1` (pas `192.168.1`) |
| « Impossible de résoudre ce nom » | le nom saisi est inconnu | vérifiez l'orthographe, ou essayez l'adresse IP directement |
| « Aucune adresse IPv6 pour ce nom » | vous avez forcé l'IPv6 (`-6`) mais la destination n'en a pas | relancez sans `-6`, ou avec `-4` |
| IP source « Réseau indisponible » | votre poste n'a plus de connexion | vérifiez le câble, le Wi-Fi ou le mode avion ; le test reprend tout seul au retour du réseau |
| Message orange dans la barre d'état | une option de lancement est incorrecte | survolez le message pour voir l'aide ; la valeur par défaut est utilisée |
| « Erreur inattendue, l'application continue » | un incident interne a été intercepté | le test continue normalement ; si cela se répète, transmettez le journal (voir plus bas) |
| Chemin réseau « Réseau indisponible » | le poste a perdu sa connexion pendant le relevé du chemin | rien à faire : le chemin est redécouvert tout seul au retour du réseau |
| Chemin réseau « la destination ne répond pas au ping » | le chemin s'arrête au dernier équipement qui a répondu | voir la question sur les X ci-dessous |
| Wi-Fi « Aucune carte Wi-Fi » ou « Service Wi-Fi arrêté » | le poste n'a pas de Wi-Fi, ou le service Wi-Fi de Windows ne tourne pas (cas habituel d'un PC fixe ou d'un serveur) | normal sur un poste en câble ; les cibles à tester restent disponibles |
| Wi-Fi « autorisation de localisation » | Windows refuse la liste des réseaux Wi-Fi aux applications sans autorisation de localisation | cliquez sur le lien du message et autorisez la localisation pour les applications de bureau, puis Actualiser |
| Export : bandeau « dépasserait la limite d'Excel » | les données brutes dépassent environ 1 million de lignes | réduisez la période, décochez Données brutes, ou exportez en CSV découpé |
| Message d'erreur après un export | le fichier n'a pas pu être écrit (dossier protégé, disque plein, fichier ouvert dans Excel…) | fermez le fichier s'il est ouvert, ou choisissez un autre dossier (Documents, Bureau), puis réessayez |

### Questions fréquentes

**Je n'ai que des `X` alors que le site fonctionne dans mon navigateur. Pourquoi ?** Certains serveurs et pare-feu ne répondent pas aux pings, volontairement. 100 % de `X` dès le départ signifie en général que la destination refuse les pings, pas qu'elle est en panne. Testez une autre destination, comme `8.8.8.8` ou votre box.

**Windows affiche un avertissement au premier lancement (SmartScreen ou antivirus).** C'est fréquent pour un outil interne non signé numériquement. Si vous avez obtenu le fichier par votre équipe, choisissez « Informations complémentaires » puis « Exécuter quand même ». En cas de blocage par l'antivirus, contactez la personne qui vous a fourni l'outil.

**Faut-il être administrateur ? Faut-il installer quelque chose ?** Non. Copiez le fichier où vous voulez et lancez-le. Le premier démarrage peut prendre une ou deux secondes de plus.

**Le voyant est redevenu vert alors que j'ai eu une coupure.** C'est normal : le voyant ne regarde que la dernière minute. La coupure reste visible dans la grille, dans la bande colorée à droite et dans la statistique « Pire série ».

**Combien de temps puis-je laisser tourner un test ?** Aussi longtemps que vous voulez, même 24 heures. Pour un test très long, un intervalle de 500 ou 1000 ms suffit.

**Une ligne indique un changement de carte réseau. Que s'est-il passé ?** Votre poste a changé de chemin pour joindre la destination : VPN activé ou coupé, passage du Wi-Fi au câble, etc. Les informations de connexion en haut de la fenêtre sont mises à jour automatiquement.

**Je ne peux pas changer l'intervalle.** Il n'est modifiable que lorsque le test est arrêté (pas en pause). Arrêtez le test, choisissez l'intervalle, puis redémarrez.

**Mes réponses sont à « < 1 ms ». Est-ce une erreur ?** Non, la destination répond en moins d'une milliseconde. C'est typique d'un appareil très proche, sur le même réseau.

**Que dois-je envoyer au support ?** Laissez le test tourner pendant que le problème se produit, puis cliquez sur **Exporter les données** et joignez le rapport Excel à votre message. Pour un simple texte à coller, exportez en CSV avec le résumé `.txt`. Si on vous demande le journal technique, il se trouve dans le dossier `%TEMP%\PacketWatch` : tapez ce chemin dans la barre d'adresse de l'Explorateur de fichiers.

**Un saut du chemin affiche des pertes, mais pas la destination. Y a-t-il un problème ?** Non. Ce routeur répond moins souvent aux pings qui lui sont adressés, mais il transmet normalement le trafic. Seules comptent les pertes qui continuent jusqu'à la destination. L'encart d'explication le signale.

**Des sauts sont « Muet ». Est-ce grave ?** Non. Beaucoup de routeurs d'opérateurs ne répondent jamais aux pings. Ils sont affichés en `·` gris et jamais comptés comme des pertes.

**Le chemin réseau consomme-t-il de la bande passante ?** Très peu : un petit ping par saut et par seconde. Si vous voulez l'éviter, lancez PacketWatch avec `--no-path`.

**Je ne vois pas les réseaux Wi-Fi alors que je suis en Wi-Fi.** Windows exige l'autorisation de localisation pour lister les réseaux. Cliquez sur le lien du message dans l'onglet Réseaux à proximité, autorisez la localisation pour les applications de bureau, puis cliquez sur Actualiser.

**Puis-je tester un réseau Wi-Fi voisin ?** Pas directement : PacketWatch ne teste que le réseau auquel vous êtes connecté et ne change jamais de réseau. Connectez-vous d'abord à l'autre réseau depuis les paramètres Wi-Fi de Windows.

**Où est passé le bouton Copier les résultats ?** Il est remplacé par Exporter les données. Le même texte existe toujours sous forme de résumé `.txt`, en export CSV.
