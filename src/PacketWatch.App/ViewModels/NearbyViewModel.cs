using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PacketWatch.Core.Discovery;
using PacketWatch.Core.Export;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Routing;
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
/// Onglet « Réseaux à proximité » (§V2.4, §V2.5, maquette <c>Environnement.dc.html</c>). Information uniquement :
/// « Tester » lance le test dans l'onglet Test. Cibles relevées et Wi-Fi analysé à chaque ouverture de l'onglet,
/// relevés annulés à la fermeture de l'onglet ou de la fenêtre. À utiliser sur le thread UI.
/// </summary>
public sealed partial class NearbyViewModel : ObservableObject, IDisposable
{
    private readonly INearbyTargetsProvider _targetsProvider;
    private readonly IWifiScanner _wifiScanner;
    private readonly Func<string, Task> _testTarget;
    private readonly Action<string>? _openUri;
    private readonly IDeviceDiscovery? _discovery;

    private CancellationTokenSource? _cts;
    private NearbyTargetsSnapshot? _targets;
    private WifiScanResult? _wifi;
    private IReadOnlyList<IPAddress> _currentTargets = [];
    private IPAddress? _reference;
    private bool _disposed;

    /// <param name="targetsProvider">Relevé des cibles (<see cref="NearbyDefaults.CreateTargetsProvider"/>).</param>
    /// <param name="wifiScanner">Analyse Wi-Fi (<see cref="NearbyDefaults.CreateWifiScanner"/>).</param>
    /// <param name="testTarget">Lance le test sur une destination et ramène à l'onglet Test.</param>
    /// <param name="openUri">Ouvre un lien <c>ms-settings:</c> ; <c>null</c> : boutons sans effet.</param>
    /// <param name="discovery">Recherche discrète des appareils ; <c>null</c> : aucune.</param>
    public NearbyViewModel(INearbyTargetsProvider targetsProvider, IWifiScanner wifiScanner,
                           Func<string, Task> testTarget, Action<string>? openUri = null, IDeviceDiscovery? discovery = null)
    {
        _targetsProvider = targetsProvider;
        _wifiScanner = wifiScanner;
        _testTarget = testTarget;
        _openUri = openUri;
        _discovery = discovery;
    }

    /// <summary>
    /// Lot 26 : « Tester » ouvre un onglet de test avec la carte correspondante (<see cref="NearbyTestRequest.InterfaceName"/>) ;
    /// une cible déjà testée dans un onglet reste cliquable (« Voir le test » : bascule sur l'onglet existant).
    /// </summary>
    public NearbyViewModel(INearbyTargetsProvider targetsProvider, IWifiScanner wifiScanner,
                           Func<NearbyTestRequest, Task> testRequest, Action<string>? openUri = null, IDeviceDiscovery? discovery = null)
        : this(targetsProvider, wifiScanner, d => testRequest(new NearbyTestRequest(d, null)), openUri, discovery)
    {
        _testRequest = testRequest;
    }

    private readonly Func<NearbyTestRequest, Task>? _testRequest;

    /// <summary>Lot 26 : une cible « Test en cours » ouvre l'onglet existant au lieu d'être grisée.</summary>
    public bool CurrentOpensTab => _testRequest is not null;

    // ── Derniers relevés (lot 22 : joints au rapport Excel s'ils datent du test) ──

    /// <summary>Dernier relevé des cibles réussi (heure : <see cref="NearbyTargetsSnapshot.CapturedAt"/>) ; <c>null</c> avant le premier.</summary>
    public NearbyTargetsSnapshot? LastTargets => _targets;

    /// <summary>Dernière analyse Wi-Fi (heure : <see cref="WifiScanResult.CapturedAt"/>) ; <c>null</c> avant la première.</summary>
    public WifiScanResult? LastWifi => _wifi;

    // ── En-tête ──────────────────────────────────────────────────────────

    [ObservableProperty] public partial string MachineText { get; private set; } = Lang.T("Machine : relevé en cours…",
        "Computer: reading…");

    // ── Cibles à tester ──────────────────────────────────────────────────

    public ObservableCollection<NearbyTargetViewModel> Targets { get; } = [];

    [ObservableProperty] public partial bool IsLoadingTargets { get; private set; }
    /// <summary>Recherche des appareils en cours : la liste est déjà utilisable, les noms arrivent ensuite.</summary>
    [ObservableProperty] public partial bool IsDiscovering { get; private set; }
    [ObservableProperty] public partial string? TargetsStatus { get; private set; }

