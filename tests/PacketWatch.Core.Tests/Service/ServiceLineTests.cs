using System.Net;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Service;
using PacketWatch.Core.Session;
using PacketWatch.Core.Wifi;
using static PacketWatch.Core.Tests.Lot26.TestTabsTests;

namespace PacketWatch.Core.Tests.Service;

/// <summary>Sprint 4 : ligne « Service » du test simple (déclenchement, conclusion, arrêt, textes).</summary>
public class ServiceLineTests
{
    private sealed class NoTargets : INearbyTargetsProvider
    {
        public Task<NearbyTargetsSnapshot> GetTargetsAsync(IPAddress? reference, CancellationToken cancellationToken) =>
            new TaskCompletionSource<NearbyTargetsSnapshot>().Task.WaitAsync(cancellationToken);
    }

    private sealed class NoWifi : IWifiScanner
    {
        public Task<WifiScanResult> ScanAsync(bool refresh, CancellationToken cancellationToken) =>
            new TaskCompletionSource<WifiScanResult>().Task.WaitAsync(cancellationToken);
    }

    /// <summary>Rend les étapes données ; sans étapes, reste bloqué sur le DNS jusqu'à l'arrêt.</summary>
    private sealed class FakeTester(params ServiceStepResult[] steps) : IServiceTester
    {
        public List<(ServiceTarget Target, ServiceTestOptions Options)> Runs { get; } = [];

        public async Task<ServiceReport> RunAsync(ServiceTarget target, ServiceTestOptions options, IProgress<ServiceStepResult>? progress,
                                                  CancellationToken cancellationToken)
        {
            Runs.Add((target, options));
            progress?.Report(new ServiceStepResult(ServiceStep.Dns, ServiceStepStatus.Running));
            if (steps.Length == 0) await Task.Delay(Timeout.Infinite, cancellationToken);
            return new ServiceReport(target, steps);
        }
    }

    private static ServiceStepResult[] Steps(ServiceStepStatus ping, ServiceIssue port, ServiceStepStatus https) =>
    [
        new(ServiceStep.Dns, ServiceStepStatus.Ok) { Address = IPAddress.Parse("192.0.2.10"), ElapsedMs = 8.4 },
        new(ServiceStep.Ping, ping, ping == ServiceStepStatus.Warning ? ServiceIssue.NoPingReply : ServiceIssue.None),
        new(ServiceStep.Port, port == ServiceIssue.None ? ServiceStepStatus.Ok : ServiceStepStatus.Failed, port),
        new(ServiceStep.Https, https),
    ];

    private static readonly ServiceStepResult[] Working = Steps(ServiceStepStatus.Ok, ServiceIssue.None, ServiceStepStatus.Ok);

    private static readonly SourceInterface Card = new(
        "{11111111-1111-1111-1111-111111111111}", 13, "Ethernet", "Realtek", InterfaceKind.Ethernet, [IPAddress.Parse("192.168.1.50")]);

    private static MainWindowViewModel Window(IServiceTester tester, FakeFactory? factory = null) =>
        new(factory ?? new FakeFactory(), a => a(), nearbyTargets: new NoTargets(), wifiScanner: new NoWifi(),
            interfaces: new StubCatalog(true, Card), serviceTester: tester);

    private static async Task<TestTabViewModel> Started(MainWindowViewModel vm, string destination, string port = "", SourceInterface? card = null)
    {
        var tab = vm.OpenTestTab(destination, card)!;
        tab.Service.Port = port;
        await tab.StartCommand.ExecuteAsync(null);
        return tab;
    }

    [Fact]
    public async Task Without_port_the_test_stays_a_simple_ping()
    {
        var tester = new FakeTester(Working);
        var vm = Window(tester);
        var tab = await Started(vm, "8.8.8.8");

        Assert.Empty(tester.Runs);
        Assert.False(tab.Service.HasSteps);
        Assert.Null(tab.Service.Verdict);
        Assert.True(tab.Service.CanRetest);
        await vm.DisposeAsync();
    }

    [Theory]
    [InlineData("srv-01", "3389", "srv-01", 3389, false)]
    [InlineData("srv-01:22", "", "srv-01", 22, false)]
    [InlineData("https://srv-01/page", "", "srv-01", 443, true)]
    public async Task Service_is_tested_on_the_address_of_the_test(string destination, string port, string host, int number, bool https)
    {
        var tester = new FakeTester(Working);
        var factory = new FakeFactory();
        var vm = Window(tester, factory);
        var tab = await Started(vm, destination, port);

        var (target, options) = Assert.Single(tester.Runs);
        Assert.Equal(new ServiceTarget(host, number, https), target);
        Assert.Equal(IPAddress.Parse("10.20.30.40"), options.Address);
        Assert.Null(options.Source);
        Assert.Equal(host, Assert.Single(factory.Sessions).Options.Destination);
        Assert.StartsWith(host + " ·", tab.Title, StringComparison.Ordinal);
        Assert.Equal(number.ToString(System.Globalization.CultureInfo.InvariantCulture), tab.Service.Port);
        await vm.DisposeAsync();
    }

    [Fact]
    public async Task Chosen_card_is_used_for_the_service()
    {
        var tester = new FakeTester(Working);
        var vm = Window(tester);
        await Started(vm, "srv-01", "443", Card);

        Assert.Equal(IPAddress.Parse("192.168.1.50"), Assert.Single(tester.Runs).Options.Source);
        await vm.DisposeAsync();
    }

