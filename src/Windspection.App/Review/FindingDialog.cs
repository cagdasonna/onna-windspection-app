using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Windspection.Core.Domain;
using Windspection.Core.Measurement;

namespace Windspection.App.Review;

/// <summary>
/// Small form shown right after a rectangle is drawn. Everything is pre-filled from the
/// drawing (time, surface, LCD distance); the reviewer normally picks only the type and CAT.
/// </summary>
public sealed class FindingDialog : Window
{
    private readonly Finding _f;
    private readonly IReadOnlyList<Finding> _existing;
    private readonly ComboBox _type = new() { DisplayMemberPath = nameof(FindingType.Title), Margin = new Thickness(0, 0, 0, 8) };
    private readonly ComboBox _cat = new() { Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBox _distance = new() { Margin = new Thickness(0, 0, 0, 2) };
    private readonly TextBlock _distanceNote = new() { Opacity = 0.7, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _width = new() { Width = 90, Margin = new Thickness(0, 0, 12, 0) };
    private readonly TextBox _length = new() { Width = 90 };
    private readonly TextBlock _sizeNote = new() { Opacity = 0.7, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap };
    private bool _fillingEstimate;
    private string _generated = "";
    private double? _lcdValue;
    private MeasurementMethod _lcdMethod;
    private readonly TextBox _description = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 90, Margin = new Thickness(0, 0, 0, 12) };

    public FindingDialog(Finding draft, IReadOnlyList<Finding> existingInSection, Task<SizeEstimate?>? sizeEstimate = null)
    {
        _f = draft; _existing = existingInSection;
        Title = "Yeni bulgu"; Width = 420; SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ResizeMode = ResizeMode.NoResize;

        _type.ItemsSource = FindingCatalog.Default;
        _type.SelectedItem = FindingCatalog.Find(draft.FindingTypeCode) ?? FindingCatalog.Default[0];
        foreach (Severity s in Enum.GetValues(typeof(Severity)))
            _cat.Items.Add(new ComboBoxItem { Content = $"{s.Label()} – {s.Meaning()}", Tag = s });
        _cat.SelectedIndex = (int)draft.Severity - 1;
        _distance.Text = draft.DistanceMethod == MeasurementMethod.None ? "" : draft.DistanceFromRootM.ToString("0.00", CultureInfo.GetCultureInfo("tr-TR"));
        _distanceNote.Text = draft.DistanceMethod switch
        {
            MeasurementMethod.LcdOcr => "Robot ekranından okundu (±0,5 sn).",
            MeasurementMethod.Interpolated => "Yakında ekran okuması yok: iki okuma arasından tahmin. Kontrol et.",
            _ => "Bu an için ekran okuması yok (ya da henüz hazırlanıyor). Boş bırakırsan okuma bitince dolar; istersen elle yaz.",
        };
        _width.Text = draft.WidthMm?.ToString("0", CultureInfo.InvariantCulture) ?? "";
        _length.Text = draft.LengthMm?.ToString("0", CultureInfo.InvariantCulture) ?? "";
        _description.Text = _generated = draft.Description;
        _type.SelectionChanged += (_, _) => OnTypeChanged();
        _width.TextChanged += (_, _) => OnSizeChanged();
        _lcdValue = draft.DistanceMethod == MeasurementMethod.None ? null : draft.DistanceFromRootM;
        _lcdMethod = draft.DistanceMethod;
        _distance.TextChanged += (_, _) =>
        {
            if (Mm(_distance.Text) is { } m) { _f.DistanceFromRootM = m; Regenerate(force: false); }
        };
        _length.TextChanged += (_, _) => OnSizeChanged();

        var ok = new Button { Content = "Kaydet", IsDefault = true, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "İptal", IsCancel = true, Padding = new Thickness(14, 4, 14, 4) };
        ok.Click += (_, _) => { if (Apply()) DialogResult = true; };

        var panel = new StackPanel { Margin = new Thickness(16) };
        void Label(string t) => panel.Children.Add(new TextBlock { Text = t, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 2) });
        panel.Children.Add(new TextBlock
        {
            Text = $"{TimeSpan.FromSeconds(draft.VideoTimeSeconds):mm\\:ss\\.f} · {Core.Geometry.SurfaceClassifier.Turkish(draft.Surface)}",
            Opacity = 0.7, Margin = new Thickness(0, 0, 0, 10),
        });
        Label("Bulgu tipi"); panel.Children.Add(_type);
        Label("Kategori"); panel.Children.Add(_cat);
        Label("Kökten mesafe (m)"); panel.Children.Add(_distance); panel.Children.Add(_distanceNote);
        Label("Boyut (mm): en × boy");
        var size = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        size.Children.Add(_width); size.Children.Add(new TextBlock { Text = "×", Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center }); size.Children.Add(_length);
        panel.Children.Add(size);
        panel.Children.Add(_sizeNote);
        Label("Açıklama"); panel.Children.Add(_description);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok); buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        Content = panel;
        Loaded += (_, _) => _type.Focus();
        if (sizeEstimate is not null) _ = ShowEstimateAsync(sizeEstimate);
        else _sizeNote.Text = "Otomatik ölçüm için metraj gerekli (robot ilerlerken).";
    }

    private async Task ShowEstimateAsync(Task<SizeEstimate?> task)
    {
        _sizeNote.Text = "Boyut robotun hareketinden ölçülüyor…";
        var e = await task;
        if (e is null) { _sizeNote.Text = "Otomatik ölçülemedi (robot duruyor, metraj yok ya da bölge takip edilemedi). Elle yaz."; return; }
        var cm = (e.RangeM * 100).ToString("0", CultureInfo.InvariantCulture);
        if (e.SpreadPercent > 20)
        {
            _sizeNote.Text = $"Otomatik ölçüm güvenilir çıkmadı (kareler arası fark %{e.SpreadPercent:0}; bölge desensiz olabilir). Bulgunun dokulu kısmını içine alan bir dikdörtgen dene ya da elle yaz.";
            return;
        }
        var note = $"Tahmini: kameraya ≈{cm} cm, ölçümler arası fark %{e.SpreadPercent:0}. Kontrol et; değiştirirsen elle sayılır.";
        if (_width.Text.Length > 0 || _length.Text.Length > 0) { _sizeNote.Text = note + " (Sen yazdığın için doldurmadım: " + $"{e.WidthMm:0} × {e.LengthMm:0} mm)"; return; }
        _fillingEstimate = true;
        _width.Text = e.WidthMm.ToString("0", CultureInfo.InvariantCulture);
        _length.Text = e.LengthMm.ToString("0", CultureInfo.InvariantCulture);
        _fillingEstimate = false;
        _f.SizeMethod = MeasurementMethod.GeometryEstimate;
        _sizeNote.Text = note;
    }

    private void OnTypeChanged()
    {
        if (_type.SelectedItem is not FindingType t) return;
        _f.FindingTypeCode = t.Code;
        _f.Number = FindingCatalog.NextNumber(_existing, t.Code);
        _f.Title = FindingCatalog.TitleFor(t, _f.Number);
        _cat.SelectedIndex = (int)t.DefaultSeverity - 1;
        Regenerate(force: true);
    }

    private static double? Mm(string text) =>
        double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : null;

    private void OnSizeChanged()
    {
        _f.WidthMm = Mm(_width.Text);
        _f.LengthMm = Mm(_length.Text);
        _f.SizeMethod = _f.WidthMm is null && _f.LengthMm is null ? MeasurementMethod.None
                      : _fillingEstimate ? MeasurementMethod.GeometryEstimate : MeasurementMethod.Manual;
        Regenerate(force: false);
    }

    /// <summary>Rewrites the description from the type's sentence unless the reviewer has edited it by hand.</summary>
    private void Regenerate(bool force)
    {
        if (_type.SelectedItem is not FindingType t) return;
        if (!force && _description.Text != _generated) return;
        _description.Text = _generated = FindingCatalog.Describe(t, _f);
    }

    private bool Apply()
    {
        if (string.IsNullOrWhiteSpace(_distance.Text))
        {
            // Left empty: filled from the robot display once it has been read, or typed later.
            _f.DistanceMethod = MeasurementMethod.None;
            _f.Severity = (Severity)((ComboBoxItem)_cat.SelectedItem).Tag;
            _f.Description = _description.Text.Trim();
            return true;
        }
        if (!double.TryParse(_distance.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var m))
        {
            MessageBox.Show(this, "Kökten mesafeyi metre olarak yaz (ör. 23,72) ya da boş bırak.", "Metraj");
            return false;
        }
        _f.DistanceMethod = _lcdValue is { } lcd && Math.Abs(m - lcd) <= 0.005 ? _lcdMethod : MeasurementMethod.Manual;
        _f.DistanceFromRootM = m;
        _f.Severity = (Severity)((ComboBoxItem)_cat.SelectedItem).Tag;
        _f.Description = _description.Text.Trim();
        return true;
    }
}
