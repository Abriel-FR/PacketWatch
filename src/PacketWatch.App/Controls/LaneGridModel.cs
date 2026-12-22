using PacketWatch.Core.Classification;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Multi;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.App.Controls;

/// <summary>
/// Lot 30 (plan V3 §A2) : découpe des couloirs d'un multi-cibles en blocs, sans dépendance graphique. Les blocs suivent le
/// magasin de la destination (indexé par tour commun) avec la découpe de la grille (<see cref="SignalGridLayout"/> : 60 tours,
/// ligne coupée à chaque marquage commun, réorganisation en largeur du lot 19) ; chaque bloc affiche une ligne par couloir
/// aux mêmes colonnes (même tour). Tours d'un couloir antérieurs à son premier tour, ou couloir non résolu : vides.
/// </summary>
/// <remarks>Appelé uniquement depuis le thread UI.</remarks>
internal sealed class LaneGridModel
{
    private readonly ISignalClassifier _classifier;
    private IMultiTargetSession? _session;

    public LaneGridModel(ISignalClassifier? classifier = null) => _classifier = classifier ?? SignalClassifier.Instance;

    public SignalGridLayout Layout { get; } = new();

    public IMultiTargetSession? Session => _session;

    /// <summary>Couloirs du dernier instantané, dans l'ordre d'affichage.</summary>
    public IReadOnlyList<LaneSnapshot> Lanes { get; private set; } = [];

    public SessionInfo? Info => _session?.Info;

    /// <summary>Change de diagnostic : découpe vidée.</summary>
    public void Attach(IMultiTargetSession? session)
    {
        if (ReferenceEquals(session, _session)) return;
        _session = session;
        Lanes = [];
        Layout.Reset();
    }

    /// <summary>Intègre les nouveaux tours et marquages ; vrai si la découpe ou les couloirs ont changé.</summary>
    public bool Update(MultiSnapshot? snapshot)
    {
        if (_session is not { Info: { } info } session) return false;
        var lanes = snapshot?.Lanes ?? session.Snapshot.Lanes;
        var lanesChanged = !SameLanes(lanes, Lanes);
        Lanes = lanes;

        var destination = DestinationLane(lanes);
        var store = destination is null ? null : session.GetResults(destination.Lane.Id);
        if (store is null) return lanesChanged;
        var count = store.Count;                 // lu avant les marquages (règle de SignalGridLayout.Update)
        var markers = session.GetMarkers();
        return Layout.Update(store, count, markers, info.Profile, _classifier) | lanesChanged;
    }

    public static LaneSnapshot? DestinationLane(IReadOnlyList<LaneSnapshot> lanes)
    {
        for (var i = lanes.Count - 1; i >= 0; i--)
            if (lanes[i].Lane.Role == LaneRole.Destination) return lanes[i];
        return lanes.Count > 0 ? lanes[^1] : null;
    }

    private static bool SameLanes(IReadOnlyList<LaneSnapshot> a, IReadOnlyList<LaneSnapshot> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (a[i].Lane.Id != b[i].Lane.Id || a[i].FirstRound != b[i].FirstRound || !Equals(a[i].Address, b[i].Address)) return false;
        }
        return true;
    }

    /// <summary>Profil de seuils d'un couloir (LAN pour une adresse privée, sinon Internet ; non résolu : profil de la destination).</summary>
    public ThresholdProfile ProfileOf(LaneSnapshot lane) =>
        lane.Address is null ? Info?.Profile ?? ThresholdProfile.Internet : _classifier.SelectProfile(lane.Address);

    /// <summary>
    /// Symboles et catégories d'un couloir pour les tours [<paramref name="start"/>, <paramref name="start"/> + longueur[ ;
    /// tour absent (avant <see cref="LaneSnapshot.FirstRound"/>, couloir non résolu, magasin abandonné) → espace / <see cref="SignalLevel.Pending"/>.
    /// </summary>
    public void Fill(LaneSnapshot lane, int start, Span<char> chars, Span<SignalLevel> levels)
    {
        chars.Fill(SignalSymbols.Pending);
        levels.Fill(SignalLevel.Pending);
        var store = lane.Address is null ? null : _session?.GetResults(lane.Lane.Id);
        if (store is null) return;
        var length = chars.Length;
        Span<ProbeResult> buffer = stackalloc ProbeResult[SignalGridLayout.SymbolsPerRow];
        var n = store.CopyTo(start, buffer[..Math.Min(length, buffer.Length)]);
        var profile = ProfileOf(lane);
        for (var i = 0; i < n; i++)
        {
            if (start + i < lane.FirstRound) continue;
            var level = _classifier.Classify(buffer[i], profile);
            levels[i] = level;
            chars[i] = SignalSymbols.ToChar(level);
        }
    }

    /// <summary>Texte sans couleur d'un couloir sur un bloc (tests et résumé) : un symbole par catégorie.</summary>
    public string LineText(LaneSnapshot lane, int start, int length)
    {
        Span<char> chars = stackalloc char[length];
        Span<SignalLevel> levels = stackalloc SignalLevel[length];
        Fill(lane, start, chars, levels);
        for (var i = 0; i < length; i++) chars[i] = SignalSymbols.ToTextChar(levels[i]);
        return new string(chars);
    }

    /// <summary>Heure du premier tour d'un bloc (relevée sur la destination).</summary>
    public string BlockClock(int start)
    {
        if (_session is not { Info: { } info } session || DestinationLane(Lanes) is not { } dst) return "";
        var store = session.GetResults(dst.Lane.Id);
        if (store is null || start >= store.Count) return "";
        var r = store[start];
        return r.OffsetMs < 0 ? "" : SignalGridText.Clock(SignalGridText.At(info, r.OffsetMs));
    }

    /// <summary>Infobulle d'une case : heure, couloir, latence ou cause ; tour absent expliqué.</summary>
    public string CellTooltip(LaneSnapshot lane, int round)
    {
        var name = $"{lane.Lane.Label} ({(lane.Address?.ToString() ?? Lang.T("non résolue", "unresolved"))})";
        if (_session is not { Info: { } info } session) return name;
        if (lane.Address is null) return Lang.T($"{name} · adresse non résolue : cette cible n'est pas sondée.",
            $"{name} · address not resolved: this target is not pinged.");
        if (round < lane.FirstRound) return Lang.T($"{name} · ajoutée au tour {lane.FirstRound + 1:N0} : pas de mesure avant.",
            $"{name} · added at round {lane.FirstRound + 1:N0}: no measurement before.");
        var store = session.GetResults(lane.Lane.Id);
        if (store is null || round >= store.Count) return Lang.T($"{name} · pas de mesure.", $"{name} · no measurement.");
        var r = store[round];
        if (r.OffsetMs < 0) return Lang.T($"{name} · pas de mesure.", $"{name} · no measurement.");
        var level = _classifier.Classify(r, ProfileOf(lane));
        var at = SignalGridText.ClockMs(SignalGridText.At(info, r.OffsetMs));
        return Lang.T($"{at} · {name} · {SignalGridText.ProbeDetail(r, level, session.Options.Probe.TimeoutMs)} · tour {round + 1:N0}",
            $"{at} · {name} · {SignalGridText.ProbeDetail(r, level, session.Options.Probe.TimeoutMs)} · round {round + 1:N0}");
    }
}
