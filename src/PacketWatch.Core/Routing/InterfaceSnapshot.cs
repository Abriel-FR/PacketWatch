using System.Net;
using System.Net.NetworkInformation;

namespace PacketWatch.Core.Routing;

/// <summary>Vue figée d'une interface, découplée de <see cref="NetworkInterface"/> pour les tests.</summary>
/// <param name="Name">Nom système (« Ethernet », « Wi-Fi », « eth0 »…).</param>
/// <param name="Description">Description matérielle / pilote.</param>
/// <param name="Type">Type déclaré par le système.</param>
/// <param name="Status">État opérationnel.</param>
/// <param name="IPv6Index">Index IPv6 de l'interface (= ScopeId des adresses lien-local), <c>null</c> si indisponible.</param>
/// <param name="Addresses">Adresses unicast portées par l'interface.</param>
internal sealed record InterfaceSnapshot(
    string Name,
    string Description,
    NetworkInterfaceType Type,
    OperationalStatus Status,
    int? IPv6Index,
    IReadOnlyList<IPAddress> Addresses)
{
    /// <summary>Instantané des interfaces de la machine. Une interface illisible est ignorée, jamais d'exception.</summary>
    public static IReadOnlyList<InterfaceSnapshot> Capture()
    {
        NetworkInterface[] all;
        try
        {
            all = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch (NetworkInformationException)
        {
            return [];
        }

        var result = new List<InterfaceSnapshot>(all.Length);
        foreach (var nic in all)
        {
            try
            {
                var props = nic.GetIPProperties();
                var addresses = props.UnicastAddresses.Select(u => u.Address).ToArray();

                int? v6Index = null;
                if (nic.Supports(NetworkInterfaceComponent.IPv6))
                {
                    try
                    {
                        v6Index = props.GetIPv6Properties().Index;
                    }
                    catch (NetworkInformationException)
                    {
                    }
                }

                result.Add(new InterfaceSnapshot(nic.Name, nic.Description, nic.NetworkInterfaceType, nic.OperationalStatus, v6Index, addresses));
            }
            catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException or InvalidOperationException)
            {
                // Interface disparue pendant l'énumération ou propriété non supportée : on l'ignore.
            }
        }

        return result;
    }
}
