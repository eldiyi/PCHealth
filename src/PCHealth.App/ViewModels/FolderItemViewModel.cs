using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using PCHealth.App.Theme;
using PCHealth.Core.Formatting;
using PCHealth.Core.Scanning;

namespace PCHealth.App.ViewModels;

/// <summary>
/// Un elemento del árbol de carpetas. Los hijos se crean solo al desplegar (carga perezosa),
/// porque crear un objeto de interfaz por cada uno de un millón de archivos sería inviable.
/// </summary>
public sealed partial class FolderItemViewModel : ObservableObject
{
    private const int MaxChildren = 500;
    private static readonly FolderItemViewModel Placeholder = new("Cargando…");

    private bool _loaded;

    public FolderItemViewModel(FsNode node)
    {
        Node = node;
        Name = node.Parent is null ? node.FullPath : node.Name;
        if (node.IsLink) Name += "  (enlace)";
        if (node.IsInaccessible) Name += "  (sin acceso)";
        if (node.IsCloudOnly) Name += $"  (solo en la nube, {ByteSize.Format((ulong)node.CloudSize)})";
        SizeText = ByteSize.Format((ulong)node.Size);
        Percent = node.PercentOfParent;
        Icon = node.IsDirectory ? "" : ""; // Segoe MDL2: carpeta / página
        IconBrush = node.IsDirectory ? FolderBrush : FileBrush;
        if (node.IsUnseen) Icon = "\uE9CE"; // Segoe MDL2: desconocido
        if (node.IsDirectory && node.Children.Count > 0) Children.Add(Placeholder);
    }

    /// <summary>Elemento informativo (marcador de carga o "… y N más").</summary>
    private FolderItemViewModel(string text)
    {
        Name = text;
        SizeText = "";
        Icon = "";
        _loaded = true;
    }

    public FsNode? Node { get; }
    public string Name { get; }
    public string SizeText { get; }
    public double Percent { get; }
    public string PercentText => Node is null ? "" : $"{Percent:F1} %";
    public string Icon { get; }
    public Brush IconBrush { get; } = FileBrush;

    /// <summary>Icono del sistema para el tipo de archivo (se pide la primera vez que se muestra).</summary>
    public ImageSource? IconImage => Node is null || Node.IsUnseen ? null
        : Node.IsDirectory ? ShellIcons.Folder : ShellIcons.ForExtension(Node.Extension);

    public bool HasIconImage => IconImage is not null;

    private static readonly Brush FolderBrush = Palette.Brush(Color.FromRgb(0xE0, 0xA2, 0x2B));
    private static readonly Brush FileBrush = Palette.Brush(Color.FromRgb(0x8A, 0x93, 0xA3));
    public ObservableCollection<FolderItemViewModel> Children { get; } = [];

    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool _isSelected;

    /// <summary>Busca el hijo directo que representa a <paramref name="node"/> (cargando los hijos si hace falta).</summary>
    public FolderItemViewModel? FindChild(FsNode node)
    {
        IsExpanded = true;
        return Children.FirstOrDefault(c => ReferenceEquals(c.Node, node));
    }

    partial void OnIsExpandedChanged(bool value)
    {
        if (!value || _loaded || Node is null) return;
        _loaded = true;
        Children.Clear();
        foreach (var c in Node.Children.Take(MaxChildren)) Children.Add(new FolderItemViewModel(c));
        var rest = Node.Children.Count - MaxChildren;
        if (rest > 0)
        {
            var restSize = Node.Children.Skip(MaxChildren).Sum(c => c.Size);
            Children.Add(new FolderItemViewModel($"… y {rest:N0} elementos más ({ByteSize.Format((ulong)restSize)})"));
        }
    }
}
