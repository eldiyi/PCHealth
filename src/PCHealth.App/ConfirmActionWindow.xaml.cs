using System.Windows;
using PCHealth.Core.Actions;
using PCHealth.Core.Formatting;
using PCHealth.Core.Smart;

namespace PCHealth.App;

/// <summary>Vista previa de una acción: qué se va a tocar, cuánto ocupa y si se puede deshacer.</summary>
public partial class ConfirmActionWindow : Window
{
    private sealed record Row(string Path, string SizeText);

    private readonly ActionPlan _plan;
    private readonly ActionLog? _log;

    /// <summary>Cómo fue el punto de restauración, si se pidió (para contarlo después).</summary>
    public RestorePointResult? RestorePoint { get; private set; }

    public ConfirmActionWindow(ActionPlan plan, ActionLog? log = null)
    {
        InitializeComponent();
        _plan = plan;
        _log = log;
        RestorePanel.Visibility = plan.ChangesSystem && log is not null ? Visibility.Visible : Visibility.Collapsed;
        if (SmartReader.IsAdministrator())
            RestoreHint.Text = "Si algo va mal, podrás devolver Windows a como está ahora desde «Restaurar sistema». Tus documentos no se tocan.";
        TitleText.Text = plan.Title;
        DescriptionText.Text = plan.Description;
        UndoText.Text = plan.Undo;
        ConfirmButton.Content = plan.ConfirmText;
        ItemsList.ItemsSource = plan.Items
            .Select(i => new Row(i.Note is { Length: > 0 } note ? $"{i.Path}  ({note})" : i.Path,
                i.Bytes > 0 ? ByteSize.Format((ulong)i.Bytes) : ""))
            .ToList();
        TotalText.Text = plan.Items.Count switch
        {
            0 => "No hay nada que hacer.",
            1 when plan.TotalBytes == 0 => "",
            var n => $"{n} elemento(s)" + (plan.TotalBytes > 0 ? $" · {ByteSize.Format((ulong)plan.TotalBytes)}" : ""),
        };
        ConfirmButton.IsEnabled = plan.Items.Count > 0;
    }

    private async void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (RestorePanel.IsVisible && RestoreCheck.IsChecked == true && _log is not null)
        {
            ConfirmButton.IsEnabled = CancelButton.IsEnabled = RestoreCheck.IsEnabled = false;
            var label = ConfirmButton.Content;
            ConfirmButton.Content = "Creando punto de restauración…";
            RestorePoint = await RestorePoints.CreateAsync(_plan.Title, Environment.ProcessPath ?? "PCHealth.App.exe", _log);
            ConfirmButton.Content = label;
            ConfirmButton.IsEnabled = CancelButton.IsEnabled = RestoreCheck.IsEnabled = true;

            if (!RestorePoint.Ok &&
                MessageBox.Show(this, $"{RestorePoint.Message}\n\n¿Seguir sin punto de restauración?", "Punto de restauración",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
        }
        DialogResult = true;
    }
}
