using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PacketWatch.App.Settings;
using PacketWatch.Core.Export;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Statistics;

namespace PacketWatch.App.ViewModels;

/// <summary>« Derniers tests » de l'accueil. À utiliser sur le thread UI.</summary>
public sealed partial class RecentTestsViewModel : ObservableObject
{
    private readonly RecentTestsStore _store;
    private readonly Func<RecentTest, Task> _restart;
    private readonly Func<string, Task> _reopen;
    private readonly Func<RecentTest, bool> _isRunning;
    private DateTimeOffset _clearedAt = DateTimeOffset.MinValue;

    /// <param name="store">Liste conservée d'un lancement à l'autre.</param>
    /// <param name="restart">Relance un test, ou revient à son onglet s'il est en cours.</param>
    /// <param name="reopen">Rouvre un fichier enregistré.</param>
    /// <param name="isRunning">Le test est en cours dans un onglet.</param>
    public RecentTestsViewModel(RecentTestsStore store, Func<RecentTest, Task> restart, Func<string, Task> reopen, Func<RecentTest, bool> isRunning)
    {
        _store = store;
        _restart = restart;
        _reopen = reopen;
        _isRunning = isRunning;
        Refresh();
    }

    public ObservableCollection<RecentTestViewModel> Tests { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ClearCommand))]
    public partial bool HasTests { get; private set; }

    /// <summary>Relit la liste : heures relatives, fichiers déplacés, tests en cours.</summary>
    public void Refresh() => Show(_store.Load());

    /// <summary>Ajoute les tests ou met à jour leur ligne.</summary>
    internal void Note(params IReadOnlyList<RecentTest> tests)
    {
        // Un test effacé de la liste n'y revient pas à la fermeture de son onglet.
        RecentTest[] kept = [.. tests.Where(t => t.StartedAt > _clearedAt)];
        if (kept.Length > 0) Show(_store.Add(kept));
    }

    private void Show(IReadOnlyList<RecentTest> tests)
    {
        Tests.Clear();
        foreach (var test in tests) Tests.Add(new RecentTestViewModel(test, _isRunning(test), DateTimeOffset.Now));
        HasTests = Tests.Count > 0;
    }

    /// <summary>« Effacer la liste » : les fichiers enregistrés ne sont pas touchés.</summary>
    [RelayCommand(CanExecute = nameof(HasTests))]
    private void Clear()
    {
        _clearedAt = DateTimeOffset.Now;
        _store.Clear();
        Refresh();
    }

    [RelayCommand]
    private Task RestartAsync(RecentTestViewModel? test) => test is null ? Task.CompletedTask : _restart(test.Test);

    [RelayCommand]
    private Task ReopenAsync(RecentTestViewModel? test) => test?.Test.SavedPath is { } path ? _reopen(path) : Task.CompletedTask;
}

/// <summary>Une ligne de « Derniers tests ».</summary>
public sealed class RecentTestViewModel
{
    internal RecentTestViewModel(RecentTest test, bool isRunning, DateTimeOffset now)
    {
        Test = test;
        Destination = test.Destination;
        State = test.IsPortBlocked ? StabilityState.MajorInstability : test.LossPercent switch
        {
            null => StabilityState.Unknown,
            0 => StabilityState.Stable,
            { } loss when loss <= StabilityThresholds.Default.MajorLossPercent => StabilityState.MinorInstability,
            _ => StabilityState.MajorInstability,
        };
        var result = test.IsPortBlocked ? Lang.T("port bloqué", "port blocked")
            : test.LossPercent is { } percent ? Lang.T($"perte {ReportFormat.ShortPercent(percent)}", $"loss {ReportFormat.ShortPercent(percent)}")
            : Lang.T("sans mesure", "no measurement");
        ResultText = string.Join(" · ", new[] { test.UsedCard ?? test.Card, result }.Where(p => !string.IsNullOrEmpty(p)));
        WhenText = Day(test.StartedAt.ToLocalTime(), now.ToLocalTime()) + " · "
            + (isRunning ? Lang.T("en cours", "running") : ReportFormat.Duration(test.DurationMs));
        CanReopen = test.SavedPath is not null && File.Exists(test.SavedPath);
        RestartText = isRunning ? Lang.T("Voir le test", "View test") : Lang.T("Relancer", "Run again");
        Tooltip = CanReopen ? test.Destination + Environment.NewLine + test.SavedPath : test.Destination;
    }

    public RecentTest Test { get; }
    public string Destination { get; }

    /// <summary>Couleur de la pastille, d'après la perte sur tout le test.</summary>
    public StabilityState State { get; }

    /// <summary>« Ethernet · perte 0,7 % ».</summary>
    public string ResultText { get; }

    /// <summary>« aujourd'hui 14:02 · 12 min ».</summary>
    public string WhenText { get; }

    /// <summary>Le test a été enregistré et son fichier est toujours là.</summary>
    public bool CanReopen { get; }

    public string RestartText { get; }
    public string Tooltip { get; }

    internal static string Day(DateTimeOffset at, DateTimeOffset now)
    {
        var day = (now.Date - at.Date).Days switch
        {
            0 => Lang.T("aujourd'hui", "today"),
            1 => Lang.T("hier", "yesterday"),
            _ => at.ToString(ReportFormat.DatePattern, ReportFormat.Culture),
        };
        return $"{day} {at:HH:mm}";
    }
}
