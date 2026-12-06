using System.Numerics;
using Raylib_cs;
using static JapanDrive.Draw;
using PointF = System.Drawing.PointF;

namespace JapanDrive;

/// <summary>
/// 陸と水（海・湖・川）の地図。Natural Earth の海岸線を 0.005 度（ゲーム内で約25m）のマス目に塗ったもの。
/// </summary>
public static class LandRaster
{
    public const double Lon0 = -25.0, Lat0 = -56.0, Res = 0.005;
    public const int W = 70400, H = 28200;
    private static readonly List<(string Name, int Rank, (double Lat, double Lon)[] LatLon)> SmoothRivers = new();
    private static readonly ulong[] Bits = Build();

    /// <summary>Catmull-Rom 補間で滑らかにし、上流→下流に揃えた日本の主要河川ライン一覧。</summary>
    public static IReadOnlyList<(string Name, int Rank, (double Lat, double Lon)[] LatLon)> Rivers => SmoothRivers;

    /// <summary>河川ランクと上流→下流の進行度 u∈[0..1] に応じた水面半幅（m）を返す。</summary>
    public static double RiverHalfWidth(int rank, double u)
    {
        double t = Math.Clamp(u, 0.0, 1.0);
        return rank <= 4 ? 34.0 + 20.0 * t : 24.0 + 14.0 * t;
    }

    public static bool Land(double lat, double lon)
    {
        int c = (int)((lon - Lon0) / Res), r = (int)((lat - Lat0) / Res);
        if ((uint)c >= W || (uint)r >= H) return false;
        long i = (long)r * W + c;
        return (Bits[i >> 6] & (1UL << (int)(i & 63))) != 0;
    }

    private static bool GetBit(ulong[] bits, double lat, double lon)
    {
        int c = (int)((lon - Lon0) / Res), r = (int)((lat - Lat0) / Res);
        if ((uint)c >= W || (uint)r >= H) return false;
        long i = (long)r * W + c;
        return (bits[i >> 6] & (1UL << (int)(i & 63))) != 0;
    }

    /// <summary>河口側が海・湖に接している向きを調べ、常に上流→下流順に並べ替える。</summary>
    private static (double Lat, double Lon)[] OrderRiverPoints((double Lat, double Lon)[] raw, Func<double, double, bool> landAt)
    {
        if (raw.Length < 2) return raw;
        int OceanRing(double lat, double lon)
        {
            int hits = 0;
            double[] radii = { 0.045, 0.095 };
            for (int ri = 0; ri < radii.Length; ri++)
            {
                double rLat = radii[ri], rLon = rLat * 1.24;
                for (int k = 0; k < 8; k++)
                {
                    double a = k * (Math.PI * 0.25);
                    if (!landAt(lat + Math.Sin(a) * rLat, lon + Math.Cos(a) * rLon)) hits++;
                }
            }
            return hits;
        }
        int oceanA = OceanRing(raw[0].Lat, raw[0].Lon);
        int oceanB = OceanRing(raw[^1].Lat, raw[^1].Lon);
        bool reverse = false;
        if (oceanA != oceanB)
        {
            reverse = oceanA > oceanB;
        }
        else
        {
            double PeakScore(double lat, double lon)
            {
                double s = 0;
                foreach (var (_, pLat, pLon, elev) in GeoFeatures.Peaks)
                {
                    double dLat = pLat - lat, dLon = (pLon - lon) * 0.81;
                    double d2 = dLat * dLat + dLon * dLon;
                    s += elev / (0.04 + d2);
                }
                return s;
            }
            if (PeakScore(raw[^1].Lat, raw[^1].Lon) > PeakScore(raw[0].Lat, raw[0].Lon))
                reverse = true;
        }
        if (!reverse) return raw;
        var flipped = new (double Lat, double Lon)[raw.Length];
        for (int i = 0; i < raw.Length; i++) flipped[i] = raw[raw.Length - 1 - i];
        return flipped;
    }

