// ASCII-Hintergrund – Szenen-Shader
//
// Zwei Durchgänge:
//   PSScene  rechnet pro Zeichenzelle Licht-Farbe (rgb) und Zeichen-Nummer (a)
//   PSGlyph  setzt für jedes Pixel das Zeichen aus dem Schrift-Atlas ein und legt
//            ein weiches Leuchten (aus verkleinerten Stufen des Gitters) darunter.
// Vorangestellt werden: #define SCENE n und je Zeichensatz #define RAMPk float2(start, anzahl).
// Ab Nummer 100 kommt die Funktion Scene aus der importierten .motiv-Datei (siehe Motif.cs).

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
    float4 Picture;      // Motiv aus Bildern: Lage des Grundbilds (links, oben, rechts, unten in Pixeln der Gesamtfläche)
    float4 UhrBox;       // Uhr: erste Zelle x, y, Breite, Höhe im Zeichenraster (Breite 0 = keine Uhr auf diesem Bildschirm)
    float4 UhrLook;      // Uhr: Deckkraft, 1 = schwarz statt weiß für die Uhrzeit (xy) und den Wochentag (zw)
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

#if SCENE == 5
// ---------------------------------------------------------------- Szene 5: Afterburner
// Kampfjet mit Nachbrenner im Abendhimmel, darunter ein Sportwagen auf der Autobahn. Die Bilder stecken nicht
// in der App, sondern kommen aus einer importierten .motiv-Datei (siehe Motif.cs): Grundbild (4096 x 2048,
// Alpha: 1 Himmel, 0.5 Straße, 0.25 Auto) und Einzelteile (2048 x 1024: Jet, Jetflamme, Auspuffflammen).
// Alles, was sich bewegt, rechnet der Shader.
Texture2D PartsTex : register(t2);
Texture2D BaseTex : register(t3);

float Lod(float texel) { return max(log2(texel) - 0.35, 0.0); }

// Jet: q in Bildpunkten des Teilebilds (1500 x 431), px = Bildpunkte je Zeichen
void AbJet(float2 q, float px, float seed, inout float3 c, inout float sky)
{
    if (q.x < -300.0 || q.x > 1900.0 || q.y < -400.0 || q.y > 850.0) return;
    float t = Time + seed * 7.3;
    float puls = 0.90 + 0.10 * sin(t * 23.0) * sin(t * 7.1) + 0.16 * (vnoise(float2(t * 9.0, seed)) - 0.5);
    // Flamme: Länge atmet, Rand flattert nach hinten zunehmend, Stoßwellen im Kern
    float d = q.x - 700.0, k = saturate(d / 560.0);
    float len = 1.0 + 0.16 * (vnoise(float2(t * 5.0, seed + 4.0)) - 0.5) * step(0.0, d);
    float2 w = float2(q.x * 0.013 - t * 11.0, q.y * 0.030 + seed);
    float2 f = float2(700.0 + d / len, q.y + (vnoise(w) - 0.5) * 34.0 * k + (vnoise(w * 2.3) - 0.5) * 14.0 * k);
    float lod = Lod(px);
    float2 T = float2(2048.0, 1024.0);
    float glow = 0.0;
    if (f.x > 500.0) glow = PartsTex.SampleLevel(Lin, float2(clamp(f.x, 2.0, 1490.0), clamp(f.y, 0.0, 428.0) + 450.0) / T, 6.5).a * saturate(1.0 - max(-q.y, q.y - 431.0) / 250.0);
    c += float3(0.03, 0.13, 0.30) * glow * puls * 0.9;
    if (q.x > 1.0 && q.x < 1498.0 && q.y > 1.0 && q.y < 429.0)
    {
        float4 b = PartsTex.SampleLevel(Lin, q / T, lod);
        float heck = smoothstep(640.0, 760.0, q.x);
        c = c * (1.0 - b.a) + b.rgb * lerp(1.0, puls + 0.08, heck);
        sky *= 1.0 - b.a;
    }
    if (f.x > 560.0 && f.x < 1498.0 && f.y > 1.0 && f.y < 429.0)
    {
        float4 b = PartsTex.SampleLevel(Lin, float2(f.x, f.y + 450.0) / T, lod);
        float raute = 0.5 + 0.5 * cos((f.x - 700.0) / 13.5 - 0.6 * sin(t * 3.0));
        float3 m = lerp(1.0, float3(0.50, 0.68, 1.0), (1.0 - raute) * 0.75 * smoothstep(720.0, 800.0, f.x) * exp(-max(f.x - 760.0, 0.0) / 420.0));
        m *= puls + 0.45 * (fbm3(float2(f.x * 0.010 - t * 9.0, f.y * 0.022)) - 0.45) * k;
        c = c * (1.0 - b.a) + b.rgb * m;
        sky *= 1.0 - smoothstep(0.05, 0.4, b.a);
    }
}

// Fehlzündungen: unregelmäßige Stöße, dazwischen Ruhe
float AbBurst(float t)
{
    float n = floor(t / 4.2), e = 0.0;
    [unroll] for (int i = 0; i < 3; i++)
    {
        float2 r = float2(hash12(float2(n, i * 3.1 + 1.0)), hash12(float2(n, i * 5.7 + 9.0)));
        float s = t - n * 4.2 - 0.25 - i * 1.05 - r.x * 0.5, dur = 0.30 + 0.75 * r.y;
        e = max(e, step(0.22, frac(r.x * 7.7 + r.y * 3.3)) * smoothstep(0.0, 0.05, s) * (1.0 - smoothstep(dur * 0.45, dur, s)));
    }
    return e;
}

float3 AbPuff(float2 m, float2 o, float e, float cut, float lod)
{
    float2 d = m - o;
    float len = 0.45 + 0.55 * e + 0.14 * (vnoise(float2(Time * 13.0, o.x)) - 0.5);
    float far = saturate(-d.x / 200.0);
    float2 s = o + d / max(len, 0.2);
    float2 w = float2(m.x * 0.030 + Time * 12.0, m.y * 0.045);
    s += (float2(vnoise(w), vnoise(w + 17.0)) - 0.5) * float2(26.0, 34.0) * (0.25 + far);
    s.x = max(s.x, cut);
    if (d.x < cut - o.x - 60.0 || s.x > o.x + 22.0 || s.y < 1622.0 || s.y > 1778.0) return 0.0;
    return PartsTex.SampleLevel(Lin, (s - float2(600.0, 1600.0) + float2(1515.0, 0.0)) / float2(2048.0, 1024.0), lod).rgb
        * (0.85 + 0.5 * vnoise(w * 0.7 + 3.0)) * smoothstep(0.0, 0.25, e) * smoothstep(cut - 6.0, cut + 16.0, s.x);
}

