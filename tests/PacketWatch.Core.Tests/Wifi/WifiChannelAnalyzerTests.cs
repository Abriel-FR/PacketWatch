using PacketWatch.Core.Wifi;
using static PacketWatch.Core.Tests.Wifi.WifiIe;

namespace PacketWatch.Core.Tests.Wifi;

public sealed class WifiChannelAnalyzerTests
{
    private static readonly WifiChannelAnalyzer Analyzer = WifiChannelAnalyzer.Instance;

    [Theory]
    [InlineData(2412, WifiBand.Band2_4GHz, 1)]
    [InlineData(2437, WifiBand.Band2_4GHz, 6)]
    [InlineData(2472, WifiBand.Band2_4GHz, 13)]
    [InlineData(2484, WifiBand.Band2_4GHz, 14)]
    [InlineData(5180, WifiBand.Band5GHz, 36)]
    [InlineData(5320, WifiBand.Band5GHz, 64)]
    [InlineData(5500, WifiBand.Band5GHz, 100)]
    [InlineData(5720, WifiBand.Band5GHz, 144)]
    [InlineData(5745, WifiBand.Band5GHz, 149)]
    [InlineData(5825, WifiBand.Band5GHz, 165)]
    [InlineData(5885, WifiBand.Band5GHz, 177)]
    [InlineData(5935, WifiBand.Band6GHz, 2)]
    [InlineData(5955, WifiBand.Band6GHz, 1)]
    [InlineData(6135, WifiBand.Band6GHz, 37)]
    [InlineData(7115, WifiBand.Band6GHz, 233)]
    [InlineData(0, WifiBand.Unknown, 0)]
    [InlineData(2400, WifiBand.Unknown, 0)]
    [InlineData(2413, WifiBand.Unknown, 0)]
    [InlineData(4920, WifiBand.Unknown, 0)]
    [InlineData(5182, WifiBand.Unknown, 0)]
    [InlineData(5925, WifiBand.Unknown, 0)]
    [InlineData(7200, WifiBand.Unknown, 0)]
    [InlineData(-5, WifiBand.Unknown, 0)]
    public void Frequency_to_band_and_channel(int mhz, WifiBand band, int channel)
    {
        Assert.Equal((band, channel), Analyzer.FromFrequency(mhz));
        if (band != WifiBand.Unknown)
        {
            Assert.Equal(mhz, WifiChannelAnalyzer.Frequency(band, channel));
        }
    }

    [Theory]
    [InlineData(WifiBand.Band2_4GHz, 6, 20, 0, 2427, 2447)]
    [InlineData(WifiBand.Band2_4GHz, 6, 40, 1, 2427, 2467)]
    [InlineData(WifiBand.Band2_4GHz, 6, 40, -1, 2407, 2447)]
    [InlineData(WifiBand.Band2_4GHz, 1, 40, 0, 2402, 2442)]
    [InlineData(WifiBand.Band2_4GHz, 11, 40, 0, 2432, 2472)]
    [InlineData(WifiBand.Band5GHz, 44, 20, 0, 5210, 5230)]
    [InlineData(WifiBand.Band5GHz, 44, 40, 0, 5210, 5250)]
    [InlineData(WifiBand.Band5GHz, 48, 40, 0, 5210, 5250)]
    [InlineData(WifiBand.Band5GHz, 44, 80, 0, 5170, 5250)]
    [InlineData(WifiBand.Band5GHz, 60, 160, 0, 5170, 5330)]
    [InlineData(WifiBand.Band5GHz, 112, 80, 0, 5490, 5570)]
    [InlineData(WifiBand.Band5GHz, 157, 80, 0, 5735, 5815)]
    [InlineData(WifiBand.Band6GHz, 37, 160, 0, 6105, 6265)]
    [InlineData(WifiBand.Band5GHz, 32, 80, 0, 5150, 5170)]
    public void Span_follows_width_and_channelization(WifiBand band, int channel, int width, int secondary, double low, double high)
    {
        Assert.Equal((low, high), WifiChannelAnalyzer.Span(Network(band, channel, width, secondary)));
    }

    [Fact]
    public void Occupancy_2_4_ghz_counts_overlapping_networks()
    {
        var networks = new[]
        {
            Network(WifiBand.Band2_4GHz, 1),
            Network(WifiBand.Band2_4GHz, 6, 40, 1, connected: true),
            Network(WifiBand.Band2_4GHz, 11),
            Network(WifiBand.Band2_4GHz, 11),
        };

        var occupancy = Analyzer.ComputeOccupancy(networks).Where(c => c.Band == WifiBand.Band2_4GHz).ToDictionary(c => c.Channel);
        Assert.Equal(Enumerable.Range(1, 13), occupancy.Keys.Order());
        int[] expected = [0, 1, 1, 2, 2, 1, 1, 1, 3, 3, 3, 3, 3, 3];
        for (var ch = 1; ch <= 13; ch++)
        {
            Assert.True(expected[ch] == occupancy[ch].OverlappingCount, $"canal {ch} : {occupancy[ch].OverlappingCount}");
        }

        // Réseau connecté en 6 (+10) : canaux de 20 MHz entièrement couverts = 6 à 10.
        Assert.Equal([6, 7, 8, 9, 10], occupancy.Values.Where(c => c.IsConnectedChannel).Select(c => c.Channel).Order());
    }

