using PacketWatch.App.Settings;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Statistics;
using PacketWatch.Core.Tests.Lot26;
using PacketWatch.Core.Wifi;
using System.Net;

namespace PacketWatch.Core.Tests.AppViewModels;

/// <summary>« Derniers tests » de l'accueil : fichier, ajout, relance, effacement.</summary>
public sealed class RecentTestsTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "PacketWatch.Tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private static RecentTest Test(string destination, int minute, string? saved = null) =>
        new() { Destination = destination, StartedAt = Noon.AddMinutes(minute), DurationMs = 60_000, LossPercent = 0, SavedPath = saved };

    // ── Fichier ──────────────────────────────────────────────────────────

    [Fact]
    public void List_survives_a_restart_most_recent_first_and_is_limited()
    {
        for (var i = 0; i < RecentTestsStore.MaxTests + 3; i++) new RecentTestsStore(_folder).Add(Test($"10.0.0.{i}", i));

        var read = new RecentTestsStore(_folder).Load();
        Assert.Equal(RecentTestsStore.MaxTests, read.Count);
        Assert.Equal("10.0.0.12", read[0].Destination);
        Assert.Single(Directory.GetFiles(_folder));   // pas de fichier temporaire oublié
    }

    [Fact]
    public void Same_destination_keeps_its_last_test_and_the_saved_ones()
    {
        var store = new RecentTestsStore(_folder);
        store.Add(Test("exemple.fr", 0));
        store.Add(Test("EXEMPLE.FR", 1, "a.pwtest"));
        Assert.Equal([1, 2], store.Add(Test("exemple.fr", 2)).Select(t => (t.StartedAt - Noon).Minutes).Order());
        Assert.Equal(2, store.Add(Test("exemple.fr", 0)).Count);                        // onglet plus ancien fermé après coup
        Assert.Equal(3, store.Add(Test("exemple.fr:443", 3)).Count);                    // autre port : autre test
        var updated = store.Add(Test("exemple.fr:443", 3) with { DurationMs = 90_000 });
        Assert.Equal((3, 90_000), (updated.Count, updated[0].DurationMs));
    }

    [Fact]
    public void Unreadable_file_gives_an_empty_list_and_clear_deletes_it()
    {
        Directory.CreateDirectory(_folder);
        var store = new RecentTestsStore(_folder);
        File.WriteAllText(store.FilePath!, "{ abîmé");
        Assert.Empty(store.Load());

        store.Add(Test("10.0.0.1", 0));
        store.Clear();
        Assert.False(File.Exists(store.FilePath));
        Assert.Empty(store.Load());
        new RecentTestsStore(Path.Combine(_folder, "absent")).Clear();
    }

    // ── Ligne ────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null, false, StabilityState.Unknown, "Ethernet · sans mesure")]
    [InlineData(0.0, false, StabilityState.Stable, "Ethernet · perte 0 %")]
    [InlineData(0.7, false, StabilityState.MinorInstability, "Ethernet · perte 0,7 %")]
    [InlineData(40.0, false, StabilityState.MajorInstability, "Ethernet · perte 40 %")]
    [InlineData(0.0, true, StabilityState.MajorInstability, "Ethernet · port bloqué")]
    public void Row_shows_the_result(double? loss, bool isBlocked, StabilityState state, string text)
    {
        var row = new RecentTestViewModel(Test("exemple.fr", 0) with { LossPercent = loss, IsPortBlocked = isBlocked, UsedCard = "Ethernet" }, false, Noon);
        Assert.Equal((state, text, "Relancer"), (row.State, row.ResultText, row.RestartText));
    }

    [Theory]
    [InlineData(0, "aujourd'hui 09:30")]
    [InlineData(1, "hier 09:30")]
    [InlineData(5, "17/12/2026 09:30")]
    public void Day_is_relative(int daysAgo, string expected)
    {
        var now = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.FromHours(1));
        Assert.Equal(expected, RecentTestViewModel.Day(now.AddDays(-daysAgo).AddHours(-2.5), now));
    }

    // ── Fenêtre ──────────────────────────────────────────────────────────

    private sealed class Silent : INearbyTargetsProvider, IWifiScanner
    {
        public Task<NearbyTargetsSnapshot> GetTargetsAsync(IPAddress? reference, CancellationToken cancellationToken) =>
            new TaskCompletionSource<NearbyTargetsSnapshot>().Task.WaitAsync(cancellationToken);
        public Task<WifiScanResult> ScanAsync(bool refresh, CancellationToken cancellationToken) =>
            new TaskCompletionSource<WifiScanResult>().Task.WaitAsync(cancellationToken);
    }

    private sealed class NoService : PacketWatch.Core.Service.IServiceTester
    {
        public Task<PacketWatch.Core.Service.ServiceReport> RunAsync(PacketWatch.Core.Service.ServiceTarget target, PacketWatch.Core.Service.ServiceTestOptions options,
            IProgress<PacketWatch.Core.Service.ServiceStepResult>? progress = null, CancellationToken cancellationToken = default) =>
            new TaskCompletionSource<PacketWatch.Core.Service.ServiceReport>().Task.WaitAsync(cancellationToken);
    }

    private MainWindowViewModel Window(TestTabsTests.FakeFactory factory, string? savePath = null) => new(factory, a => a(), null, new Silent(), new Silent(), null,
        new TestTabsTests.StubCatalog(true), serviceTester: new NoService(), pickSavePath: _ => Task.FromResult(savePath), recentTests: new RecentTestsStore(_folder));

    private static async Task<TestTabViewModel> Run(MainWindowViewModel vm, string destination)
    {
        vm.Home.Destination = destination;
        await vm.Home.TestCommand.ExecuteAsync(null);
        return Assert.IsType<TestTabViewModel>(vm.SelectedTab);
    }

    [Fact]
    public async Task Home_starts_the_test_in_a_tab_and_lists_it_with_its_port()
    {
        var factory = new TestTabsTests.FakeFactory();
        await using var vm = Window(factory);
        await vm.Home.TestCommand.ExecuteAsync(null);   // rien à tester
        Assert.Empty(vm.TestTabs);

        var tab = await Run(vm, " srv.lan:1433 ");
        Assert.Equal("srv.lan", factory.Sessions[0].Options.Destination);
        Assert.Equal("", vm.Home.Destination);

        vm.SelectedTab = vm.HomeTab;
        var row = Assert.Single(vm.Home.Recent.Tests);
        Assert.Equal(("srv.lan:1433", "Voir le test"), (row.Destination, row.RestartText));
        await vm.Home.Recent.RestartCommand.ExecuteAsync(row);
        Assert.Same(tab, vm.SelectedTab);   // en cours : pas de second test

        await tab.StopCommand.ExecuteAsync(null);
        row = Assert.Single(vm.Home.Recent.Tests);
        Assert.Equal("Relancer", row.RestartText);
        await vm.Home.Recent.RestartCommand.ExecuteAsync(row);
        Assert.Equal(2, factory.Sessions.Count);
        Assert.Equal("srv.lan:1433", Assert.Single(vm.Home.Recent.Tests).Destination);
    }

    [Fact]
    public async Task Web_address_is_kept_without_its_path()
    {
        await using var vm = Window(new TestTabsTests.FakeFactory());
        await Run(vm, "https://exemple.fr/compte?jeton=secret");
        Assert.Equal("exemple.fr:443", Assert.Single(vm.Home.Recent.Tests).Destination);
        Assert.DoesNotContain("secret", File.ReadAllText(Path.Combine(_folder, "recent-tests.json")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Saved_test_can_be_reopened_and_the_reopened_one_is_not_listed_again()
    {
        var file = Path.Combine(_folder, "essai.pwtest");
        Directory.CreateDirectory(_folder);
        await using var vm = Window(new TestTabsTests.FakeFactory(), file);
        var tab = await Run(vm, "8.8.8.8");
        Assert.False(Assert.Single(vm.Home.Recent.Tests).CanReopen);
        await tab.SaveCommand.ExecuteAsync(null);

        var row = Assert.Single(vm.Home.Recent.Tests);
        Assert.True(row.CanReopen);
        await vm.Home.Recent.ReopenCommand.ExecuteAsync(row);
        Assert.True(Assert.IsType<TestTabViewModel>(vm.SelectedTab).IsReopened);
        Assert.Single(vm.Home.Recent.Tests);

        File.Delete(file);
        vm.SelectedTab = vm.HomeTab;
        Assert.False(Assert.Single(vm.Home.Recent.Tests).CanReopen);
    }

    [Fact]
    public async Task Cleared_test_does_not_come_back_when_its_tab_closes()
    {
        var vm = Window(new TestTabsTests.FakeFactory());
        await Run(vm, "8.8.8.8");
        vm.Home.Recent.ClearCommand.Execute(null);
        Assert.False(vm.Home.Recent.HasTests);

        await vm.DisposeAsync();
        Assert.Empty(new RecentTestsStore(_folder).Load());
    }
}
