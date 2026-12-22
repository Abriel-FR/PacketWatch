using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Service;

namespace PacketWatch.App.ViewModels;

/// <summary>Une étape de la ligne « Service » : DNS, ping, port ou HTTPS.</summary>
public sealed partial class ServiceStepViewModel(ServiceStep step) : ObservableObject
{
    public ServiceStep Step { get; } = step;

    public string Name { get; } = ServiceText.StepName(step);

    /// <summary>Infobulle : question à laquelle répond l'étape.</summary>
    public string Question { get; } = ServiceText.StepQuestion(step);

    /// <summary>Séparateur « › » après l'étape.</summary>
    public bool HasNext { get; } = step != ServiceStep.Https;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning), nameof(IsOk), nameof(IsWarning), nameof(IsFailed))]
    public partial ServiceStepStatus Status { get; private set; }

    /// <summary>« 15 ms », « aucune réponse », « code 200 · certificat jusqu'au 14/03/2027 ».</summary>
    [ObservableProperty] public partial string Detail { get; private set; } = "";

    public bool IsRunning => Status == ServiceStepStatus.Running;
    public bool IsOk => Status == ServiceStepStatus.Ok;
    public bool IsWarning => Status == ServiceStepStatus.Warning;
    public bool IsFailed => Status == ServiceStepStatus.Failed;

    internal void Show(ServiceStepResult result)
    {
        Status = result.Status;
        Detail = ServiceText.Detail(result);
    }
}

/// <summary>
/// Sprint 4 : ligne « Service » d'un onglet de test, au-dessus de la grille. Teste une fois DNS, ping, port puis HTTPS vers la
/// destination du test, et montre l'étape qui bloque. Sans port, rien n'est envoyé : le test reste un simple ping.
/// </summary>
public sealed partial class ServiceLineViewModel : ObservableObject
{
    private readonly IServiceTester _tester;
    private readonly Action<Action> _postToUi;
    private CancellationTokenSource? _run;
    private ServiceTarget? _last;   // dernier service testé : garde le https:// d'un port inhabituel

    /// <param name="tester">Test d'un service.</param>
    /// <param name="postToUi">Planifie une action sur le thread UI.</param>
    /// <param name="retest">« Tester » : relance vers la destination du test affiché (fourni par l'onglet).</param>
    internal ServiceLineViewModel(IServiceTester tester, Action<Action> postToUi, Func<Task> retest)
    {
        _tester = tester;
        _postToUi = postToUi;
        _retest = retest;
    }

    private readonly Func<Task> _retest;

    /// <summary>Port montré estompé dans le champ vide.</summary>
    public static string DefaultPort { get; } = ServiceTarget.DefaultPort.ToString(CultureInfo.InvariantCulture);

    /// <summary>Port à tester ; vide = pas de test au démarrage, et port 443 (estompé dans le champ) pour « Tester ».</summary>
    [ObservableProperty] public partial string Port { get; set; } = "";

    /// <summary>Les étapes remplacent l'invitation à saisir un port.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ButtonText))]
    public partial bool HasSteps { get; private set; }

    /// <summary>« Tester » disponible : un test a été démarré et aucun test de service n'est en cours.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RetestCommand))]
    public partial bool CanRetest { get; private set; }

    public string ButtonText => HasSteps ? Lang.T("Retester", "Test again") : Lang.T("Tester", "Test");

    public IReadOnlyList<ServiceStepViewModel> Steps { get; } = [.. Enum.GetValues<ServiceStep>().Select(s => new ServiceStepViewModel(s))];

    /// <summary>Conclusion courte : « Le service répond », « Pare-feu probable », ou port invalide.</summary>
    [ObservableProperty] public partial string? Verdict { get; private set; }

    /// <summary>Infobulle de la conclusion : ce qui bloque et piste à suivre.</summary>
    [ObservableProperty] public partial string? Advice { get; private set; }

    [ObservableProperty] public partial bool IsServiceOk { get; private set; }

    [ObservableProperty] public partial bool IsServiceBlocked { get; private set; }

