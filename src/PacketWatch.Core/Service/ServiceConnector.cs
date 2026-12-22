using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;

namespace PacketWatch.Core.Service;

/// <summary>Étapes « Port » et « HTTPS ». Une annulation peut lever <see cref="OperationCanceledException"/> ; tout autre échec est un résultat.</summary>
internal interface IServiceConnector
{
    Task<ServiceStepResult> ConnectAsync(IPEndPoint target, IPAddress? source, CancellationToken cancellationToken);

    Task<ServiceStepResult> RequestAsync(ServiceTarget target, IPAddress address, IPAddress? source, CancellationToken cancellationToken);
}

/// <summary>Connexion TCP, puis requête <c>GET /</c> en HTTPS, directement vers l'adresse testée (sans proxy ni redirection).</summary>
internal sealed class ServiceConnector : IServiceConnector
{
    internal TimeSpan PortTimeout { get; init; } = TimeSpan.FromSeconds(5);
    internal TimeSpan HttpsTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Avis sur le certificat ; remplacé par les tests, dont le serveur a un certificat auto-signé.</summary>
    internal Func<X509Certificate?, SslPolicyErrors, ServiceIssue> Judge { get; init; } = JudgeCertificate;

    public async Task<ServiceStepResult> ConnectAsync(IPEndPoint target, IPAddress? source, CancellationToken cancellationToken)
    {
        var start = Stopwatch.GetTimestamp();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(PortTimeout);
        var issue = ServiceIssue.None;
        try
        {
            using var stream = await OpenAsync(target, source, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            issue = ServiceIssue.PortTimeout;
        }
        catch (SocketException ex)
        {
            issue = MapSocketError(ex.SocketErrorCode);
        }

        return new ServiceStepResult(ServiceStep.Port, issue == ServiceIssue.None ? ServiceStepStatus.Ok : ServiceStepStatus.Failed, issue)
        {
            ElapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds,
        };
    }

    public async Task<ServiceStepResult> RequestAsync(ServiceTarget target, IPAddress address, IPAddress? source, CancellationToken cancellationToken)
    {
        var start = Stopwatch.GetTimestamp();
        var certificateIssue = ServiceIssue.None;
        DateTimeOffset? expires = null;
        int? code = null;
        ServiceIssue issue;

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(HttpsTimeout);
        try
        {
            using var handler = new SocketsHttpHandler
            {
                UseProxy = false,
                AllowAutoRedirect = false,
                UseCookies = false,
                ConnectCallback = async (_, token) => await OpenAsync(new IPEndPoint(address, target.Port), source, token).ConfigureAwait(false),
                SslOptions = new SslClientAuthenticationOptions
                {
                    RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                    {
                        if (certificate is X509Certificate2 c) expires = c.NotAfter;
                        certificateIssue = Judge(certificate, errors);
                        return certificateIssue == ServiceIssue.None;
                    },
                },
            };
            using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };   // délai : « limit »
            using var request = new HttpRequestMessage(HttpMethod.Get, new UriBuilder(Uri.UriSchemeHttps, UriHost(target.Host), target.Port).Uri);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("PacketWatch", null));
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            code = (int)response.StatusCode;
            issue = code >= 500 ? ServiceIssue.ServerError : ServiceIssue.None;
        }
        catch (OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            issue = ServiceIssue.HttpsTimeout;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("PacketWatch : test HTTPS : {0}", ex.Message);
            issue = certificateIssue != ServiceIssue.None ? certificateIssue
                : ex is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } ? ServiceIssue.TlsFailed
                : ServiceIssue.NoHttpReply;
        }

        return new ServiceStepResult(ServiceStep.Https, issue == ServiceIssue.None ? ServiceStepStatus.Ok : ServiceStepStatus.Failed, issue)
        {
            ElapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds,
            HttpStatus = code,
            CertificateExpires = expires,
        };
    }

    private static async Task<NetworkStream> OpenAsync(IPEndPoint target, IPAddress? source, CancellationToken cancellationToken)
    {
        var socket = new Socket(target.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            if (source is not null) socket.Bind(new IPEndPoint(source, 0));   // carte imposée : Windows sort par la carte de cette adresse
            await socket.ConnectAsync(target, cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>Hôte de l'URL ; l'index de carte d'une IPv6 locale (<c>%12</c>) n'y a pas sa place.</summary>
    private static string UriHost(string host) =>
        IPAddress.TryParse(host, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6
            ? $"[{new IPAddress(ip.GetAddressBytes())}]"
            : host;

    internal static ServiceIssue MapSocketError(SocketError error) => error switch
    {
        SocketError.ConnectionRefused => ServiceIssue.PortRefused,
        SocketError.TimedOut => ServiceIssue.PortTimeout,
        SocketError.HostUnreachable or SocketError.NetworkUnreachable or SocketError.NetworkDown
            or SocketError.HostDown or SocketError.AddressNotAvailable => ServiceIssue.Unreachable,
        SocketError.AccessDenied => ServiceIssue.BlockedLocally,
        _ => ServiceIssue.ConnectionFailed,
    };

    private static ServiceIssue JudgeCertificate(X509Certificate? certificate, SslPolicyErrors errors) =>
        certificate is X509Certificate2 c
            ? JudgeCertificate(c.NotBefore, c.NotAfter, DateTime.Now, errors)
            : ServiceIssue.TlsFailed;

    /// <summary>Premier défaut du certificat, du plus parlant au plus général ; dates en heure locale.</summary>
    internal static ServiceIssue JudgeCertificate(DateTime notBefore, DateTime notAfter, DateTime now, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None) return ServiceIssue.None;
        if (now > notAfter) return ServiceIssue.CertificateExpired;
        if (now < notBefore) return ServiceIssue.CertificateNotYetValid;
        return errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch)
            ? ServiceIssue.CertificateNameMismatch
            : ServiceIssue.CertificateUntrusted;
    }
}
