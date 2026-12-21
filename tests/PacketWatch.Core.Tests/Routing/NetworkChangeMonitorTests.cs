using PacketWatch.Core.Routing;
using Xunit;

namespace PacketWatch.Core.Tests.Routing;

public class NetworkChangeMonitorTests
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(80);

    [Fact]
    public async Task Burst_of_notifications_raises_a_single_event()
    {
        using var monitor = new NetworkChangeMonitor(Debounce, systemHooks: false);
        var count = 0;
        monitor.NetworkChanged += () => Interlocked.Increment(ref count);

        // Rafale sans attente entre les notifications : un Task.Delay(10) pouvait dépasser l'anti-rebond (80 ms)
        // sur une machine chargée et produire deux événements (test instable constaté au lot 9).
        for (var i = 0; i < 10; i++)
            monitor.Notify();

        await Task.Delay(Debounce * 5);
        Assert.Equal(1, Volatile.Read(ref count));
    }

    [Fact]
    public async Task Separate_bursts_raise_separate_events()
    {
        using var monitor = new NetworkChangeMonitor(Debounce, systemHooks: false);
        var count = 0;
        monitor.NetworkChanged += () => Interlocked.Increment(ref count);

        monitor.Notify();
        await Task.Delay(Debounce * 4);
        monitor.Notify();
        await Task.Delay(Debounce * 4);

        Assert.Equal(2, Volatile.Read(ref count));
    }

    [Fact]
    public async Task No_event_after_dispose()
    {
        var monitor = new NetworkChangeMonitor(Debounce, systemHooks: false);
        var count = 0;
        monitor.NetworkChanged += () => Interlocked.Increment(ref count);

        monitor.Notify();
        monitor.Dispose();
        monitor.Notify();
        monitor.Dispose();

        await Task.Delay(Debounce * 4);
        Assert.Equal(0, Volatile.Read(ref count));
    }

    [Fact]
    public void Real_system_hooks_attach_and_detach()
    {
        using var monitor = new NetworkChangeMonitor();
    }
}
