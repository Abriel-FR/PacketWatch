using System.Net;
using PacketWatch.Core.Classification;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Tests.Analysis;

/// <summary>Mesures fabriquées : pings toutes les 200 ms, chemin relevé une fois par seconde.</summary>
internal static class RecapFixtures
{
    public static readonly DateTimeOffset T0 = new(2026, 12, 22, 14, 5, 0, TimeSpan.FromHours(1));

    public static SessionInfo Info { get; } = new("exemple.fr", IPAddress.Parse("192.0.2.10"), ThresholdProfile.Internet, T0,
        new RouteInfo(IPAddress.Parse("192.168.1.50"), "Ethernet", "Realtek", InterfaceKind.Ethernet));

    /// <summary>« . » réponse, « x » perdu, « L » réponse lente, « n » pas de réseau, « ? » en vol.</summary>
    public static ResultStore Pings(string pattern)
    {
        var store = new ResultStore();
        for (var i = 0; i < pattern.Length; i++)
        {
            store.Append(new ProbeResult(i, i * 200, 0, ProbeStatus.Pending));
            var (rtt, status) = pattern[i] switch
            {
                '.' => (12, ProbeStatus.Success),
                'L' => (400, ProbeStatus.Success),
                'n' => (0, ProbeStatus.NetworkUnavailable),
                'x' => (0, ProbeStatus.Timeout),
                _ => (0, ProbeStatus.Pending),
            };
            if (status != ProbeStatus.Pending) store.Complete(new ProbeResult(i, i * 200, (ushort)rtt, status));
        }

        return store;
    }

    /// <summary>Box, opérateur et Internet, avec les mêmes symboles que <see cref="Pings"/>.</summary>
    public static TestPoint[] Points(string box, string provider, string internet) =>
    [
        Point(TestPointRole.Gateway, "192.168.1.254", box, hop: 1),
        Point(TestPointRole.Operator, "203.0.113.1", provider, hop: 2),
        Point(TestPointRole.Internet, "1.1.1.1", internet),
    ];

    public static TestPoint Point(TestPointRole role, string address, string pattern, int hop = 0, int firstSequence = 0)
    {
        var point = new TestPoint(role, IPAddress.Parse(address), role == TestPointRole.Gateway ? ThresholdProfile.Lan : ThresholdProfile.Internet,
            hop, firstSequence);
        var pings = Pings(pattern);
        for (var i = firstSequence; i < pings.Count; i++)
        {
            point.OnSent(pings[i] with { RttMs = 0, Status = ProbeStatus.Pending });
            if (pings[i].Status != ProbeStatus.Pending) point.OnCompleted(pings[i]);
        }

        return point;
    }

    public static IReadOnlyList<SignalEpisodeResult> Episodes(string pattern)
    {
        var episodes = new Core.Analysis.SignalEpisodes();
        var store = Pings(pattern);
        episodes.Reset(store);
        episodes.Update(store.Count, ThresholdProfile.Internet);
        return [.. episodes.Closed.Select(e => new SignalEpisodeResult(e, true)), .. episodes.Open.Select(e => new SignalEpisodeResult(e, false))];
    }

    public sealed record SignalEpisodeResult(Core.Analysis.SignalEpisode Episode, bool IsClosed);

    public static PathHop Hop(int number, string? address, HopRole role = HopRole.None, double rtt = 5, double recentLoss = 0, bool silent = false)
    {
        HopResponder[] responders = address is null ? [] : [new HopResponder(IPAddress.Parse(address), null, null, 60, 59)];
        var statistics = silent ? StatisticsSnapshot.Empty : new StatisticsSnapshot(60, 60, 0, 1, rtt, 20, 0, null);
        return new PathHop(number, responders, silent ? null : responders.FirstOrDefault(), role,
            role is HopRole.Gateway or HopRole.PrivateNetwork ? ThresholdProfile.Lan : ThresholdProfile.Internet,
            silent, false, statistics, recentLoss);
    }

    /// <summary>Box, opérateur, relais, destination.</summary>
    public static PathSnapshot KnownPath(params PathFinding[] findings) => new(PathState.Tracking, Info.TargetAddress,
        [
            Hop(1, "192.168.1.254", HopRole.Gateway, rtt: 2),
            Hop(2, "203.0.113.1", rtt: 6),
            Hop(3, "198.51.100.68", rtt: 9),
            Hop(4, "192.0.2.10", HopRole.Destination, rtt: 11),
        ], 60, true, 0, 0, findings);

    /// <summary>Un relevé par seconde et par équipement : « . » réponse, « x » perdu.</summary>
    public static Func<int, IHopSampleStore?> Rounds(params string[] hops)
    {
        var stores = hops.Select(pattern =>
        {
            var store = new HopSampleStore(0);
            for (var round = 0; round < pattern.Length; round++)
            {
                store.Append(pattern[round] == '.'
                    ? new HopSample(round, round * 1000, 5, ProbeStatus.Success, SignalLevel.Good, 0)
                    : new HopSample(round, round * 1000, 0, ProbeStatus.Timeout, SignalLevel.Lost, HopSample.NoResponder));
            }

            return store;
        }).ToArray();
        return hop => hop <= stores.Length ? stores[hop - 1] : null;
    }
}
