using PacketWatch.App;
using PacketWatch.App.Controls;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Export;
using PacketWatch.Core.Host;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Tests.Localization;

/// <summary>Sprint 2 : messages calculés en anglais (le français est couvert par les tests d'origine).</summary>
public class EnglishMessagesTests
{
    [Fact]
    public void Numbers_dates_and_percentages_follow_the_language()
    {
        using var _ = Lang.Scope(UiLanguage.English);

        Assert.Equal("0.64%", ReportFormat.Percent(0.64));
        Assert.Equal("0.4%", ReportFormat.ShortPercent(0.4));
        Assert.Equal("0%", ReportFormat.ShortPercent(0));
        Assert.Equal("2.4 ms", DisplayFormat.Jitter(2.4));
        Assert.Equal("yyyy-MM-dd", ReportFormat.DatePattern);
        Assert.Equal("08:17:02.250", SignalGridText.ClockMs(new DateTimeOffset(2026, 12, 22, 8, 17, 2, 250, TimeSpan.Zero)));
    }

    [Fact]
    public void States_and_levels_are_translated()
    {
        using var _ = Lang.Scope(UiLanguage.English);

        Assert.Equal("Connection stable", DisplayFormat.StabilityLabel(StabilityState.Stable));
        Assert.Equal("fair", SignalGridText.LevelName(SignalLevel.Medium));
        Assert.Equal("Automatic (route)", InterfaceChoice.Automatic.Label);
        Assert.Contains("the test starts immediately", CommandLineOptions.Usage, StringComparison.Ordinal);
        Assert.Equal("Unknown option ignored: --rien", Assert.Single(CommandLineOptions.Parse(["--rien"]).Warnings));
        Assert.Equal("Export all: 2 files saved, 0 failures · 1 tab without data",
                     MainWindowViewModel.SummaryText(new ExportAllSummary(Saved: 2, Failed: 0, Skipped: 1, Cancelled: false, Files: [])));
    }

    [Theory]
    [InlineData(UiLanguage.French, "Wi-Fi déconnecté : Box", "Wi-Fi connecté : Box")]
    [InlineData(UiLanguage.English, "Wi-Fi disconnected: Box", "Wi-Fi connected: Box")]
    public void Wifi_loss_and_return_are_recognized_in_both_languages(UiLanguage language, string lost, string back)
    {
        using var _ = Lang.Scope(language);
        var off = HostText.Wifi(new HostWifiState(null, null, null, null));

        Assert.Equal(lost, HostText.Label(new HostEvent(DateTimeOffset.UnixEpoch, HostEventKind.WifiAccessPointChanged, "wlan0", "Box", off)));
        Assert.Equal(back, HostText.Label(new HostEvent(DateTimeOffset.UnixEpoch, HostEventKind.WifiAccessPointChanged, "wlan0", off, "Box")));
    }
}
