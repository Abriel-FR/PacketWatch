using System.Net;

namespace PacketWatch.Core.Probing;

/// <summary>
/// Cadence les envois sur l'intervalle, numérote et horodate chaque ping (dossier §5.1).
/// </summary>
/// <remarks>
/// Les événements sont levés sur un thread du pool, jamais sur le thread UI.
/// <see cref="ProbeSent"/> précède toujours le <see cref="ProbeCompleted"/> de même séquence ;
/// les <see cref="ProbeCompleted"/> peuvent arriver dans le désordre.
/// </remarks>
public interface IProbeScheduler : IAsyncDisposable
{
    /// <summary>Un ping vient de partir (statut <see cref="ProbeStatus.Pending"/>).</summary>
    event Action<ProbeResult>? ProbeSent;

    /// <summary>Un ping est terminé (succès ou échec).</summary>
    event Action<ProbeResult>? ProbeCompleted;

    /// <summary>Vrai entre <see cref="Start"/> et <see cref="StopAsync"/>, y compris en pause.</summary>
    bool IsRunning { get; }

    bool IsPaused { get; }

    /// <summary>Prochain numéro de séquence qui sera attribué.</summary>
    int NextSequence { get; }

    /// <summary>Démarre les envois vers <paramref name="target"/>. La séquence repart de 0.</summary>
    /// <exception cref="InvalidOperationException">Déjà démarré.</exception>
    void Start(IPAddress target, ProbeOptions options);

    /// <summary>Suspend les envois ; les pings en vol se terminent normalement.</summary>
    void Pause();

    /// <summary>Reprend les envois ; la séquence continue, l'horloge aussi.</summary>
    void Resume();

    /// <summary>Arrête les envois et attend la fin (ou l'annulation) des pings en vol.</summary>
    Task StopAsync();
}
