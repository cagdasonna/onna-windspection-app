using System.Windows;
using Microsoft.Win32;
using Windspection.Core.Import;
using Windspection.Core.Insta360;

namespace Windspection.App;

public partial class MainWindow : Window
{
    private InspectionListImporter.Result? _list;
    private IReadOnlyList<RecordingFileSet> _files = Array.Empty<RecordingFileSet>();

    public MainWindow()
    {
        InitializeComponent();
        Title = $"Onna Windspection – {AppVersion.Label}";
    }

    private void OnPickList(object sender, RoutedEventArgs e)
    {
        var siteInfo = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "..", "saha-bilgileri"));
        var dlg = new OpenFileDialog { Filter = "Excel (*.xlsx)|*.xlsx", InitialDirectory = System.IO.Directory.Exists(siteInfo) ? siteInfo : "" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            _list = InspectionListImporter.Import(dlg.FileName);
            Refresh();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Liste okunamadı"); }
    }

    private void OnPickFolder(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Kamera kartını veya kayıt klasörlerinin bulunduğu klasörü seç", InitialDirectory = Recordings.VideoRoot.Get() ?? "" };
        if (dlg.ShowDialog(this) != true) return;
        _files = RecordingScanner.Scan(dlg.FolderName);
        Refresh();
    }

    private void Refresh()
    {
        var plan = _list?.Inspections.SelectMany(i => i.Plan).ToList() ?? new();
        var proposals = RecordingMatcher.Match(_files, plan);
        Grid.ItemsSource = proposals.Select(p => new
        {
            Recording = p.Files.ToString(),
            Turbine = p.Run?.BladeSection?.Blade?.Turbine is { } t ? $"{t.Site?.Name} {t.Name}" : "—",
            Blade = p.Run?.BladeSection?.Blade?.Position.ToString() ?? "—",
            Section = p.Run?.BladeSection?.Kind.ToString() ?? "—",
            PlanTime = p.Run?.StartLocal?.ToString("dd.MM.yyyy HH:mm") ?? "",
            Gap = p.Offset is { } o ? $"{(int)o.TotalMinutes:+0;-0;0} dk" : "",
            Confidence = p.Confidence switch { MatchConfidence.High => "Yüksek", MatchConfidence.Low => "Düşük", _ => "Yok" },
            Files = string.Join(", ", new[] { p.Files.Lens0, p.Files.Lens1, p.Files.Lrv }.Where(x => x is not null).Select(System.IO.Path.GetFileName))
                    + (p.Files.Problems().Any() ? "  ⚠ " + string.Join("; ", p.Files.Problems()) : ""),
        }).ToList();
        var warn = _list?.Warnings.Count > 0 ? $" Uyarılar: {_list.Warnings.Count} (ör. {_list.Warnings[0]})" : "";
        Status.Text = $"Liste: {(_list is null ? "seçilmedi" : $"{_list.Sites.Count} saha, {_list.Turbines.Count()} türbin, {plan.Count} planlı koşu")}. "
                    + $"Kayıt: {_files.Count}. Eşleşen: {proposals.Count(p => p.Run is not null)}.{warn}";
    }

    private void OnOpenReview(object sender, RoutedEventArgs e) => new Review.ReviewWindow { Owner = this }.Show();

    private void OnOpenRecordings(object sender, RoutedEventArgs e) =>
        Recordings.RecordingsWindow.ShowFor(path =>
        {
            var review = new Review.ReviewWindow { Owner = this, OpenOnLoad = path };
            review.Show();
        });
}
