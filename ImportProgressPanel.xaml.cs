// BY @YUZUCREATION
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace Otobiyori;

public partial class ImportProgressPanel : UserControl
{
    private readonly ObservableCollection<TransferRow> _active = [];
    private readonly Dictionary<int, TransferRow> _rows = [];
    private int _total;
    private int _completed;
    private int _missing;
    private bool _running;
    private bool _animations;

    public ImportProgressPanel()
    {
        InitializeComponent();
        ActiveList.ItemsSource = _active;
    }

    internal void Start(string heading, int total, bool animations)
    {
        _rows.Clear();
        _active.Clear();
        _total = total;
        _completed = _missing = 0;
        _running = true;
        _animations = animations && SystemParameters.ClientAreaAnimation;
        Heading.Text = heading;
        Status.Text = $"已处理 0 / {total} 首";
        DismissButton.Visibility = Visibility.Hidden;
        Overall.BeginAnimation(ProgressBar.ValueProperty, null);
        Overall.Value = 0;
        Visibility = Visibility.Visible;
        PageMotion.Reveal(Surface, _animations);
    }

    internal void Report(ImportTrackUpdate update)
    {
        if (!_running) return;
        if (update.Phase is ImportPhase.Ready or ImportPhase.Missing)
        {
            if (_rows.Remove(update.Index, out var row)) _active.Remove(row);
            _completed++;
            if (update.Phase == ImportPhase.Missing) _missing++;
            Status.Text = $"已处理 {_completed} / {_total} 首" +
                          (_missing > 0 ? $" · {_missing} 首待补音源" : "");
            if (_completed == _total) Heading.Text = "正在保存歌单";
        }
        else
        {
            if (!_rows.TryGetValue(update.Index, out var row))
            {
                row = new TransferRow(update.Title);
                _rows.Add(update.Index, row);
                _active.Add(row);
            }
            row.Update(update);
        }
        var fraction = (_completed + _active.Sum(row => row.Fraction)) / Math.Max(1, _total);
        SetProgress(fraction * 100);
    }

    internal void Finish(int playable, int missing, int skipped = 0)
    {
        var message = missing == 0 ? $"已保存 {playable} 首可播放歌曲" : $"{playable} 首可播放 · {missing} 首待补音源";
        if (skipped > 0) message += $" · 已跳过 {skipped} 首";
        End("导入完成", message, complete: true);
    }

    internal void FinishLocalFill(int restored, int missing) => End("本地音源检查完成",
        $"已补齐 {restored} 首 · 还有 {missing} 首待补音源", complete: true);

    internal void FinishAutoFill(int restored, int missing) => End("自动补齐完成",
        $"已补齐 {restored} 首 · 还有 {missing} 首待补音源", complete: true);

    internal void FinishDownload(string playlist) => End("下载完成", $"已保存到下载目录和「{playlist}」歌单。", complete: true);

    internal void FailDownload(string message) => End("下载中断", message, complete: false);

    internal void Fail(string message) => End("导入中断", message, complete: false);

    private void End(string title, string status, bool complete)
    {
        _running = false;
        _rows.Clear();
        _active.Clear();
        Heading.Text = title;
        Status.Text = status;
        DismissButton.Visibility = Visibility.Visible;
        if (complete) SetProgress(100);
    }

    private void SetProgress(double value)
    {
        var from = Overall.Value;
        Overall.BeginAnimation(ProgressBar.ValueProperty, null);
        Overall.Value = value;
        if (_animations)
            Overall.BeginAnimation(ProgressBar.ValueProperty, new DoubleAnimation(from, value, TimeSpan.FromMilliseconds(145))
            {
                FillBehavior = FillBehavior.Stop,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
    }

    private void OnDismiss(object sender, RoutedEventArgs e) => Visibility = Visibility.Collapsed;

    private void OnTransferLoaded(object sender, RoutedEventArgs e) =>
        PageMotion.Reveal((FrameworkElement)sender, _animations, 4);

    private sealed class TransferRow(string title) : INotifyPropertyChanged
    {
        public string Title { get; } = title;
        public string Caption { get; private set; } = "";
        public double Fraction { get; private set; }
        public Visibility MeterVisibility { get; private set; } = Visibility.Collapsed;
        public event PropertyChangedEventHandler? PropertyChanged;

        internal void Update(ImportTrackUpdate update)
        {
            Fraction = update.TotalBytes > 0 ? (double)update.Bytes / update.TotalBytes : 0;
            MeterVisibility = update.TotalBytes > 0 ? Visibility.Visible : Visibility.Collapsed;
            Caption = update.Phase switch
            {
                ImportPhase.Downloading => $"{Fraction:P0} · {update.Bytes / 1048576d:0.0}/{update.TotalBytes / 1048576d:0.0} MB",
                ImportPhase.Copying => "保存本地音频",
                _ => "查找音源",
            };
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }
    }
}
