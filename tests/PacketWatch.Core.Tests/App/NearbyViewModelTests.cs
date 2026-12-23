using System.Net;
using System.Net.NetworkInformation;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Wifi;

namespace PacketWatch.Core.Tests.AppViewModels;

/// <summary>Lot 17 : appareils du réseau, à l'accueil (ViewModel, sans fenêtre).</summary>
public sealed class NearbyViewModelTests
{
    private static readonly RouteInfo Route = new(IPAddress.Parse("192.168.1.25"), "Wi-Fi", "Intel AX201", InterfaceKind.WiFi);

    private static NearbyTarget T(string ip, TargetRoles roles, string? host = null, string? mac = null, MacVendor? vendor = null,
                                  TimeSpan? ago = null, ThresholdProfile? profile = null) =>
        new(IPAddress.Parse(ip), roles, host, mac is null ? null : PhysicalAddress.Parse(mac.Replace(':', '-')),
            vendor ?? MacVendor.Unknown, ago, profile ?? ThresholdProfile.Lan);

    private static NearbyTargetsSnapshot Snapshot(params NearbyTarget[] targets) => new(DateTimeOffset.Now, Route, targets);

    private static NearbyTargetsSnapshot DefaultSnapshot() => Snapshot(
        T("192.168.1.254", TargetRoles.Gateway | TargetRoles.Dns | TargetRoles.Dhcp, "box.lan", "F4:CA:E5:11:22:30", new MacVendor("Freebox SAS", false), TimeSpan.FromSeconds(3)),
        T("192.168.1.32", TargetRoles.Neighbor, null, "A6:11:22:33:44:55", new MacVendor(null, true), TimeSpan.FromSeconds(21)),
        T("8.8.8.8", TargetRoles.InternetLandmark, "dns.google", profile: ThresholdProfile.Internet),
        T("9.9.9.9", TargetRoles.InternetLandmark | TargetRoles.Dns, profile: ThresholdProfile.Internet));

    private sealed class Harness
    {
        public FakeTargets Targets { get; } = new();
        public List<string> Tested { get; } = [];
        public NearbyViewModel Vm { get; }

        public Harness(NearbyTargetsSnapshot? snapshot = null)
        {
            Targets.Next = snapshot ?? DefaultSnapshot();
            Vm = new NearbyViewModel(Targets, d => { Tested.Add(d.Destination); return Task.CompletedTask; });
        }
    }

    private sealed class FakeTargets : INearbyTargetsProvider
    {
        public NearbyTargetsSnapshot Next { get; set; } = null!;
        public TaskCompletionSource? Gate { get; set; }
        public Exception? Throws { get; set; }
        public List<IPAddress?> References { get; } = [];
        public CancellationToken LastToken { get; private set; }

        public async Task<NearbyTargetsSnapshot> GetTargetsAsync(IPAddress? reference, CancellationToken cancellationToken)
        {
            References.Add(reference);
            LastToken = cancellationToken;
            if (Gate is { } g) await g.Task.WaitAsync(cancellationToken);
            if (Throws is { } ex) throw ex;
            return Next;
        }
    }

