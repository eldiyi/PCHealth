using System.Diagnostics;

namespace PCHealth.Core.Apps;

/// <summary>
/// Junta las piezas: busca los motores en el disco, mira qué procesos y entradas de arranque
/// son suyos y calcula su antigüedad.
/// </summary>
public static class ChromiumScanner
{
    /// <summary>Hace el análisis completo del equipo (de 2 a 30 s la primera vez; luego las versiones salen de caché).</summary>
    /// <param name="reuseInstallsFor">
    /// Si la búsqueda en el disco de la última vez es así de reciente y sus carpetas no han cambiado, se reutiliza
    /// (<see cref="InstallsCache"/>); los procesos y el arranque automático se leen siempre. Null = buscar siempre.
    /// </param>
    public static ChromiumScan Scan(CancellationToken ct = default, TimeSpan? reuseInstallsFor = null)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var partial = false;

        var installs = reuseInstallsFor is { } maxAge ? InstallsCache.TryLoad(InstallsCache.DefaultPath, maxAge, DateTime.UtcNow) : null;
        if (installs is null)
        {
            var versions = new BinaryVersionScanner(BinaryVersionScanner.DefaultCachePath);
            var detector = new EmbeddedBrowserDetector(versions);
            installs = detector.Detect(EmbeddedBrowserDetector.DefaultRoots(), ct);
            versions.Save();
            errors.AddRange(detector.Errors);
            partial = detector.Partial;
            if (!partial) InstallsCache.Save(InstallsCache.DefaultPath, installs, DateTime.UtcNow);
        }

        var processes = ProcessSampler.Sample(errors);
        List<AutostartEntry> autostart;
        try { autostart = AutostartReader.Read(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            errors.Add($"Arranque automático: {ex.Message}");
            autostart = [];
        }

        return Build(installs, processes, autostart, DateOnly.FromDateTime(DateTime.Today), sw.Elapsed, partial, errors);
    }

    /// <summary>Parte pura del análisis: agrupa por aplicación y calcula consumo y antigüedad.</summary>
    public static ChromiumScan Build(
        IReadOnlyList<ChromiumInstall> installs,
        IReadOnlyList<ProcessSample> processes,
        IReadOnlyList<AutostartEntry> autostart,
        DateOnly today,
        TimeSpan elapsed = default,
        bool partial = false,
        IReadOnlyList<string>? errors = null)
    {
        // Edge y WebView2 se actualizan solos: su versión es "la actual" en este equipo.
        var current = installs
            .Where(i => i.Engine is ChromiumEngine.Browser or ChromiumEngine.WebView2Runtime && i.ChromiumMajor is not null)
            .Select(i => i.ChromiumMajor!.Value)
            .DefaultIfEmpty()
            .Max();
        int? currentMajor = current > 0 ? current : null;
        (int, DateOnly)? anchor = currentMajor is { } c ? (c, today) : null;

        var byInstall = RuntimeAttribution.AttributeProcesses(installs, processes);

        var apps = installs
            .GroupBy(i => (Name: i.AppName.ToUpperInvariant(), i.Engine))
            .Select(g =>
            {
                var list = g.OrderByDescending(i => i.ChromiumMajor ?? -1).ToList();
                var procs = list.SelectMany(i => byInstall[i]).DistinctBy(p => p.Pid).ToList();
                var major = list[0].ChromiumMajor;
                return new ChromiumApp(
                    list[0].AppName, g.Key.Engine, list,
                    procs.Count, (ulong)procs.Sum(p => (decimal)p.PrivateBytes),
                    RuntimeAttribution.AutostartFor(list, autostart),
                    WebAlternatives.For(list[0].AppName),
                    major is { } m ? ChromiumReleases.EstimateRelease(m, anchor) : null,
                    major is { } m2 && currentMajor is { } cur && cur >= m2 ? cur - m2 : null);
            })
            .OrderByDescending(a => a.IsHiddenCopy)
            .ThenByDescending(a => a.PrivateBytes)
            .ThenByDescending(a => a.SizeBytes)
            .ToList();

        return new ChromiumScan(apps, RuntimeAttribution.WebView2Hosts(processes), currentMajor,
            DateTime.Now, elapsed, partial, errors ?? []);
    }
}