    [Fact]
    public void Occupancy_5_ghz_takes_width_into_account()
    {
        var networks = new[]
        {
            Network(WifiBand.Band5GHz, 36, 80, connected: true),
            Network(WifiBand.Band5GHz, 44, 40),
            Network(WifiBand.Band5GHz, 52),
            Network(WifiBand.Band5GHz, 100, 160),
        };

        var occupancy = Analyzer.ComputeOccupancy(networks).Where(c => c.Band == WifiBand.Band5GHz).ToDictionary(c => c.Channel);
        Assert.Equal(WifiChannelAnalyzer.Channels5GHz, occupancy.Keys.Order());
        Assert.Equal(1, occupancy[36].OverlappingCount);
        Assert.Equal(1, occupancy[40].OverlappingCount);
        Assert.Equal(2, occupancy[44].OverlappingCount);
        Assert.Equal(2, occupancy[48].OverlappingCount);
        Assert.Equal(1, occupancy[52].OverlappingCount);
        Assert.Equal(0, occupancy[56].OverlappingCount);
        Assert.Equal(1, occupancy[128].OverlappingCount);
        Assert.Equal(0, occupancy[132].OverlappingCount);
        Assert.Equal([36, 40, 44, 48], occupancy.Values.Where(c => c.IsConnectedChannel).Select(c => c.Channel).Order());
    }

    [Fact]
    public void Occupancy_ignores_6_ghz_and_unknown_and_adds_extra_channels()
    {
        var networks = new[]
        {
            Network(WifiBand.Band6GHz, 37, 160),
            Network(WifiBand.Unknown, 0),
            Network(WifiBand.Band2_4GHz, 14),
            Network(WifiBand.Band5GHz, 173),
        };

        var occupancy = Analyzer.ComputeOccupancy(networks);
        Assert.DoesNotContain(occupancy, c => c.Band is WifiBand.Band6GHz or WifiBand.Unknown);
        Assert.Contains(occupancy, c => c is { Band: WifiBand.Band2_4GHz, Channel: 14, OverlappingCount: 1 });
        Assert.Contains(occupancy, c => c is { Band: WifiBand.Band5GHz, Channel: 173, OverlappingCount: 1 });
        Assert.Equal(13 + 1 + 25 + 1, occupancy.Count);
    }

    [Fact]
    public void Occupancy_of_nothing_lists_empty_channels()
    {
        var occupancy = Analyzer.ComputeOccupancy([]);
        Assert.Equal(13 + 25, occupancy.Count);
        Assert.All(occupancy, c => Assert.Equal(0, c.OverlappingCount));
        Assert.Equal("Aucun point d'accès détecté.", WifiChannelAnalyzer.Summarize([], occupancy));
    }

    [Fact]
    public void Summary_for_connected_network_suggests_freer_channel()
    {
        var networks = new[]
        {
            Network(WifiBand.Band2_4GHz, 6, connected: true),
            Network(WifiBand.Band2_4GHz, 6),
            Network(WifiBand.Band2_4GHz, 7),
            Network(WifiBand.Band2_4GHz, 11),
        };

        var text = WifiChannelAnalyzer.Summarize(networks, Analyzer.ComputeOccupancy(networks));
        Assert.Equal("Votre réseau (canal 6, 2,4 GHz) partage son canal avec 2 autres points d'accès. Le canal 1 est le moins encombré (aucun point d'accès).", text);
    }

    [Fact]
    public void Summary_for_connected_network_alone()
    {
        var networks = new[] { Network(WifiBand.Band5GHz, 36, 80, connected: true), Network(WifiBand.Band2_4GHz, 1) };
        Assert.Equal("Votre réseau (canal 36, 5 GHz) ne partage son canal avec aucun autre point d'accès.",
            WifiChannelAnalyzer.Summarize(networks, Analyzer.ComputeOccupancy(networks)));
    }

    [Fact]
    public void Summary_when_connected_channel_is_already_the_best()
    {
        var networks = new[]
        {
            Network(WifiBand.Band2_4GHz, 1, connected: true), Network(WifiBand.Band2_4GHz, 1),
            Network(WifiBand.Band2_4GHz, 6), Network(WifiBand.Band2_4GHz, 6),
            Network(WifiBand.Band2_4GHz, 11), Network(WifiBand.Band2_4GHz, 11),
        };

        Assert.Equal("Votre réseau (canal 1, 2,4 GHz) partage son canal avec 1 autre point d'accès. C'est l'un des canaux les moins encombrés.",
            WifiChannelAnalyzer.Summarize(networks, Analyzer.ComputeOccupancy(networks)));
    }

    [Fact]
    public void Summary_without_connection()
    {
        var networks = new[] { Network(WifiBand.Band2_4GHz, 6), Network(WifiBand.Band2_4GHz, 6), Network(WifiBand.Band5GHz, 36) };
        Assert.Equal("Canal le plus encombré : 6 en 2,4 GHz (2 points d'accès). Canaux les plus libres : 1 en 2,4 GHz, 40 en 5 GHz.",
            WifiChannelAnalyzer.Summarize(networks, Analyzer.ComputeOccupancy(networks)));

        Assert.Equal("Aucun point d'accès en 2,4 ou 5 GHz.",
            WifiChannelAnalyzer.Summarize([Network(WifiBand.Band6GHz, 5)], Analyzer.ComputeOccupancy([])));
    }
}
