using System.Numerics;
using Raylib_cs;
using static JapanDrive.Draw;
using PointF = System.Drawing.PointF;

namespace JapanDrive;

// FreeWorld：地形の高さ、水の判定、名所の配置と当たり判定
public sealed partial class FreeWorld
{
    // ---------------- 地形の高さ ----------------

    private static float Smooth(double e0, double e1, double x)
    {
        double t = Math.Clamp((x - e0) / (e1 - e0), 0, 1);
        return (float)(t * t * (3 - 2 * t));
    }

    /// <summary>陸地の高さ（m）。山・丘を足し、道路と町のまわりは平らにする。</summary>
    public float TerrainHeight(double x, double z)
    {
        float h = 0;
        foreach (var p in peaks)
        {
            double dx = x - p.X, dz = z - p.Z;
            if (Math.Abs(dx) > p.R || Math.Abs(dz) > p.R) continue;
            double t = Math.Sqrt(dx * dx + dz * dz) / p.R;
            if (t >= 1) continue;
            float v = p.H * (float)Math.Pow(1 - t, 1.7);
            h = Math.Max(h, v) + Math.Min(h, v) * 0.25f;   // 近くの山は少し足し合わせて山脈らしく
        }
        // 小さな丘（地形の起伏）
        const double cell = 900;
        long cx = (long)Math.Floor(x / cell), cz = (long)Math.Floor(z / cell);
        float hills = 0;
        for (long i = cx - 1; i <= cx + 1; i++)
        {
            for (long j = cz - 1; j <= cz + 1; j++)
            {
                long id = i * 92821 + j * 68917 + 7;
                if (Scene.Hash(id) > 0.45f) continue;
                double hx = (i + Scene.Hash(id + 1)) * cell, hz = (j + Scene.Hash(id + 2)) * cell;
                float hr = 350 + Scene.Hash(id + 3) * 450, hh = 12 + Scene.Hash(id + 4) * 55;
                double t = Math.Sqrt((x - hx) * (x - hx) + (z - hz) * (z - hz)) / hr;
                if (t < 1) hills += hh * (float)(1 - t * t) * (float)(1 - t * t);
            }
        }
        h = Math.Max(h, hills) + Math.Min(h, hills) * 0.3f;
        if (h < 0.05f) return 0;

        // 地面メッシュ（25m格子）のポリゴンが道路・水際をまたいでも急崖にならないよう滑らかに平坦化する
        float flat = Smooth(90, 380, FastRoadDistance(x, z, 400));
        var (lat, lon) = ToLatLon(x, z);
        flat = Math.Min(flat, LandRaster.ShoreFactor(lat, lon));
        foreach (var pl in Places)
        {
            double dx = x - pl.X, dz = z - pl.Z;
            double lim = pl.Radius + 450;
            if (Math.Abs(dx) > lim || Math.Abs(dz) > lim) continue;
            flat = Math.Min(flat, Smooth(pl.Radius, lim, Math.Sqrt(dx * dx + dz * dz)));
        }
        return h * flat;
    }

    private float HeightAt(long ix, long iz, int lvl, double step)
    {
        var key = (ix, iz, lvl);
        if (heightCache.TryGetValue(key, out float v)) return v;
        if (heightCache.Count > 400000) heightCache.Clear();
        double x = ix * step, z = iz * step;
        if (!IsLand(x, z)) v = SeaY;
        else
        {
            v = TerrainHeight(x, z);
            // 上空からの粗いメッシュ（lvl > 0）では、道路・カーブ・街路をまたぐマスの4隅すべてが0m以下になるよう対角長（√2・step）ぶんまで平坦化する
            if (lvl > 0 && v > 0 && IsVertexNearRoadOrCity(x, z, step)) v = 0;
        }
        heightCache[key] = v;
        return v;
    }

    private bool IsVertexNearRoadOrCity(double x, double z, double step)
    {
        double pad = step * 1.45;
        if (FastRoadDistance(x, z, pad + 34) < pad + 34) return true;
        double streetPad = pad + 14;
        foreach (var pl in Places)
        {
            double lim = pl.Radius * 0.95 + streetPad;
            double dx = x - pl.X, dz = z - pl.Z;
            if (Math.Abs(dx) < lim && Math.Abs(dz) < lim && dx * dx + dz * dz < lim * lim)
                return true;
        }
        return false;
    }

    /// <summary>描画メッシュ（25m格子）と完全に一致する連続な地形高さ（m）。水陸の境界に段差を作らない。</summary>
    public float BaseGroundY(double x, double z)
    {
        double gx = x / G, gz = z / G;
        long ix = (long)Math.Floor(gx), iz = (long)Math.Floor(gz);
        float fx = (float)(gx - ix), fz = (float)(gz - iz);
        float h00 = HeightAt(ix, iz, 0, G), h10 = HeightAt(ix + 1, iz, 0, G);
        float h01 = HeightAt(ix, iz + 1, 0, G), h11 = HeightAt(ix + 1, iz + 1, 0, G);
        float top = h00 + (h10 - h00) * fx;
        float bot = h01 + (h11 - h01) * fx;
        return top + (bot - top) * fz;
    }

