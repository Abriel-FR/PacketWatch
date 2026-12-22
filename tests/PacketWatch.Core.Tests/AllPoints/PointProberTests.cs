using System.Collections.Concurrent;
using System.Net;
using PacketWatch.Core.Classification;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;
using PacketWatch.Core.Tests.Lot4;
using PacketWatch.Core.Tests.NetworkPath;
using static PacketWatch.Core.Tests.Analysis.RecapFixtures;

namespace PacketWatch.Core.Tests.AllPoints;

/// <summary>Points interrogés en même temps que la destination : choix des adresses, numéros communs, silence, arrêt.</summary>
public sealed class PointProberTests
{
    private readonly PointSender _sender = new();
    private int _sent;

    private PointProber Create(string target = "192.0.2.10") =>
        new(_sender, new ProbeOptions(), SignalClassifier.Instance, IPAddress.Parse(target));

    private async Task Send(PointProber prober, int count = 1)
    {
        for (var i = 0; i < count; i++, _sent++) prober.OnSent(new ProbeResult(_sent, _sent * 200, 0, ProbeStatus.Pending));
        await prober.DrainAsync();
    }

    private static string[] Shown(PointProber prober) => [.. prober.Points.Select(p => $"{p.Role} {p.Address}")];

    [Fact]
    public async Task Router_provider_and_internet_are_listed_from_the_nearest()
    {
        await using var prober = Create();
        prober.UsePath(KnownPath());
        await Send(prober);

        Assert.Equal(["Gateway 192.168.1.254", "Operator 203.0.113.1", "Internet 1.1.1.1"], Shown(prober));
        Assert.Equal([1, 2, 0], prober.Points.Select(p => p.Hop));
        Assert.Equal(["1.1.1.1", "192.168.1.254", "203.0.113.1"], _sender.Targets.Order());
    }

    [Fact]
    public async Task Provider_is_the_first_public_address_after_the_router()
    {
        await using var prober = Create();
        prober.UsePath(KnownPath() with
        {
            Hops = [Hop(1, "192.168.1.254"), Hop(2, "10.0.0.1"), Hop(3, null, silent: true), Hop(4, "203.0.113.9"), Hop(5, "192.0.2.10", HopRole.Destination)],
        });
        await Send(prober);

        Assert.Equal("Operator 203.0.113.9", Shown(prober)[1]);
        Assert.Equal(4, prober.Points[1].Hop);
    }

    [Theory]
    [InlineData("192.168.1.254", "")]                                 // la box elle-même : aucun autre point
    [InlineData("192.168.1.20", "Gateway 192.168.1.254")]             // réseau local : Internet n'y est pour rien
    [InlineData("1.1.1.1", "Gateway 192.168.1.254")]                  // le repère est la destination
    [InlineData("2001:db8::1", "Internet 2606:4700:4700::1111")]      // la passerelle connue est en IPv4
    public async Task Useless_points_are_left_out(string target, string expected)
    {
        await using var prober = Create(target);
        prober.UseGateway([IPAddress.Parse("192.168.1.254")]);
        await Send(prober);

        Assert.Equal(expected, string.Join('|', Shown(prober)));
    }

    [Fact]
    public async Task Point_found_later_keeps_the_numbers_of_the_destination()
    {
        await using var prober = Create();
        await Send(prober, 3);
        prober.UseGateway([IPAddress.Parse("192.168.1.254")]);
        await Send(prober, 2);

        var box = prober.Points[0];
        Assert.Equal(3, box.FirstSequence);
        Assert.Equal(5, box.Results.Count);
        Assert.Equal(ProbeStatus.Pending, box.Results[2].Status);
        Assert.Equal((800, ProbeStatus.Success), (box.Results[4].OffsetMs, box.Results[4].Status));
        Assert.Equal(2, box.Statistics.Sent);
        Assert.Equal(0, box.Statistics.LossPercent);
    }

