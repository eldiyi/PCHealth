using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using PCHealth.Core.History;
using PCHealth.Core.Models;
using Forms = System.Windows.Forms;

namespace PCHealth.App;

/// <summary>
/// Icono en la bandeja del sistema mientras PCHealth está abierto. Muestra la puntuación al pasar el
/// ratón, avisa con una notificación de Windows cuando el historial detecta una tendencia nueva y su menú
/// enseña lo esencial (nota y espacio libre) con un atajo para revisar el equipo.
/// </summary>
internal sealed class TrayNotifier : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Icon _image;

    /// <param name="summary">Líneas informativas del menú (nota, espacio libre); se leen cada vez que se abre.</param>
    /// <param name="check">«Revisar mi PC»: vuelve a hacer el diagnóstico y lo enseña.</param>
    /// <param name="settings">«Ajustes»: abre la ventana en Ajustes.</param>
    public TrayNotifier(Action open, Action check, Action settings, Action exit, Func<IReadOnlyList<string>> summary)
    {
        _image = CreateIcon();
        var menu = new Forms.ContextMenuStrip();
        var info = new List<Forms.ToolStripItem>();
        var infoSeparator = new Forms.ToolStripSeparator();
        menu.Items.Add(infoSeparator);
        menu.Items.Add("Abrir PCHealth", null, (_, _) => open());
        menu.Items.Add("Revisar mi PC", null, (_, _) => check());
        menu.Items.Add("Ajustes", null, (_, _) => settings());
        menu.Opening += (_, _) =>
        {
            // Las líneas de información van arriba, sin poder pulsarse, y se rehacen con los datos del momento.
            foreach (var item in info) menu.Items.Remove(item);
            info.Clear();
            var lines = summary();
            for (var i = 0; i < lines.Count; i++)
            {
                var item = new Forms.ToolStripMenuItem(lines[i]) { Enabled = false };
                info.Add(item);
                menu.Items.Insert(i, item);
            }
            infoSeparator.Visible = lines.Count > 0;
        };
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Salir", null, (_, _) => exit());
        _icon = new Forms.NotifyIcon { Icon = _image, Text = "PCHealth", ContextMenuStrip = menu, Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) open(); };
        _icon.BalloonTipClicked += (_, _) => open();
    }

    /// <summary>Texto al pasar el ratón (Windows lo corta a 127 caracteres).</summary>
    public void SetStatus(string text) => _icon.Text = text.Length > 127 ? text[..127] : text;

    /// <summary>Notificación de Windows con los avisos nuevos (uno: su título y detalle; varios: la lista).</summary>
    public void Notify(IReadOnlyList<TrendAlert> alerts)
    {
        if (alerts.Count == 0) return;
        var worst = alerts.Max(a => a.Level);
        var (title, text) = alerts.Count == 1
            ? (alerts[0].Title, alerts[0].Detail)
            : ($"PCHealth: {alerts.Count} avisos nuevos", string.Join("\n", alerts.Take(4).Select(a => "• " + a.Title)));
        if (title.Length > 63) title = title[..62] + "…";
        if (text.Length > 255) text = text[..254] + "…";
        _icon.ShowBalloonTip(10_000, title, text, worst == HealthLevel.Bad ? Forms.ToolTipIcon.Error : Forms.ToolTipIcon.Warning);
    }

    /// <summary>Notificación informativa (no un aviso del equipo).</summary>
    public void ShowInfo(string title, string text) => _icon.ShowBalloonTip(8_000, title, text, Forms.ToolTipIcon.Info);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _image.Dispose();
    }

    /// <summary>El mismo logotipo que la barra superior: cuadro azul redondeado con un corazón.</summary>
    private static Icon CreateIcon()
    {
        const int size = 32;
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var path = new GraphicsPath();
            const float r = 14, x = 1, y = 1, w = size - 2;
            path.AddArc(x, y, r, r, 180, 90);
            path.AddArc(x + w - r, y, r, r, 270, 90);
            path.AddArc(x + w - r, y + w - r, r, r, 0, 90);
            path.AddArc(x, y + w - r, r, r, 90, 90);
            path.CloseFigure();
            using var fill = new SolidBrush(Color.FromArgb(0x0D, 0x6B, 0x73));
            g.FillPath(fill, path);

            var family = new InstalledFontCollection().Families
                .FirstOrDefault(f => f.Name is "Segoe Fluent Icons" or "Segoe MDL2 Assets");
            if (family is not null)
            {
                using var font = new Font(family, 18, GraphicsUnit.Pixel);
                using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString("", font, Brushes.White, new RectangleF(0, 1, size, size), format);
            }
        }
        // GetHicon crea un icono que hay que liberar: lo clonamos y soltamos el original.
        var handle = bmp.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(handle).Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);
}
