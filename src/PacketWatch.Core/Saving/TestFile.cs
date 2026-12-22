using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using PacketWatch.Core.Export;
using PacketWatch.Core.Export.Xlsx;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;

namespace PacketWatch.Core.Saving;

public enum TestFileError
{
    None,
    /// <summary>Fichier absent, protégé ou illisible.</summary>
    CannotRead,
    /// <summary>Contenu qui n'est pas un test, ou fichier abîmé.</summary>
    NotATest,
    /// <summary>Enregistré par une version plus récente de PacketWatch.</summary>
    NewerVersion,
}

/// <summary>Issue d'une ouverture : <c>Session</c> est présente si <c>Error</c> vaut <see cref="TestFileError.None"/>.</summary>
public sealed record TestFileReading(SavedSession? Session, TestFileError Error);

/// <summary>
/// Test enregistré dans un fichier <c>.pwtest</c> (JSON compressé en gzip), rouvert avec sa grille, ses points, son chemin et ses
/// événements. Aucune méthode ne lève d'exception pour un problème de fichier.
/// </summary>
public static class TestFile
{
    public const string Extension = ".pwtest";

    internal const string Format = "PacketWatch test";
    internal const int Version = 1;

    public static bool HasExtension(string path) => path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Même nom que les exports : <c>PacketWatch_8.8.8.8_20261222-1402.pwtest</c>.</summary>
    public static string SuggestFileName(SessionInfo info) =>
        Path.ChangeExtension(new CsvExporter().SuggestFileName(info), Extension);

    /// <summary>
    /// Enregistre le test à cet instant ; il peut continuer pendant l'écriture. Les derniers pings encore sans réponse sont omis.
    /// Un fichier existant n'est remplacé qu'une fois le nouveau complet.
    /// </summary>
    public static ExportResult Write(IMonitoringSession session, string path)
    {
        ArgumentNullException.ThrowIfNull(session);
        try
        {
            if (Capture(session) is not { Pings.Statuses.Length: > 0 } data) return new ExportResult(ExportError.NothingToExport, [], 0);

            var final = Path.GetFullPath(path);
            var temp = XlsxFile.TempPath(final);
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var gzip = new GZipStream(file, CompressionLevel.Optimal))
                {
                    JsonSerializer.Serialize(gzip, data, TestFileJson.Options);
                }

                File.Move(temp, final, overwrite: true);
            }
            finally
            {
                TryDelete(temp);
            }

            return new ExportResult(ExportError.None, [final], data.Pings.Statuses.Length);
        }
        catch (Exception ex)
        {
            return ExportFailures.From(ex);
        }
    }

    public static TestFileReading Read(string path)
    {
        try
        {
            var header = Deserialize<TestFileHeader>(path);
            if (header.Format != Format) return new TestFileReading(null, TestFileError.NotATest);
            if (header.Version > Version) return new TestFileReading(null, TestFileError.NewerVersion);
            return new TestFileReading(new SavedSession(Deserialize<TestFileData>(path), path), TestFileError.None);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("PacketWatch : ouverture d'un test : {0}", ex);
            return new TestFileReading(null, ex is IOException or UnauthorizedAccessException ? TestFileError.CannotRead : TestFileError.NotATest);
        }
    }

    private static T Deserialize<T>(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        return JsonSerializer.Deserialize<T>(gzip, TestFileJson.Options) ?? throw new InvalidDataException("Fichier vide.");
    }

    // ------------------------------------------------------------------ Instantané

    internal static TestFileData? Capture(IMonitoringSession session)
    {
        if (session.Info is not { } info) return null;

        var path = session.Path is { } tracker ? CapturePath(tracker, session.Options.Path.MaxHops) : null;
        var points = session.Points;
        var count = SettledCount(session, points);
        return new TestFileData(Format, Version, DateTimeOffset.Now, session.Options, info,
            SampleColumns.From(0, Read(session.Results, 0, count)),
            [.. session.GetMarkers().Select(m => m with { BeforeSequence = Math.Min(m.BeforeSequence, count) })],
            [.. points.Where(p => p.FirstSequence < count).Select(p =>
                new PointData(p.Role, p.Address, p.Profile, p.Hop, SampleColumns.From(p.FirstSequence, Read(p.Results, p.FirstSequence, count))))],
            path,
            session.Host is { } host
                ? new HostData(host.InterfaceId, (host as Host.IHostInitialSnapshot)?.Initial, host.Current, host.GetEvents(DateTimeOffset.MinValue))
                : null);
    }

    /// <summary>Pings à garder : ceux d'avant le premier encore en vol, vers la destination ou un autre point.</summary>
    private static int SettledCount(IMonitoringSession session, IReadOnlyList<TestPoint> points)
    {
        var count = points.Aggregate(session.Results.Count, (n, p) => Math.Min(n, p.Results.Count));
        for (var i = Math.Max(0, count - session.Options.Probe.MaxInFlight - 1); i < count; i++)
        {
            if (session.Results[i].Status == ProbeStatus.Pending
                || points.Any(p => i >= p.FirstSequence && p.Results[i].Status == ProbeStatus.Pending)) return i;
        }

        return count;
    }

    private static ProbeResult[] Read(Statistics.IResultStore results, int first, int end)
    {
        var samples = new ProbeResult[end - first];
        results.CopyTo(first, samples);
        return samples;
    }

    private static PathData CapturePath(IPathTracker tracker, int maxHops)
    {
        var snapshot = tracker.Snapshot();
        var hops = new List<HopData>();
        for (var number = 1; number <= Math.Max(maxHops, snapshot.Hops.Count); number++)
        {
            if (tracker.GetSamples(number) is not { } store) continue;
            var count = Math.Min(store.EndRound, snapshot.Rounds) - store.FirstRound;   // un tour en cours est exclu
            if (count <= 0) continue;

            var samples = new HopSample[count];
            store.CopyTo(store.FirstRound, samples);
            hops.Add(new HopData(number,
                SampleColumns.From(store.FirstRound, Array.ConvertAll(samples, s => new ProbeResult(s.Round, s.OffsetMs, s.RttMs, s.Status))),
                string.Concat(samples.Select(s => (char)('0' + (int)s.Level))),
                Array.ConvertAll(samples, s => s.ResponderIndex == HopSample.NoResponder ? -1 : s.ResponderIndex)));
        }

        return new PathData(snapshot, hops);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);   // sans effet si le fichier a été renommé
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("PacketWatch : temporaire non supprimé {0} : {1}", path, ex.Message);
        }
    }
}
