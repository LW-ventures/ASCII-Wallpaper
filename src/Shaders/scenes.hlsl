// ASCII-Hintergrund – Szenen-Shader
//
// Zwei Durchgänge:
//   PSScene  rechnet pro Zeichenzelle Licht-Farbe (rgb) und Zeichen-Nummer (a)
//   PSGlyph  setzt für jedes Pixel das Zeichen aus dem Schrift-Atlas ein und legt
//            ein weiches Leuchten (aus verkleinerten Stufen des Gitters) darunter.
// Vorangestellt werden: #define SCENE n und je Zeichensatz #define RAMPk float2(start, anzahl).

cbuffer Params : register(b0)
{
    float2 WinSize;      // Größe dieses Fensters in Pixeln
    float2 WinOffset;    // Lage des Fensters in der Gesamtfläche
    float2 CanvasSize;   // Gesamtfläche (bei "Spannen" beide Bildschirme)
    float2 CellSize;     // Größe einer Zeichenzelle in Pixeln
    float2 FirstCell;    // erste Zelle, die dieses Fenster berührt
    float2 GridSize;     // Anzahl Zellen dieses Fensters
    float  Time;         // Sekunden (mit Tempo verrechnet)
    float  Brightness;
    float  Glow;
    float  Seed;
    float2 VideoSize;    // Größe des Videobilds (0 = kein Video)
    float  VideoShore;   // wo im Video die Brandung liegt (Anteil der Breite)
    float  VideoMag;     // Vergrößerung
    float  VideoFrame;   // aktuelle Bildnummer im Video (gebrochen)
    float  VideoFrames;  // Anzahl Bilder
    float2 VideoVel;     // Wellenlauf draußen (Videopixel je Bild)
    float  Bloom;        // zusätzlicher Schein nur um sehr helle Stellen (0 = aus)
    float3 Pad;
    float4 Dock;         // Steg (nur Koi-Teich)
    float4 Jet;          // Afterburner: Bildschirm mit dem Jet (links, oben, rechts, unten in Pixeln der Gesamtfläche)
    float4 Ground;       // Afterburner: Bildschirm darunter mit Straße und Auto (0 = keiner)
};

Texture2D<float>  Atlas : register(t0);
Texture2D<float4> Grid  : register(t1);
SamplerState      Lin   : register(s0);

static const float PI = 3.14159265;
#define BLOOM_FROM 0.38

