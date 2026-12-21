using System.Net;

namespace PacketWatch.Core.Probing;

/// <summary>Motif d'échec de résolution, traduit en message par l'UI (dossier §7).</summary>
public enum ResolutionError
{
    None,
    /// <summary>Champ vide.</summary>
    Empty,
    /// <summary>Saisie qui n'est ni une IP ni un nom d'hôte valide.</summary>
    InvalidInput,
    /// <summary>Nom inconnu du DNS (« Impossible de résoudre ce nom »).</summary>
    NotFound,
    /// <summary>Nom résolu, mais aucune adresse dans la famille imposée par -4 / -6.</summary>
    NoAddressForFamily,
    /// <summary>DNS injoignable ou autre échec.</summary>
    Failed,
}

/// <summary>Résultat d'une résolution.</summary>
/// <param name="Address">Adresse retenue ; non nulle si <see cref="Success"/>.</param>
/// <param name="Error">Motif d'échec, <see cref="ResolutionError.None"/> en cas de succès.</param>
public sealed record ResolutionResult(IPAddress? Address, ResolutionError Error)
{
    public bool Success => Error == ResolutionError.None && Address is not null;

    public static ResolutionResult Ok(IPAddress address) => new(address, ResolutionError.None);
    public static ResolutionResult Fail(ResolutionError error) => new(null, error);
}

/// <summary>
/// Transforme la saisie (IPv4, IPv6, nom, FQDN) en une adresse unique, une seule fois
/// au démarrage du test (dossier §5.2). Ne lève jamais d'exception.
/// </summary>
public interface IDestinationResolver
{
    Task<ResolutionResult> ResolveAsync(string input, AddressFamilyPreference family, CancellationToken cancellationToken);
}