    // ── Cibles ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Activation_lists_targets_with_roles_names_and_details()
    {
        var h = new Harness();
        await h.Vm.ActivateAsync(IPAddress.Parse("8.8.8.8"));

        Assert.Equal([IPAddress.Parse("8.8.8.8")], h.Targets.References);
        Assert.Equal(2, h.Vm.Targets.Count);   // les repères Internet sont des raccourcis
        Assert.Equal("2 appareils", h.Vm.TargetsCountText);
        Assert.Null(h.Vm.TargetsStatus);
        Assert.False(h.Vm.IsLoadingTargets);
        Assert.StartsWith("relevé à ", h.Vm.TargetsTimeText);
        Assert.True(h.Vm.RefreshTargetsCommand.CanExecute(null));

        var gw = h.Vm.Targets[0];
        Assert.Equal("Box · DNS · DHCP", gw.RoleText);
        Assert.Equal("box.lan", gw.NameText);
        Assert.Equal("Freebox SAS", gw.VendorText);
        Assert.Equal("il y a 3 s", gw.SeenText);
        Assert.Equal("F4:CA:E5:11:22:30", gw.MacText);
        Assert.True(gw.IsRecognized);
        Assert.StartsWith("Route par défaut · Wi-Fi · Vu il y a 3 s · MAC F4:CA:E5:11:22:30", gw.DetailText, StringComparison.Ordinal);
        Assert.EndsWith("Profil LAN", gw.DetailText, StringComparison.Ordinal);

        var random = h.Vm.Targets[1];
        Assert.Equal("Téléphone ou tablette", random.RoleText);
        Assert.Equal("Nom inconnu", random.NameText);
        Assert.Equal("adresse aléatoire possible", random.VendorText);
        Assert.True(random.IsRecognized);
        Assert.Contains("Type déduit du nom ou de l'adresse MAC", random.DetailText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Shortcuts_offer_the_router_once_known_and_always_the_internet_landmarks()
    {
        var h = new Harness();
        Assert.Equal(["8.8.8.8", "1.1.1.1", "9.9.9.9"], h.Vm.Shortcuts.Select(s => s.Address));

        await h.Vm.ActivateAsync(null);
        Assert.Equal(["Ma box", "Internet", "", ""], h.Vm.Shortcuts.Select(s => s.Label));
        await h.Vm.TestShortcutCommand.ExecuteAsync(h.Vm.Shortcuts[0]);
        await h.Vm.TestShortcutCommand.ExecuteAsync(h.Vm.Shortcuts[1]);
        Assert.Equal(["192.168.1.254", "8.8.8.8"], h.Tested);
    }

    [Fact]
    public async Task Current_target_offers_its_test_and_follows_it()
    {
        var h = new Harness();
        h.Vm.SetCurrentTarget(IPAddress.Parse("192.168.1.32"));
        await h.Vm.ActivateAsync(null);

        Assert.True(h.Vm.Targets[1].IsCurrent);
        Assert.Equal("Voir le test", h.Vm.Targets[1].ActionText);
        Assert.Equal("Tester", h.Vm.Targets[0].ActionText);

        h.Vm.SetCurrentTarget(IPAddress.Parse("::ffff:192.168.1.254"));   // IPv4 mappée
        Assert.True(h.Vm.Targets[0].IsCurrent);
        Assert.False(h.Vm.Targets[1].IsCurrent);

        h.Vm.SetCurrentTarget(null);
        Assert.All(h.Vm.Targets, t => Assert.False(t.IsCurrent));
    }

    [Fact]
    public async Task Tester_runs_the_test_on_the_target()
    {
        var h = new Harness();
        await h.Vm.ActivateAsync(null);
        await h.Vm.TestTargetCommand.ExecuteAsync(h.Vm.Targets[0]);
        Assert.Equal(["192.168.1.254"], h.Tested);
    }

    [Fact]
    public async Task Link_local_target_keeps_its_zone_for_the_test()
    {
        var ll = IPAddress.Parse("fe80::1");
        ll.ScopeId = 12;
        var h = new Harness(new NearbyTargetsSnapshot(DateTimeOffset.Now, Route,
            [new NearbyTarget(ll, TargetRoles.Gateway, null, null, MacVendor.Unknown, null, ThresholdProfile.Lan)]));
        await h.Vm.ActivateAsync(null);

        Assert.Equal("Box IPv6", h.Vm.Targets[0].RoleText);
        Assert.Equal("fe80::1%12", h.Vm.Targets[0].Destination);
        await h.Vm.TestTargetCommand.ExecuteAsync(h.Vm.Targets[0]);
        Assert.Equal(["fe80::1%12"], h.Tested);
    }

    [Fact]
    public async Task Closing_the_tab_cancels_the_reading_and_ignores_its_late_result()
    {
        var h = new Harness();
        h.Targets.Gate = new TaskCompletionSource();
        var activation = h.Vm.ActivateAsync(null);

        Assert.True(h.Vm.IsLoadingTargets);
        Assert.Equal("Relevé des cibles en cours…", h.Vm.TargetsStatus);

        h.Vm.Deactivate();
        await activation;

        Assert.True(h.Targets.LastToken.IsCancellationRequested);
        Assert.False(h.Vm.IsLoadingTargets);
        Assert.Empty(h.Vm.Targets);
    }

    [Fact]
    public async Task Reopening_the_tab_refreshes_the_list()
    {
        var h = new Harness();
        await h.Vm.ActivateAsync(null);
        h.Vm.Deactivate();
        h.Targets.Next = Snapshot(T("10.0.0.1", TargetRoles.Gateway));
        await h.Vm.ActivateAsync(null);

        Assert.Single(h.Vm.Targets);
    }

    [Fact]
    public async Task Disposed_view_model_starts_nothing()
    {
        var h = new Harness();
        h.Vm.Dispose();
        await h.Vm.ActivateAsync(null);

        Assert.Empty(h.Targets.References);
    }

    [Fact]
    public async Task Provider_failure_shows_a_message_not_an_exception()
    {
        var h = new Harness();
        h.Targets.Throws = new InvalidOperationException("boom");
        await h.Vm.ActivateAsync(null);

        Assert.Empty(h.Vm.Targets);
        Assert.Equal("Relevé des cibles impossible pour le moment.", h.Vm.TargetsStatus);
    }

    // ── Libellés ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData(TargetRoles.Gateway, "192.168.1.1", "Passerelle")]
    [InlineData(TargetRoles.Gateway, "fe80::1", "Passerelle IPv6")]
    [InlineData(TargetRoles.Dns, "192.168.1.1", "DNS")]
    [InlineData(TargetRoles.Dhcp | TargetRoles.Dns, "192.168.1.1", "DNS · DHCP")]
    [InlineData(TargetRoles.Neighbor, "192.168.1.9", "Équipement voisin")]
    [InlineData(TargetRoles.InternetLandmark, "8.8.8.8", "Repère Internet")]
    [InlineData(TargetRoles.Dns | TargetRoles.InternetLandmark, "1.1.1.1", "DNS · repère")]
    public void Role_labels(TargetRoles roles, string ip, string expected) =>
        Assert.Equal(expected, NearbyFormat.Role(roles, IPAddress.Parse(ip)));

    [Theory]
    [InlineData(null, "—")]
    [InlineData(1201.0, "1201 Mbit/s")]
    [InlineData(433.3, "433,3 Mbit/s")]
    [InlineData(72.2, "72,2 Mbit/s")]
    public void Rate_format(double? mbps, string expected) => Assert.Equal(expected, NearbyFormat.Rate(mbps));

    [Theory]
    [InlineData("Archer", "C6", "Archer C6")]
    [InlineData("Livebox 6", "6", "Livebox 6")]
    [InlineData(null, "F@st 5330b", "F@st 5330b")]
    [InlineData(" ", null, null)]
    public void Model_from_wps(string? name, string? number, string? expected) =>
        Assert.Equal(expected, NearbyFormat.Model(new WpsDeviceInfo("X", name, number, null)));

    [Theory]
    [InlineData(8, "8 s")]
    [InlineData(150, "2 min")]
    [InlineData(7300, "2 h")]
    [InlineData(200000, "2 j")]
    public void Seen_ago(int seconds, string expected) => Assert.Equal(expected, NearbyFormat.Ago(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void Vendor_label()
    {
        Assert.Equal("HP Inc.", NearbyFormat.Vendor(new MacVendor("HP Inc.", false)));
        Assert.Equal("adresse aléatoire possible", NearbyFormat.Vendor(new MacVendor(null, true)));
        Assert.Null(NearbyFormat.Vendor(MacVendor.Unknown));
    }

    [Fact]
    public void Every_availability_has_a_message()
    {
        foreach (var a in Enum.GetValues<WifiAvailability>())
        {
            var m = NearbyFormat.Availability(a);
            if (a == WifiAvailability.Available) Assert.Null(m);
            else Assert.False(string.IsNullOrWhiteSpace(m?.Title));
        }
    }
}