void Scene(float2 p, float2 cell, out float3 col, out float glyph)
{
    float4 J = Picture / CanvasSize.y;
    float2 uv = (p - J.xy) / (J.zw - J.xy), m = uv * float2(4096.0, 2048.0);
    float px = CellSize.y / CanvasSize.y / (J.w - J.y) * 2048.0;
    float4 T = BaseTex.SampleLevel(Lin, clamp(uv, 0.0005, 0.9995), Lod(px));
    float3 c = T.rgb;
    float sky = smoothstep(0.70, 0.82, T.a), car = 1.0 - smoothstep(0.30, 0.42, T.a);
    float j = hash12(cell + 0.5) - 0.5, h = saturate((0.665 - uv.y) / 0.66);

    if (sky > 0.0)
    {
        float n = fbm(float2(m.x * 0.0011 - Time * 0.010, h * 15.0));      // feine Schleier ziehen langsam
        c *= 1.0 - 0.22 * smoothstep(0.38, 0.72, n) * smoothstep(0.03, 0.16, h) * (1.0 - smoothstep(0.35, 0.75, h)) * sky;
    }
    else
    {
        const float fahrt = Time * 2.3;                                     // Leitlinien je Sekunde
        float2 v = float2(m.x - 1762.0, m.y - 1358.0);                      // Fluchtpunkt der Straße
        float a = v.y / max(-v.x, 1.0);
        bool wand = v.x < -170.0 && a > 0.095 && a < 0.222;
        if (m.y < 1530.0 && !wand && car < 0.5 && a < 0.110 && v.x < 0.0)   // Lichter der Stadt flimmern
            c *= 0.80 + 0.32 * sin(Time * (1.2 + 3.0 * hash12(cell)) + 40.0 * hash12(cell + 5.0));
        if (wand && car < 0.5)
        {
            float z = 1.0 / (0.0037 * (0.215 * -v.x - 12.0)), dz = z * z * 0.0037 * 0.215 * px * 0.8;
            float lampe = pow(0.5 + 0.5 * cos(6.2832 * (z + fahrt) / 3.0), 2.0);
            float fuge = abs(frac((z + fahrt) / 0.75) - 0.5) * 0.75;        // Plattenstöße
            c *= lerp(1.0, 0.68 + 0.72 * lampe, saturate(1.2 - dz));
            c *= 1.0 - 0.40 * (1.0 - smoothstep(0.0, 0.035 + dz, fuge)) * saturate(1.0 - dz * 2.5);
        }
        else if (car > 0.5)
        {
            float x = lerp(1720.0, 560.0, frac(fahrt / 3.0));               // Laternen wandern über den Lack
            float g = exp(-pow((m.x - x - (m.y - 1550.0) * 0.4) / 150.0, 2.0));
            float rot = step(c.g * 1.7, c.r), hell = smoothstep(0.10, 0.30, c.g);
            c *= lerp(1.0, 0.62 + 1.25 * g, hell * (1.0 - rot));
            c += float3(0.085, 0.060, 0.042) * g * (1.0 - hell) * smoothstep(1700.0, 1500.0, m.y);
        }
        else if (v.y > 14.0)
        {
            float z = 1.0 / (0.0037 * max(m.y - 1370.0, 6.0)), dz = z * z * 0.0037 * px;
            float2 g = float2(v.x / v.y * 9.0, (z + fahrt) * 2.6);          // Asphalt läuft unter dem Auto durch
            float n = vnoise(g) * 0.6 + vnoise(g * float2(2.7, 2.1) + 7.0) * 0.4;
            c *= 1.0 + 0.75 * (n - 0.5) * saturate(1.3 - dz * 2.0) * smoothstep(14.0, 60.0, v.y);
            float on = smoothstep(0.02 + dz * 0.5, 0.0, abs(frac(z + fahrt) - 0.5) - 0.20);
            float y = m.y, x = y < 1433.0 ? lerp(1493.0, 1502.0, saturate((y - 1412.0) / 21.0))
                             : y < 1453.0 ? lerp(1502.0, 1499.0, (y - 1433.0) / 20.0)
                             : y < 1488.0 ? lerp(1499.0, 1475.0, (y - 1453.0) / 35.0) : 1475.0 - (y - 1488.0) * 1.15;
            float b = max(px * 0.45, 2.0 + (y - 1412.0) * 0.07), cover = min(1.0, (2.5 + (y - 1412.0) * 0.07) / b);
            if (y > 1412.0 && y < 1560.0) c = lerp(c, float3(0.86, 0.96, 0.98), on * cover * smoothstep(1420.0, 1445.0, y) * smoothstep(b * 1.25, b * 0.75, abs(m.x - x)));
            if (y > 1800.0) c = lerp(c, float3(0.50, 0.46, 0.52), on * smoothstep(15.0, 9.0, abs(m.x - (1617.0 - (y - 1839.0) * 0.397))) * smoothstep(1800.0, 1850.0, y));
        }
        // Auspuffflammen und ihr Schein auf der Straße
        if (m.x > 540.0 && m.x < 1140.0 && m.y > 1590.0)
        {
            float e = AbBurst(Time), l = Lod(px);
            if (e > 0.0)
            {
                float3 f = max(AbPuff(m, float2(906.0, 1668.0), e, 640.0, l), AbPuff(m, float2(1012.0, 1672.0), e, 912.0, l));
                c = c * (1.0 - saturate(f.b)) + f * 1.10;
                if (m.y > 1780.0 && m.y < 1978.0 && m.x > 602.0 && m.x < 1128.0)
                    c += PartsTex.SampleLevel(Lin, (m - float2(600.0, 1600.0) + float2(1515.0, 0.0)) / float2(2048.0, 1024.0), l).rgb * e * (0.8 + 0.4 * vnoise(float2(Time * 14.0, 2.0)));
                float2 r = (m - float2(900.0, 1700.0)) / float2(170.0, 110.0);
                c += float3(0.01, 0.07, 0.13) * e * exp(-dot(r, r));
            }
        }
    }

    // Jets: groß links, klein in der Ferne rechts; beide schweben leicht
    float2 q = (m - float2(1040.0, 560.0 + 6.0 * sin(Time * 0.7) + 2.0 * sin(Time * 1.9))) / 1.14667 + float2(750.0, 215.5);
    AbJet(q, px / 1.14667, 0.0, c, sky);
    q = mul(rot(0.0698), m - float2(3120.0, 640.0 + 5.0 * sin(Time * 0.55 + 2.0))) / 0.53333 + float2(750.0, 215.5);
    AbJet(q, px / 0.53333, 1.0, c, sky);

    float v1 = max(c.r, max(c.g, c.b)), L = dot(c, float3(0.2126, 0.7152, 0.0722)) * 0.6 + v1 * 0.4;
    float r0 = hash12(cell * 1.7);
    float star = step(0.9965, hash12(cell + 11.0)) * smoothstep(0.45, 0.85, h) * (0.35 + 0.65 * r0) * (0.75 + 0.25 * sin(Time * (0.6 + r0) + r0 * 50.0));
    if (star > 0.05 && L < 0.2 && sky > 0.9) { col = float3(0.75, 0.85, 1.0) * star; glyph = pick(RAMP2, star * 0.8); return; }
    if (sky > 0.5)
    {
        float s = v1 * 1.35 + j * 0.14;                                     // weiche Übergänge statt Stufen
        if (s < 0.03) { col = c * 0.8; glyph = 0.0; return; }
        glyph = pick(RAMP0, s); col = c * 1.75 + c / max(v1, 1e-3) * 0.03; return;
    }
    c *= 1.0 + 0.45 * saturate(1.0 - L * 2.5);
    if (L < 0.012) { col = c; glyph = 0.0; return; }
    glyph = pick(RAMP1, pow(saturate(L * 1.05), 0.74) + 0.02 + j * (0.05 + 0.10 * saturate(1.0 - L * 4.0)));
    col = c * 1.75 + 0.004;
}
#endif

