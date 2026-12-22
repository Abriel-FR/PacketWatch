using System.Net;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Analysis;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Saving;
using PacketWatch.Core.Session;
using PacketWatch.Core.Tests.Lot26;
using static PacketWatch.Core.Tests.Analysis.RecapFixtures;

namespace PacketWatch.Core.Tests.Analysis;

/// <summary>Sprint 6 : comparaison de deux tests enregistrés, avant et après un changement.</summary>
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

    private static SavedSession Session(string pattern, int startMinutes = 0, int intervalMs = 200, SessionInfo? info = null, params SessionMarker[] markers)
    {
        var pings = Pings(pattern);
        var samples = Enumerable.Range(0, pings.Count).Select(i => pings[i] with { OffsetMs = i * intervalMs }).ToArray();
        info ??= Info;
        return new SavedSession(new TestFileData(TestFile.Format, TestFile.Version, T0,
            new SessionOptions(info.Destination) { Probe = new ProbeOptions { IntervalMs = intervalMs } },
            info with { StartedAt = T0.AddMinutes(startMinutes) }, SampleColumns.From(0, samples), markers, [], null, null), "test.pwtest");
    }

    private static TestMeasures Measures(string pattern, int startMinutes = 0, int intervalMs = 200, SessionInfo? info = null, params SessionMarker[] markers) =>
        TestMeasures.From(Session(pattern, startMinutes, intervalMs, info, markers));

    private static ComparisonResult Compare(string before, string after) => TestComparison.Compare(Measures(before), Measures(after, 60));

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
        Assert.Equal(("3,00 %", "0,00 %", "−3,00 pt · mieux"), (Row(result, "Perte").Before, Row(result, "Perte").After, Row(result, "Perte").Change));
        Assert.Equal("10 (60 par heure)", Row(result, "Coupures").Before);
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
        Assert.StartsWith("Avant : 1 coupure et 2,00 % de perte en 10 min. Après : aucune coupure et 0,00 % de perte en 10 min.", result.Text, StringComparison.Ordinal);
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
    [InlineData(200, 3000, "Le test « avant » est trop court.")]
    [InlineData(3000, 200, "Le test « après » est trop court.")]
    [InlineData(200, 200, "Les deux tests sont trop courts.")]
    public void Short_tests_give_no_conclusion(int before, int after, string reason)
    {
        var result = Compare(new string('x', before), new string('.', after));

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
        Assert.Equal("Le problème n'a pas disparu. Synthèse du test « après » : Ce poste a perdu le réseau.", result.Note);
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
            "Le test « avant » est plus récent", "Destinations différentes (exemple.fr et 192.168.1.254)", "Un test est sur le réseau local",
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
        var (before, after) = (Measures(TenOutages), Measures(Clean, 60));

        var text = TestComparison.ToText(before, after, TestComparison.Compare(before, after));

        Assert.StartsWith("PacketWatch · before / after comparison", text, StringComparison.Ordinal);
        Assert.Contains("The connection is better after.", text, StringComparison.Ordinal);
        Assert.Contains("Loss: 3.00% → 0.00% (−3.00 pt · better)", text, StringComparison.Ordinal);
        Assert.Contains("Nothing abnormal.", text, StringComparison.Ordinal);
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
        var picks = new Queue<string?>([Save("avant.pwtest", TenOutages, 0), null, Save("après.pwtest", Clean, 60)]);
        await using var vm = new MainWindowViewModel(new TestTabsTests.FakeFactory(), a => a(), interfaces: new TestTabsTests.StubCatalog(true),
            pickTestFile: () => Task.FromResult(picks.Dequeue()));
        vm.CompareCommand.Execute(null);
        var tab = Assert.IsType<ComparisonTabViewModel>(vm.SelectedTab);
        Assert.Equal("Comparaison", tab.Title);
        Assert.False(tab.SwapCommand.CanExecute(null));

        await tab.Before.PickCommand.ExecuteAsync(null);
        await tab.After.PickCommand.ExecuteAsync(null);   // boîte annulée
        Assert.Null(tab.Result);
        await tab.After.PickCommand.ExecuteAsync(null);

        Assert.Equal(ComparisonVerdict.Better, tab.Result!.Verdict);
        Assert.Equal("Avant / après · exemple.fr", tab.Title);
        Assert.Contains("10 min · 3000 pings", tab.Before.Details, StringComparison.Ordinal);
        Assert.Contains("La connexion est meilleure après.", tab.CopyText(), StringComparison.Ordinal);

        tab.SwapCommand.Execute(null);
        Assert.Equal(ComparisonVerdict.Worse, tab.Result!.Verdict);
        Assert.StartsWith("Le test « avant » est plus récent", Assert.Single(tab.Result.Warnings), StringComparison.Ordinal);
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
        await tab.Before.LoadAsync(Save("avant.pwtest", TenOutages, 0));

        await tab.Before.LoadAsync(wrong);

        Assert.Contains("« autre.pwtest » n'est pas un test PacketWatch", tab.Before.Error, StringComparison.Ordinal);
        Assert.True(tab.Before.IsLoaded);
        Assert.NotNull(tab.Before.Measures);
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
