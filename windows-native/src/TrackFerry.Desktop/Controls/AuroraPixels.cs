using TrackFerry.CoreBridge.Voice;

namespace TrackFerry.Desktop.Controls;

/// <summary>一束光此刻的样子，和它怎么随时间变。数值与网页 Aurora.tsx 一致。</summary>
internal sealed class AuroraLight(float start, float level, bool rim)
{
    public float T = start, Level = level, Heat, Dim, Show = rim ? 0 : 1, Glow = 1, Day;
    private float _run;

    private static float Near(float a, float b, float speed, float dt) => a + (b - a) * MathF.Min(1, dt * speed);

    public void Step(float dt, AnnounceMood mood, float heard, bool still)
    {
        var hearing = mood is AnnounceMood.Live or AnnounceMood.Cancel;
        var want = rim ? (hearing ? MathF.Max(.12f, heard) : 0)
            : hearing ? MathF.Max(.1f, heard) : mood == AnnounceMood.Off ? 0 : .12f + .05f * MathF.Sin(T * .9f);
        Level = Near(Level, want, want > Level ? (rim ? 16 : 18) : (rim ? 5 : 6), dt);
        Heat = Near(Heat, mood == AnnounceMood.Cancel ? 1 : 0, 9, dt);
        Dim = Near(Dim, mood == AnnounceMood.Off ? 1 : 0, 6, dt);
        if (rim)
        {
            Glow = Near(Glow, mood == AnnounceMood.Off ? 0 : mood == AnnounceMood.Idle ? .6f : 1, 5, dt);
            _run = MathF.Min(1, _run + dt / .85f);
            Show = 1 - (1 - _run) * (1 - _run);
        }
        if (!still) T += dt * (1 + Level * (rim ? 1 : 1.6f));
    }
}

/// <summary>
/// 传声的光：球和屏幕四周的算式与 web/src/voice/aurora.ts 的 ORB、RIM 对应，改一处要一起改。
/// 在小图上算好再由 Win2D 放大，各种显卡看起来一样。输出预乘的 BGRA。
/// </summary>
internal static class AuroraPixels
{
    private static readonly float[][] Silks = [[.08f, .46f, 1], [.06f, .86f, .56f], [1, .13f, .36f], [.56f, .26f, 1]];
    private static readonly float[][] Tones = [[1, .62f, .26f], [1, .38f, .52f], [.80f, .38f, 1], [.36f, .36f, 1], [.24f, .58f, 1]];
    private const float Tau = 6.28318f;

    private static float Smooth(float a, float b, float x)
    {
        var k = Math.Clamp((x - a) / (b - a), 0, 1);
        return k * k * (3 - 2 * k);
    }

    private static float Mix(float a, float b, float k) => a + (b - a) * k;
    private static byte Byte(float v) => (byte)(Math.Clamp(v, 0, 1) * 255 + .5f);

    private static float Silk(float x, float y, float n, float lift, float t)
    {
        var ends = MathF.Pow(MathF.Max(0, 1 - x * x * .86f), 1.2f);
        var a = ends * lift * (.56f * MathF.Sin(x * 1.5f + t * .62f + n * 1.9f) + .14f * MathF.Sin(x * 2.9f - t * .47f + n * 2.7f));
        var b = ends * lift * (.60f * MathF.Sin(x * 1.3f - t * .53f + n * 3.1f + 1.2f) + .12f * MathF.Sin(x * 3.1f + t * .71f + n));
        var wide = b - a;
        var half = MathF.Sqrt(wide * wide * .25f + .0028f);
        var u = (y - (a + b) * .5f) / half;
        var side = wide / MathF.Sqrt(wide * wide + .05f);
        var soft = (.055f + .035f * MathF.Sin(x * 2 + t * .4f + n)) / half;
        var over = 1 - Smooth(1 - MathF.Min(soft, .85f), 1 + soft * 1.3f, MathF.Abs(u));
        return over * (1 - .85f * Smooth(.1f, 1, .5f + .5f * u * side) * MathF.Abs(side)) * (.70f + .14f * MathF.Exp(-half * 6)) * Smooth(0, .3f, ends);
    }

