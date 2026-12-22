using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Service;
using PacketWatch.Core.Statistics;

namespace PacketWatch.App.ViewModels;

/// <summary>Une ligne de l'onglet « Tester un service » : DNS, ping, port ou HTTPS.</summary>
public sealed partial class ServiceStepViewModel(ServiceStep step) : ObservableObject
{
    public ServiceStep Step { get; } = step;

    public string Name { get; } = ServiceText.StepName(step);

    public string Question { get; } = ServiceText.StepQuestion(step);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning), nameof(IsOk), nameof(IsWarning), nameof(IsFailed))]
    public partial ServiceStepStatus Status { get; private set; }

    /// <summary>Ce que l'étape a constaté ; vide avant le premier test.</summary>
    [ObservableProperty] public partial string Detail { get; private set; } = "";

    [ObservableProperty] public partial string Elapsed { get; private set; } = "";

    public bool IsRunning => Status == ServiceStepStatus.Running;
    public bool IsOk => Status == ServiceStepStatus.Ok;
    public bool IsWarning => Status == ServiceStepStatus.Warning;
    public bool IsFailed => Status == ServiceStepStatus.Failed;

    internal void Show(ServiceStepResult result, int port)
    {
        Status = result.Status;
        Detail = ServiceText.Detail(result, port);
        Elapsed = ServiceText.Elapsed(result);
    }

    internal void Clear()
    {
        Status = ServiceStepStatus.NotRun;
        Detail = Elapsed = "";
    }
}

/// <summary>
/// Sprint 4 : onglet « Tester un service ». Teste une fois DNS, ping, port puis HTTPS, et montre l'étape qui bloque.
/// Compte dans la limite d'onglets ; rien à exporter, donc fermé sans confirmation.
/// </summary>
public sealed partial class ServiceTabViewModel : TabViewModel, IAsyncDisposable
{
    private readonly IServiceTester _tester;
    private readonly Action<Action> _postToUi;
    private readonly TestTabShared _shared;
    private CancellationTokenSource? _run;
    private bool _disposed;

    internal ServiceTabViewModel(IServiceTester tester, Action<Action> postToUi, TestTabShared shared)
    {
        _tester = tester;
        _postToUi = postToUi;
        _shared = shared;
        Title = DefaultTitle;
        TabTooltip = Lang.T("DNS, ping, port et HTTPS d'un service", "DNS, ping, port and HTTPS of a service");
    }

    internal static string DefaultTitle => Lang.T("Tester un service", "Test a service");

    public override bool IsClosable => true;

    /// <summary>Demande de focus sur l'adresse (onglet ouvert par « + »), consommée par la vue.</summary>
    public bool WantsFocus { get; internal set; }

    /// <summary>Nom, IP ou adresse <c>https://</c>.</summary>
    [ObservableProperty] public partial string Address { get; set; } = "";

    [ObservableProperty] public partial string Port { get; set; } = "443";

    [ObservableProperty] public partial string? InputError { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    [NotifyCanExecuteChangedFor(nameof(StopCommand))]
    public partial bool IsRunning { get; private set; }

    public bool CanEdit => !IsRunning;

    public IReadOnlyList<ServiceStepViewModel> Steps { get; } = [.. Enum.GetValues<ServiceStep>().Select(s => new ServiceStepViewModel(s))];

    /// <summary>Conclusion : « Bloqué à l'étape Port · … » ; <c>null</c> avant la fin du test.</summary>
    [ObservableProperty] public partial string? Verdict { get; private set; }

    /// <summary>Piste à suivre.</summary>
    [ObservableProperty] public partial string? Advice { get; private set; }

    [ObservableProperty] public partial bool IsServiceOk { get; private set; }

    [ObservableProperty] public partial bool IsServiceBlocked { get; private set; }

    /// <summary>« Tester » : nouvelle série d'étapes, à la place de la précédente.</summary>
    [RelayCommand]
    private async Task RunAsync()
    {
        if (_disposed) return;
        var target = ServiceTarget.Parse(Address, Port, out var error);
        InputError = target is null ? ServiceText.InputError(error) : null;
        if (target is null) return;

        using var run = new CancellationTokenSource();
        _run = run;
        IsRunning = true;
        Port = target.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);   // port écrit dans l'adresse
        Title = target.Label;
        TabTooltip = $"{DefaultTitle} · {target.Label}";
        ShowConclusion(null, null);
        foreach (var step in Steps) step.Clear();
        HasState = true;
        Stability = StabilityState.Outage;   // pastille grise pendant le test

        try
        {
            var progress = new StepProgress(result => _postToUi(() =>
            {
                if (ReferenceEquals(_run, run)) Steps[(int)result.Step].Show(result, target.Port);
            }));
            var report = await _tester.RunAsync(target, _shared.Family, _shared.TimeoutMs, progress, run.Token);
            foreach (var step in report.Steps) Steps[(int)step.Step].Show(step, target.Port);
            ShowConclusion(ServiceText.Verdict(report), ServiceText.Advice(report), blocked: report.Blocking is not null);
        }
        catch (OperationCanceledException)
        {
            Abandon(Lang.T("Test arrêté.", "Test stopped."));
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : test d'un service : {0}", ex);
            Abandon(Lang.T("Le test a échoué : erreur inattendue.", "The test failed: unexpected error."));
        }
        finally
        {
            _run = null;
            IsRunning = false;
        }
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Stop() => _run?.Cancel();

    /// <summary>Fin sans bilan : les étapes déjà faites restent affichées.</summary>
    private void Abandon(string message)
    {
        foreach (var step in Steps)
        {
            if (step.Status is ServiceStepStatus.Running or ServiceStepStatus.NotRun)
                step.Show(new ServiceStepResult(step.Step, ServiceStepStatus.NotRun), 0);
        }
        ShowConclusion(message, null);
        HasState = false;
    }

    private void ShowConclusion(string? verdict, string? advice, bool? blocked = null)
    {
        Verdict = verdict;
        Advice = advice;
        IsServiceOk = blocked == false;
        IsServiceBlocked = blocked == true;
        if (blocked is { } b) Stability = b ? StabilityState.MajorInstability : StabilityState.Stable;
    }

    /// <summary>Fermeture de l'onglet : le test en cours est arrêté.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _run?.Cancel();
        if (RunCommand.ExecutionTask is { } task) await task;
    }

    /// <summary>Sans <see cref="Progress{T}"/>, qui dépend du contexte de synchronisation : l'ordre des étapes est conservé.</summary>
    private sealed class StepProgress(Action<ServiceStepResult> report) : IProgress<ServiceStepResult>
    {
        public void Report(ServiceStepResult value) => report(value);
    }
}