    public bool IsInWater(double x, double z)
        => TryGetRiverAt(x, z, out _, out bool inRiverWater) ? inRiverWater : BaseGroundY(x, z) < WaterY;

    /// <summary>その場所の地面の高さ（道路・路肩スロープ・一般道・河川堤防・陸・水底）。</summary>
    public float SurfaceY(double x, double z)
    {
        float baseY = BaseGroundY(x, z);
        if (TryGetRiverAt(x, z, out float riverY, out bool inRiverWater))
            baseY = inRiverWater ? riverY : Math.Max(baseY, riverY);
        double rd = NearRoadDistance(x, z);
        if (rd <= 8.2) return RoadY;
        if (rd >= 11.5 && TryGetCityStreetInfo(x, z, out _, out float stOff, out _))
            baseY = Math.Max(0.08f, baseY + 0.05f) + stOff;
        if (rd < 13.5)
        {
            float t = Smooth(8.2, 13.5, rd);
            return RoadY * (1 - t) + baseY * t;
        }
        return baseY;
    }

    public float GroundY(double x, double z) => SurfaceY(x, z);

    public (string Name, double Dist) NearestPlace(double x, double z)
    {
        string best = Places[0].Name;
        double bd = double.MaxValue;
        foreach (var p in Places)
        {
            double d = Math.Sqrt((p.X - x) * (p.X - x) + (p.Z - z) * (p.Z - z));
            if (d < bd) { bd = d; best = p.Name; }
        }
        return (best, bd);
    }

    private static uint StableHash(string text)
    {
        uint h = 2166136261u;
        foreach (char c in text)
        {
            h ^= c;
            h *= 16777619u;
        }
        return h;
    }

    /// <summary>名所モデル本体・背景の山コーンを含む占有円（中心からの相対X/Z、半径 m）を返す。</summary>
    private static (double Ox, double Oz, double Radius)[] SpotFootprints(Spot sp)
    {
        return sp.Type switch
        {
            LandmarkType.Mountain when sp.Variant == 1 => [(0, 0, 440)],
            LandmarkType.Mountain => [(0, 0, 270), (-190, 60, 200), (210, 90, 180)],
            LandmarkType.Volcano when sp.Variant == 1 => [(0, 0, 60), (0, 140, 160)],
            LandmarkType.Volcano => [(0, 0, 420)],
            LandmarkType.Torii when sp.Variant == 2 => [(0, 35, 85), (0, 160, 130)],
            LandmarkType.Torii => [(0, 0, 40)],
            LandmarkType.Bridge when sp.Variant == 0 => [(0, 0, 110)],
            LandmarkType.Bridge when sp.Variant == 1 => [(0, 0, 90), (0, 220, 160)],
            LandmarkType.Bridge => [(0, 150, 310), (-170, 180, 60), (180, 210, 80)],
            LandmarkType.Lake when sp.Variant == 1 => [(0, 0, 175), (-200, 250, 160)],
            LandmarkType.Lake when sp.Variant == 2 => [(0, 60, 210)],
            LandmarkType.Lake => [(0, 0, 145), (-160, 200, 170), (40, 260, 190), (220, 170, 150)],
            LandmarkType.Castle or LandmarkType.Temple or LandmarkType.Garden or LandmarkType.Monument => [(0, 0, 50)],
            _ => [(0, 0, 35)],
        };
    }

    private double SpotClearanceMargin(Spot sp, double x, double z)
    {
        double minMargin = double.MaxValue;
        foreach (var (ox, oz, r) in SpotFootprints(sp))
        {
            double fx = x + ox, fz = z + oz;
            double roadMargin = RoadDistance(fx, fz) - (r + 34);
            if (roadMargin < minMargin) minMargin = roadMargin;

            foreach (var pl in Places)
            {
                double minDist = pl.Radius + r + 20;
                double dx = fx - pl.X, dz = fz - pl.Z;
                if (Math.Abs(dx) >= minDist || Math.Abs(dz) >= minDist) continue;
                double cityMargin = Math.Sqrt(dx * dx + dz * dz) - minDist;
                if (cityMargin < minMargin) minMargin = cityMargin;
            }
        }
        return minMargin;
    }

    private readonly Dictionary<Spot, (Spot Model, float Yaw)> roadBridges = new();

    private bool PlaceRoadBridge(Spot spot, double cx, double cz)
    {
        double best = double.PositiveInfinity;
        foreach (var seg in segs)
        {
            if (seg.Road.A != spot.City && seg.Road.B != spot.City) continue;
            for (double along = seg.TrimA + 85; along <= seg.Len - seg.TrimB - 85; along += 80)
            {
                double x = seg.Ax + seg.Dx * along, z = seg.Az + seg.Dz * along;
                double distance = Math.Sqrt((x - cx) * (x - cx) + (z - cz) * (z - cz));
                if (distance >= best) continue;
                double score = distance + (IsInWater(x, z) ? 0 : 6000);
                if (score >= best) continue;
                best = score;
                SpotPos[spot] = (x, z);
                roadBridges[spot] = (spot with { Variant = spot.Variant + Landmarks.RoadBridgeVariant }, (float)Math.Atan2(-seg.Dx, seg.Dz));
            }
        }
        return roadBridges.ContainsKey(spot);
    }

