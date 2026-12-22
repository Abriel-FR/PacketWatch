using System.Net;
using System.Text;
using Avalonia.Headless;
using Avalonia.Threading;
using PacketWatch.App.ViewModels;
using PacketWatch.App.Views;
using PacketWatch.Core.Analysis;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Localization;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]

namespace PacketWatch.UiTests;

public sealed class TempCapture
{
    [Theory]
    [InlineData(1380, 1500, UiLanguage.French)]
    [InlineData(720, 2100, UiLanguage.English)]
    public async Task Capture(double width, double height, UiLanguage language)
    {
        var text = new StringBuilder();
        using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        await session.Dispatch(() =>
        {
            Lang.Use(language);
            var vm = new MainWindowViewModel(new ShownTest.Factory(), a => Dispatcher.UIThread.Post(a), null,
                new ShownTest.NoTargets(), new ShownTest.NoWifi(), null, new ShownTest.NoCards());
            var window = new MainWindow { DataContext = vm, Width = width, Height = height };
            window.Show();
            var shown = new ShownTest(new SessionOptions("exemple.fr"));
            shown.StartAsync();
            var random = new Random(3);
            var all = TestMeasures.From(shown);
            StatisticsSnapshot St(double ms, long lost) => new(3000, 3000 - lost, lost, 1, ms, 90, lost > 0 ? 9 : 0, null, ms / 8);
            PointMeasures P(TestPointRole role, string ip, double ms, int cuts) => new(role, IPAddress.Parse(ip), role == TestPointRole.Gateway ? ThresholdProfile.Lan : ThresholdProfile.Internet, St(ms, cuts * 9))
                { HasReplied = true, MeasuredMs = 600_000, Outages = cuts, LossRuns = cuts };
            PathHop H(int n, string ip, HopRole role, double ms, long lost) { var r = new HopResponder(IPAddress.Parse(ip), null, null, 600, 599); return new PathHop(n, [r], r, role, ThresholdProfile.Internet, false, false, St(ms, lost), 0); }
            PathSnapshot Path(params PathHop[] hops) => new(PathState.Stopped, all.Target, hops, 600, true, 0, 0, []);
            int[] at = [38, 97, 151, 166, 243, 301, 322, 418, 487, 551];
            TestCurve Curve(double ms, double noise, int[] cuts) => new(1000, 600_000,
                [.. Enumerable.Range(0, 600).Select(i => new CurvePoint(i * 1000, cuts.Contains(i) ? null : ms + noise * random.NextDouble() + cuts.Sum(c => 45 * Math.Exp(-Math.Abs(i - c) / 6.0)), cuts.Contains(i) ? 5 : cuts.Contains(i - 1) ? 4 : 0))],
                [.. cuts.Select(c => (c * 1000L, c * 1000L + 1800))]);
            var reference = all with { MeasuredMs = 600_000, Statistics = St(24, 90), Outages = 10, LossRuns = 10, LongestOutageMs = 1800, Curve = Curve(16, 6, at),
                Points = [P(TestPointRole.Gateway, "192.168.1.254", 9, 10), P(TestPointRole.Operator, "203.0.113.1", 16, 10), P(TestPointRole.Internet, "1.1.1.1", 21, 10)],
                Path = Path(H(1, "192.168.1.254", HopRole.Gateway, 9, 90), H(2, "203.0.113.1", HopRole.None, 16, 90), H(3, "198.51.100.68", HopRole.None, 19, 90), H(4, "198.51.100.90", HopRole.None, 21, 90), H(5, "192.0.2.10", HopRole.Destination, 24, 90)) };
            var compared = all with { MeasuredMs = 600_000, Statistics = St(11, 0), Outages = 0, LossRuns = 0, LongestOutageMs = 0, Curve = Curve(10, 2, []), StartedAt = all.StartedAt.AddHours(1),
                Synthesis = new RecapSynthesis(RecapTone.Good, Lang.T("Aucune anomalie.", "Nothing abnormal."), ""),
                Points = [P(TestPointRole.Gateway, "192.168.1.254", 2, 0), P(TestPointRole.Operator, "203.0.113.1", 6, 0), P(TestPointRole.Internet, "1.1.1.1", 9, 0)],
                Path = Path(H(1, "192.168.1.254", HopRole.Gateway, 2, 0), H(2, "203.0.113.1", HopRole.None, 6, 0), H(3, "198.51.100.21", HopRole.None, 8, 0), H(4, "192.0.2.10", HopRole.Destination, 11, 0)) };
            var tab = new ComparisonTabViewModel(() => Task.FromResult<string?>(null));
            vm.Tabs.Add(tab);
            vm.SelectedTab = tab;
            tab.Reference.Show(reference, "a");
            tab.Compared.Show(compared, "b");
            tab.Refresh();
            Dispatcher.UIThread.RunJobs();
            using var stream = new MemoryStream();
#pragma warning disable CS0618
            window.CaptureRenderedFrame()!.Save(stream);
#pragma warning restore CS0618
            var base64 = Convert.ToBase64String(stream.ToArray());
            for (var i = 0; i < base64.Length; i += 3000) text.Append("PNG").Append(width).Append(':').AppendLine(base64.Substring(i, Math.Min(3000, base64.Length - i)));
        }, CancellationToken.None);
        throw new InvalidOperationException(Environment.NewLine + text);
    }
}
