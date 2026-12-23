using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Wifi;

namespace PacketWatch.App.ViewModels;

/// <summary>Filtre de bande du tableau Wi-Fi (maquette : Toutes / 2,4 / 5 / 6 GHz).</summary>
public enum WifiBandFilter
{
    All,
    Band2_4GHz,
    Band5GHz,
    Band6GHz,
}

/// <summary>
/// Onglet « Wi-Fi » (§V2.4.2) : analyse à chaque ouverture de l'onglet (sans balayage), annulée à sa fermeture.
/// À utiliser sur le thread UI.
/// </summary>
public sealed partial class WifiViewModel : ObservableObject, IDisposable
{
    private readonly IWifiScanner _wifiScanner;
    private readonly Func<NearbyTestRequest, Task> _test;
    private readonly Action<string>? _openUri;

    private CancellationTokenSource? _cts;
    private WifiScanResult? _wifi;
    private bool _disposed;

    /// <param name="wifiScanner">Analyse Wi-Fi.</param>
    /// <param name="test">Ouvre un onglet de test.</param>
    /// <param name="openUri">Ouvre un lien <c>ms-settings:</c> ; <c>null</c> : boutons sans effet.</param>
    public WifiViewModel(IWifiScanner wifiScanner, Func<NearbyTestRequest, Task> test, Action<string>? openUri = null)
    {
        _wifiScanner = wifiScanner;
        _test = test;
        _openUri = openUri;
    }

    /// <summary>Dernière analyse (heure : <see cref="WifiScanResult.CapturedAt"/>), jointe au rapport Excel si elle date du test ; <c>null</c> avant la première.</summary>
    public WifiScanResult? LastWifi => _wifi;

    // ── Wi-Fi à proximité ────────────────────────────────────────────────

    public ObservableCollection<WifiRowViewModel> WifiRows { get; } = [];

    [ObservableProperty] public partial bool IsScanning { get; private set; }
    [ObservableProperty] public partial string ScanningText { get; private set; } = "";
    [ObservableProperty] public partial string WifiHeaderText { get; private set; } = "";
    [ObservableProperty] public partial bool ShowWifiTable { get; private set; }
    [ObservableProperty] public partial bool ShowFilter { get; private set; }
    [ObservableProperty] public partial string? WifiEmptyText { get; private set; }

    /// <summary>Indisponibilité (§V2.4.2) : message propre dans la section, jamais une erreur.</summary>
    [ObservableProperty] public partial bool HasWifiMessage { get; private set; }
    [ObservableProperty] public partial string WifiMessageTitle { get; private set; } = "";
    [ObservableProperty] public partial string WifiMessageDetail { get; private set; } = "";
    [ObservableProperty] public partial bool ShowLocationLink { get; private set; }
    [ObservableProperty] public partial string? ConnectionText { get; private set; }
    [ObservableProperty] public partial bool CanTestConnectionGateway { get; private set; }

    /// <summary>Note « seul le réseau connecté peut être testé » : absente sous Linux (analyse non prise en charge).</summary>
    [ObservableProperty] public partial bool ShowWindowsNote { get; private set; }

    [ObservableProperty] public partial WifiBandFilter Filter { get; private set; }

    public bool IsFilterAll => Filter == WifiBandFilter.All;
    public bool IsFilter24 => Filter == WifiBandFilter.Band2_4GHz;
    public bool IsFilter5 => Filter == WifiBandFilter.Band5GHz;
    public bool IsFilter6 => Filter == WifiBandFilter.Band6GHz;

    // ── Occupation des canaux ────────────────────────────────────────────

    public ObservableCollection<ChannelBandViewModel> Bands { get; } = [];

    [ObservableProperty] public partial bool ShowChannels { get; private set; }
    [ObservableProperty] public partial string ChannelSummary { get; private set; } = "";

    // ── Cycle de vie de l'onglet ─────────────────────────────────────────

    /// <summary>Ouverture de l'onglet : analyse sans balayage.</summary>
    public Task ActivateAsync()
    {
        if (_disposed) return Task.CompletedTask;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        return ScanAsync(refresh: false, _cts.Token);
    }

