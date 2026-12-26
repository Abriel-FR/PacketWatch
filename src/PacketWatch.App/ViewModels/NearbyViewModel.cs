using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PacketWatch.App.Settings;
using PacketWatch.Core.Discovery;
using PacketWatch.Core.Export;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Wifi;

namespace PacketWatch.App.ViewModels;

/// <summary>
/// Appareils du réseau, à l'accueil (§V2.4.1). « Tester » ouvre un onglet de test. Relevé à chaque ouverture de l'accueil,
/// annulé quand on le quitte ou à la fermeture de la fenêtre. À utiliser sur le thread UI.
/// </summary>
public sealed partial class NearbyViewModel : ObservableObject, IDisposable
{
    private readonly INearbyTargetsProvider _targetsProvider;
    private readonly Func<NearbyTestRequest, Task> _test;
    private readonly IDeviceDiscovery? _discovery;
    private readonly KnownDevicesStore _knownDevices;

    private CancellationTokenSource? _cts;
    private NearbyTargetsSnapshot? _targets;
    private IReadOnlyList<IPAddress> _currentTargets = [];
    private IPAddress? _reference;
    private DateTimeOffset _readAt;
    private bool _disposed;

    /// <param name="targetsProvider">Relevé des cibles (<see cref="NearbyDefaults.CreateTargetsProvider"/>).</param>
    /// <param name="test">Ouvre un onglet de test avec la carte correspondante (<see cref="NearbyTestRequest.InterfaceName"/>), ou revient à celui déjà ouvert.</param>
    /// <param name="discovery">Recherche discrète des appareils ; <c>null</c> : aucune.</param>
    /// <param name="knownDevices">Appareils déjà vus ; <c>null</c> → liste gardée en mémoire seulement.</param>
    public NearbyViewModel(INearbyTargetsProvider targetsProvider, Func<NearbyTestRequest, Task> test, IDeviceDiscovery? discovery = null,
        KnownDevicesStore? knownDevices = null)
    {
        _targetsProvider = targetsProvider;
        _test = test;
        _discovery = discovery;
        _knownDevices = knownDevices ?? new KnownDevicesStore(null);
    }

    /// <summary>Dernier relevé réussi (heure : <see cref="NearbyTargetsSnapshot.CapturedAt"/>), joint au rapport Excel s'il date du test ; <c>null</c> avant le premier.</summary>
    public NearbyTargetsSnapshot? LastTargets => _targets;

    // ── Cibles à tester ──────────────────────────────────────────────────

    /// <summary>Passerelle, serveurs et voisins, puis appareils déjà vus sur ce réseau (en gris) ; les repères Internet n'ont pas leur place dans une liste d'appareils (<see cref="Shortcuts"/>).</summary>
    public ObservableCollection<NearbyTargetViewModel> Targets { get; } = [];

    /// <summary>Tests en un clic : la box, puis les repères Internet.</summary>
    public ObservableCollection<NearbyShortcut> Shortcuts { get; } = [.. NearbyTargetDefaults.InternetLandmarks.Select(NearbyShortcut.Landmark)];

    [ObservableProperty] public partial bool IsLoadingTargets { get; private set; }
    /// <summary>Recherche des appareils en cours : la liste est déjà utilisable, les noms arrivent ensuite.</summary>
    [ObservableProperty] public partial bool IsDiscovering { get; private set; }
    [ObservableProperty] public partial string? TargetsStatus { get; private set; }

    /// <summary>« 5 appareils + 2 déjà vus » ; vide avant le premier relevé.</summary>
    [ObservableProperty] public partial string TargetsCountText { get; private set; } = "";

    /// <summary>La liste contient des appareils en gris (<see cref="NearbyTargetViewModel.IsRemembered"/>).</summary>
    [ObservableProperty] public partial bool HasRemembered { get; private set; }

    /// <summary>« relevé à HH:mm:ss » : heure du dernier relevé des cibles réussi ; vide avant le premier.</summary>
    [ObservableProperty] public partial string TargetsTimeText { get; private set; } = "";

    // ── Cycle de vie de l'onglet ─────────────────────────────────────────