    [Fact]
    public async Task New_route_moves_the_point_without_losing_its_history()
    {
        await using var prober = Create();
        prober.UsePath(KnownPath());
        await Send(prober, 2);
        prober.UsePath(KnownPath() with { Hops = [Hop(1, "192.168.1.254"), Hop(2, "203.0.113.77")] });
        await Send(prober);

        Assert.Equal("Operator 203.0.113.77", Shown(prober)[1]);
        Assert.Equal(3, prober.Points[1].Results.Count);
    }

    [Fact]
    public async Task Point_that_never_replies_is_silent_then_counts_its_losses()
    {
        _sender.Status = ProbeStatus.Timeout;
        await using var prober = Create();
        await Send(prober);
        var internet = prober.Points[0];
        Assert.False(internet.HasReplied);
        Assert.Equal(SignalLevel.Silent, internet.Classify(internet.Results[0], SignalClassifier.Instance));

        _sender.Status = ProbeStatus.Success;
        await Send(prober);
        Assert.True(internet.HasReplied);
        Assert.Equal(SignalLevel.Lost, internet.Classify(internet.Results[0], SignalClassifier.Instance));
        Assert.Equal(50, internet.RecentLossPercent());
    }

    [Fact]
    public async Task Failing_sender_is_a_lost_ping_not_an_exception()
    {
        _sender.Throws = true;
        await using var prober = Create();
        await Send(prober);

        Assert.Equal(ProbeStatus.Error, prober.Points[0].Results[0].Status);
    }

    // ── Dans un test ─────────────────────────────────────────────────────

    private static MonitoringSession Session(FakeScheduler scheduler, FakePathTracker path, Func<IPingSender>? points)
    {
        var target = IPAddress.Parse("192.0.2.10");
        return new MonitoringSession(new SessionOptions("exemple.fr"), new SessionComponents(
            new FakeDestinationResolver { Result = ResolutionResult.Ok(target) }, new FakeRouteResolver(), SignalClassifier.Instance, scheduler,
            new FakeNetworkMonitor(), new ResultStore(), new StatisticsAccumulator(), new StabilityTracker(), TimeProvider.System, new FakePingSender(),
            _ => path, PointSenderFactory: points));
    }

    [Fact]
    public async Task Test_pings_its_points_with_the_destination_until_it_stops()
    {
        var scheduler = new FakeScheduler();
        var session = Session(scheduler, new FakePathTracker(), () => _sender);
        Assert.Empty(session.Points);
        Assert.Equal(StartError.None, await session.StartAsync());

        scheduler.Send(0);
        scheduler.Send(200);
        await session.StopAsync();

        var internet = Assert.Single(session.Points);
        Assert.Equal(TestPointRole.Internet, internet.Role);
        Assert.Equal(session.Results.Count, internet.Results.Count);
        Assert.Equal(2, internet.Statistics.Received);   // l'arrêt attend les réponses en vol

        await session.DisposeAsync();
        Assert.True(_sender.Disposed);
    }

    [Fact]
    public async Task Test_goes_on_without_points_when_their_sender_cannot_open()
    {
        var scheduler = new FakeScheduler();
        await using var session = Session(scheduler, new FakePathTracker(), () => throw new InvalidOperationException("socket"));

        Assert.Equal(StartError.None, await session.StartAsync());
        scheduler.Send(0);
        Assert.Empty(session.Points);
        Assert.Equal(1, session.Results.Count);
    }

    private sealed class PointSender : IPingSender
    {
        private readonly ConcurrentQueue<string> _targets = new();

        public IReadOnlyList<string> Targets => [.. _targets];
        public ProbeStatus Status { get; set; } = ProbeStatus.Success;
        public bool Throws { get; set; }
        public bool Disposed { get; private set; }

        public ValueTask<PingOutcome> SendAsync(IPAddress target, int timeoutMs, int packetSize, CancellationToken cancellationToken)
        {
            _targets.Enqueue(target.ToString());
            if (Throws) throw new InvalidOperationException("envoi");
            return ValueTask.FromResult(new PingOutcome(Status, (ushort)(Status == ProbeStatus.Success ? 9 : 0)));
        }

        public void Dispose() => Disposed = true;
    }
}
