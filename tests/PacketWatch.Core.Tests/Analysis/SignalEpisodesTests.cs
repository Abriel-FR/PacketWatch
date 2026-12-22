using PacketWatch.Core.Analysis;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Session;
using static PacketWatch.Core.Tests.Analysis.RecapFixtures;

namespace PacketWatch.Core.Tests.Analysis;

/// <summary>Regroupement des pertes en épisodes, et lieu d'un épisode sur la route.</summary>
public sealed class SignalEpisodesTests
{
    private static string Ok(int count) => new('.', count);

    [Fact]
    public void Losses_less_than_five_seconds_apart_are_one_episode()
    {
        var result = Episodes("..xx" + Ok(20) + "x" + Ok(30) + "x");   // 4 s, puis 6 s d'écart

        Assert.Equal(2, result.Count);
        Assert.Equal(new SignalEpisode(EpisodeKind.Loss, 400, 4800, 3, 23) { FirstSequence = 2 }, result[0].Episode);
        Assert.True(result[0].IsClosed);
        Assert.False(result[0].Episode.IsContinuous);
        Assert.Equal(1, result[1].Episode.Count);
        Assert.False(result[1].IsClosed);   // peut encore grandir
    }

    [Fact]
    public void Slow_replies_are_reported_from_three()
    {
        Assert.Empty(Episodes("..LL" + Ok(40)));

        var slow = Assert.Single(Episodes("..LL.L" + Ok(40))).Episode;
        Assert.Equal((EpisodeKind.Slow, 3), (slow.Kind, slow.Count));
    }

    [Fact]
    public void Partial_readings_give_the_same_result_as_one_reading()
    {
        var store = Pings("..xxx" + Ok(30) + "x.x" + Ok(30) + "LLL");
        var episodes = new SignalEpisodes();
        episodes.Reset(store);
        for (var count = 1; count <= store.Count; count += 7) episodes.Update(count, ThresholdProfile.Internet);
        episodes.Update(store.Count, ThresholdProfile.Internet);

        Assert.Equal([3, 2], episodes.Closed.Select(e => e.Count));
        Assert.Equal(3, Assert.Single(episodes.Open).Count);
    }

    [Fact]
    public void Reading_waits_for_a_ping_in_flight()
    {
        Assert.Equal(1, Assert.Single(Episodes(".x?xx")).Episode.Count);
    }

    // Épisode de 2 à 5 s : les relevés 2 à 5 du chemin le couvrent.
    [Theory]
    [InlineData("..xxxx..", "..xxxx..", "..xxxx..", EpisodePlace.Gateway, 1)]
    [InlineData("........", "..xxxx..", "..xxxx..", EpisodePlace.Path, 2)]
    [InlineData("........", "........", "..xxxx..", EpisodePlace.Path, 3)]
    [InlineData("........", "........", "........", EpisodePlace.Destination, 0)]
    [InlineData("..xxxx..", "........", "........", EpisodePlace.Destination, 0)]   // la box limite ses réponses : la suite répond
    public void Outage_is_located_at_the_first_device_that_stops_replying(string box, string provider, string relay, EpisodePlace place, int hop)
    {
        var outage = new SignalEpisode(EpisodeKind.Loss, 2000, 5000, 16, 16);

        Assert.Equal(new EpisodeLocation(place, hop), EpisodeLocator.Locate(outage, KnownPath(), Rounds(box, provider, relay)));
    }

    [Fact]
    public void Nothing_is_concluded_without_enough_measurements()
    {
        var rounds = Rounds("........", "........", "........");
        var single = new SignalEpisode(EpisodeKind.Loss, 2100, 2100, 1, 1);
        var sparse = new SignalEpisode(EpisodeKind.Loss, 1000, 6000, 4, 26);
        var outage = new SignalEpisode(EpisodeKind.Loss, 2000, 5000, 16, 16);

        Assert.Equal(EpisodePlace.Unknown, EpisodeLocator.Locate(single, KnownPath(), rounds).Place);
        Assert.Equal(EpisodePlace.Unknown, EpisodeLocator.Locate(sparse, KnownPath(), rounds).Place);
        Assert.Equal(EpisodePlace.Unknown, EpisodeLocator.Locate(outage, null, rounds).Place);
        Assert.Equal(EpisodePlace.Unknown, EpisodeLocator.Locate(outage, KnownPath(), _ => null).Place);
    }

    [Fact]
    public void Pings_that_could_not_be_sent_point_to_the_computer()
    {
        var episode = Assert.Single(Episodes("..nnnn")).Episode;

        Assert.Equal(EpisodePlace.Computer, EpisodeLocator.Locate(episode, null, _ => null).Place);
    }

    // Pings partis au même instant que ceux de la destination : ils situent même une perte isolée, sans relevé du chemin.
    [Theory]
    [InlineData("..x..", "..x..", "..x..", EpisodePlace.Gateway, 1)]
    [InlineData(".....", "..x..", "..x..", EpisodePlace.Path, 2)]
    [InlineData(".....", ".....", "..x..", EpisodePlace.Internet, 0)]
    [InlineData(".....", ".....", ".....", EpisodePlace.Destination, 0)]
    [InlineData("..x..", ".....", ".....", EpisodePlace.Destination, 0)]   // la box limite ses réponses : la suite répond
    [InlineData(".....", "xxxxx", "..x..", EpisodePlace.Internet, 0)]       // l'opérateur ignore le ping
    [InlineData("xxxxx", ".....", "..x..", EpisodePlace.Internet, 0)]       // la box ignore le ping
    [InlineData("xxxxx", "xxxxx", "..x..", EpisodePlace.Unknown, 0)]        // Internet seul : rien ne disculpe la box
    [InlineData(".....", "xxxxx", "xxxxx", EpisodePlace.Unknown, 0)]        // après la box, rien ne répond jamais
    public void Points_pinged_at_the_same_moment_locate_a_single_loss(string box, string provider, string internet, EpisodePlace place, int hop)
    {
        var episode = Assert.Single(Episodes("..x..")).Episode;

        Assert.Equal(new EpisodeLocation(place, hop),
            EpisodeLocator.Locate(episode, null, _ => null, Pings("..x.."), Points(box, provider, internet)));
    }

    [Fact]
    public void Destination_alone_becomes_internet_when_the_reference_falls_too()
    {
        var pattern = Ok(10) + new string('x', 16) + Ok(10);   // 2 à 5 s
        var episode = Assert.Single(Episodes(pattern)).Episode;
        var rounds = Rounds("........", "........", "........");

        Assert.Equal(EpisodePlace.Internet, EpisodeLocator.Locate(episode, KnownPath(), rounds, Pings(pattern), Points(Ok(36), Ok(36), pattern)).Place);
        Assert.Equal(EpisodePlace.Destination, EpisodeLocator.Locate(episode, KnownPath(), rounds, Pings(pattern), Points(Ok(36), Ok(36), Ok(36))).Place);
    }

    [Fact]
    public void Point_discovered_after_the_loss_says_nothing()
    {
        var episode = Assert.Single(Episodes(".x...")).Episode;
        var late = Point(TestPointRole.Internet, "1.1.1.1", ".....", firstSequence: 3);

        Assert.Equal(EpisodePlace.Unknown, EpisodeLocator.Locate(episode, null, _ => null, Pings(".x..."), [late]).Place);
    }
}
