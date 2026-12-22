using PacketWatch.App;

namespace PacketWatch.Core.Tests.AppViewModels;

/// <summary>Sprint 2 : guide utilisateur inclus dans l'application (bouton « ? »).</summary>
public sealed class UserGuideTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "PacketWatch.Tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void Guide_is_written_complete_and_without_online_resource()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, UserGuide.FileName), "ancienne version");

        var path = UserGuide.Write(_folder);

        Assert.Equal(Path.Combine(_folder, UserGuide.FileName), path);
        var html = File.ReadAllText(path!);
        Assert.StartsWith("<!DOCTYPE html>", html, StringComparison.Ordinal);
        Assert.Contains("charset=\"utf-8\"", html, StringComparison.Ordinal);
        Assert.Contains("Réseaux à proximité", html, StringComparison.Ordinal);
        Assert.DoesNotContain("fonts.googleapis.com", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<link", html, StringComparison.Ordinal);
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