    /// <summary>Fermeture de l'onglet : analyse en cours annulée, liste conservée.</summary>
    public void Deactivate()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        IsScanning = false;
        RefreshWifiCommand.NotifyCanExecuteChanged();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Deactivate();
    }

    // ── Analyse ──────────────────────────────────────────────────────────

    [RelayCommand(CanExecute = nameof(CanRefreshWifi))]
    private Task RefreshWifiAsync()
    {
        if (_disposed) return Task.CompletedTask;
        _cts ??= new CancellationTokenSource();
        return ScanAsync(refresh: true, _cts.Token);
    }

    private bool CanRefreshWifi() => !_disposed && !IsScanning;

    private async Task ScanAsync(bool refresh, CancellationToken token)
    {
        IsScanning = true;
        ScanningText = refresh ? Lang.T("Balayage en cours…", "Scanning…") : Lang.T("Analyse en cours…", "Analyzing…");
        RefreshWifiCommand.NotifyCanExecuteChanged();
        WifiScanResult result;
        var watch = Stopwatch.StartNew();
        try
        {
            result = await _wifiScanner.ScanAsync(refresh, token);
            // Lot 18 : disponibilité et nombre de réseaux au journal (recette Wi-Fi / Server sans poste à portée).
            Trace.TraceInformation("PacketWatch : Wi-Fi ({0}) : {1}, {2} réseau(x) ({3} ms)",
                refresh ? "balayage" : "analyse", result.Availability, result.Networks.Count, watch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : analyse Wi-Fi : {0}", ex);
            result = WifiScanResult.Unavailable(WifiAvailability.Failed, DateTimeOffset.Now);
        }

        if (token.IsCancellationRequested || _disposed) return;
        IsScanning = false;
        RefreshWifiCommand.NotifyCanExecuteChanged();
        ApplyWifi(result);
    }

    private void ApplyWifi(WifiScanResult result)
    {
        _wifi = result;
        var available = result.Availability == WifiAvailability.Available;
        var message = NearbyFormat.Availability(result.Availability);
        HasWifiMessage = message is not null;
        WifiMessageTitle = message?.Title ?? "";
        WifiMessageDetail = message?.Detail ?? "";
        ShowLocationLink = result.Availability == WifiAvailability.LocationDenied;
        ShowWindowsNote = result.Availability != WifiAvailability.UnsupportedPlatform;

        var connection = result.Connection;
        ConnectionText = !available && connection is not null ? NearbyFormat.Connection(connection) : null;
        CanTestConnectionGateway = !available && connection?.Gateway is not null;

        var count = result.Networks.Count;
        WifiHeaderText = available
            ? Lang.T($"{(count == 1 ? "1 point d'accès" : $"{count} points d'accès")} · analyse à {result.CapturedAt.ToLocalTime():HH:mm:ss}",
                $"{(count == 1 ? "1 access point" : $"{count} access points")} · analyzed at {result.CapturedAt.ToLocalTime():HH:mm:ss}")
            : "";
        ShowFilter = available && count > 0;
        ApplyFilter();

        Bands.Clear();
        ShowChannels = available && count > 0;
        if (ShowChannels)
        {
            foreach (var band in NearbyFormat.ChannelBands(result.Networks, result.Channels)) Bands.Add(band);
            ChannelSummary = WifiChannelAnalyzer.Summarize(result.Networks, result.Channels);
        }
        else
        {
            ChannelSummary = "";
        }

    }

    private void ApplyFilter()
    {
        WifiRows.Clear();
        var result = _wifi;
        if (result is null || result.Availability != WifiAvailability.Available)
        {
            ShowWifiTable = false;
            WifiEmptyText = null;
            return;
        }

        var canTestGateway = result.Connection?.Gateway is not null;
        foreach (var n in result.Networks)
        {
            if (!Matches(n.Band, Filter)) continue;
            WifiRows.Add(new WifiRowViewModel(n, canTestGateway));
        }

        ShowWifiTable = WifiRows.Count > 0;
        WifiEmptyText = WifiRows.Count > 0 ? null
            : result.Networks.Count == 0 ? Lang.T("Aucun réseau Wi-Fi détecté. Cliquez sur « Actualiser » pour lancer un balayage.",
                "No Wi-Fi network detected. Click “Refresh” to run a scan.")
            : Lang.T("Aucun point d'accès dans cette bande.", "No access point in this band.");
    }

    private static bool Matches(WifiBand band, WifiBandFilter filter) => filter switch
    {
        WifiBandFilter.Band2_4GHz => band == WifiBand.Band2_4GHz,
        WifiBandFilter.Band5GHz => band == WifiBand.Band5GHz,
        WifiBandFilter.Band6GHz => band == WifiBand.Band6GHz,
        _ => true,
    };

    partial void OnFilterChanged(WifiBandFilter value)
    {
        OnPropertyChanged(nameof(IsFilterAll));
        OnPropertyChanged(nameof(IsFilter24));
        OnPropertyChanged(nameof(IsFilter5));
        OnPropertyChanged(nameof(IsFilter6));
        ApplyFilter();
    }

    // ── Actions ──────────────────────────────────────────────────────────

    [RelayCommand]
    private void SetFilter(string? value) => Filter = value switch
    {
        "2.4" => WifiBandFilter.Band2_4GHz,
        "5" => WifiBandFilter.Band5GHz,
        "6" => WifiBandFilter.Band6GHz,
        _ => WifiBandFilter.All,
    };

    /// <summary>« Tester la passerelle » du réseau Wi-Fi connecté.</summary>
    [RelayCommand]
    private Task TestGatewayAsync()
    {
        if (_wifi?.Connection is not { Gateway: { } gw } connection || _disposed) return Task.CompletedTask;
        // Lot 26 : carte Wi-Fi connectée imposée à l'onglet ouvert.
        return _test(new NearbyTestRequest(gw.ToString(), connection.InterfaceName));
    }

    [RelayCommand]
    private void OpenWifiSettings() => Open("ms-settings:network-wifi");

    [RelayCommand]
    private void OpenLocationSettings() => Open("ms-settings:privacy-location");

    private void Open(string uri)
    {
        try { _openUri?.Invoke(uri); }
        catch (Exception ex) { Trace.TraceError("PacketWatch UI : ouverture de {0} : {1}", uri, ex); }
    }
}

