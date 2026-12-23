using PacketWatch.Core.Classification;
using PacketWatch.Core.Discovery;
using PacketWatch.Core.Export;

namespace PacketWatch.Core.Nearby;

/// <summary>Rapproche les cibles relevées et les appareils qui se sont présentés.</summary>
public static class NearbyDevices
{
    /// <summary>
    /// Ajoute à chaque cible ce que l'appareil dit de lui-même. Un appareil absent de la table des voisins devient une
    /// cible de plus, placée après les voisins et avant les repères Internet.
    /// </summary>
    public static NearbyTargetsSnapshot Apply(NearbyTargetsSnapshot snapshot, IReadOnlyList<DiscoveredDevice> devices)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(devices);
        if (devices.Count == 0) return snapshot;

        var targets = snapshot.Targets.ToList();
        var added = new List<NearbyTarget>();
        foreach (var device in devices)
        {
            var index = targets.FindIndex(t => NearbyAddress.Same(t.Address, device.Address));
            if (index >= 0)
            {
                targets[index] = targets[index] with { Device = device.Identity };
            }
            else if (NearbyAddress.IsTestable(device.Address))
            {
                added.Add(new NearbyTarget(device.Address, TargetRoles.Neighbor, null, null, MacVendor.Unknown, null,
                    SignalClassifier.Instance.SelectProfile(device.Address)) { Device = device.Identity });
            }
        }

        var landmark = targets.FindIndex(t => t.Roles == TargetRoles.InternetLandmark);
        targets.InsertRange(landmark < 0 ? targets.Count : landmark, added);
        return snapshot with { Targets = targets };
    }

    /// <summary>
    /// Donne le même nom aux adresses d'une même machine : la box répond souvent en IPv4 et en IPv6, avec un nom d'un seul
    /// côté. La même adresse MAC désigne la même carte.
    /// </summary>
    public static NearbyTargetsSnapshot ShareNames(NearbyTargetsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return snapshot with
        {
            Targets = snapshot.Targets.Select(t =>
                t.Mac is not null && NearbyText.Name(t) is null
                && snapshot.Targets.FirstOrDefault(o => t.Mac.Equals(o.Mac) && NearbyText.Name(o) is not null) is { } same
                    ? t with { HostName = same.HostName, Device = t.Device ?? same.Device }
                    : t).ToArray(),
        };
    }

    /// <summary>
    /// Reprend les appareils déjà reconnus dans un relevé plus récent, sans nouvelle recherche. L'adresse MAC doit être la
    /// même : une adresse IP peut avoir changé d'appareil entre-temps.
    /// </summary>
    public static NearbyTargetsSnapshot CarryOver(NearbyTargetsSnapshot snapshot, NearbyTargetsSnapshot? previous)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (previous is null) return snapshot;
        return snapshot with
        {
            Targets = snapshot.Targets.Select(t =>
                t.Device is null && t.Mac is not null
                && previous.Targets.FirstOrDefault(p => t.Mac.Equals(p.Mac) && NearbyAddress.Same(p.Address, t.Address))?.Device is { } device
                    ? t with { Device = device }
                    : t).ToArray(),
        };
    }
}
