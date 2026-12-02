namespace PCHealth.Cli;

/// <summary>Utilidades de presentación compartidas por todos los comandos.</summary>
internal static class ConsoleUi
{
    public static void Header(string title)
    {
        Console.WriteLine();
        WriteColored($"== {title} ==\n", ConsoleColor.Cyan);
    }

    public static string Bar(double percent, int width = 20)
    {
        var filled = (int)Math.Round(Math.Clamp(percent, 0, 100) / 100 * width);
        return "[" + new string('█', filled) + new string('░', width - filled) + "]";
    }

    public static void WriteColored(string text, ConsoleColor color)
    {
        var previous = Console.ForegroundColor;
        Console.ForegroundColor = color;
        Console.Write(text);
        Console.ForegroundColor = previous;
    }

    /// <summary>Recorta un texto por el centro para que quepa en una columna.</summary>
    public static string Ellipsis(string text, int max)
        => text.Length <= max ? text : text[..(max / 2 - 1)] + "…" + text[^(max - max / 2)..];
}