    [Fact]
    public async Task Blocking_step_is_shown_with_a_lead()
    {
        var vm = Window(new FakeTester(Steps(ServiceStepStatus.Ok, ServiceIssue.PortTimeout, ServiceStepStatus.NotRun)));
        var line = (await Started(vm, "srv-01:3389")).Service;

        Assert.True(line.HasSteps);
        Assert.Equal("Pare-feu probable", line.Verdict);
        Assert.StartsWith("srv-01:3389 · bloqué à l'étape Port : aucune réponse", line.Advice, StringComparison.Ordinal);
        Assert.True(line.IsServiceBlocked);
        Assert.Equal("8 ms", line.Steps[0].Detail);
        Assert.True(line.Steps[2].IsFailed);
        Assert.Equal("non testé", line.Steps[3].Detail);
        await vm.DisposeAsync();
    }

    [Fact]
    public async Task Unknown_name_is_shown_even_though_the_ping_test_cannot_start()
    {
        var tester = new FakeTester(Working);
        var vm = Window(tester, new FakeFactory { Error = StartError.ResolutionFailed });
        var tab = await Started(vm, "https://nom-inconnu.exemple.fr");

        Assert.NotNull(tab.DestinationError);
        Assert.Null(Assert.Single(tester.Runs).Options.Address);
        Assert.False(tab.Service.CanRetest);
        await vm.DisposeAsync();
    }

    [Fact]
    public async Task Silent_ping_is_explained_when_the_service_replies()
    {
        using var _ = Lang.Scope(UiLanguage.English);
        var vm = Window(new FakeTester(Steps(ServiceStepStatus.Warning, ServiceIssue.None, ServiceStepStatus.Ok)));
        var line = (await Started(vm, "https://example.com")).Service;

        Assert.Equal("The service replies", line.Verdict);
        Assert.Contains("many servers ignore pings", line.Advice, StringComparison.Ordinal);
        Assert.True(line.IsServiceOk);
        await vm.DisposeAsync();
    }

    [Fact]
    public async Task Another_port_can_be_tested_without_restarting_the_ping()
    {
        var tester = new FakeTester(Working);
        var factory = new FakeFactory();
        var vm = Window(tester, factory);
        var line = (await Started(vm, "https://srv-01:9443")).Service;

        await line.RetestCommand.ExecuteAsync(null);
        line.Port = "22";
        await line.RetestCommand.ExecuteAsync(null);
        line.Port = "abc";
        await line.RetestCommand.ExecuteAsync(null);

        Assert.Equal([new ServiceTarget("srv-01", 9443, true), new ServiceTarget("srv-01", 9443, true), new ServiceTarget("srv-01", 22, false)], tester.Runs.Select(r => r.Target));
        Assert.True(line.IsServiceBlocked);
        Assert.False(line.HasSteps);
        Assert.Single(factory.Sessions);
        await vm.DisposeAsync();
    }

    [Fact]
    public async Task Empty_field_tests_the_default_port_and_stays_empty()
    {
        var tester = new FakeTester(Working);
        var vm = Window(tester);
        var line = (await Started(vm, "srv-01")).Service;

        await line.RetestCommand.ExecuteAsync(null);

        Assert.Equal(new ServiceTarget("srv-01", 443, true), Assert.Single(tester.Runs).Target);
        Assert.Equal("443", ServiceLineViewModel.DefaultPort);
        Assert.Equal("", line.Port);
        Assert.True(line.IsServiceOk);
        await vm.DisposeAsync();
    }

    [Fact]
    public async Task Stopping_the_test_or_closing_the_tab_abandons_the_service_test()
    {
        var vm = Window(new FakeTester());
        var tab = await Started(vm, "srv-01:443");
        Assert.True(tab.Service.Steps[0].IsRunning);
        Assert.False(tab.Service.CanRetest);

        await tab.StopCommand.ExecuteAsync(null);
        Assert.False(tab.Service.HasSteps);
        Assert.True(tab.Service.CanRetest);

        var run = tab.Service.RetestCommand.ExecuteAsync(null);
        await vm.DisposeAsync();
        await run;
        Assert.False(tab.Service.CanRetest);
    }

    [Theory]
    [InlineData(UiLanguage.French)]
    [InlineData(UiLanguage.English)]
    public void Every_issue_has_a_text_and_every_blocking_one_a_lead(UiLanguage language)
    {
        using var _ = Lang.Scope(language);
        var target = new ServiceTarget("exemple.fr", 443, true);
        foreach (var issue in Enum.GetValues<ServiceIssue>().Where(i => i != ServiceIssue.None))
        {
            var failed = new ServiceStepResult(ServiceStep.Https, ServiceStepStatus.Failed, issue) { HttpStatus = 503 };
            Assert.False(string.IsNullOrWhiteSpace(ServiceText.Detail(failed)), issue.ToString());

            var steps = Steps(ServiceStepStatus.Ok, ServiceIssue.None, ServiceStepStatus.Ok);
            steps[3] = failed;
            var report = new ServiceReport(target, steps);
            Assert.False(string.IsNullOrWhiteSpace(ServiceText.Verdict(report)), issue.ToString());
            Assert.False(string.IsNullOrWhiteSpace(ServiceText.Advice(report)), issue.ToString());
        }
    }
}
