using PacketWatch.Core.Analysis;
using PacketWatch.Core.Host;
using PacketWatch.Core.Localization;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;
using static PacketWatch.Core.Tests.Analysis.RecapFixtures;

namespace PacketWatch.Core.Tests.Analysis;

/// <summary>Textes de « Ce qui s'est passé » et de la « Synthèse ».</summary>
public sealed class TestRecapTests
{
    private static StatisticsSnapshot Stats(int received, int lost, int streak = 1) =>
        new(received + lost, received, lost, 4, 11, 187, streak, 0, 2.4);

    private static LocatedEpisode Loss(int seconds, int count, EpisodePlace place, int hop = 0) =>
        new(new SignalEpisode(EpisodeKind.Loss, seconds * 1000, seconds * 1000 + (count - 1) * 200, count, count), new EpisodeLocation(place, hop));

    private static RecapInput Input(StatisticsSnapshot statistics, params LocatedEpisode[] episodes) =>
        new(Info, statistics) { Episodes = episodes, Path = KnownPath() };

    // ── Ce qui s'est passé ───────────────────────────────────────────────

    [Fact]
    public void Items_are_listed_from_the_most_recent_with_their_place()
    {
        var speed = new HostEvent(T0.AddSeconds(30), HostEventKind.SpeedChanged, "eth", "1 Gb/s", "100 Mb/s");
        var input = Input(Stats(1515, 5), Loss(26, 4, EpisodePlace.Gateway, 1), Loss(100, 1, EpisodePlace.Unknown)) with
        {
            Correlation = new HostCorrelation([], [new HostEventImpact(speed, 4)], null),
            Markers = [new SessionMarker(10, 2000, MarkerKind.Paused), new SessionMarker(20, 60000, MarkerKind.NetworkLost)],
        };

        var items = TestRecap.Items(input);

        Assert.Equal(["1 perte", "Réseau perdu", "Vitesse changée", "4 pertes d'affilée"], items.Select(i => i.Title));
        Assert.Equal("Trop brève pour être située sur la route.", items[0].Detail);
        Assert.Equal("1 Gb/s → 100 Mb/s, 4 pertes dans les 5 s", items[2].Detail);
        Assert.True(items[2].IsHostEvent);
        Assert.Equal("Dès la box, premier équipement de la route.", items[3].Detail);
    }

    [Fact]
    public void Long_tests_keep_the_latest_items()
    {
        var episodes = Enumerable.Range(0, 200).Select(i => Loss(i * 10, 1, EpisodePlace.Unknown)).ToArray();

        var items = TestRecap.Items(Input(Stats(9800, 200), episodes));

        Assert.Equal(TestRecap.MaxItems, items.Count);
        Assert.Equal(1_990_000, items[0].OffsetMs);
    }

    // ── Synthèse ─────────────────────────────────────────────────────────

    [Fact]
    public void Test_without_loss_is_normal()
    {
        var s = TestRecap.Synthesis(Input(Stats(300, 0)));

        Assert.Equal(RecapTone.Good, s.Tone);
        Assert.Equal("Aucune anomalie.", s.Headline);
        Assert.Equal("300 pings envoyés, aucune perte.", s.Text);
    }

    [Fact]
    public void Outage_from_the_router_starts_at_home()
    {
        var s = TestRecap.Synthesis(Input(Stats(1515, 5), Loss(26, 4, EpisodePlace.Gateway, 1), Loss(100, 1, EpisodePlace.Unknown)));

        Assert.Equal("La coupure commence chez vous.", s.Headline);
        Assert.StartsWith("À 14:05:26, la box ne répondait plus non plus.", s.Text);
        Assert.Equal("1 autre perte n'entre pas dans cette explication.", s.Note);
    }

    [Fact]
    public void Outage_further_along_names_the_device()
    {
        var s = TestRecap.Synthesis(Input(Stats(500, 20), Loss(10, 10, EpisodePlace.Path, 2), Loss(60, 10, EpisodePlace.Path, 2)));

        Assert.Equal("La coupure commence en cours de route.", s.Headline);
        Assert.StartsWith("À 2 reprises, la dernière à 14:06:00, plus rien ne répondait à partir de l'équipement 2 (203.0.113.1).", s.Text);
        Assert.Null(s.Note);
    }

    [Fact]
    public void Outage_of_the_destination_alone_clears_the_route()
    {
        var s = TestRecap.Synthesis(Input(Stats(500, 10), Loss(10, 10, EpisodePlace.Destination)));

        Assert.Equal("Le problème est du côté de la destination.", s.Headline);
    }

