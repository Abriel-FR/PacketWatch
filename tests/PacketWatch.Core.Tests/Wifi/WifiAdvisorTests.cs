using PacketWatch.Core.Wifi;
using static PacketWatch.Core.Tests.Wifi.WifiIe;

namespace PacketWatch.Core.Tests.Wifi;

public sealed class WifiAdvisorTests
{
    [Fact]
    public void No_advice_without_a_connected_network_or_a_known_channel()
    {
        Assert.Null(WifiAdvisor.Advise([]));
        Assert.Null(WifiAdvisor.Advise([Network(WifiBand.Band2_4GHz, 6)]));
        Assert.Null(WifiAdvisor.Advise([Network(WifiBand.Unknown, 0, connected: true)]));
    }

    [Fact]
    public void In_2_4_ghz_only_1_6_and_11_are_proposed()
    {
        var advice = WifiAdvisor.Advise([Network(WifiBand.Band2_4GHz, 3, connected: true), Network(WifiBand.Band2_4GHz, 1), Network(WifiBand.Band2_4GHz, 5)])!;
        Assert.Equal((2, 11, 0), (advice.Others, advice.BetterChannel, advice.BetterOthers));
    }

    [Fact]
    public void The_same_channel_count_is_not_better()
    {
        var advice = WifiAdvisor.Advise([Network(WifiBand.Band2_4GHz, 6, connected: true), .. new[] { 1, 6, 11 }.Select(c => Network(WifiBand.Band2_4GHz, c))])!;
        Assert.Equal((1, null), (advice.Others, advice.BetterChannel));
    }

    [Fact]
    public void A_second_name_of_the_same_box_is_not_a_neighbor()
    {
        var own = Network(WifiBand.Band2_4GHz, 6, connected: true, mac: "02-00-5E-00-53-10");
        var guest = Network(WifiBand.Band2_4GHz, 6, ssid: "Invités", mac: "06-00-5E-00-53-11");
        Assert.Equal((0, null), (WifiAdvisor.Advise([own, guest])!.Others, WifiAdvisor.Advise([own, guest])!.BetterChannel));
        Assert.Equal(1, WifiAdvisor.Advise([own, Network(WifiBand.Band2_4GHz, 6, mac: "02-00-5E-00-54-10")])!.Others);
    }

    [Fact]
    public void In_5_ghz_a_whole_block_of_the_same_width_is_proposed()
    {
        // 100 à 112 est libre comme 52 à 64 et 116 à 128 : tous partagés avec les radars, le premier est proposé.
        var advice = WifiAdvisor.Advise([Network(WifiBand.Band5GHz, 44, 80, connected: true), Network(WifiBand.Band5GHz, 36), Network(WifiBand.Band5GHz, 60, 40)])!;
        Assert.Equal((1, 100, 0), (advice.Others, advice.BetterChannel, advice.BetterOthers));
    }

    [Fact]
    public void In_5_ghz_channels_without_radars_come_first()
    {
        var advice = WifiAdvisor.Advise([Network(WifiBand.Band5GHz, 100, 80, connected: true), Network(WifiBand.Band5GHz, 104)])!;
        Assert.Equal(36, advice.BetterChannel);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(40)]
    [InlineData(80)]
    [InlineData(160)]
    public void Upper_5_ghz_channels_are_proposed_only_when_they_are_used_here(int width)
    {
        // Tout est pris sous 144.
        WifiNetwork[] networks = [Network(WifiBand.Band5GHz, 36, width, connected: true), .. new[] { 36, 52, 100, 116, 132 }.Select(c => Network(WifiBand.Band5GHz, c, 80))];
        Assert.Null(WifiAdvisor.Advise(networks)!.BetterChannel);
        if (width == 160) return;   // aucun bloc de 160 MHz au-dessus de 144
        var advice = WifiAdvisor.Advise([.. networks, Network(WifiBand.Band5GHz, 144)])!;
        Assert.Equal((149, 0), (advice.BetterChannel, advice.BetterOthers));
    }

    [Fact]
    public void In_6_ghz_the_channels_searched_first_are_proposed()
    {
        var advice = WifiAdvisor.Advise([Network(WifiBand.Band6GHz, 5, 80, connected: true), Network(WifiBand.Band6GHz, 1, 80), Network(WifiBand.Band6GHz, 21, 80)])!;
        Assert.Equal((1, 37), (advice.Others, advice.BetterChannel));
    }
}
