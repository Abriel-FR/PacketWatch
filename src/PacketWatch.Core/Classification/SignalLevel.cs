namespace PacketWatch.Core.Classification;

/// <summary>Catégorie affichée pour un ping.</summary>
public enum SignalLevel : byte
{
    /// <summary>Ping en vol : rien d'affiché.</summary>
    Pending = 0,
    Good,
    Medium,
    Bad,
    Lost,
    /// <summary>Saut muet du chemin réseau (§V2.2.1) : aucune réponse, jamais compté comme perte. Ajouté au lot 12.</summary>
    Silent,
}

/// <summary>Correspondance catégorie → symbole de la grille (dossier §2).</summary>
public static class SignalSymbols
{
    public const char Good = '|';
    public const char Medium = ':';
    public const char Bad = '-';
    public const char Lost = 'X';
    public const char Pending = ' ';
    public const char Silent = '·';

    public static char ToChar(SignalLevel level) => level switch
    {
        SignalLevel.Good => Good,
        SignalLevel.Medium => Medium,
        SignalLevel.Bad => Bad,
        SignalLevel.Lost => Lost,
        SignalLevel.Silent => Silent,
        _ => Pending,
    };
}
