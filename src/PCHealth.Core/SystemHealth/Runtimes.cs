using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PCHealth.Core.SystemHealth;

/// <summary>Un runtime o entorno de ejecución instalado (Python, Node.js, Java, .NET, Visual C++).</summary>
/// <param name="EndOfSupport">Fin del soporte con parches de seguridad; null si no se sabe o no aplica.</param>
public sealed record RuntimeInstall(string Family, string Name, string Version, ulong? SizeBytes, DateOnly? EndOfSupport)
{
    public bool IsUnsupported(DateOnly today) => EndOfSupport is { } eos && eos < today;
}

public static partial class RuntimeInventory
{
    public const string Python = "Python", Node = "Node.js", Java = "Java", DotNet = ".NET", VisualCpp = "Visual C++";

    private static readonly string[] UninstallKeys =
    [
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
        @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
    ];

    public static List<RuntimeInstall> Read()
    {
        var result = new List<RuntimeInstall>();
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        foreach (var path in UninstallKeys)
        {
            try
            {
                using var key = hive.OpenSubKey(path);
                if (key is null) continue;
                foreach (var sub in key.GetSubKeyNames())
                {
                    using var app = key.OpenSubKey(sub);
                    if (app?.GetValue("DisplayName") is not string name) continue;
                    if (app.GetValue("SystemComponent") is int sc && sc == 1) continue; // piezas internas de otro instalador
                    var version = app.GetValue("DisplayVersion") as string ?? "";
                    ulong? size = app.GetValue("EstimatedSize") is int kb && kb > 0 ? (ulong)kb * 1024 : null;
                    if (Classify(name, version, size) is { } r) result.Add(r);
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        }

        result.AddRange(ReadDotNetShared());
        return result
            .DistinctBy(r => (r.Family, r.Name.ToUpperInvariant()))
            .OrderBy(r => r.Family).ThenBy(r => r.Name)
            .ToList();
    }

    /// <summary>.NET (Core/5+): una carpeta por versión en dotnet\shared\Microsoft.NETCore.App.</summary>
    private static IEnumerable<RuntimeInstall> ReadDotNetShared()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "shared");
        if (!Directory.Exists(root)) yield break;
        foreach (var framework in new[] { "Microsoft.NETCore.App", "Microsoft.AspNetCore.App", "Microsoft.WindowsDesktop.App" })
        {
            var dir = Path.Combine(root, framework);
            if (!Directory.Exists(dir)) continue;
            foreach (var v in Directory.EnumerateDirectories(dir))
            {
                var version = Path.GetFileName(v);
                if (VersionPrefix().Match(version) is not { Success: true } m) continue;
                var major = int.Parse(m.Groups[1].Value);
                var label = framework switch
                {
                    "Microsoft.NETCore.App" => ".NET Runtime",
                    "Microsoft.AspNetCore.App" => "ASP.NET Core Runtime",
                    _ => ".NET Desktop Runtime",
                };
                yield return new RuntimeInstall(DotNet, $"{label} {version}", version, FolderSize(v), DotNetEndOfSupport(major, int.Parse(m.Groups[2].Value)));
            }
        }
    }

    /// <summary>Reconoce una entrada de "Programas instalados" como runtime.</summary>
    internal static RuntimeInstall? Classify(string name, string version, ulong? size)
    {
        if (PythonName().Match(name) is { Success: true } py)
        {
            var major = int.Parse(py.Groups[1].Value);
            var minor = int.Parse(py.Groups[2].Value);
            return new RuntimeInstall(Python, name, $"{major}.{minor}", size, PythonEndOfSupport(major, minor));
        }
        if (name.StartsWith("Node.js", StringComparison.OrdinalIgnoreCase) && VersionPrefix().Match(version) is { Success: true } node)
            return new RuntimeInstall(Node, $"Node.js {version}", version, size, NodeEndOfSupport(int.Parse(node.Groups[1].Value)));
        if (JavaName().IsMatch(name))
            return new RuntimeInstall(Java, name, version, size, null);
        if (VcName().IsMatch(name))
            return new RuntimeInstall(VisualCpp, name, version, size, null); // los usan programas antiguos: no se marcan
        return null;
    }

    public static DateOnly? PythonEndOfSupport(int major, int minor) => (major, minor) switch
    {
        (2, _) => new(2020, 1, 1),
        (3, <= 7) => new(2023, 6, 27),
        (3, 8) => new(2024, 10, 7),
        (3, var m) => new(2025 + (m - 9), 10, 31), // 3.9 → oct 2025, 3.10 → oct 2026…
        _ => null,
    };

    public static DateOnly? NodeEndOfSupport(int major) => major switch
    {
        < 14 => new(2021, 4, 30),
        14 => new(2023, 4, 30),
        16 => new(2023, 9, 11),
        _ when major % 2 == 0 => new(2025 + (major - 18) / 2, 4, 30), // LTS pares: 18 → abr 2025, 20 → abr 2026…
        _ => new(2023 + (major - 19) / 2, 6, 1),                       // impares: ~6 meses de vida
    };

    public static DateOnly? DotNetEndOfSupport(int major, int minor) => (major, minor) switch
    {
        (< 3, _) or (3, 0) => new(2020, 3, 3),
        (3, 1) => new(2022, 12, 13),
        (5, _) => new(2022, 5, 10),
        (6, _) => new(2024, 11, 12),
        (7, _) => new(2024, 5, 14),
        (8, _) or (9, _) => new(2026, 11, 10),
        (10, _) => new(2028, 11, 14),
        _ => null,
    };

    private static ulong? FolderSize(string dir)
    {
        try
        {
            return (ulong)new DirectoryInfo(dir).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                .Sum(f => f.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    [GeneratedRegex(@"^Python (\d+)\.(\d+)\.\d+", RegexOptions.IgnoreCase)]
    private static partial Regex PythonName();

    [GeneratedRegex(@"^(\d+)\.(\d+)")]
    private static partial Regex VersionPrefix();

    [GeneratedRegex(@"^(Java(\(TM\))? (SE )?(\d|Development)|Java \d|Eclipse Temurin|Amazon Corretto|Zulu|OpenJDK|Microsoft Build of OpenJDK)", RegexOptions.IgnoreCase)]
    private static partial Regex JavaName();

    [GeneratedRegex(@"Visual C\+\+ .*Redistributable", RegexOptions.IgnoreCase)]
    private static partial Regex VcName();
}
