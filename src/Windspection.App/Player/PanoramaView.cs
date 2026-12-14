using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using Windspection.Core.Geometry;

namespace Windspection.App.Player;

/// <summary>A finding box to draw on top of the view.</summary>
public sealed record OverlayBox(EquirectRect Rect, string Label, Color Color);

/// <summary>
/// 360° viewer: the equirectangular frame is a texture on the inside of a sphere, seen through a
/// WPF perspective camera (GPU). The camera uses exactly the <see cref="ViewDirection"/>
/// conventions of Core, so a rectangle drawn here is stored, re-drawn and rendered into report
/// images at the same place.
///
/// Mouse: left-drag looks around, wheel zooms. Rectangle: hold Shift and drag, or turn on
/// <see cref="DrawMode"/>.
/// </summary>
public sealed class PanoramaView : Grid
{
    private const double SphereRadius = 10;
    private readonly Viewport3D _viewport = new() { ClipToBounds = true, IsHitTestVisible = false };
    private readonly PerspectiveCamera _camera = new() { NearPlaneDistance = 0.01, FarPlaneDistance = 100 };
    private readonly ImageBrush _brush = new() { Stretch = Stretch.Fill };
    private readonly Canvas _overlay = new() { Background = Brushes.Transparent, ClipToBounds = true };
    private readonly Rectangle _rubber = new() { Stroke = Brushes.Yellow, StrokeThickness = 2, StrokeDashArray = new DoubleCollection { 4, 3 }, Visibility = Visibility.Collapsed };
    private WriteableBitmap? _bitmap;
    private Point? _dragStart;
    private bool _drawing;
    private ViewDirection _view = new(0, 0, 90);
    private IReadOnlyList<OverlayBox> _boxes = Array.Empty<OverlayBox>();

    public event Action<EquirectRect, ViewDirection>? RectangleDrawn;
    public event Action<ViewDirection>? ViewChanged;

    private bool _drawMode;
    /// <summary>When on, a left-drag draws a finding rectangle instead of looking around.</summary>
    public bool DrawMode
    {
        get => _drawMode;
        set { _drawMode = value; UpdateCursor(); }
    }

    private void UpdateCursor()
    {
        if (_dragStart is not null && !_drawing) { Cursor = HandCursors.Grabbing; return; }
        Cursor = _drawMode || _drawing || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? Cursors.Cross : HandCursors.OpenHand;
    }

    public ViewDirection View
    {
        get => _view;
        set
        {
            var yaw = value.YawDeg % 360; if (yaw > 180) yaw -= 360; if (yaw < -180) yaw += 360;
            _view = new ViewDirection(yaw, Math.Clamp(value.PitchDeg, -89.9, 89.9), Math.Clamp(value.HorizontalFovDeg, 15, 130));
            UpdateCamera();
            RedrawOverlay();
            ViewChanged?.Invoke(_view);
        }
    }

    public IReadOnlyList<OverlayBox> Boxes
    {
        get => _boxes;
        set { _boxes = value; RedrawOverlay(); }
    }

    public double Aspect => ActualHeight > 0 ? ActualWidth / ActualHeight : 16.0 / 9.0;

    public PanoramaView()
    {
        Background = Brushes.Black;
        Focusable = true;
        RenderOptions.SetBitmapScalingMode(_brush, BitmapScalingMode.Linear);
        var material = new DiffuseMaterial(_brush);
        var model = new GeometryModel3D(BuildSphere(64, 128), material) { BackMaterial = material };
        var group = new Model3DGroup();
        group.Children.Add(new AmbientLight(Colors.White));
        group.Children.Add(model);
        _viewport.Children.Add(new ModelVisual3D { Content = group });
        _viewport.Camera = _camera;
        Children.Add(_viewport);
        _overlay.Children.Add(_rubber);
        Children.Add(_overlay);
        UpdateCamera();

        SizeChanged += (_, _) => RedrawOverlay();
        MouseLeftButtonDown += OnDown;
        MouseMove += OnMove;
        MouseLeftButtonUp += OnUp;
        Cursor = HandCursors.OpenHand;
        MouseEnter += (_, _) => UpdateCursor();
        PreviewKeyDown += (_, e) => { if (e.Key is Key.LeftShift or Key.RightShift) UpdateCursor(); };
        PreviewKeyUp += (_, e) => { if (e.Key is Key.LeftShift or Key.RightShift) UpdateCursor(); };
        MouseWheel += (_, e) => View = _view with { HorizontalFovDeg = _view.HorizontalFovDeg * (e.Delta > 0 ? 0.9 : 1.1) };
    }

    /// <summary>Shows a BGRA equirectangular frame. Reuses the texture while the size is unchanged.</summary>
    public void ShowFrame(byte[] bgra, int width, int height)
    {
        if (_bitmap is null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height)
        {
            _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
            _brush.ImageSource = _bitmap;
        }
        _bitmap.WritePixels(new Int32Rect(0, 0, width, height), bgra, width * 4, 0);
    }

    // ---- camera ---------------------------------------------------------------------------

    /// <summary>
    /// Core uses +X right, +Y up, +Z forward (left-handed); WPF 3D is right-handed. Mirroring X
    /// makes "screen right" equal Core's +X.
    /// </summary>
    private static Vector3D ToWpf(Vec3 v) => new(-v.X, v.Y, v.Z);

