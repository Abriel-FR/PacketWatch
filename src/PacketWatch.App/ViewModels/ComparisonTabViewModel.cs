using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PacketWatch.App.Localization;
using PacketWatch.Core.Analysis;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Saving;

namespace PacketWatch.App.ViewModels;

/// <summary>Un des deux tests d'une comparaison, lu dans un fichier <c>.pwtest</c>. Le test reste en mémoire : une période se recalcule à partir de ses pings.</summary>
public sealed partial class ComparisonSlotViewModel : ObservableObject
{
    private readonly Func<Task<string?>> _pickTestFile;
    private readonly Action _changed;

    internal ComparisonSlotViewModel(bool isReference, Func<Task<string?>> pickTestFile, Action changed)
    {
        IsReference = isReference;
        Label = isReference ? Ui.Reference : Ui.Compared;
        _pickTestFile = pickTestFile;
        _changed = changed;
        Show(null, null);
    }

    /// <summary>Choisit la couleur du test, la même dans tout l'écran.</summary>
    public bool IsReference { get; }

    /// <summary>« Référence » ou « Comparé ».</summary>
    public string Label { get; }

    /// <summary>Mesures affichées : tout le test, ou la période choisie.</summary>
    public TestMeasures? Measures { get; private set; }

    /// <summary>Mesures de tout le test.</summary>
    internal TestMeasures? Whole { get; private set; }

    /// <summary>Test d'origine, pour extraire une période.</summary>
    internal SavedSession? Session { get; private set; }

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
        var (measures, session, error) = await Task.Run(() =>
        {
            var reading = TestFile.Read(path);
            return (reading.Session is { } read ? TestMeasures.From(read) : null, reading.Session, reading.Error);
        });
        if (measures is null)
        {
            Error = MainWindowViewModel.ReadingErrorMessage(error, path);
            return;
        }

        Show(measures, path, session);
        _changed();
    }

    /// <summary>Échange le contenu des deux emplacements.</summary>
    internal void SwapWith(ComparisonSlotViewModel other)
    {
        var (whole, measures, path, session) = (Whole, Measures, FilePath, Session);
        Show(other.Whole, other.FilePath, other.Session);
        ShowMeasures(other.Measures);
        other.Show(whole, path, session);
        other.ShowMeasures(measures);
    }

    internal void Show(TestMeasures? measures, string? path, SavedSession? session = null)
    {
        Whole = measures;
        Session = session;
        FilePath = path;
        Error = null;
        IsLoaded = measures is not null;
        PickText = measures is null ? Lang.T("Choisir un test…", "Choose a test…") : Lang.T("Changer…", "Change…");
        ShowMeasures(measures);
    }

    /// <summary>Même test, sur une période ou en entier.</summary>
    internal void ShowMeasures(TestMeasures? measures)
    {
        Measures = measures;
        Destination = measures?.Destination ?? "";
        Details = measures is null ? "" : TestComparison.Details(measures);
        Synthesis = measures?.Synthesis.Headline ?? "";
        Tone = measures?.Synthesis.Tone ?? RecapTone.Neutral;
    }
}

/// <summary>Onglet « Comparaison » (sprint 6) : un test de référence et un test comparé, tous deux enregistrés. Rien n'est envoyé sur le réseau.</summary>
public sealed partial class ComparisonTabViewModel : TabViewModel
{
    internal ComparisonTabViewModel(Func<Task<string?>> pickTestFile)
    {
        Reference = new ComparisonSlotViewModel(true, pickTestFile, OnTestChanged);
        Compared = new ComparisonSlotViewModel(false, pickTestFile, OnTestChanged);
        Refresh();
    }

    public override bool IsClosable => true;

    public ComparisonSlotViewModel Reference { get; }
    public ComparisonSlotViewModel Compared { get; }

    /// <summary>Comparaison ; <c>null</c> tant qu'il manque un test.</summary>
    [ObservableProperty] public partial ComparisonResult? Result { get; private set; }