    private void PlaceSpots()
    {
        var cityRadiusByName = Places.ToDictionary(p => p.Name, p => p.Radius);
        foreach (var city in MapData.Cities)
        {
            var spots = Spots.At(city).ToList();
            var (cx, cz) = CityPos(city);
            double cityR = cityRadiusByName.GetValueOrDefault(city.Name, TierRadius(city.IsGoal ? 1 : 2));
            for (int i = 0; i < spots.Count; i++)
            {
                var sp = spots[i];
                if (GeoFeatures.RealSpots.TryGetValue(sp.Name, out var real))
                {
                    // 富士山や支笏湖などは、本物の場所そのものが名所
                    SpotPos[sp] = FromLatLon(real.Lat, real.Lon);
                    TerrainSpots.Add(sp);
                    if (real.Smoke) SmokeSpots.Add(sp);
                    continue;
                }
                if (sp.Type == LandmarkType.Bridge && sp.Name != "ゴールデンゲートブリッジ" && PlaceRoadBridge(sp, cx, cz)) continue;
                double maxExtent = 0;
                foreach (var (ox, oz, r) in SpotFootprints(sp))
                    maxExtent = Math.Max(maxExtent, Math.Sqrt(ox * ox + oz * oz) + r);

                double baseD = sp.Type switch
                {
                    LandmarkType.Mountain or LandmarkType.Volcano => Math.Max(1900, cityR + maxExtent + 60),
                    LandmarkType.Lake => Math.Max(1100, cityR + maxExtent + 60),
                    _ => Math.Max(TierRadius(city.IsGoal ? 1 : 2) + 150, cityR + maxExtent + 40) + i * 140,
                };
                double baseAng = Scene.Hash(StableHash(sp.Key)) * Math.PI * 2 + i * Math.PI;
                (double X, double Z) bestPos = (cx + Math.Sin(baseAng) * baseD, cz + Math.Cos(baseAng) * baseD);
                double bestScore = double.NegativeInfinity;
                bool found = false;

                for (int ring = 0; ring < 36 && !found; ring++)
                {
                    double d = baseD + ring * 130;
                    for (int k = 0; k < 24; k++)
                    {
                        double a = baseAng + k * Math.PI / 12;
                        double x = cx + Math.Sin(a) * d, z = cz + Math.Cos(a) * d;
                        if (!IsLand(x, z)) continue;
                        float th = TerrainHeight(x, z);
                        double margin = SpotClearanceMargin(sp, x, z);
                        if (th < 15 && margin >= 0)
                        {
                            bestPos = (x, z);
                            found = true;
                            break;
                        }
                        double score = margin - Math.Max(0f, th - 15f) * 2.0 - ring * 0.5;
                        if (score > bestScore)
                        {
                            bestScore = score;
                            bestPos = (x, z);
                        }
                    }
                }
                SpotPos[sp] = bestPos;
            }
        }
    }

    public bool HitLandmark(double nx, double nz, float startY, float endY, float radius)
    {
        foreach (var (spot, pos) in SpotPos)
        {
            // 最大の模型（富士山）の裾野まで含めて候補を絞る。
            double reach = 500 + radius;
            if (pos.X < Math.Min(PX, nx) - reach || pos.X > Math.Max(PX, nx) + reach ||
                pos.Z < Math.Min(PZ, nz) - reach || pos.Z > Math.Max(PZ, nz) + reach ||
                TerrainSpots.Contains(spot)) continue;
            float baseY = IsLand(pos.X, pos.Z) ? TerrainHeight(pos.X, pos.Z) : SeaY + 1;
            var from = new Vector3((float)(pos.X - PX), startY - baseY, (float)(PZ - pos.Z));
            var to = new Vector3((float)(pos.X - nx), endY - baseY, (float)(nz - pos.Z));
            if (roadBridges.TryGetValue(spot, out var bridge))
            {
                var inverse = Matrix4x4.CreateRotationY(-bridge.Yaw);
                from.Y = startY - RoadY;
                to.Y = endY - RoadY;
                if (Landmarks.Hits(bridge.Model, Vector3.Transform(from, inverse), Vector3.Transform(to, inverse), radius)) return true;
            }
            else if (Landmarks.Hits(spot, from, to, radius)) return true;
        }
        return false;
    }

    public static float CollectRadius(LandmarkType t) => t switch
    {
        LandmarkType.Mountain or LandmarkType.Volcano => 600,
        LandmarkType.Lake => 260,
        LandmarkType.Bridge => 200,
        LandmarkType.Tower or LandmarkType.Castle => 130,
        _ => 90,
    };
}
