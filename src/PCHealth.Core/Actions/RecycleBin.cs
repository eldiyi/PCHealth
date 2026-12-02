using System.Runtime.InteropServices;

namespace PCHealth.Core.Actions;

/// <summary>Enviar archivos y carpetas a la Papelera (se pueden recuperar desde ella).</summary>
public static class RecycleBin
{
    public static ActionPlan Plan(IReadOnlyList<(string Path, long Bytes)> items) => new(
        items.Count == 1 ? $"Enviar «{Path.GetFileName(items[0].Path)}» a la Papelera" : $"Enviar {items.Count} elementos a la Papelera",
        "Los archivos se mueven a la Papelera de reciclaje. El espacio no se libera hasta que la vacíes.",
        "Se pueden recuperar desde la Papelera (clic derecho → Restaurar).",
        "Enviar a la Papelera",
        items.Select(i => new PlannedItem(i.Path, i.Bytes)).ToList());

    public static ActionResult Execute(ActionPlan plan, ActionLog log)
    {
        var entries = new List<ActionLogEntry>();
        var errors = new List<string>();
        var done = 0;
        foreach (var item in plan.Items)
        {
            var error = Send(item.Path);
            if (error is null) done++;
            else errors.Add($"{item.Path}: {error}");
            entries.Add(new ActionLogEntry(DateTime.Now, "Papelera", item.Path, error is null, error ?? Formatting.ByteSize.Format((ulong)item.Bytes)));
        }
        log.Write(entries);
        return new ActionResult(done, plan.Items.Count - done, 0, errors);
    }

    /// <summary>Null si ha ido bien; si no, el motivo.</summary>
    public static string? Send(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return "ya no existe";
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = Path.GetFullPath(path) + "\0\0", // lista terminada en doble nulo
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT,
        };
        var rc = SHFileOperation(ref op);
        if (rc != 0) return $"error {rc:X}";
        if (op.fAnyOperationsAborted) return "cancelado";
        return File.Exists(path) || Directory.Exists(path) ? "no se pudo mover (¿en uso?)" : null;
    }

    private const uint FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
}