    /// <summary>Le résultat affiché vient d'être copié.</summary>
    [ObservableProperty] public partial bool IsCopied { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SwapCommand))]
    public partial bool CanSwap { get; private set; }

    [RelayCommand(CanExecute = nameof(CanSwap))]
    private void Swap()
    {
        _periodVersion++;   // un calcul en cours remettrait les mesures du mauvais côté
        Reference.SwapWith(Compared);
        Refresh();
    }

    // ── Période ──────────────────────────────────────────────────────────

    /// <summary>Plus courte période : en dessous, les chiffres ne veulent plus rien dire.</summary>
    private const int MinPeriodMs = 5000;

    private int _periodVersion;

    /// <summary>Période affichée ; <c>null</c> : les deux tests entiers.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResetPeriodCommand))]
    public partial TimeWindow? Period { get; private set; }

    /// <summary>Champs « De » et « à », en min:s depuis le début de chaque test.</summary>
    [ObservableProperty] public partial string PeriodStart { get; set; } = "";

    [ObservableProperty] public partial string PeriodEnd { get; set; } = "";

    [ObservableProperty] public partial string? PeriodError { get; private set; }

    /// <summary>Fin du plus long des deux tests, arrondie à la seconde suivante.</summary>
    private int DurationMs => (Math.Max(Reference.Whole?.Curve.DurationMs ?? 0, Compared.Whole?.Curve.DurationMs ?? 0) + 999) / 1000 * 1000;

    /// <summary>« Afficher » : la période écrite dans les champs.</summary>
    [RelayCommand]
    private async Task ApplyPeriodAsync()
    {
        if (!ElapsedTime.TryParse(PeriodStart, out var start) || !ElapsedTime.TryParse(PeriodEnd, out var end))
        {
            PeriodError = Lang.T("Écrivez les temps en minutes et secondes, par exemple 3:20.", "Write the times in minutes and seconds, for example 3:20.");
        }
        else if (start >= DurationMs)
        {
            PeriodError = Lang.T($"Le plus long des deux tests s'arrête à {ElapsedTime.Format(DurationMs)}.", $"The longest of the two tests ends at {ElapsedTime.Format(DurationMs)}.");
        }
        else if (Math.Min(end, DurationMs) - start < MinPeriodMs)
        {
            PeriodError = Lang.T("La fin doit être au moins 5 secondes après le début.", "The end must be at least 5 seconds after the start.");
        }
        else
        {
            await SelectPeriodAsync(new TimeWindow(start, end));
        }
    }

    private bool CanResetPeriod() => Period is not null;

    /// <summary>« Toute la durée ».</summary>
    [RelayCommand(CanExecute = nameof(CanResetPeriod))]
    private Task ResetPeriodAsync() => SelectPeriodAsync(null);

    /// <summary>
    /// Recalcule toute la comparaison sur cette période, arrondie à la seconde et ramenée à la durée des tests ;
    /// <c>null</c> : les tests entiers.
    /// </summary>
    internal async Task SelectPeriodAsync(TimeWindow? period)
    {
        if (Reference is not { Whole: { } reference, Session: { } referenceTest } || Compared is not { Whole: { } compared, Session: { } comparedTest }) return;
        if (period is { } p)
        {
            var end = Math.Min(DurationMs, (int)((p.EndMs + 999L) / 1000 * 1000));
            var start = Math.Clamp(p.StartMs / 1000 * 1000, 0, Math.Max(0, end - MinPeriodMs));
            end = Math.Min(DurationMs, Math.Max(end, start + MinPeriodMs));
            period = start == 0 && end >= DurationMs ? null : new TimeWindow(start, end);
        }

        var version = ++_periodVersion;
        try
        {
            if (period is { } window)
            {
                (reference, compared) = await Task.Run(() => (TestMeasures.From(referenceTest, window), TestMeasures.From(comparedTest, window)));
                if (version != _periodVersion) return;   // autre période ou autre test entre-temps
            }
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : période d'une comparaison : {0}", ex);
            if (version == _periodVersion) PeriodError = Lang.T("Cette période n'a pas pu être calculée.", "This period could not be calculated.");
            return;
        }

        Period = period;
        Reference.ShowMeasures(reference);
        Compared.ShowMeasures(compared);
        Refresh();
    }

    /// <summary>Un nouveau test : la période choisie sur l'ancien n'a plus de sens.</summary>
    private void OnTestChanged()
    {
        _periodVersion++;
        Period = null;
        Reference.ShowMeasures(Reference.Whole);
        Compared.ShowMeasures(Compared.Whole);
        Refresh();
    }

    /// <summary>Comparaison en texte, pour le presse-papiers ; <c>null</c> sans comparaison.</summary>
    public string? CopyText() =>
        Result is { } result && Reference.Measures is { } reference && Compared.Measures is { } compared ? TestComparison.ToText(reference, compared, result) : null;

    internal void Refresh()
    {
        var (reference, compared) = (Reference.Measures, Compared.Measures);
        IsCopied = false;
        PeriodError = null;
        PeriodStart = ElapsedTime.Format(Period?.StartMs ?? 0);
        PeriodEnd = ElapsedTime.Format(Period?.EndMs ?? DurationMs);
        CanSwap = reference is not null || compared is not null;
        Result = reference is not null && compared is not null ? TestComparison.Compare(reference, compared) : null;
        Title = (compared ?? reference) is { } any
            ? Lang.T($"Comparaison · {any.Destination}", $"Comparison · {any.Destination}")
            : Lang.T("Comparaison", "Comparison");
        TabTooltip = Result is { } result ? $"{Title} — {result.Headline}" : Lang.T("Comparaison de deux tests enregistrés", "Comparison of two saved tests");
    }
}
