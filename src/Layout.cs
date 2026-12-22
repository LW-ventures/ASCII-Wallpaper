using System.Drawing;
using System.Numerics;

namespace AsciiWallpaper;

/// <summary>
/// Reine Rechnung, ohne Windows-Aufrufe: verteilt eine gemeinsame Bildfläche auf Bildschirme mit
/// unterschiedlicher Pixeldichte, so dass alles in echten Zentimetern zusammenpasst.
/// </summary>
internal static class PhysicalLayout
{
    /// <param name="Dpi">Echte Pixel je Zoll (nicht die Windows-Skalierung).</param>
    /// <param name="ShiftMm">Von Hand verschoben, positiv = der Bildschirm steht tiefer (nur nebeneinander).</param>
    /// <param name="SideMm">Von Hand verschoben, positiv = weiter rechts (nur übereinander).</param>
    public readonly record struct In(Rectangle Px, double Dpi, bool Primary, double ShiftMm, double SideMm = 0);

    /// <summary>
    /// Lage und Gesamtfläche in den Pixeln DIESES Bildschirms. Der Shader rechnet relativ zur Gesamtfläche,
    /// daher passt das Bild zusammen, obwohl jeder Bildschirm andere Zahlen bekommt.
    /// Scale = wie viel mehr Pixel ein Zeichen hier braucht, um gleich groß auszusehen.
    /// </summary>
    public readonly record struct Out(Vector2 Offset, Vector2 Canvas, float Scale);

    const double Same = 0.03;   // Dichten, die sich weniger unterscheiden, gelten als gleich (Messwerte sind gerundet)

    /// <summary>Dichten im Verhältnis zum gröbsten Bildschirm (der hat 1, alle anderen mehr).</summary>
    public static float[] Scales(IReadOnlyList<In> s)
    {
        double min = s.Min(x => x.Dpi);
        return s.Select(x => x.Dpi / min < 1 + Same ? 1f : (float)(x.Dpi / min)).ToArray();
    }

    /// <param name="gap">Rahmenabstand in Pixeln des gröbsten Bildschirms.</param>
    public static Out[] Span(IReadOnlyList<In> s, int gap)
    {
        // Längeneinheit: ein Pixel des gröbsten Bildschirms
        float[] scale = Scales(s);
        double unitsPerMm = s.Min(x => x.Dpi) / 25.4;
        int n = s.Count;
        var x = new double[n]; var y = new double[n];
        var shiftX = new double[n]; var shiftY = new double[n];
        double W(int i) => s[i].Px.Width / (double)scale[i];
        double H(int i) => s[i].Px.Height / (double)scale[i];

        foreach (var (bestA, bestB) in Neighbours(s.Select(i => i.Px).ToList(), s.Select(i => i.Primary).ToList()))
        {
            Rectangle A = s[bestA].Px, B = s[bestB].Px;
            double sa = scale[bestA], sb = scale[bestB];
            if (!Above(A, B))
            {
                x[bestB] = B.Left >= A.Right
                    ? x[bestA] + W(bestA) + gap + (B.Left - A.Right) / sa
                    : x[bestA] - W(bestB) - gap - (A.Left - B.Right) / sa;
                y[bestB] = y[bestA] + Align(A.Top, A.Height, B.Top, B.Height, sa, sb);
            }
            else
            {
                y[bestB] = B.Top >= A.Bottom
                    ? y[bestA] + H(bestA) + gap + (B.Top - A.Bottom) / sa
                    : y[bestA] - H(bestB) - gap - (A.Top - B.Bottom) / sa;
                x[bestB] = x[bestA] + Align(A.Left, A.Width, B.Left, B.Width, sa, sb);
            }
            // Von Hand nur entlang der gemeinsamen Kante schieben; den Abstand quer dazu regelt der Rahmenabstand
            if (Above(A, B)) shiftX[bestB] = s[bestB].SideMm * unitsPerMm;
            else shiftY[bestB] = s[bestB].ShiftMm * unitsPerMm;
        }
        for (int i = 0; i < n; i++) { x[i] += shiftX[i]; y[i] += shiftY[i]; }

        double x0 = x.Min(), y0 = y.Min();
        double cw = Enumerable.Range(0, n).Max(i => x[i] + W(i)) - x0;
        double ch = Enumerable.Range(0, n).Max(i => y[i] + H(i)) - y0;
        var r = new Out[n];
        for (int i = 0; i < n; i++)
            // Lage auf ganze Pixel: sonst liegen die Zeichen zwischen den Pixeln und werden unscharf
            r[i] = new Out(
                new Vector2((float)Math.Round((x[i] - x0) * scale[i]), (float)Math.Round((y[i] - y0) * scale[i])),
                new Vector2((float)(cw * scale[i]), (float)(ch * scale[i])), scale[i]);
        return r;
    }