#if SCENE == 6
// ---------------------------------------------------------------- Szene 6: Top Gun – WanGP-Video
// Das Video wird bildfüllend und ohne Verzerrung dargestellt. Auf einem Monitor
// wird seitlich beschnitten; auf einer breiten Gesamtfläche oben/unten.
Texture2DArray<float>  VideoY  : register(t2);
Texture2DArray<float2> VideoUV : register(t3);

float3 TopGunNv12ToRgb(float y, float2 uv)
{
    y = (y - 16.0 / 255.0) * (255.0 / 219.0);
    uv = (uv - 128.0 / 255.0) * (255.0 / 224.0);
    return saturate(float3(y + 1.5748 * uv.y,
                           y - 0.1873 * uv.x - 0.4681 * uv.y,
                           y + 1.8556 * uv.x));
}

void Scene(float2 p, float2 cell, out float3 col, out float glyph)
{
    float screenAspect = CanvasSize.x / max(CanvasSize.y, 1.0);
    float imageAspect = VideoSize.x / max(VideoSize.y, 1.0);
    float2 uv = float2(p.x / max(screenAspect, 0.001), p.y);

    // Cover: Seitenverhältnis erhalten, Überstand mittig beschneiden.
    if (screenAspect > imageAspect)
    {
        float visibleY = imageAspect / screenAspect;
        uv.y = (uv.y - 0.5) * visibleY + 0.5;
    }
    else
    {
        float visibleX = screenAspect / imageAspect;
        uv.x = (uv.x - 0.5) * visibleX + 0.5;
    }
    float2 halfTexel = 0.5 / max(VideoSize, float2(1.0, 1.0));
    // Oberste Quellzeilen auslassen: verhindert den durchgehenden Streifen am oberen Bildrand.
    uv.y = min(uv.y + 4.0 / max(VideoSize.y, 1.0), 1.0 - halfTexel.y);
    uv = clamp(uv, halfTexel, 1.0 - halfTexel);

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
    float3 c = TopGunNv12ToRgb(y, chroma);

    // Natürliche Farbwiedergabe – keine Neon-Verstärkung.
    float lum = dot(c, float3(0.2126, 0.7152, 0.0722));
    float jitter = hash12(cell + 0.5) - 0.5;
    if (lum < 0.010) { col = c; glyph = 0.0; return; }
    float ramp = pow(saturate(lum * 1.12), 0.82) + 0.025
               + jitter * (0.04 + 0.055 * saturate(1.0 - lum * 3.0));
    glyph = pick(RAMP1, ramp);
    col = c * 1.62 + 0.002;
}
#endif

#if SCENE == 7
// ---------------------------------------------------------------- Szene 7: Quallen – komplett berechnet
// RAMP0 Schirm ".:-=+*#%@" (dünn bis dicht), RAMP1 Fäden ".:|(){}", RAMP2 Mundarme "%8", RAMP3 Meeresschnee und Plankton ".'+*"
//
// Lila Quallen ziehen schräg von links unten nach rechts oben über die ganze Fläche. Der Schirm zeigt in
// Schwimmrichtung, die Fäden hängen nach links unten. Bei jedem Zusammenziehen wird der Schirm schmaler
// und länger und die Qualle macht einen Schub. Kleine Quallen sind weiter weg: dunkler und langsamer.
// Dahinter fast nur Schwarz, mit leisem Meeresschnee und ab und zu einem glimmenden Planktonpunkt.
#define JF_N      64      // so viele Quallen sind unterwegs, etwa ein Drittel davon ist gleichzeitig zu sehen
#define JF_LEN    4.0     // Länge der Fäden (in Schirmgrößen)
#define JF_SMIN   0.017   // kleinste und größte Qualle (Anteil der Bildhöhe)
#define JF_SMAX   0.14
#define JF_PULSE  2.0     // Pulsschläge (Bogenmaß je Sekunde)

static const float2 JF_F = float2(0.7880, -0.6157);   // Schwimmrichtung: 38° nach rechts oben
static const float2 JF_N2 = float2(0.6157, 0.7880);   // quer dazu

// Ort, Größe, Tiefe und Pulsstand der Qualle i
void JellyAt(int i, out float2 pos, out float s, out float dep, out float k, out float ph)
{
    float fi = (float)i;
    float hs = hash12(float2(fi, 14.0));
    s = JF_SMIN + (JF_SMAX - JF_SMIN) * pow(hs, 1.6);
    dep = saturate(0.25 + 0.75 * s / JF_SMAX);
    ph = hash12(float2(fi, 17.0)) * 6.2832;
    float w = Time * JF_PULSE + ph;
    k = 0.5 - 0.5 * cos(w);                                       // 0 = entspannt, 1 = ganz zusammengezogen
    // Tempo (0,3 + 1,1 k) mal Grundtempo, aufintegriert
    float base = (0.4 + 0.6 * s / JF_SMAX) * s;
    float dist = base * (0.85 * Time - 0.55 * sin(w) / JF_PULSE);
    float aspect = CanvasSize.x / max(CanvasSize.y, 1.0);
    float m = s * (JF_LEN + 1.5);
    float a0 = JF_F.y - m;                                        // Strecke entlang der Richtung, die die Fläche abdeckt
    float len = aspect * JF_F.x + 0.6157 + 2.0 * m;
    float q = dist / len + hash12(float2(fi, 15.0));
    float lap = floor(q);
    float along = a0 + frac(q) * len;
    float across = hash12(float2(fi * 3.1 + lap, 16.0)) * (aspect * JF_N2.x + JF_N2.y);
    pos = JF_F * along + JF_N2 * across;
}

