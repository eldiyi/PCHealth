using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PCHealth.App.Theme;
using PCHealth.Core.Scanning;
using PCHealth.Core.Treemap;

namespace PCHealth.App.Controls;

/// <summary>
/// Mapa de árbol al estilo WinDirStat: cada archivo es un rectángulo de área proporcional a su
/// tamaño, coloreado por extensión y anidado dentro de los rectángulos de sus carpetas.
/// </summary>
/// <remarks>
/// El mapa se dibuja una sola vez en un DrawingVisual (puede tener decenas de miles de
/// rectángulos) y el resaltado va en otra capa, para que mover el ratón no obligue a redibujarlo todo.
/// </remarks>
public sealed class TreemapControl : FrameworkElement
{
    /// <summary>Por debajo de este tamaño (px) una carpeta se pinta como un bloque y no se subdivide.</summary>
    private const double MinSubdivide = 6;
    private const double MinDraw = 1;

    private readonly DrawingVisual _map = new();
    private readonly DrawingVisual _overlay = new();
    private readonly Dictionary<Color, Brush> _cushions = [];
    private readonly Pen _leafPen;
    private readonly Pen _folderPen;

    private Cell? _rootCell;
    private Dictionary<FsNode, RectD> _rects = [];
    private FsNode? _hovered;
    private bool _rebuildQueued;

