using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Service;
using PacketWatch.Core.Tests.Probing;

namespace PacketWatch.Core.Tests.Service;

/// <summary>Sprint 4 : saisie d'un service, enchaînement des étapes, connexion et HTTPS (boucle locale uniquement).</summary>
public class ServiceTesterTests
{
    private static readonly IPAddress Address = IPAddress.Parse("192.0.2.10");

    // ── Saisie ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData("intranet.exemple.fr", "443", "intranet.exemple.fr", 443, true)]
    [InlineData(" srv-01 ", "3389", "srv-01", 3389, false)]
    [InlineData("srv-01:22", "443", "srv-01", 22, false)]
    [InlineData("https://exemple.fr/page?x=1#a", "3389", "exemple.fr", 443, true)]
    [InlineData("HTTPS://exemple.fr:9443", "443", "exemple.fr", 9443, true)]
    [InlineData("http://exemple.fr/", "443", "exemple.fr", 80, false)]
    [InlineData("192.0.2.10", "8443", "192.0.2.10", 8443, true)]
    [InlineData("2001:db8::1", "443", "2001:db8::1", 443, true)]
    [InlineData("[2001:db8::1]", "443", "2001:db8::1", 443, true)]
    [InlineData("[2001:db8::1]:22", "443", "2001:db8::1", 22, false)]
    public void Input_gives_host_port_and_https(string address, string field, string host, int port, bool https)
    {
        Assert.Equal(new ServiceTarget(host, port, https), ServiceTarget.Parse(address, field, out var error));
        Assert.Equal(ServiceInputError.None, error);
    }

    [Theory]
    [InlineData("  ", "443", ServiceInputError.Empty)]
    [InlineData("https://", "443", ServiceInputError.InvalidHost)]
    [InlineData(":443", "443", ServiceInputError.InvalidHost)]
    [InlineData("ftp://exemple.fr", "443", ServiceInputError.InvalidHost)]
    [InlineData("deux mots", "443", ServiceInputError.InvalidHost)]
    [InlineData("exemple.fr", "", ServiceInputError.InvalidPort)]
    [InlineData("exemple.fr", "0", ServiceInputError.InvalidPort)]
    [InlineData("exemple.fr", "65536", ServiceInputError.InvalidPort)]
    [InlineData("exemple.fr:abc", "443", ServiceInputError.InvalidPort)]
    public void Invalid_input_is_refused(string address, string field, ServiceInputError expected)
    {
        Assert.Null(ServiceTarget.Parse(address, field, out var error));
        Assert.Equal(expected, error);
    }

    // ── Enchaînement ─────────────────────────────────────────────────────

    private sealed class FakeResolver(ResolutionResult result) : IDestinationResolver
    {
        public Task<ResolutionResult> ResolveAsync(string input, AddressFamilyPreference family, CancellationToken cancellationToken) =>
            Task.FromResult(result);
    }

    private sealed class StuckResolver : IDestinationResolver
    {
        public Task<ResolutionResult> ResolveAsync(string input, AddressFamilyPreference family, CancellationToken cancellationToken) =>
            new TaskCompletionSource<ResolutionResult>().Task;
    }

    private sealed class FakeConnector(ServiceIssue port = ServiceIssue.None, ServiceIssue https = ServiceIssue.None) : IServiceConnector
    {
        public List<(IPEndPoint Target, IPAddress? Source)> Connections { get; } = [];

        public Task<ServiceStepResult> ConnectAsync(IPEndPoint target, IPAddress? source, CancellationToken cancellationToken)
        {
            Connections.Add((target, source));
            return Task.FromResult(Result(ServiceStep.Port, port));
        }

        public Task<ServiceStepResult> RequestAsync(ServiceTarget target, IPAddress address, IPAddress? source, CancellationToken cancellationToken) =>
            Task.FromResult(Result(ServiceStep.Https, https));

        private static ServiceStepResult Result(ServiceStep step, ServiceIssue issue) =>
            new(step, issue == ServiceIssue.None ? ServiceStepStatus.Ok : ServiceStepStatus.Failed, issue);
    }

    private sealed class Recorder : IProgress<ServiceStepResult>
    {
        public List<(ServiceStep Step, ServiceStepStatus Status)> Seen { get; } = [];
        public void Report(ServiceStepResult value) => Seen.Add((value.Step, value.Status));
    }

