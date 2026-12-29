using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using IrodoriTtsYwk.Launcher.Contracts;
using IrodoriTtsYwk.Launcher.Services.Gpu;
using IrodoriTtsYwk.Launcher.ViewModels;

namespace IrodoriTtsYwk.Launcher.Services.Control;

/// <summary>
/// 制御の口の頼み事を<b>画面の糸</b>へ渡す繋ぎ（契約 ⑽）。
/// <para>
/// 起動・停止・設定の書き換えは <see cref="MainViewModel"/> が画面の糸で回している
/// （状態帯・設定頁・話者の一覧が同じ回に動く）。口は別の糸で要求を受けるので、ここで
/// <see cref="Dispatcher"/> に載せ替える＝<b>画面の〔起動〕〔停止〕と同じ 1 本を通る</b>。
/// </para>
/// </summary>
public sealed class WindowControlHost : IControlHost
{
    private readonly Dispatcher _dispatcher;
    private readonly MainViewModel _model;
    private readonly AppPaths _paths;
    private readonly IGpuAdapterInfoSource _adapters;

    /// <summary>「もう受けない」を伝える 1 本だけに使う（127.0.0.1 宛て・プロキシを通さない）。</summary>
    private static readonly HttpClient QuiesceClient =
        new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(2) };

    public WindowControlHost(
        Dispatcher dispatcher, MainViewModel model, AppPaths paths, IGpuAdapterInfoSource? adapters = null)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _adapters = adapters ?? new DxgiGpuAdapters();
    }

    public Task<bool> StartServerAsync(CancellationToken cancellationToken) =>
        _dispatcher.InvokeAsync(() => _model.StartServerAsync(cancellationToken)).Task.Unwrap();

    public Task StopServerAsync() =>
        _dispatcher.InvokeAsync(() => _model.StopServerAsync()).Task.Unwrap();

    public async Task<IReadOnlyList<GpuEntry>> ListGpusAsync(bool refresh, CancellationToken cancellationToken)
    {
        var runtimes = new List<ProbedRuntime>();
        var settings = AppServices.Settings;

        if (AppServices.GpuEnumerator is { } enumerator)
        {
            // **入っている実行系ぜんぶに聞く**＝RTX 用と Radeon 用が並んでいれば両方（cu130 と cu126 は
            // 同じ板を見るので、一覧の側が id で 1 枚にまとめる）。入っていない実行系には聞かない。
            foreach (var variant in VariantGate.DetectInstalled(_paths.LedgerDir, _paths.CanOfferCpuFast()))
            {
                if (RuntimeVariants.IsCpu(variant))
                {
                    continue;
                }

                var pythonExe = _paths.ResolvePythonExe(variant);
                if (pythonExe is null)
                {
                    continue; // 台帳は在るが、まだ取得していない
                }

                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    cts.CancelAfter(TimeSpan.FromSeconds(8));
                    var found = await enumerator
                        .EnumerateAsync(
                            new GpuEnumerationRequest(pythonExe, TimeSpan.FromSeconds(6))
                            {
                                SkipNvidiaSmi = RuntimeVariants.IsRocm(variant),
                            },
                            cts.Token)
                        .ConfigureAwait(false);

                    // nvidia-smi は「0 台」と「答えられない」を分けない＝理由 1 行が在る回を「見えなかった」と読む。
                    runtimes.Add(new ProbedRuntime(variant, found.Gpus, found.Gpus.Count > 0 || found.FailureReason is null));
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    runtimes.Add(new ProbedRuntime(variant, [], Probed: false));
                }
                catch (Exception)
                {
                    runtimes.Add(new ProbedRuntime(variant, [], Probed: false));
                }
            }
        }

        // DXGI は COM を叩く＝この糸（口の糸）で回してよい。落ちても空が返るだけ。
        var adapters = await Task.Run(_adapters.Adapters, cancellationToken).ConfigureAwait(false);

        return GpuCatalog.Build(
            runtimes, adapters, settings.GpuUuid, AppServices.Control?.Tracker.CurrentGpu, PrimaryDisplay.Read());
    }

    public Task ApplySelectionAsync(GpuEntry gpu)
    {
        ArgumentNullException.ThrowIfNull(gpu);
        return _dispatcher.InvokeAsync(() =>
        {
            var settings = AppServices.Settings;
            ApplySelection(settings, gpu, variant => _paths.ResolvePythonExe(variant) is not null);
            AppServices.SaveSettings();
            _model.ReapplySettings();
            _model.AppendLog("読み分けちゃん2 からの指定で、使う GPU を「" + gpu.Name + "」にしました。");
        }).Task;
    }

    /// <summary>
    /// 選んだ板を設定に書く（<b>窓も檔も触らない</b>）。RTX ⇔ Radeon、CPU → GPU をまたぐ回は実行系も替える
    /// （その実行系が取得済みのときだけ）。
    /// <para>
    /// 実行系を替える回は、設定の画面と同じく<b>その動かし方の既定も敷く</b>＝綴りだけを書き換えていたころは、
    /// Radeon → CPU → Radeon と戻った利用者の起動時の準備運転が、切れたまま残った。
    /// </para>
    /// </summary>
    public static void ApplySelection(LauncherSettings settings, GpuEntry gpu, Func<string, bool> installed)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(gpu);
        ArgumentNullException.ThrowIfNull(installed);

        if (!string.IsNullOrWhiteSpace(gpu.Variant)
            && !SameRuntime(gpu.Variant, settings.Variant)
            && installed(gpu.Variant))
        {
            Settings.SettingsDefaults.ApplyVariant(settings, gpu.Variant);
        }

        settings.GpuUuid = gpu.Uuid;
        settings.GpuName = gpu.Name;
    }

    public bool RunsOnCpuFast => _model.Status.RunsOnCpuFast;

    public Task ApplyCpuFastAsync() =>
        _dispatcher.InvokeAsync(() =>
        {
            ApplyCpuFast(AppServices.Settings);
            AppServices.SaveSettings();
            _model.ReapplySettings();
            _model.AppendLog("動かし方を「" + BandText.VariantName(RuntimeVariants.CpuFast) + "」にしました。");
        }).Task;

    /// <summary>
    /// 動かし方を CPU（高速）にして、その既定を敷く（<b>窓も檔も触らない</b>）。GPU の覚えは残さない
    /// ＝板の綴りはどこにも書かない。利用者が自分で選んだ印も付ける（はじめの準備が GPU へ決め直さない）。
    /// </summary>
    public static void ApplyCpuFast(LauncherSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Settings.SettingsDefaults.ApplyVariant(settings, RuntimeVariants.CpuFast);
        settings.VariantChosenByUser = true;
        settings.GpuUuid = null;
        settings.GpuName = null;
    }

    public async Task QuiesceAsync(CancellationToken cancellationToken)
    {
        if (AppServices.Server.ProcessId is null || AppServices.Server.BaseAddress is not Uri baseAddress)
        {
            return;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseAddress, "ywk/quiesce"));
            using var response = await QuiesceClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            // 口がまだ無い・もう無い＝伝える相手が居ない
        }
    }

    public async Task<int?> InFlightAsync(CancellationToken cancellationToken)
    {
        if (AppServices.Server.ProcessId is null)
        {
            return null;
        }

        if (AppServices.Wrapper is { } wrapper)
        {
            var status = await wrapper.GetStatusAsync(cancellationToken).ConfigureAwait(false);
            if (status is { Ok: true, Value: { } value })
            {
                return value.RequestsInFlight;
            }
        }

        return AppServices.Server.LatestStatus?.RequestsInFlight;
    }

    /// <summary>同じ実行系の仲間か（cu130 と cu126 はどちらも CUDA＝利用者の選んだ方を動かさない）。</summary>
    /// <remarks>
    /// CUDA どうしのほかは、綴りが同じ回だけ「同じ」＝Radeon は世代ごとに一式が違い、CPU の 2 つも別物。
    /// ここで CPU と CUDA を取り違えると、GPU を選んでも動かし方が CPU のまま残る。
    /// </remarks>
    public static bool SameRuntime(string left, string right) =>
        (RuntimeVariants.IsCuda(left.Trim()) && RuntimeVariants.IsCuda(right.Trim()))
        || string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);
}
