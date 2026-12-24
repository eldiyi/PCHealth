using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCHealth.Core.Actions;
using PCHealth.Core.Apps;
using PCHealth.Core.Formatting;

namespace PCHealth.App.ViewModels;

/// <summary>Un programa con versión nueva: se marca para actualizarlo junto con otros.</summary>
public sealed partial class UpdateRow(WingetUpgrade upgrade) : ObservableObject
{
    public WingetUpgrade Upgrade { get; } = upgrade;
    public string Name => Upgrade.Name;
    public string Id => Upgrade.Id;
    public string Installed => Upgrade.Version is "Unknown" or "Desconocido" or "" ? "?" : Upgrade.Version;
    public string Available => Upgrade.Available;

    [ObservableProperty] private bool _isSelected = true;

    /// <summary>Su desinstalador está abierto: se esperan los cambios para quitar la fila.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAct), nameof(UninstallText))]
    private bool _isUninstalling;

    public bool CanAct => !IsUninstalling;
    public string UninstallText => IsUninstalling ? "Desinstalando…" : "Desinstalar";

    // ---------------------------------------------------------------- novedades (al desplegar la flecha)

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChevronGlyph), nameof(NotesToggleText))]
    private bool _isExpanded;

    [ObservableProperty] private bool _notesLoading;
    [ObservableProperty] private string _notesHeader = "";
    [ObservableProperty] private string _notesText = "";
    [ObservableProperty] private string? _notesUrl;

    public bool HasNotesUrl => NotesUrl is not null;
    partial void OnNotesUrlChanged(string? value) => OnPropertyChanged(nameof(HasNotesUrl));

    /// <summary>Flecha hacia abajo (cerrado) o hacia arriba (abierto).</summary>
    public string ChevronGlyph => IsExpanded ? "" : "";
    public string NotesToggleText => IsExpanded ? "Ocultar novedades" : "Qué trae";

    private bool _notesLoaded;

    [RelayCommand]
    private async Task ToggleNotesAsync()
    {
        IsExpanded = !IsExpanded;
        if (!IsExpanded || _notesLoaded || NotesLoading) return;
        NotesLoading = true;
        NotesHeader = $"Versión {Available}";
        NotesText = "Buscando las novedades de esta versión…";
        WingetReleaseNotes? notes;
        try { notes = await WingetReleaseNotesReader.ReadAsync(Id); }
        catch (OperationCanceledException) { notes = null; }
        NotesLoading = false;
        if (notes is null)
        {
            NotesText = "No se han podido leer las novedades ahora mismo. Prueba otra vez en un rato.";
            IsExpanded = true;
            return;
        }
        _notesLoaded = true;
        NotesUrl = notes.Url;
        if (notes.ReleaseDate is { } d) NotesHeader = $"Versión {Available}, publicada el {d.ToString("d 'de' MMMM 'de' yyyy", Es)}";
        NotesText = notes.IsEmpty
            ? "El fabricante no ha publicado en winget un resumen de esta versión." +
              (notes.Url is null ? "" : " Las novedades completas están en su web.")
            : string.Join("\n", notes.Lines) + (notes.More > 0 ? $"\n… y {notes.More} cambio(s) más." : "");
    }

    private static readonly System.Globalization.CultureInfo Es = System.Globalization.CultureInfo.GetCultureInfo("es-ES");

    [RelayCommand]
    private void OpenNotes()
    {
        // Solo http(s): lo garantiza WingetReleaseNotesReader.SafeUrl.
        if (NotesUrl is { } url)
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
            catch (System.ComponentModel.Win32Exception) { }
    }
}

/// <summary>
/// Pestaña «Actualizaciones»: pregunta a winget qué programas del equipo tienen versión nueva y deja actualizarlos
/// (uno, los marcados o todos) con la misma confirmación que el resto de acciones.
/// </summary>
public sealed partial class UpdatesViewModel : ObservableObject
{
    public ActionsService Actions => ActionsService.Instance;