    private static IPingSender Ping(params ProbeStatus[] replies) =>
        new DelegatePingSender((i, _) => ValueTask.FromResult(new PingOutcome(replies[Math.Min(i, replies.Length - 1)], 12)));

    private static Task<ServiceReport> Run(IDestinationResolver resolver, IPingSender ping, IServiceConnector connector,
                                           string address = "exemple.fr", string port = "443", IProgress<ServiceStepResult>? progress = null) =>
        new ServiceTester(resolver, _ => ping, connector)
            .RunAsync(ServiceTarget.Parse(address, port, out _)!, new ServiceTestOptions(), progress, CancellationToken.None);

    private static IDestinationResolver Found => new FakeResolver(ResolutionResult.Ok(Address));

    private static ServiceStepStatus[] Statuses(ServiceReport report) => [.. report.Steps.Select(s => s.Status)];

    [Fact]
    public async Task Every_step_is_reported_in_order_when_the_service_replies()
    {
        var recorder = new Recorder();
        var report = await Run(Found, Ping(ProbeStatus.Timeout, ProbeStatus.Success), new FakeConnector(), progress: recorder);

        Assert.Null(report.Blocking);
        Assert.Equal(Address, report[ServiceStep.Dns].Address);
        Assert.Equal(12, report[ServiceStep.Ping].ElapsedMs);
        Assert.Equal(
            Enum.GetValues<ServiceStep>().SelectMany(s => new[] { (s, ServiceStepStatus.Running), (s, ServiceStepStatus.Ok) }),
            recorder.Seen);
    }

    [Fact]
    public async Task Unknown_name_stops_the_test()
    {
        var report = await Run(new FakeResolver(ResolutionResult.Fail(ResolutionError.NotFound)), Ping(ProbeStatus.Success), new FakeConnector());

        Assert.Equal(ServiceIssue.NameNotFound, report.Blocking?.Issue);
        Assert.Equal([ServiceStepStatus.Failed, ServiceStepStatus.NotRun, ServiceStepStatus.NotRun, ServiceStepStatus.NotRun], Statuses(report));
    }

    [Fact]
    public async Task Dns_server_without_reply_is_reported()
    {
        var tester = new ServiceTester(new StuckResolver(), _ => Ping(ProbeStatus.Success), new FakeConnector())
        {
            DnsTimeout = TimeSpan.FromMilliseconds(50),
        };
        var report = await tester.RunAsync(new ServiceTarget("exemple.fr", 443, true), new ServiceTestOptions(), null, CancellationToken.None);

        Assert.Equal(ServiceIssue.DnsTimeout, report.Blocking?.Issue);
    }

    [Fact]
    public async Task Ping_without_reply_does_not_block()
    {
        var report = await Run(Found, Ping(ProbeStatus.Timeout), new FakeConnector());

        Assert.Null(report.Blocking);
        Assert.Equal([ServiceStepStatus.Ok, ServiceStepStatus.Warning, ServiceStepStatus.Ok, ServiceStepStatus.Ok], Statuses(report));
    }

    [Fact]
    public async Task Closed_port_stops_before_https()
    {
        var report = await Run(Found, Ping(ProbeStatus.Success), new FakeConnector(port: ServiceIssue.PortRefused));

        Assert.Equal(ServiceStep.Port, report.Blocking?.Step);
        Assert.Equal(ServiceStepStatus.NotRun, report[ServiceStep.Https].Status);
    }

    [Fact]
    public async Task Address_and_other_port_skip_dns_and_https()
    {
        var report = await Run(Found, Ping(ProbeStatus.Success), new FakeConnector(https: ServiceIssue.TlsFailed), "192.0.2.10", "3389");

        Assert.Equal([ServiceStepStatus.Skipped, ServiceStepStatus.Ok, ServiceStepStatus.Ok, ServiceStepStatus.Skipped], Statuses(report));
    }

    [Fact]
    public async Task Address_and_card_of_the_running_test_are_used()
    {
        var (address, source) = (IPAddress.Parse("192.0.2.99"), IPAddress.Parse("192.168.1.50"));
        var connector = new FakeConnector();
        var sources = new List<IPAddress?>();
        var tester = new ServiceTester(Found, s => { sources.Add(s); return Ping(ProbeStatus.Success); }, connector);

        await tester.RunAsync(new ServiceTarget("exemple.fr", 443, true), new ServiceTestOptions { Address = address, Source = source }, null, CancellationToken.None);

        Assert.Equal((new IPEndPoint(address, 443), source), Assert.Single(connector.Connections));
        Assert.Equal(source, Assert.Single(sources));
    }

