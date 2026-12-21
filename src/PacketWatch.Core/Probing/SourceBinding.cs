using System.Net;

namespace PacketWatch.Core.Probing;

/// <summary>
/// Adresse source partagée par les envois d'une session liée à une carte (ping du test et ping à TTL du chemin).
/// Ajouté au lot 25.
/// </summary>
/// <remarks>
/// La source est fixée à la construction de l'envoi (contrat du lot 24) sous la forme de cette liaison : la session la renseigne
/// après la résolution de la cible (adresse de la carte dans la famille de la cible), puis la met à jour si l'adresse
/// de la carte change en cours de test (nouveau bail DHCP). Lecture et écriture sans verrou (référence volatile).
/// </remarks>
public sealed class SourceBinding
{
    private volatile IPAddress? _address;

    /// <param name="address">Adresse initiale ; <c>null</c> = pas encore connue (l'envoi laisse alors le système choisir).</param>
    public SourceBinding(IPAddress? address = null) => _address = address;

    /// <summary>Adresse source imposée ; <c>null</c> = automatique.</summary>
    public IPAddress? Address => _address;

    /// <summary>Remplace l'adresse source ; rend vrai si elle a changé.</summary>
    public bool Update(IPAddress? address)
    {
        var previous = _address;
        _address = address;
        return !Equals(previous, address);
    }
}
