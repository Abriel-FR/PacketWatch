using System.Net;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;

namespace PacketWatch.Core.Tests.Nearby;

/// <summary>État de la connexion à l'accueil : conclusion du contrôle et texte affiché. Aucun accès au réseau.</summary>
public sealed class ConnectionCheckTests
{
    private static readonly IPAddress Box = IPAddress.Parse("192.168.1.254");
    private static readonly IPAddress Internet = IPAddress.Parse("1.1.1.1");
    private static readonly IPAddress InternetV6 = IPAddress.Parse("2606:4700:4700::1111");
    private static readonly RouteInfo Route = new(IPAddress.Parse("192.168.1.25"), "Ethernet", null, InterfaceKind.Ethernet);

    private sealed class Routes(params IPAddress[] reachable) : IRouteResolver
    {
        public RouteInfo? Resolve(IPAddress destination) => reachable.Contains(destination) ? Route : null;
    }

    /// <summary>Latence par adresse ; <c>null</c> ou absente : muette. <paramref name="lost"/> : premiers pings perdus vers Internet.</summary>
    private sealed class Pings(Dictionary<IPAddress, ushort> replies, int lost = 0) : IPingSender
    {
        private int _toInternet;

        public ValueTask<PingOutcome> SendAsync(IPAddress target, int timeoutMs, int packetSize, CancellationToken cancellationToken)
        {
            var isLost = target.Equals(Internet) && Interlocked.Increment(ref _toInternet) <= lost;
            return new(!isLost && replies.TryGetValue(target, out var rtt) ? new PingOutcome(ProbeStatus.Success, rtt) : new PingOutcome(ProbeStatus.Timeout, 0));
        }

        public void Dispose() { }
    }

    private static Task<ConnectionReport> Check(Dictionary<IPAddress, ushort> replies, IPAddress[]? routes = null, bool hasNetwork = true,
        bool tcp = false, int lost = 0, IPAddress[]? gateways = null) =>
        new ConnectionChecker(new Routes(routes ?? [Internet]), new Pings(replies, lost), _ => new ConnectionCard(gateways ?? [Box], 1_000_000_000),
            () => hasNetwork, (_, _) => Task.FromResult(tcp), 0).CheckAsync(CancellationToken.None);

    [Fact]
    public async Task Everything_responds()
    {
        var report = await Check(new() { [Box] = 1, [Internet] = 9 });

        Assert.Equal(ConnectionVerdict.Good, report.Verdict);
        Assert.Equal((5, 5, 9.0), (report.Internet.Sent, report.Internet.Received, report.Internet.AvgRttMs));
        var (title, _, tone) = ConnectionViewModel.Describe(report);
        Assert.Equal(("Tout va bien", RouteTone.Good), (title, tone));
    }

    [Fact]
    public async Task Lost_pings_make_the_connection_uneven()
    {
        var report = await Check(new() { [Box] = 1, [Internet] = 9 }, lost: 2);
        Assert.Equal(ConnectionVerdict.Unstable, report.Verdict);
        Assert.StartsWith("2 pings perdus sur 5 vers Internet.", ConnectionViewModel.Describe(report).Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, false, false, ConnectionVerdict.NoInternet, RouteTone.Lost)]
    [InlineData(false, false, false, ConnectionVerdict.GatewaySilent, RouteTone.Lost)]
    [InlineData(false, true, false, ConnectionVerdict.Good, RouteTone.Good)]    // box muette au ping : pas une panne
    [InlineData(true, false, true, ConnectionVerdict.Good, RouteTone.Good)]     // ping bloqué vers Internet, port 443 joignable
    public async Task Silent_points(bool box, bool internet, bool tcp, ConnectionVerdict verdict, RouteTone tone)
    {
        Dictionary<IPAddress, ushort> replies = [];
        if (box) replies[Box] = 1;
        if (internet) replies[Internet] = 9;
        var report = await Check(replies, tcp: tcp);

        Assert.Equal(verdict, report.Verdict);
        Assert.Equal(tone, ConnectionViewModel.Describe(report).Tone);
    }

    [Theory]
    [InlineData(true, ConnectionVerdict.NoRoute)]
    [InlineData(false, ConnectionVerdict.Disconnected)]
    public async Task Without_a_route_nothing_is_sent(bool hasNetwork, ConnectionVerdict verdict)
    {
        var report = await Check([], routes: [], hasNetwork: hasNetwork);
        Assert.Equal(verdict, report.Verdict);
        Assert.Equal(0, report.Internet.Sent);
    }

    [Fact]
    public async Task Ipv6_only_network_uses_the_ipv6_landmark_and_gateway()
    {
        var gateway = IPAddress.Parse("fe80::1");
        var report = await Check(new() { [gateway] = 1, [InternetV6] = 9 }, routes: [InternetV6], gateways: [Box, gateway]);
        Assert.Equal((ConnectionVerdict.Good, gateway, InternetV6), (report.Verdict, report.Gateway.Address, report.Internet.Address));
    }

    // ── Affichage ────────────────────────────────────────────────────────

    private sealed class Checker : IConnectionChecker
    {
        public TaskCompletionSource<ConnectionReport> Answer { get; set; } = new();
        public Task<ConnectionReport> CheckAsync(CancellationToken cancellationToken) => Answer.Task.WaitAsync(cancellationToken);
    }

    [Theory]
    [InlineData(UiLanguage.French, "Ethernet, 1 Gb/s", "9,0 ms, perte 0 %", "Vérifié à ")]
    [InlineData(UiLanguage.English, "Ethernet, 1 Gb/s", "9.0 ms, loss 0%", "Checked at ")]
    public async Task Strip_shows_the_three_points(UiLanguage language, string card, string internet, string time)
    {
        using var _ = Lang.Scope(language);
        var checker = new Checker();
        var vm = new ConnectionViewModel(checker);
        var check = vm.CheckAsync();
        Assert.True(vm.IsChecking);
        Assert.False(vm.CheckCommand.CanExecute(null));

        checker.Answer.SetResult(await Check(new() { [Box] = 1, [Internet] = 9 }));
        await check;

        Assert.False(vm.IsChecking);
        Assert.Equal(["192.168.1.25", "192.168.1.254", "1.1.1.1"], vm.Points.Select(p => p.Address));
        Assert.Equal(card, vm.Points[0].Detail);
        Assert.Equal(internet, vm.Points[2].Detail);
        Assert.StartsWith(time, vm.TimeText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Leaving_the_home_page_abandons_the_check_and_an_error_never_escapes()
    {
        var checker = new Checker();
        var vm = new ConnectionViewModel(checker);
        var check = vm.CheckAsync();
        vm.Cancel();
        await check;
        Assert.Equal(("Vérification…", ""), (vm.Title, vm.TimeText));
        Assert.True(vm.CheckCommand.CanExecute(null));

        checker.Answer.SetException(new InvalidOperationException("panne simulée"));
        await vm.CheckAsync();
        Assert.Equal("Contrôle impossible", vm.Title);
    }

    [Fact]
    public void Without_a_checker_the_strip_is_hidden() => Assert.False(new ConnectionViewModel(null).IsAvailable);
}
