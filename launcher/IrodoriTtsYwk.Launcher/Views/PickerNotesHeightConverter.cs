using System;
using System.Globalization;
using System.Windows.Data;

namespace IrodoriTtsYwk.Launcher.Views;

/// <summary>
/// 窓の高さから、「使う GPU」の註の欄の上限を決める（<c>MainWindow.xaml</c>）。
/// 低い窓（いちばん小さい 520 px の辺り）では 3 行ぶんに抑えてタブの中身を残し、
/// ふだんの窓では長い註（試作の板の頼みなど）を送らずに読めるようにする。
/// </summary>
public sealed class PickerNotesHeightConverter : IValueConverter
{
    /// <summary>この高さ（px）より低い窓を「低い窓」と読む。</summary>
    public const double ShortWindowBelow = 640;

    /// <summary>低い窓での上限＝3 行ぶん。</summary>
    public const double ShortWindowHeight = 52;

    /// <summary>ふだんの上限。</summary>
    public const double NormalHeight = 84;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is double height && height < ShortWindowBelow ? ShortWindowHeight : NormalHeight;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
