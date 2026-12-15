using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Windspection.App.Player;
using Windspection.Core.Domain;
using Windspection.Core.Geometry;
using Windspection.Core.Measurement;
using Windspection.Core.Review;

namespace Windspection.App.Review;

/// <summary>
/// İnceleme ekranı: 360 video, gezinme, dikdörtgenle bulgu işaretleme, bulgu listesi.
/// Space oynat/duraklat · R dikdörtgen modu · ←/→ 1 sn · Shift+sürükle dikdörtgen.
/// </summary>
public sealed class ReviewWindow : Window
{
    private const int PlaybackWidth = 3840, PlaybackHeight = 1920;
    private const double BoxVisibleSeconds = 1.5;

    private readonly PanoramaView _view = new();
    private readonly Slider _timeline = new() { Minimum = 0, Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _time = new() { Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Width = 150 };
    private readonly TextBlock _status = new() { Foreground = Brushes.LightGray, Margin = new Thickness(8, 4, 8, 4) };
    private readonly TextBlock _distanceStatus = new() { Foreground = Brushes.LightGray, Margin = new Thickness(8, 4, 8, 4), HorizontalAlignment = HorizontalAlignment.Right };
    private readonly ToggleButton _drawToggle = new() { Content = "✚ İşaretle (R)", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0) };
    private readonly Button _play = new() { Content = "▶", Width = 40, Margin = new Thickness(0, 0, 6, 0) };
    private readonly ListBox _list = new() { Background = new SolidColorBrush(Color.FromRgb(17, 24, 39)), Foreground = Brushes.White, BorderThickness = new Thickness(0) };
    private readonly FfmpegFrameSource _source = new();
    private readonly List<Finding> _findings = new();
    private readonly Recording _recording = new();
    private DistanceCurve? _curve;
    private VideoInfo? _info;
    private double _current;
    private bool _playing, _updatingSlider, _grabBusy;
    private double? _pendingGrab;
    private long _seenSeq;
    private FindingType _lastType = FindingCatalog.Default[0];

