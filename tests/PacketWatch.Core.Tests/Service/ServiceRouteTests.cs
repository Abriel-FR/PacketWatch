using System.Net;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Localization;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Service;
using PacketWatch.Core.Statistics;
using static PacketWatch.Core.Tests.Analysis.RecapFixtures;

namespace PacketWatch.Core.Tests.Service;

/// <summary>Où une connexion s'arrête, comparée à la route du ping ; piste d'une route de retour différente.</summary>
public class ServiceRouteTests
{
    private static readonly IPAddress Server = IPAddress.Parse("10.20.4.15");
    private static readonly string[] Routers = ["10.10.1.1", "10.0.0.2", "10.0.8.1"];

    /// <summary>Passerelle, 2 relais, serveur ; <paramref name="silent"/> : numéro d'un équipement muet au ping.</summary>
    private static PathSnapshot Path(bool reached = true, int silent = 0)
    {
        var hops = Routers.Select((ip, i) => Hop(i + 1, i + 1 == silent ? null : ip, i == 0 ? HopRole.Gateway : HopRole.PrivateNetwork, silent: i + 1 == silent)).ToList();
        if (reached) hops.Add(Hop(4, "10.20.4.15", HopRole.Destination));
        return PathSnapshot.Empty with { State = PathState.Tracking, Target = Server, Hops = hops, DestinationReached = reached };
    }

    /// <summary>Une lettre par essai : r routeur, x refus (RST), n rien, o ouvert.</summary>
    private static TcpProbeReply[] Replies(string pattern) => [.. pattern.Select((c, i) => c switch
    {
        'r' => new TcpProbeReply(TcpProbeKind.Router, IPAddress.Parse(Routers[i])),
        'x' => new TcpProbeReply(TcpProbeKind.Refused),
        'o' => new TcpProbeReply(TcpProbeKind.Open),
        _ => default,
    })];

    [Theory]
    [InlineData("rrnn", ServiceRouteVerdict.LostOnTheWay, 2, "10.0.0.2", "10.0.8.1")]
    [InlineData("rnnn", ServiceRouteVerdict.LostOnTheWay, 1, "10.10.1.1", "10.0.0.2")]
    [InlineData("nrnn", ServiceRouteVerdict.LostOnTheWay, 2, "10.0.0.2", "10.0.8.1")]
    [InlineData("rrrn", ServiceRouteVerdict.LostBeforeServer, 3, "10.0.8.1", "10.20.4.15")]
    [InlineData("rrrx", ServiceRouteVerdict.RefusedAtServer, 3, "10.0.8.1", "10.20.4.15")]
    [InlineData("rrxx", ServiceRouteVerdict.RefusedOnTheWay, 2, "10.0.0.2", "10.0.8.1")]
    [InlineData("nnxx", ServiceRouteVerdict.RefusedOnTheWay, 2, "10.0.0.2", "10.0.8.1")]   // réponses cachées : la distance du refus suffit
    [InlineData("nnnx", ServiceRouteVerdict.RefusedAtServer, 3, "10.0.8.1", "10.20.4.15")]
    [InlineData("xxxx", ServiceRouteVerdict.RefusedOnTheWay, 0, null, "10.10.1.1")]
    [InlineData("nnnn", ServiceRouteVerdict.Unlocated, 0, null, "10.10.1.1")]
    public void Block_is_located_on_the_ping_route(string pattern, ServiceRouteVerdict verdict, int lastHop, string? last, string? next)
    {
        var route = ServiceRoute.Analyze(1433, Path(), pattern.Contains('x'), Replies(pattern))!;

        Assert.Equal((verdict, lastHop), (route.Verdict, route.LastHop));
        Assert.Equal(last, route.Last?.ToString());
        Assert.Equal(next, route.Next?.ToString());
        Assert.Equal(verdict == ServiceRouteVerdict.Unlocated, route.AreRepliesHidden);
        Assert.Null(route.RefusedBy);
    }

