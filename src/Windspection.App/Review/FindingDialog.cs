using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Windspection.Core.Domain;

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
    private readonly TextBox _description = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 90, Margin = new Thickness(0, 0, 0, 12) };

    public FindingDialog(Finding draft, IReadOnlyList<Finding> existingInSection)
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
        _description.Text = draft.Description;
        _type.SelectionChanged += (_, _) => OnTypeChanged();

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
        Label("Açıklama"); panel.Children.Add(_description);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok); buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        Content = panel;
        Loaded += (_, _) => _type.Focus();
    }

    private void OnTypeChanged()
    {
        if (_type.SelectedItem is not FindingType t) return;
        _f.FindingTypeCode = t.Code;
        _f.Number = FindingCatalog.NextNumber(_existing, t.Code);
        _f.Title = FindingCatalog.TitleFor(t, _f.Number);
        _cat.SelectedIndex = (int)t.DefaultSeverity - 1;
        _description.Text = FindingCatalog.Describe(t, _f);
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
        if (Math.Abs(m - _f.DistanceFromRootM) > 0.005 || _f.DistanceMethod == MeasurementMethod.None)
            _f.DistanceMethod = MeasurementMethod.Manual;
        _f.DistanceFromRootM = m;
        _f.Severity = (Severity)((ComboBoxItem)_cat.SelectedItem).Tag;
        _f.Description = _description.Text.Trim();
        return true;
    }
}