void Scene(float2 p, float2 cell, out float3 col, out float glyph)
{
    col = 0.0; glyph = 0.0;
    float best = -1.0;
    float cellP = 0.5 * (CellSize.x + CellSize.y) / max(CanvasSize.y, 1.0);
    float h2 = hash12(cell + 0.37);

    // --- Hintergrund: Meeresschnee (drei Tiefen, sinkt zellweise) und Plankton
    [unroll] for (int L = 0; L < 3; L++)
    {
        float v = 0.012 + 0.014 * L;                                   // Sinktempo (Bildhöhen je Sekunde)
        float yy = cell.y - floor(Time * v / (CellSize.y / max(CanvasSize.y, 1.0)));
        float h = hash12(float2(cell.x + 913.0 * L, yy));
        if (h < 0.0022)
        {
            float b = (0.18 + 0.14 * L) * 0.6;
            col = float3(0.67, 0.65, 0.78) * b;
            glyph = RAMP3.x + (L == 2 ? 1.0 : 0.0);
            best = 0.0;
        }
    }
    {
        float2 blk = floor(cell / 24.0);
        float per = 8.0 + 14.0 * hash12(blk + 3.3);
        float t0 = Time + hash12(blk + 8.1) * 30.0;
        float ep = floor(t0 / per), qq = frac(t0 / per);
        float2 at = blk * 24.0 + floor(float2(hash12(blk + ep * 1.7), hash12(blk + ep * 2.9 + 4.0)) * 24.0);
        if (hash12(blk + ep * 0.37 + 11.0) < 0.65 && all(abs(cell - at) < 0.5) && qq < 0.12)
        {
            float g = sin(qq / 0.12 * PI);
            if (g > 0.05) { col = float3(0.35, 0.90, 0.86) * g * 0.55; glyph = RAMP3.x + (g > 0.6 ? 3.0 : 2.0); best = 0.0; }
        }
    }

    // --- Quallen: die nächste (größte) gewinnt
    [loop] for (int i = 0; i < JF_N; i++)
    {
        float2 pos; float s, dep, k, ph;
        JellyAt(i, pos, s, dep, k, ph);
        if (dep <= best) continue;
        float2 d = p - pos;
        float w = dot(d, JF_F) / s, u = dot(d, JF_N2) / s;
        if (w < -JF_LEN - 0.6 || w > 1.0 || abs(u) > 1.2) continue;

        float bw = 0.6 - 0.14 * k, bh = 0.58 + 0.17 * k, cut = -(0.42 - 0.08 * k) * bh;
        float wn = w / bh, taper = 1.0 - 0.18 * max(0.0, -wn);
        float r = length(float2(u / (bw * taper), wn));
        float fr = cut - 0.05 * bh * abs(sin(u * 14.0 + Time));
        float shade = dep * (0.85 + 0.15 * h2);

        if (r < 1.0 && w > fr)
        {
            // Schirm als durchscheinende Kuppel: Normale aus der Lage im Schirm, Licht von vorne oben
            float2 q2 = float2(u / (bw * taper), wn);
            float3 nrm = float3(q2, sqrt(saturate(1.0 - dot(q2, q2))));
            float3 Ld = normalize(float3(-0.45, 0.65, 0.62));
            float diff = saturate(dot(nrm, Ld));
            // Reflexion als Lichtbogen nahe dem oberen Rand, dazu ein kleiner Glanzpunkt
            float spec = pow(saturate(dot(nrm, normalize(float3(-0.35, 0.82, 0.45)))), 16.0)
                       + 0.5 * pow(saturate(dot(nrm, normalize(float3(-0.55, 0.45, 0.70)))), 60.0);
            float fres = pow(1.0 - nrm.z, 2.2);                        // Rand leuchtet: Outline
            // tiefes Pink unten, Magenta oben; feine Kanäle von der Spitze zum Saum
            float3 deep = lerp(float3(0.46, 0.05, 0.40), float3(0.80, 0.13, 0.60), saturate(wn * 0.6 + 0.55));
            float canal = 0.82 + 0.18 * cos(atan2(u, max(wn + 0.6, 0.01)) * 9.0);
            float3 c = deep * (0.66 + 0.40 * diff) * canal + float3(0.11, 0.02, 0.09) * nrm.z   // Mitte heller, nicht durchsichtig
                     + float3(1.00, 0.36, 0.82) * fres * 0.95
                     + float3(1.00, 0.86, 1.00) * spec * 1.25;
            // Saum: heller, gewellter Rand unten
            if (w < fr + 0.07 * bh) c = lerp(c, float3(0.98, 0.45, 0.86), 0.55);
            float lum = max(c.r, c.b);
            col = c * shade * 1.35;
            glyph = pick(RAMP0, saturate(lum * 0.95) * (0.6 + 0.4 * dep) + (h2 - 0.5) * 0.08);
            best = dep;
            continue;
        }
        if (w >= fr) continue;

        // Fäden: sieben Stränge, die mittleren hell und kräftig, die äußeren schwächer
        float len = fr - w;
        float th = max(0.045, 0.55 * cellP / s);
        bool hit = false;
        [unroll] for (int q = -3; q <= 3; q++)
        {
            float fq = (float)q;
            float a = len * 2.6 - Time * 2.4 + fq * 1.3 + ph;
            float uk = fq * 0.12 * (bw / 0.5) * (1.0 + len * 0.12) + sin(a) * 0.11 * len;
            float wid = th * (1.25 - 0.12 * abs(fq));
            if (!hit && abs(u - uk) < wid && len < JF_LEN * (0.7 + 0.3 * hash12(float2(fq, i))))
            {
                float sl = cos(a) * 0.29 * len, fade = 1.0 - len / JF_LEN;
                float strand = 1.0 - 0.22 * abs(fq);                  // Mitte 1, außen 0,34
                float n = abs(sl) < 0.25 ? (h2 > 0.5 ? 1.0 : 2.0) : sl > 0.0 ? (h2 > 0.7 ? 6.0 : 4.0) : (h2 > 0.7 ? 5.0 : 3.0);
                if (fade < 0.15) n = 0.0;
                col = float3(0.88, 0.80, 1.0) * (0.35 + 0.6 * fade) * strand * shade * 1.7;
                glyph = RAMP1.x + n;
                best = dep;
                hit = true;
            }
        }
        if (hit) continue;
        // Mundarme: kurz, dicht, rosa
        float ua = sin(len * 4.0 - Time * 3.0 + ph) * 0.06;
        if (len < 1.3 && abs(u - ua) < 0.11)
        {
            col = float3(0.94, 0.47, 0.90) * (0.7 * (1.0 - len / 1.3) + 0.2) * shade * 1.5;
            glyph = RAMP2.x + (h2 > 0.5 ? 0.0 : 1.0);
            best = dep;
        }
    }
}
#endif