    /// <summary>« relevé à HH:mm:ss » : heure du dernier relevé des cibles réussi ; vide avant le premier.</summary>
    [ObservableProperty] public partial string TargetsTimeText { get; private set; } = "";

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

    /// <summary>Ouverture de l'onglet : relevé des cibles et analyse Wi-Fi (sans balayage), en parallèle.</summary>
    /// <param name="reference">Destination du test affiché (route à examiner) ; <c>null</c> → premier repère.</param>
    public Task ActivateAsync(IPAddress? reference)
    {
        if (_disposed) return Task.CompletedTask;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _reference = reference;
        return Task.WhenAll(LoadTargetsAsync(reference, token), ScanWifiAsync(refresh: false, token));
    }

    /// <summary>Fermeture de l'onglet : relevés en cours annulés, listes conservées.</summary>
    public void Deactivate()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        IsLoadingTargets = false;
        IsDiscovering = false;
        IsScanning = false;
        RefreshWifiCommand.NotifyCanExecuteChanged();
        RefreshTargetsCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Cible du test en cours (« Test en cours ») ; <c>null</c> si aucun test actif.</summary>
    public void SetCurrentTarget(IPAddress? target) => SetCurrentTargets(target is null ? [] : [target]);

    /// <summary>Lot 26 : cibles des onglets de test actifs (« Test en cours ») ; liste vide si aucun test actif.</summary>
    public void SetCurrentTargets(IReadOnlyCollection<IPAddress> targets)
    {
        if (targets.Count == _currentTargets.Count && targets.All(a => _currentTargets.Any(c => SameAddress(a, c)))) return;
        _currentTargets = [.. targets];
        foreach (var t in Targets) t.IsCurrent = IsCurrentTarget(t.Address);
    }