    /// <summary>Ouverture de l'accueil : relevé des cibles, puis recherche des appareils.</summary>
    /// <param name="reference">Destination du test affiché (route à examiner) ; <c>null</c> → premier repère.</param>
    public Task ActivateAsync(IPAddress? reference)
    {
        if (_disposed) return Task.CompletedTask;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _reference = reference;
        return LoadTargetsAsync(reference, token);
    }

    /// <summary>Fermeture de l'onglet : relevé en cours annulé, liste conservée.</summary>
    public void Deactivate()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        IsLoadingTargets = false;
        IsDiscovering = false;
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
        ShowTargets(NearbyDevices.CarryOver(snapshot, _targets), []);
        ShowTime(DateTimeOffset.Now);
        if (IsDiscovering) await DiscoverDevicesAsync(snapshot, token);
    }

    private void ShowTime(DateTimeOffset at)
    {
        _readAt = at;
        TargetsTimeText = Lang.T($"relevé à {at:HH:mm:ss}", $"read at {at:HH:mm:ss}");
    }

    /// <summary>Changement de langue : reprend le dernier relevé de <paramref name="previous"/>, appareils reconnus compris.</summary>
    /// <returns>Faux si un relevé ou une recherche reste à faire.</returns>
    internal bool TakeOver(NearbyViewModel previous)
    {
        _reference = previous._reference;
        if (previous._targets is not { } targets) return false;
        ShowTargets(targets, []);
        ShowTime(previous._readAt);
        return !previous.IsLoadingTargets && !previous.IsDiscovering;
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
        if (devices.Count > 0) ShowTargets(NearbyDevices.Apply(_targets ?? snapshot, devices), [.. devices.Select(d => d.Address)]);
    }

    /// <param name="snapshot">Relevé à afficher.</param>
    /// <param name="announced">Adresses des appareils qui viennent de se présenter.</param>
    private void ShowTargets(NearbyTargetsSnapshot snapshot, IReadOnlyList<IPAddress> announced)
    {
        // Les appareils déjà vus restent hors du relevé : le rapport Excel ne montre que ce qui a été relevé.
        _targets = snapshot = NearbyDevices.ShareNames(snapshot);
        var known = _knownDevices.Add(KnownDevices.Seen(snapshot, announced));
        Targets.Clear();
        foreach (var t in snapshot.Targets.Where(t => !t.Roles.HasFlag(TargetRoles.InternetLandmark)))
            Targets.Add(new NearbyTargetViewModel(t, snapshot.Route, IsCurrentTarget(t.Address)));

        var found = Targets.Count;
        foreach (var t in KnownDevices.Missing(snapshot, known, DateTimeOffset.Now))
            Targets.Add(new NearbyTargetViewModel(t, snapshot.Route, IsCurrentTarget(t.Address), isRemembered: true));

        Shortcuts.Clear();
        if (snapshot.Targets.FirstOrDefault(t => t.Roles.HasFlag(TargetRoles.Gateway)) is { } gateway)
            Shortcuts.Add(NearbyShortcut.Gateway(gateway.Address, snapshot.Route?.InterfaceName));
        foreach (var landmark in NearbyTargetDefaults.InternetLandmarks) Shortcuts.Add(NearbyShortcut.Landmark(landmark));

        ShowCount(found);
    }

    private void ShowCount(int found)
    {
        var remembered = Targets.Count - found;
        HasRemembered = remembered > 0;
        TargetsStatus = Targets.Count == 0 ? Lang.T("Aucun appareil trouvé.", "No device found.") : null;
        TargetsCountText = DisplayFormat.Count(found) + (found > 1 ? Lang.T(" appareils", " devices") : Lang.T(" appareil", " device"))
            + (remembered > 0 ? Lang.T($" + {remembered} déjà vu{(remembered > 1 ? "s" : "")}", $" + {remembered} seen before") : "");
    }

    /// <summary>« Les oublier » : retire les appareils en gris et supprime la liste de ce poste, tous réseaux confondus.</summary>
    [RelayCommand]
    private void ForgetDevices()
    {
        _knownDevices.Clear();
        foreach (var t in Targets.Where(t => t.IsRemembered).ToArray()) Targets.Remove(t);
        ShowCount(Targets.Count);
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

    // ── Actions ──────────────────────────────────────────────────────────

    [RelayCommand]
    private Task TestTargetAsync(NearbyTargetViewModel? target)
    {
        if (target is null || _disposed) return Task.CompletedTask;
        // Carte de la route examinée (celle des cibles listées), imposée à l'onglet ouvert.
        return _test(new NearbyTestRequest(target.Destination, _targets?.Route?.InterfaceName));
    }

    /// <summary>Raccourci : box ou repère Internet.</summary>
    [RelayCommand]
    private Task TestShortcutAsync(NearbyShortcut? shortcut) =>
        shortcut is null || _disposed ? Task.CompletedTask : _test(new NearbyTestRequest(shortcut.Address, shortcut.InterfaceName));

    /// <summary>Même adresse (IPv4 mappée ramenée en IPv4, zone IPv6 comparée).</summary>
    internal static bool SameAddress(IPAddress? a, IPAddress? b)
    {
        if (a is null || b is null) return a is null && b is null;
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (b.IsIPv4MappedToIPv6) b = b.MapToIPv4();
        return a.Equals(b);
    }
}

