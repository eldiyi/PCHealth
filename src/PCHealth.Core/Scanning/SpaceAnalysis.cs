namespace PCHealth.Core.Scanning;

public sealed record ExtensionStats(string Extension, long FileCount, long TotalBytes);

/// <summary>Estadísticas que se calculan sobre un árbol ya escaneado.</summary>
public static class SpaceAnalysis
{
    /// <summary>Recorre el árbol sin recursión (evita desbordar la pila en rutas muy profundas).</summary>
    public static IEnumerable<FsNode> EnumerateFiles(FsNode root)
    {
        var stack = new Stack<FsNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (!n.IsDirectory)
            {
                if (!n.IsVirtual) yield return n; // el espacio que no se ve no es un archivo
                continue;
            }
            foreach (var c in n.Children) stack.Push(c);
        }
    }

    /// <summary>Espacio ocupado por cada tipo de archivo, de mayor a menor.</summary>
    public static List<ExtensionStats> ByExtension(FsNode root)
    {
        var map = new Dictionary<string, (long Count, long Bytes)>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in EnumerateFiles(root))
        {
            var ext = f.Extension;
            map.TryGetValue(ext, out var acc);
            map[ext] = (acc.Count + 1, acc.Bytes + f.Size);
        }
        return map.Select(kv => new ExtensionStats(kv.Key, kv.Value.Count, kv.Value.Bytes))
                  .OrderByDescending(s => s.TotalBytes)
                  .ToList();
    }

    /// <summary>Los N archivos más grandes, usando una cola de prioridad (no ordena todo el disco).</summary>
    public static List<FsNode> LargestFiles(FsNode root, int count) => LargestFiles(root, count, 0, null);

    /// <summary>
    /// Los N archivos más grandes que ocupan al menos <paramref name="minBytes"/> y, si se indica,
    /// no se han modificado desde <paramref name="notModifiedSinceUtc"/>.
    /// </summary>
    public static List<FsNode> LargestFiles(FsNode root, int count, long minBytes, DateTime? notModifiedSinceUtc)
    {
        var heap = new PriorityQueue<FsNode, long>(); // mínimo arriba
        foreach (var f in EnumerateFiles(root))
        {
            if (f.Size < minBytes) continue;
            if (notModifiedSinceUtc is { } since && f.LastWriteUtc >= since) continue;
            if (heap.Count < count) heap.Enqueue(f, f.Size);
            else if (f.Size > heap.Peek().Size) heap.EnqueueDequeue(f, f.Size);
        }
        var result = new List<FsNode>(heap.Count);
        while (heap.TryDequeue(out var f, out _)) result.Add(f);
        result.Reverse();
        return result;
    }
}
