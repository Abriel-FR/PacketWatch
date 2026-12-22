using PacketWatch.App.ViewModels;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;
using static PacketWatch.Core.Tests.Analysis.RecapFixtures;

namespace PacketWatch.Core.Tests.AppViewModels;

/// <summary>Route horizontale : noms, couleurs et regroupement des routes longues.</summary>
public sealed class RouteViewModelTests
{
    private static RouteInput Input(PathSnapshot? path) =>
        new(Info, new StatisticsSnapshot(300, 298, 2, 4, 11, 187, 1, 0)) { Stability = StabilityState.MinorInstability, RecentLossPercent = 0.7, Path = path };

    private static PathSnapshot With(params PathHop[] hops) => KnownPath() with { Hops = hops };

    /// <summary>Box, opérateur, 8 relais dont 2 muets à la suite, destination : 11 équipements.</summary>
    private static PathSnapshot LongPath() => With(
    [
        Hop(1, "192.168.1.254", HopRole.Gateway),
        Hop(2, "203.0.113.1"),
        Hop(3, "198.51.100.3"),
        Hop(4, null, silent: true),
        Hop(5, null, silent: true),
        .. Enumerable.Range(6, 5).Select(n => Hop(n, $"198.51.100.{n}")),
        Hop(11, "192.0.2.10", HopRole.Destination),
    ]);

    [Fact]
    public void Short_route_names_every_point()
    {
        var points = RouteViewModel.Build(Input(KnownPath()), 7);

        Assert.Equal(["Ce poste", "Box", "Opérateur", "Relais", "Destination"], points.Select(p => p.Name));
        Assert.Equal("2,0 ms, perte 0 %", points[1].Detail);
        Assert.Equal("11 ms, perte 0,7 %", points[^1].Detail);
        Assert.Equal(RouteTone.Medium, points[^1].Tone);
        Assert.Equal([true, true, true, false, true], points.Select(p => p.IsKey));
        Assert.True(points[0].IsComputer);
    }

    [Fact]
    public void Router_with_a_public_ipv6_address_is_not_the_provider()
    {
        var path = With(Hop(1, "2001:db8:1::1", HopRole.Gateway), Hop(2, "2001:db8:2::1"), Hop(3, "2001:db8:3::1"),
            Hop(4, "192.0.2.10", HopRole.Destination));

        Assert.Equal(["Ce poste", "Box", "Opérateur", "Relais", "Destination"], RouteViewModel.Build(Input(path), 7).Select(p => p.Name));
    }

    [Theory]
    [InlineData(12, "Ce poste|Box|Opérateur|Relais|2 équipements muets|Relais|Relais|Relais|Relais|Relais|Destination")]
    [InlineData(10, "Ce poste|Box|Opérateur|Relais|2 équipements muets|2 équipements|Relais|Relais|Relais|Destination")]
    [InlineData(7, "Ce poste|Box|Opérateur|Relais|6 équipements|Relais|Destination")]
    [InlineData(5, "Ce poste|Box|Opérateur|8 équipements|Destination")]
    [InlineData(4, "Ce poste|Box|9 équipements|Destination")]
    [InlineData(1, "Ce poste|10 équipements|Destination")]
    public void Long_route_groups_its_middle_until_it_fits(int capacity, string expected)
    {
        Assert.Equal(expected, string.Join('|', RouteViewModel.Build(Input(LongPath()), capacity).Select(p => p.Name)));
    }

    [Fact]
    public void Group_lists_its_devices_in_the_tooltip()
    {
        var group = RouteViewModel.Build(Input(LongPath()), 5)[3];

        Assert.Equal(8, group.Tooltip.Split(Environment.NewLine).Length);
        Assert.Equal("5,0 ms, perte 0 %", group.Detail);
        Assert.Equal(RouteTone.Good, group.Tone);
    }

    [Fact]
    public void Loss_is_orange_only_when_it_reaches_the_destination()
    {
        var hops = new[] { Hop(1, "192.168.1.254", HopRole.Gateway), Hop(2, "203.0.113.1", recentLoss: 20), Hop(3, "192.0.2.10", HopRole.Destination) };
        var limited = With(hops) with { Findings = [new PathFinding(PathFindingKind.NotPropagated, 2, 20, 0)] };
        var real = With(hops) with { Findings = [new PathFinding(PathFindingKind.LossFromHop, 2, 20, 19)] };

        Assert.Equal(RouteTone.Medium, RouteViewModel.Build(Input(limited), 7)[2].Tone);
        Assert.Equal(RouteTone.Bad, RouteViewModel.Build(Input(real), 7)[2].Tone);
    }

    [Fact]
    public void Line_is_grey_around_a_silent_device_and_absent_at_both_ends()
    {
        var vm = new RouteViewModel();
        vm.SetAvailableWidth(2000);
        vm.Show(Input(With(Hop(1, "192.168.1.254", HopRole.Gateway), Hop(2, null, silent: true), Hop(3, "192.0.2.10", HopRole.Destination))));

        Assert.Equal(["Ce poste", "Box", "Équipement muet", "Destination"], vm.Points.Select(p => p.Name));
        Assert.True(vm.Points[0].IsFirst);
        Assert.Equal(RouteTone.Good, vm.Points[0].LineAfter);
        Assert.Equal(RouteTone.Silent, vm.Points[1].LineAfter);
        Assert.Equal(RouteTone.Silent, vm.Points[3].LineBefore);
        Assert.True(vm.Points[3].IsLast);
    }

    [Fact]
    public void Points_follow_the_available_width_and_disappear_without_a_test()
    {
        var vm = new RouteViewModel();
        vm.SetAvailableWidth(RouteViewModel.PointWidth * 11);
        vm.Show(Input(LongPath()));
        Assert.Equal(11, vm.Points.Count);

        vm.SetAvailableWidth(RouteViewModel.PointWidth * 5);
        Assert.Equal(5, vm.Points.Count);

        vm.Show(null);
        Assert.False(vm.HasRoute);
        Assert.Empty(vm.Points);
    }

    [Fact]
    public void Internet_branch_leaves_the_route_at_the_provider()
    {
        var vm = new RouteViewModel();
        vm.SetAvailableWidth(1000);
        vm.Show(Input(KnownPath()));
        Assert.False(vm.HasBranch);
        Assert.Equal(0, vm.PointsMargin.Top);

        var pattern = new string('.', 49) + "x";
        vm.Show(Input(KnownPath()) with { Internet = Point(TestPointRole.Internet, "1.1.1.1", pattern) });

        Assert.True(vm.HasBranch);
        Assert.True(vm.PointsMargin.Top > 0);
        Assert.Equal(413.5, vm.BranchMargin.Left);   // 5 points de 200 px, l'opérateur est le troisième
        Assert.Equal("1.1.1.1", vm.BranchAddress);
        Assert.Equal("12 ms, perte 2 %", vm.BranchDetail);
        Assert.Equal(RouteTone.Good, vm.BranchTone);
    }

    [Fact]
    public void Internet_branch_starts_at_the_computer_until_the_route_is_known()
    {
        var vm = new RouteViewModel();
        vm.SetAvailableWidth(1000);
        vm.Show(Input(null) with { Internet = Point(TestPointRole.Internet, "1.1.1.1", "xxx") });

        Assert.True(vm.HasBranch);
        Assert.Equal(13.5, vm.BranchMargin.Left);
        Assert.Equal("ne répond pas au ping", vm.BranchDetail);
        Assert.Equal(RouteTone.Silent, vm.BranchTone);
    }
}
