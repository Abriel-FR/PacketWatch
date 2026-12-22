using PacketWatch.Core.Analysis;
using PacketWatch.Core.Classification;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Saving;

/// <summary>
/// Extrait une période d'un test, sous la forme d'un test terminé : toutes les règles de calcul s'y appliquent sans changement.
/// Les instants restent comptés depuis le début du test d'origine.
/// </summary>
internal static class SessionWindow
{
    /// <exception cref="InvalidOperationException">Test jamais démarré.</exception>
    public static SavedSession Cut(IMonitoringSession session, TimeWindow window)
    {
        ArgumentNullException.ThrowIfNull(session);
        var data = TestFile.Capture(session) ?? throw new InvalidOperationException("Aucun test démarré.");
        var pings = data.Pings.ToSamples();
        var (first, end) = Range(pings, window);
        var from = data.Info.StartedAt.AddMilliseconds(window.StartMs);
        var to = data.Info.StartedAt.AddMilliseconds(window.EndMs);

        var cut = new SavedSession(data with
        {
            Pings = SampleColumns.From(0, pings.AsSpan(first, end - first)),
            Markers = Markers(data.Markers, window, first, end - first),
            Points = [.. data.Points.Where(p => p.Samples.First <= end).Select(p => Cut(p, first, end))],
            Path = data.Path is { } path ? Cut(path, window) : null,
            Host = data.Host is { } host
                ? host with { Events = [.. host.Events.Where(e => e.Timestamp < to && e.Timestamp + (e.Duration ?? TimeSpan.Zero) >= from)] }
                : null,
        }, (session as SavedSession)?.FilePath ?? "");

        // Un point muet pendant toute la période, mais pas le reste du test, est en panne : il n'ignore pas le ping.
        foreach (var point in cut.Points)
        {
            if (session.Points.Any(p => p.Role == point.Role && p.HasReplied)) point.MarkReplied();
        }

        return cut;
    }

    /// <summary>Indices des mesures de la période, fin exclue. Les envois se suivent dans le temps.</summary>
    private static (int First, int End) Range(ProbeResult[] samples, TimeWindow window)
    {
        var first = Array.FindIndex(samples, s => s.OffsetMs >= window.StartMs);
        if (first < 0) return (samples.Length, samples.Length);
        var end = Array.FindIndex(samples, first, s => s.OffsetMs >= window.EndMs);
        return (first, end < 0 ? samples.Length : end);
    }

    private static PointData Cut(PointData point, int first, int end)
    {
        var samples = point.Samples.ToSamples();
        var from = Math.Max(point.Samples.First, first);
        return point with { Samples = SampleColumns.From(from - first, samples.AsSpan(from - point.Samples.First, end - from)) };
    }

    /// <summary>Événements de la période. Une perte du réseau qui la déborde est ramenée à ses bords.</summary>
    private static SessionMarker[] Markers(IReadOnlyList<SessionMarker> markers, TimeWindow window, int first, int count)
    {
        var result = markers.Where(m => window.Contains(m.OffsetMs)).Select(m => m with { BeforeSequence = Math.Clamp(m.BeforeSequence - first, 0, count) }).ToList();
        for (var i = 0; i < markers.Count; i++)
        {
            if (markers[i].Kind != MarkerKind.NetworkLost) continue;
            if (markers.Skip(i + 1).FirstOrDefault(m => m.Kind is MarkerKind.NetworkLost or MarkerKind.NetworkRestored) is not { Kind: MarkerKind.NetworkRestored } restored) continue;
            if (markers[i].OffsetMs >= window.EndMs || restored.OffsetMs <= window.StartMs) continue;
            if (markers[i].OffsetMs < window.StartMs) result.Insert(0, new SessionMarker(0, window.StartMs, MarkerKind.NetworkLost));
            if (restored.OffsetMs >= window.EndMs) result.Add(new SessionMarker(count, window.EndMs, MarkerKind.NetworkRestored));
        }

        return [.. result];
    }

    private static PathData Cut(PathData path, TimeWindow window)
    {
        var hops = new List<HopData>();
        foreach (var hop in path.Hops)
        {
            var samples = hop.Samples.ToSamples();
            var (first, end) = Range(samples, window);
            if (first == end) continue;
            hops.Add(new HopData(hop.Number, SampleColumns.From(hop.Samples.First + first, samples.AsSpan(first, end - first)),
                hop.Levels[first..end], hop.Responders[first..end]));
        }

        // Sans aucun relevé dans la période, la route reste affichée, sans mesure. Sinon, un équipement sans relevé n'y était pas encore.
        return new PathData(path.Snapshot with
        {
            Hops = [.. path.Snapshot.Hops.Where(h => hops.Count == 0 || hops.Exists(d => d.Number == h.Number))
                .Select(h => Recount(h, hops.Find(d => d.Number == h.Number)))],
            Findings = [],   // elles décrivent la dernière minute du test
        }, hops);
    }

    /// <summary>Mesures, adresse et silence de l'équipement pendant la période.</summary>
    private static PathHop Recount(PathHop hop, HopData? data)
    {
        if (data is null) return hop with { Statistics = StatisticsSnapshot.Empty, RecentLossPercent = 0 };
        var statistics = new StatisticsAccumulator();
        var replies = new int[hop.Responders.Count];
        var samples = data.Samples.ToSamples();
        var next = 0;
        for (var i = 0; i < samples.Length; i++)
        {
            if (samples[i].Status == ProbeStatus.Pending || data.Levels[i] - '0' == (int)SignalLevel.Silent) continue;
            var sample = samples[i] with { Sequence = next++ };   // les statistiques attendent des séquences qui partent de 0
            statistics.OnSent(sample);
            statistics.OnCompleted(sample);
            if (data.Responders[i] >= 0 && data.Responders[i] < replies.Length) replies[data.Responders[i]]++;
        }

        var snapshot = statistics.Snapshot();
        var most = replies.Length == 0 ? 0 : replies.Max();
        return hop with
        {
            Statistics = snapshot,
            RecentLossPercent = snapshot.LossPercent,
            IsSilent = snapshot.Completed == 0,
            Current = snapshot.Completed == 0 ? null : most > 0 ? hop.Responders[Array.IndexOf(replies, most)] : hop.Current,
        };
    }
}
