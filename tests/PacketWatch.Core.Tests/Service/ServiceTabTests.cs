using System.Net;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Service;
using PacketWatch.Core.Statistics;
using PacketWatch.Core.Wifi;
using static PacketWatch.Core.Tests.Lot26.TestTabsTests;

namespace PacketWatch.Core.Tests.Service;

/// <summary>Sprint 4 : onglet « Tester un service » (ouverture, conclusion, arrêt, textes).</summary>
public class ServiceTabTests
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
        public async Task<ServiceReport> RunAsync(ServiceTarget target, AddressFamilyPreference family, int pingTimeoutMs,
                                                  IProgress<ServiceStepResult>? progress, CancellationToken cancellationToken)
        {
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

    private static MainWindowViewModel Window(IServiceTester tester) =>
        new(new FakeFactory(), a => a(), nearbyTargets: new NoTargets(), wifiScanner: new NoWifi(),
            interfaces: new StubCatalog(true), serviceTester: tester);

    private static ServiceTabViewModel Open(MainWindowViewModel vm)
    {
        vm.NewServiceCommand.Execute(null);
        return Assert.IsType<ServiceTabViewModel>(vm.SelectedTab);
    }

    [Fact]
    public async Task Blocking_step_is_shown_with_a_lead()
    {
        var vm = Window(new FakeTester(Steps(ServiceStepStatus.Ok, ServiceIssue.PortTimeout, ServiceStepStatus.NotRun)));
        var tab = Open(vm);
        tab.Address = "srv-01:3389";

        await tab.RunCommand.ExecuteAsync(null);

        Assert.Equal("srv-01:3389", tab.Title);
        Assert.Equal("3389", tab.Port);
        Assert.Equal("Bloqué à l'étape Port · port 3389 : aucune réponse", tab.Verdict);
        Assert.Contains("pare-feu", tab.Advice, StringComparison.Ordinal);
        Assert.True(tab.IsServiceBlocked);
        Assert.Equal(StabilityState.MajorInstability, tab.Dot);
        Assert.Equal("adresse trouvée : 192.0.2.10", tab.Steps[0].Detail);
        Assert.Equal("8 ms", tab.Steps[0].Elapsed);
        Assert.True(tab.Steps[2].IsFailed);
        Assert.Equal("non testé", tab.Steps[3].Detail);
        await vm.DisposeAsync();
    }

    [Fact]
    public async Task Silent_ping_is_explained_when_the_service_replies()
    {
        using var _ = Lang.Scope(UiLanguage.English);
        var vm = Window(new FakeTester(Steps(ServiceStepStatus.Warning, ServiceIssue.None, ServiceStepStatus.Ok)));
        var tab = Open(vm);
        tab.Address = "https://example.com/page";

        await tab.RunCommand.ExecuteAsync(null);

        Assert.Equal("The service example.com:443 replies", tab.Verdict);
        Assert.Contains("many servers ignore pings", tab.Advice, StringComparison.Ordinal);
        Assert.True(tab.IsServiceOk);
        Assert.Equal(StabilityState.Stable, tab.Dot);
        await vm.DisposeAsync();
    }

    [Fact]
    public async Task Invalid_input_does_not_start_anything()
    {
        var vm = Window(new FakeTester());
        var tab = Open(vm);

        await tab.RunCommand.ExecuteAsync(null);

        Assert.NotNull(tab.InputError);
        Assert.False(tab.HasState);
        Assert.Null(tab.Verdict);
        await vm.DisposeAsync();
    }

    [Fact]
    public async Task Stop_and_close_interrupt_the_test()
    {
        var vm = Window(new FakeTester());
        var tab = Open(vm);
        tab.Address = "exemple.fr";

        var run = tab.RunCommand.ExecuteAsync(null);
        Assert.True(tab.IsRunning);
        Assert.True(tab.Steps[0].IsRunning);
        tab.StopCommand.Execute(null);
        await run;
        Assert.False(tab.IsRunning);
        Assert.Equal("Test arrêté.", tab.Verdict);

        run = tab.RunCommand.ExecuteAsync(null);
        await vm.CloseTabCommand.ExecuteAsync(tab);
        await run;
        Assert.Null(vm.PendingClose);
        Assert.DoesNotContain(tab, vm.Tabs);
        await vm.DisposeAsync();
    }

    [Fact]
    public async Task Service_tabs_count_in_the_limit()
    {
        var vm = Window(new FakeTester());
        for (var i = 0; i < MainWindowViewModel.MaxTestTabs; i++) Open(vm);

        Assert.False(vm.NewServiceCommand.CanExecute(null));
        Assert.Null(vm.OpenTestTab("8.8.8.8", null));
        await vm.DisposeAsync();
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
            Assert.False(string.IsNullOrWhiteSpace(ServiceText.Detail(failed, 443)), issue.ToString());

            var steps = Steps(ServiceStepStatus.Ok, ServiceIssue.None, ServiceStepStatus.Ok);
            steps[3] = failed;
            Assert.False(string.IsNullOrWhiteSpace(ServiceText.Advice(new ServiceReport(target, steps))), issue.ToString());
        }
    }
}
