using PacketWatch.Core.Routing;

namespace PacketWatch.Core.Probing;

/// <summary>Envoi retenu pour une session (plan V3 §A1, lot 25).</summary>
public enum PingSenderChoice
{
    /// <summary><c>System.Net.NetworkInformation.Ping</c> : source choisie par la table de routage.</summary>
    DotNet,
    /// <summary><see cref="NativeIcmpSender"/> lié à l'adresse de la carte imposée (Windows).</summary>
    Native,
    /// <summary>Carte imposée sur une plateforme sans envoi lié (Linux) → <c>StartError.InterfaceSelectionUnsupported</c>.</summary>
    Unsupported,
}

/// <summary>
/// Choix de l'implémentation d'envoi (lot 25) : automatique → .NET (inchangé, V1/V2) ; carte imposée → natif sous Windows,
/// refus sous Linux ; option cachée <c>--ping-dotnet</c> → .NET même avec une carte imposée (acceptée seulement si la route
/// automatique sort déjà par cette carte, garde-fou du plan V3 « Risques »).
/// </summary>
/// <param name="ForceDotNet">Option cachée <c>--ping-dotnet</c>.</param>
public sealed record PingSenderPolicy(bool ForceDotNet = false)
{
    public static PingSenderPolicy Default { get; } = new();

    /// <summary>Envoi natif disponible (Windows) ; substituable en test.</summary>
    public bool NativeSupported { get; init; } = NativeIcmpSender.IsSupported;

    /// <summary>Envoi à utiliser pour une session ; <paramref name="card"/> à <c>null</c> = automatique.</summary>
    public PingSenderChoice Choose(SourceInterface? card) =>
        card is null ? PingSenderChoice.DotNet
        : !NativeSupported ? PingSenderChoice.Unsupported
        : ForceDotNet ? PingSenderChoice.DotNet
        : PingSenderChoice.Native;
}