    /// <summary>求心性 Catmull-Rom スプラインにより河川折れ線をループ・オーバーシュート無しで滑らかに細分化する。</summary>
    private static (double Lat, double Lon)[] SmoothRiverLatLon((double Lat, double Lon)[] raw, double targetStepDeg = 0.0042)
    {
        if (raw.Length < 2) return raw;
        var clean = new List<(double Lat, double Lon)>(raw.Length);
        foreach (var pt in raw)
        {
            if (clean.Count == 0
                || Math.Abs(pt.Lat - clean[^1].Lat) > 1e-5
                || Math.Abs(pt.Lon - clean[^1].Lon) > 1e-5)
                clean.Add(pt);
        }
        if (clean.Count < 2) return clean.ToArray();

        static (double Lat, double Lon) EvalCatmull(
            (double Lat, double Lon) p0, (double Lat, double Lon) p1,
            (double Lat, double Lon) p2, (double Lat, double Lon) p3, double u)
        {
            static double Knot(double t, (double Lat, double Lon) a, (double Lat, double Lon) b)
            {
                double dLat = b.Lat - a.Lat, dLon = (b.Lon - a.Lon) * 0.81;
                double d = Math.Sqrt(dLat * dLat + dLon * dLon);
                return t + Math.Max(1e-4, Math.Sqrt(d));
            }
            static (double Lat, double Lon) LerpPt((double Lat, double Lon) a, (double Lat, double Lon) b, double ta, double tb, double tt)
            {
                double w = (tt - ta) / Math.Max(1e-9, tb - ta);
                return (a.Lat + (b.Lat - a.Lat) * w, a.Lon + (b.Lon - a.Lon) * w);
            }
            double t0 = 0, t1 = Knot(t0, p0, p1), t2 = Knot(t1, p1, p2), t3 = Knot(t2, p2, p3);
            double t = t1 + (t2 - t1) * u;
            var a1 = LerpPt(p0, p1, t0, t1, t);
            var a2 = LerpPt(p1, p2, t1, t2, t);
            var a3 = LerpPt(p2, p3, t2, t3, t);
            var b1 = LerpPt(a1, a2, t0, t2, t);
            var b2 = LerpPt(a2, a3, t1, t3, t);
            return LerpPt(b1, b2, t1, t2, t);
        }

        int n = clean.Count;
        var outPts = new List<(double Lat, double Lon)>(n * 8);
        for (int i = 0; i < n - 1; i++)
        {
            var p1 = clean[i];
            var p2 = clean[i + 1];
            var p0 = i > 0 ? clean[i - 1] : (2 * p1.Lat - p2.Lat, 2 * p1.Lon - p2.Lon);
            var p3 = i + 2 < n ? clean[i + 2] : (2 * p2.Lat - p1.Lat, 2 * p2.Lon - p1.Lon);
            double dLat = p2.Lat - p1.Lat, dLon = (p2.Lon - p1.Lon) * 0.81;
            double segDeg = Math.Sqrt(dLat * dLat + dLon * dLon);
            int steps = Math.Clamp((int)Math.Ceiling(segDeg / targetStepDeg), 2, 96);
            for (int k = 0; k < steps; k++)
                outPts.Add(k == 0 ? p1 : EvalCatmull(p0, p1, p2, p3, (double)k / steps));
        }
        outPts.Add(clean[^1]);
        return outPts.ToArray();
    }

    private static void Set(ulong[] bits, int r, int c, bool v)
    {
        if ((uint)c >= W || (uint)r >= H) return;
        long i = (long)r * W + c;
        if (v) bits[i >> 6] |= 1UL << (int)(i & 63);
        else bits[i >> 6] &= ~(1UL << (int)(i & 63));
    }

    /// <summary>多角形の内側を塗る（ポリゴン同士の重なりで穴が空かないようリングごとに塗る）。</summary>
    private static void Fill(ulong[] bits, IEnumerable<(double Lat, double Lon)[]> rings, bool value)
    {
        var xs = new List<double>(16);
        foreach (var ring in rings)
        {
            if (ring.Length < 3) continue;
            double minLat = double.MaxValue, maxLat = double.MinValue;
            for (int i = 0; i < ring.Length; i++)
            {
                if (ring[i].Lat < minLat) minLat = ring[i].Lat;
                if (ring[i].Lat > maxLat) maxLat = ring[i].Lat;
            }
            int rStart = Math.Max(0, (int)Math.Ceiling((minLat - Lat0) / Res - 0.5));
            int rEnd = Math.Min(H - 1, (int)Math.Ceiling((maxLat - Lat0) / Res - 0.5) - 1);
            for (int r = rStart; r <= rEnd; r++)
            {
                xs.Clear();
                for (int i = 0; i < ring.Length; i++)
                {
                    var a = ring[i];
                    var b = ring[(i + 1) % ring.Length];
                    double ya = (a.Lat - Lat0) / Res - 0.5, yb = (b.Lat - Lat0) / Res - 0.5;
                    if ((ya <= r && yb > r) || (yb <= r && ya > r))
                    {
                        double xa = (a.Lon - Lon0) / Res, xb = (b.Lon - Lon0) / Res;
                        xs.Add(xa + (r - ya) * (xb - xa) / (yb - ya));
                    }
                }
                xs.Sort();
                for (int k = 0; k + 1 < xs.Count; k += 2)
                {
                    int first = Math.Max(0, (int)Math.Ceiling(xs[k] - 0.5));
                    int last = Math.Min(W - 1, (int)Math.Floor(xs[k + 1] - 0.5));
                    int c = first;
                    while (c <= last && (((long)r * W + c) & 63) != 0) Set(bits, r, c++, value);
                    int words = (last - c + 1) / 64;
                    if (words > 0) Array.Fill(bits, value ? ulong.MaxValue : 0UL, (int)(((long)r * W + c) >> 6), words);
                    c += words * 64;
                    while (c <= last) Set(bits, r, c++, value);
                }
            }
        }
    }