    [Fact]
    public async Task Stopping_cancels_a_stuck_step()
    {
        using var stop = new CancellationTokenSource(50);
        var tester = new ServiceTester(new StuckResolver(), _ => Ping(ProbeStatus.Success), new FakeConnector());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            tester.RunAsync(new ServiceTarget("exemple.fr", 443, true), new ServiceTestOptions(), null, stop.Token));
    }

    // ── Connexion et HTTPS réels, sur la boucle locale ───────────────────

    [Fact]
    public async Task Open_then_closed_port()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var connector = new ServiceConnector { PortTimeout = TimeSpan.FromSeconds(30) };

        Assert.Equal(ServiceStepStatus.Ok, (await connector.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port), IPAddress.Loopback, CancellationToken.None)).Status);
        listener.Stop();
        Assert.Equal(ServiceIssue.PortRefused, (await connector.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port), IPAddress.Loopback, CancellationToken.None)).Issue);
    }

    [Fact]
    public async Task Self_signed_certificate_is_refused()
    {
        var result = await Request(200, new ServiceConnector());

        Assert.Equal(ServiceStepStatus.Failed, result.Status);
        Assert.Equal(ServiceIssue.CertificateUntrusted, result.Issue);
        Assert.NotNull(result.CertificateExpires);
    }

    [Theory]
    [InlineData(200, ServiceIssue.None)]
    [InlineData(302, ServiceIssue.None)]
    [InlineData(404, ServiceIssue.None)]
    [InlineData(503, ServiceIssue.ServerError)]
    public async Task Any_reply_below_500_means_the_website_works(int code, ServiceIssue expected)
    {
        var result = await Request(code, new ServiceConnector { Judge = (_, _) => ServiceIssue.None });

        Assert.Equal(expected, result.Issue);
        Assert.Equal(code, result.HttpStatus);
    }

    [Fact]
    public async Task Port_open_without_https_reply_times_out()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var connector = new ServiceConnector { HttpsTimeout = TimeSpan.FromMilliseconds(200) };

        var result = await connector.RequestAsync(new ServiceTarget("localhost", port, true), IPAddress.Loopback, null, CancellationToken.None);

        Assert.Equal(ServiceIssue.HttpsTimeout, result.Issue);
    }

    [Theory]
    [InlineData(SslPolicyErrors.None, 0, ServiceIssue.None)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, 20, ServiceIssue.CertificateExpired)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, -20, ServiceIssue.CertificateNotYetValid)]
    [InlineData(SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateChainErrors, 0, ServiceIssue.CertificateNameMismatch)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, 0, ServiceIssue.CertificateUntrusted)]
    public void Certificate_problem_is_named(SslPolicyErrors errors, int daysFromMiddle, ServiceIssue expected)
    {
        var middle = new DateTime(2026, 12, 22);
        Assert.Equal(expected, ServiceConnector.JudgeCertificate(middle.AddDays(-10), middle.AddDays(10), middle.AddDays(daysFromMiddle), errors));
    }

    /// <summary>Requête vers un serveur HTTPS local (certificat auto-signé pour « localhost ») qui répond <paramref name="code"/>.</summary>
    private static async Task<ServiceStepResult> Request(int code, ServiceConnector connector)
    {
        using var certificate = SelfSigned();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = ServeOnce(listener, certificate, code);

        var result = await connector.RequestAsync(new ServiceTarget("localhost", port, true), IPAddress.Loopback, null, CancellationToken.None);
        await server;
        return result;
    }

    private static async Task ServeOnce(TcpListener listener, X509Certificate2 certificate, int code)
    {
        using var client = await listener.AcceptTcpClientAsync();
        await using var tls = new SslStream(client.GetStream());
        try
        {
            await tls.AuthenticateAsServerAsync(certificate);
            var read = await tls.ReadAsync(new byte[4096]);
            if (read > 0) await tls.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {code} Test\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
        }
        catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException)
        {
            // Le client a refusé le certificat.
        }
    }

    private static X509Certificate2 SelfSigned()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());
        using var created = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(30));
        // Windows : un serveur TLS n'accepte pas une clé restée en mémoire, d'où l'aller-retour PFX.
        return X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null);
    }
}
