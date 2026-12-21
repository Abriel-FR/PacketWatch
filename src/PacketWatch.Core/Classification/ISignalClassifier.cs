using System.Net;
using PacketWatch.Core.Probing;

namespace PacketWatch.Core.Classification;

/// <summary>Choix du profil et conversion résultat → catégorie (dossier §5.4). Sans état, thread-safe.</summary>
public interface ISignalClassifier
{
    /// <summary>LAN pour les plages privées, lien-local et boucle locale (IPv4 et IPv6, y compris IPv4 mappée en IPv6) ; Internet sinon.</summary>
    ThresholdProfile SelectProfile(IPAddress target);

    /// <summary><see cref="SignalLevel.Pending"/> si en vol, <see cref="SignalLevel.Lost"/> pour tout échec.</summary>
    SignalLevel Classify(in ProbeResult result, ThresholdProfile profile);
}