#if SCENE == 8
// ---------------------------------------------------------------- Szene 8: Winternacht – komplett berechnet
// RAMP0 Mond und Schnee ".:-=+*#%@", RAMP1 Tannen ".:=+#%/\" (Schrägstriche für die Astspitzen), RAMP2 Flocken ".'+*", RAMP3 Sterne ".+"
//
// Oben rechts ein großer, heller Mond mit Hof. Unten drei Reihen sanfter Schneehügel (hinten dunkler und blauer),
// auf denen ein paar Tannen stehen. Es schneit in drei Tiefen, die vorderste Schicht fällt vor der Landschaft.
#define WN_R 0.15                                                  // Mondradius (Anteil der Bildhöhe)

float WnHill(int L, float x)
{
    float fl = (float)L;
    float base = 0.80 + 0.06 * fl;
    float amp = 0.06 - 0.01 * fl;
    float fq = 1.8 + 0.6 * fl;
    float w = 0.55 * sin(x * fq + 1.7 * fl + 0.4) + 0.30 * sin(x * fq * 2.3 + 4.1 * fl + 1.0)
            + 0.6 * (vnoise(float2(x * fq * 0.8 + 9.0 * fl, 2.0 * fl)) - 0.5);
    return base - amp * w;
}

// Zusatz links: 0 = nichts, 1 = Hirsch auf dem hinteren Hügel, 2 = Holzhütte mit Rauch
#ifndef WN_EXTRA
#define WN_EXTRA 2
#endif

float WnCap(float2 q, float2 a, float2 b, float r)
{
    float2 pa = q - a, ba = b - a;
    float h = saturate(dot(pa, ba) / dot(ba, ba));
    return length(pa - ba * h) - r;
}

float WnEl(float2 q, float2 r) { return (length(q / r) - 1.0) * min(r.x, r.y); }

// Hirsch im Profil, Blick nach rechts; Maße in Schulterhöhen, y nach oben. a = wie weit der Kopf gesenkt ist (Bogenmaß)
float WnDeer(float2 q, float a, float lw)
{
    float d = WnEl(q - float2(0.0, 0.63), float2(0.40, 0.15));            // Rumpf
    d = min(d, WnEl(q - float2(0.26, 0.66), float2(0.15, 0.19)));          // Brust
    d = min(d, WnEl(q - float2(-0.30, 0.67), float2(0.15, 0.16)));         // Keule
    d = min(d, WnCap(q, float2(0.27, 0.55), float2(0.30, 0.0), lw));       // Vorderbeine
    d = min(d, WnCap(q, float2(0.18, 0.55), float2(0.15, 0.0), lw));
    d = min(d, WnCap(q, float2(-0.27, 0.60), float2(-0.35, 0.30), lw * 1.5)); // Hinterbeine mit Sprunggelenk
    d = min(d, WnCap(q, float2(-0.35, 0.30), float2(-0.30, 0.0), lw));
    d = min(d, WnCap(q, float2(-0.37, 0.60), float2(-0.45, 0.30), lw * 1.5));
    d = min(d, WnCap(q, float2(-0.45, 0.30), float2(-0.41, 0.0), lw));
    d = min(d, WnCap(q, float2(-0.43, 0.76), float2(-0.47, 0.68), 0.03));  // Wedel
    // Hals, Kopf und Geweih drehen sich um den Halsansatz
    float2 pv = float2(0.32, 0.70);
    float2 h = pv + mul(rot(a), q - pv);
    d = min(d, WnCap(h, float2(0.33, 0.72), float2(0.47, 0.93), 0.085));   // Hals
    d = min(d, WnCap(h, float2(0.45, 0.97), float2(0.68, 0.88), 0.065));   // Kopf
    d = min(d, WnCap(h, float2(0.43, 1.01), float2(0.32, 1.07), max(0.03, lw * 0.8))); // Ohr
    return d;
}

// Geweih (gleiche Drehung wie der Kopf), weit ausladend mit mehreren Sprossen
float WnAntler(float2 q, float a, float lw)
{
    float2 pv = float2(0.32, 0.70);
    float2 h = pv + mul(rot(a), q - pv);
    float aw = lw * 0.8, d = 1e3;
    [unroll] for (int s = 0; s < 2; s++)
    {
        float2 o = float2(-0.07 * s, 0.01 * s);                            // zweite Stange etwas dahinter
        d = min(d, WnCap(h, o + float2(0.48, 1.00), o + float2(0.40, 1.22), aw));
        d = min(d, WnCap(h, o + float2(0.40, 1.22), o + float2(0.26, 1.42), aw));
        d = min(d, WnCap(h, o + float2(0.26, 1.42), o + float2(0.20, 1.62), aw));
        d = min(d, WnCap(h, o + float2(0.46, 1.06), o + float2(0.62, 1.12), aw)); // Augsprosse nach vorn
        d = min(d, WnCap(h, o + float2(0.40, 1.22), o + float2(0.55, 1.34), aw)); // Mittelsprosse
        d = min(d, WnCap(h, o + float2(0.29, 1.38), o + float2(0.38, 1.56), aw)); // Krone
        d = min(d, WnCap(h, o + float2(0.22, 1.55), o + float2(0.12, 1.66), aw));
    }
    return d;
}

