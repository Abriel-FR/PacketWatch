using PacketWatch.Core.Probing;

namespace PacketWatch.Core.Statistics;

/// <summary>
/// Accès en lecture aux résultats d'un test, indexés par numéro de séquence (dossier §5.5).
/// Lecture sûre depuis le thread UI pendant que le moteur écrit.
/// </summary>
public interface IResultStore
{
    /// <summary>Nombre d'emplacements = nombre de pings envoyés. Les séquences valides vont de 0 à <c>Count - 1</c>.</summary>
    int Count { get; }

    /// <summary>Résultat de la séquence ; statut <see cref="ProbeStatus.Pending"/> si encore en vol.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Séquence hors de [0, Count[.</exception>
    ProbeResult this[int sequence] { get; }

    /// <summary>
    /// Copie les résultats à partir de <paramref name="startSequence"/> dans <paramref name="destination"/>
    /// (rendu d'une ligne de grille). Retourne le nombre d'éléments copiés.
    /// </summary>
    int CopyTo(int startSequence, Span<ProbeResult> destination);
}

/// <summary>Écriture dans le magasin, réservée au moteur.</summary>
public interface IWritableResultStore : IResultStore
{
    /// <summary>Réserve l'emplacement d'un ping qui vient de partir. Séquences ajoutées dans l'ordre.</summary>
    void Append(in ProbeResult pending);

    /// <summary>Remplace l'emplacement existant de la même séquence.</summary>
    void Complete(in ProbeResult result);

    void Clear();
}
