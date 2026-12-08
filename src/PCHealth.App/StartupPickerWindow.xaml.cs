using System.Windows;
using PCHealth.Core.Apps;
using PCHealth.Core.Diagnostics.Checks;

namespace PCHealth.App;

/// <summary>Elegir qué programas dejan de abrirse al iniciar sesión (antes de la vista previa).</summary>
public partial class StartupPickerWindow : Window
{
    public sealed class Row(AutostartEntry entry)
    {
        public AutostartEntry Entry { get; } = entry;
        public string Name { get; } = StartupCheck.FriendlyName(entry.Name);
        public string Detail { get; } = entry.Approval is { MachineWide: true }
            ? $"{entry.Source} · para todos los usuarios: hace falta abrir PCHealth como administrador"
            : entry.Source;
        public bool Selected { get; set; }
    }

    private readonly List<Row> _rows;

    public IReadOnlyList<AutostartEntry> Chosen => _rows.Where(r => r.Selected).Select(r => r.Entry).ToList();

    public StartupPickerWindow(IEnumerable<AutostartEntry> entries)
    {
        InitializeComponent();
        _rows = entries.Where(e => e.Enabled).OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).Select(e => new Row(e)).ToList();
        EntriesList.ItemsSource = _rows;
        Update();
    }

    private void Selection_Changed(object sender, RoutedEventArgs e) => Update();

    private void Update()
    {
        var n = _rows.Count(r => r.Selected);
        CountText.Text = _rows.Count == 0 ? "No hay programas que se abran al iniciar sesión."
            : n == 0 ? $"{_rows.Count} programas se abren al iniciar sesión" : $"{n} de {_rows.Count} marcados";
        ConfirmButton.IsEnabled = n > 0;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