    private bool IsCurrentTarget(IPAddress address) => _currentTargets.Any(c => SameAddress(address, c));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Deactivate();
    }

    // ── Relevés ──────────────────────────────────────────────────────────

    private async Task LoadTargetsAsync(IPAddress? reference, CancellationToken token)
    {
        IsLoadingTargets = true;
        IsDiscovering = false;
        RefreshTargetsCommand.NotifyCanExecuteChanged();
        if (Targets.Count == 0) TargetsStatus = Lang.T("Relevé des cibles en cours…", "Reading the targets…");
        NearbyTargetsSnapshot? snapshot;
        var watch = Stopwatch.StartNew();
        try
        {
            snapshot = await _targetsProvider.GetTargetsAsync(reference, token);
            // Lot 18 : une ligne au journal par relevé (recette, diagnostic à distance).
            Trace.TraceInformation("PacketWatch : cibles relevées : {0} ({1} ms)", snapshot.Targets.Count, watch.ElapsedMilliseconds);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
        {
            Trace.TraceError("PacketWatch UI : relevé des cibles : {0}", ex);
            snapshot = null;
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (token.IsCancellationRequested || _disposed) return;
        IsLoadingTargets = false;
        IsDiscovering = snapshot?.Route is not null && _discovery is not null;
        RefreshTargetsCommand.NotifyCanExecuteChanged();
        if (snapshot is null)
        {
            if (Targets.Count == 0) TargetsStatus = Lang.T("Relevé des cibles impossible pour le moment.",
                "The targets cannot be read for now.");
            return;
        }

        // Appareils déjà reconnus gardés pendant la nouvelle recherche : les cartes ne changent pas de nom deux fois.
        ShowTargets(NearbyDevices.CarryOver(snapshot, _targets));
        TargetsTimeText = Lang.T($"relevé à {DateTimeOffset.Now:HH:mm:ss}", $"read at {DateTimeOffset.Now:HH:mm:ss}");
        UpdateMachineText();
        if (IsDiscovering) await DiscoverDevicesAsync(snapshot, token);
    }

    /// <summary>Demande aux appareils de se présenter et complète les cartes déjà affichées.</summary>
    private async Task DiscoverDevicesAsync(NearbyTargetsSnapshot snapshot, CancellationToken token)
    {
        IReadOnlyList<DiscoveredDevice> devices;
        var watch = Stopwatch.StartNew();
        try
        {
            devices = await _discovery!.DiscoverAsync(snapshot.Route!.SourceAddress, token);
            Trace.TraceInformation("PacketWatch : appareils reconnus : {0} ({1} ms)", devices.Count, watch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : recherche des appareils : {0}", ex);
            devices = [];
        }

        if (token.IsCancellationRequested || _disposed) return;
        IsDiscovering = false;
        RefreshTargetsCommand.NotifyCanExecuteChanged();
        if (devices.Count > 0) ShowTargets(NearbyDevices.Apply(_targets ?? snapshot, devices));
    }

    private void ShowTargets(NearbyTargetsSnapshot snapshot)
    {
        _targets = snapshot;
        Targets.Clear();
        foreach (var t in snapshot.Targets)
        {
            Targets.Add(new NearbyTargetViewModel(t, snapshot.Route, IsCurrentTarget(t.Address), CurrentOpensTab));
        }

        TargetsStatus = snapshot.Targets.Count == 0 ? Lang.T("Aucune cible trouvée.", "No target found.") : null;
    }

    /// <summary>Bouton « Actualiser » des cibles : nouveau relevé (configuration réseau + table des voisins), sans balayage Wi-Fi.</summary>
    [RelayCommand(CanExecute = nameof(CanRefreshTargets))]
    private Task RefreshTargetsAsync()
    {
        if (_disposed) return Task.CompletedTask;
        _cts ??= new CancellationTokenSource();
        return LoadTargetsAsync(_reference ?? _currentTargets.FirstOrDefault(), _cts.Token);
    }

    private bool CanRefreshTargets() => !_disposed && !IsLoadingTargets && !IsDiscovering;

    [RelayCommand(CanExecute = nameof(CanRefreshWifi))]
    private Task RefreshWifiAsync()
    {
        if (_disposed) return Task.CompletedTask;
        _cts ??= new CancellationTokenSource();
        return ScanWifiAsync(refresh: true, _cts.Token);
    }

    private bool CanRefreshWifi() => !_disposed && !IsScanning;

    private async Task ScanWifiAsync(bool refresh, CancellationToken token)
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

        UpdateMachineText();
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

    private void UpdateMachineText() => MachineText = NearbyFormat.Machine(_targets?.Route, _wifi);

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

    [RelayCommand]
    private Task TestTargetAsync(NearbyTargetViewModel? target)
    {
        if (target is null || !target.CanTest || _disposed) return Task.CompletedTask;
        // Lot 26 : carte de la route examinée (celle des cibles listées), imposée à l'onglet ouvert.
        return _testRequest is not null
            ? _testRequest(new NearbyTestRequest(target.Destination, _targets?.Route?.InterfaceName))
            : _testTarget(target.Destination);
    }

    /// <summary>« Tester la passerelle » du réseau Wi-Fi connecté.</summary>
    [RelayCommand]
    private Task TestGatewayAsync()
    {
        if (_wifi?.Connection is not { Gateway: { } gw } connection || _disposed) return Task.CompletedTask;
        // Lot 26 : carte Wi-Fi connectée imposée à l'onglet ouvert.
        return _testRequest is not null
            ? _testRequest(new NearbyTestRequest(gw.ToString(), connection.InterfaceName))
            : _testTarget(gw.ToString());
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

    /// <summary>Même adresse (IPv4 mappée ramenée en IPv4, zone IPv6 comparée).</summary>
    internal static bool SameAddress(IPAddress? a, IPAddress? b)
    {
        if (a is null || b is null) return a is null && b is null;
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (b.IsIPv4MappedToIPv6) b = b.MapToIPv4();
        return a.Equals(b);
    }
}

/// <summary>Une carte de « Cibles à tester ».</summary>
public sealed partial class NearbyTargetViewModel : ObservableObject
{
    internal NearbyTargetViewModel(NearbyTarget target, RouteInfo? route, bool isCurrent, bool currentOpensTab = false)
    {
        CurrentOpensTab = currentOpensTab;
        Target = target;
        Address = target.Address;
        Destination = target.Address.ToString();
        var kind = target.Roles == TargetRoles.Neighbor && target.Device is { } device ? NearbyText.Kind(device.Kind) : null;
        IsRecognized = kind is not null;
        RoleText = kind ?? NearbyFormat.Role(target.Roles, target.Address);
        NameText = NearbyFormat.TargetName(target);
        var name = NearbyText.Name(target);
        HasName = name is not null;
        TitleText = name ?? Destination;
        SubtitleText = HasName ? NearbyFormat.TargetAddressLine(target, Destination) : NameText;
        DetailText = NearbyFormat.TargetDetail(target, route);
        ProfileText = Lang.T($"Profil {target.Profile.DisplayName}", $"{target.Profile.DisplayName} profile");
        IsCurrent = isCurrent;
    }

    public NearbyTarget Target { get; }
    public IPAddress Address { get; }

    /// <summary>Texte passé au test (zone incluse pour une adresse lien-local : <c>fe80::1%12</c>).</summary>
    public string Destination { get; }

    /// <summary>Type d'appareil (« Imprimante ») s'il est connu, sinon rôle de la cible.</summary>
    public string RoleText { get; }

    /// <summary>L'appareil a dit ce qu'il est : pastille en couleur.</summary>
    public bool IsRecognized { get; }

    public string NameText { get; }

    /// <summary>Titre de la carte : nom de l'appareil ou nom d'hôte, sinon l'adresse IP.</summary>
    public string TitleText { get; }

    /// <summary>Nom connu : titre en police normale, adresse en sous-titre.</summary>
    public bool HasName { get; }

    /// <summary>Sous le titre : « 192.168.1.20 · Synology » si le nom est connu, sinon <see cref="NameText"/>.</summary>
    public string SubtitleText { get; }

    public string DetailText { get; }
    public string ProfileText { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActionText))]
    [NotifyPropertyChangedFor(nameof(CanTest))]
    public partial bool IsCurrent { get; set; }

    /// <summary>Lot 26 : « Test en cours » mène à l'onglet du test (bouton actif).</summary>
    public bool CurrentOpensTab { get; }

    /// <summary>Bouton « Tester » actif : cible sans test en cours, ou test ouvert dans un onglet (lot 26).</summary>
    public bool CanTest => !IsCurrent || CurrentOpensTab;

    public string ActionText => IsCurrent ? (CurrentOpensTab ? Lang.T("Voir le test", "View test") : Lang.T("Test en cours", "Test running")) : Lang.T("Tester", "Test");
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

/// <summary>Couleurs de l'onglet (immuables : utilisables hors du thread UI et dans les tests).</summary>
internal static class NearbyBrushes
{
    public static readonly IBrush Good = new ImmutableSolidColorBrush(Color.Parse("#3FB950"));
    public static readonly IBrush Medium = new ImmutableSolidColorBrush(Color.Parse("#F2E03D"));
    public static readonly IBrush Bad = new ImmutableSolidColorBrush(Color.Parse("#F0883E"));
    public static readonly IBrush Lost = new ImmutableSolidColorBrush(Color.Parse("#F85149"));
    public static readonly IBrush Off = new ImmutableSolidColorBrush(Color.Parse("#39424D"));
    public static readonly IBrush Text = new ImmutableSolidColorBrush(Color.Parse("#E4E9EE"));
    public static readonly IBrush Muted = new ImmutableSolidColorBrush(Color.Parse("#94A0AB"));
    public static readonly IBrush Silent = new ImmutableSolidColorBrush(Color.Parse("#6E7681"));
    public static readonly IBrush Connected = new ImmutableSolidColorBrush(Color.Parse("#58A6FF"));
    public static readonly IBrush BarIdle = new ImmutableSolidColorBrush(Color.Parse("#3D4450"));
    public static readonly IBrush ConnectedRow = new ImmutableSolidColorBrush(Color.Parse("#1A1F6FEB"));
    public static readonly IBrush Transparent = new ImmutableSolidColorBrush(Colors.Transparent);

    public static IBrush ForQuality(WifiSignalQuality q) => q switch
    {
        WifiSignalQuality.Good => Good,
        WifiSignalQuality.Medium => Medium,
        WifiSignalQuality.Bad => Bad,
        _ => Lost,
    };
}

/// <summary>Libellés de l'onglet « Réseaux à proximité » (fr-FR).</summary>
internal static class NearbyFormat
{
    /// <summary>Hauteur maximale d'une barre d'occupation (px).</summary>
    public const double MaxBarHeight = 64;

    public static string Role(TargetRoles roles, IPAddress address) => NearbyText.Role(roles, address);

    /// <summary>« nas.lan · Synology », « Nom inconnu · adresse aléatoire possible ».</summary>
    public static string TargetName(NearbyTarget t)
    {
        var name = NearbyText.Name(t) ?? Lang.T("Nom inconnu", "Unknown name");
        var vendor = t.Device?.Model ?? Vendor(t.Vendor) ?? (t.Mac is not null ? Lang.T("fabricant inconnu", "unknown vendor") : null);
        return vendor is null ? name : $"{name} · {vendor}";
    }

    /// <summary>Sous-titre d'une carte nommée : « 192.168.1.20 · Synology », « fe80::1%12 · fabricant inconnu ».</summary>
    public static string TargetAddressLine(NearbyTarget t, string address)
    {
        var vendor = t.Device?.Model ?? Vendor(t.Vendor) ?? (t.Mac is not null ? Lang.T("fabricant inconnu", "unknown vendor") : null);
        return vendor is null ? address : $"{address} · {vendor}";
    }

    /// <summary>« Route par défaut · Wi-Fi », « Vu il y a 8 s · MAC 00:11:32:AA:BB:CC », « DNS public ».</summary>
    public static string TargetDetail(NearbyTarget t, RouteInfo? route)
    {
        var parts = new List<string>(3);
        var r = t.Roles;
        if (r.HasFlag(TargetRoles.Gateway))
        {
            parts.Add(string.IsNullOrWhiteSpace(route?.InterfaceName) ? Lang.T("Route par défaut", "Default route") : Lang.T($"Route par défaut · {route!.InterfaceName}", $"Default route · {route!.InterfaceName}"));
        }
        else if (r.HasFlag(TargetRoles.InternetLandmark))
        {
            parts.Add(Lang.T("DNS public", "Public DNS"));
        }
        else if (r.HasFlag(TargetRoles.Dns))
        {
            parts.Add(Lang.T("Serveur DNS de la connexion", "DNS server of the connection"));
        }
        else if (r.HasFlag(TargetRoles.Dhcp))
        {
            parts.Add(Lang.T("Serveur DHCP de la connexion", "DHCP server of the connection"));
        }

        // Nom DNS remplacé dans le titre par celui de l'appareil : il reste utile pour retrouver la machine.
        if (!string.IsNullOrWhiteSpace(t.HostName) && NearbyText.Name(t) != t.HostName.Trim()) parts.Add(t.HostName.Trim());
        if (t.LastSeenAgo is { } ago) parts.Add(Lang.T($"Vu il y a {Ago(ago)}", $"Seen {Ago(ago)} ago"));
        if (t.Mac is not null) parts.Add("MAC " + Mac(t.Mac));
        if (parts.Count == 0 && t.Device is not null) parts.Add(Lang.T("S'est présenté sur le réseau", "Introduced itself on the network"));
        return parts.Count == 0 ? DisplayFormat.None : string.Join(" · ", parts);
    }

    public static string Ago(TimeSpan ago) => NearbyText.Ago(ago);

    public static string Mac(System.Net.NetworkInformation.PhysicalAddress mac) => NearbyText.Mac(mac);

    /// <summary>Fabricant, « adresse aléatoire possible », ou <c>null</c> si inconnu.</summary>
    public static string? Vendor(MacVendor v) => NearbyText.Vendor(v);

    public static string Security(WifiSecurity s) => NearbyText.Security(s);

    public static string Standard(WifiStandard s, WifiBand band) => NearbyText.Standard(s, band);

    /// <summary>« 1201 Mbit/s », « 433,3 Mbit/s ».</summary>
    public static string Rate(double? mbps) => NearbyText.Rate(mbps);

    /// <summary>Modèle WPS : nom et numéro (« Archer C6 », « OfficeJet Pro 9010 ») ; <c>null</c> si absent.</summary>
    public static string? Model(WpsDeviceInfo? wps) => NearbyText.Model(wps);

    public static string Connection(WifiConnection c) => NearbyText.Connection(c);

    /// <summary>« Machine : 192.168.1.25 · Wi-Fi · Box-Salon (5 GHz) ».</summary>
    public static string Machine(RouteInfo? route, WifiScanResult? wifi)
    {
        var parts = new List<string>(3);
        if (route is not null)
        {
            parts.Add(route.SourceAddress.ToString());
            parts.Add(DisplayFormat.InterfaceLabel(route));
        }

        if (wifi?.Connection is { } c)
        {
            var connected = wifi.Networks.FirstOrDefault(n => n.IsConnected);
            var ssid = string.IsNullOrEmpty(c.Ssid) ? Lang.T("(réseau masqué)", "(hidden network)") : c.Ssid;
            parts.Add(connected is null ? ssid : $"{ssid} ({WifiChannelAnalyzer.BandName(connected.Band)})");
        }

        return parts.Count == 0 ? Lang.T("Machine : aucune route réseau", "Computer: no network route") : Lang.T("Machine : ", "Computer: ") + string.Join(" · ", parts);
    }

    public sealed record Message(string Title, string Detail);

    /// <summary>Message de la section Wi-Fi pour chaque indisponibilité ; <c>null</c> si disponible (textes du Core, lot 21).</summary>
    public static Message? Availability(WifiAvailability a) =>
        NearbyText.Availability(a) is { } m ? new Message(m.Title, m.Detail) : null;

    /// <summary>Barres d'occupation par bande (2,4 puis 5 GHz), avec une phrase par bande.</summary>
    public static IReadOnlyList<ChannelBandViewModel> ChannelBands(IReadOnlyList<WifiNetwork> networks, IReadOnlyList<ChannelOccupancy> channels)
    {
        var max = channels.Count == 0 ? 0 : channels.Max(c => c.OverlappingCount);
        var unit = MaxBarHeight / Math.Max(3, max);
        var bands = new List<ChannelBandViewModel>(2);
        foreach (var band in new[] { WifiBand.Band2_4GHz, WifiBand.Band5GHz })
        {
            var list = channels.Where(c => c.Band == band).OrderBy(c => c.Channel).ToList();
            if (list.Count == 0) continue;
            var bars = list.Select(c => new ChannelBarViewModel(
                c.Channel.ToString(DisplayFormat.Culture),
                c.OverlappingCount > 0 ? c.OverlappingCount.ToString(DisplayFormat.Culture) : "",
                c.OverlappingCount * unit,
                c.IsConnectedChannel ? NearbyBrushes.Connected
                    : c.OverlappingCount >= 3 ? NearbyBrushes.Bad
                    : c.OverlappingCount == 2 ? NearbyBrushes.Medium
                    : NearbyBrushes.BarIdle,
                c.OverlappingCount,
                c.IsConnectedChannel)).ToList();
            bands.Add(new ChannelBandViewModel(WifiChannelAnalyzer.BandName(band), BandVerdict(networks, list, band), bars));
        }

        return bands;
    }

    private static string BandVerdict(IReadOnlyList<WifiNetwork> networks, List<ChannelOccupancy> list, WifiBand band)
    {
        var connected = networks.FirstOrDefault(n => n.IsConnected && n.Band == band);
        if (connected is not null)
        {
            var own = list.Where(c => c.IsConnectedChannel).ToList();
            var others = own.Count == 0 ? 0 : Math.Max(0, own.Max(c => c.OverlappingCount) - 1);
            return others switch
            {
                0 => Lang.T($"votre canal {connected.Channel} n'est partagé avec aucun réseau",
                    $"your channel {connected.Channel} is not shared with any network"),
                1 => Lang.T($"votre canal {connected.Channel} est partagé avec 1 réseau",
                    $"your channel {connected.Channel} is shared with 1 network"),
                _ => Lang.T($"votre canal {connected.Channel} est partagé avec {others} réseaux",
                    $"your channel {connected.Channel} is shared with {others} networks"),
            };
        }

        var seen = networks.Count(n => n.Band == band);
        if (seen == 0) return Lang.T("aucun point d'accès", "no access point");
        var busiest = list.OrderByDescending(c => c.OverlappingCount)
            .ThenByDescending(c => networks.Count(n => n.Band == band && n.Channel == c.Channel))
            .First();
        var count = busiest.OverlappingCount;
        return Lang.T($"{(seen == 1 ? "1 point d'accès" : $"{seen} points d'accès")} · canal {busiest.Channel} le plus encombré ({(count == 1 ? "1 réseau" : $"{count} réseaux qui se chevauchent")})",
            $"{(seen == 1 ? "1 access point" : $"{seen} access points")} · channel {busiest.Channel} is the busiest ({(count == 1 ? "1 network" : $"{count} overlapping networks")})");
    }
}

/// <summary>Lot 26 : « Tester » depuis « Réseaux à proximité » : destination et carte à imposer (<c>null</c> = automatique).</summary>
/// <param name="Destination">Texte passé au test (zone incluse pour un lien local).</param>
/// <param name="InterfaceName">Nom de la carte (route des cibles, ou <see cref="Core.Wifi.WifiConnection.InterfaceName"/>).</param>
public sealed record NearbyTestRequest(string Destination, string? InterfaceName);