    [Fact]
    public void Signed_refusal_names_the_device()
    {
        // Le pare-feu laisse d'abord expirer la durée de vie, puis signe son refus à l'essai suivant.
        var firewall = new TcpProbeReply(TcpProbeKind.Rejected, IPAddress.Parse("10.0.0.2"));
        var route = ServiceRoute.Analyze(1521, Path(), false, [.. Replies("rr"), firewall, firewall])!;
        Assert.Equal((ServiceRouteVerdict.RefusedOnTheWay, 2), (route.Verdict, route.LastHop));
        Assert.Equal("10.0.0.2", route.RefusedBy?.ToString());

        var server = new TcpProbeReply(TcpProbeKind.Rejected, Server);
        Assert.Equal(ServiceRouteVerdict.RefusedAtServer, ServiceRoute.Analyze(1521, Path(), false, [.. Replies("rrr"), server])!.Verdict);
    }

    [Fact]
    public void Silent_device_is_not_blamed()
    {
        Assert.Equal(ServiceRouteVerdict.LostBeforeServer, ServiceRoute.Analyze(1433, Path(silent: 3), false, Replies("rrnn"))!.Verdict);
        var route = ServiceRoute.Analyze(1433, Path(silent: 2), false, Replies("rnnn"))!;
        Assert.Equal((ServiceRouteVerdict.LostOnTheWay, 1, "10.0.8.1"), (route.Verdict, route.LastHop, route.Next?.ToString()));
    }

    [Fact]
    public void Server_that_ignores_pings()
    {
        var lost = ServiceRoute.Analyze(1433, Path(reached: false), false, Replies("rrr"))!;
        Assert.Equal((ServiceRouteVerdict.LostOnTheWay, 3, false), (lost.Verdict, lost.LastHop, lost.IsPingReached));
        Assert.Equal(ServiceRouteVerdict.RefusedAtServer, ServiceRoute.Analyze(1433, Path(reached: false), true, Replies("rrr"))!.Verdict);
    }

