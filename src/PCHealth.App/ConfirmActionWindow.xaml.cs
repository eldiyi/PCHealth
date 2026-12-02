using System.Windows;
using PCHealth.Core.Actions;
using PCHealth.Core.Formatting;

namespace PCHealth.App;

/// <summary>Vista previa de una acción: qué se va a tocar, cuánto ocupa y si se puede deshacer.</summary>
public partial class ConfirmActionWindow : Window
{
    private sealed record Row(string Path, string SizeText);

    public ConfirmActionWindow(ActionPlan plan)
    {
        InitializeComponent();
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

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
