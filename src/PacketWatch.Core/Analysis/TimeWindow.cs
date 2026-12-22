using System.Globalization;

namespace PacketWatch.Core.Analysis;

/// <summary>Période d'un test, en ms depuis son démarrage ; <paramref name="EndMs"/> est exclu.</summary>
public readonly record struct TimeWindow(int StartMs, int EndMs)
{
    public int LengthMs => EndMs - StartMs;

    public bool Contains(long offsetMs) => offsetMs >= StartMs && offsetMs < EndMs;
}

/// <summary>Temps écoulé depuis le début d'un test, à la seconde : « 3:20 », « 1:03:20 ».</summary>
public static class ElapsedTime
{
    public static string Format(double ms)
    {
        var s = (long)Math.Max(0, ms) / 1000;
        return s < 3600 ? $"{s / 60}:{s % 60:00}" : $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}";
    }

    /// <summary>« 3:20 » (min:s), « 1:03:20 » (h:min:s) ou « 5 » (minutes).</summary>
    public static bool TryParse(string? text, out int ms)
    {
        ms = 0;
        var parts = (text ?? "").Trim().Split(':');
        if (parts.Length > 3) return false;
        long total = 0;
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) || (i > 0 && value > 59)) return false;
            total = total * 60 + value;
        }

        if (parts.Length == 1) total *= 60;
        if (total > int.MaxValue / 1000) return false;
        ms = (int)total * 1000;
        return true;
    }
}
