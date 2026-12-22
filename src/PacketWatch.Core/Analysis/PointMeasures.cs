using System.Net;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Analysis;

/// <summary>Mesures d'un point de la route, avec les mêmes règles que la destination (<see cref="TestMeasures"/>).</summary>
/// <param name="Role">Rôle du point ; <c>null</c> pour la destination.</param>
/// <param name="Address">Dernière adresse interrogée.</param>
/// <param name="Profile">Seuils de latence de cette adresse.</param>
/// <param name="Statistics">Statistiques sur tout le test.</param>
public sealed record PointMeasures(TestPointRole? Role, IPAddress Address, ThresholdProfile Profile, StatisticsSnapshot Statistics)
{
    /// <summary>Faux : ce point ignore le ping, ses échecs ne sont pas des pertes.</summary>
    public bool HasReplied { get; init; }

    public long MeasuredMs { get; init; }
    public int LossRuns { get; init; }
    public long Slow { get; init; }
    public int SlowRuns { get; init; }
    public int Outages { get; init; }

    public double SlowPercent => Statistics.Received == 0 ? 0 : Slow * 100.0 / Statistics.Received;

    public double OutagesPerHour => MeasuredMs <= 0 ? 0 : Outages * 3_600_000.0 / MeasuredMs;
}
