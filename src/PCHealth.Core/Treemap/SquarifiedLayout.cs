namespace PCHealth.Core.Treemap;

/// <summary>Rectángulo independiente de la tecnología de interfaz.</summary>
public readonly record struct RectD(double X, double Y, double Width, double Height)
{
    public double Area => Width * Height;
    public double Right => X + Width;
    public double Bottom => Y + Height;

    public RectD Deflate(double d)
    {
        var w = Math.Max(0, Width - 2 * d);
        var h = Math.Max(0, Height - 2 * d);
        return new RectD(X + d, Y + d, w, h);
    }

    public bool Contains(double x, double y) => x >= X && x < Right && y >= Y && y < Bottom;
}

/// <summary>
/// Algoritmo "squarified treemap" (Bruls, Huizing y van Wijk, 2000): reparte un rectángulo
/// en trozos de área proporcional al peso, intentando que sean lo más cuadrados posible
/// (los rectángulos alargados son difíciles de comparar a simple vista).
/// </summary>
public static class SquarifiedLayout
{
    /// <param name="weights">Pesos en el orden en que se quieren colocar (idealmente de mayor a menor).</param>
    /// <returns>Un rectángulo por peso, en el mismo orden. Los pesos ≤ 0 reciben un rectángulo vacío.</returns>
    public static RectD[] Layout(IReadOnlyList<double> weights, RectD bounds)
    {
        var result = new RectD[weights.Count];
        var total = 0.0;
        foreach (var w in weights) if (w > 0) total += w;
        if (total <= 0 || bounds.Area <= 0) return result;

        // Pasamos de pesos a áreas en píxeles.
        var scale = bounds.Area / total;
        var indices = Enumerable.Range(0, weights.Count).Where(i => weights[i] > 0).ToArray();
        var areas = indices.Select(i => weights[i] * scale).ToArray();

        var rect = bounds;
        var start = 0;
        while (start < areas.Length)
        {
            var side = Math.Min(rect.Width, rect.Height);
            if (side <= 0) break;

            // Añadimos elementos a la fila mientras la peor proporción mejore.
            var end = start + 1;
            var rowSum = areas[start];
            var worst = Worst(areas, start, end, rowSum, side);
            while (end < areas.Length)
            {
                var candidateSum = rowSum + areas[end];
                var candidateWorst = Worst(areas, start, end + 1, candidateSum, side);
                if (candidateWorst > worst) break;
                rowSum = candidateSum;
                worst = candidateWorst;
                end++;
            }

            rect = PlaceRow(areas, indices, start, end, rowSum, rect, result);
            start = end;
        }
        return result;
    }

    /// <summary>Peor relación de aspecto (≥ 1) de una fila colocada sobre un lado de longitud <paramref name="side"/>.</summary>
    private static double Worst(double[] areas, int start, int end, double sum, double side)
    {
        double max = 0, min = double.MaxValue;
        for (var i = start; i < end; i++)
        {
            if (areas[i] > max) max = areas[i];
            if (areas[i] < min) min = areas[i];
        }
        var s2 = sum * sum;
        var side2 = side * side;
        return Math.Max(side2 * max / s2, s2 / (side2 * min));
    }

    /// <summary>Coloca la fila a lo largo del lado corto y devuelve el rectángulo que queda libre.</summary>
    private static RectD PlaceRow(double[] areas, int[] indices, int start, int end, double rowSum, RectD rect, RectD[] result)
    {
        if (rect.Width >= rect.Height)
        {
            // Columna a la izquierda.
            var colWidth = rowSum / rect.Height;
            var y = rect.Y;
            for (var i = start; i < end; i++)
            {
                var h = i == end - 1 ? rect.Bottom - y : areas[i] / colWidth; // el último absorbe el redondeo
                result[indices[i]] = new RectD(rect.X, y, colWidth, h);
                y += h;
            }
            return new RectD(rect.X + colWidth, rect.Y, Math.Max(0, rect.Width - colWidth), rect.Height);
        }
        else
        {
            // Fila arriba.
            var rowHeight = rowSum / rect.Width;
            var x = rect.X;
            for (var i = start; i < end; i++)
            {
                var w = i == end - 1 ? rect.Right - x : areas[i] / rowHeight;
                result[indices[i]] = new RectD(x, rect.Y, w, rowHeight);
                x += w;
            }
            return new RectD(rect.X, rect.Y + rowHeight, rect.Width, Math.Max(0, rect.Height - rowHeight));
        }
    }
}
