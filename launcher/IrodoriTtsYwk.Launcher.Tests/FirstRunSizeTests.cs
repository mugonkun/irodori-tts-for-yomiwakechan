using System;
using System.Globalization;
using System.IO;
using System.Linq;
using IrodoriTtsYwk.Launcher.Contracts;
using IrodoriTtsYwk.Launcher.ViewModels;
using Xunit;

namespace IrodoriTtsYwk.Launcher.Tests;

/// <summary>
/// はじめの準備の「約 … GB」が、取得の一覧（リポの <c>ledger/*.json</c>）の合計と、
/// 画面から開ける一覧（<c>licenses/first-run-notices.md</c> §D）の両方と合っているか。
/// 定数なので、一覧だけが新しくなった回に黙って古くならないよう、ここで毎回足し直す。
/// </summary>
public sealed class FirstRunSizeTests
{
    private static readonly string[] Single = ["cu130", "cu126", "cpu", "cpu-fast"];

    private static string Gb(long bytes) => (bytes / 1e9).ToString("0.0", CultureInfo.InvariantCulture);

    /// <summary>計画の合計（Microsoft の部品は、もう入っている機体では落とさない＝両方を見る）。</summary>
    private static long[] Totals(string repo, string variant)
    {
        var scratch = Path.Combine(Path.GetTempPath(), "ywk-size-tests-unused");
        var paths = new AppPaths(repo, repo, Path.Combine(scratch, "r"), Path.Combine(scratch, "d"), true);
        return new[] { true, false }
            .Select(skip =>
            {
                var plan = FirstRunViewModel.TryPlan(paths, variant, skip, out var reason);
                Assert.True(plan is not null, variant + "：" + reason);
                return plan!.TotalBytes;
            })
            .ToArray();
    }

    [Fact]
    public void 量の字は取得の一覧の合計を丸めた物である()
    {
        if (RepoLedger.RepoRoot() is not { } repo)
        {
            return;
        }

        foreach (var variant in Single)
        {
            foreach (var total in Totals(repo, variant))
            {
                Assert.Equal("約 " + Gb(total) + " GB", FirstRunViewModel.DownloadSizeFor(variant));
            }
        }

        // Radeon は世代で変わる＝いちばん少ない世代と、いちばん多い世代。
        var rocm = RadeonGenerations.Variants.SelectMany(v => Totals(repo, v)).ToArray();
        foreach (var variant in RadeonGenerations.Variants)
        {
            Assert.Equal(
                "約 " + Gb(rocm.Min()) + "〜" + Gb(rocm.Max()) + " GB", FirstRunViewModel.DownloadSizeFor(variant));
        }
    }

    [Fact]
    public void 量の字は画面から開ける一覧の表とも同じ()
    {
        if (RepoLedger.RepoRoot() is not { } repo)
        {
            return;
        }

        var rows = File.ReadAllLines(Path.Combine(repo, "licenses", "first-run-notices.md"));
        foreach (var (head, variant) in new[]
        {
            ("| RTX（CUDA） |", "cu130"), ("| RTX（CUDA） |", "cu126"), ("| Radeon（ROCm） |", "rocm-gfx1151"),
            ("| CPU |", "cpu"), ("| CPU（高速） |", "cpu-fast"),
        })
        {
            Assert.Contains(
                FirstRunViewModel.DownloadSizeFor(variant),
                Assert.Single(rows, r => r.StartsWith(head, StringComparison.Ordinal)), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void お知らせは_ほかの方の物が1つも入っていないとは言わない()
    {
        foreach (var variant in new[] { "cu130", "rocm-gfx1151", "cpu", "cpu-fast" })
        {
            var text = FirstRunViewModel.NoticesSummaryFor(variant);
            Assert.DoesNotContain("それらはこのアプリには入っていない", text, StringComparison.Ordinal);
            Assert.Contains("その大部分はこのアプリには入っていない", text, StringComparison.Ordinal);
            Assert.Contains(FirstRunViewModel.DownloadSizeFor(variant), text, StringComparison.Ordinal);
        }

        Assert.Contains("大部分", UiStrings.AboutLicensesNote, StringComparison.Ordinal);
    }
}
