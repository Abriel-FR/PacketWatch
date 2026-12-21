using System.Net;
using System.Net.Sockets;
using PacketWatch.Core.Probing;

namespace PacketWatch.Core.Classification;

/// <summary>Implémentation de <see cref="ISignalClassifier"/> (dossier §5.4). Sans état, thread-safe.</summary>
public sealed class SignalClassifier : ISignalClassifier
{
    public static SignalClassifier Instance { get; } = new();

    public ThresholdProfile SelectProfile(IPAddress target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return IsLocal(target) ? ThresholdProfile.Lan : ThresholdProfile.Internet;
    }

    public SignalLevel Classify(in ProbeResult result, ThresholdProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        return result.Status switch
        {
            ProbeStatus.Pending => SignalLevel.Pending,
            ProbeStatus.Success when result.RttMs < profile.MediumFromMs => SignalLevel.Good,
            ProbeStatus.Success when result.RttMs < profile.BadFromMs => SignalLevel.Medium,
            ProbeStatus.Success => SignalLevel.Bad,
            _ => SignalLevel.Lost,
        };
    }

    /// <summary>Plages privées, lien-local et boucle locale, IPv4 (mappée ou non) et IPv6.</summary>
    internal static bool IsLocal(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (IPAddress.IsLoopback(address)) // 127.0.0.0/8, ::1
            return true;

        switch (address.AddressFamily)
        {
            case AddressFamily.InterNetwork:
                Span<byte> b = stackalloc byte[4];
                address.TryWriteBytes(b, out _);
                return b[0] == 10                                // 10.0.0.0/8
                    || (b[0] == 172 && (b[1] & 0xF0) == 16)      // 172.16.0.0/12
                    || (b[0] == 192 && b[1] == 168)              // 192.168.0.0/16
                    || (b[0] == 169 && b[1] == 254);             // 169.254.0.0/16

            case AddressFamily.InterNetworkV6:
                return address.IsIPv6LinkLocal                   // fe80::/10
                    || address.IsIPv6UniqueLocal;                // fc00::/7

            default:
                return false;
        }
    }
}
