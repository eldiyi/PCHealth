using PCHealth.Core.Formatting;
using PCHealth.Core.Models;
using PCHealth.Core.Scanning;

namespace PCHealth.Core.Diagnostics.Checks;

/// <summary>Temporales, cachés, Windows.old, papelera y discos virtuales que crecen sin avisar.</summary>
public sealed class JunkCheck(Func<CancellationToken, IReadOnlyList<JunkItem>>? source = null)
    : DataHealthCheck<IReadOnlyList<JunkItem>>(source)
{
    private const long GB = 1L << 30, MB = 1L << 20;

    public override string Id => "space.junk";
    public override bool RunsInBackground => true;
    public override string Name => "Basura conocida (temporales, cachés…)";
    public override DiagnosticCategory Category => DiagnosticCategory.Espacio;
    public override TimeSpan? Timeout => TimeSpan.FromSeconds(60);

    protected override IReadOnlyList<JunkItem> Read(CancellationToken ct) => KnownLocations.Measure(ct: ct);

    protected override IEnumerable<Finding> Evaluate(IReadOnlyList<JunkItem> data, DiagnosticContext ctx) => Evaluate(data);

    /// <summary>Configuración → Sistema → Almacenamiento (desde ahí, «Archivos temporales»).</summary>
    public const string StorageSettings = "ms-settings:storagesense";

    private static Remedy OpenFolder(string path, string label = "Abrir la carpeta") => Remedy.Folder(path, label);

    public static IEnumerable<Finding> Evaluate(IReadOnlyList<JunkItem> items)
    {
        static string Size(long b) => ByteSize.Format((ulong)b);
        static string List(IEnumerable<JunkItem> l) => string.Join(" · ", l.Select(i => $"{i.Location.Name}: {Size(i.Bytes)}"));

        var safe = items.Where(i => i.Location.Safety == CleanupSafety.Safe).ToList();
        var safeBytes = safe.Sum(i => i.Bytes);
        if (safeBytes >= 500 * MB)
            yield return new Finding("space.junk.caches", safeBytes >= GB ? Severity.Suggestion : Severity.Info,
                $"Puedes liberar {Size(safeBytes)} en temporales y cachés",
                "Son archivos que Windows, los navegadores, los controladores gráficos o las herramientas de programación guardan " +
                "por comodidad y se vuelven a crear solos si hacen falta. Lo más rápido es «Archivos temporales» de Windows; " +
                "las cachés de programas se vacían desde cada programa.",
                "Configuración → Sistema → Almacenamiento → Archivos temporales. El detalle de cada carpeta y cómo vaciarla está en " +
                "la pestaña Espacio en disco → Basura conocida.",
                List(safe.Take(6)),
                new Impact(DiskBytes: (ulong)safeBytes),
                [
                    new Remedy(RemedyKind.EmptyFolders, "Vaciar temporales y cachés…", "temporales y cachés", safe.SelectMany(i => i.Paths).ToList()),
                    new Remedy(RemedyKind.OpenSettings, "Abrir Archivos temporales", StorageSettings),
                ]);

        if (items.FirstOrDefault(i => i.Location.Id == "windows-old") is { } old)
            yield return new Finding("space.junk.windows-old", Severity.Suggestion,
                $"La instalación anterior de Windows ocupa {Size(old.Bytes)}",
                old.Location.Description + " Si llevas días con la versión nueva y todo funciona, ya no la necesitas.",
                old.Location.HowTo, old.PathText, new Impact(DiskBytes: (ulong)old.Bytes),
                [new Remedy(RemedyKind.OpenSettings, "Abrir Archivos temporales", StorageSettings), OpenFolder(old.Paths[0])]);

        var review = items.Where(i => i.Location.Id is "memory-dump" or "recycle-bin" && i.Bytes >= GB).ToList();
        if (review.Count > 0)
            yield return new Finding("space.junk.review", Severity.Info,
                review.Count == 1 ? $"{review[0].Location.Name}: {Size(review[0].Bytes)}" : $"{Size(review.Sum(i => i.Bytes))} en papelera y volcados de memoria",
                string.Join(" ", review.Select(i => i.Location.Description)),
                string.Join(" ", review.Select(i => i.Location.HowTo)),
                List(review), new Impact(DiskBytes: (ulong)review.Sum(i => i.Bytes)),
                review.SelectMany(i => i.Location.Id == "recycle-bin"
                    ? new[] { new Remedy(RemedyKind.OpenRecycleBin, "Abrir la Papelera"), new Remedy(RemedyKind.EmptyRecycleBin, "Vaciar la Papelera…") }
                    : [OpenFolder(i.Paths[0], "Ver el volcado")]).ToList());

        var disks = items.Where(i => i.Location.Category == KnownLocations.Virtualization && i.Bytes >= 20 * GB).ToList();
        if (disks.Count > 0)
            yield return new Finding("space.junk.virtual-disks", Severity.Info,
                $"Los discos virtuales de {string.Join(" y ", disks.Select(d => d.Location.Id == "vm.wsl" ? "WSL" : "Docker"))} ocupan {Size(disks.Sum(d => d.Bytes))}",
                "Crecen cuando guardas cosas dentro, pero no encogen al borrarlas: puede que buena parte sea espacio libre por dentro.",
                string.Join(" ", disks.Select(d => d.Location.HowTo)),
                string.Join(" · ", disks.SelectMany(d => d.Paths)),
                Remedies: disks.Select(d => OpenFolder(d.Paths[0], d.Location.Id == "vm.wsl" ? "Ver el disco de WSL" : "Ver el disco de Docker")).ToList());
    }
}
