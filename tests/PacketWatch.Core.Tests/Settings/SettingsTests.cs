using PacketWatch.App;
using PacketWatch.App.Settings;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Export;
using PacketWatch.Core.Localization;

namespace PacketWatch.Core.Tests.Settings;

/// <summary>Sprint 2 : réglages conservés dans <c>%APPDATA%\PacketWatch\settings.json</c>.</summary>
public sealed class SettingsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "PacketWatch.Tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private SettingsStore StoreWith(string json)
    {
        Directory.CreateDirectory(_folder);
        var store = new SettingsStore(_folder);
        File.WriteAllText(store.FilePath!, json);
        return store;
    }

    [Fact]
    public void Missing_file_gives_the_defaults_and_creates_nothing()
    {
        Assert.Equal(new AppSettings(), new SettingsStore(_folder).Load());
        Assert.False(Directory.Exists(_folder));
    }

    [Theory]
    [InlineData("""{ "intervalMs": 500 }""", UiLanguage.English)]
    [InlineData("""{ "language": "French" }""", UiLanguage.French)]
    [InlineData("""{ "language": "German" }""", UiLanguage.English)]
    public void English_is_the_default_and_the_choice_is_kept(string content, UiLanguage expected) =>
        Assert.Equal(expected, StoreWith(content).Load().Language);

    [Fact]
    public void Saved_settings_are_read_back_and_replaced()
    {
        var store = new SettingsStore(_folder);
        var settings = new AppSettings
        {
            Language = UiLanguage.French, IntervalMs = 500, ExportFormat = ExportFileFormat.Csv, SidePanelWidth = 720,
            WindowWidth = 1000, WindowHeight = 600, WindowMaximized = true,
        };

        Assert.True(store.Save(new AppSettings()));
        Assert.True(store.Save(settings));

        Assert.Equal(settings, store.Load());
        Assert.Equal([store.FilePath!], Directory.GetFiles(_folder));   // aucun fichier temporaire oublié
    }

    [Theory]
    [InlineData("")]
    [InlineData("pas du json")]
    [InlineData("null")]
    [InlineData("""{ "exportFormat": "Papier" }""")]
    public void Unreadable_file_gives_the_defaults(string content) =>
        Assert.Equal(new AppSettings(), StoreWith(content).Load());

    [Fact]
    public void Missing_or_out_of_range_values_keep_their_default()
    {
        var read = StoreWith("""{ "intervalMs": 137, "windowWidth": -5, "windowHeight": 650, "inconnu": 1 }""").Load();

        Assert.Equal(new AppSettings { WindowHeight = 650 }, read);
    }

    /// <summary>L'ancien panneau (chemin réseau, 600 px, masquable) ne doit ni élargir ni cacher le récapitulatif.</summary>
    [Fact]
    public void Panel_settings_of_the_previous_screen_are_ignored()
    {
        var read = StoreWith("""{ "panelWidth": 600, "panelHidden": true, "panelSegment": "Path", "intervalMs": 500 }""").Load();

        Assert.Equal(new AppSettings { IntervalMs = 500 }, read);
    }

    [Fact]
    public void Save_failure_is_reported_without_exception()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_folder)!);
        File.WriteAllText(_folder, "");   // un fichier occupe la place du dossier
        try { Assert.False(new SettingsStore(_folder).Save(new AppSettings())); }
        finally { File.Delete(_folder); }
    }

    [Fact]
    public void Shared_settings_are_restored_and_captured()
    {
        var saved = new AppSettings
        {
            IntervalMs = 1000, ExportFormat = ExportFileFormat.Csv, SidePanelWidth = 720,
            WindowWidth = 1000,
        };
        var shared = new TestTabShared();

        shared.Restore(saved);

        Assert.Equal(1000, shared.IntervalMs);
        Assert.Equal(720, shared.SidePanelWidth);
        Assert.Equal(saved, shared.Snapshot(new AppSettings { WindowWidth = 1000 }));
    }

    [Fact]
    public void Another_interval_becomes_the_next_proposal()
    {
        var shared = new TestTabShared();

        shared.NoteInterval(500);
        Assert.Equal(500, shared.IntervalMs);
        shared.NoteInterval(200);

        Assert.Equal(200, shared.Snapshot(new AppSettings()).IntervalMs);
    }

    [Fact]
    public void Command_line_interval_is_not_saved()
    {
        var shared = new TestTabShared();
        shared.Restore(new AppSettings { IntervalMs = 500 });
        shared.IntervalMs = 100;   // --interval 100

        shared.NoteInterval(100);

        Assert.Equal(500, shared.Snapshot(new AppSettings()).IntervalMs);
    }

    [Fact]
    public void Interval_is_specified_only_when_the_option_is_present()
    {
        Assert.False(CommandLineOptions.Parse(["8.8.8.8"]).IntervalSpecified);
        Assert.True(CommandLineOptions.Parse(["--interval", "200"]).IntervalSpecified);
    }
}
