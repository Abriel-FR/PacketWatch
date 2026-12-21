# Fixtures Wi-Fi (lot 16b)

Format identique aux captures de `tools/PacketWatch.V2Check` (`wifi`) : un dossier `ifN/` par carte, avec
`index.json` (champs de chaque entrée BSS) et un fichier `NN_<BSSID>_<SSID>.bin` par point d'accès
(éléments d'information bruts).

- `synthetic/if1/` : 9 points d'accès construits d'après la norme 802.11 (aucun poste Wi-Fi disponible) :
  WPA2 + WPS (5 GHz, VHT 80), WPA2/WPA3 + WPS fragmenté (2,4 GHz, HT 40), SSID masqué WPA3 (6 GHz, HE 160),
  ouvert (HT 20), Entreprise (HE 80, 4 flux), WPA (802.11g), WEP (802.11b), OWE (VHT 80), éléments tronqués.
  Valeurs attendues : `WifiFixtureTests.Expected`.
- Capture réelle : copier un dossier `out/wifi_…/ifN/` de V2Check sous `Wifi/Fixtures/<nom>/` ; il est relu
  automatiquement par `Every_capture_parses_without_exception` (aucune exception, largeur valide).