void WnDeerDraw(float2 p, float cellP, float h2, inout float3 col, inout float glyph)
{
    const float S = 0.125, X0 = 0.56;
    float2 q = float2(p.x - X0, WnHill(0, X0) + 0.02 * S - p.y) / S;
    if (q.x < -0.7 || q.x > 0.95 || q.y < -0.05 || q.y > 1.80) return;
    // alle 28 s senkt er für ein paar Sekunden den Kopf in den Schnee
    float tc = fmod(Time + 9.0, 28.0);
    float a = 1.35 * (smoothstep(0.0, 2.5, tc) - smoothstep(9.0, 11.5, tc));
    float lw = max(0.03, 0.45 * cellP / S);
    float d = WnDeer(q, a, lw);
    float dA = WnAntler(q, a, lw);
    if (dA < 0.0 && dA < d)
    {
        col = float3(0.80, 0.74, 0.62) * 0.85;
        glyph = pick(RAMP0, 0.62 + 0.2 * h2);
        return;
    }
    if (d > 0.0) return;
    float e = 0.02;
    float2 n = normalize(float2(WnDeer(q + float2(e, 0.0), a, lw) - d, WnDeer(q + float2(0.0, e), a, lw) - d) + 1e-5);
    float rim = saturate((d + 0.9 * cellP / S) / (0.9 * cellP / S)) * saturate(dot(n, normalize(float2(0.55, 0.85))) * 1.6);
    float3 fill = float3(0.36, 0.29, 0.23) * (0.80 + 0.20 * h2);
    col = lerp(fill, float3(0.85, 0.86, 0.95), rim * 0.8);
    glyph = rim > 0.35 ? pick(RAMP0, 0.60 + 0.4 * rim) : pick(float2(RAMP1.x, 6.0), 0.72 + 0.28 * h2);
}

// Blockhütte als kleines 3D-Modell, schräg von rechts vorne und leicht von oben gesehen, per Raymarching in Zeichen umgesetzt.
// Maße in Hüttenbreiten: Wände x ±0,5, z ±0,62, Höhe 0,4; Satteldach mit First entlang z, Kamin auf der rechten Dachseite.
static const float2 WN_RN = float2(0.604, 0.797);                       // Normale der Dachfläche (x, y), Neigung ca. 37°

float WnHutSdf(float3 q, out int mat)
{
    float3 b = abs(q - float3(0.0, 0.2, 0.0)) - float3(0.5, 0.2, 0.62);
    float dWall = length(max(b, 0.0)) + min(max(b.x, max(b.y, b.z)), 0.0);
    float pl = dot(float2(abs(q.x), q.y), WN_RN) - dot(float2(0.64, 0.36), WN_RN);
    float dRoof = max(max(pl, 0.36 - q.y), abs(q.z) - 0.74);
    float3 c = abs(q - float3(0.24, 0.72, 0.22)) - float3(0.075, 0.24, 0.075);
    float dChim = length(max(c, 0.0)) + min(max(c.x, max(c.y, c.z)), 0.0);
    float d = min(dWall, min(dRoof, dChim));
    mat = d == dChim ? 3 : d == dRoof ? (pl > -0.075 ? 2 : 1) : 0;    // 0 Wand, 1 Giebel, 2 Schnee auf dem Dach, 3 Kamin
    return d;
}

