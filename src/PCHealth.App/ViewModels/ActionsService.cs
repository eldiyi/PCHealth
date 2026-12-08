using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCHealth.Core.Actions;
using PCHealth.Core.Diagnostics;

namespace PCHealth.App.ViewModels;

/// <summary>
/// El modo de acciones: si está activado, y el paso común a todas (vista previa, confirmación,
/// ejecución fuera del hilo de la interfaz y registro).
/// </summary>
public sealed partial class ActionsService : ObservableObject
{
    public static ActionsService Instance { get; } = new();

    public ActionLog Log { get; } = new();

    /// <summary>Para las capturas y pruebas: confirmar sin mostrar la ventana.</summary>
    public Func<ActionPlan, bool>? ConfirmOverride { get; set; }

    private ActionsService() => _enabled = AppSettings.Load().ActionsEnabled;

    [ObservableProperty] private bool _enabled;

    partial void OnEnabledChanged(bool value)
    {
        if (value && ConfirmOverride is null && Application.Current?.MainWindow is { IsLoaded: true } owner &&
            MessageBox.Show(owner,
                "Con el modo de acciones, PCHealth podrá enviar archivos a la Papelera, vaciar cachés, quitar programas del inicio " +
                "y abrir desinstaladores.\n\nAntes de cada acción verás qué se va a hacer y tendrás que confirmarlo. " +
                "Todo queda anotado en el registro de acciones.\n\n¿Activarlo?",
                "Modo de acciones", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            Enabled = false;
            return;
        }
        try
        {
            (AppSettings.Load() with { ActionsEnabled = value }).Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sigue valiendo para esta sesión aunque no se haya podido guardar.
        }
    }

    /// <summary>Enseña la vista previa y, si se confirma, ejecuta la acción. Null si se cancela.</summary>
    public async Task<ActionResult?> RunAsync(ActionPlan plan, Func<ActionResult> execute)
    {
        if (!Enabled) return null;
        var confirmed = ConfirmOverride?.Invoke(plan)
                        ?? new ConfirmActionWindow(plan) { Owner = Application.Current?.MainWindow }.ShowDialog() == true;
        if (!confirmed) return null;
        try
        {
            return await Task.Run(execute);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new ActionResult(0, plan.Items.Count, 0, [ex.Message]);
        }
    }

    /// <summary>Prepara la vista previa fuera del hilo de la interfaz (medir carpetas puede tardar).</summary>
    public async Task<ActionResult?> RunAsync(Func<ActionPlan> plan, Func<ActionPlan, ActionResult> execute)
    {
        if (!Enabled) return null;
        ActionPlan built;
        try
        {
            built = await Task.Run(plan);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new ActionResult(0, 1, 0, [ex.Message]);
        }
        return await RunAsync(built, () => execute(built));
    }

    /// <summary>Se ha borrado algo desde un hallazgo: conviene volver a analizar.</summary>
    public event EventHandler? CleanupDone;

    /// <summary>Atajo de un hallazgo: abrir la carpeta o la Papelera, o vaciarlas (con vista previa).</summary>
    [RelayCommand]
    private async Task RunRemedyAsync(Remedy? remedy)
    {
        if (remedy is null) return;
        try
        {
            switch (remedy.Kind)
            {
                case RemedyKind.OpenFolder when remedy.Target is { } path:
                    if (Directory.Exists(path)) Process.Start("explorer.exe", $"\"{path}\"");
                    else if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
                    else if (Path.GetDirectoryName(path) is { } parent && Directory.Exists(parent)) Process.Start("explorer.exe", $"\"{parent}\"");
                    else MessageBox.Show($"Ya no existe: {path}", "Abrir la carpeta");
                    return;
                case RemedyKind.OpenRecycleBin:
                    Process.Start("explorer.exe", "shell:RecycleBinFolder");
                    return;
                case RemedyKind.OpenSettings when remedy.Target is { } uri:
                    Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
                    return;
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show($"No se ha podido abrir: {ex.Message}", remedy.Label);
            return;
        }

        if (!remedy.IsDestructive) return;
        if (!Enabled)
        {
            Enabled = true; // pide confirmación para activar el modo de acciones
            if (!Enabled) return;
        }
        var (result, verb) = remedy.Kind switch
        {
            RemedyKind.EmptyRecycleBin => (await RunAsync(RecycleBin.PlanEmpty, _ => RecycleBin.Empty(Log)), "Papelera vaciada"),
            _ => (await RunAsync(() => CacheCleaner.PlanEmpty(remedy.Target ?? remedy.Label, remedy.Paths ?? []),
                plan => CacheCleaner.Execute(plan, Log)), "Vaciado"),
        };
        if (result is null) return;
        MessageBox.Show(Application.Current?.MainWindow!, result.Summary(verb), remedy.Label.TrimEnd('…'),
            MessageBoxButton.OK, result.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
        if (result.Done > 0 || result.FreedBytes > 0) CleanupDone?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void OpenLog()
    {
        if (!File.Exists(Log.FilePath))
        {
            MessageBox.Show("Todavía no se ha hecho ninguna acción.", "Registro de acciones");
            return;
        }
        Process.Start(new ProcessStartInfo("notepad.exe", $"\"{Log.FilePath}\"") { UseShellExecute = true });
    }
}
