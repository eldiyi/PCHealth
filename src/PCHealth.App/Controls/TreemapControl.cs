using System.Globalization;
using System.Windows;
using System.Windows.Media.Animation;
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
    private readonly Pen _topFolderPen;

    private Cell? _rootCell;
    private Dictionary<FsNode, RectD> _rects = [];
    private FsNode? _hovered;
    private bool _rebuildQueued;

    public TreemapControl()
    {
        _leafPen = new Pen(new SolidColorBrush(Color.FromArgb(0x40, 0, 0, 0)), 0.6);
        _leafPen.Freeze();
        _folderPen = new Pen(new SolidColorBrush(Color.FromArgb(0x80, 0x1A, 0x1E, 0x26)), 1);
        _folderPen.Freeze();
        // Los dos primeros niveles (con «Todos los discos», el disco y sus carpetas), un poco más marcados para ver de un vistazo los bloques grandes.
        _topFolderPen = new Pen(new SolidColorBrush(Color.FromArgb(0xA0, 0x1A, 0x1E, 0x26)), 1.5);
        _topFolderPen.Freeze();
        AddVisualChild(_map);
        AddVisualChild(_overlay);
        ClipToBounds = true;
        Cursor = Cursors.Hand;
    }

    // ---------------- Propiedades enlazables ----------------

    public static readonly DependencyProperty RootProperty = DependencyProperty.Register(
        nameof(Root), typeof(FsNode), typeof(TreemapControl),
        new PropertyMetadata(null, (d, e) => ((TreemapControl)d).OnRootChanged(e.OldValue as FsNode, e.NewValue as FsNode)));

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

    /// <summary>Volver a la carpeta padre (la tecla Retroceso y el menú contextual lo piden desde fuera).</summary>
    public event EventHandler? ZoomOutRequested;

    /// <summary>Pide subir un nivel, igual que el botón «Subir».</summary>
    public void RequestZoomOut() => ZoomOutRequested?.Invoke(this, EventArgs.Empty);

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
            {
                _rootCell = Build(dc, root, bounds, depth: 0);
                DrawLabels(dc, _rootCell);
            }
        }
        DrawOverlay();
        StartZoomAnimation();
    }

    // ---------------- Nombres sobre los rectángulos grandes ----------------

    private const double LabelMinWidth = 70, LabelMinHeight = 20;
    private static readonly Typeface LabelFace = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Brush LabelShadow = Freeze(new SolidColorBrush(Color.FromArgb(0x8C, 0, 0, 0)));

    private static Brush Freeze(Brush b)
    {
        b.Freeze();
        return b;
    }

    /// <summary>
    /// Escribe el nombre de las carpetas del primer nivel y de los archivos grandes,
    /// recortado a su rectángulo, sobre una franja oscura para que se lea con cualquier color.
    /// </summary>
    private void DrawLabels(DrawingContext dc, Cell root)
    {
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        void Walk(Cell cell, int depth)
        {
            if (cell.Children is { } children)
            {
                foreach (var c in children) Walk(c, depth + 1);
                // Etiqueta de carpeta solo en el primer nivel: más abajo el mapa se llena de texto.
                if (depth != 1) return;
            }
            else if (depth == 0) return;

            var r = cell.Rect;
            var isFolder = cell.Children is not null;
            // Los archivos necesitan más sitio y van abajo, para no pisar el nombre de su carpeta.
            if (r.Width < (isFolder ? LabelMinWidth : 110) || r.Height < (isFolder ? LabelMinHeight : 44)) return;
            var size = Math.Clamp(Math.Min(r.Width / 12, r.Height / 3), 10, 13);
            var text = new FormattedText(cell.Node.Name, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                LabelFace, size, Brushes.White, dpi)
            {
                MaxTextWidth = Math.Max(1, r.Width - 8),
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            var top = isFolder ? r.Y + 1 : r.Y + r.Height - text.Height - 3;
            var band = new Rect(r.X + 1, top, Math.Min(r.Width - 2, text.Width + 8), Math.Min(r.Height - 2, text.Height + 2));
            dc.PushClip(new RectangleGeometry(ToRect(r)));
            dc.DrawRectangle(LabelShadow, null, band);
            dc.DrawText(text, new Point(r.X + 4, top + 1));
            dc.Pop();
        }
        Walk(root, 0);
    }

    // ---------------- Animación de zoom (≈150 ms) ----------------

    private Rect? _zoomFrom;      // al entrar: dónde estaba la carpeta en el mapa anterior
    private FsNode? _zoomOutFrom; // al salir: la carpeta de la que venimos, que ahora es un hijo

    private void OnRootChanged(FsNode? oldRoot, FsNode? newRoot)
    {
        _zoomFrom = null;
        _zoomOutFrom = null;
        if (oldRoot is not null && newRoot is not null && ActualWidth > 0)
        {
            if (_rects.TryGetValue(newRoot, out var r) && !ReferenceEquals(newRoot, oldRoot)) _zoomFrom = ToRect(r);
            else if (ReferenceEquals(oldRoot.Parent, newRoot)) _zoomOutFrom = oldRoot;
        }
        QueueRebuild();
    }

    private void StartZoomAnimation()
    {
        Rect? from = _zoomFrom, to = null;
        if (_zoomOutFrom is { } child && _rects.TryGetValue(child, out var cr)) to = ToRect(cr);
        _zoomFrom = null;
        _zoomOutFrom = null;
        if (from is null && to is null) return;
        if (!SystemParameters.ClientAreaAnimation || !App.Light.Animations) return;

        double W = ActualWidth, H = ActualHeight;
        // Escala y centro de forma que el mapa nuevo empiece ocupando el rectángulo "from"
        // (al entrar) o con el rectángulo "to" ampliado a toda la superficie (al salir).
        double sx, sy, cx, cy;
        if (from is { } f)
        {
            sx = f.Width / W; sy = f.Height / H;
            cx = sx < 1 ? f.X / (1 - sx) : 0; cy = sy < 1 ? f.Y / (1 - sy) : 0;
        }
        else
        {
            var t = to!.Value;
            if (t.Width < 1 || t.Height < 1) return;
            sx = W / t.Width; sy = H / t.Height;
            cx = sx > 1 ? -t.X * sx / (1 - sx) : 0; cy = sy > 1 ? -t.Y * sy / (1 - sy) : 0;
        }
        if (Math.Abs(sx - 1) < 0.01 && Math.Abs(sy - 1) < 0.01) return;

        var scale = new ScaleTransform(sx, sy, cx, cy);
        RenderTransform = scale;
        var duration = new Duration(TimeSpan.FromMilliseconds(150));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var ax = new DoubleAnimation(1, duration) { EasingFunction = ease };
        ax.Completed += (_, _) => RenderTransform = Transform.Identity;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, ax);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, duration) { EasingFunction = ease });
    }

    private Cell Build(DrawingContext dc, FsNode node, RectD r, int depth)
    {
        var cell = new Cell(r, node);
        _rects[node] = r;

        var subdivide = node.IsDirectory && node.Children.Count > 0 &&
                        r.Width >= MinSubdivide && r.Height >= MinSubdivide;
        if (!subdivide)
        {
            var color = node.IsDirectory ? Palette.Folder : node.IsUnseen ? Palette.Unknown : ColorFor(node);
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
            cell.Children.Add(Build(dc, children[i], cr, depth + 1));
        }

        // Contorno fino encima de los hijos para distinguir dónde empieza y acaba cada carpeta.
        if (depth > 0) dc.DrawRectangle(null, depth <= 2 ? _topFolderPen : _folderPen, ToRect(r));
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

    /// <summary>Clic derecho: selecciona el elemento; el menú contextual (definido en el XAML) actúa sobre él.</summary>
    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        var path = PathAt(e.GetPosition(this));
        if (path.Count > 0) SelectedNode = path[^1].Node;
    }
}
