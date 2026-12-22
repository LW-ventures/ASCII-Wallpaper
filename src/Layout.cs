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
    /// <param name="ShiftMm">Von Hand verschoben, positiv = der Bildschirm steht tiefer.</param>
    public readonly record struct In(Rectangle Px, double Dpi, bool Primary, double ShiftMm);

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
        double W(int i) => s[i].Px.Width / (double)scale[i];
        double H(int i) => s[i].Px.Height / (double)scale[i];

        // Vom Hauptbildschirm aus jeden Nachbarn an seine Kante setzen (längste gemeinsame Kante zuerst)
        int first = 0;
        for (int i = 0; i < n; i++) if (s[i].Primary) first = i;
        var placed = new List<int> { first };
        while (placed.Count < n)
        {
            int bestA = -1, bestB = -1; double best = double.MinValue;
            foreach (int a in placed)
                for (int b = 0; b < n; b++)
                {
                    if (placed.Contains(b)) continue;
                    double score = Contact(s[a].Px, s[b].Px);
                    if (score > best) { best = score; bestA = a; bestB = b; }
                }
            Rectangle A = s[bestA].Px, B = s[bestB].Px;
            double sa = scale[bestA], sb = scale[bestB];
            if (B.Left >= A.Right || B.Right <= A.Left)
            {
                x[bestB] = B.Left >= A.Right
                    ? x[bestA] + W(bestA) + gap + (B.Left - A.Right) / sa
                    : x[bestA] - W(bestB) - gap - (A.Left - B.Right) / sa;
                y[bestB] = y[bestA] + Align(A.Top, A.Height, B.Top, B.Height, sa, sb);
            }
            else
            {
                y[bestB] = B.Top >= A.Bottom
                    ? y[bestA] + H(bestA) + (B.Top - A.Bottom) / sa
                    : y[bestA] - H(bestB) - (A.Top - B.Bottom) / sa;
                x[bestB] = x[bestA] + Align(A.Left, A.Width, B.Left, B.Width, sa, sb);
            }
            placed.Add(bestB);
        }
        for (int i = 0; i < n; i++) if (i != first) y[i] += s[i].ShiftMm * unitsPerMm;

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
