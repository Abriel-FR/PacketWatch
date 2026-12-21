namespace PacketWatch.Core.Classification;

public enum ThresholdProfileKind
{
    Lan,
    Internet,
}

/// <summary>
/// Seuils de latence d'un profil (dossier §5.4). Bon : &lt; <see cref="MediumFromMs"/> ;
/// moyen : de <see cref="MediumFromMs"/> à <see cref="BadFromMs"/> exclu ; mauvais : ≥ <see cref="BadFromMs"/>.
/// </summary>
public sealed record ThresholdProfile(ThresholdProfileKind Kind, string DisplayName, int MediumFromMs, int BadFromMs)
{
    public static ThresholdProfile Lan { get; } = new(ThresholdProfileKind.Lan, "LAN", 10, 50);
    public static ThresholdProfile Internet { get; } = new(ThresholdProfileKind.Internet, "Internet", 50, 150);
}