    /// <summary>Stehen die beiden über-/untereinander (und nicht nebeneinander)?</summary>
    static bool Above(Rectangle a, Rectangle b) => b.Left < a.Right && b.Right > a.Left;

    /// <summary>Vom Hauptbildschirm aus: wer (B) wird an wen (A) gesetzt, längste gemeinsame Kante zuerst.</summary>
    static List<(int A, int B)> Neighbours(IReadOnlyList<Rectangle> px, IReadOnlyList<bool> primary)
    {
        int first = 0;
        for (int i = 0; i < px.Count; i++) if (primary[i]) first = i;
        var placed = new List<int> { first };
        var order = new List<(int, int)>();
        while (placed.Count < px.Count)
        {
            int bestA = -1, bestB = -1; double best = double.MinValue;
            foreach (int a in placed)
                for (int b = 0; b < px.Count; b++)
                {
                    if (placed.Contains(b)) continue;
                    double score = Contact(px[a], px[b]);
                    if (score > best) { best = score; bestA = a; bestB = b; }
                }
            order.Add((bestA, bestB));
            placed.Add(bestB);
        }
        return order;
    }

    /// <summary>Je Bildschirm: steht er über oder unter seinem Nachbarn?</summary>
    public static bool[] Stacked(IReadOnlyList<Rectangle> px, IReadOnlyList<bool> primary)
    {
        var r = new bool[px.Count];
        foreach (var (a, b) in Neighbours(px, primary)) r[b] = Above(px[a], px[b]);
        return r;
    }

    /// <summary>Länge der gemeinsamen Kante; ohne Berührung negativ, je weiter weg desto kleiner.</summary>
    static double Contact(Rectangle a, Rectangle b)
    {
        int ox = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        int oy = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
        if (ox >= 0 && oy >= 0) return Math.Max(ox, oy);
        return Math.Min(ox, 0) + Math.Min(oy, 0);
    }

    /// <summary>
    /// Versatz entlang der gemeinsamen Kante. Windows kennt nur Pixel; übernommen wird, was dort gemeint ist:
    /// oben bündig bleibt oben bündig, unten bündig bleibt unten bündig, dazwischen anteilig.
    /// </summary>
    static double Align(double a, double aLen, double b, double bLen, double sa, double sb)
    {
        if (sa == sb) return (b - a) / sa;
        double room = aLen / sa - bLen / sb, diff = aLen - bLen, tol = 0.02 * aLen;
        if (Math.Abs(diff) > tol)
        {
            double t = (b - a) / diff;
            if (t > -0.02 && t < 1.02) return Math.Clamp(t, 0, 1) * room;
        }
        else if (Math.Abs(b - a) <= tol) return room / 2;   // gleich viele Pixel: keine Aussage, also mittig
        double mid = (Math.Max(a, b) + Math.Min(a + aLen, b + bLen)) / 2;   // sonst: Mitte der gemeinsamen Kante
        return (mid - a) / sa - (mid - b) / sb;
    }
}

/// <summary>
/// Legt das Grundbild eines Motivs auf die Gesamtfläche. Es ist doppelt so breit wie hoch, also zwei Quadrate
/// nebeneinander: links Jet, darunter Straße und Auto, rechts der zweite Jet in der Ferne.
/// </summary>
internal static class PictureLayout
{
    const float Top = 0.0185f;    // so viel fehlt oben normalerweise (nur dunkler Himmel)
    const float Middle = 0.30f;   // Höhe der Jets im Quadrat; bei sehr flachen Flächen bleibt diese Zeile in der Mitte

    /// <returns>links, oben, rechts, unten in Pixeln der Gesamtfläche; das Bild deckt sie immer ganz ab.</returns>
    public static Vector4 Rect(Vector2 canvas, Vector2 screen)
    {
        float w = canvas.X, h = canvas.Y, aspect = w / h;
        bool several = w > screen.X * 1.01f || h > screen.Y * 1.01f;   // Fläche geht über mehrere Bildschirme
        bool wide = aspect >= (several ? 1.5f : 2.6f);                 // breit genug für beide Quadrate
        float side = wide ? Math.Max(w / 2, h) : Math.Max(w, h);
        float x = wide ? 0 : (w - side) * 0.27f;                       // im Hochformat bleibt die Nase des Jets drauf
        float shown = h / side;
        float top = Math.Min(Math.Max(Top, Middle - shown / 2), 1 - shown);
        return new Vector4(x, -top * side, x + 2 * side, (1 - top) * side);
    }
}
