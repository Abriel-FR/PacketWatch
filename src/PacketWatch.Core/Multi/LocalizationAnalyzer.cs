using PacketWatch.Core.Probing;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Multi;

/// <summary>Issue d'un couloir à un tour, pour la fenêtre et les pertes simultanées. Ajouté au lot 29.</summary>
internal enum LaneOutcome
{
    /// <summary>Tour antérieur à l'ajout du couloir (ou couloir sans adresse) : ni envoyé, ni compté.</summary>
    Absent,
    Pending,
    Ok,
    Lost,
    /// <summary>« Réseau indisponible » (carte perdue, pas de route) : jamais compté comme perte à localiser.</summary>
    Neutral,
}

/// <summary>Bilan d'un couloir sur une plage de tours.</summary>
/// <param name="Completed">Résultats comptés (réponses + pertes, hors réseau indisponible).</param>
/// <param name="Lost">Pertes comptées.</param>
/// <param name="SimultaneousBase">Pertes de la destination aux tours où le couloir a un résultat compté.</param>
/// <param name="SimultaneousLost">Parmi elles, celles où le couloir a aussi perdu.</param>
internal readonly record struct LaneWindow(int Completed, int Lost, int SimultaneousBase, int SimultaneousLost)
{
    public double LossPercent => Completed == 0 ? 0 : Lost * 100.0 / Completed;

    public double? SimultaneousPercent => SimultaneousBase == 0 ? null : SimultaneousLost * 100.0 / SimultaneousBase;
}

/// <summary>Couloir vu par l'analyse (définition, magasin indexé par tour, premier tour, adresse résolue, profil LAN).</summary>
internal readonly record struct LaneView(LaneDefinition Lane, IResultStore Store, int FirstRound, bool HasAddress, bool IsLan);

/// <summary>
/// Pertes de fenêtre, pertes simultanées et verdict de localisation (plan V3 §A2). Sans état, sans verrou. Ajouté au lot 29.
/// </summary>
internal static class LocalizationAnalyzer
{
    /// <summary>Résultats de la destination exigés dans la fenêtre (plafonnés au nombre de tours que la fenêtre peut contenir).</summary>
    public const int MinVerdictSamples = 100;

    public static LaneOutcome Outcome(in ProbeResult result, int round, int firstRound) =>
        round < firstRound || result.OffsetMs < 0 ? LaneOutcome.Absent
        : result.Status switch
        {
            ProbeStatus.Pending => LaneOutcome.Pending,
            ProbeStatus.Success => LaneOutcome.Ok,
            ProbeStatus.NetworkUnavailable => LaneOutcome.Neutral,
            _ => LaneOutcome.Lost,
        };

    public static LaneOutcome Outcome(in LaneView lane, int round)
    {
        if (!lane.HasAddress || round < lane.FirstRound || round >= lane.Store.Count)
        {
            return LaneOutcome.Absent;
        }

        return Outcome(lane.Store[round], round, lane.FirstRound);
    }

    /// <summary>Bilan de chaque couloir sur les tours [<paramref name="from"/>, <paramref name="to"/>[.</summary>
    public static LaneWindow[] Window(IReadOnlyList<LaneView> lanes, int destination, int from, int to)
    {
        var result = new LaneWindow[lanes.Count];
        if (to <= from || lanes.Count == 0)
        {
            return result;
        }

        var count = to - from;
        var outcomes = new LaneOutcome[lanes.Count][];
        for (var i = 0; i < lanes.Count; i++)
        {
            outcomes[i] = Read(lanes[i], from, count);
        }

        for (var i = 0; i < lanes.Count; i++)
        {
            int completed = 0, lost = 0, simBase = 0, simLost = 0;
            var own = outcomes[i];
            var dst = destination >= 0 ? outcomes[destination] : null;
            for (var k = 0; k < count; k++)
            {
                var o = own[k];
                if (o is LaneOutcome.Ok or LaneOutcome.Lost)
                {
                    completed++;
                    if (o == LaneOutcome.Lost)
                    {
                        lost++;
                    }

                    if (i != destination && dst is not null && dst[k] == LaneOutcome.Lost)
                    {
                        simBase++;
                        if (o == LaneOutcome.Lost)
                        {
                            simLost++;
                        }
                    }
                }
            }

            result[i] = new LaneWindow(completed, lost, simBase, simLost);
        }

        return result;
    }

    /// <summary>Résultats exigés de la destination pour conclure : min(100, tours de la fenêtre).</summary>
    public static int MinSamples(TimeSpan window, int intervalMs)
    {
        var rounds = (int)Math.Ceiling(window.TotalMilliseconds / Math.Max(1, intervalMs));
        return Math.Clamp(rounds, 1, MinVerdictSamples);
    }

    /// <summary>
    /// Verdict : fenêtre insuffisante → <see cref="LocalizationZone.Pending"/> ; destination &lt; seuil → <see cref="LocalizationZone.None"/> ;
    /// sinon premier couloir (du plus proche au plus lointain) avec pertes ≥ seuil et pertes simultanées ≥ seuil ; aucun → côté destination.
    /// Passerelle (ou cible privée ajoutée) en cause + événements du poste dans la fenêtre → renvoi vers « Poste ».
    /// </summary>
    public static LocalizationVerdict Decide(
        IReadOnlyList<LaneView> lanes, IReadOnlyList<LaneWindow> windows, int destination, MultiTargetOptions options,
        int minSamples, bool hostEventsInWindow)
    {
        if (destination < 0 || destination >= windows.Count)
        {
            return LocalizationVerdict.Pending;
        }

        var dst = windows[destination];
        if (dst.Completed < minSamples)
        {
            return LocalizationVerdict.Pending;
        }

        var dstLoss = dst.LossPercent;
        if (dstLoss < options.MinDestinationLossPercent)
        {
            return new LocalizationVerdict(LocalizationZone.None, null, dstLoss, false);
        }

        for (var i = 0; i < lanes.Count; i++)
        {
            if (i == destination || !lanes[i].HasAddress || windows[i].Completed == 0)
            {
                continue;
            }

            var w = windows[i];
            if (w.LossPercent >= options.LaneLossPercent && (w.SimultaneousPercent ?? 0) >= options.SimultaneousPercent)
            {
                var zone = ZoneOf(lanes[i]);
                return new LocalizationVerdict(zone, lanes[i].Lane.Id, dstLoss, zone == LocalizationZone.LocalNetwork && hostEventsInWindow);
            }
        }

        return new LocalizationVerdict(LocalizationZone.DestinationSide, null, dstLoss, false);
    }

    /// <summary>Passerelle → réseau local ; opérateur → accès opérateur ; Internet → au-delà ; cible ajoutée : privée → réseau local, sinon au-delà.</summary>
    public static LocalizationZone ZoneOf(in LaneView lane) => lane.Lane.Role switch
    {
        LaneRole.Gateway => LocalizationZone.LocalNetwork,
        LaneRole.Operator => LocalizationZone.OperatorAccess,
        LaneRole.Custom when lane.IsLan => LocalizationZone.LocalNetwork,
        _ => LocalizationZone.BeyondOperator,
    };

    private static LaneOutcome[] Read(in LaneView lane, int from, int count)
    {
        var outcomes = new LaneOutcome[count];
        if (!lane.HasAddress)
        {
            return outcomes; // Absent partout
        }

        var buffer = new ProbeResult[count];
        var copied = lane.Store.CopyTo(from, buffer);
        for (var k = 0; k < copied; k++)
        {
            outcomes[k] = Outcome(buffer[k], from + k, lane.FirstRound);
        }

        return outcomes;
    }
}