    /// <summary>Test démarré dans l'onglet : le bouton devient disponible.</summary>
    internal bool HasTest
    {
        get => _hasTest;
        set
        {
            _hasTest = value;
            UpdateCanRetest();
        }
    }

    private bool _hasTest;

    [RelayCommand(CanExecute = nameof(CanRetest))]
    private Task RetestAsync() => _retest();

    /// <summary>
    /// Service demandé par la destination (<c>srv:3389</c>, <c>https://…</c>) ou le champ « Port » ; <c>null</c> si aucun n'est
    /// demandé, ou si la saisie est invalide. Un port écrit dans la destination est repris dans le champ. Avec
    /// <paramref name="useDefaultPort"/>, un champ vide vaut 443 et reste vide : le port saisi ensuite le remplace.
    /// </summary>
    internal ServiceTarget? Read(string? destination, bool useDefaultPort = false)
    {
        Clear();
        var isDefault = useDefaultPort && string.IsNullOrWhiteSpace(Port);
        var target = ServiceTarget.Parse(destination, isDefault ? DefaultPort : Port, out var error);
        if (target is null)
        {
            if (error == ServiceInputError.InvalidPort && !string.IsNullOrWhiteSpace(Port)) ShowInvalidPort();
            return null;
        }

        if (_last is { } last && last.Port == target.Port && last.UsesHttps
            && string.Equals(last.Host, target.Host, StringComparison.OrdinalIgnoreCase)) target = last;
        if (!isDefault) Port = target.Port.ToString(CultureInfo.InvariantCulture);
        return target;
    }

    private void ShowInvalidPort()
    {
        Verdict = Lang.T("Port : un nombre de 1 à 65535", "Port: a number from 1 to 65535");
        IsServiceBlocked = true;
    }

    /// <summary>Teste <paramref name="target"/> ; un test déjà en cours est abandonné. Ne lève pas d'exception.</summary>
    internal async Task RunAsync(ServiceTarget target, ServiceTestOptions options)
    {
        Clear();
        _last = target;
        using var run = new CancellationTokenSource();
        _run = run;
        foreach (var step in Steps) step.Show(new ServiceStepResult(step.Step, ServiceStepStatus.NotRun));
        HasSteps = true;
        UpdateCanRetest();

        try
        {
            var progress = new StepProgress(result => _postToUi(() =>
            {
                if (ReferenceEquals(_run, run)) Steps[(int)result.Step].Show(result);
            }));
            var report = await _tester.RunAsync(target, options, progress, run.Token);
            if (!ReferenceEquals(_run, run)) return;
            foreach (var step in report.Steps) Steps[(int)step.Step].Show(step);
            Verdict = ServiceText.Verdict(report);
            Advice = ServiceText.Explanation(report);
            IsServiceOk = report.Blocking is null;
            IsServiceBlocked = !IsServiceOk;
        }
        catch (OperationCanceledException)
        {
            // Arrêté ou remplacé : Clear a déjà vidé la ligne.
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : test d'un service : {0}", ex);
            if (ReferenceEquals(_run, run)) Verdict = Lang.T("Échec inattendu du test", "Unexpected test failure");
        }
        finally
        {
            if (ReferenceEquals(_run, run)) _run = null;
            UpdateCanRetest();
        }
    }

    /// <summary>Arrête le test en cours ; un résultat complet reste affiché.</summary>
    internal void Stop()
    {
        if (_run is not null) Clear();
    }

    private void Clear()
    {
        var run = _run;
        _run = null;
        run?.Cancel();
        HasSteps = false;
        Verdict = Advice = null;
        IsServiceOk = IsServiceBlocked = false;
        UpdateCanRetest();
    }

    private void UpdateCanRetest() => CanRetest = _hasTest && _run is null;

    /// <summary>Sans <see cref="Progress{T}"/>, qui dépend du contexte de synchronisation : l'ordre des étapes est conservé.</summary>
    private sealed class StepProgress(Action<ServiceStepResult> report) : IProgress<ServiceStepResult>
    {
        public void Report(ServiceStepResult value) => report(value);
    }
}