    public ObservableCollection<UpdateRow> Items { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand))]
    private bool _isChecking;

    /// <summary>Ya se ha buscado al menos una vez (si no, se enseña la invitación a buscar).</summary>
    [ObservableProperty] private bool _hasChecked;

    [ObservableProperty]
    private string _statusText = "Pulsa «Buscar actualizaciones» para ver qué programas tienen una versión nueva. " +
                                 "Se consulta winget, el gestor de paquetes de Windows; buscar no instala nada.";

    [ObservableProperty] private DateTime? _checkedAt;

    // ---------------------------------------------------------------- restos tras desinstalar

    /// <summary>Carpetas que ha dejado el último programa desinstalado.</summary>
    public ObservableCollection<Leftover> Leftovers { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLeftovers))]
    private string? _leftoversText;

    public bool HasLeftovers => LeftoversText is not null;
    private string _leftoversProgram = "";

    /// <summary>Tras desinstalar: busca lo que el programa ha dejado en el disco y lo ofrece para la Papelera.</summary>
    private async Task LookForLeftoversAsync(InstalledProgram program)
    {
        IReadOnlyList<Leftover> found;
        try { found = await Task.Run(() => UninstallLeftovers.Find(program)); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { return; }
        Leftovers.Clear();
        foreach (var l in found) Leftovers.Add(l);
        _leftoversProgram = program.Name;
        LeftoversText = found.Count == 0 ? null :
            $"{program.Name} ha dejado {(found.Count == 1 ? "una carpeta" : $"{found.Count} carpetas")} en el disco " +
            $"({ByteSize.Format((ulong)found.Sum(l => l.Bytes))}): ajustes y archivos que ya no usa ningún programa.";
    }

    [RelayCommand]
    private async Task RemoveLeftoversAsync()
    {
        if (Leftovers.Count == 0) return;
        var plan = UninstallLeftovers.Plan(_leftoversProgram, Leftovers.ToList());
        if (await Actions.RunAsync(plan, () => RecycleBin.Execute(plan, Actions.Log)) is not { } result) return;
        LeftoversText = null;
        Leftovers.Clear();
        StatusText = result.Ok
            ? $"Los restos de {_leftoversProgram} están en la Papelera."
            : $"Algunas carpetas no se han podido mover (puede que haga falta ser administrador o que algo las esté usando): " +
              $"{result.Errors.FirstOrDefault()}";
    }

    [RelayCommand]
    private void DismissLeftovers()
    {
        LeftoversText = null;
        Leftovers.Clear();
    }

    public bool HasItems => Items.Count > 0;
    public int SelectedCount => Items.Count(i => i.IsSelected);
    public string CountText => Items.Count.ToString();
    public string CountDetail => Items.Count switch
    {
        0 => "todo al día",
        1 => "programa con versión nueva",
        _ => "programas con versión nueva",
    };
    public string CheckedText => CheckedAt is { } t ? t.ToString("HH:mm") : "—";
    public string CheckedDetail => CheckedAt is { } t && t.Date != DateTime.Today ? t.ToString("d MMM") : "hoy";
    public string UpdateSelectedText => SelectedCount switch
    {
        0 => "Actualizar seleccionadas",
        1 => "Actualizar 1 seleccionada",
        var n => $"Actualizar {n} seleccionadas",
    };

    /// <summary>Casilla de la cabecera: marca o desmarca todas.</summary>
    public bool? AllSelected
    {
        get => Items.Count == 0 || Items.All(i => i.IsSelected) ? true : Items.Any(i => i.IsSelected) ? null : false;
        set
        {
            var select = value != false;
            foreach (var i in Items) i.IsSelected = select;
        }
    }

    private bool CanCheck() => !IsChecking;

    [RelayCommand(CanExecute = nameof(CanCheck))]
    private async Task CheckAsync()
    {
        IsChecking = true;
        StatusText = "Preguntando a winget… (suele tardar entre 10 y 40 segundos)";
        IReadOnlyList<WingetUpgrade>? upgrades;
        try { upgrades = await WingetUpdates.ReadAsync(); }
        catch (OperationCanceledException) { upgrades = null; }
        finally { IsChecking = false; }

        if (upgrades is null)
        {
            StatusText = "No se ha podido usar winget en este equipo. Viene con «Instalador de aplicación», que se instala " +
                         "o actualiza desde Microsoft Store. Mientras tanto, la mayoría de programas se actualiza desde su propio menú de ajustes.";
            return;
        }

        foreach (var row in Items) row.PropertyChanged -= Row_PropertyChanged;
        Items.Clear();
        foreach (var u in upgrades.Where(u => WingetUpdates.IsSafeId(u.Id)).OrderBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var row = new UpdateRow(u);
            row.PropertyChanged += Row_PropertyChanged;
            Items.Add(row);
        }
        CheckedAt = DateTime.Now;
        HasChecked = true;
        StatusText = Items.Count switch
        {
            0 => "Todo lo que winget conoce está al día. Los programas que no están en winget se actualizan desde su propio menú.",
            _ => "Marca los que quieras actualizar. Se instalan en una ventana de winget, uno detrás de otro; conviene cerrarlos antes." +
                 (Actions.Enabled ? "" : " Para actualizar desde aquí, activa el modo de acciones."),
        };
        NotifyCounts();
    }

    private void Row_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UpdateRow.IsSelected)) NotifyCounts();
    }

    private void NotifyCounts()
    {
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(CountDetail));
        OnPropertyChanged(nameof(UpdateSelectedText));
        OnPropertyChanged(nameof(AllSelected));
        OnPropertyChanged(nameof(CheckedText));
        OnPropertyChanged(nameof(CheckedDetail));
    }

    [RelayCommand]
    private Task UpdateOneAsync(UpdateRow? row) => row is null ? Task.CompletedTask : UpdateAsync([row]);

    [RelayCommand]
    private Task UpdateSelectedAsync() => UpdateAsync(Items.Where(i => i.IsSelected).ToList());

    /// <summary>
    /// Si no quieres actualizarlo porque ya no lo usas: abre el desinstalador del propio programa (como en Navegadores
    /// escondidos), con la misma confirmación y punto de restauración que el resto de acciones.
    /// </summary>
    [RelayCommand]
    private async Task UninstallOneAsync(UpdateRow? row)
    {
        if (row is null) return;
        if (!Actions.Enabled)
        {
            StatusText = "Para desinstalar desde PCHealth, activa el modo de acciones (arriba a la derecha).";
            return;
        }
        var programs = await Task.Run(Uninstallers.ReadAll);
        if (Uninstallers.Find(programs, row.Name, null) is not { } program)
        {
            StatusText = $"No se ha encontrado el desinstalador de {row.Name} en «Aplicaciones instaladas». " +
                         "Prueba desde Configuración → Aplicaciones → Aplicaciones instaladas.";
            return;
        }
        if (await Actions.RunAsync(Uninstallers.Plan(program), () => Uninstallers.Launch(program, Actions.Log)) is not { } result)
            return;
        if (!result.Ok)
        {
            StatusText = $"No se pudo abrir el desinstalador: {result.Errors.FirstOrDefault()}";
            return;
        }

        // Como al actualizar, la fila se va; pero solo cuando el programa ha desaparecido de verdad
        // (si se cancela el asistente, se queda en la lista).
        row.IsUninstalling = true;
        StatusText = $"Se ha abierto el desinstalador de {program.Name}. Sigue sus pasos; la lista se actualiza sola al terminar.";
        bool gone;
        try { gone = await Uninstallers.WaitUntilGoneAsync(program, TimeSpan.FromMinutes(15)); }
        catch (OperationCanceledException) { gone = false; }
        row.IsUninstalling = false;
        if (!Items.Contains(row)) return; // se ha vuelto a buscar mientras tanto
        if (gone)
        {
            row.PropertyChanged -= Row_PropertyChanged;
            Items.Remove(row);
            NotifyCounts();
            StatusText = $"{program.Name} se ha desinstalado.";
            await LookForLeftoversAsync(program);
        }
        else
        {
            StatusText = $"{program.Name} sigue instalado. Si has cancelado el desinstalador, no ha cambiado nada.";
        }
    }

    private async Task UpdateAsync(IReadOnlyList<UpdateRow> rows)
    {
        if (rows.Count == 0)
        {
            StatusText = "No hay ningún programa marcado.";
            return;
        }
        if (!Actions.Enabled)
        {
            StatusText = "Para actualizar desde PCHealth, activa el modo de acciones (arriba a la derecha).";
            return;
        }
        var upgrades = rows.Select(r => r.Upgrade).ToList();
        if (await Actions.RunAsync(WingetUpdates.PlanMany(upgrades), () => WingetUpdates.LaunchMany(upgrades, Actions.Log)) is not { } result)
            return;
        if (!result.Ok)
        {
            StatusText = $"No se pudo abrir winget: {result.Errors.FirstOrDefault()}";
            return;
        }
        foreach (var r in rows)
        {
            r.PropertyChanged -= Row_PropertyChanged;
            Items.Remove(r);
        }
        NotifyCounts();
        StatusText = (rows.Count == 1 ? $"Se ha abierto winget para actualizar {rows[0].Name}." : $"Se ha abierto winget para actualizar {rows.Count} programas.") +
                     " Sigue el progreso en esa ventana y, cuando termine, vuelve a buscar para comprobarlo.";
    }
}
