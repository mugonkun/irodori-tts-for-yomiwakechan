using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using IrodoriTtsYwk.Launcher.Mvvm;
using IrodoriTtsYwk.Launcher.Services.Control;

namespace IrodoriTtsYwk.Launcher.ViewModels;

/// <summary>一覧の 1 行（設定の「使う GPU」）。</summary>
/// <param name="Entry">契約 ⑽ 10-3 の 1 枚。</param>
/// <param name="Label">画面の 1 行（名前・メモリ・添え書き）。</param>
/// <param name="Selectable">選べるか（使える板・部品を取得すれば使える板）。</param>
public sealed record GpuPickRow(GpuEntry Entry, string Label, bool Selectable)
{
    public string Id => Entry.Id;

    /// <summary>部品（実行系）を取得してからでないと動かせない板。</summary>
    public bool NeedsAcquisition => GpuPickerViewModel.NeedsAcquisition(Entry);

    public override string ToString() => Label;
}

/// <summary>
/// 設定の「使う GPU」（両対応版・司令官の号令 2026-12-24＝「ユーザーがUI上で選択可能」）。
/// <para>
/// Astra の意見のとおり＝<b>選んだだけでは切り替えない</b>（別に〔切り替える〕を押す）・
/// <b>使えない板も理由つきで並べて選べなくする</b>・<b>1 枚だけの人には選ぶ欄を出さず名前だけ</b>。
/// 言葉は板の名前で言う（CUDA／ROCm は出さない）。
/// </para>
/// <para>
/// 一覧と切り替えは<b>制御の口と同じ 1 本</b>を通る（<see cref="ControlCoordinator"/>）＝
/// 読み分けちゃん2 から頼まれた切り替えと、ここで押した切り替えは、同じ路・同じ状態である。
/// </para>
/// </summary>
public sealed class GpuPickerViewModel : ObservableObject
{
    private Func<bool, CancellationToken, Task<IReadOnlyList<GpuEntry>>>? _list;
    private Func<GpuPickRow, Task<string?>>? _switch;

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
        ReportCommand = new RelayCommand(Report, () => ReportAction is not null);
    }

    /// <summary>
    /// 知らせるのに要る中身をコピーする手（主窓が差す）。返り＝画面に出す 1 行。
    /// </summary>
    public Func<string?>? ReportAction { get; set; }

    public RelayCommand ReportCommand { get; }

    private void Report()
    {
        if (ReportAction is { } action)
        {
            Message = action() ?? string.Empty;
        }
    }

    /// <summary>主窓が差す 2 つの手（一覧・切り替え）。差さるまでは何も出さない。</summary>
    public void Attach(
        Func<bool, CancellationToken, Task<IReadOnlyList<GpuEntry>>> list,
        Func<GpuPickRow, Task<string?>> switchTo)
    {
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
                RaiseSwitch();
                RaiseSelectedNote();
            }
        }
    }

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

    /// <summary>選ぶ欄を出すか＝選べる板が 2 枚以上（1 枚だけの人には名前だけ）。</summary>
    public bool HasChoice =>
        Rows.Count(static r => r.Selectable) >= 2 || SelectedBoardMissing || CanLeaveCpu;

    /// <summary>
    /// CPU で動かしていて、選べる板が在る＝1 枚だけでも、その板へ戻る釦を出す
    /// （無いと、戻る路が 設定 › 詳細 の「動かし方」しか残らない）。
    /// </summary>
    private bool CanLeaveCpu => _runsOnCpu && Rows.Any(static r => r.Selectable);

    /// <summary>
    /// 選んである板が一覧に居ない（外した・差し替えた）＝選べる板が 1 枚でも、選ぶ欄と釦を出す
    /// （実機・2026-12-24＝外付けの RTX を外すと、残った 1 枚へ選び直す所がどこにも無かった）。
    /// </summary>
    public bool SelectedBoardMissing =>
        _selectedIdFromControl is not null
        && Rows.Any(static r => r.Selectable)
        && Rows.All(r => r.Id != _selectedIdFromControl);

    /// <summary>一覧に在る（選べない物も含む）板の数が 2 枚以上か＝使えない板の理由を見せる値打ちが在る。</summary>
    public bool HasList => Rows.Count >= 2 || SelectedBoardMissing || CanLeaveCpu;

    /// <summary>〔切り替える〕を押せるか＝選べる行を選んでいて、いまの板と違い、ほかの操作が進んでいない。</summary>
    public bool CanSwitch =>
        _switch is not null
        && !_busy
        && _selected is { Selectable: true } row
        && row.Id != _currentId
        && _controlState is not (ControlContract.StateSwitching or ControlContract.StateSuspending);

    /// <summary>選ぶ欄を触れるか＝切り替えの最中・休止へ向かう間・押した直後は触れない。</summary>
    public bool CanPick =>
        !_busy && _controlState is not (ControlContract.StateSwitching or ControlContract.StateSuspending);

    /// <summary>取得を挟んだ切り替えが済んだ（主窓が、使えるようになった回に呼ぶ）。</summary>
    public void NoteSwitched() => Message = UiStrings.GpuPickerSwitched;

    /// <summary>試作の板（使えるが、実機で確かめていない世代）を選んでいるか。</summary>
    public bool SelectedIsExperimental => _selected is { Entry: var e } && IsExperimental(e);

    /// <summary>〔結果の知らせ方〕を出すか＝試作の板を選んでいる間と、切り替えられなかった後。</summary>
    public bool ReportVisible => ReportAction is not null && (SelectedIsExperimental || _switchFailed);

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

            if (IsExperimental(row.Entry))
            {
                lines.Add(UiStrings.GpuPickerExperimentalNote);
                if (IsLegacy(row.Entry))
                {
                    lines.Add(UiStrings.GpuPickerLegacyNote);
                }
            }

            if (row.NeedsAcquisition)
            {
                lines.Add(UiStrings.GpuPickerAcquireNote);
            }

            return lines.Count == 0 ? UiStrings.GpuPickerNote : string.Join("\n", lines);
        }
    }

    /// <summary>試作の板か（<b>純関数</b>）＝使える（か、取得すれば使える）が、実機で確かめていない世代。</summary>
    public static bool IsExperimental(GpuEntry entry) =>
        !entry.Verified && (entry.Usable || NeedsAcquisition(entry)) && entry.Vendor == "amd"
        // 確かめた世代の、確かめていない板（Radeon 8050S）は試作ではない＝「動作は未確認」の添え書きだけ。
        && Contracts.RadeonGenerations.ForArch(entry.Arch) is not { Verified: true };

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
        else if (entry.Usable && !entry.Verified)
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

        var keep = _selected?.Id;
        Rows.Clear();
        foreach (var entry in entries)
        {
            Rows.Add(new GpuPickRow(entry, LabelFor(entry), entry.Usable || NeedsAcquisition(entry)));
        }

        _currentId = entries.FirstOrDefault(static e => e.Current)?.Id ?? _currentId;
        var wanted = keep ?? entries.FirstOrDefault(static e => e.Selected)?.Id ?? _currentId;
        _selected = Rows.FirstOrDefault(r => r.Id == wanted) ?? Rows.FirstOrDefault(static r => r.Selectable);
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
    public void ApplyControl(
        string? controlState, string? currentId, string? selectedId, string? targetId = null, bool runsOnCpu = false)
    {
        if (_runsOnCpu != runsOnCpu)
        {
            _runsOnCpu = runsOnCpu;
            RaisePropertyChanged(nameof(HasChoice));
            RaisePropertyChanged(nameof(HasList));
        }

        if (_selectedIdFromControl != selectedId)
        {
            _selectedIdFromControl = selectedId;
            RaisePropertyChanged(nameof(SelectedBoardMissing));
            RaisePropertyChanged(nameof(HasChoice));
            RaisePropertyChanged(nameof(HasList));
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
            _toId = targetId ?? selectedId;
            _switchFailed = false;
        }

        // 切り替えが済んだ・できなかった回は、「切り替えています」の 1 行を結末の 1 行に替える。
        if (leaving)
        {
            _switchFailed = controlState == ControlContract.StateFailed;
            Message = _switchFailed ? UiStrings.GpuPickerSwitchFailed : UiStrings.GpuPickerSwitched;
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
            _currentId = null;
        }
        else if (currentId is not null)
        {
            _currentId = currentId;
        }
        else if (controlState is ControlContract.StateSleeping or ControlContract.StateStopped
                 or ControlContract.StateFailed)
        {
            // 載っていない間は「次に使う板」を名乗る。
            _currentId = selectedId ?? _currentId;
        }

        RepaintCurrent();
        RaiseSwitch();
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
        Rows.FirstOrDefault(r => r.Id == id)?.Entry.Name ?? UiStrings.GpuPickerNoBoard;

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
        CurrentText = row is null
            ? _runsOnCpu ? UiStrings.GpuPickerOnCpu : (idle && Rows.Count > 0 ? UiStrings.GpuPickerNone : UiStrings.GpuPickerUnknown)
            : string.Format(
                System.Globalization.CultureInfo.InvariantCulture, UiStrings.GpuPickerCurrentFormat, row.Entry.Name);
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
