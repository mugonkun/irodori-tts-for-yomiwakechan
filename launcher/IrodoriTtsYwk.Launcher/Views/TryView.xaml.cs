using System.Windows;
using System.Windows.Controls;
using IrodoriTtsYwk.Launcher.ViewModels;
using Win32 = Microsoft.Win32;

namespace IrodoriTtsYwk.Launcher.Views;

/// <summary>
/// 「発話テスト」（旧「試し撃ち」＝裁定 116）の画面（<see cref="TryViewModel"/> に束縛）。
/// <para>
/// ここに在るのは<b>窓が要る 3 つ</b>だけ＝歩数のプリセット（裁定 10＝10／40）の 2 つのボタンと、
/// 保存先を選ぶ窓（<c>SaveFileDialog</c>）と、画面が隠れた回に 2 欄を残す合図。撃つ前の検分も body の組み立ても
/// <see cref="SpeechRequestBuilder"/>（純関数）に在る。
/// </para>
/// </summary>
public partial class TryView : UserControl
{
    public TryView()
    {
        InitializeComponent();

        // 別のタブへ移ったら、人物像と演技指示を残す（変わっていなければ書かない）。
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is false)
            {
                _ = Model?.SaveCaptionsAsync();
            }
        };

        // 橙の枠の本文は**束縛で出す**（決裁 130 Q4）＝構築時に 1 度書き込む常設の注記を
        // やめたので、ここで文字を入れる行は要らない（TryViewModel.ConcurrencyText）。
    }

    private TryViewModel? Model => DataContext as TryViewModel;

    private void OnSteps10Click(object sender, RoutedEventArgs e) => SetSteps(0);

    private void OnSteps40Click(object sender, RoutedEventArgs e) => SetSteps(1);

    private void SetSteps(int presetIndex)
    {
        if (Model is { } model && presetIndex < TryViewModel.NumStepsPresets.Count)
        {
            model.NumSteps = TryViewModel.NumStepsPresets[presetIndex];
        }
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (Model is not { } model)
        {
            return;
        }

        if (!model.HasAudio)
        {
            MessageBox.Show(
                Window.GetWindow(this),
                UiStrings.TryNothingToSave,
                UiStrings.TrySaveDialogCaption,
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var dialog = new Win32.SaveFileDialog
        {
            Title = UiStrings.TrySaveDialogTitle,
            Filter = UiStrings.TrySaveFilter,
            FileName = model.SuggestedFileName(),
            DefaultExt = ".wav",
            AddExtension = true,
        };

        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            model.Save(dialog.FileName);
        }
    }
}
