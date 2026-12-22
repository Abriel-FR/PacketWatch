using CommunityToolkit.Mvvm.ComponentModel;
using PacketWatch.Core.Analysis;
using PacketWatch.Core.Export;
using PacketWatch.Core.Host;
using PacketWatch.Core.Localization;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Session;

namespace PacketWatch.App.ViewModels;

/// <summary>Une ligne de « Ce qui s'est passé ».</summary>
public sealed record RecapRow(string Time, string Title, string? Detail, bool IsHostEvent);

/// <summary>
/// « Ce qui s'est passé » et « Synthèse » d'un onglet de test. Les textes viennent du Core (<see cref="TestRecap"/>) ; seuls
/// les nouveaux pings sont lus à chaque mise à jour, et un épisode terminé n'est situé sur la route qu'une fois.
/// </summary>
public sealed partial class RecapViewModel : ObservableObject
{
    private readonly SignalEpisodes _episodes = new();
    private readonly List<LocatedEpisode> _located = [];
    private IMonitoringSession? _session;

    public RecapViewModel() => ShowEmpty();

    [ObservableProperty] public partial IReadOnlyList<RecapRow> Items { get; private set; } = [];

    /// <summary>Message à la place de la liste vide.</summary>
    [ObservableProperty] public partial string? EmptyText { get; private set; }

    [ObservableProperty] public partial string Headline { get; private set; } = "";
    [ObservableProperty] public partial string Text { get; private set; } = "";
    [ObservableProperty] public partial string? Note { get; private set; }
    [ObservableProperty] public partial RecapTone Tone { get; private set; }

    /// <summary>Suit le test affiché ; <c>null</c> pour aucun test.</summary>
    internal void Attach(IMonitoringSession? session)
    {
        _session = session;
        _episodes.Reset(session?.Results);
        _located.Clear();
        Items = [];
        ShowEmpty();
    }

    /// <summary>Relit le test (thread UI).</summary>
    internal void Update(PathSnapshot? path, HostCorrelation? correlation)
    {
        if (_session is not { Info: { } info } session) return;
        _episodes.Update(session.Results.Count, info.Profile);
        for (var i = _located.Count; i < _episodes.Closed.Count; i++) _located.Add(Locate(_episodes.Closed[i], session, path));

        var input = new RecapInput(info, session.Statistics)
        {
            Episodes = [.. _located, .. _episodes.Open.Select(e => Locate(e, session, path))],
            Markers = session.GetMarkers(),
            Correlation = correlation,
            HostOptions = session.Options.Host,
            Path = path,
            Points = session.Points,
        };

        RecapRow[] rows = [.. TestRecap.Items(input).Select(i =>
            new RecapRow(ReportFormat.Clock(ReportFormat.At(info, i.OffsetMs)), i.Title, i.Detail, i.IsHostEvent))];
        if (!rows.SequenceEqual(Items)) Items = rows;
        EmptyText = rows.Length > 0 ? null : Lang.T("Rien à signaler depuis le début du test.", "Nothing to report since the start of the test.");

        var synthesis = TestRecap.Synthesis(input);
        (Tone, Headline, Text, Note) = (synthesis.Tone, synthesis.Headline, synthesis.Text, synthesis.Note);
    }

    private static LocatedEpisode Locate(SignalEpisode episode, IMonitoringSession session, PathSnapshot? path) =>
        new(episode, EpisodeLocator.Locate(episode, path, hop => session.Path?.GetSamples(hop), session.Results, session.Points));

    private void ShowEmpty()
    {
        EmptyText = Lang.T("Les coupures, les ralentissements et les changements du réseau apparaîtront ici.",
            "Outages, slowdowns and network changes will appear here.");
        (Tone, Headline, Note) = (RecapTone.Neutral, Lang.T("Aucun test pour l'instant.", "No test yet."), null);
        Text = Lang.T("Saisissez une destination puis cliquez sur « Démarrer ».", "Enter a destination, then click “Start”.");
    }
}
