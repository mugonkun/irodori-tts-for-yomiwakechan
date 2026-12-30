using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using IrodoriTtsYwk.Launcher.Contracts;
using IrodoriTtsYwk.Launcher.Mvvm;
using IrodoriTtsYwk.Launcher.Services.Control;
using IrodoriTtsYwk.Launcher.Services.Models;

namespace IrodoriTtsYwk.Launcher.ViewModels;

/// <summary>一覧の 1 行（主窓の「使う GPU」）。</summary>
/// <param name="Entry">契約 ⑽ 10-3 の 1 枚。<b>null＝「CPU（高速）」の行</b>（板ではない・画面だけの行）。</param>
/// <param name="Label">画面の 1 行（名前・メモリ・添え書き）。</param>
/// <param name="Selectable">選べるか（使える板・部品を取得すれば使える板）。</param>
/// <param name="NeedsAcquisition">部品（実行系）を取得してからでないと動かせない行。</param>
public sealed record GpuPickRow(GpuEntry? Entry, string Label, bool Selectable, bool NeedsAcquisition)
{
    /// <summary>
    /// 「CPU（高速）」の行の鍵。<b>この一覧の中で行を見分けるだけ</b>に使う＝板の id ではないので、
    /// 制御の口にも設定にも渡さない（渡す側は <see cref="RunsOnCpuFast"/> を先に見る）。
    /// </summary>
    public const string CpuFastId = "row:" + RuntimeVariants.CpuFast;

    public static GpuPickRow ForGpu(GpuEntry entry) => new(
        entry,
        GpuPickerViewModel.LabelFor(entry),
        entry.Usable || GpuPickerViewModel.NeedsAcquisition(entry),
        GpuPickerViewModel.NeedsAcquisition(entry));

    public static GpuPickRow ForCpuFast(CpuFastPick pick)
    {
        ArgumentNullException.ThrowIfNull(pick);
        return new(
            null,
            CpuFastName + (pick.NeedsAcquisition
                ? UiStrings.GpuPickerNeedsAcquisitionSuffix
                : UiStrings.GpuPickerCpuSuffix),
            Selectable: true,
            pick.NeedsAcquisition);
    }

    private static string CpuFastName => BandText.VariantName(RuntimeVariants.CpuFast);

    /// <summary>「CPU（高速）」の行か＝板ではなく、動かし方を選ぶ行。</summary>
    public bool RunsOnCpuFast => Entry is null;

    public string Id => Entry?.Id ?? CpuFastId;

    /// <summary>1 行の中で名乗る名前（板の名前・「CPU（高速）」）。</summary>
    public string Name => Entry?.Name ?? CpuFastName;

    public override string ToString() => Label;
}

/// <summary>
/// 「使う GPU」の欄の終わりに足す「CPU（高速）」の材料（司令官の裁定 2026-12-29）。
/// </summary>
/// <param name="NeedsAcquisition">一式か声のデータがまだ無い（＝はじめの準備から）。</param>
/// <param name="Selected">いまの設定が CPU（高速）か。</param>
public sealed record CpuFastPick(bool NeedsAcquisition, bool Selected)
{
    /// <summary>出してよい回だけ返す（<see cref="AppPaths.CanOfferCpuFast"/>）。null＝行を出さない。</summary>
    public static CpuFastPick? From(AppPaths paths, LauncherSettings settings)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(settings);
        return paths.CanOfferCpuFast()
            ? new CpuFastPick(
                !AcquisitionCheck.Check(paths, RuntimeVariants.CpuFast).Ready,
                RuntimeVariants.IsCpuFast(settings.Variant))
            : null;
    }
}