    private void UpdateCamera()
    {
        _camera.Position = new Point3D(0, 0, 0);
        _camera.LookDirection = ToWpf(Vec3.FromAngles(_view.YawDeg, _view.PitchDeg));
        _camera.UpDirection = ToWpf(Vec3.FromAngles(_view.YawDeg, _view.PitchDeg + 90));
        _camera.FieldOfView = _view.HorizontalFovDeg;   // WPF: horizontal field of view, like ViewDirection
    }

    private static MeshGeometry3D BuildSphere(int rows, int cols)
    {
        var mesh = new MeshGeometry3D();
        for (var r = 0; r <= rows; r++)
        {
            var v = (double)r / rows;
            for (var c = 0; c <= cols; c++)
            {
                var u = (double)c / cols;
                var d = new EquirectPoint(u, v).ToDirection();
                var p = ToWpf(d) * SphereRadius;
                mesh.Positions.Add(new Point3D(p.X, p.Y, p.Z));
                mesh.TextureCoordinates.Add(new Point(u, v));
            }
        }
        for (var r = 0; r < rows; r++)
            for (var c = 0; c < cols; c++)
            {
                int a = r * (cols + 1) + c, b = a + 1, d = a + cols + 1, e = d + 1;
                mesh.TriangleIndices.Add(a); mesh.TriangleIndices.Add(d); mesh.TriangleIndices.Add(b);
                mesh.TriangleIndices.Add(b); mesh.TriangleIndices.Add(d); mesh.TriangleIndices.Add(e);
            }
        mesh.Freeze();
        return mesh;
    }

    // ---- mouse ------------------------------------------------------------------------------

    private (double Sx, double Sy) ToScreen(Point p) => (p.X / ActualWidth * 2 - 1, p.Y / ActualHeight * 2 - 1);
    private Point FromScreen(double sx, double sy) => new((sx + 1) / 2 * ActualWidth, (sy + 1) / 2 * ActualHeight);

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        Focus();
        _dragStart = e.GetPosition(this);
        _drawing = DrawMode || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        CaptureMouse();
        UpdateCursor();
        if (_drawing)
        {
            Canvas.SetLeft(_rubber, _dragStart.Value.X); Canvas.SetTop(_rubber, _dragStart.Value.Y);
            _rubber.Width = 0; _rubber.Height = 0; _rubber.Visibility = Visibility.Visible;
        }
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed) { UpdateCursor(); return; }
        var p = e.GetPosition(this);
        if (_drawing)
        {
            Canvas.SetLeft(_rubber, Math.Min(p.X, start.X)); Canvas.SetTop(_rubber, Math.Min(p.Y, start.Y));
            _rubber.Width = Math.Abs(p.X - start.X); _rubber.Height = Math.Abs(p.Y - start.Y);
            return;
        }
        // Grab-and-drag: the picture follows the mouse.
        var hfov = _view.HorizontalFovDeg;
        var vfov = 2 * Math.Atan(Math.Tan(hfov * Math.PI / 360) / Aspect) * 180 / Math.PI;
        var dx = (p.X - start.X) / ActualWidth * hfov;
        var dy = (p.Y - start.Y) / ActualHeight * vfov;
        _dragStart = p;
        View = _view with { YawDeg = _view.YawDeg - dx, PitchDeg = _view.PitchDeg + dy };
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        ReleaseMouseCapture();
        if (_drawing && _dragStart is { } start)
        {
            _rubber.Visibility = Visibility.Collapsed;
            var end = e.GetPosition(this);
            if (Math.Abs(end.X - start.X) > 6 && Math.Abs(end.Y - start.Y) > 6)
            {
                var (x0, y0) = ToScreen(start); var (x1, y1) = ToScreen(end);
                RectangleDrawn?.Invoke(EquirectRect.FromScreen(_view, Aspect, x0, y0, x1, y1), _view);
            }
        }
        _dragStart = null; _drawing = false;
        UpdateCursor();
    }

    // ---- overlay ----------------------------------------------------------------------------

    private void RedrawOverlay()
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        for (var i = _overlay.Children.Count - 1; i >= 0; i--)
            if (!ReferenceEquals(_overlay.Children[i], _rubber)) _overlay.Children.RemoveAt(i);

        foreach (var box in _boxes)
        {
            var stroke = new SolidColorBrush(box.Color);
            Point? labelAt = null;
            foreach (var line in PerspectiveRenderer.Outline(box.Rect, _view, Aspect))
            {
                var poly = new Polyline { Stroke = stroke, StrokeThickness = 2 };
                foreach (var (sx, sy) in line)
                {
                    if (Math.Abs(sx) > 50 || Math.Abs(sy) > 50) continue;   // far off-screen
                    var pt = FromScreen(sx, sy);
                    poly.Points.Add(pt);
                    if (labelAt is null || pt.Y < labelAt.Value.Y) labelAt = pt;
                }
                _overlay.Children.Add(poly);
            }
            if (labelAt is { } at)
            {
                var tb = new TextBlock { Text = box.Label, Foreground = Brushes.White, Background = stroke, Padding = new Thickness(4, 1, 4, 1), FontSize = 12 };
                Canvas.SetLeft(tb, at.X); Canvas.SetTop(tb, at.Y - 20);
                _overlay.Children.Add(tb);
            }
        }
    }
}
