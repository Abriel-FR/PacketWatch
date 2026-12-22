using System.Net;
using System.Text;

namespace PacketWatch.Core.Discovery;

/// <summary>Rassemble les indices par adresse et en tire une fiche par appareil. Utilisable depuis plusieurs threads.</summary>
internal sealed class DeviceCollector
{
    private const int MaxDevices = 256;
    private const int MaxTextLength = 80;

    private readonly Dictionary<IPAddress, List<DeviceClue>> _clues = [];

    public void Add(IPAddress address, DeviceClue clue)
    {
        lock (_clues)
        {
            if (!_clues.TryGetValue(address, out var list))
            {
                if (_clues.Count >= MaxDevices) return;
                _clues[address] = list = [];
            }

            list.Add(clue);
        }
    }

    public IReadOnlyList<DiscoveredDevice> ToDevices()
    {
        lock (_clues)
        {
            return _clues
                .Select(c => new DiscoveredDevice(c.Key, Identify(c.Value)))
                .Where(d => d.Identity.Kind != DeviceKind.Unknown || d.Identity.Name is not null || d.Identity.Model is not null)
                .OrderBy(d => Convert.ToHexString(d.Address.GetAddressBytes()), StringComparer.Ordinal)
                .ToArray();
        }
    }

    private static DeviceIdentity Identify(List<DeviceClue> clues) => new(
        clues.MaxBy(c => c.KindTrust)!.Kind,
        clues.OrderByDescending(c => c.NameTrust).Select(c => Clean(c.Name)).FirstOrDefault(n => n is not null),
        clues.OrderByDescending(c => c.ModelTrust).Select(c => Clean(c.Model)).FirstOrDefault(m => m is not null));

    /// <summary>Texte venu du réseau : caractères de contrôle retirés, longueur bornée, <c>null</c> si vide.</summary>
    internal static string? Clean(string? text)
    {
        if (text is null) return null;
        var clean = new StringBuilder(Math.Min(text.Length, MaxTextLength));
        foreach (var rune in text.EnumerateRunes())
        {
            if (clean.Length + rune.Utf16SequenceLength > MaxTextLength) break;
            var category = Rune.GetUnicodeCategory(rune);
            if (category is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format
                or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator) continue;
            clean.Append(rune);
        }

        var result = clean.ToString().Trim();
        return result.Length == 0 ? null : result;
    }
}
