using System.Net;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Analysis;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Localization;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Saving;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;
using PacketWatch.Core.Tests.Lot26;
using static PacketWatch.Core.Tests.Analysis.RecapFixtures;

namespace PacketWatch.Core.Tests.Analysis;

/// <summary>Sprint 6 : comparaison d'un test enregistré à un test de référence.</summary>
public sealed class TestComparisonTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pw-compare-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>10 min à 200 ms, sans rien à signaler.</summary>
    private static readonly string Clean = new('.', 3000);

    /// <summary>10 min avec 10 coupures de 9 pings : 3 % de perte.</summary>
    private static readonly string TenOutages = Cycle(10, 291, 9, 'x');

    private static string Cycle(int times, int good, int bad, char symbol) =>
        string.Concat(Enumerable.Repeat(new string('.', good) + new string(symbol, bad), times));

    private static SavedSession Session(string pattern, int startMinutes = 0, int intervalMs = 200, SessionInfo? info = null,
        IReadOnlyList<SessionMarker>? markers = null, IReadOnlyList<PointData>? points = null)
    {
        var pings = Pings(pattern);
        var samples = Enumerable.Range(0, pings.Count).Select(i => pings[i] with { OffsetMs = i * intervalMs }).ToArray();
        info ??= Info;
        return new SavedSession(new TestFileData(TestFile.Format, TestFile.Version, T0,
            new SessionOptions(info.Destination) { Probe = new ProbeOptions { IntervalMs = intervalMs } },
            info with { StartedAt = T0.AddMinutes(startMinutes) }, SampleColumns.From(0, samples), markers ?? [], points ?? [], null, null), "test.pwtest");
    }

    private static TestMeasures Measures(string pattern, int startMinutes = 0, int intervalMs = 200, SessionInfo? info = null, params SessionMarker[] markers) =>
        TestMeasures.From(Session(pattern, startMinutes, intervalMs, info, markers));

    private static ComparisonResult Compare(string reference, string compared) => TestComparison.Compare(Measures(reference), Measures(compared, 60));

    private static ComparisonRow Row(ComparisonResult result, string label) => result.Rows.Single(r => r.Label.StartsWith(label, StringComparison.Ordinal));

    // ── Mesures ──────────────────────────────────────────────────────────

    [Fact]
    public void Measures_count_outages_and_the_time_really_measured()
    {
        var m = Measures(TenOutages + "..xx..L..x");

        Assert.Equal((602_000, 10, 12, 1), (m.MeasuredMs, m.Outages, m.LossRuns, m.Slow));
        Assert.Equal(1800, m.LongestOutageMs);
        Assert.Equal("Ethernet", m.Card);
    }

    [Fact]
    public void Network_lost_by_the_computer_is_one_outage_with_the_losses_around_it()
    {
        var m = Measures(new string('.', 495) + "nnnnn" + new string('.', 500), markers:
        [
            new SessionMarker(500, 100_000, MarkerKind.NetworkLost),
            new SessionMarker(500, 130_000, MarkerKind.NetworkRestored),
        ]);

        Assert.Equal((1, 31_000), (m.Outages, m.LongestOutageMs));
    }

    // ── Conclusion ───────────────────────────────────────────────────────

    [Fact]
    public void Outages_that_disappear_are_an_improvement()
    {
        var result = Compare(TenOutages, Clean);

        Assert.Equal((ComparisonVerdict.Better, RecapTone.Good), (result.Verdict, result.Tone));
        Assert.Equal("La perte passe de 3,00 % à 0,00 %. Les coupures passent de 60 à 0 par heure.", result.Text);
        Assert.Null(result.Note);
        Assert.Empty(result.Warnings);
        Assert.Equal(("3,00 %", "0,00 %", "−3,00 pt · mieux"), (Row(result, "Perte").Reference, Row(result, "Perte").Compared, Row(result, "Perte").Change));
        Assert.Equal("10 (60 par heure)", Row(result, "Coupures").Reference);
    }

    [Fact]
    public void Outages_that_appear_make_it_worse()
    {
        var result = Compare(Clean, TenOutages);

        Assert.Equal((ComparisonVerdict.Worse, RecapTone.Bad), (result.Verdict, result.Tone));
        Assert.Equal("+3,00 pt · moins bien", Row(result, "Perte").Change);
    }

    [Fact]
    public void Similar_tests_show_no_clear_difference()
    {
        Assert.Equal(ComparisonVerdict.Same, Compare(Clean, Clean).Verdict);
        Assert.Equal(ComparisonVerdict.Same, Compare(TenOutages, Cycle(11, 264, 8, 'x')).Verdict);
        Assert.Equal(ComparisonVerdict.Same, Compare(Clean, Clean[1..] + "x").Verdict);   // une perte isolée est banale
    }

    [Fact]
    public void Fewer_losses_but_slower_replies_are_mixed()
    {
        var result = Compare(TenOutages, new string('L', 3000));

        Assert.Equal((ComparisonVerdict.Mixed, RecapTone.Warning), (result.Verdict, result.Tone));
        Assert.Contains("La latence moyenne passe de 12 ms à 400 ms.", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void One_outage_is_not_enough_to_conclude()
    {
        var result = Compare(new string('.', 2940) + new string('x', 60), Clean);

        Assert.Equal(ComparisonVerdict.Unconfirmed, result.Verdict);
        Assert.StartsWith("Référence : 1 coupure et 2,00 % de perte en 10 min. Comparé : aucune coupure et 0,00 % de perte en 10 min.", result.Text, StringComparison.Ordinal);
        Assert.EndsWith("à confirmer", Row(result, "Coupures").Change, StringComparison.Ordinal);
    }

    /// <summary>3 coupures en une heure : un test de 5 min sans coupure ne prouve rien.</summary>
    [Fact]
    public void Rare_outages_missing_from_a_short_test_are_not_an_improvement()
    {
        var result = Compare(Cycle(3, 5950, 50, 'x'), new string('.', 1500));

        Assert.Equal(ComparisonVerdict.Unconfirmed, result.Verdict);
        Assert.Contains("Durées différentes (1 h 00 min et 5 min)", Assert.Single(result.Warnings), StringComparison.Ordinal);
    }

    [Fact]
    public void Destination_that_stops_replying_is_worse_even_in_one_series()
    {
        Assert.Equal(ComparisonVerdict.Worse, Compare(Clean, new string('x', 3000)).Verdict);
        Assert.Equal(ComparisonVerdict.Better, Compare(new string('x', 3000), TenOutages).Verdict);
    }

    [Theory]
    [InlineData(200, 3000, "Le test de référence est trop court.")]
    [InlineData(3000, 200, "Le test comparé est trop court.")]
    [InlineData(200, 200, "Les deux tests sont trop courts.")]
    public void Short_tests_give_no_conclusion(int reference, int compared, string reason)
    {
        var result = Compare(new string('x', reference), new string('.', compared));

        Assert.Equal((ComparisonVerdict.NotEnoughData, RecapTone.Neutral), (result.Verdict, result.Tone));
        Assert.StartsWith(reason, result.Text, StringComparison.Ordinal);
        Assert.All(result.Rows, r => Assert.Equal(ComparisonTrend.None, r.Trend));
    }

    [Fact]
    public void Silent_destination_cannot_be_compared()
    {
        var result = Compare(new string('x', 3000), new string('x', 3000));

        Assert.Equal((ComparisonVerdict.NotEnoughData, "Aucune réponse dans les deux tests."), (result.Verdict, result.Headline));
    }

    [Fact]
    public void Improvement_that_leaves_a_problem_says_so()
    {
        var result = Compare(Cycle(10, 200, 100, 'n'), Cycle(10, 290, 10, 'n'));

        Assert.Equal(ComparisonVerdict.Better, result.Verdict);
        Assert.Equal("Le problème n'a pas disparu. Synthèse du test comparé : Ce poste a perdu le réseau.", result.Note);
    }

    // ── Où ça change ─────────────────────────────────────────────────────

    private static PathSnapshot Route(params PathHop[] hops) => new(PathState.Stopped, Info.TargetAddress, hops, 60, true, 0, 0, []);

    private static TestMeasures WithPoints(string destination, string box, string provider, string internet, int startMinutes = 0) =>
        TestMeasures.From(Session(destination, startMinutes, points: [.. Points(box, provider, internet)
            .Select(p => new PointData(p.Role, p.Address, p.Profile, p.Hop, SampleColumns.From(0, Copy(p.Results))))]));

    private static ProbeResult[] Copy(IResultStore results)
    {
        var copy = new ProbeResult[results.Count];
        results.CopyTo(0, copy);
        return copy;
    }

    [Theory]
    [InlineData(true, true, true, "chez vous", 0)]
    [InlineData(false, true, true, "chez l'opérateur", 1)]
    [InlineData(false, false, true, "après l'opérateur", 2)]
    [InlineData(false, false, false, "du côté de la destination", 3)]
    public void First_point_with_the_same_change_tells_where_it_is(bool box, bool provider, bool internet, string place, int source)
    {
        string For(bool isHit) => isHit ? TenOutages : Clean;
        var (hit, clean) = (WithPoints(TenOutages, For(box), For(provider), For(internet)), WithPoints(Clean, Clean, Clean, Clean, 60));

        var better = TestComparison.Compare(hit, clean);
        var worse = TestComparison.Compare(clean, hit with { StartedAt = clean.StartedAt.AddHours(1) });

        Assert.Equal($"Le test comparé est meilleur, et le changement est {place}.", better.Headline);
        Assert.Equal($"Le test comparé est moins bon, et le changement est {place}.", worse.Headline);
        Assert.Equal(["Box", "Opérateur", "Internet", "Destination"], better.Points.Select(p => p.Name));
        Assert.Equal(source, better.Points.ToList().FindIndex(p => p.IsSource));
        Assert.All(better.Points.Skip(source + 1), p => Assert.Equal("même écart", p.Status));
        Assert.All(better.Points.Take(source), p => Assert.Equal("sans changement net", p.Status));
        Assert.Equal(("3,00 %", "0,00 %"), (better.Points[3].ReferenceLoss, better.Points[3].ComparedLoss));
        Assert.True(better.Points[3].IsLast);
    }

    [Fact]
    public void A_smaller_change_does_not_explain_the_one_of_the_destination()
    {
        var result = TestComparison.Compare(WithPoints(TenOutages, Cycle(10, 299, 1, 'x'), TenOutages, TenOutages), WithPoints(Clean, Clean, Clean, Clean, 60));

        Assert.True(result.Points[1].IsSource);
        Assert.Equal("mieux", result.Points[0].Status);
    }

    [Fact]
    public void A_silent_router_leaves_the_place_uncertain()
    {
        var silent = new string('x', 3000);
        var result = TestComparison.Compare(WithPoints(TenOutages, silent, TenOutages, TenOutages), WithPoints(Clean, silent, Clean, Clean, 60));

        Assert.Equal("Le test comparé est meilleur.", result.Headline);
        Assert.Contains("Premier point qui montre cet écart : Opérateur (perte : 3,00 %, puis 0,00 %).", result.Text, StringComparison.Ordinal);
        Assert.Equal(("ne répond pas au ping", "—"), (result.Points[0].Status, result.Points[0].ReferenceLoss));
        Assert.Equal("premier point qui change", result.Points[1].Status);
    }

    [Fact]
    public void Similar_tests_have_no_place()
    {
        var result = TestComparison.Compare(WithPoints(Clean, TenOutages, Clean, Clean), WithPoints(Clean, Clean, Clean, Clean, 60));

        Assert.Equal("Pas de différence nette.", result.Headline);
        Assert.DoesNotContain(result.Points, p => p.IsSource);
        Assert.Empty(Compare(TenOutages, Clean).Points);
    }

    // ── Chemins ──────────────────────────────────────────────────────────

    private static ComparisonRoute Routes(PathSnapshot reference, PathSnapshot compared) =>
        TestComparison.Compare(Measures(Clean) with { Path = reference }, Measures(Clean, 60) with { Path = compared }).Route!;

    [Fact]
    public void Same_route_shows_the_devices_that_became_slower()
    {
        var route = Routes(KnownPath(), Route(Hop(1, "192.168.1.254", HopRole.Gateway, rtt: 2), Hop(2, "203.0.113.1", rtt: 40),
            Hop(3, "198.51.100.68", rtt: 10), Hop(4, "192.0.2.10", HopRole.Destination, rtt: 3)));

        Assert.Equal("Même route dans les deux tests.", route.Hint);
        Assert.Equal(["identique", "plus lent", "identique", "plus rapide"], route.Rows.Select(r => r.Change));
        Assert.Equal(("Box", "Relais", "Destination"), (route.Rows[0].Reference!.Name, route.Rows[2].Reference!.Name, route.Rows[3].Compared!.Name));
    }

    [Fact]
    public void Replaced_gone_and_added_devices_are_aligned()
    {
        var shorter = Route(Hop(1, "192.168.1.1", HopRole.Gateway), Hop(2, "198.51.100.68"), Hop(3, "192.0.2.10", HopRole.Destination, rtt: 11));

        var gone = Routes(KnownPath(), shorter);
        Assert.Equal(["remplacé", "disparu", "identique", "identique"], gone.Rows.Select(r => r.Change));
        Assert.Null(gone.Rows[1].Compared);
        Assert.StartsWith("2 équipements différents.", gone.Hint, StringComparison.Ordinal);

        var added = Routes(shorter, KnownPath());
        Assert.Equal(["remplacé", "apparu", "identique", "identique"], added.Rows.Select(r => r.Change));
        Assert.Null(added.Rows[1].Reference);
    }

    [Fact]
    public void Silent_devices_are_not_differences()
    {
        var route = Routes(KnownPath(), Route(Hop(1, "192.168.1.254", HopRole.Gateway, rtt: 2), Hop(2, null, silent: true),
            Hop(3, "198.51.100.68", rtt: 9), Hop(4, "192.0.2.10", HopRole.Destination, rtt: 11)));

        Assert.Equal("Même route dans les deux tests.", route.Hint);
        Assert.Equal(["identique", "", "identique", "identique"], route.Rows.Select(r => r.Change));
        Assert.Equal("Muet", route.Rows[1].Compared!.Name);
    }

    [Fact]
    public void A_path_that_stops_early_is_not_called_different()
    {
        var route = Routes(KnownPath(), Route(Hop(1, "192.168.1.254", HopRole.Gateway, rtt: 2), Hop(2, "203.0.113.1", rtt: 6)) with { DestinationReached = false });

        Assert.Equal(["identique", "identique", "", ""], route.Rows.Select(r => r.Change));
        Assert.Contains("la fin de la route n'est pas comparée", route.Hint, StringComparison.Ordinal);
    }

    // ── Courbes ──────────────────────────────────────────────────────────

    [Fact]
    public void Curve_keeps_latency_and_every_loss_in_few_points()
    {
        var curve = Measures(TenOutages).Curve;

        Assert.Equal((1000, 600, 600_000), (curve.StepMs, curve.Points.Count, curve.DurationMs));
        Assert.Equal(90, curve.Points.Sum(p => p.Lost));
        Assert.Equal(10, curve.Outages.Count);
        Assert.Equal(12, curve.At(0)!.Value.AvgMs);
        Assert.Null(curve.At(600_000));
        Assert.True(Measures(new string('.', 20_000)).Curve.Points.Count <= TestCurve.MaxPoints);
    }

    [Fact]
    public void Curve_is_cut_where_nothing_came_back()
    {
        var curve = Measures(new string('.', 500) + new string('x', 50) + new string('.', 500)).Curve;

        Assert.False(curve.Connects(0));
        Assert.True(curve.Connects(1));
        var lost = curve.Points.ToList().FindIndex(p => p.AvgMs is null);
        Assert.False(curve.Connects(lost));
        Assert.True(curve.IsOutage(105_000));
    }

    // ── Avertissements et texte ──────────────────────────────────────────

    [Fact]
    public void Tests_that_differ_are_compared_with_warnings()
    {
        var other = Info with
        {
            Destination = "192.168.1.254",
            TargetAddress = IPAddress.Parse("192.168.1.254"),
            Profile = ThresholdProfile.Lan,
            Route = new RouteInfo(IPAddress.Parse("192.168.1.60"), "Wi-Fi", "Intel", InterfaceKind.WiFi),
        };

        var result = TestComparison.Compare(Measures(Clean, 60), Measures(Clean, 0, 1000, other));

        string[] expected =
        [
            "Le test de référence est plus récent", "Destinations différentes (exemple.fr et 192.168.1.254)", "Un test est sur le réseau local",
            "Durées différentes (10 min et 50 min)", "Intervalles différents (200 et 1000 ms)", "Cartes réseau différentes (Ethernet et Wi-Fi)",
        ];
        Assert.Equal(expected.Length, result.Warnings.Count);
        Assert.All(expected.Zip(result.Warnings), pair => Assert.StartsWith(pair.First, pair.Second, StringComparison.Ordinal));
        Assert.Equal(ComparisonTrend.None, Row(result, "Réponses lentes").Trend);
    }

    [Fact]
    public void Same_file_twice_is_reported()
    {
        var m = Measures(TenOutages);

        Assert.Equal(["Les deux fichiers contiennent le même test."], TestComparison.Compare(m, m).Warnings);
    }

    [Fact]
    public void Result_exists_in_english_and_as_text()
    {
        using var _ = Lang.Scope(UiLanguage.English);
        var (reference, compared) = (Measures(TenOutages), Measures(Clean, 60));

        var text = TestComparison.ToText(reference, compared, TestComparison.Compare(reference, compared));

        Assert.StartsWith("PacketWatch · comparison of two tests", text, StringComparison.Ordinal);
        Assert.Contains("The compared test is better.", text, StringComparison.Ordinal);
        Assert.Contains("Loss: 3.00% → 0.00% (−3.00 pt · better)", text, StringComparison.Ordinal);
        Assert.Contains("Nothing abnormal.", text, StringComparison.Ordinal);

        (reference, compared) = (WithPoints(TenOutages, TenOutages, Clean, Clean) with { Path = KnownPath() }, WithPoints(Clean, Clean, Clean, Clean, 60) with { Path = KnownPath() });
        text = TestComparison.ToText(reference, compared, TestComparison.Compare(reference, compared));
        Assert.Contains("- Router (192.168.1.254): loss 3.00% → 0.00%, latency 12 ms → 12 ms · The change is here", text, StringComparison.Ordinal);
        Assert.Contains("- 2. Provider 203.0.113.1 | 2. Provider 203.0.113.1 · same", text, StringComparison.Ordinal);
    }

    // ── Onglet ───────────────────────────────────────────────────────────

    private string Save(string name, string pattern, int startMinutes)
    {
        var path = Path.Combine(_dir, name);
        Assert.True(TestFile.Write(Session(pattern, startMinutes), path).Success);
        return path;
    }

    [Fact]
    public async Task Tab_compares_two_files_and_swaps_them()
    {
        var picks = new Queue<string?>([Save("reference.pwtest", TenOutages, 0), null, Save("compare.pwtest", Clean, 60)]);
        await using var vm = new MainWindowViewModel(new TestTabsTests.FakeFactory(), a => a(), interfaces: new TestTabsTests.StubCatalog(true),
            pickTestFile: () => Task.FromResult(picks.Dequeue()));
        vm.CompareCommand.Execute(null);
        var tab = Assert.IsType<ComparisonTabViewModel>(vm.SelectedTab);
        Assert.Equal("Comparaison", tab.Title);
        Assert.False(tab.SwapCommand.CanExecute(null));

        await tab.Reference.PickCommand.ExecuteAsync(null);
        await tab.Compared.PickCommand.ExecuteAsync(null);   // boîte annulée
        Assert.Null(tab.Result);
        await tab.Compared.PickCommand.ExecuteAsync(null);

        Assert.Equal(ComparisonVerdict.Better, tab.Result!.Verdict);
        Assert.Equal("Comparaison · exemple.fr", tab.Title);
        Assert.Contains("10 min · 3000 pings", tab.Reference.Details, StringComparison.Ordinal);
        Assert.Contains("Le test comparé est meilleur.", tab.CopyText(), StringComparison.Ordinal);

        tab.SwapCommand.Execute(null);
        Assert.Equal(ComparisonVerdict.Worse, tab.Result!.Verdict);
        Assert.StartsWith("Le test de référence est plus récent", Assert.Single(tab.Result.Warnings), StringComparison.Ordinal);
        Assert.Empty(vm.TestTabs);

        await vm.CloseTabCommand.ExecuteAsync(tab);
        Assert.Same(vm.NearbyTab, Assert.Single(vm.Tabs));
        Assert.Same(vm.NearbyTab, vm.SelectedTab);
    }

    [Fact]
    public async Task Refused_file_keeps_the_test_already_chosen()
    {
        var wrong = Path.Combine(_dir, "autre.pwtest");
        File.WriteAllText(wrong, "pas un test");
        var tab = new ComparisonTabViewModel(() => Task.FromResult<string?>(null));
        await tab.Reference.LoadAsync(Save("reference.pwtest", TenOutages, 0));

        await tab.Reference.LoadAsync(wrong);

        Assert.Contains("« autre.pwtest » n'est pas un test PacketWatch", tab.Reference.Error, StringComparison.Ordinal);
        Assert.True(tab.Reference.IsLoaded);
        Assert.NotNull(tab.Reference.Measures);
    }

    /// <summary>Changer de langue rouvre la fenêtre : la comparaison affichée serait perdue.</summary>
    [Fact]
    public async Task Open_comparison_delays_the_language_change()
    {
        var switched = false;
        await using var vm = new MainWindowViewModel(new TestTabsTests.FakeFactory(), a => a(), interfaces: new TestTabsTests.StubCatalog(true),
            switchLanguage: _ => switched = true, pickTestFile: () => Task.FromResult<string?>(null));
        vm.CompareCommand.Execute(null);

        vm.ToggleLanguageCommand.Execute(null);

        Assert.False(switched);
        Assert.Contains("prochain lancement", vm.Notice, StringComparison.Ordinal);
    }
}