float4 VS(uint id : SV_VertexID) : SV_Position
{
    float2 uv = float2((id << 1) & 2, id & 2);
    return float4(uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
}

// ---------------------------------------------------------------- Werkzeuge

float hash12(float2 p)
{
    float3 p3 = frac(float3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return frac((p3.x + p3.y) * p3.z);
}

float vnoise(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);
    float2 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    float a = hash12(i);
    float b = hash12(i + float2(1.0, 0.0));
    float c = hash12(i + float2(0.0, 1.0));
    float d = hash12(i + float2(1.0, 1.0));
    return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
}

static const float2x2 OCT = float2x2(1.6, 1.2, -1.2, 1.6);

float fbm(float2 p)
{
    float v = 0.0, a = 0.5;
    [unroll] for (int i = 0; i < 5; i++) { v += a * vnoise(p); p = mul(OCT, p); a *= 0.5; }
    return v / 0.97;
}

float fbm3(float2 p)
{
    float v = 0.0, a = 0.5;
    [unroll] for (int i = 0; i < 3; i++) { v += a * vnoise(p); p = mul(OCT, p); a *= 0.5; }
    return v / 0.875;
}

float2x2 rot(float a)
{
    float c = cos(a), s = sin(a);
    return float2x2(c, -s, s, c);
}

// Zeichen aus einem Zeichensatz wählen: v in (0..1] -> dünnes .. dichtes Zeichen
float pick(float2 ramp, float v)
{
    return ramp.x + min(ramp.y - 1.0, floor(saturate(v) * ramp.y));
}

// Einfacher Fall: Dichte v bestimmt Zeichen und Helligkeit; darunter nur Dunst fürs Leuchten
void shade(float v, float3 hue, float2 ramp, float jitter, out float3 col, out float glyph)
{
    if (v < 0.06) { col = hue * v * 0.45; glyph = 0.0; return; }
    glyph = pick(ramp, v + jitter);
    col = hue * (0.30 + 0.95 * v);
}

// ---------------------------------------------------------------- 0: Brandung (aus dem Strandvideo)
// RAMP0 Wasser, RAMP1 Schaum, RAMP2 Sand, RAMP3 Funkeln
//
// Das Video zeigt den Strand von oben: links Sand, rechts Meer, die Küste läuft senkrecht.
// Es wird so gedreht, dass die Küste diagonal von unten links nach oben rechts über die
// ganze Fläche läuft (Meer oben links, Sand unten rechts) – wie im Vorbild.
//
// Das ganze Video liegt als Bilderstapel vor. Damit lässt es sich ohne Spiegelung erweitern:
//  - Hinter dem rechten Videorand (weiter draußen auf dem Meer) steht, was in einigen Sekunden
//    am Rand ankommt. Die Wellen laufen so von hinten heran und werden dabei heller.
//  - Entlang der Küste folgen Abschnitte desselben Videos mit Zeitversatz aufeinander; wo sie
//    sich überlappen, werden sie so gemischt, dass die Kontraste erhalten bleiben.

#if SCENE == 0
Texture2DArray<float>  VideoY  : register(t2);   // Helligkeit, ein Bild je Ebene
Texture2DArray<float2> VideoUV : register(t3);   // Farbe (halbe Größe)

// Video-Farbraum BT.709, eingeschränkter Wertebereich
float3 Nv12ToRgb(float y, float2 uv)
{
    y = (y - 16.0 / 255.0) * (255.0 / 219.0);
    uv = (uv - 128.0 / 255.0) * (255.0 / 224.0);
    return saturate(float3(y + 1.5748 * uv.y, y - 0.1873 * uv.x - 0.4681 * uv.y, y + 1.8556 * uv.x));
}

#define LO          0.25    // Helligkeit, ab der überhaupt etwas zu sehen ist
#define HI          0.92    // Helligkeit, ab der alles weiß ist
#define LC          1.00    // Kantenschärfe (Detail im Schaum)
#define F0          0.58    // ab hier Schaum
#define F1          1.05
#define SAND_GAIN   1.70
#define WATER_GAIN  1.00
#define WATER_GAMMA 1.20

#define EDGE        0.90    // ab hier (Anteil der Videobreite) wird das Meer aus der Zukunft fortgesetzt
#define EDGE_BAND   0.08    // Übergang zwischen Video und Fortsetzung
#define SEA_FADE    1.40    // wie schnell das Meer nach hinten dunkler wird
#define SEA_SOFT    1.20    // wie weich die Wellen weit draußen werden (Stufen)
#define SEA_BASE    0.85    // Grundton des offenen Meers (Anteil des mittleren Randtons)
#define SEA_AMP     1.60    // Stärke der heranlaufenden Wellen
#define SEA_RES_FALL 0.30   // wie schnell die Wellen aus dem Video nach hinten schwächer werden (Videobreiten)
#define SEA_HP      12.0    // Bilder: was länger als etwa doppelt so lange stillsteht, zählt nicht als Welle
#define SWELL_LEN   46.0    // Abstand der Wellenkämme draußen (Videopixel)
#define SWELL_AMP   0.85    // Helligkeit der Kämme
#define TILE_OVER   0.28    // Überlappung der Abschnitte entlang der Küste (Anteil der Videohöhe)
#define SAND_M0     0.10    // Sandanteil im Mittelbild: darunter Brandungszone
#define SAND_M1     0.24
#define SAND_DT     8.0     // Blick zurück: Schrittweite in Bildern (0,27 s)
#define SAND_STEPS  20      // ... Anzahl Schritte (zusammen ca. 5 s)
#define SAND_T      5.0     // Sekunden, bis der Sand nach der Welle wieder ganz hell ist
#define SAND_WET    0.18    // Helligkeit direkt nach der Welle (Anteil von trocken)
#define TILE_SHIFT  263.0   // Zeitversatz zwischen zwei Abschnitten (Bilder)

float WrapFrame(float f) { return f - VideoFrames * floor(f / VideoFrames); }

// Ein Videobild zur (gebrochenen) Bildnummer f, zwischen Nachbarbildern gemischt
float3 FrameRGB(float2 uv, float f, float lod)
{
    f = WrapFrame(f);
    float f0 = floor(f), a = saturate(f - f0);
    // Rundung kann genau VideoFrames ergeben – das wäre schon das Mittelbild hinter dem letzten Bild
    if (f0 >= VideoFrames) f0 -= VideoFrames;
    if (f0 < 0.0) f0 += VideoFrames;
    float f1 = f0 + 1.0;
    if (f1 >= VideoFrames) f1 -= VideoFrames;
    float lc = max(lod - 1.0, 0.0);
    float  y = lerp(VideoY.SampleLevel(Lin, float3(uv, f0), lod), VideoY.SampleLevel(Lin, float3(uv, f1), lod), a);
    float2 c = lerp(VideoUV.SampleLevel(Lin, float3(uv, f0), lc), VideoUV.SampleLevel(Lin, float3(uv, f1), lc), a);
    return Nv12ToRgb(y, c);
}

// Mittelbild (letzte Ebene des Stapels): das Feststehende im Video
float3 MeanRGB(float2 uv, float lod)
{
    return Nv12ToRgb(VideoY.SampleLevel(Lin, float3(uv, VideoFrames), lod),
                     VideoUV.SampleLevel(Lin, float3(uv, VideoFrames), max(lod - 1.0, 0.0)));
}

// Ein Abschnitt: x, y in Videopixeln (y innerhalb des Abschnitts), f Bildnummer.
// Liefert scharfe Farbe c und weiche Farbe cb (für den örtlichen Kontrast).
void TileRGB(float x, float y, float f, float lod, out float3 c, out float3 cb)
{
    float W = VideoSize.x, H = VideoSize.y;
    float xe = EDGE * W;
    c = 0.0; cb = 0.0;
    float w = smoothstep(xe, xe + EDGE_BAND * W, x);
    if (w < 1.0)
    {
        float2 uv = float2(x / W, y / H);
        c  = FrameRGB(uv, f, lod);
        cb = FrameRGB(uv, f, lod + 2.0);
    }
    if (w > 0.0)
    {
        // was hier ist, kommt nach dt Bildern am Rand xe an
        float d  = x - xe;
        float dt = d / max(-VideoVel.x, 0.05);
        float2 uv = float2(xe / W, (y + VideoVel.y * dt) / H);
        float soft = SEA_SOFT * saturate(d / (0.7 * W));
        float3 e  = FrameRGB(uv, f + dt, lod + soft);
        float3 eb = FrameRGB(uv, f + dt, lod + soft + 2.0);
        // Nur das Bewegte mitnehmen: was am Rand länger stillsteht, würde sonst als Strich quer
        // zur Küste nach draußen gezogen. Abgezogen wird der Mittelwert kurz davor und danach.
        float3 m  = 0.5 * (FrameRGB(uv, f + dt - SEA_HP, lod + soft)       + FrameRGB(uv, f + dt + SEA_HP, lod + soft));
        float3 mb = 0.5 * (FrameRGB(uv, f + dt - SEA_HP, lod + soft + 2.0) + FrameRGB(uv, f + dt + SEA_HP, lod + soft + 2.0));
        float3 base = MeanRGB(float2(0.95, uv.y), 3.0) * SEA_BASE;   // ruhiger Grundton des Meers
        float g = saturate(d / (0.12 * W));
        float amp = lerp(1.0, SEA_AMP, g) * exp(-d / (SEA_RES_FALL * W));   // weit draußen noch kein Schaum
        e  = lerp(m,  base, g) + (e  - m)  * amp;
        eb = lerp(mb, base, g) + (eb - mb) * amp;
        c  = lerp(c, e, w);
        cb = lerp(cb, eb, w);
    }
}

// Ganze Fläche: Abschnitte entlang der Küste aneinandergereiht, an den Nahtstellen gemischt
static float gDf = 0.0;                    // Zeitversatz in Bildern (für den Blick zurück)
void VideoAt(float2 v, float lod, out float3 c, out float3 cb)
{
    float H = VideoSize.y;
    float P = 1.0 - TILE_OVER;
    float yu = v.y / H;
    float k  = floor(yu / P);
    float l  = yu - k * P;                      // Lage im Abschnitt k (0..P)
    float f  = VideoFrame + gDf + k * TILE_SHIFT;
    float3 c1, cb1;
    TileRGB(v.x, l * H, f, lod, c1, cb1);
    float w1 = smoothstep(0.0, TILE_OVER, l);
    if (w1 >= 1.0) { c = c1; cb = cb1; return; }

    float3 c0, cb0;                             // derselbe Punkt im vorigen Abschnitt (dessen unteres Ende)
    TileRGB(v.x, (l + P) * H, f - TILE_SHIFT, lod, c0, cb0);
    float w0 = 1.0 - w1;
    cb = w0 * cb0 + w1 * cb1;
    // Abweichungen vom weichen Mittel so mischen, dass sie nicht flauer werden
    c  = cb + (w0 * (c0 - cb0) + w1 * (c1 - cb1)) * rsqrt(w0 * w0 + w1 * w1);
}

// Mittelbild an derselben Stelle wie VideoAt (gleiche Abschnitte): zeigt, was dort meistens ist
float3 MeanAt(float2 v, float lod)
{
    float H = VideoSize.y, W = VideoSize.x;
    float P = 1.0 - TILE_OVER;
    float yu = v.y / H;
    float l  = yu - floor(yu / P) * P;
    float x  = min(v.x, EDGE * W) / W;
    float w1 = smoothstep(0.0, TILE_OVER, l);
    float3 m = MeanRGB(float2(x, l), lod) * w1;
    if (w1 < 1.0) m += MeanRGB(float2(x, l + P), lod) * (1.0 - w1);
    return m;
}

// Dünung auf dem offenen Meer: Kämme parallel zur Küste, die mit dem Wellentempo heranlaufen,
// unterwegs in Stücke brechen und mit der Nähe zur Küste kräftiger werden.
// d = Abstand hinter dem Videorand, a = Lage entlang der Küste (beides Videopixel).
float Swell(float d, float a)
{
    float W = VideoSize.x;
    float run = d + max(-VideoVel.x, 0.05) * Time * 30.0;   // mit den Wellen mitlaufende Koordinate
    float bend = (fbm3(float2(a / 260.0, run / 300.0)) - 0.5) * 0.9;    // sanft gebogen, kaum gekippt
    float ph = run / SWELL_LEN + bend;
    float fr = frac(ph);
    // steile Vorderseite zur Küste hin, flacher Rücken
    float crest = smoothstep(0.0, 0.07, fr) * (1.0 - smoothstep(0.07, 0.36, fr));
    crest = crest * crest;
    crest *= 0.45 + 0.55 * fbm3(float2(a / 32.0, run / 40.0));   // unruhig entlang des Kamms
    // Kämme in Stücke teilen; die Stücke wandern mit
    float seg = smoothstep(0.32, 0.60, fbm3(float2(a / 130.0 + floor(ph) * 7.13, run / 260.0)));
    // hinten schwach, vorne kräftig; kurz vor dem Rand übernimmt das Video
    float near = 1.0 - smoothstep(0.05 * W, 0.95 * W, d);
    float join = smoothstep(0.02 * W, 0.16 * W, d);
    return crest * seg * (0.25 + 0.75 * near * near) * join;
}

void Scene(float2 p, float2 cell, out float3 col, out float glyph)
{
    col = 0.0;
    glyph = 0.0;
    if (VideoSize.x < 1.0) return;

    float2 C = CanvasSize;
    // Küste steil durch die Mitte: je breiter die Fläche, desto flacher (Breitbild ~30°, Hochformat ~75°)
    float ang = atan2(2.0, C.x / C.y);
    float2 s = float2(cos(ang), -sin(ang));        // entlang der Küste (nach oben rechts)
    float2 n = float2(-sin(ang), -cos(ang));       // zum Meer (nach oben links)
    float shoreLen = min(C.x / cos(ang), C.y / sin(ang));
    float zoom = VideoSize.y / shoreLen / max(VideoMag, 0.1);   // Videopixel je Bildschirmpixel

    float2 q = p * C.y - 0.5 * C;
    float2 v = float2(VideoShore * VideoSize.x + dot(q, n) * zoom, 0.5 * VideoSize.y - dot(q, s) * zoom);
    float lod = log2(max(sqrt(CellSize.x * CellSize.y) * zoom, 1.0));

    float3 c, cb;
    VideoAt(v, lod, c, cb);

    float xs = v.x / VideoSize.x;                  // 0 = landeinwärts, 1 = Videorand, darüber offenes Meer
    if (xs > EDGE)
    {
        float3 sw = Swell((xs - EDGE) * VideoSize.x, v.y) * SWELL_AMP * float3(0.30, 0.85, 0.85);
        c  += sw;
        cb += sw * 0.6;          // Dünung soll Wasser bleiben, nicht über den Kontrast zu Schaum werden
    }
    // draußen nach hinten immer dunkler – die Wellen werden heller, je näher sie kommen
    float far = exp(-max(xs - EDGE, 0.0) * SEA_FADE);
    c  *= far;
    cb *= far;

    float L  = dot(c,  float3(0.30, 0.59, 0.11));
    float Lb = dot(cb, float3(0.30, 0.59, 0.11));
    float nL = saturate((L - LO) / (HI - LO) + LC * (L - Lb));
    float warm = (c.r - c.b) / (L + 0.12);          // +0.12: dunkle Stellen nicht wegen eines Farbstichs zu Sand machen

    float mask = smoothstep(0.12, 0.42, xs) * (1.0 - smoothstep(1.45, 2.10, xs));

    float h1 = hash12(cell + Seed * 17.0);
    float h2 = hash12(cell * 1.37 + 5.1);

    float foam = smoothstep(F0, F1, nL) * (1.0 - smoothstep(0.25, 0.6, warm));
    // Sand nur dort, wo im Mittel über das ganze Video auch Sand liegt. In der Brandungszone (im Mittel
    // oft Schaum) ist ein brauner Fleck nur dünnes Wasser über dem Grund, das zählt als Wasser.
    float3 mc = MeanAt(v, lod + 1.0);
    float mL = dot(mc, float3(0.30, 0.59, 0.11));
    float mWarm = (mc.r - mc.b) / (mL + 0.12);
    float dry = smoothstep(SAND_M0, SAND_M1, mWarm);
    // Wo im Mittel Strand liegt, bleibt auch nasser Sand Sand: nach dem Zurückziehen der Welle wird er nur dunkler
    // und trocknet langsam wieder auf, statt in Schwarz zu kippen. Bläuliches (echtes Wasser) bleibt Wasser.
    float sandCol = smoothstep(-0.10, 0.12, warm);
    // Wie lange ist die Welle schon weg? Im Video zurückschauen, bis dort zuletzt Wasser oder Schaum war.
    float dryT = 1.0;
    float landw = dry * (1.0 - smoothstep(0.80, 0.95, xs));
    if (landw > 0.3 && foam < 0.5)
    {
        float since = SAND_T;
        bool hit = false;
        [loop] for (int i = 1; i <= SAND_STEPS; i++)
        {
            if (hit) break;
            gDf = -SAND_DT * i;
            float3 cc, cbb;
            VideoAt(v, lod + 1.0, cc, cbb);
            float Lc = dot(cc, float3(0.30, 0.59, 0.11));
            float wc = (cc.r - cc.b) / (Lc + 0.12);
            float covered = max(smoothstep(0.62, 0.80, Lc), 1.0 - smoothstep(-0.10, -0.02, wc));
            if (covered > 0.5) { since = i * SAND_DT / 30.0; hit = true; }
        }
        gDf = 0.0;
        dryT = saturate(since / SAND_T);
    }
    float nLd = max(nL, saturate((mL - LO) / (HI - LO)));      // trockener Sand hat die Helligkeit des Mittelbilds
    float wetF = lerp(SAND_WET, 1.0, dryT * dryT * (3.0 - 2.0 * dryT));
    float sand = sandCol * (1.0 - foam) * dry * (1.0 - smoothstep(0.80, 0.95, xs));

    if (foam > 0.08)
    {
        // Schaum: weiß, an den Rändern türkis; Zeichen von dünn bis dicht
        glyph = pick(RAMP1, foam + (h1 - 0.5) * 0.30);
        float t = smoothstep(0.25, 0.8, foam);
        col = lerp(float3(0.30, 0.78, 0.76), float3(0.90, 1.00, 0.98), t) * (0.45 + 0.75 * foam) * mask;
    }
    else if (sand > 0.35)
    {
        // Sand: dichtes Feld aus Pünktchen, viele warme Funkel
        float l = (0.30 + 0.95 * nLd) * SAND_GAIN * mask * wetF * smoothstep(0.35, 0.75, sand);
        if (h2 > 0.90)
        {
            float tw = 0.70 + 0.30 * sin(Time * (0.8 + 2.0 * h1) + h2 * 50.0);
            float3 sc = h1 < 0.45 ? float3(1.00, 0.62, 0.26) : (h1 < 0.8 ? float3(1.00, 0.84, 0.45) : float3(1.00, 0.95, 0.82));
            glyph = pick(RAMP3, frac(h1 * 7.3));
            col = sc * min(l * 1.5, 1.0) * tw;
        }
        else
        {
            glyph = pick(RAMP2, h1);
            col = float3(0.62, 0.50, 0.38) * l * 0.85;
        }
    }
    else
    {
        // Wasser: türkise Striche, wo es heller ist; sonst schwarz
        float l = pow(saturate(nL * 1.25 - 0.04), WATER_GAMMA) * WATER_GAIN * mask;
        l *= 0.75 + 0.5 * h2;
        if (l > 0.10)
        {
            float t = smoothstep(0.1, 0.6, l);
            glyph = pick(RAMP0, l * 1.6 + (h1 - 0.5) * 0.3);
            col = lerp(float3(0.14, 0.34, 0.62), float3(0.26, 0.80, 0.78), t) * (0.30 + 0.85 * l);
        }
    }
}
#endif

// ---------------------------------------------------------------- 3: Koi-Teich (Grundgerüst, ohne Video)
// RAMP0 Wasser, RAMP1 feste Dinge (Fische, Blätter, Blüten), RAMP2 Funkeln
// Alles wird in "Teich-Einheiten" gerechnet: die Höhe des Bildes sind POND_H Einheiten.

#if SCENE == 3
// RAMP0 Wasser (Striche -> Punkte), RAMP1 Fische/Blüten (Punkte), RAMP2 Blätter (Quadrate), RAMP3 Funkeln
#define POND_H   7.0
#define N_KOI    10
#define KOI_SEG  10
#define KOI_DT   0.24
#define PAD_CELL 1.35

// feste Runde: verbeulte Ellipse, jeder Fisch mit eigener Bahn, eigenem Tempo und eigener Richtung
float2 KoiPos(int i, float tt, float ww)
{
    float fi = (float)i;
    float2 c = float2(ww * (0.12 + 0.76 * hash12(float2(fi, 1.3))), POND_H * (0.25 + 0.5 * hash12(float2(fi, 2.7))));
    float2 r = float2(1.4 + 2.2 * hash12(float2(fi, 3.9)), 1.0 + 1.6 * hash12(float2(fi, 5.1)));
    float dir = hash12(float2(fi, 7.7)) < 0.5 ? -1.0 : 1.0;
    tt += 0.5 * sin(tt * 0.32 + fi * 1.7);   // mal schneller, mal gleitend statt Fließband-Tempo
    float spd = (0.9 + 0.55 * hash12(float2(fi, 6.2))) * (i >= 8 ? 0.8 : 1.0);   // zügiger als vorher
    float a = dir * tt * spd / length(r) + 6.28 * hash12(float2(fi, 8.8));
    float wob = 1.0 + 0.06 * sin(2.0 * a + fi);   // Bahn bleibt überall gleich herum gekrümmt
    return c + float2(cos(a) * r.x, sin(a) * r.y) * wob;
}

// Größe: 8 große, die letzten zwei klein
float KoiScale(int i) { return i >= 8 ? 0.5 : 0.9 + 0.25 * hash12(float2(i, 4.4)); }

// Zeit pro Segment so, dass der Körper immer gleich lang bleibt, egal wie schnell der Fisch gerade ist
float KoiSegDt(int i, float ww)
{
    float v = length(KoiPos(i, Time, ww) - KoiPos(i, Time - 0.1, ww)) / 0.1;
    return KoiScale(i) * 1.8 / KOI_SEG / max(v, 0.2);
}

float2 KoiPt(int i, int k, float ww, float sdt)
{
    float a = Time - k * sdt;
    float2 pa = KoiPos(i, a, ww);
    float2 pb = KoiPos(i, a - sdt, ww);
    float2 dir = normalize(pa - pb + 1e-4);
    // Schwimmschlag: Schwanz schlägt gleichmäßig nach links UND rechts, der Kopf pendelt leicht gegen
    // (Rückstoß). Die Welle läuft nur wenig verzögert nach hinten, damit der Körper ein C bleibt und kein S wird.
    float sk = k / (float)KOI_SEG;
    // Messwerte echter Fische (Karpfen-Typ): Ausschlag A(s) = 0.02 - 0.0825 s + 0.1625 s² Körperlängen,
    // Wellenlänge etwa eine Körperlänge, Schwanzschlag gut 1 pro Sekunde. Vorne fast still, hinten bis 0,1 L je Seite.
    float L = 1.8 * KoiScale(i);
    float A = 0.02 - 0.0825 * sk + 0.1625 * sk * sk;
    float fq = 6.28 * (0.42 + 0.18 * hash12(float2(i, 9.4))) * (i >= 8 ? 1.25 : 1.0);   // ruhiger Schlag, etwa alle 2 s
    float sway = L * A * sin(6.2832 * sk - Time * fq + i * 2.1);
    return pa + float2(-dir.y, dir.x) * sway;
}


float KoiRadius(float s)
{
    // runder Kopf, breiteste Stelle bei 30 %, schlanker Schwanzstiel
    float head = sqrt(saturate(s / 0.18));
    float taper = 1.0 - smoothstep(0.35, 1.0, s) * 0.62;   // hinten nicht so spitz
    return 0.18 * head * taper + 0.012;
}

float3 KoiColor(int i, float s, float lateral)
{
    float fi = (float)i;
    int kind = i % 6;
    float3 orange = float3(1.00, 0.45, 0.10), white = float3(1.0, 0.95, 0.88), gold = float3(1.00, 0.78, 0.22);
    float3 red = float3(0.92, 0.22, 0.10), black = float3(0.12, 0.10, 0.10);
    float n = fbm3(float2(s * 6.0 + fi * 9.0, lateral * 8.0 + fi * 3.0));
    float3 c;
    if (kind == 0)      c = orange;
    else if (kind == 1) c = lerp(white, orange, smoothstep(0.45, 0.58, n));
    else if (kind == 2) c = lerp(white, red, smoothstep(0.50, 0.60, n));
    else if (kind == 3) c = gold;
    else if (kind == 4) c = lerp(orange, black, smoothstep(0.60, 0.68, n));
    else                c = lerp(white, orange, smoothstep(0.62, 0.70, n));
    return lerp(c, c * 0.7 + 0.15, smoothstep(0.82, 1.0, s));   // Flossen blasser
}

void Scene(float2 p, float2 cell, out float3 col, out float glyph)
{
    float ww = POND_H * CanvasSize.x / CanvasSize.y;
    float2 w = p * POND_H;
    float2 flow = float2(Time * 0.055, Time * 0.033);   // Wasser bewegt sich schneller

    // --- Wasser: helles Türkis-Grün, fließende Lichtflecken
    float depth = fbm3(w * 0.25 + 7.0);
    float flowN = fbm3(w * 0.8 + flow + fbm3(w * 1.2 - flow) * 1.5);
    float3 water = lerp(float3(0.06, 0.34, 0.30), float3(0.16, 0.62, 0.48), depth) * (0.65 + 0.6 * flowN);
    float net = 1.0 - abs(2.0 * fbm3(w * 1.4 + float2(Time * 0.13, -Time * 0.09)) - 1.0);
    net = pow(saturate(net), 6.0) * (0.4 + 0.6 * fbm3(w * 0.5 + 3.0));
    water += net * float3(0.35, 0.85, 0.65) * 0.65;
    // ein, zwei helle Spiegelungen und dunkle Tiefen
    float refl = smoothstep(0.72, 0.86, fbm3(w * 0.18 + float2(Time * 0.01, 4.0)));
    float hole = smoothstep(0.70, 0.84, fbm3(w * 0.16 + 21.0));
    water = lerp(water, water * 0.6, hole * 0.5);
    water = lerp(water, float3(0.75, 1.0, 0.92), refl * (0.5 + 0.5 * flowN) * 0.8);
    float3 c = water;
    int kindOf = 0;   // 0 Wasser, 1 Fisch/Blüte, 2 Blatt

    // --- Kois: Fisch 0 schwimmt am tiefsten, die folgenden jeweils darüber
    [loop] for (int i = 0; i < N_KOI; i++)
    {
        float dep = (float)(N_KOI - 1 - i) / (N_KOI - 1);
        float sc = KoiScale(i), sdt = KoiSegDt(i, ww);
        float2 prev = KoiPt(i, 0, ww, sdt);
        float best = 9.0, bestS = 0.0;
        [loop] for (int k = 1; k <= KOI_SEG; k++)
        {
            float2 cur = KoiPt(i, k, ww, sdt);
            float2 pa = w - prev, ba = cur - prev;
            float hh = saturate(dot(pa, ba) / max(dot(ba, ba), 1e-5));
            float s0 = (k - 1) / (float)KOI_SEG, s1 = k / (float)KOI_SEG;
            float dd = length(pa - ba * hh) - lerp(KoiRadius(s0), KoiRadius(s1), hh) * sc;
            if (dd < best) { best = dd; bestS = lerp(s0, s1, hh); }
            prev = cur;
        }
        // Flossen im Körper-Koordinatensystem: Brustflossen hinter dem Kopf, gegabelte Schwanzflosse
        float2 hA = KoiPt(i, 1, ww, sdt), hB = KoiPt(i, 3, ww, sdt);
        float2 fd = normalize(hA - hB + 1e-4), fn = float2(-fd.y, fd.x);
        float fin = 9.0;
        [unroll] for (int sd = -1; sd <= 1; sd += 2)
        {
            float flap = 0.75 + 0.25 * sin(Time * 3.0 + i + sd);
            float2 q = w - (hA + (fn * sd * 0.20 - fd * 0.06) * sc);
            float2 lq = float2(dot(q, -fd * 0.8 + fn * sd * 0.6 * flap), dot(q, fn * 0.8 + fd * 0.6 * sd));
            fin = min(fin, length(lq / (float2(0.22, 0.09) * sc)) - 1.0);
        }
        float2 tA = KoiPt(i, KOI_SEG, ww, sdt), tB = KoiPt(i, KOI_SEG - 1, ww, sdt);   // Flosse folgt der Neigung am Schwanzende
        float2 td = normalize(tA - tB + 1e-4), tn = float2(-td.y, td.x);
        float2 tq = float2(dot(w - tA, td), dot(w - tA, tn)) / sc;
        float spread = 0.05 + tq.x * 0.75;
        float tailF = max(max(abs(tq.y) - spread, -tq.x - 0.03), tq.x - 0.36 + 0.5 * (spread - abs(tq.y)) * 0.6);
        fin = min(fin, tailF / 0.08);
        float finCov = smoothstep(0.1, -0.1, fin) * (best > 0.0 ? 1.0 : 0.0);
        c *= 1.0 - (0.14 - 0.08 * dep) * smoothstep(0.4 * sc, 0.0, best - 0.15 * sc);   // Schatten
        if (finCov > 0.0)
        {
            float3 fc = lerp(KoiColor(i, 0.5, 0.0), float3(1.0, 0.95, 0.85), 0.45);
            fc = lerp(fc, water * 1.1, dep * 0.55);
            c = lerp(c, fc, finCov * 0.65);                    // halb durchsichtig
            kindOf = 1;
        }
        float cov = smoothstep(0.02, -0.02, best);
        if (cov > 0.0)
        {
            float3 kc = KoiColor(i, bestS, best) * (0.60 + 0.55 * smoothstep(0.0, -0.12 * sc, best));
            kc = lerp(kc, kc * 1.25 + 0.06, smoothstep(0.06 * sc, -0.15 * sc, best) * 0.5);   // Glanz auf dem Rücken
            kc = lerp(kc, water * 1.1, dep * 0.55);            // tiefe Fische verschwimmen im Wasser
            c = lerp(c, kc, cov);
            kindOf = 1;
        }
    }

    // --- Seerosenblätter (dicht, in Inseln) und Blüten pink/weiß
    float2 g = floor(w / PAD_CELL);
    [loop] for (int dy = -1; dy <= 1; dy++)
    [loop] for (int dx = -1; dx <= 1; dx++)
    {
        float2 id = g + float2(dx, dy);
        float h1 = hash12(id + 3.1), h2 = hash12(id + 17.3), h3 = hash12(id + 29.9), h4 = hash12(id + 41.7), h5 = hash12(id + 53.3);
        float cluster = fbm3(id * 0.35 + 11.0);
        float2 cpos = (id + 0.5) * PAD_CELL;
        cluster += 0.45 * smoothstep(ww - 4.0, ww - 1.5, cpos.x) * smoothstep(POND_H - 3.0, POND_H - 1.0, cpos.y);   // Ecke unten rechts bewachsen
        if (h4 > cluster * 2.9 - 1.35) continue;
        float2 ctr = (id + 0.2 + 0.6 * float2(h1, h2)) * PAD_CELL + float2(sin(Time * 0.10 + h1 * 6.28), cos(Time * 0.08 + h2 * 6.28)) * 0.10;
        float r = 0.42 + 0.36 * h3;
        float2 d = w - ctr;
        float dist = length(d);
        float sh = length(w - (ctr + float2(0.10, -0.12)));
        if (dist > r) c = lerp(c, c * float3(0.70, 0.82, 0.80), smoothstep(r * 1.08, r * 0.88, sh));
        float ang = atan2(d.y, d.x);
        float a0 = h5 * 6.28 + Time * 0.015;
        float da = abs(frac((ang - a0) / 6.2832 + 0.5) - 0.5) * 6.2832;
        bool notch = da < 0.22 * saturate(dist / r) && dist > 0.04;
        if (dist < r && !notch)
        {
            float edge = dist / r;
            float vein = 0.80 + 0.20 * smoothstep(0.7, 1.0, abs(cos((ang - a0) * 6.0)));
            float lit = 0.85 + 0.35 * dot(normalize(d + 1e-4), float2(-0.45, 0.85)) * edge;
            float3 leaf = lerp(float3(0.20, 0.52, 0.26), float3(0.46, 0.80, 0.42), 0.3 + 0.7 * h2) * vein * lit;
            float spec = smoothstep(0.62, 0.85, fbm3(w * 2.2 + h1 * 20.0)) * smoothstep(0.2, 0.9, dot(normalize(d + 1e-4), float2(-0.5, 0.85)) * 0.5 + 0.5);
            leaf = lerp(leaf, float3(0.82, 0.96, 0.80), spec * 0.7);   // fast weiße Glanzstellen
            leaf = lerp(leaf, float3(0.14, 0.40, 0.24), smoothstep(0.88, 1.0, edge) * 0.4);
            c = leaf; kindOf = 2;
            if (h5 > 0.86)
            {
                float fr = r * 0.48;
                float2 fc = d - float2(0.15, 0.1) * r;
                float fd = length(fc);
                if (fd < fr)
                {
                    float fa = atan2(fc.y, fc.x);
                    float pet = 0.5 + 0.5 * cos(fa * 8.0 + h1 * 6.0);
                    float3 tip  = h1 > 0.5 ? float3(1.0, 0.45, 0.70) : float3(1.0, 0.96, 0.96);
                    float3 base = h1 > 0.5 ? float3(0.70, 0.10, 0.30) : float3(0.95, 0.80, 0.85);
                    float3 flower = lerp(base, tip, saturate(pet * 0.6 + fd / fr * 0.6));
                    c = lerp(flower, float3(1.0, 0.85, 0.30), smoothstep(0.12 * r, 0.05 * r, fd));
                    kindOf = 1;
                }
            }
        }
    }

    // --- Zeichen: gleichmäßiges Raster, Farbe aus dem Bild
    float L = dot(c, float3(0.30, 0.59, 0.11));
    float h = hash12(cell + Seed * 13.0);
    // Buchstaben bedecken weniger Fläche als Punkte, daher kräftiger (Wasser am meisten, die Zeichen sind dort am dünnsten)
    col = c * (kindOf == 0 ? 2.2 : kindOf == 2 ? 1.8 : 1.5);
    if (kindOf == 1)      glyph = pick(RAMP1, L * 1.6 + 0.2);
    else if (kindOf == 2) glyph = pick(RAMP2, L * 2.2 + (h - 0.5) * 0.2);
    else                  glyph = pick(RAMP0, L * 2.4 - 0.05);
    if (kindOf == 0 && h > 0.996)
    {
        float tw = 0.5 + 0.5 * sin(Time * (1.0 + 2.0 * h) + h * 90.0);
        glyph = pick(RAMP3, 0.5);
        col = lerp(col, float3(0.85, 1.0, 0.95), tw * 0.8);
    }
}
#endif
// ---------------------------------------------------------------- 4: Miami Vice – statisches Referenzbild
// Das Referenzbild wird über dieselbe NV12-Video- und ASCII-Pipeline wie Brandung gerendert.
#if SCENE == 4
Texture2DArray<float>  VideoY  : register(t2);
Texture2DArray<float2> VideoUV : register(t3);

float3 MiamiNv12ToRgb(float y, float2 uv)
{
    y = (y - 16.0 / 255.0) * (255.0 / 219.0);
    uv = (uv - 128.0 / 255.0) * (255.0 / 224.0);
    return saturate(float3(y + 1.5748 * uv.y,
                           y - 0.1873 * uv.x - 0.4681 * uv.y,
                           y + 1.8556 * uv.x));
}

void Scene(float2 p, float2 cell, out float3 col, out float glyph)
{
    // Cover: Bildschirm vollständig füllen, Seitenverhältnis erhalten, Überstand mittig beschneiden.
    float screenAspect = CanvasSize.x / CanvasSize.y;
    float imageAspect  = VideoSize.x / max(VideoSize.y, 1.0);
    float2 uv = float2(p.x / screenAspect, p.y);

    if (screenAspect > imageAspect)
    {
        // Bildschirm ist breiter: oben/unten minimal beschneiden.
        float visibleY = imageAspect / screenAspect;
        uv.y = (uv.y - 0.5) * visibleY + 0.5;
    }
    else
    {
        // Bildschirm ist schmaler: links/rechts beschneiden.
        float visibleX = screenAspect / imageAspect;
        uv.x = (uv.x - 0.5) * visibleX + 0.5;
    }
    uv = saturate(uv);
    // Randpixel nicht außerhalb der Textur abtasten: verhindert Farbsäume am oberen Rand.
    float2 halfTexel = 0.5 / max(VideoSize, float2(1.0, 1.0));
    // Miami-Clip: die obersten zwei Quellzeilen auslassen. Dadurch wird ein
    // fehlerhafter Randstreifen nicht auf die gesamte obere Bildschirmkante gezogen.
    uv.y = min(uv.y + 4.0 / max(VideoSize.y, 1.0), 1.0 - halfTexel.y);
    uv = clamp(uv, halfTexel, 1.0 - halfTexel);

    // Wie die bestehende Video-Pipeline zwei benachbarte Frames sicher mischen.
    float f = VideoFrame;
    float f0 = floor(f);
    float blend = frac(f);
    if (f0 >= VideoFrames) f0 = 0.0;
    float f1 = f0 + 1.0;
    if (f1 >= VideoFrames) f1 = 0.0;

    float y0 = VideoY.SampleLevel(Lin, float3(uv, f0), 0);
    float y1 = VideoY.SampleLevel(Lin, float3(uv, f1), 0);
    float2 uv0 = VideoUV.SampleLevel(Lin, float3(uv, f0), 0);
    float2 uv1 = VideoUV.SampleLevel(Lin, float3(uv, f1), 0);
    float y = lerp(y0, y1, blend);
    float2 chroma = lerp(uv0, uv1, blend);
    float3 c = MiamiNv12ToRgb(y, chroma);

    // Helle, satte Neonfarben; dunkle Karosserie bleibt durch Kontrast sichtbar.
    float L = dot(c, float3(0.2126, 0.7152, 0.0722));
    float boosted = saturate(pow(saturate(L * 1.24 + 0.025), 0.82));
    col = c * 1.85;
    glyph = pick(RAMP1, boosted * 1.18 + 0.04);
}
#endif

// ---------------------------------------------------------------- 5: Afterburner (komplett berechnet, ohne Video)
// RAMP0 Himmel, RAMP1 Licht und Flächen, RAMP2 Kanten (- \ | /), RAMP3 Sterne und Stadtlichter
//
// Der Jet sitzt auf dem Bildschirm "Jet", Straße und Auto füllen den Bildschirm "Ground" darunter
// (nur wenn Bildschirme übereinander stehen). Ohne Ground endet das Bild unten am Horizont mit der Stadt.
// Formen sind Vielecke; geliefert werden Abstand und Richtung der nächsten Kante, damit Licht auf Kanten fallen kann.

#if SCENE == 5
#ifndef AB_DUSK
#define AB_DUSK 1.0          // Dämmerung am Horizont: 0 = keine
#endif

#define POLY(NAME, N) \
float3 NAME(float2 p) \
{ \
    float d = 1e9, s = 1.0; float2 nn = float2(0.0, 1.0); int j = N - 1; \
    [loop] for (int i = 0; i < N; i++) \
    { \
        float2 vi = NAME##_V[i], vj = NAME##_V[j]; \
        float2 e = vj - vi, w = p - vi; \
        float2 b = w - e * saturate(dot(w, e) / dot(e, e)); \
        float dd = dot(b, b); \
        if (dd < d) { d = dd; nn = b; } \
        bool c1 = p.y >= vi.y, c2 = p.y < vj.y, c3 = e.x * w.y > e.y * w.x; \
        if ((c1 && c2 && c3) || (!c1 && !c2 && !c3)) s = -s; \
        j = i; \
    } \
    return float3(s * sqrt(d), nn * s / max(sqrt(d), 1e-4)); \
}

// Jet, Nase links; eine Einheit ist etwa 1/12 der Rumpflänge
static const float2 JetBody_V[28] = {
    float2(0.45,3.00), float2(1.00,2.70), float2(1.70,2.47), float2(2.40,2.33), float2(3.20,2.30), float2(4.65,2.32), float2(5.60,2.32),
    float2(6.90,2.55), float2(8.00,2.70), float2(9.00,2.88), float2(9.75,3.08), float2(10.20,3.22), float2(10.28,3.95), float2(10.75,3.80),
    float2(10.85,4.42), float2(10.20,4.60), float2(9.60,4.85), float2(8.80,4.98), float2(7.80,4.92), float2(6.90,4.72), float2(5.95,4.55),
    float2(5.00,4.42), float2(5.12,3.92), float2(4.50,3.68), float2(3.60,3.55), float2(2.40,3.43), float2(1.40,3.27), float2(0.85,3.13) };
static const float2 JetCanopy_V[8] = {
    float2(2.35,2.36), float2(2.80,2.05), float2(3.30,1.86), float2(3.80,1.80), float2(4.30,1.86), float2(4.75,2.02), float2(5.20,2.36), float2(3.60,2.45) };
static const float2 JetWing_V[8] = {
    float2(4.95,2.60), float2(4.80,1.50), float2(4.95,1.36), float2(5.40,1.38), float2(6.15,1.68), float2(6.95,2.28), float2(8.00,2.78), float2(6.50,3.00) };
static const float2 JetFinA_V[8] = {
    float2(8.05,2.80), float2(9.80,0.95), float2(9.72,0.50), float2(10.72,0.55), float2(10.62,0.95), float2(10.22,2.05), float2(9.85,3.20), float2(8.60,3.10) };
static const float2 JetFinB_V[8] = {
    float2(10.55,3.40), float2(11.25,2.60), float2(11.88,1.90), float2(11.82,1.60), float2(12.62,1.66), float2(12.50,1.98), float2(12.22,2.65), float2(11.95,3.55) };
static const float2 JetStab_V[6] = {
    float2(9.60,4.60), float2(10.60,4.55), float2(12.60,5.12), float2(12.45,5.32), float2(11.70,5.30), float2(9.70,4.95) };
static const float2 JetStore_V[6] = {
    float2(5.30,4.72), float2(5.70,4.60), float2(8.60,4.98), float2(8.75,5.16), float2(8.30,5.24), float2(5.60,4.92) };
POLY(JetBody, 28)
POLY(JetCanopy, 8)
POLY(JetWing, 8)
POLY(JetFinA, 8)
POLY(JetFinB, 8)
POLY(JetStab, 6)
POLY(JetStore, 6)

// Auto von schräg hinten, fährt nach rechts oben weg
static const float2 CarBody_V[24] = {
    float2(4.55,4.05), float2(5.10,3.72), float2(6.20,3.45), float2(6.95,3.02), float2(7.70,2.79), float2(8.70,2.70), float2(9.70,2.75),
    float2(10.50,2.95), float2(11.20,3.22), float2(11.85,3.38), float2(12.15,3.65), float2(12.25,4.15), float2(12.05,4.62), float2(11.50,4.95),
    float2(10.60,5.45), float2(10.00,5.85), float2(9.20,5.90), float2(8.60,5.62), float2(7.20,5.66), float2(5.60,5.62), float2(4.95,5.50),
    float2(4.70,5.20), float2(4.62,4.75), float2(4.45,4.40) };
static const float2 CarGlass_V[5] = { float2(9.45,2.98), float2(10.30,3.05), float2(11.05,3.36), float2(10.05,3.52), float2(9.55,3.42) };
static const float2 CarWing_V[8]  = {
    float2(4.10,3.02), float2(4.45,2.98), float2(4.55,3.14), float2(8.35,3.24), float2(8.50,3.56), float2(8.25,3.44), float2(4.55,3.40), float2(4.20,3.52) };
POLY(CarBody, 24)
POLY(CarGlass, 5)
POLY(CarWing, 8)

float smax(float a, float b, float k) { float h = saturate(0.5 + 0.5 * (a - b) / k); return lerp(b, a, h) + k * h * (1.0 - h); }

// Schicht: deckt Dahinterliegendes ab und legt eigenes Licht und (bei Kanten) ein Strichzeichen darüber
struct Pix { float3 c; float edge; };

// Zeichen passend zur Kantenrichtung (n = nach außen): 0 '-', 1 '\', 2 '|', 3 '/'
float EdgeGlyph(float2 n)
{
    float a = atan2(n.x, -n.y) / PI;       // 0 = oben, 0.5 = rechts
    a = frac(a + 1.0);                     // Richtung ohne Vorzeichen
    return a < 0.12 || a > 0.88 ? 0.0 : a < 0.38 ? 1.0 : a < 0.62 ? 2.0 : 3.0;
}

void Part(inout Pix o, float3 d, float px, float3 fill, float3 rim)
{
    if (d.x > 0.0) return;
    // Kante ist genau eine Zeichenzelle breit (Zellen sind schmaler als hoch), damit die Umrisse klar bleiben
    float e = -d.x < px * (0.80 * abs(d.y) + 1.0 * abs(d.z)) * 0.98 ? 1.0 : 0.0;
    o.c = fill + rim * e;
    o.edge = (e > 0.5 && max(rim.r, max(rim.g, rim.b)) > 0.14) ? EdgeGlyph(d.yz) : -1.0;
}

// Linie auf einer Fläche (Blechstoß, Fensterkante), als Strichzeichen in Richtung der Linie
void Line(inout Pix o, float2 p, float2 a, float2 b, float px, float3 c)
{
    float2 e = b - a, w = p - a;
    float2 q = w - e * saturate(dot(w, e) / dot(e, e));
    if (max(abs(q.x) * 1.15, abs(q.y)) > px * 0.52) return;
    o.c = max(o.c, c); o.edge = EdgeGlyph(normalize(float2(-e.y, e.x)));
}

// Afterburner: a = Strecke hinter der Düse, b = quer dazu; r = Radius der Düse, len = Länge
float3 Plume(float2 q, float r, float len, float seed)
{
    float a = q.x, b = q.y;
    if (a < -0.8 * sqrt(max(r * r - b * b, 0.0)) * 0.6 || a > len) return 0.0;
    float k = max(a, 0.0) / len;
    float n = fbm3(float2(a * 0.9 - Time * 9.0 + seed, b * 2.4 + seed)) - 0.5;
    float w = r * (1.05 + 0.75 * k) * (1.0 + 0.7 * n * smoothstep(0.05, 0.6, k));
    float x = abs(b) / w;
    float body = exp(-x * x * 1.9) * pow(1.0 - k, 1.5) * (1.0 + 0.10 * sin(Time * 47.0 + seed)) * (0.85 + 0.6 * n * k);
    float dia = 0.5 + 0.5 * cos(a * 2.05 / r);                 // Stoßwellen: stehen fest hinter der Düse
    float cw = b / (r * (0.42 + 0.40 * dia) * (1.0 - 0.75 * smoothstep(0.0, 0.62, k)));
    float core = exp(-cw * cw * 1.4) * (1.0 - smoothstep(0.12, 0.60, k)) * (0.45 + 0.55 * dia);
    float3 c = float3(0.08, 0.20, 1.00) * body * 0.95 + float3(0.30, 0.50, 1.00) * body * body * 0.55;
    c += float3(1.00, 0.93, 0.96) * core * 1.15;
    c += float3(1.00, 0.45, 0.20) * exp(-a * a * 5.0) * exp(-x * x * 1.2) * 0.8;   // Glut in der Düse
    return c;
}

// Kleine Lampe
float3 Lamp(float2 p, float2 at, float r, float3 c) { float2 d = (p - at) / r; return c * exp(-dot(d, d)); }

// Himmel: oben schwarz, nach unten dunkles Blau, am Horizont ein schmaler gedämpfter Dämmerungsstreifen
float3 AbSky(float2 p, float2 cell, float yh, float top, out float star)
{
    float h = saturate((yh - p.y) / max(yh - top, 0.1));       // 0 am Horizont, 1 am oberen Rand
    float up = max(yh - p.y, 0.0);                             // Abstand in Bildhöhen
    float cl = fbm(float2(p.x * 1.7 - Time * 0.006, p.y * 6.5 + 3.0));
    float wisp = smoothstep(0.50, 0.80, cl);
    float3 c = float3(0.040, 0.095, 0.26) * 1.30 * (1.0 - smoothstep(0.42, 0.99, h));
    c *= (0.78 + 0.42 * cl) * (1.0 - 0.55 * exp(-up * 9.0) * min(AB_DUSK, 1.0));
    c += float3(0.05, 0.09, 0.20) * wisp * (1.0 - smoothstep(0.35, 0.90, h)) * 0.42;
    // Dämmerung
    float d1 = exp(-up * 22.0), d2 = exp(-up * 8.0);
    float side = 0.50 + 0.50 * exp(-pow((p.x - 0.62 * CanvasSize.x / CanvasSize.y) * 1.2, 2.0));
    c += (float3(0.36, 0.20, 0.055) * d1 + float3(0.105, 0.055, 0.060) * d2) * side * (0.70 + 0.6 * cl) * AB_DUSK;
    star = step(0.9965, hash12(cell + 11.0)) * smoothstep(0.25, 0.7, h) * (0.35 + 0.65 * hash12(cell * 1.7)) * (1.0 - wisp);
    return c;
}

// Stadtlichter unterhalb des Horizonts; t = 0 am Horizont, 1 vorne
float3 AbCity(float2 p, float2 cell, float t)
{
    float h = hash12(cell + 3.0), k = hash12(cell * 1.31 + 8.0);
    float dist = fbm3(float2(p.x * 6.0, t * 7.0 + 2.0));
    float street = smoothstep(0.62, 0.90, vnoise(float2(p.x * 2.0 + 9.0 * t, pow(t, 0.6) * 17.0)));   // Straßenzüge
    float dens = lerp(0.50, 0.05, saturate(pow(t, 0.55))) * smoothstep(0.34, 0.66, dist) + street * 0.22 * (1.0 - 0.6 * t);
    float on = step(1.0 - dens, h);
    float tw = 0.78 + 0.22 * sin(Time * (1.0 + 3.0 * k) + k * 40.0);
    float3 col = k < 0.55 ? float3(1.00, 0.66, 0.34) : k < 0.85 ? float3(0.95, 0.92, 0.86) : float3(0.50, 0.78, 1.00);
    return col * on * tw * (0.28 + 0.72 * k * k) + float3(0.020, 0.024, 0.045);
}

void AbJet(float2 q, float px, inout Pix o)
{
    float2 ax = normalize(float2(1.0, 0.075));                 // Strahlachse, leicht nach unten geneigt
    float2 ay = float2(-ax.y, ax.x);
    float flick = 0.88 + 0.12 * vnoise(float2(Time * 11.0, 1.0));
    float2 e1 = q - float2(10.20, 3.60), e2 = q - float2(10.80, 4.12);
    float3 blue = float3(0.42, 0.55, 1.00) * flick;
    float3 moon = float3(0.66, 0.82, 1.00) * 1.25;

    // Schein des Strahls auf den Himmel, nur nah an der Flamme
    float2 gl = (q - float2(13.0, 3.95)) / float2(5.2, 1.25);
    o.c += float3(0.05, 0.10, 0.34) * exp(-dot(gl, gl)) * flick;

    // hintere Teile
    float3 d = JetFinB(q);
    float lit = 0.55 + 0.45 * smoothstep(1.7, 3.3, q.y);       // vom Afterburner angestrahlt
    Part(o, d, px, blue * float3(0.62, 0.55, 0.80) * 0.70 * lit, blue * 0.55);
    float3 f2 = Plume(float2(dot(e2, ax), dot(e2, ay)), 0.30, 8.6, 3.7);
    o.c = o.c * (1.0 - saturate(max(f2.r, max(f2.g, f2.b)))) + f2;
    if (f2.b > 0.12) o.edge = -1.0;

    float3 base = float3(0.010, 0.014, 0.026);
    #define TOPLIT(n) saturate(dot(n, float2(-0.35, -0.94)))
    #define AFTLIT(n) saturate(dot(n, float2(0.90, 0.25)))
    #define LOWLIT(n) saturate(n.y)
    float aft = smoothstep(6.0, 10.5, q.x);

    d = JetStab(q);
    Part(o, d, px, base + blue * 0.07 * aft, blue * (0.20 + 0.45 * TOPLIT(d.yz)));
    d = JetStore(q);
    Part(o, d, px, base, moon * 0.10 + float3(0.34, 0.16, 0.10) * LOWLIT(d.yz) * AB_DUSK * 0.7);
    d = JetWing(q);
    Part(o, d, px, base + moon * 0.035, moon * (0.10 + 0.62 * TOPLIT(d.yz)));
    d = JetCanopy(q);
    float gls = smoothstep(0.55, 0.0, abs((q.y - 2.02) + (q.x - 3.1) * 0.22) * 4.0);
    Part(o, d, px, float3(0.03, 0.06, 0.09) + float3(0.20, 0.36, 0.46) * gls, moon * (0.12 + 0.85 * TOPLIT(d.yz)));

    d = JetBody(q);
    float3 fill = base + moon * 0.13 * smoothstep(0.35, 0.0, abs(q.y - (2.62 + 0.055 * (q.x - 2.0)))) * smoothstep(9.0, 3.0, q.x);
    fill += blue * 0.30 * smoothstep(8.4, 10.3, q.x) * (0.55 + 0.45 * hash12(floor(q * float2(5.0, 3.0))));
    float3 rim = moon * (0.06 + 0.70 * TOPLIT(d.yz)) + blue * AFTLIT(d.yz) * aft * 0.7
               + (float3(0.46, 0.24, 0.14) * AB_DUSK + moon * 0.16) * LOWLIT(d.yz);
    Part(o, d, px, fill, rim);
    // Linien im Rumpf: Kabinenrahmen, Lufteinlass, Tragflächenansatz, Triebwerksgondel
    Line(o, q, float2(2.30, 2.44), float2(4.70, 2.44), px, moon * 0.34);
    Line(o, q, float2(3.42, 1.95), float2(3.55, 2.40), px, moon * 0.26);
    Line(o, q, float2(1.55, 2.62), float2(1.62, 3.20), px, moon * 0.16);
    Line(o, q, float2(4.62, 2.95), float2(5.14, 3.90), px, moon * 0.30);
    Line(o, q, float2(4.62, 2.95), float2(6.60, 3.02), px, moon * 0.30);
    Line(o, q, float2(6.60, 3.02), float2(9.40, 3.42), px, moon * 0.22);
    Line(o, q, float2(5.30, 3.95), float2(8.60, 4.28), px, moon * 0.15);
    Line(o, q, float2(8.60, 4.28), float2(10.30, 4.25), px, blue * 0.34);
    Line(o, q, float2(9.42, 3.10), float2(9.55, 4.20), px, blue * 0.50);
    Line(o, q, float2(7.30, 3.12), float2(7.42, 4.10), px, moon * 0.13);

    d = JetFinA(q);
    Part(o, d, px, base + blue * 0.10 * smoothstep(1.2, 3.0, q.y) * smoothstep(8.6, 10.2, q.x), moon * (0.12 + 0.62 * TOPLIT(d.yz)) + blue * AFTLIT(d.yz) * 0.55);

    Line(o, q, float2(9.35, 1.60), float2(10.42, 1.66), px, moon * 0.18);
    Line(o, q, float2(10.02, 1.00), float2(9.42, 2.95), px, moon * 0.15);
    // vordere Düse und Strahl
    float3 f1 = Plume(float2(dot(e1, ax), dot(e1, ay)), 0.38, 9.2, 0.0);
    o.c = o.c * (1.0 - saturate(max(f1.r, max(f1.g, f1.b)))) + f1;
    if (f1.b > 0.12) o.edge = -1.0;

    // Positionslichter
    float bl = smoothstep(0.86, 0.94, frac(Time * 0.8));
    float r = max(0.13, px * 0.6);
    o.c += Lamp(q, float2(10.62, 0.80), r, float3(1.0, 1.0, 1.0) * (0.75 + 0.5 * bl));
    o.c += Lamp(q, float2(12.52, 1.84), r, float3(1.0, 0.16, 0.08));
    o.c += Lamp(q, float2(4.92, 1.42), r, float3(1.0, 0.22, 0.08));
}

float3 Puff(float2 q, float2 dir, float len, float r, float seed)
{
    float a = dot(q, dir), b = dot(q, float2(-dir.y, dir.x));
    float k = a / len;
    if (k < -0.1 || k > 1.5) return 0.0;
    float n = fbm3(float2(a * 1.7 - Time * 6.0 + seed, b * 2.2 + seed * 2.0)) - 0.5;
    float w = r * (0.40 + 1.10 * sin(saturate(k) * 2.5));      // schmal am Rohr, bauchig, hinten rund
    float x = abs(b + n * 0.35 * k) / max(w, 0.02);
    float v = saturate(1.35 - x * 0.95 - smoothstep(0.55, 1.25, k + n * 0.7) * 1.4 + n * 1.2 * k) * smoothstep(-0.06, 0.02, k);
    return lerp(float3(0.03, 0.36, 0.95), float3(0.78, 0.96, 1.00), smoothstep(0.45, 1.0, v)) * min(v * 1.1, 1.0);
}

// Straße, Leitwand, Auto; g in Einheiten von 1/14.72 der Bildschirmbreite, Ursprung oben links
void AbGround(float2 g, float2 cell, float px, inout Pix o)
{
    float top = smax(2.40 - 0.122 * g.x, 0.98, 0.30);
    float bot = smax(4.30 - 0.272 * g.x, 1.24, 0.45);
    float2 V = float2(12.2, 1.12);                             // Fluchtpunkt
    float z = 1.0 / max(g.y - V.y, 0.04);
    float lane = (g.x - V.x - 0.10 * z) * z;                   // gleiche Werte = gleiche Spur
    float run = z * 7.0 + Time * 5.0;
    if (g.y > top && g.y <= bot)
    {
        float k = (g.y - top) / max(bot - top, 0.01);
        float near = smoothstep(12.5, 1.0, g.x);
        float n = fbm3(float2(g.x * 0.5 + Time * 1.5, k * 5.0));
        float3 c = float3(0.62, 0.36, 0.17) * (0.36 + 0.55 * k * (1.0 - 0.45 * k)) * (0.70 + 0.55 * n);
        c *= lerp(0.75, 1.0, near);
        float seg = (g.x - V.x) / max(bot - V.y, 0.05);        // Stöße der Wandteile
        float joint = smoothstep(0.10, 0.0, abs(frac(12.0 / max(12.6 - g.x, 0.4) * 2.2 + Time * 1.1) - 0.5) / 1.6);
        c *= 1.0 - 0.45 * joint * near;
        o.c = c; o.edge = -1.0;
        if (g.y - top < px * 1.05) { o.c = float3(0.78, 0.56, 0.36) * lerp(0.95, 0.70, near); o.edge = 0.0; }
    }
    else if (g.y > bot)
    {
        float streak = vnoise(float2(lane * 9.0, run * 0.22));
        float3 c = float3(0.050, 0.060, 0.095) * (0.55 + 0.9 * streak);
        // Scheinwerfer vor dem Auto
        float2 b = (g - float2(13.0, 2.75)) / float2(2.7, 1.15);
        float beam = exp(-dot(b, b)) * smoothstep(bot, bot + 0.35, g.y);
        c += float3(0.52, 0.64, 0.74) * beam * (0.45 + 0.75 * streak);
        // Randlinien und Mittelstreifen
        float wl = 0.040 + px * 0.62 * z;
        float l1 = smoothstep(wl, wl * 0.35, abs(lane + 3.05));
        float l2 = smoothstep(wl, wl * 0.35, abs(lane + 2.18));
        float l3 = smoothstep(wl, wl * 0.35, abs(lane - 0.10)) * step(frac(run * 0.55 + 0.35), 0.40);
        float fade = 0.45 + 0.55 * saturate(beam * 2.0 + smoothstep(8.0, 3.0, g.x) * 0.3);
        c = max(c, float3(0.72, 0.50, 0.20) * l1 * 0.85);
        c = max(c, float3(0.72, 0.76, 0.82) * l2 * fade);
        c = max(c, float3(0.80, 0.84, 0.90) * l3 * 0.42);
        // Spiegelung der Auspuffflammen, Rücklichter und Schatten auf der Straße
        float2 rf = (g - float2(5.7, 6.55)) / float2(2.5, 0.62);
        float pulse = 0.75 + 0.35 * vnoise(float2(Time * 9.0, 5.0));
        c += float3(0.03, 0.36, 0.62) * exp(-dot(rf, rf)) * pulse * (0.55 + 0.7 * streak);
        float2 rr = (g - float2(8.4, 6.15)) / float2(1.0, 0.45);
        c += float3(0.34, 0.03, 0.02) * exp(-dot(rr, rr));
        float2 sh = (g - float2(8.6, 5.55)) / float2(3.9, 0.62);
        c *= 1.0 - 0.9 * exp(-dot(sh, sh) * 1.4) * step(4.0, g.y);
        o.c = c; o.edge = -1.0;
    }

    // Auto
    float3 cool = float3(0.60, 0.76, 1.00), cyan = float3(0.10, 0.62, 1.00);
    float3 base = float3(0.008, 0.010, 0.016);
    float3 d = CarBody(g);
    float up = saturate(-d.z), rear = saturate(-d.y), front = saturate(d.y);
    float3 rim = cool * (0.16 + 0.95 * up) + cyan * rear * 0.60 + float3(0.80, 0.90, 1.00) * front * 0.60 * smoothstep(5.2, 3.4, g.y);
    float3 fill = base;
    fill += cool * 0.085 * smoothstep(3.9, 2.8, g.y);                                                                              // Dach fängt Himmelslicht
    fill += cool * 0.075 * smoothstep(9.4, 10.2, g.x) * smoothstep(5.2, 3.8, g.y);                                                 // Seite
    fill += cyan * 0.20 * exp(-pow((g.x - 6.0) / 1.7, 2.0) - pow((g.y - 5.1) / 0.55, 2.0));                                        // Flammenlicht am Heck
    Part(o, d, px, fill, rim);
    d = CarGlass(g); Part(o, d, px, float3(0.030, 0.050, 0.075) + cool * 0.42 * smoothstep(0.22, 0.0, abs(g.x - 10.1 - (3.3 - g.y) * 1.4)), cool * 0.62);
    // Linien: Motorhaube mit Lamellen, Heckkante, Schulter, Tür, Schweller, Diffusor
    Line(o, g, float2(7.45, 3.06), float2(9.10, 2.98), px, cool * 0.30);
    Line(o, g, float2(5.20, 3.78), float2(9.05, 3.66), px, cool * 0.62);
    Line(o, g, float2(9.05, 3.66), float2(9.42, 2.98), px, cool * 0.40);
    Line(o, g, float2(9.05, 3.66), float2(11.90, 3.72), px, cool * 0.46);
    Line(o, g, float2(9.05, 3.66), float2(9.28, 4.55), px, cool * 0.30);
    Line(o, g, float2(10.15, 3.80), float2(10.35, 4.85), px, cool * 0.22);
    Line(o, g, float2(10.45, 4.20), float2(10.95, 4.02), px, cool * 0.48);
    Line(o, g, float2(10.10, 5.45), float2(11.35, 4.82), px, cool * 0.42);
    Line(o, g, float2(4.80, 4.62), float2(8.95, 4.72), px, lerp(cyan, cool, 0.4) * 0.34);
    Line(o, g, float2(5.30, 5.38), float2(8.80, 5.42), px, cyan * 0.40);
    [loop] for (int k = 0; k < 4; k++) Line(o, g, float2(6.0 + 0.7 * k, 5.40), float2(5.92 + 0.7 * k, 5.64), px, cyan * 0.42);
    // Räder
    float2 w1 = (g - float2(9.45, 5.28)) / float2(0.56, 0.72), w2 = (g - float2(11.62, 4.45)) / float2(0.26, 0.46);
    float r1 = length(w1), r2 = length(w2);
    if (r1 < 1.0) { o.c = base + cool * (0.55 * smoothstep(0.20, 0.0, abs(r1 - 0.72)) + 0.16 * step(r1, 0.6) * step(0.5, frac(atan2(w1.y, w1.x) * 0.796 + Time * 3.0))); o.edge = -1.0; }
    if (r2 < 1.0) { o.c = base + cool * 0.45 * smoothstep(0.28, 0.0, abs(r2 - 0.70)); o.edge = -1.0; }
    // Heckflügel auf zwei Stützen
    Line(o, g, float2(5.35, 3.42), float2(5.25, 3.76), px, cool * 0.35);
    Line(o, g, float2(7.75, 3.42), float2(7.80, 3.68), px, cool * 0.35);
    d = CarWing(g);
    Part(o, d, px, base, cool * (0.20 + 0.70 * saturate(-d.z)));

    // Rücklichter: gestufte Leuchtbänder
    float2 t1 = g - float2(8.00, 4.32), t2 = g - float2(4.98, 4.22);
    float hot1 = step(0.30, frac((t1.x - abs(t1.y) * 0.9) * 2.1)), hot2 = step(0.30, frac((t2.x + abs(t2.y) * 0.9) * 2.6));
    float m1 = smoothstep(1.0, 0.8, max(abs(t1.x) / 0.78, abs(t1.y) / 0.17)), m2 = smoothstep(1.0, 0.8, max(abs(t2.x) / 0.40, abs(t2.y) / 0.16));
    float3 red = float3(1.00, 0.10, 0.05);
    if (m1 > 0.0) { o.c = red * m1 * (0.42 + 0.75 * hot1); o.edge = -1.0; }
    if (m2 > 0.0) { o.c = red * m2 * (0.42 + 0.75 * hot2); o.edge = -1.0; }
    o.c += Lamp(g, float2(9.62, 4.42), max(0.12, px * 0.5), red * 0.8);
    o.c += red * 0.10 * (exp(-dot(t1, t1) * 2.2) + exp(-dot(t2, t2) * 2.6));

    // Flammen aus den Endrohren
    float3 f = Puff(g - float2(5.75, 4.98), normalize(float2(-1.0, 0.10)), 2.3, 0.36, 1.3)
             + Puff(g - float2(7.05, 4.92), normalize(float2(-1.0, 0.16)), 1.15, 0.27, 7.7);
    float fl = max(f.r, max(f.g, f.b));
    o.c = o.c * (1.0 - saturate(fl)) + f;
    if (fl > 0.15) o.edge = -1.0;
}

void Scene(float2 p, float2 cell, out float3 col, out float glyph)
{
    float H = CanvasSize.y;
    float4 J = Jet / H, G = Ground / H;                        // links, oben, rechts, unten
    bool car = G.z > G.x;
    float gu = (G.z - G.x) / 14.72;
    float yh = car ? G.y + 0.78 * gu : J.y + (J.w - J.y) * 0.875;

    Pix o; o.edge = -1.0;
    float star = 0.0;
    float r3 = 0.0;
    if (p.y < yh) o.c = AbSky(p, cell, yh, car ? J.y : 0.0, star);
    else
    {
        float t = (p.y - yh) / (car ? 1.7 * gu : max(J.w - yh, 0.01));
        o.c = AbCity(p, cell, t);
        r3 = 1.0;
    }

    // Jet: mit Flamme etwa 19 Einheiten breit, die Flamme darf rechts auslaufen
    float2 js = float2(J.z - J.x, J.w - J.y);
    float ju = min(js.x / 20.5, js.y / 8.6);
    float2 at = float2(J.x + 0.5 * js.x - 9.6 * ju, J.y + js.y * (car ? 0.50 : 0.42) - 3.0 * ju);
    at.y += 0.06 * ju * sin(Time * 0.7);
    float cp = CellSize.y / H;
    float2 q = (p - at) / ju;
    if (q.x > -0.5 && q.x < 24.0 && q.y > -1.5 && q.y < 9.0) { float3 b4 = o.c; AbJet(q, cp / ju, o); if (any(abs(o.c - b4) > 0.03)) { r3 = 0.0; star = 0.0; } }

    if (car)
    {
        float2 g = (p - G.xy) / gu;
        if (g.y > 0.8) { float3 b4 = o.c; AbGround(g, cell, cp / gu, o); if (any(o.c != b4)) r3 = 0.0; }
    }

    // Licht in Zeichen übersetzen
    float v = max(o.c.r, max(o.c.g, o.c.b));
    float3 hue = o.c / max(v, 1e-3);
    float j = hash12(cell + 0.5) - 0.5;
    if (star > 0.05) { col = float3(0.75, 0.85, 1.0) * star; glyph = pick(RAMP3, star * 0.8); return; }
    if (o.edge >= 0.0) { col = hue * (0.30 + 1.05 * v); glyph = RAMP2.x + o.edge; return; }
    if (r3 > 0.5)
    {
        if (v < 0.12) { col = o.c; glyph = 0.0; return; }
        col = hue * (0.30 + 0.95 * v); glyph = pick(RAMP3, v); return;
    }
    float s = v + j * (0.035 + 0.10 * saturate(v * 2.0) * (1.0 - saturate(v * 1.6)));                                    // weiche Übergänge statt Stufen
    if (s < 0.035) { col = o.c * 0.6; glyph = 0.0; return; }
    glyph = v < 0.30 ? pick(RAMP0, s / 0.30) : pick(RAMP1, (s - 0.22) / 0.85);
    col = hue * (0.10 + 1.15 * v);
}
#endif

// ---------------------------------------------------------------- Ausgabe

#define CAM_PX Pad.xy   // Kamera-Verschiebung kommt von der App

#ifdef HAS_SCENE
float4 PSScene(float4 pos : SV_Position) : SV_Target
{
    float2 cell = FirstCell + floor(pos.xy);
    float2 p = (cell + 0.5) * CellSize / CanvasSize.y;
    float3 col;
    float glyph;
    Scene(p, cell, col, glyph);
    return float4(max(col, 0.0), glyph);
}
#endif

float3 GlyphPx(float2 px)
{
    float2 cell = floor(px / CellSize);
    int2 inCell = int2(px - cell * CellSize);
    float4 g = Grid.Load(int3(int2(cell - FirstCell), 0));
    int gi = (int)(g.a + 0.5);
    return g.rgb * Atlas.Load(int3(gi * (int)CellSize.x + inCell.x, inCell.y, 0));
}

#if SCENE == 3
// Holzsteg: fest auf dem Bildschirm (schwenkt nicht mit), eigenes ungeschwenktes Zeichenraster.
// RAMP4 = "-=|#O": Planke dünn, Planke, Stoß, Rand, Pfosten
float StegA(float k, float2 cp, float2 cell)
{
    int2 inCell = int2(cp - cell * CellSize);
    return Atlas.Load(int3((int)(RAMP4.x + k) * (int)CellSize.x + inCell.x, inCell.y, 0));
}

float3 DockLayer(float2 cp, float3 under)
{
    float2 c0 = floor(Dock.xy / CellSize), c1 = floor(Dock.zw / CellSize);
    float2 cell = floor(cp / CellSize);
    bool inside = all(cell >= c0) && all(cell <= c1);
    if (!inside)
    {
        float2 sc = cell - float2(1.0, 1.0);    // Schatten nach rechts unten aufs Wasser
        return (all(sc >= c0) && all(sc <= c1)) ? under * 0.4 : under;
    }
    float2 r = cell - c0, n = c1 - c0;
    bool corner = (r.x < 1.5 || r.x > n.x - 1.5) && (r.y < 1.0 || r.y > n.y - 1.0);
    bool edge = r.x < 1.5 || r.y < 1.0 || r.x > n.x - 1.5 || r.y > n.y - 1.0;
    float3 base = float3(0.045, 0.028, 0.014);             // dunkler Grund, damit Symbole gut lesbar sind
    if (corner) return base + float3(0.55, 0.36, 0.20) * StegA(4.0, cp, cell);
    if (edge)   return base + float3(0.62, 0.40, 0.20) * (0.85 + 0.15 * hash12(r)) * StegA(3.0, cp, cell);
    float row = r.y - 1.0;
    if (fmod(row, 3.0) > 1.5) return base + under * 0.18;  // Fuge: Wasser schimmert durch
    float board = floor(row / 3.0);
    float hb = hash12(float2(board, 7.1));
    float seam = floor(2.0 + (n.x - 4.0) * (0.15 + 0.7 * hb));
    if (abs(r.x - seam) < 0.5) return base + float3(0.30, 0.19, 0.10) * StegA(2.0, cp, cell);
    float grain = hash12(float2(floor((r.x + hb * 40.0) / 5.0), board));
    float3 wood = float3(0.42, 0.26, 0.13) * (0.6 + 0.3 * grain + 0.1 * hb);
    return base + wood * StegA(grain > 0.6 ? 1.0 : 0.0, cp, cell);
}
#endif

float4 PSGlyph(float4 pos : SV_Position) : SV_Target
{
    // Kamera: das ganze Zeichenraster wird pixelgenau (mit Zwischenwerten) verschoben, Zeichen bleiben Zeichen
    float2 pf = floor(pos.xy) + WinOffset + round(CAM_PX);   // ganze Pixel: Zeichen bleiben gestochen scharf
    float3 gl = GlyphPx(pf);
    float2 cellF = pf / CellSize;

    float2 uv = (cellF - FirstCell) / GridSize;
    float3 glow = Grid.SampleLevel(Lin, uv, 1.5).rgb * 0.55 + Grid.SampleLevel(Lin, uv, 3.5).rgb * 0.45;

#if SCENE == 3
    if (Dock.z > Dock.x) { float3 d = DockLayer(floor(pos.xy) + WinOffset, gl + glow * Glow * 0.11); return float4(saturate(d * Brightness), 1.0); }
#endif
    float3 c = gl + glow * Glow * 0.11;
    // heller Schaum strahlt: nur oberhalb einer Schwelle, damit dunkle Flächen gestochen scharf bleiben
    float white = min(glow.r, min(glow.g, glow.b));          // nur Weißes (Schaum), nicht Sand oder Wasser
    c += max(white - BLOOM_FROM, 0.0) * float3(0.90, 1.00, 1.00) * Bloom * Glow;
    return float4(saturate(c * Brightness), 1.0);
}
