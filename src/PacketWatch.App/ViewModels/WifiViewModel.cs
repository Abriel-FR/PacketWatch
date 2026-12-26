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
    private readonly Func<OtherRoute?>? _otherRoute;

    private CancellationTokenSource? _cts;
    private WifiScanResult? _wifi;
    private NearbyTestRequest? _gateway;
    private bool _disposed;

    /// <param name="wifiScanner">Analyse Wi-Fi.</param>
    /// <param name="test">Ouvre un onglet de test.</param>
    /// <param name="openUri">Ouvre un lien <c>ms-settings:</c> ; <c>null</c> : boutons sans effet.</param>
    /// <param name="otherRoute">Connexion du poste sans Wi-Fi, relue à chaque analyse ; <c>null</c> si elle n'est pas connue.</param>
    public WifiViewModel(IWifiScanner wifiScanner, Func<NearbyTestRequest, Task> test, Action<string>? openUri = null, Func<OtherRoute?>? otherRoute = null)
    {
        _otherRoute = otherRoute;
        _wifiScanner = wifiScanner;
        _test = test;
        _openUri = openUri;
    }

    /// <summary>Dernière analyse (heure : <see cref="WifiScanResult.CapturedAt"/>), jointe au rapport Excel si elle date du test ; <c>null</c> avant la première.</summary>
    public WifiScanResult? LastWifi => _wifi;

    // ── En-tête ──────────────────────────────────────────────────────────

    /// <summary>« Canal 6 chargé, le 11 est plus libre », ou la raison pour laquelle l'analyse est impossible.</summary>
    [ObservableProperty] public partial string Title { get; private set; } = Lang.T("Analyse en cours…", "Analyzing…");
    [ObservableProperty] public partial string Detail { get; private set; } = "";
    [ObservableProperty] public partial RouteTone Tone { get; private set; }

    [ObservableProperty] public partial bool IsScanning { get; private set; }
    [ObservableProperty] public partial string ScanningText { get; private set; } = "";

    /// <summary>Réseau connecté, avec ses caractéristiques ; <c>null</c> si aucun.</summary>
    [ObservableProperty] public partial WifiRowViewModel? Own { get; private set; }

    /// <summary>« Tester la box » ; <c>null</c> sans box connue.</summary>
    [ObservableProperty] public partial string? TestBoxText { get; private set; }

    // ── Analyse impossible ───────────────────────────────────────────────

    /// <summary>Indisponibilité (§V2.4.2) : la page dit pourquoi et quoi faire, jamais une erreur.</summary>
    [ObservableProperty] public partial bool IsUnavailable { get; private set; }

    /// <summary>« Chercher à nouveau » ; <c>null</c> quand une nouvelle analyse ne changerait rien.</summary>
    [ObservableProperty] public partial string? RetryText { get; private set; }

    /// <summary>Clé USB : seulement s'il manque une carte.</summary>
    [ObservableProperty] public partial bool ShowUsbHint { get; private set; }

    /// <summary>Lancer PacketWatch depuis un autre poste.</summary>
    [ObservableProperty] public partial bool ShowOtherComputerHint { get; private set; }

    [ObservableProperty] public partial bool ShowLocationLink { get; private set; }

    /// <summary>Lien vers les paramètres Wi-Fi de Windows : service arrêté.</summary>
    [ObservableProperty] public partial bool ShowWifiSettingsLink { get; private set; }

    // ── Canaux ───────────────────────────────────────────────────────────

    /// <summary>Analyse affichée (graphique et liste).</summary>
    [ObservableProperty] public partial bool IsAvailable { get; private set; }

    /// <summary>« 13 points d'accès, analyse à 18:24:05 ».</summary>
    [ObservableProperty] public partial string CountText { get; private set; } = "";

    /// <summary>2,4 GHz, 5 GHz, puis 6 GHz s'il est capté.</summary>
    [ObservableProperty] public partial IReadOnlyList<WifiBandViewModel> Bands { get; private set; } = [];

    [ObservableProperty] public partial bool ShowChannels { get; private set; }

    // ── Réseaux ──────────────────────────────────────────────────────────

    public ObservableCollection<WifiRowViewModel> WifiRows { get; } = [];

    /// <summary>Filtre « 6 GHz » : seulement si un réseau y est capté.</summary>
    [ObservableProperty] public partial bool Has6GHz { get; private set; }

    [ObservableProperty] public partial string? WifiEmptyText { get; private set; }

    [ObservableProperty] public partial WifiBandFilter Filter { get; private set; }

    public bool IsFilterAll => Filter == WifiBandFilter.All;
    public bool IsFilter24 => Filter == WifiBandFilter.Band2_4GHz;
    public bool IsFilter5 => Filter == WifiBandFilter.Band5GHz;
    public bool IsFilter6 => Filter == WifiBandFilter.Band6GHz;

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

    /// <summary>Changement de langue : reprend le filtre et la dernière analyse de <paramref name="previous"/>.</summary>
    /// <returns>Faux si une analyse reste à faire.</returns>
    internal bool TakeOver(WifiViewModel previous)
    {
        Filter = previous.Filter;
        if (previous._wifi is not { } result) return false;
        ApplyWifi(result);
        return !previous.IsScanning;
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
        IsAvailable = result.Availability == WifiAvailability.Available;
        IsUnavailable = !IsAvailable;
        var advice = IsAvailable ? WifiAdvisor.Advise(result.Networks) : null;
        if (IsAvailable)
        {
            (Title, Detail, Tone) = WifiAdviceText.Describe(result, advice);
            RetryText = null;
            ShowUsbHint = ShowOtherComputerHint = false;
        }
        else
        {
            ApplyUnavailable(result);
        }

        ShowLocationLink = result.Availability == WifiAvailability.LocationDenied;
        ShowWifiSettingsLink = result.Availability == WifiAvailability.ServiceStopped;
        Own = result.Networks.FirstOrDefault(n => n.IsConnected) is { } own ? new WifiRowViewModel(own) : null;

        if (result.Connection is { Gateway: { } gateway } connection)
        {
            // Lot 26 : carte Wi-Fi connectée imposée à l'onglet ouvert.
            _gateway = new NearbyTestRequest(gateway.ToString(), connection.InterfaceName);
            TestBoxText = Lang.T("Tester la box", "Test the router");
        }
        else if (IsUnavailable && _otherRoute?.Invoke() is { Gateway: { } other } route)
        {
            _gateway = new NearbyTestRequest(other, route.InterfaceName);
            TestBoxText = route.IsWired ? Lang.T("Tester la box par câble", "Test the router by cable") : Lang.T("Tester la box", "Test the router");
        }
        else
        {
            _gateway = null;
            TestBoxText = null;
        }

        var count = result.Networks.Count;
        CountText = Lang.T($"{(count == 1 ? "1 point d'accès" : $"{count} points d'accès")}, analyse à {result.CapturedAt.ToLocalTime():HH:mm:ss}",
            $"{(count == 1 ? "1 access point" : $"{count} access points")}, analyzed at {result.CapturedAt.ToLocalTime():HH:mm:ss}");
        ShowChannels = IsAvailable && count > 0;
        Bands = ShowChannels ? WifiBandViewModel.From(result.Networks, advice) : [];
        Has6GHz = result.Networks.Any(n => n.Band == WifiBand.Band6GHz);
        if (!Has6GHz && Filter == WifiBandFilter.Band6GHz) Filter = WifiBandFilter.All;
        ApplyFilter();
    }

    private void ApplyUnavailable(WifiScanResult result)
    {
        var message = NearbyFormat.Availability(result.Availability)!;
        (Title, Detail, Tone) = (message.Title.TrimEnd('.'), message.Detail, RouteTone.Silent);
        RetryText = Lang.T("Actualiser", "Refresh");
        ShowUsbHint = result.Availability == WifiAvailability.NoAdapter;
        ShowOtherComputerHint = result.Availability is WifiAvailability.NoAdapter or WifiAvailability.ServiceMissing or WifiAvailability.UnsupportedPlatform;
        if (result.Availability == WifiAvailability.UnsupportedPlatform) RetryText = null;
        if (result.Availability == WifiAvailability.NoAdapter)
        {
            RetryText = Lang.T("Chercher à nouveau", "Look again");
            Title = Lang.T("Pas de carte Wi-Fi sur ce poste", "No Wi-Fi card on this computer");
            Detail = (_otherRoute?.Invoke() is { IsWired: true } route ? Lang.T($"Ce poste est relié par câble ({route.Label}). ", $"This computer is connected by cable ({route.Label}). ") : "")
                + Lang.T("Rien à corriger : seule l'analyse des réseaux Wi-Fi demande une carte.", "Nothing to fix: only the analysis of Wi-Fi networks needs a card.");
        }
        else if (result.Connection is { } connection)
        {
            Detail += " " + NearbyFormat.Connection(connection) + ".";
        }
    }

    private void ApplyFilter()
    {
        WifiRows.Clear();
        if (_wifi is not { Availability: WifiAvailability.Available } result)
        {
            WifiEmptyText = null;
            return;
        }

        foreach (var n in result.Networks.Where(n => Matches(n.Band, Filter)).OrderByDescending(n => n.RssiDbm).ThenByDescending(n => n.IsConnected))
            WifiRows.Add(new WifiRowViewModel(n));
        WifiEmptyText = WifiRows.Count > 0 || result.Networks.Count == 0 ? null : Lang.T("Aucun réseau dans cette bande.", "No network in this band.");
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

    /// <summary>« Tester la box » : par le réseau Wi-Fi connecté, sinon par la carte qui relie le poste.</summary>
    [RelayCommand]
    private Task TestGatewayAsync() => _gateway is { } gateway && !_disposed ? _test(gateway) : Task.CompletedTask;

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
    internal WifiRowViewModel(WifiNetwork n)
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
        SsidText = NameOf(n);
        SsidBrush = n.IsHidden ? NearbyBrushes.Muted : NearbyBrushes.Text;
        IsConnected = n.IsConnected;
        OwnText = n.IsConnected ? "   " + Lang.T("votre réseau", "your network") : "";
        SecurityText = NearbyFormat.Security(n.Elements.Security);
        SecurityBrush = n.IsOpen ? NearbyBrushes.Bad : NearbyBrushes.Text;
        BandText = n.Channel > 0 ? Lang.T($"{WifiChannelAnalyzer.BandName(n.Band)}, canal {n.Channel}", $"{WifiChannelAnalyzer.BandName(n.Band)}, channel {n.Channel}")
            : WifiChannelAnalyzer.BandName(n.Band);
        WidthText = n.Elements.ChannelWidthMhz > 0 ? $"{n.Elements.ChannelWidthMhz} MHz" : DisplayFormat.None;
        StandardText = NearbyFormat.Standard(n.Elements.Standard, n.Band);
        RateText = NearbyFormat.Rate(n.Elements.MaxRateMbps);
        // Modèle annoncé en WPS par certaines box, à la suite du fabricant.
        var vendor = string.Join(", ", new[] { NearbyFormat.Vendor(n.Vendor), NearbyFormat.Model(n.Elements.Wps) }.Where(t => !string.IsNullOrEmpty(t)));
        VendorText = vendor.Length == 0 ? DisplayFormat.None : vendor;
        BssidText = NearbyFormat.Mac(n.Bssid);
        RowBackground = n.IsConnected ? NearbyBrushes.ConnectedRow : NearbyBrushes.Transparent;
    }

    /// <summary>Nom affiché d'un réseau, même masqué.</summary>
    internal static string NameOf(WifiNetwork n) => n.IsHidden ? Lang.T("(réseau masqué)", "(hidden network)") : n.Ssid!;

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

    /// <summary>« votre réseau », à la suite du nom ; vide pour les autres.</summary>
    public string OwnText { get; }
    public string SecurityText { get; }
    public IBrush SecurityBrush { get; }
    public string BandText { get; }
    public string WidthText { get; }
    public string StandardText { get; }
    public string RateText { get; }
    public string VendorText { get; }
    public string BssidText { get; }
    public IBrush RowBackground { get; }
}

/// <summary>Connexion du poste quand l'analyse Wi-Fi est impossible.</summary>
/// <param name="Label">« Ethernet, 1 Gb/s ».</param>
/// <param name="InterfaceName">Carte imposée au test de la box.</param>
/// <param name="IsWired">Reliée par câble.</param>
/// <param name="Gateway">Adresse de la box ; <c>null</c> si inconnue.</param>
public sealed record OtherRoute(string Label, string? InterfaceName, bool IsWired, string? Gateway);