void WnHutDraw(float2 p, float cellP, float h2, inout float3 col, inout float glyph)
{
    const float S = 0.10, X0 = 0.42;
    float2 uv = float2(p.x - X0, WnHill(1, X0) + 0.03 * S - p.y) / S;
    // Kamera: von rechts vorne (27°) und etwas von oben (10°), parallel projiziert
    const float yaw = 0.48, pitch = 0.03;
    float3 F = normalize(float3(-sin(yaw) * cos(pitch), -sin(pitch), cos(yaw) * cos(pitch)));
    float3 R = normalize(cross(float3(0.0, 1.0, 0.0), F));
    float3 U = cross(F, R);
    float flick = 0.88 + 0.12 * vnoise(float2(Time * 3.0, 1.7)) + 0.05 * sin(Time * 11.0);
    float3 warm = float3(1.00, 0.62, 0.24);

    // warmer Schein um das Vorderfenster, auch auf dem Schnee davor
    float3 wP = float3(0.2, 0.2, -0.62);
    float2 wS = float2(dot(wP, R), dot(wP, U));
    col += warm * 0.22 * flick * exp(-length(uv - wS) / 0.30);

    // Rauch aus dem Kamin: steigt auf, wird breiter, zieht nach links und löst sich auf
    float3 cP = float3(0.24, 0.97, 0.22);
    float2 cS = float2(dot(cP, R), dot(cP, U));
    float s = uv.y - cS.y;
    if (s > 0.0 && s < 3.0)
    {
        float cx = cS.x - 0.25 * s - 0.06 * s * s + 0.07 * sin(s * 2.5 - Time * 0.7);
        float u = (uv.x - cx) / (0.07 + 0.2 * s);
        float puff = fbm3(float2(uv.x * 3.0 + Time * 0.12, uv.y * 2.4 - Time * 0.5));
        float den = saturate(1.0 - u * u) * (0.35 + 0.9 * (puff - 0.35)) * saturate(1.0 - s / 2.8) * (1.0 - 0.3 * saturate(s / 2.8));
        if (den > 0.06)
        {
            col = float3(0.62, 0.66, 0.78) * saturate(den * 1.8) * 0.8;
            glyph = pick(float2(RAMP0.x, 4.0), den * 2.2);
        }
    }

    if (abs(uv.x) > 1.2 || uv.y < -0.4 || uv.y > 1.4) return;
    float3 ro = -F * 4.0 + R * uv.x + U * uv.y;
    float t = 0.0, d = 1.0;
    int mat = 0;
    [loop] for (int i = 0; i < 48; i++)
    {
        d = WnHutSdf(ro + F * t, mat);
        if (d < 0.002 || t > 8.0) break;
        t += d;
    }
    if (d > 0.01) return;
    float3 q = ro + F * t;
    if (q.y < -0.02) return;                                               // unter dem Boden: nichts zeichnen
    int m2;
    const float e = 0.003;
    float3 n = normalize(float3(
        WnHutSdf(q + float3(e, 0, 0), m2) - WnHutSdf(q - float3(e, 0, 0), m2),
        WnHutSdf(q + float3(0, e, 0), m2) - WnHutSdf(q - float3(0, e, 0), m2),
        WnHutSdf(q + float3(0, 0, e), m2) - WnHutSdf(q - float3(0, 0, e), m2)));
    float3 L = normalize(float3(0.75, 0.55, 0.2));                         // Mondlicht von rechts oben
    float diff = saturate(dot(n, L));
    float amb = 0.30 + 0.12 * n.y;

    bool snow = mat == 2 || (mat == 3 && n.y > 0.6) || (mat == 0 && q.y < 0.05 + 0.025 * sin(q.x * 17.0 + q.z * 11.0));
    if (snow)
    {
        float b = (amb + 0.55 * diff) * (0.85 + 0.3 * vnoise(q.xz * 14.0));
        col = float3(0.80, 0.86, 1.00) * b * 0.85;
        glyph = pick(RAMP0, 0.25 + 0.55 * b + (h2 - 0.5) * 0.10);
        return;
    }
    if (mat == 3)                                                          // Kamin aus Stein
    {
        col = float3(0.42, 0.40, 0.42) * (amb + 0.7 * diff);
        glyph = pick(float2(RAMP1.x, 6.0), 0.6 + 0.3 * diff);
        return;
    }
    // Fenster vorne und an der rechten Seite, warm und mit Sprossenkreuz
    float2 wq = float2(1e3, 1e3);
    if (n.z < -0.7) wq = abs(float2(q.x - 0.2, q.y - 0.2)) / float2(0.13, 0.09);
    if (n.x > 0.7) wq = abs(float2(q.z + 0.1, q.y - 0.2)) / float2(0.15, 0.09);
    if (all(wq < 1.0))
    {
        bool bar = wq.x < 0.12 || wq.y < 0.14;
        col = bar ? float3(0.25, 0.14, 0.07) : warm * 1.2 * flick;
        glyph = bar ? RAMP1.x + 3.0 : pick(RAMP0, 0.9 + (h2 - 0.5) * 0.1);
        return;
    }
    if (n.z < -0.7 && q.x > -0.36 && q.x < -0.14 && q.y < 0.32 && mat == 0) // Tür
    {
        col = float3(0.15, 0.09, 0.05) * (amb + 0.5 * diff);
        glyph = pick(float2(RAMP1.x, 6.0), 0.55);
        return;
    }
    // Holz: Balkenlagen mit dunklen Fugen, rechts vom Mond angestrahlt
    float lg = frac(q.y / 0.08);
    float3 wood = float3(0.46, 0.29, 0.17) * (amb + 0.85 * diff) * (lg < 0.22 ? 0.5 : 0.9 + 0.2 * h2);
    if (n.y < -0.5) wood *= 0.4;                                            // Unterseite der Dachkante
    col = wood * 1.45;
    glyph = lg < 0.22 ? RAMP1.x + 2.0 : pick(float2(RAMP1.x, 6.0), 0.60 + 0.4 * saturate(diff + 0.2));
}
void Scene(float2 p, float2 cell, out float3 col, out float glyph)
{
    col = 0.0; glyph = 0.0;
    float aspect = CanvasSize.x / max(CanvasSize.y, 1.0);
    float cellP = 0.5 * (CellSize.x + CellSize.y) / max(CanvasSize.y, 1.0);
    float cellH = CellSize.y / max(CanvasSize.y, 1.0), cellW = CellSize.x / max(CanvasSize.y, 1.0);
    float h2 = hash12(cell + 0.37);
    float2 mc = float2(aspect * 0.70, 0.25);
    float r = length(p - mc);

    // --- Himmel: leise Sterne, Mondhof, Mond
    col = float3(0.02, 0.03, 0.06) * saturate(p.y * 1.2);
    float hs = hash12(cell * 1.31 + 5.0);
    if (hs < 0.0009 && r > WN_R * 1.6 && p.y < 0.62)
    {
        float tw = 0.5 + 0.5 * sin(Time * (0.8 + 2.0 * h2) + h2 * 40.0);
        col = float3(0.70, 0.75, 0.95) * (0.10 + 0.16 * tw);
        glyph = RAMP3.x + (hs < 0.00015 ? 1.0 : 0.0);
    }
    if (r >= WN_R)
        col += float3(0.50, 0.58, 0.80) * 0.45 * exp(-(r - WN_R) / 0.10);
    else
    {
        float2 q = (p - mc) / WN_R;
        float nz = sqrt(saturate(1.0 - dot(q, q)));
        float mare = smoothstep(0.42, 0.72, fbm(q * 1.8 + 4.0));
        float crat = smoothstep(0.62, 0.80, fbm(q * 6.0 + 11.0));
        float lum = (0.62 + 0.38 * pow(nz, 0.5)) * (1.0 - 0.32 * mare) * (1.0 - 0.18 * crat);
        col = float3(1.00, 0.96, 0.86) * lum * 1.15;
        glyph = pick(RAMP0, lum * 0.98 + (h2 - 0.5) * 0.06);
    }

    // --- Schneefall hinter der Landschaft (zwei ferne Schichten), vordere Schicht kommt am Schluss
    [unroll] for (int F = 0; F < 2; F++)
    {
        float yy = cell.y - floor(Time * (0.022 + 0.022 * F) / cellH);
        float dx = Time * 0.006 * (1.0 + F) + 0.015 * sin(Time * 0.5 + F * 2.0 + yy * 0.07);
        float xx = cell.x - floor(dx / cellW);
        if (hash12(float2(xx + 517.0 * F, yy)) < (F == 0 ? 0.016 : 0.011))
        {
            col = float3(0.80, 0.85, 1.00) * (0.38 + 0.22 * F);
            glyph = RAMP2.x + (float)F;
        }
    }

    // --- Hügel von hinten nach vorne, jede Reihe mit ihren Tannen
    [unroll] for (int L = 0; L < 3; L++)
    {
        float fl = (float)L;
        float far = 0.62 + 0.19 * fl;                                  // hinten dunkler
        float y = WnHill(L, p.x);
        if (p.y > y)
        {
            float slope = (WnHill(L, p.x + 0.01) - WnHill(L, p.x - 0.01)) / 0.02;
            float lit = saturate(0.55 + 2.2 * slope);                 // zum Mond (rechts oben) geneigt = heller
            float d = p.y - y;
            float crest = exp(-d / (0.9 * cellP));                    // helle Kante oben
            float body = 0.60 + 0.40 * exp(-d / 0.045);
            float drift = fbm3(float2(p.x * 7.0 - p.y * 3.0 + 5.0 * fl, p.y * 45.0));   // vom Wind gezogene Rippel
            float moonish = 0.18 * exp(-pow((p.x - mc.x) / 0.7, 2.0));
            float3 c = float3(0.60, 0.68, 0.90) * (0.36 + 0.55 * lit + moonish) * body * (0.60 + 0.9 * drift * drift) * far
                     + float3(0.90, 0.94, 1.00) * crest * 0.70 * far;
            float lum = max(c.b, c.g);
            col = c;
            glyph = pick(RAMP0, lum * 0.80 + (h2 - 0.5) * 0.10);
            // Glitzern: einzelne Zellen blitzen kurz auf
            float ep = floor(Time * 0.8 + h2 * 13.0);
            if (hash12(cell + ep * 0.173) < 0.004 * far)
            {
                col = float3(0.92, 0.95, 1.0) * (0.55 + 0.35 * far);
                glyph = RAMP0.x + 5.0;
            }
        }
        // Tannen: bis zu vier je Reihe, vorne größer; halb verdeckte fallen weg
        [unroll] for (int j = 0; j < 4; j++)
        {
            float2 id = float2(j, L);
            float tx0 = (0.04 + 0.92 * hash12(id + 21.0)) * aspect;
            float sd = hash12(id + 23.0);
            float th = (0.10 + 0.055 * fl) * (0.75 + 0.5 * sd);
            float by = WnHill(L, tx0) + 0.06 * th;
            if (L < 2 && WnHill(L + 1, tx0) - by < 0.25 * th) continue;
            if (hash12(id + 29.0) < 0.35) continue;
            float tx = (p.x - tx0) / th, ty = (by - p.y) / th;
            if (ty < 0.0 || ty > 1.04 || abs(tx) > 0.44) continue;
            // Fichte: schlanke Spitze, viele hängende Astlagen, unregelmäßige, je Seite verschiedene Spitzen
            float t = saturate((ty - 0.05) / 0.95);
            float env = 0.33 * pow(1.0 - t, 0.85) + 0.015;              // Umriss: unten breit, oben spitz
            float side = tx > 0.0 ? 1.0 : 0.0;
            float n = 7.0 + 3.0 * sd;                                  // Zahl der Astlagen
            float droop = abs(tx) / max(env, 0.02) * 0.55;             // Astspitzen hängen nach unten
            float ph = frac(t * n + droop + vnoise(float2(t * n * 0.7, side * 9.0 + sd * 40.0)) * 0.5);
            float tier = 0.62 + 0.38 * (1.0 - ph);                     // jede Lage unten am breitesten
            float jag = 0.78 + 0.40 * vnoise(float2(ty * 46.0, side * 5.0 + fl * 11.0 + sd * 31.0));
            float wEdge = env * tier * jag;
            bool trunk = ty < 0.07 && abs(tx) < 0.022;
            bool crown = ty > 0.04 && abs(tx) < wEdge;
            if (!(trunk || crown)) continue;
            // Schnee liegt oben auf den Astlagen in Klumpen, zur Mondseite hin mehr
            float clump = vnoise(float2(tx * 34.0 + sd * 17.0, ty * 30.0));
            float snow = crown && ph > 0.55 && clump > 0.50 - 0.20 * side ? 1.0 : 0.0;
            float edge = saturate(1.0 - (wEdge - abs(tx)) / 0.05);    // Kante zum Mond hin angestrahlt
            float lumN = 0.30 + 0.20 * clump + 0.35 * edge * side + 0.15 * (1.0 - ph);
            float3 c = float3(0.16, 0.34, 0.33) * lumN * 1.3 * far;
            if (snow > 0.0)
            {
                c = float3(0.85, 0.90, 1.00) * (0.65 + 0.35 * side) * far;
                glyph = pick(RAMP0, 0.55 + 0.30 * clump + 0.15 * side);
            }
            else if (crown && edge > 0.55 && ph < 0.55) glyph = RAMP1.x + 6.0 + side;   // hängende Astspitzen: links Schrägstrich, rechts umgekehrt
            else
                glyph = pick(float2(RAMP1.x, 6.0), 0.45 + lumN * 0.6 + (h2 - 0.5) * 0.15);
            if (trunk && !crown) { c = float3(0.10, 0.08, 0.07) * far; glyph = RAMP1.x + 3.0; }
            col = c;
        }
#if WN_EXTRA == 1
        if (L == 0) WnDeerDraw(p, cellP, h2, col, glyph);
#elif WN_EXTRA == 2
        if (L == 1) WnHutDraw(p, cellP, h2, col, glyph);
#endif
    }

    // --- vorderste Flocken, vor allem
    {
        float yy = cell.y - floor(Time * 0.07 / cellH);
        float dx = Time * 0.02 + 0.03 * sin(Time * 0.7 + yy * 0.05);
        float xx = cell.x - floor(dx / cellW);
        float hf = hash12(float2(xx + 1999.0, yy));
        if (hf < 0.0075)
        {
            col = float3(0.95, 0.97, 1.0) * 1.15;
            glyph = RAMP2.x + 3.0;
        }
    }
}
#endif

