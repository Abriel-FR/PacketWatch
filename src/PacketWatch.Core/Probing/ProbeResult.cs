namespace PacketWatch.Core.Probing;

/// <summary>Issue d'un ping. Stocké sur un octet (dossier §5.5).</summary>
public enum ProbeStatus : byte
{
    /// <summary>Envoyé, réponse pas encore reçue (emplacement réservé dans la grille).</summary>
    Pending = 0,
    /// <summary>Réponse reçue ; <see cref="ProbeResult.RttMs"/> est valide.</summary>
    Success,
    /// <summary>Aucune réponse dans le délai.</summary>
    Timeout,
    /// <summary>Hôte, réseau ou port injoignable (réponse ICMP d'erreur).</summary>
    Unreachable,
    /// <summary>Aucune interface / pas de route : réseau local indisponible.</summary>
    NetworkUnavailable,
    /// <summary>Échec inattendu de l'envoi (détail dans le journal local).</summary>
    Error,
}

/// <summary>
/// Résultat compact d'un ping (12 octets). Valeur immuable rangée par numéro de séquence.
/// </summary>
/// <param name="Sequence">Numéro de séquence, à partir de 0, dans l'ordre d'envoi.</param>
/// <param name="OffsetMs">Instant d'envoi en ms depuis le démarrage du test (horloge monotone).</param>
/// <param name="RttMs">Latence en ms ; significative uniquement si <see cref="Status"/> vaut <see cref="ProbeStatus.Success"/>.</param>
/// <param name="Status">Issue du ping.</param>
public readonly record struct ProbeResult(int Sequence, int OffsetMs, ushort RttMs, ProbeStatus Status)
{
    /// <summary>Vrai si une réponse a été reçue.</summary>
    public bool IsSuccess => Status == ProbeStatus.Success;

    /// <summary>Vrai si le ping est terminé en échec (tout ce qui s'affiche <c>X</c>).</summary>
    public bool IsFailure => Status is not (ProbeStatus.Pending or ProbeStatus.Success);
}