    private static void StampLine(ulong[] bits, double latA, double lonA, double latB, double lonB, double radCells, bool value)
    {
        double ya = (latA - Lat0) / Res, xa = (lonA - Lon0) / Res;
        double yb = (latB - Lat0) / Res, xb = (lonB - Lon0) / Res;
        int steps = (int)(Math.Max(Math.Abs(yb - ya), Math.Abs(xb - xa)) * 2.5) + 1;
        int ir = (int)Math.Ceiling(radCells);
        double r2 = radCells * radCells;
        for (int s = 0; s <= steps; s++)
        {
            double y = ya + (yb - ya) * s / steps, x = xa + (xb - xa) * s / steps;
            int cy = (int)y, cx = (int)x;
            for (int dr = -ir; dr <= ir; dr++)
                for (int dc = -ir; dc <= ir; dc++)
                    if (dr * dr + dc * dc <= r2) Set(bits, cy + dr, cx + dc, value);
        }
    }

    private static ulong[] Build()
    {
        var bits = new ulong[((long)W * H + 63) / 64];
        Fill(bits, JapanOutline.Detailed, true);
        // 先に都市・空港・陸上高速道路の沿岸誤差を陸地補強してから湖・川を彫ることで、海岸落ちを防ぎつつ川の連続性を保つ
        foreach (var c in MapData.Cities)
            StampLine(bits, c.Lat, c.Lon, c.Lat, c.Lon, 4.2, true);
        foreach (var (_, lat, lon, _) in GeoFeatures.Airports)
            StampLine(bits, lat, lon, lat, lon, 7.5, true);
        foreach (var r in MapData.Roads)
        {
            if (r.Type != RoadType.Expressway) continue;
            var pts = r.Points;
            for (int i = 0; i + 1 < pts.Length; i++)
                StampLine(bits, pts[i].Lat, pts[i].Lon, pts[i + 1].Lat, pts[i + 1].Lon, 2.4, true);
        }
        Fill(bits, JapanOutline.AllLakes.Select(l => l.Points), false);
        // 川は曲線スプラインで滑らかにし、上流から下流へ向かって自然に川幅を広げて彫る
        SmoothRivers.Clear();
        foreach (var (name, rank, rawLine) in JapanOutline.AllRivers)
        {
            var ordered = OrderRiverPoints(rawLine, (la, lo) => GetBit(bits, la, lo));
            var smooth = SmoothRiverLatLon(ordered, 0.0042);
            SmoothRivers.Add((name, rank, smooth));
            int segCount = Math.Max(1, smooth.Length - 1);
            for (int i = 0; i < segCount; i++)
            {
                double u = (i + 0.5) / segCount;
                double halfW = RiverHalfWidth(rank, u);
                double rad = halfW / 32.0 + 0.35;
                StampLine(bits, smooth[i].Lat, smooth[i].Lon, smooth[i + 1].Lat, smooth[i + 1].Lon, rad, false);
            }
        }
        // 交差点広場（最小半径）と空港滑走路だけは川で水没しないよう陸に戻す
        foreach (var c in MapData.Cities)
            StampLine(bits, c.Lat, c.Lon, c.Lat, c.Lon, 0.95, true);
        foreach (var (_, lat, lon, _) in GeoFeatures.Airports)
            StampLine(bits, lat, lon, lat, lon, 4.2, true);
        return bits;
    }

    private static readonly (double DistDeg, float Factor)[] ShoreRings =
    {
        (0.006, 0.0f),
        (0.012, 0.22f),
        (0.020, 0.52f),
        (0.030, 0.82f),
    };

    /// <summary>水辺（海・川・湖）の近くで山が急に切り立たないよう、水際距離に応じた山の抑え係数 [0..1] を返す。</summary>
    public static float ShoreFactor(double lat, double lon)
    {
        if (!Land(lat, lon)) return 0f;
        foreach (var (d, factor) in ShoreRings)
        {
            double dLon = d * 1.2;
            if (!Land(lat + d, lon) || !Land(lat - d, lon) || !Land(lat, lon + dLon) || !Land(lat, lon - dLon)
                || !Land(lat + d * 0.7, lon + dLon * 0.7) || !Land(lat + d * 0.7, lon - dLon * 0.7)
                || !Land(lat - d * 0.7, lon + dLon * 0.7) || !Land(lat - d * 0.7, lon - dLon * 0.7))
                return factor;
        }
        return 1f;
    }
}
