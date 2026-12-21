using System.Net.NetworkInformation;

namespace PacketWatch.Core.Nearby;

/// <summary>Résultat d'une recherche de fabricant par préfixe MAC (§V2.4.1).</summary>
/// <param name="Vendor">Nom du fabricant (registre IEEE MA-L) ; <c>null</c> si inconnu ou adresse aléatoire.</param>
/// <param name="IsLocallyAdministered">Bit 0x02 du premier octet : « adresse aléatoire possible », pas de fabricant.</param>
public readonly record struct MacVendor(string? Vendor, bool IsLocallyAdministered)
{
    public static MacVendor Unknown { get; } = new(null, false);
}

/// <summary>
/// Base des fabricants embarquée (ressource compressée générée par script, chargée à la première utilisation).
/// Thread-safe, ne lève jamais d'exception.
/// </summary>
public interface IMacVendorLookup
{
    MacVendor Lookup(PhysicalAddress mac);
}
