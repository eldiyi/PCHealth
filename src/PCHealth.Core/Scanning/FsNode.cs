namespace PCHealth.Core.Scanning;

/// <summary>
/// Un nodo del árbol de archivos: una carpeta o un archivo.
/// Se guarda solo lo imprescindible porque un disco puede tener millones de nodos.
/// </summary>
public sealed class FsNode
{
    private static readonly IReadOnlyList<FsNode> NoChildren = [];
    internal List<FsNode>? ChildList;

    internal FsNode(string name, FsNode? parent, bool isDirectory, long size, DateTime lastWriteUtc)
    {
        Name = name;
        Parent = parent;
        IsDirectory = isDirectory;
        Size = size;
        LastWriteUtc = lastWriteUtc;
    }

    public string Name { get; }
    public FsNode? Parent { get; private set; }
    public bool IsDirectory { get; }

    /// <summary>Tamaño lógico en bytes. En carpetas, la suma de todo su contenido.</summary>
    public long Size { get; internal set; }

    /// <summary>En carpetas: número total de archivos que contiene (recursivo). En archivos: 1.</summary>
    public long FileCount { get; internal set; }

    public DateTime LastWriteUtc { get; }

    /// <summary>La carpeta es un enlace (junction/symlink) y no se ha recorrido para no contar dos veces.</summary>
    public bool IsLink { get; internal init; }

    /// <summary>No se pudo leer el contenido de la carpeta (normalmente por permisos).</summary>
    public bool IsInaccessible { get; internal set; }

    /// <summary>
    /// Archivo de OneDrive (u otro servicio en la nube) que solo está en la nube: no ocupa espacio en el disco,
    /// así que su <see cref="Size"/> es 0 y su tamaño real se guarda en <see cref="CloudSize"/>.
    /// </summary>
    public bool IsCloudOnly => CloudSize > 0;

    /// <summary>Tamaño del archivo en la nube cuando no está descargado; 0 en el resto.</summary>
    public long CloudSize { get; internal init; }

    /// <summary>Hijos ordenados de mayor a menor tamaño.</summary>
    public IReadOnlyList<FsNode> Children => ChildList ?? NoChildren;

    public string Extension
    {
        get
        {
            if (IsDirectory || IsVirtual) return string.Empty;
            var dot = Name.LastIndexOf('.');
            return dot <= 0 || dot == Name.Length - 1 ? "(sin extensión)" : Name[dot..].ToLowerInvariant();
        }
    }

    /// <summary>Nodo sin carpeta ni archivo real detrás ("Todos los discos" o el espacio que no se ve).</summary>
    public bool IsVirtual { get; internal init; }

    /// <summary>El bloque de "espacio que no se ve" de una unidad (ver <see cref="UnseenSpace"/>).</summary>
    public bool IsUnseen => IsVirtual && !IsDirectory;

    /// <summary>Ruta completa reconstruida desde la raíz (no se guarda para ahorrar memoria).</summary>
    public string FullPath => Parent is null || Parent.IsVirtual ? Name : Path.Combine(Parent.FullPath, Name);

    /// <summary>Porcentaje que ocupa este nodo dentro de su carpeta padre.</summary>
    public double PercentOfParent => Parent is { Size: > 0 } p ? 100.0 * Size / p.Size : 100;

    /// <summary>Lo quita del árbol (tras borrarlo) y descuenta su tamaño y archivos de las carpetas de arriba.</summary>
    public void Detach()
    {
        if (Parent?.ChildList is not { } siblings || !siblings.Remove(this)) return;
        var files = IsDirectory ? FileCount : 1;
        for (var p = Parent; p is not null; p = p.Parent)
        {
            p.Size -= Size;
            p.FileCount -= files;
        }
    }

    /// <summary>
    /// Sustituye el contenido de esta carpeta por el de un análisis nuevo de la misma carpeta
    /// (<paramref name="fresh"/>, que queda vacío) y corrige los tamaños de las carpetas de arriba.
    /// </summary>
    public void ReplaceContents(FsNode fresh)
    {
        if (!IsDirectory || IsVirtual || !fresh.IsDirectory)
            throw new ArgumentException("Solo se puede volver a analizar una carpeta real", nameof(fresh));
        long size = fresh.Size - Size, files = fresh.FileCount - FileCount;

        var children = fresh.ChildList ?? [];
        foreach (var c in children) c.Parent = this;
        fresh.ChildList = null;
        ChildList = children;
        Size = fresh.Size;
        FileCount = fresh.FileCount;
        IsInaccessible = fresh.IsInaccessible;

        for (var p = Parent; p is not null; p = p.Parent)
        {
            p.Size += size;
            p.FileCount += files;
            p.ChildList?.Sort(static (a, b) => b.Size.CompareTo(a.Size));
        }
    }

    /// <summary>Si sigue colgando de la raíz (no se ha quitado ni él ni una carpeta de arriba).</summary>
    public bool IsAttached
    {
        get
        {
            for (var n = this; n.Parent is { } p; n = p)
                if (p.ChildList is null || !p.ChildList.Contains(n)) return false;
            return true;
        }
    }

    public override string ToString() => FullPath;
}
