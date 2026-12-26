using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PacketWatch.Core.Routing;

namespace PacketWatch.App.ViewModels;

/// <summary>Accueil : nouveau test, état de la connexion, appareils du réseau et derniers tests. À utiliser sur le thread UI.</summary>
public sealed partial class HomeViewModel : ObservableObject, IDisposable
{
    private readonly IInterfaceCatalog _interfaces;
    private readonly Func<string, SourceInterface?, Task> _test;
    private bool _disposed;

    /// <param name="nearby">Appareils du réseau.</param>
    /// <param name="connection">État de la connexion.</param>
    /// <param name="recent">Derniers tests.</param>
    /// <param name="interfaces">Cartes proposées à côté de la destination.</param>
    /// <param name="test">Ouvre un onglet de test et le démarre.</param>
    public HomeViewModel(NearbyViewModel nearby, ConnectionViewModel connection, RecentTestsViewModel recent, IInterfaceCatalog interfaces,
        Func<string, SourceInterface?, Task> test)
    {
        Nearby = nearby;
        Connection = connection;
        Recent = recent;
        _interfaces = interfaces;
        _test = test;
        SupportsInterfaceSelection = interfaces.SupportsSelection;
        RefreshInterfaces();
    }

    public NearbyViewModel Nearby { get; }
    public ConnectionViewModel Connection { get; }
    public RecentTestsViewModel Recent { get; }

    [ObservableProperty] public partial string Destination { get; set; } = "";

    public ObservableCollection<InterfaceChoice> Interfaces { get; } = [];

    [ObservableProperty] public partial InterfaceChoice? SelectedInterface { get; set; }

    /// <summary>Faux sous Linux : liste grisée.</summary>
    public bool SupportsInterfaceSelection { get; }

    /// <summary>Relevés lancés à l'ouverture de l'accueil.</summary>
    /// <param name="reference">Destination du test affiché en dernier (route à examiner) ; <c>null</c> → premier repère.</param>
    public Task ActivateAsync(IPAddress? reference)
    {
        if (_disposed) return Task.CompletedTask;
        RefreshInterfaces();
        Recent.Refresh();
        return Task.WhenAll(Nearby.ActivateAsync(reference), Connection.CheckAsync());
    }

    /// <summary>Changement de langue : reprend la saisie et les relevés de <paramref name="previous"/>.</summary>
    /// <returns>Faux s'il reste un relevé à faire.</returns>
    internal bool TakeOver(HomeViewModel previous)
    {
        Destination = previous.Destination;
        if (previous.SelectedInterface?.Card?.Id is { } id)
            SelectedInterface = Interfaces.FirstOrDefault(i => string.Equals(i.Card?.Id, id, StringComparison.OrdinalIgnoreCase)) ?? SelectedInterface;
        var isNearbyReady = Nearby.TakeOver(previous.Nearby);
        var isConnectionReady = Connection.TakeOver(previous.Connection);
        return isNearbyReady && isConnectionReady;
    }

    public void Deactivate()
    {
        Nearby.Deactivate();
        Connection.Cancel();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Connection.Cancel();
        Nearby.Dispose();
    }

    /// <summary>« Tester », sans effet sur une saisie vide : la saisie est vidée une fois l'onglet ouvert, une erreur d'adresse s'affiche dans cet onglet.</summary>
    [RelayCommand]
    private Task TestAsync()
    {
        if (_disposed || string.IsNullOrWhiteSpace(Destination)) return Task.CompletedTask;
        var destination = Destination.Trim();
        Destination = "";
        return _test(destination, SelectedInterface?.Card);
    }

    /// <summary>Relit les cartes actives ; la carte choisie reste sélectionnée si elle est toujours là.</summary>
    [RelayCommand]
    private void RefreshInterfaces()
    {
        IReadOnlyList<SourceInterface> cards = [];
        try
        {
            if (SupportsInterfaceSelection) cards = _interfaces.GetActive();
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : liste des cartes : {0}", ex);
        }

        var chosen = SelectedInterface?.Card?.Id;
        Interfaces.Clear();
        Interfaces.Add(InterfaceChoice.Automatic);
        foreach (var card in cards) Interfaces.Add(InterfaceChoice.For(card));
        SelectedInterface = Interfaces.FirstOrDefault(i => chosen is not null && string.Equals(i.Card?.Id, chosen, StringComparison.OrdinalIgnoreCase)) ?? Interfaces[0];
    }
}