/// <summary>Une ligne du tableau Wi-Fi.</summary>
public sealed class WifiRowViewModel
{
    internal WifiRowViewModel(WifiNetwork n, bool canTestGateway)
    {
        Network = n;
        var quality = n.Quality;
        SignalBrush = NearbyBrushes.ForQuality(quality);
        var level = quality switch
        {
            WifiSignalQuality.Good => 4,
            WifiSignalQuality.Medium => 3,
            WifiSignalQuality.Bad => 2,
            _ => 1,
        };
        Bar1 = SignalBrush;
        Bar2 = level >= 2 ? SignalBrush : NearbyBrushes.Off;
        Bar3 = level >= 3 ? SignalBrush : NearbyBrushes.Off;
        Bar4 = level >= 4 ? SignalBrush : NearbyBrushes.Off;
        SignalText = $"{n.RssiDbm} dBm";
        SsidText = n.IsHidden ? Lang.T("(réseau masqué)", "(hidden network)") : n.Ssid!;
        SsidBrush = n.IsHidden ? NearbyBrushes.Muted : NearbyBrushes.Text;
        IsConnected = n.IsConnected;
        SecurityText = NearbyFormat.Security(n.Elements.Security);
        SecurityBrush = n.IsOpen ? NearbyBrushes.Bad : NearbyBrushes.Text;
        BandText = n.Channel > 0 ? $"{WifiChannelAnalyzer.BandName(n.Band)} · {n.Channel}" : WifiChannelAnalyzer.BandName(n.Band);
        WidthText = n.Elements.ChannelWidthMhz > 0 ? $"{n.Elements.ChannelWidthMhz} MHz" : DisplayFormat.None;
        StandardText = NearbyFormat.Standard(n.Elements.Standard, n.Band);
        RateText = NearbyFormat.Rate(n.Elements.MaxRateMbps);
        VendorText = NearbyFormat.Vendor(n.Vendor) ?? DisplayFormat.None;
        ModelText = NearbyFormat.Model(n.Elements.Wps) ?? DisplayFormat.None;
        ModelBrush = ModelText == DisplayFormat.None ? NearbyBrushes.Silent : NearbyBrushes.Text;
        BssidText = NearbyFormat.Mac(n.Bssid);
        CanTestGateway = n.IsConnected && canTestGateway;
        RowBackground = n.IsConnected ? NearbyBrushes.ConnectedRow : NearbyBrushes.Transparent;
    }

    public WifiNetwork Network { get; }
    public string SignalText { get; }
    public IBrush SignalBrush { get; }
    public IBrush Bar1 { get; }
    public IBrush Bar2 { get; }
    public IBrush Bar3 { get; }
    public IBrush Bar4 { get; }
    public string SsidText { get; }
    public IBrush SsidBrush { get; }
    public bool IsConnected { get; }
    public string SecurityText { get; }
    public IBrush SecurityBrush { get; }
    public string BandText { get; }
    public string WidthText { get; }
    public string StandardText { get; }
    public string RateText { get; }
    public string VendorText { get; }
    public string ModelText { get; }
    public IBrush ModelBrush { get; }
    public string BssidText { get; }
    public bool CanTestGateway { get; }
    public IBrush RowBackground { get; }
}

/// <summary>Barres d'une bande dans « Occupation des canaux ».</summary>
public sealed record ChannelBandViewModel(string Name, string Verdict, IReadOnlyList<ChannelBarViewModel> Bars);

/// <summary>Une barre : nombre de points d'accès qui chevauchent le canal.</summary>
public sealed record ChannelBarViewModel(string ChannelText, string CountText, double BarHeight, IBrush Brush, int Count, bool IsConnected);
