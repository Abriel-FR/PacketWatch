using System.Reflection;
using PacketWatch.App.Localization;
using PacketWatch.App.Settings;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Export;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Session;
using PacketWatch.Core.Wifi;
using static PacketWatch.Core.Tests.Lot26.TestTabsTests;

namespace PacketWatch.Core.Tests.Localization;

/// <summary>Sprint 2 : langue de l'interface, bouton « ENG / FR ».</summary>
public class LanguageTests
{
    private sealed class NoTargets : INearbyTargetsProvider
    {
        public Task<NearbyTargetsSnapshot> GetTargetsAsync(System.Net.IPAddress? reference, CancellationToken cancellationToken) =>
            new TaskCompletionSource<NearbyTargetsSnapshot>().Task.WaitAsync(cancellationToken);
    }

    private sealed class NoWifi : IWifiScanner
    {
        public Task<WifiScanResult> ScanAsync(bool refresh, CancellationToken cancellationToken) =>
            new TaskCompletionSource<WifiScanResult>().Task.WaitAsync(cancellationToken);
    }

    private static MainWindowViewModel Window(List<UiLanguage> switched) =>
        new(new FakeFactory(), a => a(), nearbyTargets: new NoTargets(), wifiScanner: new NoWifi(),
            interfaces: new StubCatalog(true), switchLanguage: switched.Add);

    [Fact]
    public void Scope_changes_texts_and_numbers_then_restores_the_language()
    {
        using (Lang.Scope(UiLanguage.English))
        {
            Assert.Equal("Start", Ui.Start);
            Assert.Equal("1.5", 1.5.ToString(Lang.Culture));
        }
        using (Lang.Scope(UiLanguage.French))
        {
            Assert.Equal("Démarrer", Ui.Start);
            Assert.Equal("1,5", 1.5.ToString(Lang.Culture));
        }
    }

    [Fact]
    public void Every_screen_text_exists_in_both_languages()
    {
        var texts = typeof(Ui).GetProperties(BindingFlags.Public | BindingFlags.Static);
        Assert.NotEmpty(texts);
        foreach (var p in texts)
        {
            string french, english;
            using (Lang.Scope(UiLanguage.French)) french = (string)p.GetValue(null)!;
            using (Lang.Scope(UiLanguage.English)) english = (string)p.GetValue(null)!;
            Assert.False(string.IsNullOrWhiteSpace(french), p.Name);
            Assert.False(string.IsNullOrWhiteSpace(english), p.Name);
            Assert.False(english.IndexOfAny(['«', '»', 'é', 'è', 'ê', 'à', 'ç']) >= 0, $"{p.Name} : {english}");
        }
    }

    [Theory]
    [InlineData(UiLanguage.French, CsvFormat.FrenchExcel)]
    [InlineData(UiLanguage.English, CsvFormat.International)]
    public void Proposed_csv_format_follows_the_language(UiLanguage language, CsvFormat expected)
    {
        using var _ = Lang.Scope(language);
        Assert.Equal(expected, ExportViewModel.DefaultCsvFormat);
    }

    [Fact]
    public async Task Without_test_tab_the_window_reopens_in_the_other_language()
    {
        using var _ = Lang.Scope(UiLanguage.French);
        var switched = new List<UiLanguage>();
        var vm = Window(switched);

        vm.ToggleLanguageCommand.Execute(null);

        Assert.Equal([UiLanguage.English], switched);
        Assert.Equal(UiLanguage.English, vm.Shared.Snapshot(new AppSettings()).Language);
        await vm.DisposeAsync();
    }

    [Fact]
    public async Task With_a_test_tab_the_choice_waits_for_the_next_launch_and_can_be_canceled()
    {
        using var _ = Lang.Scope(UiLanguage.French);
        var switched = new List<UiLanguage>();
        var vm = Window(switched);
        vm.OpenTestTab("8.8.8.8", null);

        vm.ToggleLanguageCommand.Execute(null);
        Assert.Equal(UiLanguage.English, vm.Shared.Language);
        Assert.Contains("prochain lancement", vm.Notice, StringComparison.Ordinal);

        vm.ToggleLanguageCommand.Execute(null);
        Assert.Equal(UiLanguage.French, vm.Shared.Language);
        Assert.Empty(switched);
        await vm.DisposeAsync();
    }
}
