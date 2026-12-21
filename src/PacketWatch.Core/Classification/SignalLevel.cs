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

/// <summary>
/// Correspondance catégorie → symbole. Avec couleur (grilles, Excel) : « | » partout, la couleur porte la catégorie.
/// Sans couleur (résumé .txt, console sans ANSI) : <see cref="SignalSymbols.ToTextChar"/> garde un symbole par catégorie.
/// </summary>
public static class SignalSymbols
{
    /// <summary>Tout ping terminé : bon, moyen, mauvais ou perdu.</summary>
    public const char Bar = '|';
    public const char Pending = ' ';
    public const char Silent = '·';

    /// <summary>Symbole d'un affichage en couleurs.</summary>
    public static char ToChar(SignalLevel level) => level switch
    {
        SignalLevel.Good or SignalLevel.Medium or SignalLevel.Bad or SignalLevel.Lost => Bar,
        SignalLevel.Silent => Silent,
        _ => Pending,
    };

    /// <summary>Symbole d'un texte sans couleur : distinct pour chaque catégorie.</summary>
    public static char ToTextChar(SignalLevel level) => level switch
    {
        SignalLevel.Medium => ':',
        SignalLevel.Bad => '-',
        SignalLevel.Lost => 'X',
        _ => ToChar(level),
    };
}
