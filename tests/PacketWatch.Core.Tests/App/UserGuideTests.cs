using System.Text.RegularExpressions;
using PacketWatch.App;
using PacketWatch.Core.Localization;

namespace PacketWatch.Core.Tests.AppViewModels;

/// <summary>Sprint 2 : guide utilisateur inclus dans l'application (bouton « ? »).</summary>
public sealed class UserGuideTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "PacketWatch.Tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [Theory]
    [InlineData(UiLanguage.French, "guide-utilisateur.html", "lang=\"fr\"", "Accueil et onglet Wi-Fi")]
    [InlineData(UiLanguage.English, "user-guide.html", "lang=\"en\"", "Home page and Wi-Fi tab")]
    public void Guide_follows_the_language_and_uses_no_online_resource(UiLanguage language, string file, string tag, string text)
    {
        using var _ = Lang.Scope(language);
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, file), "ancienne version");

        var path = UserGuide.Write(_folder);

        Assert.Equal(Path.Combine(_folder, file), path);
        var html = File.ReadAllText(path!);
        Assert.StartsWith("<!DOCTYPE html>", html, StringComparison.Ordinal);
        Assert.Contains("charset=\"utf-8\"", html, StringComparison.Ordinal);
        Assert.Contains(tag, html, StringComparison.Ordinal);
        Assert.Contains(text, html, StringComparison.Ordinal);
        Assert.DoesNotContain("fonts.googleapis.com", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<link", html, StringComparison.Ordinal);
    }

    /// <summary>Une partie ajoutée dans un seul des deux guides fait échouer ce test.</summary>
    [Fact]
    public void Both_guides_have_the_same_sections()
    {
        Assert.Equal(Ids(UiLanguage.French), Ids(UiLanguage.English));

        List<string> Ids(UiLanguage language)
        {
            using var _ = Lang.Scope(language);
            return [.. Regex.Matches(File.ReadAllText(UserGuide.Write(_folder)!), "\\bid=\"([^\"]+)\"").Select(m => m.Groups[1].Value)];
        }
    }

    [Fact]
    public void Write_failure_gives_no_path()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_folder)!);
        File.WriteAllText(_folder, "");   // un fichier occupe la place du dossier
        try { Assert.Null(UserGuide.Write(_folder)); }
        finally { File.Delete(_folder); }
        Assert.Null(UserGuide.Write(null));
    }
}
