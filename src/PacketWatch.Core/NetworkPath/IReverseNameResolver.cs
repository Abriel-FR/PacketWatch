using System.Net;

namespace PacketWatch.Core.NetworkPath;

/// <summary>
/// DNS inverse (PTR) avec cache : une seule requête par adresse, délai borné (§V2.2.1, §V2.4.1).
/// Partagé par le chemin et les cibles. Thread-safe, ne lève jamais d'exception.
/// </summary>
public interface IReverseNameResolver
{
    /// <summary>Nom, ou <c>null</c> (pas d'enregistrement, délai dépassé, erreur). Les échecs sont aussi mis en cache.</summary>
    ValueTask<string?> ResolveAsync(IPAddress address, CancellationToken cancellationToken);

    /// <summary>Valeur en cache sans requête : <c>true</c> si déjà résolu (même en échec).</summary>
    bool TryGetCached(IPAddress address, out string? name);
}
