using System.Globalization;

namespace PacketWatch.Core.Localization;

/// <summary>Langue de l'interface et des exports.</summary>
public enum UiLanguage
{
    French,
    English,
}

/// <summary>
/// Langue courante et choix des textes. Les deux versions d'un texte sont écrites côte à côte dans le code
/// (<c>Lang.T("Démarrer", "Start")</c>) : l'une ne peut pas être modifiée en oubliant l'autre.
/// </summary>
/// <remarks>
/// Un texte traduit se lit au moment de l'affichage : jamais dans une constante ni dans un champ statique, qui
/// garderaient la langue du premier accès.
/// </remarks>
public static class Lang
{
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private static readonly AsyncLocal<UiLanguage?> Scoped = new();
    private static volatile UiLanguage _current = UiLanguage.English;

    /// <summary>Langue affichée.</summary>
    public static UiLanguage Current => Scoped.Value ?? _current;

    public static bool IsEnglish => Current == UiLanguage.English;

    /// <summary>Culture des nombres affichés : virgule ou point décimal.</summary>
    public static CultureInfo Culture => IsEnglish ? English : French;

    /// <summary>Texte dans la langue courante.</summary>
    public static string T(string french, string english) => IsEnglish ? english : french;

    /// <summary>Change la langue de toute l'application.</summary>
    public static void Use(UiLanguage language) => _current = language;

    /// <summary>Langue limitée au test en cours (les tests s'exécutent en parallèle) ; annulée par <c>Dispose</c>.</summary>
    internal static IDisposable Scope(UiLanguage language)
    {
        var previous = Scoped.Value;
        Scoped.Value = language;
        return new Restore(previous);
    }

    private sealed class Restore(UiLanguage? previous) : IDisposable
    {
        public void Dispose() => Scoped.Value = previous;
    }
}
