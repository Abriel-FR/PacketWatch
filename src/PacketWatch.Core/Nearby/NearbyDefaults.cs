using PacketWatch.Core.Classification;
using PacketWatch.Core.Discovery;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Wifi;

namespace PacketWatch.Core.Nearby;

/// <summary>Câblage par défaut de l'environnement (lots 16a et 16b) : instances partagées par le chemin et l'onglet « Réseaux à proximité ».</summary>
public static class NearbyDefaults
{
    /// <summary>Base des fabricants embarquée (chargée à la première recherche).</summary>
    public static IMacVendorLookup MacVendors { get; } = new MacVendorLookup();

    /// <summary>Table des voisins du système.</summary>
    public static INeighborTable Neighbors { get; } = new NeighborTable();

    /// <summary>Fabricant du saut 1 du chemin (cache partagé entre sessions).</summary>
    public static IHopVendorResolver HopVendors { get; } = new NeighborVendorResolver(Neighbors, MacVendors);

    /// <summary>Relevé des cibles câblé sur les implémentations réelles (DNS inverse partagé avec le chemin).</summary>
    public static INearbyTargetsProvider CreateTargetsProvider() => new NearbyTargetsProvider(
        new RouteResolver(),
        Neighbors,
        MacVendors,
        MonitoringSessionFactoryDefaults.ReverseNames,
        SignalClassifier.Instance);

    /// <summary>Recherche discrète des appareils (mDNS, UPnP).</summary>
    public static IDeviceDiscovery CreateDeviceDiscovery() => new DeviceDiscovery();

    /// <summary>Contrôle de la connexion affiché à l'accueil.</summary>
    public static IConnectionChecker CreateConnectionChecker() => new ConnectionChecker();

    /// <summary>Lot 16b : analyse Wi-Fi câblée sur <c>wlanapi.dll</c> et la base des fabricants partagée.</summary>
    public static IWifiScanner CreateWifiScanner() => new WifiScanner(MacVendors);
}
