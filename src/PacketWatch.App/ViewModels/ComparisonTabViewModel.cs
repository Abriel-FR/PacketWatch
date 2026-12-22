using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PacketWatch.Core.Analysis;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Saving;

namespace PacketWatch.App.ViewModels;

/// <summary>Un des deux tests d'une comparaison, lu dans un fichier <c>.pwtest</c>. Seules ses mesures restent en mémoire.</summary>
public sealed partial class ComparisonSlotViewModel : ObservableObject
{
    private readonly Func<Task<string?>> _pickTestFile;
    private readonly Action _changed;

    internal ComparisonSlotViewModel(string label, Func<Task<string?>> pickTestFile, Action changed)
    {
        Label = label;
        _pickTestFile = pickTestFile;
        _changed = changed;
        Show(null, null);
    }

    /// <summary>« Avant » ou « Après ».</summary>
    public string Label { get; }

    public TestMeasures? Measures { get; private set; }

    /// <summary>Fichier d'origine ; <c>null</c> sans test.</summary>
    [ObservableProperty] public partial string? FilePath { get; private set; }

    [ObservableProperty] public partial bool IsLoaded { get; private set; }
    [ObservableProperty] public partial string Destination { get; private set; } = "";
    [ObservableProperty] public partial string Details { get; private set; } = "";

    /// <summary>Conclusion du test seul, la même que dans son onglet.</summary>
    [ObservableProperty] public partial string Synthesis { get; private set; } = "";

    [ObservableProperty] public partial RecapTone Tone { get; private set; }
    [ObservableProperty] public partial string? Error { get; private set; }
    [ObservableProperty] public partial string PickText { get; private set; } = "";

    /// <summary>« Choisir un test… » ou « Changer… ». Un fichier refusé laisse le test déjà choisi en place.</summary>
    [RelayCommand]
    private async Task PickAsync()
    {
        string? path;
        try
        {
            path = await _pickTestFile();
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : choix d'un test à comparer : {0}", ex);
            return;
        }

        if (path is not null) await LoadAsync(path);
    }

    internal async Task LoadAsync(string path)
    {
        var (measures, error) = await Task.Run(() =>
        {
            var reading = TestFile.Read(path);
            return (reading.Session is { } session ? TestMeasures.From(session) : null, reading.Error);
        });
        if (measures is null)
        {
            Error = MainWindowViewModel.ReadingErrorMessage(error, path);
            return;
        }

        Show(measures, path);
        _changed();
    }

    /// <summary>Échange le contenu des deux emplacements.</summary>
    internal void SwapWith(ComparisonSlotViewModel other)
    {
        var (measures, path) = (Measures, FilePath);
        Show(other.Measures, other.FilePath);
        other.Show(measures, path);
        _changed();
    }

    internal void Show(TestMeasures? measures, string? path)
    {
        Measures = measures;
        FilePath = path;
        Error = null;
        IsLoaded = measures is not null;
        Destination = measures?.Destination ?? "";
        Details = measures is null ? "" : TestComparison.Details(measures);
        Synthesis = measures?.Synthesis.Headline ?? "";
        Tone = measures?.Synthesis.Tone ?? RecapTone.Neutral;
        PickText = measures is null ? Lang.T("Choisir un test…", "Choose a test…") : Lang.T("Changer…", "Change…");
    }
}

/// <summary>Onglet « Comparaison » (sprint 6) : deux tests enregistrés, avant et après un changement. Rien n'est envoyé sur le réseau.</summary>
public sealed partial class ComparisonTabViewModel : TabViewModel
{
    internal ComparisonTabViewModel(Func<Task<string?>> pickTestFile)
    {
        Before = new ComparisonSlotViewModel(Lang.T("Avant", "Before"), pickTestFile, Refresh);
        After = new ComparisonSlotViewModel(Lang.T("Après", "After"), pickTestFile, Refresh);
        Refresh();
    }

    public override bool IsClosable => true;

    public ComparisonSlotViewModel Before { get; }
    public ComparisonSlotViewModel After { get; }

    /// <summary>Comparaison ; <c>null</c> tant qu'il manque un test.</summary>
    [ObservableProperty] public partial ComparisonResult? Result { get; private set; }

    /// <summary>Le résultat affiché vient d'être copié.</summary>
    [ObservableProperty] public partial bool IsCopied { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SwapCommand))]
    public partial bool CanSwap { get; private set; }

    [RelayCommand(CanExecute = nameof(CanSwap))]
    private void Swap() => Before.SwapWith(After);

    /// <summary>Comparaison en texte, pour le presse-papiers ; <c>null</c> sans comparaison.</summary>
    public string? CopyText() =>
        Result is { } result && Before.Measures is { } before && After.Measures is { } after ? TestComparison.ToText(before, after, result) : null;

    internal void Refresh()
    {
        var (before, after) = (Before.Measures, After.Measures);
        IsCopied = false;
        CanSwap = before is not null || after is not null;
        Result = before is not null && after is not null ? TestComparison.Compare(before, after) : null;
        Title = (after ?? before) is { } any
            ? Lang.T($"Avant / après · {any.Destination}", $"Before / after · {any.Destination}")
            : Lang.T("Comparaison", "Comparison");
        TabTooltip = Result is { } result ? $"{Title} — {result.Headline}" : Lang.T("Comparaison de deux tests enregistrés", "Comparison of two saved tests");
    }
}