    // 一行一行就地算，不用 Parallel.For：这在 Win2D 的 Draw 回调里跑，UI 线程一旦阻塞等别的线程，
    // COM 会在等待中把点击、布局等事件重入进来，XAML 发现自己在绘制中被重入就直接终止进程（0xc000027b）。
    // 光球 112×112、窗口四周最多约 200×120，单线程每帧几毫秒。
    private static void Rows(int count, Action<int> row)
    {
        for (var i = 0; i < count; i++) row(i);
    }

    public static void Orb(byte[] bgra, int side, AuroraLight v) => Rows(side, row =>
    {
        for (var col = 0; col < side; col++)
            OrbPixel(bgra.AsSpan((row * side + col) * 4, 4), (col + .5f) / side * 2 - 1, 1 - (row + .5f) / side * 2, 2f / side, v);
    });

    private static void OrbPixel(Span<byte> to, float x, float y, float px, AuroraLight v)
    {
        to.Clear();
        float t = v.T, r = .66f + .012f * MathF.Sin(t * .9f) + .03f * v.Level, d = MathF.Sqrt(x * x + y * y);
        if (d >= 1) return;
        float o = d - r, qx = x / r, qy = y / r, e = MathF.Min(d / r, 1);
        var inside = 1 - Smooth(-px, px, o);
        var angle = MathF.Atan2(qy, qx) - t * .22f;
        static float Lobe(float a) { var k = .5f + .5f * MathF.Cos(a); return k * k; }
        float rose = Lobe(angle - 2.7f), mint = Lobe(angle - .7f), blue = Lobe(angle + 1.4f);
        Span<float> stain = stackalloc float[3];
        Span<float> c = [.012f, .016f, .045f];
        for (var i = 0; i < 3; i++) stain[i] = Silks[2][i] * rose + Silks[1][i] * mint + Silks[0][i] * blue;
        if (inside > 0)
        {
            for (var i = 0; i < 3; i++) c[i] += stain[i] * (.10f + .34f * e * e * e);
            var lens = .86f + .26f * e * e;
            float sx = qx * lens, sy = qy * lens;
            (sx, sy) = (sx + .13f * MathF.Sin(sy * 2.3f + t * .41f), sy + .13f * MathF.Sin(sx * 2.1f - t * .36f + 1));
            (sx, sy) = (sx + .06f * MathF.Sin(sy * 4.1f - t * .57f + 2), sy + .06f * MathF.Sin(sx * 4.6f + t * .49f));
            float lift = .95f + .55f * v.Level, sum = 0;
            for (var n = 0; n < 4; n++)
            {
                var way = -.5f + n * .36f + .5f * MathF.Sin(t * .13f) + .22f * MathF.Sin(t * (.19f + .03f * n) + n * 2.2f);
                var (sin, cos) = MathF.SinCos(way);
                var m = Silk(cos * sx + sin * sy, -sin * sx + cos * sy, n, lift, t);
                sum += m;
                for (var i = 0; i < 3; i++)
                {
                    var glow = Mix(Silks[n][i], 1, .30f * m * m) * m * (.92f + .35f * v.Level);
                    c[i] = Mix(1 - (1 - c[i]) * (1 - Math.Clamp(glow, 0, 1)), MathF.Max(c[i], glow), .35f);
                }
            }
            var h2 = sx * sx * .64f + sy * sy * 1.3225f;
            var white = Smooth(1, 2.4f, sum) * .22f + MathF.Exp(-h2 / (.05f + .05f * v.Level)) * (.16f + .24f * v.Level) * Smooth(.1f, 1.2f, sum);
            var shade = .55f + .45f * Smooth(0, .55f, MathF.Sqrt(1 - e * e));
            float lx = qx * .82f, ly = (qy - .60f) * 1.9f;
            var lamp = (1 - Smooth(.1f, .62f, MathF.Sqrt(lx * lx + ly * ly))) * (1 - Smooth(.8f, .99f, e)) * .16f;
            var echo = (1 - Smooth(0, .1f, MathF.Abs(e - .95f))) * (1 - Smooth(-1, -.35f, qy)) * .16f;
            var edge = MathF.Pow(e, 14) * .9f;
            for (var i = 0; i < 3; i++) c[i] = (c[i] + white) * shade + (stain[i] * .5f + .12f) * edge + lamp + echo;
            var lit = .16f + 1.25f * (c[0] * .35f + c[1] * .45f + c[2] * .2f);
            c[0] = Math.Clamp(Mix(c[0], lit, v.Heat * .88f), 0, 1);
            c[1] = Math.Clamp(Mix(c[1], .16f * lit, v.Heat * .88f), 0, 1);
            c[2] = Math.Clamp(Mix(c[2], .14f * lit, v.Heat * .88f), 0, 1);
            var grey = (c[0] * .3f + c[1] * .55f + c[2] * .15f) * .8f + .06f;
            for (var i = 0; i < 3; i++) c[i] = Mix(c[i], grey, v.Dim);
        }
        var far = MathF.Max(o, 0);
        var halo = (MathF.Exp(-far / .05f) * .34f + MathF.Exp(-far / .14f) * .24f) * (.55f + .9f * v.Level) * (1 - Smooth(.78f, 1, d)) * (1 - v.Dim) * Mix(1, .7f, v.Day);
        var all = 1 - .35f * v.Dim;
        ReadOnlySpan<float> red = [1, .2f, .16f];
        for (var i = 0; i < 3; i++)
        {
            var air = MathF.Min(Mix(stain[i] * .8f + .1f, red[i], v.Heat), 1);
            to[2 - i] = Byte((c[i] * inside + air * halo * (1 - inside)) * all);
        }
        to[3] = Byte((inside + halo * (1 - inside)) * all);
    }

