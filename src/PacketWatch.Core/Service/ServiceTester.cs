using System.Diagnostics;
using System.Net;
using PacketWatch.Core.Probing;

namespace PacketWatch.Core.Service;

/// <summary>Test d'un service, étape par étape : DNS, ping, port, HTTPS.</summary>
public interface IServiceTester
{
    /// <summary>
    /// Fait les étapes dans l'ordre et s'arrête à la première qui bloque. Un ping sans réponse ne bloque pas : beaucoup de
    /// serveurs les ignorent. <paramref name="progress"/> reçoit chaque étape à son début puis à sa fin.
    /// </summary>
    /// <exception cref="OperationCanceledException">Test arrêté par <paramref name="cancellationToken"/> ; aucune autre exception.</exception>
    Task<ServiceReport> RunAsync(ServiceTarget target, AddressFamilyPreference family, int pingTimeoutMs,
                                 IProgress<ServiceStepResult>? progress, CancellationToken cancellationToken);
}

/// <inheritdoc />
public sealed class ServiceTester : IServiceTester
{
    /// <summary>Pings envoyés au plus ; le premier est parfois perdu pendant la recherche de l'adresse MAC.</summary>
    internal const int PingAttempts = 3;

    private const int PingSize = 32;

    private readonly IDestinationResolver _resolver;
    private readonly Func<IPingSender> _createPing;
    private readonly IServiceConnector _connector;

    public ServiceTester()
        : this(new DestinationResolver(), static () => new PingSender(), new ServiceConnector())
    {
    }

    internal ServiceTester(IDestinationResolver resolver, Func<IPingSender> createPing, IServiceConnector connector)
    {
        _resolver = resolver;
        _createPing = createPing;
        _connector = connector;
    }

    /// <summary>Attente maximale de la réponse DNS.</summary>
    internal TimeSpan DnsTimeout { get; init; } = TimeSpan.FromSeconds(10);

    public async Task<ServiceReport> RunAsync(ServiceTarget target, AddressFamilyPreference family, int pingTimeoutMs,
                                              IProgress<ServiceStepResult>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        var steps = Enum.GetValues<ServiceStep>().Select(s => new ServiceStepResult(s, ServiceStepStatus.NotRun)).ToArray();

        var dns = await Do(ServiceStep.Dns, () => ResolveAsync(target, family, cancellationToken)).ConfigureAwait(false);
        if (dns.Address is not { } address) return Report();

        await Do(ServiceStep.Ping, () => PingAsync(address, pingTimeoutMs, cancellationToken)).ConfigureAwait(false);

        var port = await Do(ServiceStep.Port, () => _connector.ConnectAsync(address, target.Port, cancellationToken)).ConfigureAwait(false);
        if (port.Status == ServiceStepStatus.Failed) return Report();

        await Do(ServiceStep.Https, () => target.UsesHttps
            ? _connector.RequestAsync(target, address, cancellationToken)
            : Task.FromResult(new ServiceStepResult(ServiceStep.Https, ServiceStepStatus.Skipped, ServiceIssue.NotHttps))).ConfigureAwait(false);
        return Report();

        ServiceReport Report() => new(target, steps);

        async Task<ServiceStepResult> Do(ServiceStep step, Func<Task<ServiceStepResult>> action)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new ServiceStepResult(step, ServiceStepStatus.Running));
            var result = await action().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            steps[(int)step] = result;
            progress?.Report(result);
            return result;
        }
    }

    private async Task<ServiceStepResult> ResolveAsync(ServiceTarget target, AddressFamilyPreference family, CancellationToken cancellationToken)
    {
        var start = Stopwatch.GetTimestamp();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(DnsTimeout);

        ResolutionResult resolved;
        try
        {
            // WaitAsync : une requête DNS du système ne s'interrompt pas toujours.
            resolved = await _resolver.ResolveAsync(target.Host, family, limit.Token).WaitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            resolved = ResolutionResult.Fail(ResolutionError.Failed);
        }

        var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (resolved.Success)
        {
            return IPAddress.TryParse(target.Host, out _)
                ? new ServiceStepResult(ServiceStep.Dns, ServiceStepStatus.Skipped, ServiceIssue.AddressEntered) { Address = resolved.Address }
                : new ServiceStepResult(ServiceStep.Dns, ServiceStepStatus.Ok) { Address = resolved.Address, ElapsedMs = elapsed };
        }

        var issue = resolved.Error switch
        {
            ResolutionError.NotFound => ServiceIssue.NameNotFound,
            ResolutionError.NoAddressForFamily => ServiceIssue.NoAddressForFamily,
            _ => limit.IsCancellationRequested ? ServiceIssue.DnsTimeout : ServiceIssue.DnsFailed,
        };
        return new ServiceStepResult(ServiceStep.Dns, ServiceStepStatus.Failed, issue) { ElapsedMs = elapsed };
    }

    private async Task<ServiceStepResult> PingAsync(IPAddress address, int timeoutMs, CancellationToken cancellationToken)
    {
        using var sender = _createPing();
        for (var i = 0; i < PingAttempts && !cancellationToken.IsCancellationRequested; i++)
        {
            var outcome = await sender.SendAsync(address, timeoutMs, PingSize, cancellationToken).ConfigureAwait(false);
            if (outcome.Status == ProbeStatus.Success)
                return new ServiceStepResult(ServiceStep.Ping, ServiceStepStatus.Ok) { ElapsedMs = outcome.RttMs };
        }

        return new ServiceStepResult(ServiceStep.Ping, ServiceStepStatus.Warning, ServiceIssue.NoPingReply);
    }
}