/// <summary>Test en un clic, au-dessus de la liste des appareils.</summary>
/// <param name="Label">« Ma box », « Internet » ; vide : l'adresse seule.</param>
/// <param name="Address">Adresse à tester.</param>
/// <param name="InterfaceName">Carte à imposer ; <c>null</c> = automatique.</param>
public sealed record NearbyShortcut(string Label, string Address, string? InterfaceName)
{
    public bool HasLabel => Label.Length > 0;

    internal static NearbyShortcut Gateway(IPAddress address, string? interfaceName) =>
        new(Lang.T("Ma box", "My router"), address.ToString(), interfaceName);

    /// <summary>« Internet » nomme le premier repère ; les suivants sont côte à côte avec lui.</summary>
    internal static NearbyShortcut Landmark(IPAddress address) =>
        new(address.Equals(NearbyTargetDefaults.InternetLandmarks[0]) ? "Internet" : "", address.ToString(), null);
}

/// <summary>Une ligne de « Appareils du réseau ».</summary>
public sealed partial class NearbyTargetViewModel : ObservableObject
{
    internal NearbyTargetViewModel(NearbyTarget target, RouteInfo? route, bool isCurrent, bool isRemembered = false)
    {
        Target = target;
        IsRemembered = isRemembered;
        Address = target.Address;
        Destination = target.Address.ToString();
        var kind = target.Roles == TargetRoles.Neighbor && target.Identity is { } device ? NearbyText.Kind(device.Kind) : null;
        var isServer = (target.Roles & (TargetRoles.Dns | TargetRoles.Dhcp)) != 0;
        IsRecognized = !isRemembered && (kind is not null || isServer || target.Roles.HasFlag(TargetRoles.Gateway));
        Icon = target.Roles.HasFlag(TargetRoles.Gateway) ? DeviceKind.Router
            : target.Identity is { Kind: not DeviceKind.Unknown } known ? known.Kind
            : isServer ? DeviceKind.Nas   // dessin d'un boîtier de serveur
            : DeviceKind.Unknown;
        RoleText = kind ?? NearbyFormat.HomeRole(target.Roles, target.Address);
        NameText = NearbyText.Name(target) ?? (target.Roles == TargetRoles.Dns ? Lang.T("Serveur DNS", "DNS server") : Lang.T("Nom inconnu", "Unknown name"));
        VendorText = NearbyFormat.ModelOrVendor(target);
        IsVendorKnown = target.Identity?.Model is not null || NearbyFormat.Vendor(target.Vendor) is not null;
        SeenText = target.LastSeenAgo is { } ago ? Lang.T($"il y a {NearbyFormat.Ago(ago)}", $"{NearbyFormat.Ago(ago)} ago")
            : target.Device is not null ? Lang.T("s'est présenté", "announced")
            : DisplayFormat.None;
        MacText = target.Mac is null ? DisplayFormat.None : NearbyFormat.Mac(target.Mac);
        DetailText = (isRemembered ? Lang.T("Déjà vu sur ce réseau, pas d'échange récent avec ce poste", "Seen before on this network, no recent exchange with this computer") + Environment.NewLine : "")
            + NearbyFormat.TargetDetail(target, route) + Environment.NewLine
            + Lang.T($"Profil {target.Profile.DisplayName}", $"{target.Profile.DisplayName} profile");
        IsCurrent = isCurrent;
    }

