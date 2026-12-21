using System.Net;
using System.Net.Sockets;
using Xunit;
using PacketWatch.Core.Probing;

namespace PacketWatch.Core.Tests.Probing;

public class DestinationResolverTests
{
    private static DestinationResolver WithDns(params string[] addresses) =>
        new((_, _) => Task.FromResult(addresses.Select(IPAddress.Parse).ToArray()));

    private static DestinationResolver Throwing(Exception ex) => new((_, _) => Task.FromException<IPAddress[]>(ex));

    private static readonly DestinationResolver NoDns = new((host, _) => throw new InvalidOperationException($"DNS appelé pour {host}"));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public async Task Empty_input(string input)
    {
        var result = await NoDns.ResolveAsync(input, AddressFamilyPreference.Any, default);
        Assert.Equal(ResolutionResult.Fail(ResolutionError.Empty), result);
    }

    [Theory]
    [InlineData("1.2.3")]
    [InlineData("10.1")]
    [InlineData("3232235777")]
    [InlineData("300.1.1.1")]
    [InlineData("1.2.3.4.5")]
    [InlineData("hello world")]
    [InlineData("srv..domain")]
    [InlineData("-srv.local")]
    [InlineData("srv-.local")]
    [InlineData("http://srv.local")]
    [InlineData("srv.local/path")]
    [InlineData("2001:db8::zz")]
    [InlineData("[10.0.0.1]")]
    [InlineData("[]")]
    [InlineData("serveur.é.fr")]
    public async Task Invalid_input_never_reaches_dns(string input)
    {
        var result = await NoDns.ResolveAsync(input, AddressFamilyPreference.Any, default);
        Assert.Equal(ResolutionError.InvalidInput, result.Error);
    }

    [Fact]
    public async Task Overlong_names_are_invalid()
    {
        var label = new string('a', 64);
        Assert.Equal(ResolutionError.InvalidInput, (await NoDns.ResolveAsync(label + ".local", AddressFamilyPreference.Any, default)).Error);

        var name = string.Join('.', Enumerable.Repeat(new string('a', 50), 5)); // 254 caractères
        Assert.Equal(ResolutionError.InvalidInput, (await NoDns.ResolveAsync(name, AddressFamilyPreference.Any, default)).Error);
    }

    [Theory]
    [InlineData(" 8.8.8.8 ", "8.8.8.8")]
    [InlineData("192.168.1.1", "192.168.1.1")]
    [InlineData("2001:db8::1", "2001:db8::1")]
    [InlineData("[2001:db8::1]", "2001:db8::1")]
    [InlineData("::1", "::1")]
    [InlineData("::ffff:10.0.0.1", "10.0.0.1")]
    public async Task Literal_addresses_skip_dns(string input, string expected)
    {
        var result = await NoDns.ResolveAsync(input, AddressFamilyPreference.Any, default);
        Assert.True(result.Success);
        Assert.Equal(IPAddress.Parse(expected), result.Address);
    }

    [Fact]
    public async Task Link_local_literal_keeps_scope()
    {
        var result = await NoDns.ResolveAsync("fe80::1%12", AddressFamilyPreference.Any, default);
        Assert.True(result.Success);
        Assert.Equal(12, result.Address!.ScopeId);
    }

    [Theory]
    [InlineData("8.8.8.8", AddressFamilyPreference.IPv6Only)]
    [InlineData("2001:db8::1", AddressFamilyPreference.IPv4Only)]
    public async Task Literal_of_wrong_family_is_rejected(string input, AddressFamilyPreference family)
    {
        var result = await NoDns.ResolveAsync(input, family, default);
        Assert.Equal(ResolutionError.NoAddressForFamily, result.Error);
    }

    [Theory]
    [InlineData("srv-prod-01")]
    [InlineData("srv-prod-01.domain.local")]
    [InlineData("serveur.mondomaine.fr.")]
    [InlineData("SRV_LEGACY")]
    [InlineData("1and1.fr")]
    [InlineData("localhost")]
    public async Task Host_names_are_resolved_in_system_order(string input)
    {
        string? asked = null;
        var resolver = new DestinationResolver((host, _) =>
        {
            asked = host;
            return Task.FromResult(new[] { IPAddress.Parse("2001:db8::5"), IPAddress.Parse("10.20.30.40") });
        });

        var result = await resolver.ResolveAsync(input, AddressFamilyPreference.Any, default);

        Assert.Equal(IPAddress.Parse("2001:db8::5"), result.Address);
        Assert.Equal(input.TrimEnd('.'), asked);
    }

    [Theory]
    [InlineData(AddressFamilyPreference.IPv4Only, "10.20.30.40")]
    [InlineData(AddressFamilyPreference.IPv6Only, "2001:db8::5")]
    public async Task Family_preference_filters_dns_answers(AddressFamilyPreference family, string expected)
    {
        var result = await WithDns("2001:db8::5", "10.20.30.40").ResolveAsync("srv", family, default);
        Assert.Equal(IPAddress.Parse(expected), result.Address);
    }

    [Fact]
    public async Task Mapped_dns_answer_is_normalized_to_ipv4()
    {
        var result = await WithDns("::ffff:10.1.2.3").ResolveAsync("srv", AddressFamilyPreference.IPv4Only, default);
        Assert.Equal(IPAddress.Parse("10.1.2.3"), result.Address);
    }

    [Fact]
    public async Task No_answer_in_requested_family()
    {
        var result = await WithDns("10.20.30.40").ResolveAsync("srv", AddressFamilyPreference.IPv6Only, default);
        Assert.Equal(ResolutionError.NoAddressForFamily, result.Error);
    }

    [Fact]
    public async Task Empty_dns_answer_is_not_found()
    {
        var result = await WithDns().ResolveAsync("srv", AddressFamilyPreference.Any, default);
        Assert.Equal(ResolutionError.NotFound, result.Error);
    }

    [Theory]
    [InlineData(SocketError.HostNotFound, ResolutionError.NotFound)]
    [InlineData(SocketError.NoData, ResolutionError.NotFound)]
    [InlineData(SocketError.TryAgain, ResolutionError.Failed)]
    [InlineData(SocketError.NetworkUnreachable, ResolutionError.Failed)]
    public async Task Dns_errors_are_mapped(SocketError error, ResolutionError expected)
    {
        var result = await Throwing(new SocketException((int)error)).ResolveAsync("srv", AddressFamilyPreference.Any, default);
        Assert.Equal(expected, result.Error);
    }

    [Fact]
    public async Task Cancellation_and_unexpected_errors_never_throw()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var resolver = new DestinationResolver((_, ct) => Task.FromCanceled<IPAddress[]>(ct));

        Assert.Equal(ResolutionError.Failed, (await resolver.ResolveAsync("srv", AddressFamilyPreference.Any, cts.Token)).Error);
        Assert.Equal(ResolutionError.Failed, (await Throwing(new InvalidOperationException()).ResolveAsync("srv", AddressFamilyPreference.Any, default)).Error);
    }

    [Fact]
    public async Task Real_dns_resolves_localhost()
    {
        var result = await new DestinationResolver().ResolveAsync("localhost", AddressFamilyPreference.IPv4Only, default);
        Assert.Equal(IPAddress.Loopback, result.Address);
    }
}