    [Fact]
    public void Server_on_the_local_network_has_no_router_to_blame()
    {
        var path = Path() with { Hops = [Hop(1, "10.20.4.15", HopRole.Destination)] };
        var route = ServiceRoute.Analyze(1433, path, false, Replies("n"))!;
        Assert.Equal(ServiceRouteVerdict.LostBeforeServer, route.Verdict);
        using var _ = Lang.Scope(UiLanguage.French);
        Assert.StartsWith("Aucun routeur entre ce poste et le serveur", ServiceRouteText.Detail(route, false), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("rrro", false)]
    [InlineData("rrrn", true)]   // refus à l'étape « Port », silence ensuite
    public void Contradictory_probes_give_no_conclusion(string pattern, bool isRefused) =>
        Assert.Null(ServiceRoute.Analyze(1433, Path(), isRefused, Replies(pattern)));

    // ── Essais ───────────────────────────────────────────────────────────

    private sealed class FakeProbe(string pattern) : ITcpHopProbe
    {
        public List<(int Ttl, IPAddress? Source)> Sent { get; } = [];
        public bool IsSupported { get; init; } = true;

        public Task<TcpProbeReply> SendAsync(IPEndPoint target, int ttl, IPAddress? source, CancellationToken cancellationToken)
        {
            Sent.Add((ttl, source));
            return Task.FromResult(Replies(pattern)[ttl - 1]);
        }
    }

    private static ServiceStepResult Port(ServiceIssue issue) =>
        new(ServiceStep.Port, issue == ServiceIssue.None ? ServiceStepStatus.Ok : ServiceStepStatus.Failed, issue);

    [Fact]
    public async Task One_probe_per_device_and_only_when_the_port_is_blocked()
    {
        var probe = new FakeProbe("rrnn");
        var tracer = new ServiceRouteTracer(probe);
        var source = IPAddress.Parse("10.10.1.50");
        var target = new IPEndPoint(Server, 1433);

        Assert.Equal(ServiceRouteVerdict.Passes, (await tracer.TraceAsync(target, source, Port(ServiceIssue.None), Path(), default))!.Verdict);
        Assert.Null(await tracer.TraceAsync(target, source, Port(ServiceIssue.BlockedLocally), Path(), default));
        Assert.Null(await tracer.TraceAsync(target, source, Port(ServiceIssue.PortTimeout), PathSnapshot.Empty, default));
        Assert.Empty(probe.Sent);

        Assert.Equal(ServiceRouteVerdict.LostOnTheWay, (await tracer.TraceAsync(target, source, Port(ServiceIssue.PortTimeout), Path(), default))!.Verdict);
        Assert.Equal([(1, source), (2, source), (3, source), (4, source)], probe.Sent);
        Assert.Null(await new ServiceRouteTracer(new FakeProbe("rrnn") { IsSupported = false }).TraceAsync(target, null, Port(ServiceIssue.PortTimeout), Path(), default));
    }

    [Theory]
    [InlineData(2, 11, 0, "Router", "10.0.0.2")]
    [InlineData(2, 3, 13, "Rejected", "10.0.0.2")]
    [InlineData(2, 5, 0, "None", null)]
    [InlineData(23, 3, 0, "Router", "2001:db8::1")]
    [InlineData(23, 1, 1, "Rejected", "2001:db8::1")]
    [InlineData(0, 0, 0, "None", null)]
    public void Windows_error_information_is_read(ushort family, byte type, byte code, string kind, string? from)
    {
        var info = new byte[36];
        BitConverter.TryWriteBytes(info, family);
        IPAddress.Parse("10.0.0.2").GetAddressBytes().CopyTo(info, 4);
        if (family == 23) IPAddress.Parse("2001:db8::1").GetAddressBytes().CopyTo(info, 8);
        (info[32], info[33]) = (type, code);

        var reply = TcpHopProbe.Parse(info);
        Assert.Equal((kind, from), (reply.Kind.ToString(), reply.From?.ToString()));
    }

    [Fact]
    public void Firewall_rule_only_lets_in_two_router_messages()
    {
        var arguments = RouterReplyPermission.Arguments;
        Assert.Contains("protocol=icmpv4:11,any", arguments, StringComparison.Ordinal);
        Assert.Contains("protocol=icmpv4:3,any", arguments, StringComparison.Ordinal);
        Assert.Equal(2, arguments.Split("add rule").Length - 1);
        Assert.Equal(3, arguments.Split($"name=\"{RouterReplyPermission.RuleName}\" ").Length - 1);
    }

    // ── Textes et ligne du port ──────────────────────────────────────────

    [Theory]
    [InlineData("rrnn", "départ du flux|laisse passer|dernier à répondre|rien reçu|aucune réponse", "Bloqué vers 10.0.0.2")]
    [InlineData("rrrn", "départ du flux|laisse passer|laisse passer|dernier à répondre|aucune réponse", "Bloqué devant le serveur")]
    [InlineData("rrxx", "départ du flux|laisse passer|refus juste après|pas atteint|pas atteinte", "Refusé vers 10.0.0.2")]
    [InlineData("rrrx", "départ du flux|laisse passer|laisse passer|laisse passer|connexion refusée", "Refusé au niveau du serveur")]
    [InlineData("nnnn", "départ du flux|réponse non lue|réponse non lue|réponse non lue|aucune réponse", "Bloqué, endroit inconnu")]
    public void Lane_follows_the_points_of_the_ping_route(string pattern, string texts, string verdict)
    {
        using var _ = Lang.Scope(UiLanguage.French);
        var route = ServiceRoute.Analyze(1433, Path(), pattern.Contains('x'), Replies(pattern))!;
        var points = RouteViewModel.Build(new RouteInput(Info, StatisticsSnapshot.Empty) { Path = Path() }, 7);
        var lane = ServiceLaneViewModel.Build(route, points);

        Assert.Equal(texts, string.Join('|', lane.Select(p => p.Text)));
        Assert.Equal(route.StopsAfterLast ? 1 : 0, lane.Count(p => p.IsCut));
        Assert.Equal(verdict, ServiceRouteText.Verdict(route));
        if (route.StopsAfterLast) Assert.Equal(route.LastHop, lane.ToList().FindIndex(p => p.IsCut));
    }

    [Fact]
    public void Lane_keeps_the_groups_of_a_long_route()
    {
        var points = RouteViewModel.Build(new RouteInput(Info, StatisticsSnapshot.Empty) { Path = Path() }, 3);
        Assert.Equal(3, points.Count);
        var lane = ServiceLaneViewModel.Build(ServiceRoute.Analyze(1433, Path(), false, Replies("rrnn"))!, points);
        Assert.Equal([false, true, false], lane.Select(p => p.IsCut));
        Assert.Equal(Lang.T("s'arrête ici", "stops here"), lane[1].Text);
    }

    [Fact]
    public void Advice_names_both_sides_of_the_block()
    {
        using var _ = Lang.Scope(UiLanguage.French);
        var route = ServiceRoute.Analyze(1433, Path(), false, Replies("rrnn"))!;
        Assert.Equal("Le flux se perd à partir de 10.0.0.2", ServiceRouteText.Title(route));
        Assert.Equal("Le ping passe, le port 1433 non : un pare-feu ou une règle de microsegmentation filtre probablement ce port. Cherchez sur 10.0.0.2 ou juste après, avant 10.0.8.1.",
            ServiceRouteText.Detail(route, false));
        Assert.Equal(["répond", "répond", "rien reçu", "rien reçu"], Path().Hops.Select(h => ServiceRouteText.Cell(route, h)));
        Assert.Equal([false, false, true, false], Path().Hops.Select(h => PortHopRow.From(h, route).IsCut));

        var hidden = ServiceRoute.Analyze(1433, Path(), false, Replies("nnnn"))!;
        Assert.Contains("pare-feu Windows", ServiceRouteText.Detail(hidden, true), StringComparison.Ordinal);
        Assert.DoesNotContain("pare-feu Windows", ServiceRouteText.Detail(hidden, false), StringComparison.Ordinal);
    }

    // ── Route de retour ──────────────────────────────────────────────────

    [Theory]
    [InlineData(61, 3, false)]
    [InlineData(59, 5, false)]
    [InlineData(52, 12, true)]
    [InlineData(116, 12, true)]
    [InlineData(243, 12, true)]
    public void Remaining_lifetime_gives_the_routers_of_the_return(int ttl, int routers, bool isDifferent)
    {
        var route = ReturnRoute.From(Path() with { ReplyTtl = ttl })!;
        Assert.Equal(new ReturnRoute(3, routers), route);
        Assert.Equal(isDifferent, route.IsProbablyDifferent);
    }

    [Fact]
    public void Return_route_is_only_a_lead()
    {
        using var _ = Lang.Scope(UiLanguage.French);
        Assert.Equal("Le retour semble traverser 12 routeurs, contre 3 à l'aller. Cet écart laisse supposer que les réponses empruntent une autre route. C'est une piste, pas une preuve.",
            ServiceRouteText.ReturnDetail(new ReturnRoute(3, 12)));
        Assert.Null(ReturnRoute.From(Path()));
        Assert.Null(ReturnRoute.From(Path(reached: false) with { ReplyTtl = 52 }));
        Assert.Null(ReturnRoute.From(null));
    }

    [Fact]
    public void Reply_lifetime_is_kept_only_when_it_is_stable()
    {
        var model = new PathModel(Server, new PathOptions(), SignalClassifier.Instance);
        var offset = 0;
        TtlPingOutcome[] Round(int ttl) =>
        [
            new(ProbeStatus.Success, IPAddress.Parse("10.10.1.1"), false, 1),
            new(ProbeStatus.Success, Server, true, 5) { ReplyTtl = ttl },
        ];
        int? Kept() => model.Snapshot(PathState.Tracking, null).ReplyTtl;

        model.ApplyDiscovery(Round(52), 0);
        for (var i = 1; i < PathModel.StableReplyTtl; i++) model.ApplyRound(Round(52), offset += 1000);
        Assert.Null(Kept());
        model.ApplyRound(Round(52), offset += 1000);
        Assert.Equal(52, Kept());
        model.ApplyRound(Round(61), offset += 1000);
        Assert.Null(Kept());
    }
}