    public NearbyTarget Target { get; }
    public IPAddress Address { get; }

    /// <summary>Texte passé au test (zone incluse pour une adresse lien-local : <c>fe80::1%12</c>).</summary>
    public string Destination { get; }

    /// <summary>Type d'appareil (« Imprimante ») s'il est connu, sinon rôle de la cible.</summary>
    public string RoleText { get; }

    /// <summary>Déjà vu sur ce réseau, absent du dernier relevé : ligne en gris.</summary>
    public bool IsRemembered { get; }

    /// <summary>L'icône dit ce qu'est l'appareil : elle est en couleur.</summary>
    public bool IsRecognized { get; }

    public DeviceKind Icon { get; }

    /// <summary>Nom de l'appareil ou nom d'hôte, sinon « Nom inconnu ».</summary>
    public string NameText { get; }

    public string VendorText { get; }

    public bool IsVendorKnown { get; }

    /// <summary>« il y a 8 s ».</summary>
    public string SeenText { get; }

    public string MacText { get; }

    /// <summary>Survol : ce que la ligne ne montre pas dans une fenêtre étroite, et le profil du test.</summary>
    public string DetailText { get; }

    /// <summary>Un onglet teste déjà cette adresse : le bouton y mène.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActionText))]
    public partial bool IsCurrent { get; set; }

    public string ActionText => IsCurrent ? Lang.T("Voir le test", "View test") : Lang.T("Tester", "Test");
}

/// <summary>Couleurs des listes (immuables : utilisables hors du thread UI et dans les tests).</summary>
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

/// <summary>Libellés de l'accueil et de l'onglet « Wi-Fi ».</summary>
internal static class NearbyFormat
{
    public static string Role(TargetRoles roles, IPAddress address) => NearbyText.Role(roles, address);

    /// <summary>« Box · DNS · DHCP » : à l'accueil, la passerelle a le même nom que sur la route.</summary>
    public static string HomeRole(TargetRoles roles, IPAddress address)
    {
        if (!roles.HasFlag(TargetRoles.Gateway)) return Role(roles, address);
        var box = Lang.T("Box", "Router") + (address.AddressFamily == AddressFamily.InterNetworkV6 && !address.IsIPv4MappedToIPv6 ? " IPv6" : "");
        var others = roles & ~TargetRoles.Gateway;
        return (others & ~TargetRoles.Neighbor) == 0 ? box : $"{box} · {Role(others, address)}";
    }

    /// <summary>Modèle annoncé par l'appareil ou lu dans son nom, sinon fabricant d'après l'adresse MAC.</summary>
    public static string ModelOrVendor(NearbyTarget t) =>
        t.Identity?.Model ?? Vendor(t.Vendor) ?? (t.Mac is not null ? Lang.T("fabricant inconnu", "unknown vendor") : DisplayFormat.None);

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
        if (t.IsKindGuessed) parts.Add(Lang.T("Type déduit du nom ou de l'adresse MAC", "Type guessed from the name or MAC address"));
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

    public sealed record Message(string Title, string Detail);

    /// <summary>Message de la section Wi-Fi pour chaque indisponibilité ; <c>null</c> si disponible (textes du Core, lot 21).</summary>
    public static Message? Availability(WifiAvailability a) =>
        NearbyText.Availability(a) is { } m ? new Message(m.Title, m.Detail) : null;
}

/// <summary>Lot 26 : « Tester » depuis l'accueil ou l'onglet « Wi-Fi » : destination et carte à imposer (<c>null</c> = automatique).</summary>
/// <param name="Destination">Texte passé au test (zone incluse pour un lien local).</param>
/// <param name="InterfaceName">Nom de la carte (route des cibles, ou <see cref="Core.Wifi.WifiConnection.InterfaceName"/>).</param>
public sealed record NearbyTestRequest(string Destination, string? InterfaceName);