    private static float Tone(float x, int i)
    {
        x = (x - MathF.Floor(x)) * Tones.Length;
        var k = (int)x % Tones.Length;
        return Mix(Tones[k][i], Tones[(k + 1) % Tones.Length][i], Smooth(0, 1, x - (int)x));
    }

    /// <summary>Win11 窗口圆角 8，贴边的柔化量让角上的光正好沿这个圆角走：8 × (1 − 1/√2) ÷ ln 2。</summary>
    private const float CornerSoft = 8 * (1 - .70710677f) / .6931472f;

    /// <summary>窗口四周的光；width、height 是窗口大小，cols、rows 是要算的小图大小。</summary>
    public static void Rim(byte[] bgra, int cols, int rows, float width, float height, AuroraLight v) => Rows(rows, row =>
    {
        Span<float> ember = [1, .18f, .14f];
        for (var col = 0; col < cols; col++)
        {
            var to = bgra.AsSpan((row * cols + col) * 4, 4);
            to.Clear();
            float x = (col + .5f) / cols * width - width / 2, y = (row + .5f) / rows * height - height / 2;
            // 离窗口边多深。贴边处只柔化到窗口自己的圆角（Win11 是 8），越往里越圆，免得四个角里出现对角折痕
            float across = width / 2 - MathF.Abs(x), down = height / 2 - MathF.Abs(y);
            float near = MathF.Min(across, down), far = MathF.Max(across, down);
            var soft = CornerSoft + .3f * MathF.Max(0, near);
            var deep = MathF.Max(0, near - soft * MathF.Log(1 + MathF.Exp(-(far - near) / soft)) + 6);
            if (deep > 150) continue;
            var a = MathF.Atan2(x / width, y / height) / Tau;
            var swell = .5f + .22f * MathF.Sin(Tau * (a * 2 - v.T * .21f)) + .17f * MathF.Sin(Tau * (a * 3 + v.T * .16f) + 1) + .11f * MathF.Sin(Tau * (a * 5 - v.T * .33f) + 2);
            var wide = (.55f + .95f * swell) * (1 + 1.1f * v.Level);
            var lit = Smooth(0, .22f, v.Show * 1.25f - MathF.Abs(a) * 2);
            var edge = MathF.Exp(-deep / 3);
            var alpha = Math.Clamp((edge * .8f + MathF.Exp(-deep / (9 * wide)) * .72f + MathF.Exp(-deep / (27 * wide)) * .46f) * lit * (.74f + .28f * swell + .45f * v.Level), 0, 1)
                * (1 - Smooth(70, 150, deep)) * v.Glow;
            var at = a - v.T * .13f + .10f * MathF.Sin(Tau * (a * 2 + v.T * .11f));
            for (var i = 0; i < 3; i++)
            {
                var c = Mix(Mix(Tone(at, i), Tone(a + .3f + v.T * .07f, i), .35f * (1 - MathF.Exp(-deep / 14))), ember[i], v.Heat);
                to[2 - i] = Byte(Mix(c, 1, edge * .4f) * alpha);
            }
            to[3] = Byte(alpha);
        }
    });
}
