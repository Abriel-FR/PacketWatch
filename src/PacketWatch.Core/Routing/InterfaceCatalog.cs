using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;

namespace PacketWatch.Core.Routing;

/// <summary>
/// Cartes imposables (plan V3 §A1, lot 25) : liste « Interface » de la barre du test (lot 26) et option <c>--interface</c>.
/// </summary>
/// <remarks>
/// Règles d'exclusion relevées au lot 24 (ETAT-V3, « Mesures du poste ») : seules les cartes Up, hors boucle locale, avec au moins
/// une adresse IPv4 ou IPv6 hors lien local sont proposées ; les filtres NDIS (« -WFP … », « -QoS Packet Scheduler-0000 »,
/// « … LightWeight Filter-0000 »…) et les tunnels de transition IPv6 (Teredo, ISATAP, 6to4) sont écartés. Les
/// « Connexion au réseau local* n », sans adresse, tombent sous la règle d'adresse. Tri : Ethernet, Wi-Fi, VPN, autres,
/// cartes virtuelles, puis par nom. Linux : liste vide, <see cref="SupportsSelection"/> faux. Jamais d'exception.
/// </remarks>
public sealed class InterfaceCatalog : IInterfaceCatalog
{
    private static readonly string[] FilterMarkers =
        ["-WFP ", "-QoS Packet Scheduler-", "LightWeight Filter", "Light-Weight Filter"];

    private static readonly string[] TransitionMarkers = ["teredo", "isatap", "6to4"];

    private readonly Func<IReadOnlyList<CardSnapshot>> _capture;

    public InterfaceCatalog()
        : this(CardSnapshot.Capture, OperatingSystem.IsWindows())
    {
    }

    /// <summary>Constructeur de test : relevé substitué, plateforme imposée.</summary>
    internal InterfaceCatalog(Func<IReadOnlyList<CardSnapshot>> capture, bool supportsSelection)
    {
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
        SupportsSelection = supportsSelection;
    }

    public bool SupportsSelection { get; }

    public IReadOnlyList<SourceInterface> GetActive()
    {
        if (!SupportsSelection)
        {
            return [];
        }

        try
        {
            return Select(_capture()).Select(c => c.ToSourceInterface()).ToArray();
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>
    /// Carte désignée par <c>--interface</c> : nom exact (sans casse), puis index, puis identifiant, puis description exacte ;
    /// <c>null</c> si inconnue ou ambiguë (deux cartes du même nom).
    /// </summary>
    public static SourceInterface? Find(IReadOnlyList<SourceInterface> cards, string? nameOrIndex)
    {
        ArgumentNullException.ThrowIfNull(cards);
        var key = nameOrIndex?.Trim();
        if (string.IsNullOrEmpty(key))
        {
            return null;
        }

        var byName = cards.Where(c => string.Equals(c.Name, key, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (byName.Length > 0)
        {
            return byName.Length == 1 ? byName[0] : null;
        }

        if (int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
        {
            var byIndex = cards.Where(c => c.Index == index).ToArray();
            return byIndex.Length == 1 ? byIndex[0] : null;
        }

        var byId = cards.FirstOrDefault(c => string.Equals(c.Id, key, StringComparison.OrdinalIgnoreCase)
                                             || string.Equals(c.Id.Trim('{', '}'), key.Trim('{', '}'), StringComparison.OrdinalIgnoreCase));
        if (byId is not null)
        {
            return byId;
        }

        var byDescription = cards.Where(c => string.Equals(c.Description, key, StringComparison.OrdinalIgnoreCase)).ToArray();
        return byDescription.Length == 1 ? byDescription[0] : null;
    }

    /// <summary>Libellé de liste : « Ethernet (index 13, 192.168.1.50) ».</summary>
    public static string Describe(SourceInterface card)
    {
        ArgumentNullException.ThrowIfNull(card);
        var address = card.AddressFor(System.Net.Sockets.AddressFamily.InterNetwork)
                      ?? card.AddressFor(System.Net.Sockets.AddressFamily.InterNetworkV6);
        return address is null
            ? $"{card.Name} (index {card.Index})"
            : $"{card.Name} (index {card.Index}, {address})";
    }

    /// <summary>Applique les règles d'exclusion et le tri.</summary>
    internal static IEnumerable<CardSnapshot> Select(IEnumerable<CardSnapshot> cards) =>
        cards.Where(IsSelectable)
            .OrderBy(c => SortRank(c.Kind))
            .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase);

    internal static bool IsSelectable(CardSnapshot card) =>
        card.Status == OperationalStatus.Up
        && card.Type != NetworkInterfaceType.Loopback
        && !IsNdisFilter(card.Name) && !IsNdisFilter(card.Description)
        && !IsTransitionTunnel(card)
        && card.Addresses.Any(a => IsUsable(a.Address));

    /// <summary>Nom de filtre NDIS (lot 24) : marqueurs connus ou suffixe « -0000 ».</summary>
    internal static bool IsNdisFilter(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        foreach (var marker in FilterMarkers)
        {
            if (name.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return name.EndsWith("-0000", StringComparison.Ordinal);
    }

    private static bool IsTransitionTunnel(CardSnapshot card) =>
        TransitionMarkers.Any(m => card.Name.Contains(m, StringComparison.OrdinalIgnoreCase)
                                   || card.Description.Contains(m, StringComparison.OrdinalIgnoreCase));

    /// <summary>Adresse utilisable comme source : ni boucle locale, ni lien local, ni nulle.</summary>
    internal static bool IsUsable(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
        {
            return false;
        }

        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
        {
            return !address.IsIPv6LinkLocal;
        }

        var b = address.GetAddressBytes();
        return !(b[0] == 169 && b[1] == 254);
    }

    private static int SortRank(InterfaceKind kind) => kind switch
    {
        InterfaceKind.Ethernet => 0,
        InterfaceKind.WiFi => 1,
        InterfaceKind.Vpn => 2,
        InterfaceKind.Other => 3,
        InterfaceKind.Unknown => 4,
        InterfaceKind.Virtual => 5,
        _ => 6,
    };
}
