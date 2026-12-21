using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PacketWatch.Core.Routing;

/// <summary>Adresse unicast d'une carte avec sa longueur de préfixe (réseau local commun). Ajouté au lot 25.</summary>
/// <param name="Address">Adresse (avec zone pour un lien local IPv6).</param>
/// <param name="PrefixLength">Longueur de préfixe ; 0 si inconnue.</param>
/// <param name="IsTemporary">IPv6 temporaire (<c>SuffixOrigin.Random</c>) : tourne seule, jamais préférée comme source.</param>
internal sealed record CardAddress(IPAddress Address, int PrefixLength, bool IsTemporary = false);

/// <summary>
/// Vue figée d'une carte pour le choix de la carte et la résolution par carte (lot 25), découplée de <see cref="NetworkInterface"/>.
/// </summary>
/// <param name="Id"><see cref="NetworkInterface.Id"/> (GUID sous Windows, nom sous Linux).</param>
/// <param name="Name">Nom système.</param>
/// <param name="Description">Description matérielle / pilote.</param>
/// <param name="Type">Type déclaré.</param>
/// <param name="Status">État opérationnel.</param>
/// <param name="IPv4Index">Index IPv4 ; <c>null</c> si indisponible.</param>
/// <param name="IPv6Index">Index IPv6 (= zone des adresses de lien local) ; <c>null</c> si indisponible.</param>
/// <param name="Addresses">Adresses unicast.</param>
/// <param name="Gateways">Passerelles (IPv4 et IPv6).</param>
internal sealed record CardSnapshot(
    string Id,
    string Name,
    string Description,
    NetworkInterfaceType Type,
    OperationalStatus Status,
    int? IPv4Index,
    int? IPv6Index,
    IReadOnlyList<CardAddress> Addresses,
    IReadOnlyList<IPAddress> Gateways)
{
    /// <summary>Index affiché et accepté par <c>--interface</c> : IPv4 si disponible, sinon IPv6, sinon 0.</summary>
    public int Index => IPv4Index ?? IPv6Index ?? 0;

    /// <summary>Catégorie affichée.</summary>
    public InterfaceKind Kind => InterfaceClassifier.Classify(Type, Name, Description);

    /// <summary>Passerelle de la famille demandée (passerelle nulle ignorée) ; <c>null</c> si aucune.</summary>
    public IPAddress? GatewayFor(AddressFamily family) =>
        Gateways.FirstOrDefault(g => g.AddressFamily == family && !g.Equals(IPAddress.Any) && !g.Equals(IPAddress.IPv6Any));

    /// <summary>Carte imposable correspondante : adresses non temporaires d'abord (source stable).</summary>
    public SourceInterface ToSourceInterface() => new(
        Id,
        Index,
        Name,
        Description,
        Kind,
        Addresses.OrderBy(a => a.IsTemporary).Select(a => a.Address).ToArray());

    /// <summary>Instantané des cartes du poste. Une carte illisible est ignorée ; jamais d'exception.</summary>
    public static IReadOnlyList<CardSnapshot> Capture()
    {
        NetworkInterface[] all;
        try
        {
            all = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException)
        {
            return [];
        }

        var result = new List<CardSnapshot>(all.Length);
        foreach (var nic in all)
        {
            try
            {
                var props = nic.GetIPProperties();
                var addresses = new List<CardAddress>();
                foreach (var u in props.UnicastAddresses)
                {
                    var prefix = 0;
                    var temporary = false;
                    try
                    {
                        prefix = u.PrefixLength;
                        temporary = OperatingSystem.IsWindows() && u.SuffixOrigin == SuffixOrigin.Random;
                    }
                    catch (Exception ex) when (ex is PlatformNotSupportedException or NotImplementedException)
                    {
                    }

                    addresses.Add(new CardAddress(u.Address, prefix, temporary));
                }

                IReadOnlyList<IPAddress> gateways = [];
                try
                {
                    gateways = props.GatewayAddresses.Select(g => g.Address).ToArray();
                }
                catch (Exception ex) when (ex is PlatformNotSupportedException or NetworkInformationException)
                {
                }

                result.Add(new CardSnapshot(nic.Id, nic.Name, nic.Description, nic.NetworkInterfaceType, nic.OperationalStatus,
                    ReadIndex(() => props.GetIPv4Properties().Index, nic, NetworkInterfaceComponent.IPv4),
                    ReadIndex(() => props.GetIPv6Properties().Index, nic, NetworkInterfaceComponent.IPv6),
                    addresses, gateways));
            }
            catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException or InvalidOperationException)
            {
                // Carte disparue pendant l'énumération ou propriété non supportée : ignorée.
            }
        }

        return result;
    }

    private static int? ReadIndex(Func<int> read, NetworkInterface nic, NetworkInterfaceComponent component)
    {
        try
        {
            return nic.Supports(component) ? read() : null;
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }
}
