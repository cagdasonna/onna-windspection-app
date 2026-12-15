using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Windspection.App.Stitching;
using Windspection.Core.Insta360;

namespace Windspection.App.Recordings;

/// <summary>
/// "Kayıtlar ve 360 oluşturma": every recording folder under the video folder (E:\360-videos),
/// with its lens files and 360 videos. A 360 video is opened or made from here; while MediaSDK
/// stitches, the lower panel shows progress, time left and the stitcher's log, and can stop it.
/// One window for the whole app, so a running stitch stays visible when the review is closed.
/// </summary>
public sealed class RecordingsWindow : Window
{
    private static RecordingsWindow? _instance;

    private static readonly SolidColorBrush Bg = new(Color.FromRgb(17, 24, 39));
    private static readonly SolidColorBrush Card = new(Color.FromRgb(31, 41, 55));
    private static readonly SolidColorBrush Muted = new(Color.FromRgb(156, 163, 175));
    private static readonly SolidColorBrush Accent = new(Color.FromRgb(37, 99, 235));

    private readonly TextBlock _rootText = new() { Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
    private readonly StackPanel _rows = new();
    private readonly TextBlock _empty = new() { Foreground = Muted, Margin = new Thickness(4, 8, 4, 8), TextWrapping = TextWrapping.Wrap };

    // stitching panel
    private readonly Border _stitchPanel = new() { Background = Card, Padding = new Thickness(14), Margin = new Thickness(12, 0, 12, 12), Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(6) };
    private readonly TextBlock _stitchTitle = new() { Foreground = Brushes.White, FontSize = 16, FontWeight = FontWeights.SemiBold };
    private readonly ProgressBar _bar = new() { Height = 20, Minimum = 0, Maximum = 100, Margin = new Thickness(0, 8, 0, 6) };
    private readonly TextBlock _stitchDetail = new() { Foreground = Muted };
    private readonly TextBox _log = new()
    {
        IsReadOnly = true, Height = 130, Margin = new Thickness(0, 8, 0, 8), FontFamily = new FontFamily("Consolas"), FontSize = 11,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        Background = new SolidColorBrush(Color.FromRgb(11, 18, 32)), Foreground = new SolidColorBrush(Color.FromRgb(209, 213, 219)), BorderThickness = new Thickness(0),
    };
    private readonly Button _stop = Btn("Durdur");
    private readonly Button _openResult = Btn("360 videoyu aç");
    private readonly Button _showLog = Btn("Günlük dosyası");

    private string? _root;
    private CancellationTokenSource? _stitchCts;
    private string? _stitchOutput;
    private Action<string> _open;

    public bool IsStitching => _stitchCts is not null;

    private RecordingsWindow(Action<string> open)
    {
        _open = open;
        Title = "Kayıtlar ve 360 oluşturma"; Width = 1000; Height = 760; Background = Bg;

        var change = Btn("Klasörü değiştir…");
        change.Click += (_, _) => PickRoot();
        var refresh = Btn("Yenile");
        refresh.Click += (_, _) => Refresh();
        var top = new DockPanel { Margin = new Thickness(12) };
        var heading = new TextBlock { Text = "Kayıtlar", Foreground = Brushes.White, FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(heading, Dock.Left);
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(change); right.Children.Add(refresh);
        DockPanel.SetDock(right, Dock.Right);
        top.Children.Add(heading); top.Children.Add(right); top.Children.Add(_rootText);

        var hint = new TextBlock
        {
            Text = "Her satır bir kayıt klasörü (Saha-Türbin-Kanat-Bölüm). \"Aç\" 360 videoyu incelemede açar; \"360 oluştur\" iki lens dosyasından MediaSDK ile yeni 360 video yapar (NVIDIA GPU, 5 dk'lık kayıt ≈ 5 dk).",
            Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 0, 12, 8),
        };

        var list = new StackPanel { Margin = new Thickness(12, 0, 12, 12) };
        list.Children.Add(_empty); list.Children.Add(_rows);
        var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        // stitching panel
        var sp = new StackPanel();
        sp.Children.Add(_stitchTitle);
        sp.Children.Add(_bar);
        sp.Children.Add(_stitchDetail);
        sp.Children.Add(_log);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(_stop); buttons.Children.Add(_openResult); buttons.Children.Add(_showLog);
        sp.Children.Add(buttons);
        _stitchPanel.Child = sp;
        _stop.Click += (_, _) => _stitchCts?.Cancel();
        _openResult.Click += (_, _) => { if (_stitchOutput is not null && File.Exists(_stitchOutput)) _open(_stitchOutput); };
        _showLog.Click += (_, _) =>
        {
            if (_stitchOutput is not null && File.Exists(_stitchOutput + ".log"))
                Process.Start(new ProcessStartInfo("notepad.exe", $"\"{_stitchOutput}.log\"") { UseShellExecute = true });
        };

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top); DockPanel.SetDock(hint, Dock.Top); DockPanel.SetDock(_stitchPanel, Dock.Bottom);
        root.Children.Add(top); root.Children.Add(hint); root.Children.Add(_stitchPanel); root.Children.Add(scroll);
        Content = root;

        Closing += (_, e) =>
        {
            if (!IsStitching) return;
            // Keep the stitch running: hide instead of closing.
            e.Cancel = true; Hide();
        };
        Closed += (_, _) => _instance = null;

        _root = VideoRoot.Get();
        Refresh();
    }