#if SCENE >= 100 && defined(HAS_SCENE)
// ---------------------------------------------------------------- Motiv mit eigener Bewegung
// Bilder aus der .motiv-Datei (Farbe mit Alpha verrechnet, wenn das Motiv es so erwartet) und die Werkzeuge oben.
Texture2D PartsTex : register(t2);   // teile.png
Texture2D BaseTex  : register(t3);   // grund.png
//@MOTIV@
#endif

// ---------------------------------------------------------------- Ausgabe

#define CAM_PX Pad.xy   // Kamera-Verschiebung kommt von der App

#ifdef HAS_SCENE
// Uhr: je Zeichenzelle steht in UhrTex, wie viel davon Schrift ist (x) und ob sie zum Wochentag gehört (y). Die Buchstaben bestehen so aus denselben Zeichen
// wie das Bild; ringsum bleibt das Motiv unverändert. UHR_RAMP = Zeichensatz der Uhr, dünn nach dicht.
Texture2D<float2> UhrTex : register(t4);

void UhrZelle(float2 cell, inout float3 col, inout float glyph)
{
    float2 q = cell - UhrBox.xy;
    if (UhrBox.z < 1.0 || any(q < 0.0) || any(q >= UhrBox.zw)) return;
    float2 t = UhrTex.Load(int3(int2(q), 0));
    float m = t.x;
    if (m < 0.2) return;
    float2 look = t.y > 0.5 ? UhrLook.zw : UhrLook.xy;
    if (look.y > 0.5) { col *= 1.0 - look.x * m; return; }       // schwarz: Motiv an dieser Stelle abdunkeln
    glyph = pick(UHR_RAMP, 0.35 + 0.65 * m);
    col = lerp(col, float3(0.95, 0.95, 0.95), look.x * saturate(0.25 + m));
}

float4 PSScene(float4 pos : SV_Position) : SV_Target
{
    float2 cell = FirstCell + floor(pos.xy);
    float2 p = (cell + 0.5) * CellSize / CanvasSize.y;
    float3 col;
    float glyph;
    Scene(p, cell, col, glyph);
    UhrZelle(cell, col, glyph);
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