    [Fact]
    public void Scattered_places_give_no_single_culprit()
    {
        var s = TestRecap.Synthesis(Input(Stats(500, 30), Loss(10, 10, EpisodePlace.Destination),
            Loss(60, 10, EpisodePlace.Path, 2), Loss(120, 10, EpisodePlace.Gateway, 1)));

        Assert.Equal("Des coupures à plusieurs endroits.", s.Headline);
    }

    [Fact]
    public void Probable_cause_on_the_computer_comes_first()
    {
        var down = new HostEvent(T0.AddSeconds(9), HostEventKind.LinkDown, "eth");
        var s = TestRecap.Synthesis(Input(Stats(500, 10), Loss(10, 10, EpisodePlace.Gateway, 1)) with
        {
            Correlation = new HostCorrelation([new LossSeries(50, 5, 10000, down), new LossSeries(80, 5, 16000, down)], [], HostEventCategory.Link),
        });

        Assert.Equal("Le problème vient probablement de ce poste.", s.Headline);
        Assert.Equal("Cause probable : lien réseau. 2 séries de pertes, toutes précédées d'un événement du poste (5 s). Vérifiez le câble et le port de la box.", s.Text);
    }

    [Fact]
    public void Isolated_losses_are_not_dramatic_but_frequent_ones_ask_for_more_data()
    {
        Assert.Equal("Quelques pertes isolées.", TestRecap.Synthesis(Input(Stats(1000, 2), Loss(5, 1, EpisodePlace.Unknown))).Headline);
        Assert.Equal("Des pertes, sans origine visible.", TestRecap.Synthesis(Input(Stats(100, 20), Loss(5, 1, EpisodePlace.Unknown))).Headline);
    }

    [Theory]
    [InlineData(EpisodePlace.Gateway, "La box a perdu les siens")]
    [InlineData(EpisodePlace.Destination, "Le reste de la route répondait")]
    [InlineData(EpisodePlace.Internet, "La liste ci-dessus")]
    public void Isolated_loss_says_where_it_happened_without_blaming(EpisodePlace place, string where)
    {
        var s = TestRecap.Synthesis(Input(Stats(1000, 1), Loss(5, 1, place)));

        Assert.Equal((RecapTone.Warning, "Une perte isolée."), (s.Tone, s.Headline));
        Assert.Contains(where, s.Text);
    }

    [Fact]
    public void Outage_of_the_whole_internet_is_beyond_the_router()
    {
        var input = Input(Stats(500, 10, 10), Loss(10, 10, EpisodePlace.Internet));

        Assert.Equal("Après la box : Internet ne répondait pas non plus.", TestRecap.Items(input)[0].Detail);
        Assert.Equal("La coupure est après votre box.", TestRecap.Synthesis(input).Headline);
    }

    [Fact]
    public void Steady_losses_use_the_last_minute_of_the_path()
    {
        var s = TestRecap.Synthesis(Input(Stats(100, 12), Loss(5, 1, EpisodePlace.Unknown)) with
        {
            Path = KnownPath(new PathFinding(PathFindingKind.LossFromHop, 2, 12, 11)),
        });

        Assert.Equal("Les pertes commencent en cours de route.", s.Headline);
        Assert.Contains("la destination perd 11 %, et les pertes commencent à l'équipement 2 (203.0.113.1).", s.Text);
    }

    [Fact]
    public void Silent_destination_suggests_the_service_line()
    {
        var s = TestRecap.Synthesis(Input(Stats(0, 50, 50), Loss(0, 50, EpisodePlace.Destination)));

        Assert.Equal("La destination ne répond pas au ping.", s.Headline);
        Assert.Contains("« Service »", s.Text);
    }

    [Fact]
    public void Router_that_limits_its_replies_is_explained_in_the_note()
    {
        var s = TestRecap.Synthesis(Input(Stats(300, 0)) with { Path = KnownPath(new PathFinding(PathFindingKind.NotPropagated, 3, 40, 0)) });

        Assert.Equal("Aucune anomalie.", s.Headline);
        Assert.StartsWith("L'équipement 3 (198.51.100.68) limite ses réponses au ping", s.Note);
    }

    [Fact]
    public void Texts_exist_in_english()
    {
        using var _ = Lang.Scope(UiLanguage.English);

        Assert.Equal("The outage starts on your side.", TestRecap.Synthesis(Input(Stats(500, 4), Loss(26, 4, EpisodePlace.Gateway, 1))).Headline);
        Assert.Equal("4 losses in a row", Assert.Single(TestRecap.Items(Input(Stats(500, 4), Loss(26, 4, EpisodePlace.Gateway, 1)))).Title);
    }
}
