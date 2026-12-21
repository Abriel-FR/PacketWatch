using PacketWatch.Core.Classification;
using PacketWatch.Core.Export;
using PacketWatch.Core.Host;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.App.ViewModels;

/// <summary>
/// Explique l'état de l'indicateur (lot 8). Depuis le lot 21, le calcul et les textes sont dans le Core
/// (<see cref="StabilityExplanation"/>, partagés avec le rapport Excel) ; cette classe y délègue.
/// </summary>
internal static class StabilityExplainer
{
    /// <summary>Relit les résultats de la fenêtre glissante (coût borné par la taille de la fenêtre).</summary>
    public static StabilityWindow Analyze(IResultStore results, ThresholdProfile profile, ISignalClassifier classifier,
                                          StabilityThresholds thresholds) =>
        StabilityExplanation.Analyze(results, profile, classifier, thresholds);

    /// <summary>Précision courte affichée après le libellé de l'état (« 2 pertes sur 60 s »).</summary>
    public static string Detail(StabilityState state, in StabilityWindow w, ThresholdProfile profile,
                                StabilityThresholds thresholds, int intervalMs) =>
        StabilityExplanation.Detail(state, w, profile, thresholds, intervalMs);

    /// <summary>Infobulle du voyant : chiffres de la fenêtre et règles de l'indicateur.</summary>
    public static string Tooltip(StabilityState state, in StabilityWindow w, ThresholdProfile profile,
                                 StabilityThresholds thresholds, int intervalMs, SessionState sessionState) =>
        StabilityExplanation.Tooltip(state, w, profile, thresholds, intervalMs, sessionState);

    /// <summary>Lot 28 : précision suivie de la cause probable du poste ; texte inchangé sans cause probable.</summary>
    public static string Detail(StabilityState state, in StabilityWindow w, ThresholdProfile profile,
                                StabilityThresholds thresholds, int intervalMs, HostCorrelation? correlation) =>
        StabilityExplanation.Detail(state, w, profile, thresholds, intervalMs, correlation);

    /// <summary>Lot 28 : infobulle avec la cause probable du poste ; texte inchangé sans cause probable.</summary>
    public static string Tooltip(StabilityState state, in StabilityWindow w, ThresholdProfile profile,
                                 StabilityThresholds thresholds, int intervalMs, SessionState sessionState,
                                 HostCorrelation? correlation, HostOptions? options) =>
        StabilityExplanation.Tooltip(state, w, profile, thresholds, intervalMs, sessionState, correlation, options);
}