    public ReviewWindow()
    {
        Title = $"İnceleme (360°) – {AppVersion.Label}"; Width = 1500; Height = 900; Background = new SolidColorBrush(Color.FromRgb(11, 18, 32));

        Button B(string text, RoutedEventHandler h)
        {
            var b = new Button { Content = text, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0) };
            b.Click += h; return b;
        }
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8) };
        bar.Children.Add(B("Kayıtlar / 360 oluştur…", (_, _) => ShowRecordings()));
        bar.Children.Add(B("Dosyadan aç…", async (_, _) => await OpenAsync()));
        bar.Children.Add(_play);
        bar.Children.Add(B("−1 sn", async (_, _) => await SeekTo(_current - 1)));
        bar.Children.Add(B("+1 sn", async (_, _) => await SeekTo(_current + 1)));
        bar.Children.Add(_drawToggle);
        bar.Children.Add(B("İleri bak", (_, _) => _view.View = new ViewDirection(0, 0, 90)));
        bar.Children.Add(B("Bulguları kaydet (JSON)…", (_, _) => ExportJson()));
        _play.Click += async (_, _) => await TogglePlay();
        _drawToggle.Checked += (_, _) => _view.DrawMode = true;
        _drawToggle.Unchecked += (_, _) => _view.DrawMode = false;

        var bottom = new DockPanel { Margin = new Thickness(8, 0, 8, 8) };
        DockPanel.SetDock(_time, Dock.Right);
        bottom.Children.Add(_time);
        bottom.Children.Add(_timeline);
        _timeline.ValueChanged += async (_, e) => { if (!_updatingSlider) await SeekTo(e.NewValue); };

        var side = new DockPanel { Width = 340, Background = _list.Background };
        var header = new TextBlock { Text = "Bulgular", Foreground = Brushes.White, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(12, 10, 12, 6) };
        DockPanel.SetDock(header, Dock.Top);
        side.Children.Add(header);
        side.Children.Add(_list);
        _list.MouseDoubleClick += async (_, _) => { if (_list.SelectedItem is ListBoxItem { Tag: Finding f }) await GoTo(f); };

        var statusBar = new DockPanel();
        DockPanel.SetDock(_distanceStatus, Dock.Right);
        statusBar.Children.Add(_distanceStatus); statusBar.Children.Add(_status);
        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top); DockPanel.SetDock(statusBar, Dock.Bottom); DockPanel.SetDock(bottom, Dock.Bottom); DockPanel.SetDock(side, Dock.Right);
        root.Children.Add(bar); root.Children.Add(statusBar); root.Children.Add(bottom); root.Children.Add(side); root.Children.Add(_view);
        Content = root;

        _view.RectangleDrawn += OnRectangleDrawn;
        CompositionTarget.Rendering += OnRendering;
        PreviewKeyDown += OnKey;
        Closed += (_, _) => { _prepCts?.Cancel(); CompositionTarget.Rendering -= OnRendering; _source.Dispose(); };
        Loaded += async (_, _) =>
        {
            if (OpenOnLoad is { } p) await OpenAsync(p);
            else if (_recording.MasterPath is null) ShowRecordings();
        };
        _status.Text = "Kayıtlar listesinden bir 360 video aç. Sürükle: bak · Tekerlek: yakınlaş · Shift+sürükle veya İşaretle (R): bulgu işaretle.";
        _distanceStatus.Text = "Metraj: video açılmadı";
    }

    // ---- loading ------------------------------------------------------------------------------

    /// <summary>Video to open as soon as the window is shown (from the recordings list).</summary>
    public string? OpenOnLoad { get; init; }

    private void ShowRecordings() =>
        Recordings.RecordingsWindow.ShowFor(path =>
        {
            if (!IsVisible)   // this review was closed meanwhile: open a new one
            {
                new ReviewWindow { Owner = Application.Current.MainWindow, OpenOnLoad = path }.Show();
                return;
            }
            Activate();
            _ = OpenAsync(path);
        });

    public async Task OpenAsync(string? path = null)
    {
        if (path is null)
        {
            var pick = new OpenFileDialog { Filter = "360 video (*.mp4;*.mov)|*.mp4;*.mov|Tümü|*.*" };
            if (pick.ShowDialog(this) != true) return;
            path = pick.FileName;
        }
        var dlg = new { FileName = path };
        await Pause();
        try { _info = await FfmpegFrameSource.ProbeAsync(dlg.FileName); }
        catch (Exception ex) { MessageBox.Show(this, "Video okunamadı (ffprobe gerekli):\n" + ex.Message, "Hata"); return; }
        _recording.MasterPath = dlg.FileName;
        _recording.Width = _info.Width; _recording.Height = _info.Height;
        _recording.FrameRate = _info.Fps; _recording.DurationSeconds = _info.DurationSeconds;
        _timeline.Maximum = _info.DurationSeconds;
        Title = $"İnceleme (360°) – {AppVersion.Label} – {Path.GetFileName(dlg.FileName)}";
        _status.Text = $"{_info.Width}×{_info.Height}, {_info.Fps:0.##} fps, {TimeSpan.FromSeconds(_info.DurationSeconds):mm\\:ss}";
        _ = PrepareDistanceAsync(dlg.FileName);
        await SeekTo(0);
    }

    private CancellationTokenSource? _prepCts;
    private string _distanceMissing = "Video açılmadı.";

    /// <summary>
    /// Reads the robot display from the rear-lens file next to the video, in the background.
    /// The video can be watched meanwhile; findings drawn before it finishes get their distance
    /// filled in when it does.
    /// </summary>
    private async Task PrepareDistanceAsync(string masterPath)
    {
        _prepCts?.Cancel();
        _prepCts = new CancellationTokenSource();
        var ct = _prepCts.Token;
        _curve = null;
        _distanceMissing = "Metraj hazırlanıyor; bitince boş mesafeler kendiliğinden dolar.";
        var lens = LcdPreparation.FindRearLens(masterPath);
        if (lens is null)
        {
            _distanceMissing = "Videonun klasöründe arka lens dosyası (VID_…_10_…insv) yok, robot ekranı okunamıyor. Elle yaz.";
            _distanceStatus.Text = "Metraj: arka lens dosyası yok (elle)";
            return;
        }
        try
        {
            var result = await LcdPreparation.PrepareAsync(masterPath, lens, new Progress<string>(m => _distanceStatus.Text = m), ct);
            if (ct.IsCancellationRequested) return;
            _recording.MasterOffsetSeconds = result.MasterOffsetSeconds;
            _curve = new DistanceCurve(result.Samples);
            if (result.Samples.Count == 0)
            {
                _distanceMissing = "Robot ekranı bu kayıtta okunamadı. Elle yaz.";
                _distanceStatus.Text = "Metraj: ekran okunamadı (elle)";
            }
            else
            {
                var first = TimeSpan.FromSeconds(Math.Max(0, result.Samples[0].TimeSeconds - result.MasterOffsetSeconds));
                var last = TimeSpan.FromSeconds(Math.Max(0, result.Samples[^1].TimeSeconds - result.MasterOffsetSeconds));
                _distanceMissing = $"Bu an ekran okumalarının dışında (metraj {first:mm\\:ss}–{last:mm\\:ss} arası var; başta ve uçta ekran parlıyor). Elle yaz.";
                _distanceStatus.Text = $"Metraj hazır: {first:mm\\:ss}–{last:mm\\:ss} · {result.Samples.Count} okuma · kayma {result.MasterOffsetSeconds:0.0} sn";
            }
            FillMissingDistances();
            UpdateTimeLabel();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _distanceMissing = "Metraj okunamadı: " + ex.Message;
            _distanceStatus.Text = "Metraj okunamadı (ayrıntı: bulgu formunda)";
        }
    }

    /// <summary>Findings drawn before the display was read get their distance now.</summary>
    private void FillMissingDistances()
    {
        if (_curve is null) return;
        foreach (var f in _findings.Where(f => f.DistanceMethod == MeasurementMethod.None))
            if (_curve.At(FindingFactory.LensTime(_recording, f.VideoTimeSeconds), FindingFactory.ExactReadingWindowSeconds) is { } d)
            { f.DistanceFromRootM = Math.Round(d.DistanceM, 2); f.DistanceMethod = d.Method; }
        RefreshList();
    }

    // ---- playback -------------------------------------------------------------------------

    private async Task TogglePlay()
    {
        if (_playing) await Pause(); else Play();
    }

    private void Play()
    {
        if (_info is null || _recording.MasterPath is null) return;
        var (w, h) = PlaybackSize();
        _source.Start(_recording.MasterPath, _current, w, h, _info.Fps);
        _playing = true; _play.Content = "❚❚";
    }

    private async Task Pause()
    {
        if (!_playing) return;
        _source.Stop();
        _playing = false; _play.Content = "▶";
        await GrabAt(_current, full: true);
    }

    private (int W, int H) PlaybackSize() =>
        _info is null ? (PlaybackWidth, PlaybackHeight) : (Math.Min(PlaybackWidth, _info.Width), Math.Min(PlaybackHeight, _info.Height));

    private void OnRendering(object? sender, EventArgs e)
    {
        if (!_playing) return;
        _source.TryTakeLatest(ref _seenSeq, (frame, t) =>
        {
            _view.ShowFrame(frame, _source.Width, _source.Height);
            _current = t;
        });
        SetSlider(_current);
        UpdateBoxes();
        UpdateTimeLabel();
        if (_info is not null && _current >= _info.DurationSeconds - 0.1) _ = Pause();
    }

    private async Task SeekTo(double t)
    {
        if (_info is null) return;
        _current = Math.Clamp(t, 0, _info.DurationSeconds - 0.05);
        SetSlider(_current);
        UpdateTimeLabel();
        UpdateBoxes();
        if (_playing) { Play(); return; }
        await GrabAt(_current, full: true);
    }

    /// <summary>Decodes one frame. While the user drags the slider only the newest request is kept.</summary>
    private async Task GrabAt(double t, bool full)
    {
        if (_recording.MasterPath is null || _info is null) return;
        if (_grabBusy) { _pendingGrab = t; return; }
        _grabBusy = true;
        try
        {
            // Full detail when paused: native size up to 8192 px (texture limit), else playback size.
            var (w, h) = full && _info.Width <= 8192 ? (_info.Width, _info.Height) : PlaybackSize();
            var frame = await FfmpegFrameSource.GrabFrameAsync(_recording.MasterPath, t, w, h);
            if (!_playing) _view.ShowFrame(frame, w, h);
        }
        catch (Exception ex) { _status.Text = ex.Message; }
        finally { _grabBusy = false; }
        if (_pendingGrab is { } next) { _pendingGrab = null; await GrabAt(next, full); }
    }

    private void SetSlider(double t) { _updatingSlider = true; _timeline.Value = t; _updatingSlider = false; }

    private void UpdateTimeLabel()
    {
        var d = _curve?.At(FindingFactory.LensTime(_recording, _current), FindingFactory.ExactReadingWindowSeconds);
        var m = d is { } x ? $" · {x.DistanceM.ToString("0.00", CultureInfo.GetCultureInfo("tr-TR"))} m{(x.Method == MeasurementMethod.Interpolated ? "~" : "")}" : "";
        _time.Text = $"{TimeSpan.FromSeconds(_current):mm\\:ss\\.f}{m}";
    }

    // ---- findings -----------------------------------------------------------------------------

    private async void OnRectangleDrawn(EquirectRect rect, ViewDirection view)
    {
        if (_recording.MasterPath is null) return;
        await Pause();
        var draft = FindingFactory.Create(_recording, Guid.Empty, _lastType, view, rect, _current, _curve, _findings);
        var size = EstimateSizeAsync(rect, _current);
        var dlg = new FindingDialog(draft, _findings, size, _distanceMissing) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        _lastType = FindingCatalog.Find(draft.FindingTypeCode) ?? _lastType;
        _findings.Add(draft);
        RefreshList();
        UpdateBoxes();
    }

    /// <summary>
    /// Measures the rectangle from the robot's motion: the next 9 frames (every 3rd), the robot's
    /// speed from the display readings, triangulation. Null when the robot stands still, there
    /// are no readings, or the spot cannot be followed.
    /// </summary>
    private async Task<SizeEstimate?> EstimateSizeAsync(EquirectRect rect, double time)
    {
        if (_recording.MasterPath is null || _info is null || _curve is null) return null;
        var speed = _curve.SpeedAt(FindingFactory.LensTime(_recording, time));
        if (speed is null) return null;
        const int count = 15, every = 2;   // ≈1 s of travel, ~0.4 m at the usual speed
        var step = speed.Value * every / _info.Fps;
        try
        {
            var (w, h) = PlaybackSize();
            var raw = await FfmpegFrameSource.GrabGrayFramesAsync(_recording.MasterPath, time, count, every, w, h);
            if (raw.Count < 4) return null;
            var frames = raw.Select(b => new GrayImage(w, h, b)).ToList();
            return await Task.Run(() => MotionStereo.Estimate(frames, rect, step));
        }
        catch { return null; }
    }

    private async Task GoTo(Finding f)
    {
        _view.View = f.View;
        await SeekTo(f.VideoTimeSeconds);
    }

    private void UpdateBoxes()
    {
        _view.Boxes = _findings
            .Where(f => Math.Abs(f.VideoTimeSeconds - _current) <= BoxVisibleSeconds)
            .Select(f => new OverlayBox(f.Rect, f.Title, ColorFor(f.Severity)))
            .ToList();
    }

    private static Color ColorFor(Severity s) => s switch
    {
        Severity.Cat1 => Color.FromRgb(59, 130, 246),
        Severity.Cat2 => Color.FromRgb(34, 197, 94),
        Severity.Cat3 => Color.FromRgb(234, 179, 8),
        Severity.Cat4 => Color.FromRgb(249, 115, 22),
        _ => Color.FromRgb(239, 68, 68),
    };

    private void RefreshList()
    {
        _list.Items.Clear();
        foreach (var f in _findings.OrderBy(f => f.DistanceFromRootM))
        {
            var method = f.DistanceMethod switch { MeasurementMethod.LcdOcr => "ekran", MeasurementMethod.Interpolated => "tahmin", MeasurementMethod.None => "yok", _ => "elle" };
            _list.Items.Add(new ListBoxItem
            {
                Tag = f,
                Foreground = Brushes.White,
                Content = $"{f.Severity.Label()}  {f.Title}\n   {(f.DistanceMethod == MeasurementMethod.None ? "metraj yok" : f.DistanceFromRootM.ToString("0.00", CultureInfo.GetCultureInfo("tr-TR")) + $" m ({method})")} · {TimeSpan.FromSeconds(f.VideoTimeSeconds):mm\\:ss\\.f} · {SurfaceClassifier.Turkish(f.Surface)}",
                Padding = new Thickness(8, 4, 8, 4),
            });
        }
    }

    private void ExportJson()
    {
        var dlg = new SaveFileDialog { Filter = "JSON|*.json", FileName = Path.GetFileNameWithoutExtension(_recording.MasterPath ?? "bulgular") + ".findings.json" };
        if (dlg.ShowDialog(this) != true) return;
        var rows = _findings.Select(f => new
        {
            f.Title, f.FindingTypeCode, Cat = f.Severity.Label(), f.Description,
            f.VideoTimeSeconds, f.DistanceFromRootM, DistanceMethod = f.DistanceMethod.ToString(),
            Surface = f.Surface.ToString(), View = new { f.View.YawDeg, f.View.PitchDeg, f.View.HorizontalFovDeg },
            Corners = f.Rect.Corners.Select(c => new { c.U, c.V }),
        });
        File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(new { video = _recording.MasterPath, masterOffsetS = _recording.MasterOffsetSeconds, findings = rows }, new JsonSerializerOptions { WriteIndented = true }));
        _status.Text = $"{_findings.Count} bulgu kaydedildi: {dlg.FileName}";
    }

    private async void OnKey(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return;
        switch (e.Key)
        {
            case Key.Space: e.Handled = true; await TogglePlay(); break;
            case Key.R: _drawToggle.IsChecked = !(_drawToggle.IsChecked ?? false); break;
            case Key.Left: e.Handled = true; await SeekTo(_current - 1); break;
            case Key.Right: e.Handled = true; await SeekTo(_current + 1); break;
        }
    }
}
