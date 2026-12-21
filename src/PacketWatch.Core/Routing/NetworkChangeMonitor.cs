using System.Net.NetworkInformation;

namespace PacketWatch.Core.Routing;

/// <summary>
/// Implémentation de <see cref="INetworkChangeMonitor"/> : relaie <see cref="NetworkChange"/> avec anti-rebond.
/// </summary>
/// <remarks>
/// Une bascule VPN ou un rebranchement de câble produit une rafale de notifications (adresses ajoutées,
/// retirées, disponibilité…). <see cref="NetworkChanged"/> n'est levé qu'une fois la rafale terminée,
/// c'est-à-dire après <see cref="DefaultDebounce"/> sans nouvelle notification.
/// </remarks>
public sealed class NetworkChangeMonitor : INetworkChangeMonitor
{
    public static readonly TimeSpan DefaultDebounce = TimeSpan.FromMilliseconds(500);

    private readonly TimeSpan _debounce;
    private readonly bool _systemHooks;
    private readonly Timer _timer;
    private readonly Lock _gate = new();
    private bool _disposed;

    /// <inheritdoc />
    public event Action? NetworkChanged;

    public NetworkChangeMonitor()
        : this(DefaultDebounce, systemHooks: true)
    {
    }

    public NetworkChangeMonitor(TimeSpan debounce)
        : this(debounce, systemHooks: true)
    {
    }

    /// <summary>Constructeur de test : <paramref name="systemHooks"/> à <c>false</c> pour piloter via <see cref="Notify"/>.</summary>
    internal NetworkChangeMonitor(TimeSpan debounce, bool systemHooks)
    {
        _debounce = debounce;
        _systemHooks = systemHooks;
        _timer = new Timer(_ => OnStable(), null, Timeout.Infinite, Timeout.Infinite);

        if (_systemHooks)
        {
            NetworkChange.NetworkAddressChanged += OnAddressChanged;
            NetworkChange.NetworkAvailabilityChanged += OnAvailabilityChanged;
        }
    }

    /// <summary>Signale une notification brute ; relance le délai d'anti-rebond.</summary>
    internal void Notify()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _timer.Change(_debounce, Timeout.InfiniteTimeSpan);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        if (_systemHooks)
        {
            NetworkChange.NetworkAddressChanged -= OnAddressChanged;
            NetworkChange.NetworkAvailabilityChanged -= OnAvailabilityChanged;
        }

        _timer.Dispose();
        NetworkChanged = null;
    }

    private void OnAddressChanged(object? sender, EventArgs e) => Notify();

    private void OnAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e) => Notify();

    private void OnStable()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
        }

        NetworkChanged?.Invoke();
    }
}
