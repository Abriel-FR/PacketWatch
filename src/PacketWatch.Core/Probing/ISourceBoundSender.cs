using System.Net;

namespace PacketWatch.Core.Probing;

/// <summary>Implémentation d'envoi ICMP (plan V3 §A1). Ajouté au lot 24.</summary>
public enum PingImplementation
{
    /// <summary><c>System.Net.NetworkInformation.Ping</c> : source choisie par la table de routage (V1/V2, Linux, « Automatique »).</summary>
    DotNet,
    /// <summary>Windows : <c>IcmpSendEcho2Ex</c> (IPv4) / <c>Icmp6SendEcho2</c> (IPv6), adresse source imposée, sans admin (lot 25).</summary>
    Native,
}

/// <summary>
/// Facette commune aux envois <see cref="IPingSender"/> et <c>ITtlPingSender</c> liés à une carte : l'adresse source
/// imposée et l'implémentation retenue (affichage, journal, tests du choix d'implémentation). Ajouté au lot 24.
/// </summary>
/// <remarks>
/// Les interfaces <see cref="IPingSender"/> et <c>ITtlPingSender</c> sont inchangées : la source est fixée à la construction
/// (une instance par carte), jamais par envoi. Option cachée <c>--ping-dotnet</c> : force <see cref="PingImplementation.DotNet"/>.
/// </remarks>
public interface ISourceBoundSender
{
    /// <summary>Adresse source imposée ; <c>null</c> = automatique.</summary>
    IPAddress? SourceAddress { get; }

    PingImplementation Implementation { get; }
}