    /// <summary>Shows the single window; <paramref name="open"/> opens a 360 video in the review.</summary>
    public static RecordingsWindow ShowFor(Action<string> open)
    {
        _instance ??= new RecordingsWindow(open);
        _instance._open = open;
        _instance.Show();
        if (_instance.WindowState == WindowState.Minimized) _instance.WindowState = WindowState.Normal;
        _instance.Activate();
        return _instance;
    }

    private static Button Btn(string text) => new()
    {
        Content = text, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 0),
        Background = Accent, Foreground = Brushes.White, BorderThickness = new Thickness(0),
    };

    private void PickRoot()
    {
        var dlg = new OpenFolderDialog { Title = "Kayıt klasörlerinin bulunduğu klasörü seç (ör. E:\\360-videos)", InitialDirectory = _root ?? "" };
        if (dlg.ShowDialog(this) != true) return;
        _root = dlg.FolderName;
        VideoRoot.Set(_root);
        Refresh();
    }

    public void Refresh()
    {
        _rows.Children.Clear();
        _rootText.Text = _root is null ? "Video klasörü seçilmedi" : $"Video klasörü: {_root}";
        if (_root is null || !Directory.Exists(_root))
        {
            _empty.Text = "Kayıt klasörlerinin bulunduğu klasörü seç (\"Klasörü değiştir…\").";
            _empty.Visibility = Visibility.Visible;
            return;
        }
        var folders = new List<(DirectoryInfo Dir, RecordingFileSet? Set, List<string> Videos)>();
        foreach (var d in new DirectoryInfo(_root).EnumerateDirectories().OrderBy(d => d.Name))
        {
            if (d.Name.StartsWith('_') || d.Name.StartsWith('.')) continue;
            try
            {
                var set = RecordingScanner.Scan(d.FullName, recursive: false).FirstOrDefault(s => s.Lens0 is not null || s.Lens1 is not null);
                var videos = d.EnumerateFiles("*.mp4").Select(f => f.FullName).OrderBy(f => f).ToList();
                if (set is not null || videos.Count > 0) folders.Add((d, set, videos));
            }
            catch { /* unreadable folder: skip */ }
        }
        _empty.Text = "Bu klasörde kayıt bulunamadı (içinde VID_…insv dosyaları olan alt klasörler aranır).";
        _empty.Visibility = folders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (dir, set, videos) in folders) _rows.Children.Add(Row(dir, set, videos));
    }

    private UIElement Row(DirectoryInfo dir, RecordingFileSet? set, List<string> videos)
    {
        var info = new StackPanel();
        info.Children.Add(new TextBlock { Text = dir.Name, Foreground = Brushes.White, FontSize = 15, FontWeight = FontWeights.SemiBold });
        var lens = set is null ? "lens dosyası yok"
                 : set.CanStitch ? $"iki lens dosyası ✓ · {set.RecordedAtLocal:dd.MM.yyyy HH:mm}"
                 : string.Join("; ", set.Problems().Where(p => !p.Contains("LRV")));
        info.Children.Add(new TextBlock { Text = lens, Foreground = Muted, Margin = new Thickness(0, 2, 0, 0) });
        info.Children.Add(new TextBlock
        {
            Text = videos.Count == 0 ? "360 video yok" : "360: " + string.Join(" · ", videos.Select(v => $"{Label(v)} ({Size(v)})")),
            Foreground = Muted, TextWrapping = TextWrapping.Wrap,
        });

        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var v in videos)
        {
            var b = Btn("Aç: " + Label(v));
            b.Click += (_, _) => _open(v);
            actions.Children.Add(b);
        }
        if (set?.CanStitch == true)
        {
            var make = Btn("360 oluştur");
            make.Background = new SolidColorBrush(Color.FromRgb(5, 150, 105));
            make.IsEnabled = !IsStitching;
            make.Click += async (_, _) => await Stitch(set);
            actions.Children.Add(make);
        }

        var dock = new DockPanel();
        DockPanel.SetDock(actions, Dock.Right);
        dock.Children.Add(actions); dock.Children.Add(info);
        return new Border { Background = Card, CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 8), Child = dock };
    }

    private static string Label(string video)
    {
        var n = Path.GetFileName(video);
        if (n.EndsWith("-360-sdk.mp4", StringComparison.OrdinalIgnoreCase)) return "Uygulama 360";
        if (n.EndsWith("-360.mp4", StringComparison.OrdinalIgnoreCase)) return "Studio 360";
        return n;
    }

    private static string Size(string path)
    {
        try { return $"{new FileInfo(path).Length / 1e9:0.0} GB"; } catch { return "?"; }
    }

    private async Task Stitch(RecordingFileSet set)
    {
        if (IsStitching) return;
        if (MediaSdkStitcher.StitcherPath() is null)
        {
            MessageBox.Show(this, "MediaSDK bulunamadı. Uygulama klasöründe MediaSDK\\MediaSDKTest.exe olmalı.", "360 oluştur");
            return;
        }
        var output = MediaSdkStitcher.OutputPathFor(set);
        if (File.Exists(output) && MessageBox.Show(this, $"{Path.GetFileName(output)} zaten var. Yeniden oluşturulsun mu? (eskisinin üzerine yazılır)",
                "360 oluştur", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _stitchCts = new CancellationTokenSource();
        _stitchOutput = output;
        var folder = Path.GetFileName(Path.GetDirectoryName(output));
        _stitchPanel.Visibility = Visibility.Visible;
        _stitchTitle.Text = $"360 oluşturuluyor: {folder}";
        _bar.Value = 0; _bar.IsIndeterminate = true;
        _stitchDetail.Text = "MediaSDK başlatılıyor… (ilk yüzde birkaç saniye sonra gelir)";
        _log.Clear();
        _stop.Visibility = Visibility.Visible; _openResult.Visibility = Visibility.Collapsed; _showLog.Visibility = Visibility.Collapsed;
        Refresh();   // disables the other "360 oluştur" buttons

        var started = DateTime.Now;
        DateTime? firstPct = null; var firstValue = 0;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        var lastPct = 0;
        void ShowDetail()
        {
            var elapsed = DateTime.Now - started;
            var left = "";
            if (firstPct is { } t0 && lastPct > firstValue + 1)
            {
                var perPct = (DateTime.Now - t0).TotalSeconds / (lastPct - firstValue);
                left = $" · kalan ≈ {TimeSpan.FromSeconds(perPct * (100 - lastPct)):mm\\:ss}";
            }
            _stitchDetail.Text = $"%{lastPct} · geçen {elapsed:mm\\:ss}{left} · çıktı: {output}";
        }
        timer.Tick += (_, _) => ShowDetail();
        timer.Start();
        try
        {
            await MediaSdkStitcher.StitchAsync(set, output, 5888, 2944,
                new Progress<int>(pct =>
                {
                    if (firstPct is null) { firstPct = DateTime.Now; firstValue = pct; }
                    lastPct = pct; _bar.IsIndeterminate = false; _bar.Value = pct; ShowDetail();
                }),
                _stitchCts.Token,
                new Progress<string>(AppendLog));
            _bar.IsIndeterminate = false; _bar.Value = 100;
            _stitchTitle.Text = $"360 hazır: {folder}";
            _stitchDetail.Text = $"{output} · süre {(DateTime.Now - started):mm\\:ss}";
            _openResult.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException)
        {
            _stitchTitle.Text = $"360 oluşturma durduruldu: {folder}";
            _bar.IsIndeterminate = false;
        }
        catch (Exception ex)
        {
            _stitchTitle.Text = $"360 oluşturulamadı: {folder}";
            _stitchDetail.Text = ex.Message;
            _bar.IsIndeterminate = false;
        }
        finally
        {
            timer.Stop();
            _stitchCts = null;
            _stop.Visibility = Visibility.Collapsed;
            _showLog.Visibility = File.Exists(output + ".log") ? Visibility.Visible : Visibility.Collapsed;
            Refresh();
            if (!IsVisible) Show();
            Activate();
        }
    }

    private void AppendLog(string line)
    {
        _log.AppendText(line + Environment.NewLine);
        if (_log.LineCount > 400) _log.Text = string.Join(Environment.NewLine, _log.Text.Split(Environment.NewLine).TakeLast(300));
        _log.ScrollToEnd();
    }
}
