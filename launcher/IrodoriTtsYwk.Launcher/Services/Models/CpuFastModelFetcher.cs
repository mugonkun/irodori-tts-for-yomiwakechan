using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using IrodoriTtsYwk.Launcher.Contracts;
using IrodoriTtsYwk.Launcher.Services.Ledger;

namespace IrodoriTtsYwk.Launcher.Services.Models;

/// <summary>
/// CPU（高速）の声のデータ（v5・<c>.gguf</c> 1 檔）を落とす（<c>docs/design/cpu-fast.md</c> §7）。
/// <para>
/// <b>python を起こさない</b>＝CPU（高速）の一式は <c>huggingface_hub</c> を持たず、読む側も
/// Hugging Face のキャッシュの形ではなく <b>檔の路 1 つ</b>（<see cref="AppPaths.CpuFastModelPath"/>）を
/// 受け取るので、一式と同じ <see cref="IDownloader"/>（<c>.part</c> の続き取り・長さと sha256 の検証・
/// 原子的な着地）で足りる。v4 は今までどおり <see cref="ModelFetcher"/> が取る。
/// </para>
/// <para>
/// 着地したら台帳の写し（<see cref="ModelDiff.AppliedLedgerPath"/>）を置く。v5 の路には revision が
/// 入らないので、<b>この写しだけが「中身が新しくなった」を見分ける材料</b>になる
/// （<see cref="AcquisitionCheck.MissingModelFiles"/>）。
/// </para>
/// </summary>
public sealed class CpuFastModelFetcher
{
    private readonly IDownloader _downloader;
    private readonly AppPaths _paths;

    public CpuFastModelFetcher(IDownloader downloader, AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(downloader);
        ArgumentNullException.ThrowIfNull(paths);
        _downloader = downloader;
        _paths = paths;
    }

    /// <summary>
    /// 台帳の中の目当ての 1 檔（<b>純関数</b>）。置き場の檔名と同じ名の檔がちょうど 1 つ在り、
    /// url・sha256・長さが揃っていなければ投げる＝<b>検証できない物は取らない</b>。
    /// </summary>
    /// <exception cref="LedgerException">台帳がこのアプリの待っている形でない。</exception>
    public static (ModelRepo Repo, ModelFile File) FileIn(ModelsLedger ledger)
    {
        ArgumentNullException.ThrowIfNull(ledger);

        var found = ledger.Repos
            .SelectMany(static repo => repo.Files.Select(file => (Repo: repo, File: file)))
            .Where(static pair => string.Equals(
                pair.File.Path.Split('/')[^1], AppPaths.CpuFastModelFileName, StringComparison.Ordinal))
            .ToArray();
        if (found.Length != 1)
        {
            throw new LedgerException(
                LedgerFileNames.ModelsV5 + ".json に " + AppPaths.CpuFastModelFileName + " がちょうど 1 件在るはずが、違う。");
        }

        var file = found[0].File;
        if (string.IsNullOrWhiteSpace(file.Url)
            || string.IsNullOrWhiteSpace(file.Sha256)
            || file.Size is not > 0)
        {
            throw new LedgerException(
                LedgerFileNames.ModelsV5 + ".json の " + AppPaths.CpuFastModelFileName + " に url・sha256・size のどれかが無い。");
        }

        return found[0];
    }

    /// <summary>取得の注文（<b>純関数</b>）＝着地先は、子に渡すのと同じ路。</summary>
    public static DownloadRequest RequestFor(ModelsLedger ledger, AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var (_, file) = FileIn(ledger);
        return new DownloadRequest(
            file.Url, null, paths.CpuFastModelPath, file.Sha256, file.Size, AppPaths.CpuFastModelFileName);
    }

    /// <summary>
    /// いま落とす要が在るバイト（揃っている・台帳が読めない回は 0）。押す前に量を告げるのに使う。
    /// </summary>
    public static long MissingBytes(AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (AcquisitionCheck.MissingModelFiles(paths, RuntimeVariants.CpuFast).Count == 0)
        {
            return 0;
        }

        try
        {
            return FileIn(new LedgerReader(paths.LedgerDir).ReadModels(RuntimeVariants.CpuFast)).File.Size ?? 0;
        }
        catch (LedgerException)
        {
            return 0;
        }
    }

    /// <summary>
    /// 取得する。揃っていれば 1 バイトも落とさない（sha256 は取り直す）。取消は例外で抜ける
    /// （<c>.part</c> は残る＝次は続きから）。
    /// </summary>
    public async Task<ModelFetchResult> FetchAsync(
        IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
    {
        DownloadRequest request;
        try
        {
            request = RequestFor(
                new LedgerReader(_paths.LedgerDir).ReadModels(RuntimeVariants.CpuFast), _paths);
        }
        catch (LedgerException ex)
        {
            return Failed(ModelFetchExitCodes.BadArguments, 0, ex.Message);
        }

        DownloadResult result;
        try
        {
            result = await _downloader.DownloadAsync(request, progress, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 取り手は通信の失敗を結末で返すが、置き場を作れない・前からの檔を読めない回は投げてくる。
            return Failed(ModelFetchExitCodes.DownloadFailed, 0, ex.Message) with
            {
                Failure = HttpDownloader.IsDiskFull(ex) ? DownloadFailureKind.DiskFull : DownloadFailureKind.Network,
            };
        }

        if (!result.Ok)
        {
            return Failed(ModelFetchExitCodes.DownloadFailed, result.Bytes, result.FailureReason) with
            {
                Failure = result.Failure,
            };
        }

        ModelDiff.RecordApplied(_paths, RuntimeVariants.CpuFast);
        return new ModelFetchResult(
            true, ModelFetchExitCodes.Ok, 1, result.Bytes, [],
            ModelFetchExitCodes.Describe(ModelFetchExitCodes.Ok, null));
    }

    private static ModelFetchResult Failed(int code, long bytes, string? reason) => new(
        false, code, 0, bytes,
        new List<string> { AppPaths.CpuFastModelFileName },
        ModelFetchExitCodes.Describe(code, reason));
}
