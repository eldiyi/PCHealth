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
                        ?? new ConfirmActionWindow(plan, Log) { Owner = Application.Current?.MainWindow }.ShowDialog() == true;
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

    /// <summary>Se ha cambiado algo desde un hallazgo: conviene volver a analizar.</summary>
    public event EventHandler? CleanupDone;

    /// <summary>Un atajo pide ir a una pestaña de PCHealth (resumen, diagnostico, salud, sensores, navegadores, espacio).</summary>
    public event EventHandler<string>? NavigateRequested;

    /// <summary>Atajo de un hallazgo: abrir algo en Windows, ir a una pestaña o cambiar algo (con vista previa).</summary>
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
                case RemedyKind.OpenSettings when remedy.Target is { } target:
                    Process.Start(new ProcessStartInfo(target, remedy.Arguments ?? "") { UseShellExecute = true });
                    return;
                case RemedyKind.ShowTab when remedy.Target is { } tab:
                    NavigateRequested?.Invoke(this, tab);
                    return;
                case RemedyKind.Dismiss when remedy.Target is { } key:
                    SaveDismissed(AppSettings.Load().DismissedFindings.Append(key).Distinct().ToList());
                    return;
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show($"No se ha podido abrir: {ex.Message}", remedy.Label);
            return;
        }

        if (!remedy.IsDestructive || !EnsureEnabled()) return;
        if (remedy.Kind == RemedyKind.ManageStartup)
        {
            await ChooseStartupAsync(remedy);
            return;
        }
        var result = await RunAsync(() => RemedyActions.Prepare(remedy, Log) ?? throw new InvalidOperationException("Este atajo no hace nada."));
        Report(result, remedy.Label.TrimEnd('…'), remedy.Kind switch
        {
            RemedyKind.EmptyRecycleBin => "Papelera vaciada",
            RemedyKind.EmptyFolders => "Vaciado",
            _ => "Hecho",
        });
    }

    /// <summary>«Arreglar todo lo seguro»: todos los atajos sin riesgo en una sola vista previa.</summary>
    public async Task RunSafeFixesAsync(IReadOnlyList<Remedy> remedies)
    {
        if (remedies.Count == 0 || !EnsureEnabled()) return;
        var result = await RunAsync(() => PreparedAction.Combine("Arreglar todo lo seguro",
            remedies.Select(r => RemedyActions.Prepare(r, Log)).OfType<PreparedAction>().ToList()));
        Report(result, "Arreglar todo lo seguro", "Hecho");
    }

    private async Task ChooseStartupAsync(Remedy remedy)
    {
        var entries = await Task.Run(PCHealth.Core.Apps.AutostartReader.Read);
        var picker = new StartupPickerWindow(entries) { Owner = Application.Current?.MainWindow };
        if (picker.ShowDialog() != true || picker.Chosen is not { Count: > 0 } chosen) return;
        Report(await RunAsync(StartupManager.PlanDisable(chosen), () => StartupManager.Disable(chosen, Log)),
            "Programas al iniciar sesión", "Desactivados");
    }

    /// <summary>Cambian los avisos dados por solucionados: hay que volver a filtrar el informe (sin analizar de nuevo).</summary>
    public event EventHandler? DismissedChanged;

    /// <summary>«Volver a mostrarlos»: deshace todos los «Ya lo he solucionado».</summary>
    public void RestoreDismissed() => SaveDismissed([]);

    /// <summary>Guarda la lista (quitando las claves que ya no corresponden a ningún aviso, si se indica cuáles valen).</summary>
    public void SaveDismissed(IReadOnlyList<string> keys)
    {
        try
        {
            (AppSettings.Load() with { DismissedFindings = keys }).Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"No se ha podido guardar: {ex.Message}", "PCHealth");
            return;
        }
        DismissedChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Para cambiar algo hace falta el modo de acciones: si está apagado, se ofrece activarlo.</summary>
    private bool EnsureEnabled()
    {
        if (!Enabled) Enabled = true; // pide confirmación; si se rechaza vuelve a false
        return Enabled;
    }

    private void Report(ActionResult? result, string title, string verb)
    {
        if (result is null) return;
        if (ConfirmOverride is null)
            MessageBox.Show(Application.Current?.MainWindow!, result.Summary(verb), title,
                MessageBoxButton.OK, result.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
        if (result.Done > 0 || result.FreedBytes > 0) CleanupDone?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Prepara la acción fuera del hilo de la interfaz, enseña la vista previa y la ejecuta si se confirma.</summary>
    public async Task<ActionResult?> RunAsync(Func<PreparedAction> prepare)
    {
        if (!Enabled) return null;
        PreparedAction prepared;
        try
        {
            prepared = await Task.Run(prepare);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new ActionResult(0, 1, 0, [ex.Message]);
        }
        return await RunAsync(prepared.Plan, prepared.Execute);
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