/// <summary>
/// 主窓の「使う GPU」（両対応版・司令官の号令 2026-12-24＝「ユーザーがUI上で選択可能」）。
/// <para>
/// Astra の意見のとおり＝<b>選んだだけでは切り替えない</b>（別に〔切り替える〕を押す）・
/// <b>使えない板も理由つきで並べて選べなくする</b>・<b>1 枚だけの人には選ぶ欄を出さず名前だけ</b>。
/// 言葉は板の名前で言う（CUDA／ROCm は出さない）。
/// </para>
/// <para>
/// 一覧と切り替えは<b>制御の口と同じ 1 本</b>を通る（<see cref="ControlCoordinator"/>）＝
/// 読み分けちゃん2 から頼まれた切り替えと、ここで押した切り替えは、同じ路・同じ状態である。
/// </para>
/// <para>
/// <b>終わりの 1 行だけは板ではない</b>＝「CPU（高速）」（司令官の裁定 2026-12-29「足してください」）。
/// <b>この欄だけの行</b>で、制御の口の一覧（<c>GET /ywk/gpus</c>）にも選ぶ口にも出ない。
/// </para>
/// </summary>
public sealed class GpuPickerViewModel : ObservableObject
{
    private Func<bool, CancellationToken, Task<IReadOnlyList<GpuEntry>>>? _list;
    private Func<GpuPickRow, Task<string?>>? _switch;
    private Func<CpuFastPick?>? _cpuFast;

    private GpuPickRow? _selected;
    private string _currentText = UiStrings.GpuPickerUnknown;
    private string _message = string.Empty;
    private string? _currentId;
    private string? _controlState;
    private bool _busy;
    private string? _fromId;
    private string? _toId;
    private bool _switchFailed;

