using PCHealth.Core.Formatting;

namespace PCHealth.Core.Actions;

/// <summary>Un elemento que una acción va a tocar, para la vista previa.</summary>
public sealed record PlannedItem(string Path, long Bytes, string? Note = null);

/// <summary>Lo que va a hacer una acción antes de hacerlo: se enseña y se pide confirmación.</summary>
/// <param name="Undo">Cómo deshacerlo (o que no se puede).</param>
public sealed record ActionPlan(string Title, string Description, string Undo, string ConfirmText, IReadOnlyList<PlannedItem> Items)
{
    public long TotalBytes => Items.Sum(i => i.Bytes);

    /// <summary>
    /// Instala o desinstala programas: se ofrece crear antes un punto de restauración. Lo que se deshace con un clic
    /// (inicio, plan de energía) o borra archivos (que un punto de restauración no recupera) no lo marca.
    /// </summary>
    public bool ChangesSystem { get; init; }
}

/// <summary>Cómo ha ido una acción.</summary>
public sealed record ActionResult(int Done, int Failed, long FreedBytes, IReadOnlyList<string> Errors)
{
    public bool Ok => Failed == 0;

    public string Summary(string verb) =>
        (Done, Failed) switch
        {
            (_, 0) => $"{verb}: {Done} elemento(s)" + (FreedBytes > 0 ? $", {ByteSize.Format((ulong)FreedBytes)} liberados." : "."),
            (0, _) => $"No se ha podido completar: {Errors.FirstOrDefault()}",
            _ => $"{verb}: {Done} elemento(s)" + (FreedBytes > 0 ? $" ({ByteSize.Format((ulong)FreedBytes)})" : "") +
                 $"; {Failed} no se pudieron (en uso o sin permisos).",
        };
}
