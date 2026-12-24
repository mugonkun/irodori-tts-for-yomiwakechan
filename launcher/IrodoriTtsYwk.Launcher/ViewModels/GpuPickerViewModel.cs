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

    public GpuPickerViewModel()
    {
        SwitchCommand = new AsyncRelayCommand(SwitchAsync, () => CanSwitch);
        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync(refresh: true));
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
            }
        }
    }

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
    public bool HasChoice => Rows.Count(static r => r.Selectable) >= 2;

    /// <summary>一覧に在る（選べない物も含む）板の数が 2 枚以上か＝使えない板の理由を見せる値打ちが在る。</summary>
    public bool HasList => Rows.Count >= 2;

    /// <summary>〔切り替える〕を押せるか＝選べる行を選んでいて、いまの板と違い、ほかの操作が進んでいない。</summary>
    public bool CanSwitch =>
        _switch is not null
        && !_busy
        && _selected is { Selectable: true } row
        && row.Id != _currentId
        && _controlState is not (ControlContract.StateSwitching or ControlContract.StateSuspending);

    /// <summary>釦の字＝部品の取得が要る板は、そう言ってから進む。</summary>
    public string SwitchText =>
        _selected is { NeedsAcquisition: true } ? UiStrings.GpuPickerAcquireButton : UiStrings.GpuPickerSwitchButton;

    /// <summary>部品を取得すれば使える板か（<b>純関数</b>）。</summary>
    public static bool NeedsAcquisition(GpuEntry entry) =>
        !entry.Usable && entry.ReasonCode == ControlContract.GpuRuntimeNotInstalled;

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

        if (entry.Usable)
        {
            return entry.Verified ? label : label + UiStrings.GpuPickerUnverifiedSuffix;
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
        RaisePropertyChanged(nameof(HasChoice));
        RaisePropertyChanged(nameof(HasList));
        RepaintCurrent();
        RaiseSwitch();
    }

    /// <summary>制御の口の状態が動いた（主窓が配る）。</summary>
    public void ApplyControl(string? controlState, string? currentId, string? selectedId)
    {
        // 切り替えが済んだ・できなかった回は、「切り替えています」の 1 行を結末の 1 行に替える。
        if (_controlState == ControlContract.StateSwitching && controlState != ControlContract.StateSwitching)
        {
            Message = controlState == ControlContract.StateFailed
                ? UiStrings.GpuPickerSwitchFailed
                : UiStrings.GpuPickerSwitched;
        }

        _controlState = controlState;
        if (currentId is not null)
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

    private void RepaintCurrent()
    {
        var row = Rows.FirstOrDefault(r => r.Id == _currentId);
        CurrentText = row is null
            ? UiStrings.GpuPickerUnknown
            : string.Format(
                System.Globalization.CultureInfo.InvariantCulture, UiStrings.GpuPickerCurrentFormat, row.Entry.Name);
    }

    private void RaiseSwitch()
    {
        RaisePropertyChanged(nameof(CanSwitch));
        RaisePropertyChanged(nameof(SwitchText));
        SwitchCommand.RaiseCanExecuteChanged();
    }
}
