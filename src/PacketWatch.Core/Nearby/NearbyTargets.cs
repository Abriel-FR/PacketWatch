using System.Net;
using System.Net.NetworkInformation;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Discovery;
using PacketWatch.Core.Routing;

namespace PacketWatch.Core.Nearby;

/// <summary>Rôles d'une cible ; fusionnés si plusieurs sources donnent la même IP (§V2.4.1).</summary>
[Flags]
public enum TargetRoles
{
    None = 0,
    Gateway = 1,
    Dns = 2,
    Dhcp = 4,
    /// <summary>Équipement de la table des voisins.</summary>
    Neighbor = 8,
    /// <summary>Repère Internet fixe (<see cref="NearbyTargetDefaults.InternetLandmarks"/>).</summary>
    InternetLandmark = 16,
}

/// <summary>Une cible proposée dans « Réseaux à proximité ». Immuable.</summary>
/// <param name="Address">Adresse à tester.</param>
/// <param name="Roles">Rôles fusionnés.</param>
/// <param name="HostName">DNS inverse ; <c>null</c> si inconnu.</param>
/// <param name="Mac">Adresse MAC si présente dans la table des voisins.</param>
/// <param name="Vendor">Fabricant (préfixe MAC) ; voir <see cref="MacVendor.IsLocallyAdministered"/>.</param>
/// <param name="LastSeenAgo">« vu il y a … » ; <c>null</c> si inconnu ou sans objet.</param>
/// <param name="Profile">Profil de seuils qui sera appliqué au test.</param>
public sealed record NearbyTarget(
    IPAddress Address,
    TargetRoles Roles,
    string? HostName,
    PhysicalAddress? Mac,
    MacVendor Vendor,
    TimeSpan? LastSeenAgo,
    ThresholdProfile Profile)
{
    /// <summary>Ce que l'appareil dit de lui-même (mDNS, UPnP) ; <c>null</c> s'il ne s'est pas présenté.</summary>
    public DeviceIdentity? Device { get; init; }

    /// <summary>
    /// Ce que l'appareil dit de lui-même, complété par ce que laissent voir ses noms (<see cref="DeviceNameClues"/>), puis le
    /// fabricant de sa carte (<see cref="MacVendorClues"/>) ; <c>null</c> si rien n'est connu. La box et les serveurs gardent
    /// leur rôle : seul un voisin est deviné.
    /// </summary>
    public DeviceIdentity? Identity
    {
        get
        {
            if (Roles != TargetRoles.Neighbor) return Device;
            var guess = DeviceNameClues.Identify(Device?.Model) ?? DeviceNameClues.Identify(Device?.Name)
                        ?? DeviceNameClues.Identify(HostName) ?? MacVendorClues.Identify(Vendor.Vendor);
            if (guess is null || Device is null) return guess ?? Device;
            // L'appareil s'annonce autrement que ses indices : ils ne sont pas fiables, leur modèle non plus.
            if (Device.Kind != DeviceKind.Unknown && Device.Kind != guess.Kind) return Device;
            return Device with { Kind = guess.Kind, Model = Device.Model ?? guess.Model };
        }
    }

    /// <summary>Le type est déduit d'un nom ou du fabricant, l'appareil ne l'a pas annoncé.</summary>
    public bool IsKindGuessed => (Device?.Kind ?? DeviceKind.Unknown) == DeviceKind.Unknown && (Identity?.Kind ?? DeviceKind.Unknown) != DeviceKind.Unknown;
}

/// <summary>Résultat d'un relevé des cibles.</summary>
/// <param name="CapturedAt">Instant du relevé (heure locale).</param>
/// <param name="Route">Interface routée utilisée ; <c>null</c> si aucune route (liste réduite aux repères).</param>
/// <param name="Targets">Passerelles, DNS, DHCP, voisins puis repères, sans doublon d'adresse.</param>
public sealed record NearbyTargetsSnapshot(
    DateTimeOffset CapturedAt,
    RouteInfo? Route,
    IReadOnlyList<NearbyTarget> Targets);

public static class NearbyTargetDefaults
{
    /// <summary>Repères Internet fixes (§V2.4.1).</summary>
    public static IReadOnlyList<IPAddress> InternetLandmarks { get; } =
        [IPAddress.Parse("8.8.8.8"), IPAddress.Parse("1.1.1.1"), IPAddress.Parse("9.9.9.9")];
}

/// <summary>
/// Relevé des cibles à tester : <c>GetIPProperties()</c> de l'interface routée, table des voisins, repères (§V2.4.1).
/// Ne lève jamais d'exception.
/// </summary>
public interface INearbyTargetsProvider
{
    /// <param name="reference">Adresse dont la route désigne l'interface à examiner ; <c>null</c> → premier repère Internet.</param>
    /// <param name="cancellationToken">Annulation (fermeture de l'onglet ou de la fenêtre).</param>
    /// <remarks>Les noms (DNS inverse) sont attendus au plus <see cref="NetworkPath.PathOptions.ReverseDnsTimeoutMs"/> ; au-delà, <c>null</c>.</remarks>
    Task<NearbyTargetsSnapshot> GetTargetsAsync(IPAddress? reference, CancellationToken cancellationToken);
}