    public TreemapControl()
    {
        _leafPen = new Pen(new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0)), 0.5);
        _leafPen.Freeze();
        _folderPen = new Pen(new SolidColorBrush(Color.FromArgb(0x60, 0x1A, 0x1E, 0x26)), 1);
        _folderPen.Freeze();
        AddVisualChild(_map);
        AddVisualChild(_overlay);
        ClipToBounds = true;
        Cursor = Cursors.Hand;
    }

    // ---------------- Propiedades enlazables ----------------

    public static readonly DependencyProperty RootProperty = DependencyProperty.Register(
        nameof(Root), typeof(FsNode), typeof(TreemapControl),
        new PropertyMetadata(null, (d, _) => ((TreemapControl)d).QueueRebuild()));

    public FsNode? Root
    {
        get => (FsNode?)GetValue(RootProperty);
        set => SetValue(RootProperty, value);
    }

    public static readonly DependencyProperty ColorMapProperty = DependencyProperty.Register(
        nameof(ColorMap), typeof(IReadOnlyDictionary<string, Color>), typeof(TreemapControl),
        new PropertyMetadata(null, (d, _) => ((TreemapControl)d).QueueRebuild()));

    public IReadOnlyDictionary<string, Color>? ColorMap
    {
        get => (IReadOnlyDictionary<string, Color>?)GetValue(ColorMapProperty);
        set => SetValue(ColorMapProperty, value);
    }

    public static readonly DependencyProperty HoveredNodeProperty = DependencyProperty.Register(
        nameof(HoveredNode), typeof(FsNode), typeof(TreemapControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public FsNode? HoveredNode
    {
        get => (FsNode?)GetValue(HoveredNodeProperty);
        set => SetValue(HoveredNodeProperty, value);
    }

    public static readonly DependencyProperty SelectedNodeProperty = DependencyProperty.Register(
        nameof(SelectedNode), typeof(FsNode), typeof(TreemapControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            (d, _) => ((TreemapControl)d).DrawOverlay()));

    public FsNode? SelectedNode
    {
        get => (FsNode?)GetValue(SelectedNodeProperty);
        set => SetValue(SelectedNodeProperty, value);
    }

    /// <summary>Doble clic sobre una carpeta: el contenedor decide si hace zoom.</summary>
    public event EventHandler<FsNode>? ZoomInRequested;

    /// <summary>Clic sobre un elemento (archivo o carpeta demasiado pequeña para subdividirse).</summary>
    public event EventHandler<FsNode>? NodeClicked;

    /// <summary>Clic derecho: volver a la carpeta padre.</summary>
    public event EventHandler? ZoomOutRequested;

    // ---------------- Árbol visual ----------------

    protected override int VisualChildrenCount => 2;
    protected override Visual GetVisualChild(int index) => index == 0 ? _map : _overlay;

    protected override void OnRender(DrawingContext dc)
    {
        // Fondo transparente para recibir eventos de ratón en toda la superficie.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        QueueRebuild();
    }

    /// <summary>Agrupa varios cambios seguidos (p. ej. al redimensionar) en un solo redibujado.</summary>
    private void QueueRebuild()
    {
        if (_rebuildQueued) return;
        _rebuildQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _rebuildQueued = false;
            Rebuild();
        });
    }

    private sealed class Cell(RectD rect, FsNode node)
    {
        public RectD Rect { get; } = rect;
        public FsNode Node { get; } = node;
        public List<Cell>? Children { get; set; }
    }

    private void Rebuild()
    {
        _rects = [];
        _rootCell = null;
        using (var dc = _map.RenderOpen())
        {
            var bounds = new RectD(0, 0, ActualWidth, ActualHeight);
            if (Root is { Size: > 0 } root && bounds.Area > 0)
                _rootCell = Build(dc, root, bounds, isRoot: true);
        }
        DrawOverlay();
    }

    private Cell Build(DrawingContext dc, FsNode node, RectD r, bool isRoot)
    {
        var cell = new Cell(r, node);
        _rects[node] = r;

        var subdivide = node.IsDirectory && node.Children.Count > 0 &&
                        r.Width >= MinSubdivide && r.Height >= MinSubdivide;
        if (!subdivide)
        {
            var color = node.IsDirectory ? Palette.Folder : ColorFor(node);
            dc.DrawRectangle(Cushion(color), r.Width > 4 && r.Height > 4 ? _leafPen : null, ToRect(r));
            return cell;
        }

        // Fondo gris de carpeta: solo se ve donde hay archivos demasiado pequeños para dibujarse.
        dc.DrawRectangle(Cushion(Palette.Folder), null, ToRect(r));

        var children = node.Children.Where(c => c.Size > 0).ToList(); // ya vienen de mayor a menor
        var rects = SquarifiedLayout.Layout(children.Select(c => (double)c.Size).ToArray(), r);

        cell.Children = new List<Cell>(children.Count);
        for (var i = 0; i < children.Count; i++)
        {
            var cr = rects[i];
            if (cr.Width < MinDraw || cr.Height < MinDraw) continue; // demasiado pequeño para verse
            cell.Children.Add(Build(dc, children[i], cr, isRoot: false));
        }

        // Contorno fino encima de los hijos para distinguir dónde empieza y acaba cada carpeta.
        if (!isRoot) dc.DrawRectangle(null, _folderPen, ToRect(r));
        return cell;
    }

    private Color ColorFor(FsNode file)
        => ColorMap is { } map && map.TryGetValue(file.Extension, out var c) ? c : Palette.OtherExtension;

    /// <summary>
    /// Degradado diagonal que da relieve a cada rectángulo (versión simple del "cushion shading"
    /// de WinDirStat). Como usa coordenadas relativas, un mismo pincel sirve para todos.
    /// </summary>
    private Brush Cushion(Color c)
    {
        if (_cushions.TryGetValue(c, out var b)) return b;
        var brush = new LinearGradientBrush(
            [
                new GradientStop(Shade(c, 1.35), 0),
                new GradientStop(c, 0.45),
                new GradientStop(Shade(c, 0.65), 1),
            ],
            new Point(0, 0), new Point(1, 1));
        brush.Freeze();
        _cushions[c] = brush;
        return brush;
    }

    private static Color Shade(Color c, double f)
    {
        static byte Clamp(double v) => (byte)Math.Clamp(v, 0, 255);
        return f >= 1
            ? Color.FromRgb(Clamp(c.R + (255 - c.R) * (f - 1)), Clamp(c.G + (255 - c.G) * (f - 1)), Clamp(c.B + (255 - c.B) * (f - 1)))
            : Color.FromRgb(Clamp(c.R * f), Clamp(c.G * f), Clamp(c.B * f));
    }

    private static Rect ToRect(RectD r) => new(r.X, r.Y, r.Width, r.Height);

    // ---------------- Resaltado y ratón ----------------

    private void DrawOverlay()
    {
        using var dc = _overlay.RenderOpen();
        if (SelectedNode is { } sel && _rects.TryGetValue(sel, out var sr))
            dc.DrawRectangle(null, new Pen(Brushes.Yellow, 2), ToRect(sr.Deflate(1)));
        if (_hovered is { } hov && _rects.TryGetValue(hov, out var hr))
            dc.DrawRectangle(Palette.Brush(Colors.White, 0x30), new Pen(Brushes.White, 1.5), ToRect(hr.Deflate(0.75)));
    }

    /// <summary>Camino desde la raíz hasta la celda más profunda que contiene el punto.</summary>
    private List<Cell> PathAt(Point p)
    {
        var path = new List<Cell>();
        var cell = _rootCell;
        while (cell is not null && cell.Rect.Contains(p.X, p.Y))
        {
            path.Add(cell);
            cell = cell.Children?.FirstOrDefault(c => c.Rect.Contains(p.X, p.Y));
        }
        return path;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var path = PathAt(e.GetPosition(this));
        var leaf = path.Count > 0 ? path[^1].Node : null;
        if (ReferenceEquals(leaf, _hovered)) return;
        _hovered = leaf;
        HoveredNode = leaf;
        DrawOverlay();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hovered = null;
        HoveredNode = null;
        DrawOverlay();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var path = PathAt(e.GetPosition(this));
        if (path.Count == 0) return;

        if (e.ClickCount == 2)
        {
            // Bajamos un nivel: la carpeta hija de la raíz actual que contiene el clic.
            if (path.Count > 1 && path[1].Node.IsDirectory) ZoomInRequested?.Invoke(this, path[1].Node);
        }
        else
        {
            SelectedNode = path[^1].Node;
            NodeClicked?.Invoke(this, path[^1].Node);
        }
        e.Handled = true;
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        ZoomOutRequested?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
    }
}