    public GpuPickerViewModel()
    {
        SwitchCommand = new AsyncRelayCommand(SwitchAsync, () => CanSwitch);
        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync(refresh: true));
        ReportCommand = new AsyncRelayCommand(ReportAsync, () => ReportAction is not null);
    }

    /// <summary>
    /// 知らせるのに要る中身をコピーする手（主窓が差す）。返り＝画面に出す 1 行。
    /// </summary>
    public Func<Task<string?>>? ReportAction { get; set; }

    public AsyncRelayCommand ReportCommand { get; }

    private async Task ReportAsync()
    {
        if (ReportAction is { } action)
        {
            Message = await action().ConfigureAwait(true) ?? string.Empty;
        }
    }

    /// <summary>主窓が差す手（板の一覧・切り替え）。差さるまでは何も出さない。</summary>
    /// <param name="list">板の一覧（制御の口と同じ物）。</param>
    /// <param name="switchTo">〔切り替える〕の手。返りは画面に出す 1 行。</param>
    /// <param name="cpuFast">「CPU（高速）」の行の材料（一覧を読むたびに見る・null を返す回は行を出さない）。</param>
    public void Attach(
        Func<bool, CancellationToken, Task<IReadOnlyList<GpuEntry>>> list,
        Func<GpuPickRow, Task<string?>> switchTo,
        Func<CpuFastPick?>? cpuFast = null)
    {
        _cpuFast = cpuFast;
        _list = list ?? throw new ArgumentNullException(nameof(list));
        _switch = switchTo ?? throw new ArgumentNullException(nameof(switchTo));
    }

    public ObservableCollection<GpuPickRow> Rows { get; } = [];

    public AsyncRelayCommand SwitchCommand { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>選んである行（<b>選んだだけでは切り替わらない</b>）。</summary>
    public GpuPickRow? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                _cpuFastPresumed = false;
                RaiseSwitch();
                RaiseSelectedNote();
            }
        }
    }

    /// <summary>選んである「CPU（高速）」は、板が 1 枚も見えないので仮に選んだ物か（利用者が選んだのではない）。</summary>
    private bool _cpuFastPresumed;

    private bool _runsOnCpu;

    /// <summary>制御の口が言う「次に使う板」（一覧に居ない事が在る＝外した板）。</summary>
    private string? _selectedIdFromControl;

    /// <summary>「いま使っている GPU：…」の 1 行。</summary>
    public string CurrentText
    {
        get => _currentText;
        private set => SetProperty(ref _currentText, value);
    }

    /// <summary>結果や断りの 1 行。</summary>
    public string Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    /// <summary>選ぶ欄を出すか＝選べる行が 2 つ以上（板 1 枚だけで CPU（高速）も出せない人には名前だけ）。</summary>
    public bool HasChoice =>
        Rows.Count(static r => r.Selectable) >= 2 || SelectedBoardMissing || CanLeaveCpu || CanMoveToCpuFast;

    /// <summary>
    /// CPU で動かしていて、選べる板が在る＝1 枚だけでも、その板へ戻る釦を出す
    /// （無いと、戻る路が 設定 › 詳細 の「動かし方」しか残らない）。
    /// </summary>
    private bool CanLeaveCpu => _runsOnCpu && Rows.Any(static r => r is { Selectable: true, RunsOnCpuFast: false });

    /// <summary>選べる板が 1 枚も無くても、CPU（高速）へ移れる（もうそれで動いている回は、選ぶ物が無い）。</summary>
    private bool CanMoveToCpuFast => Rows.Any(r => r.RunsOnCpuFast && CanSwitchTo(r));

    /// <summary>
    /// 選んである板が一覧に居ない（外した・差し替えた）＝選べる板が 1 枚でも、選ぶ欄と釦を出す
    /// （実機・2026-12-24＝外付けの RTX を外すと、残った 1 枚へ選び直す所がどこにも無かった）。
    /// </summary>
    public bool SelectedBoardMissing =>
        _selectedIdFromControl is not null
        && Rows.Any(static r => r.Selectable)
        && Rows.All(r => r.Id != _selectedIdFromControl);

    /// <summary>一覧に在る（選べない物も含む）板の数が 2 枚以上か＝使えない板の理由を見せる値打ちが在る。</summary>
    public bool HasList => Rows.Count >= 2 || SelectedBoardMissing || CanLeaveCpu || CanMoveToCpuFast;

    /// <summary>〔切り替える〕を押せるか＝選べる行を選んでいて、いまの板と違い、ほかの操作が進んでいない。</summary>
    public bool CanSwitch =>
        _switch is not null
        && !_busy
        && _selected is { Selectable: true } row
        && CanSwitchTo(row)
        && _controlState is not (ControlContract.StateSwitching or ControlContract.StateSuspending);

    /// <summary>
    /// いまの行と違うか。<b>取得が要る行は、いまの行でも押せる</b>＝CPU（高速）へ替えてから
    /// はじめの準備を閉じた人が、同じ釦でやり直せる（板は一式が入ると id が変わるので、もともと押せた）。
    /// </summary>
    private bool CanSwitchTo(GpuPickRow row) => row.Id != _currentId || row.NeedsAcquisition;

    /// <summary>選ぶ欄を触れるか＝切り替えの最中・休止へ向かう間・押した直後は触れない。</summary>
    public bool CanPick =>
        !_busy && _controlState is not (ControlContract.StateSwitching or ControlContract.StateSuspending);

    /// <summary>取得を挟んだ切り替えが済んだ（主窓が、使えるようになった回に呼ぶ）。</summary>
    public void NoteSwitched() => Message = UiStrings.GpuPickerSwitched;

    /// <summary>試作の板（使えるが、実機で確かめていない世代）を選んでいるか。</summary>
    public bool SelectedIsExperimental => _selected is { Entry: { } e } && IsExperimental(e);

    /// <summary>〔結果の知らせ方〕を出すか＝試作の板か、速い動かし方が既定の板を選んでいる間と、切り替えられなかった後。</summary>
    public bool ReportVisible =>
        ReportAction is not null
        && (SelectedIsExperimental || _switchFailed || _selected is { Entry: { } e } && IsFastPath(e));

    /// <summary>
    /// 選んである板について、押す前に知らせる字（2 行ぶんの欄に出る）。
    /// 試作の板＝確かめていない事と、知らせてほしいという頼み／取得が要る板＝大きい取得が始まる事／
    /// それ以外＝切り替えの目安。
    /// </summary>
    public string SelectedNote
    {
        get
        {
            if (_selected is not { } row)
            {
                return UiStrings.GpuPickerNote;
            }

            var lines = new List<string>(3);
            if (SelectedBoardMissing)
            {
                lines.Add(UiStrings.GpuPickerMissingNote);
            }

            if (row.RunsOnCpuFast)
            {
                lines.Add(UiStrings.GpuPickerCpuNote);
            }

            if (row.Entry is { } entry && IsExperimental(entry))
            {
                lines.Add(UiStrings.GpuPickerExperimentalNote);
                if (IsLegacy(entry))
                {
                    lines.Add(UiStrings.GpuPickerLegacyNote);
                }
            }

            if (row.Entry is { } board && IsUnverifiedFastBoard(board))
            {
                lines.Add(UiStrings.UnverifiedBoardNote);
            }

            if (row.NeedsAcquisition)
            {
                lines.Add(AcquireNote(row));
            }

            return lines.Count == 0 ? UiStrings.GpuPickerNote : string.Join("\n", lines);
        }
    }

    /// <summary>
    /// その行に切り替えると、何をどれだけ落とすか（主窓の側が差す・檔を見に行くので画面の糸の外で呼ぶ）。
    /// 差さっていない・答えられない回は、名も量も言い切らない。
    /// </summary>
    public Func<GpuPickRow, (string Variant, AcquisitionNeed? Need)>? NeedOf { get; set; }

    /// <summary>行ごとの註（一覧を読み直した時に作る）。</summary>
    private Dictionary<string, string> _acquireNotes = [];

    private string AcquireNote(GpuPickRow row) =>
        _acquireNotes.TryGetValue(row.Id, out var note) ? note : AcquisitionText.PickerNote(null, null, null);

    private static Dictionary<string, string> NotesFor(
        IEnumerable<GpuPickRow> rows, Func<GpuPickRow, (string Variant, AcquisitionNeed? Need)> needOf)
    {
        var notes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in rows.Where(static r => r.NeedsAcquisition))
        {
            try
            {
                var (variant, need) = needOf(row);
                notes[row.Id] = AcquisitionText.PickerNote(variant, row.Entry?.Name, need);
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                // 量を言えないだけ＝一覧は出す
            }
        }

        return notes;
    }

    /// <summary>試作の板か（<b>純関数</b>）＝使える（か、取得すれば使える）が、実機で確かめていない世代。</summary>
    public static bool IsExperimental(GpuEntry entry) =>
        !entry.Verified && (entry.Usable || NeedsAcquisition(entry)) && entry.Vendor == "amd"
        // 確かめた世代の、確かめていない板（Radeon 8050S）は試作ではない＝「動作は未確認」の添え書きだけ。
        && Contracts.RadeonGenerations.ForArch(entry.Arch) is not { Verified: true };

    /// <summary>
    /// 速い動かし方が既定の板か（<b>純関数</b>）＝gfx1151 以外の Radeon。確かめた板（RX 7600）でも、
    /// 不具合を知らせる口は残す（司令官の指示 2026-12-30）。
    /// </summary>
    public static bool IsFastPath(GpuEntry entry) =>
        entry.Vendor == "amd" && (entry.Usable || NeedsAcquisition(entry))
        && Contracts.RadeonGenerations.ForArch(entry.Arch) is { FastPath: true };

    /// <summary>
    /// 確かめた世代の、確かめていない板か（<b>純関数</b>）＝RX 7600 XT など。<b>取得の前から</b>そう言う＝1〜3 GB を
    /// 落としてから知る形にしない。8050S（gfx1151）は含めない＝字を変えない。
    /// </summary>
    public static bool IsUnverifiedFastBoard(GpuEntry entry) =>
        IsFastPath(entry) && !IsExperimental(entry) && !entry.Verified;

    /// <summary>旧世代の試作の板か（<b>純関数</b>）＝RX 6000／RX 5700。</summary>
    public static bool IsLegacy(GpuEntry entry) =>
        IsExperimental(entry) && Contracts.RadeonGenerations.ForArch(entry.Arch) is { Legacy: true };

    /// <summary>釦の字＝部品の取得が要る板は、そう言ってから進む。</summary>
    public string SwitchText =>
        _selected is { NeedsAcquisition: true } ? UiStrings.GpuPickerAcquireButton : UiStrings.GpuPickerSwitchButton;

    /// <summary>部品を取得すれば使える板か（<b>純関数</b>）。</summary>
    public static bool NeedsAcquisition(GpuEntry entry) =>
        !entry.Usable && entry.ReasonCode == ControlContract.GpuRuntimeNotInstalled;

    /// <summary>
    /// ドライバが古くて、選べる RTX 用のどれも動かない回の 1 行（<b>純関数</b>・動く物が在る・版が判らない回は null）。
    /// 読み上げを止めて取得を開く前に断る＝動かない動かし方を設定に残さない。
    /// </summary>
    public static string? DriverTooOldLine(IReadOnlyList<string> cudaVariants, string? driverVersion)
    {
        ArgumentNullException.ThrowIfNull(cudaVariants);
        if (cudaVariants.Count == 0
            || cudaVariants.Any(v => !Services.Gpu.VariantRecommendation.IsBelowMinimum(v, driverVersion)))
        {
            return null;
        }

        // 並びは新しい順＝最後の物の下限が、いちばん低い。
        return string.Format(
            System.Globalization.CultureInfo.InvariantCulture, UiStrings.GpuPickerDriverTooOldFormat,
            driverVersion!.Trim(), Contracts.DriverRequirement.Minimum(cudaVariants[^1]));
    }

    /// <summary>1 行の字を組む（<b>純関数</b>）。</summary>
    public static string LabelFor(GpuEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var label = entry.Name;
        if (entry.VramTotal is long bytes && bytes > 0 && !entry.SharedMemory)
        {
            label += "（" + (bytes / (double)(1L << 30)).ToString("0", System.Globalization.CultureInfo.InvariantCulture)
                     + " GB）";
        }

        if (IsExperimental(entry))
        {
            label += IsLegacy(entry)
                ? UiStrings.GpuPickerLegacySuffix
                : UiStrings.GpuPickerExperimentalSuffix;
        }
        else if ((entry.Usable && !entry.Verified) || IsUnverifiedFastBoard(entry))
        {
            label += UiStrings.GpuPickerUnverifiedSuffix;
        }

        if (entry.Usable)
        {
            return label;
        }

        return NeedsAcquisition(entry)
            ? label + UiStrings.GpuPickerNeedsAcquisitionSuffix
            : label + "　— " + (entry.Reason ?? UiStrings.GpuPickerUnusable);
    }

    /// <summary>
    /// CPU（高速）で動いているのに、その行がまだ「取得が要ります」のまま＝準備が済む前に作った行
    /// （読み分けちゃん2 に起こされて、押さずに最後まで通った回。本体の席の実機の通し・2026-12-30）。
    /// </summary>
    public bool CpuFastRowIsStale(bool runsOnCpu) =>
        runsOnCpu && Rows.Any(static r => r is { RunsOnCpuFast: true, NeedsAcquisition: true });

    /// <summary>一覧を読み直す（<paramref name="refresh"/>＝板を数え直す）。</summary>
    public async Task RefreshAsync(bool refresh = false)
    {
        if (_list is null)
        {
            return;
        }

        IReadOnlyList<GpuEntry> entries;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            entries = await _list(refresh, cts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            Message = UiStrings.GpuPickerListFailed;
            return;
        }

        var rows = entries.Select(GpuPickRow.ForGpu).ToList();

        // CPU（高速）は**いつも終わりに 1 行**（板の並びには混ぜない）。
        var cpuFast = _cpuFast?.Invoke();
        if (cpuFast is not null)
        {
            rows.Add(GpuPickRow.ForCpuFast(cpuFast));
        }

        // 押す前に言う量＝檔の在否から（画面の糸の外で見て、行を並べる前に済ませる）。
        if (NeedOf is { } needOf)
        {
            _acquireNotes = await Task.Run(() => NotesFor(rows, needOf)).ConfigureAwait(true);
        }

        // 仮に選んだ CPU（高速）は引き継がない＝板が見えた回に、利用者が選んだ物と取り違えない。
        var keep = _cpuFastPresumed ? null : _selected?.Id;
        Rows.Clear();
        foreach (var row in rows)
        {
            Rows.Add(row);
        }

        _currentId = entries.FirstOrDefault(static e => e.Current)?.Id ?? _currentId;
        if (cpuFast is { Selected: true } && _currentId is null && _controlState is null)
        {
            // 開いた直後で、口の状態がまだ 1 度も届いていない回＝設定の動かし方を名乗る。
            _currentId = GpuPickRow.CpuFastId;
            _runsOnCpu = true;
        }

        var wanted = keep
            ?? (cpuFast is { Selected: true } ? GpuPickRow.CpuFastId : null)
            ?? entries.FirstOrDefault(static e => e.Selected)?.Id
            ?? _currentId;
        var found = Rows.FirstOrDefault(r => r.Id == wanted)
                    ?? Rows.FirstOrDefault(static r => r is { Selectable: true, RunsOnCpuFast: false });

        // **GPU の人に CPU（高速）を勝手に選ばない**＝調べが時間切れの回は、選べる行がこれしか残らない。
        // 仮に選ぶのは、設定がもう CPU（高速）の回と、板が 1 枚も無い回だけ。
        var presumed = found is null && cpuFast is not null && (cpuFast.Selected || entries.Count == 0);
        _selected = presumed ? Rows[^1] : found;
        _cpuFastPresumed = presumed;
        RaisePropertyChanged(nameof(Selected));
        RaisePropertyChanged(nameof(SelectedBoardMissing));
        RaisePropertyChanged(nameof(HasChoice));
        RaisePropertyChanged(nameof(HasList));
        RepaintCurrent();
        RaiseSwitch();
        RaiseSelectedNote();
    }

    /// <summary>制御の口の状態が動いた（主窓が配る）。</summary>
    /// <param name="controlState">口の状態。</param>
    /// <param name="currentId">いま載っている（載せている最中の）板。</param>
    /// <param name="selectedId">次に使う板。</param>
    /// <param name="targetId">進んでいる切り替えの行き先（切り替えの最中だけ）。</param>
    /// <param name="runsOnCpu">CPU で動かしているか＝どの板も「いま使っている」と言わない（前の板の覚えも消す）。</param>
    /// <param name="runsOnCpuFast">そのうち CPU（高速）か＝終わりの行を「いまの行」にする（従来の CPU には行が無い）。</param>
    /// <param name="switchingToCpuFast">進んでいる切り替えの行き先が CPU（高速）か（板ではないので行き先の id が無い）。</param>
    public void ApplyControl(
        string? controlState, string? currentId, string? selectedId, string? targetId = null, bool runsOnCpu = false,
        bool runsOnCpuFast = false, bool switchingToCpuFast = false)
    {
        var before = _currentId;
        if (_runsOnCpu != runsOnCpu)
        {
            _runsOnCpu = runsOnCpu;
            RaiseHasChoice();
        }

        if (_selectedIdFromControl != selectedId)
        {
            _selectedIdFromControl = selectedId;
            RaisePropertyChanged(nameof(SelectedBoardMissing));
            RaiseHasChoice();
            RaiseSelectedNote();
        }

        var entering = controlState == ControlContract.StateSwitching
                       && _controlState != ControlContract.StateSwitching;
        var leaving = _controlState == ControlContract.StateSwitching
                      && controlState != ControlContract.StateSwitching;

        if (entering)
        {
            // **途中の板を「いま使っている」と言わない**（Astra の 3 回目の検分 2）＝元の板と行き先を覚える。
            _fromId = _currentId;
            _toId = switchingToCpuFast ? GpuPickRow.CpuFastId : targetId ?? selectedId;
            _switchFailed = false;
        }

        // 切り替えが済んだ・できなかった回は、「切り替えています」の 1 行を結末の 1 行に替える。
        if (leaving)
        {
            _switchFailed = controlState == ControlContract.StateFailed;
            Message = !_switchFailed ? UiStrings.GpuPickerSwitched
                : _fromId == GpuPickRow.CpuFastId ? UiStrings.GpuPickerSwitchFailedFromCpu
                : UiStrings.GpuPickerSwitchFailed;
        }
        else if (controlState is ControlContract.StateReady or ControlContract.StateWarming
                 or ControlContract.StateLoading)
        {
            _switchFailed = false;
        }

        if (controlState == ControlContract.StateSwitching)
        {
            // 行き先の板は、載り切るまで「いまの板」にしない。
            _controlState = controlState;
            RepaintCurrent();
            RaiseSwitch();
            return;
        }

        _controlState = controlState;
        if (runsOnCpu)
        {
            _currentId = runsOnCpuFast ? GpuPickRow.CpuFastId : null;
        }
        else if (currentId is not null)
        {
            _currentId = currentId;
        }
        else if (controlState is ControlContract.StateSleeping or ControlContract.StateStopped
                 or ControlContract.StateFailed)
        {
            // 載っていない間は「次に使う板」を名乗る。
            _currentId = selectedId ?? (_currentId == GpuPickRow.CpuFastId ? null : _currentId);
        }
        else if (_currentId == GpuPickRow.CpuFastId)
        {
            // GPU で動かしているのに板が判らない回（調べの時間切れ）も、CPU（高速）を「いまの行」に残さない。
            _currentId = selectedId;
        }

        if (_currentId != before)
        {
            FollowCpuFast(before);
            RaiseHasChoice();
        }

        RepaintCurrent();
        RaiseSwitch();
    }

    /// <summary>
    /// CPU（高速）になった・CPU（高速）から離れた回は、選んである行も付いていく
    /// （設定 › 詳細 や はじめの準備から替えた回にも、いまの行が選ばれているように）。
    /// 利用者がほかの行を選んである回は動かさない。板どうしの切り替えは今までどおり。
    /// GPU へ替えたのに行き先の板が判らない回は、選びを空にする＝選んでいない CPU の行を押せる形で残さない。
    /// </summary>
    private void FollowCpuFast(string? before)
    {
        if (before != GpuPickRow.CpuFastId && _currentId != GpuPickRow.CpuFastId)
        {
            return;
        }

        if (before is not null && _selected is not null && _selected.Id != before)
        {
            return;
        }

        var row = Rows.FirstOrDefault(r => r.Id == _currentId);
        if (row is not null || !_runsOnCpu)
        {
            Selected = row;
        }
    }

    private async Task SwitchAsync()
    {
        if (_switch is null || _selected is not { Selectable: true } row)
        {
            return;
        }

        _busy = true;
        RaiseSwitch();
        try
        {
            Message = await _switch(row).ConfigureAwait(true) ?? string.Empty;
        }
        finally
        {
            _busy = false;
            RaiseSwitch();
        }
    }

    private string NameOf(string? id) =>
        Rows.FirstOrDefault(r => r.Id == id)?.Name ?? UiStrings.GpuPickerNoBoard;

    private void RepaintCurrent()
    {
        if (_controlState == ControlContract.StateSwitching)
        {
            CurrentText = string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                UiStrings.GpuPickerSwitchingFromToFormat, NameOf(_fromId), NameOf(_toId));
            return;
        }

        if (_switchFailed)
        {
            CurrentText = string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                UiStrings.GpuPickerFailedFromToFormat, NameOf(_fromId), NameOf(_toId));
            return;
        }

        var row = Rows.FirstOrDefault(r => r.Id == _currentId);

        // 止まっている・起こせなかった・休止の間で、一覧は読めているのに今の板が居ない回は、「調べていない」ではなく
        // 「なし」と言う（外付けを外した回の画面で見つけた＝v2.1.0 は「（まだ調べていません）」と出た）。
        var idle = _controlState is ControlContract.StateFailed or ControlContract.StateStopped
            or ControlContract.StateSleeping;
        CurrentText = row?.Entry is not { } board
            ? _runsOnCpu ? UiStrings.GpuPickerOnCpu : (idle && Rows.Count > 0 ? UiStrings.GpuPickerNone : UiStrings.GpuPickerUnknown)
            : string.Format(
                System.Globalization.CultureInfo.InvariantCulture, UiStrings.GpuPickerCurrentFormat, board.Name);
    }

    private void RaiseHasChoice()
    {
        RaisePropertyChanged(nameof(HasChoice));
        RaisePropertyChanged(nameof(HasList));
    }

    private void RaiseSwitch()
    {
        RaisePropertyChanged(nameof(CanSwitch));
        RaisePropertyChanged(nameof(CanPick));
        RaisePropertyChanged(nameof(SwitchText));
        RaisePropertyChanged(nameof(ReportVisible));
        SwitchCommand.RaiseCanExecuteChanged();
    }

    private void RaiseSelectedNote()
    {
        RaisePropertyChanged(nameof(SelectedNote));
        RaisePropertyChanged(nameof(SelectedIsExperimental));
        RaisePropertyChanged(nameof(ReportVisible));
    }
}
