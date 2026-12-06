using System.Numerics;
using Raylib_cs;
using static JapanDrive.Draw;
using PointF = System.Drawing.PointF;

namespace JapanDrive;

// FreeWorld：座標の変換、道路・交差点の判定、スタート位置と道案内
public sealed partial class FreeWorld
{
    // ---------------- 座標 ----------------

    public static (double X, double Z) FromMap(PointF p) => (p.X * M, -p.Y * M);
    public static PointF ToMap(double x, double z) => new((float)(x / M), (float)(-z / M));
    public static (double X, double Z) CityPos(City c) => FromMap(Game.ToWorld(c));
    public static (double X, double Z) FromLatLon(double lat, double lon) => FromMap(Game.ToWorld(lat, lon));
    public static (double Lat, double Lon) ToLatLon(double x, double z) => (37 + z / M, 137 + x / M / Cos36);

    /// <summary>ワールド座標 → 描画座標（画面の右が -X なので東を -X にする）。</summary>
    public Vector3 R(double x, float y, double z) => new((float)-(x - PX), y, (float)(z - PZ));

    public bool IsLand(double x, double z)
    {
        var (lat, lon) = ToLatLon(x, z);
        return LandRaster.Land(lat, lon);
    }

    public bool IsLandFast(double x, double z) => IsLand(x, z);

    private static double SegDistance(Seg s, double x, double z, out double t)
    {
        double dx = s.Bx - s.Ax, dz = s.Bz - s.Az;
        double len2 = s.Len * s.Len;
        t = len2 < 1e-6 ? 0 : Math.Clamp(((x - s.Ax) * dx + (z - s.Az) * dz) / len2, 0, 1);
        double px = s.Ax + dx * t - x, pz = s.Az + dz * t - z;
        return Math.Sqrt(px * px + pz * pz);
    }

    private double AirportDistance(double x, double z)
    {
        double best = double.MaxValue;
        foreach (var ap in airports)
        {
            double rx = x - ap.X, rz = z - ap.Z;
            if (Math.Abs(rx) > 1800 || Math.Abs(rz) > 1800) continue;
            double along = Math.Abs(rx * ap.Dx + rz * ap.Dz);
            double across = Math.Abs(-rx * ap.Dz + rz * ap.Dx);
            double da = Math.Max(0, along - 265);
            double dc = Math.Max(0, across - 26);
            double d = Math.Sqrt(da * da + dc * dc);
            if (d < best) best = d;
        }
        return best;
    }

    private double RoadDistance(double x, double z)
    {
        double best = AirportDistance(x, z);
        foreach (var s in segs) best = Math.Min(best, SegDistance(s, x, z, out _));
        foreach (var j in junctions)
        {
            double dj = Math.Sqrt((x - j.X) * (x - j.X) + (z - j.Z) * (z - j.Z)) - (j.Radius - 8);
            if (dj < best) best = Math.Max(0, dj);
        }
        return best;
    }

    private double FastRoadDistance(double x, double z, double maxQuery)
    {
        if (maxQuery > RoadBucketPad || (roadSegBuckets.Count == 0 && roadJctBuckets.Count == 0))
            return RoadDistance(x, z);
        double best = AirportDistance(x, z);
        var key = ((int)Math.Floor(x / RoadBucketSize), (int)Math.Floor(z / RoadBucketSize));
        if (roadSegBuckets.TryGetValue(key, out var sList))
        {
            foreach (int si in sList)
                best = Math.Min(best, SegDistance(segs[si], x, z, out _));
        }
        if (roadJctBuckets.TryGetValue(key, out var jList))
        {
            foreach (int ji in jList)
            {
                var j = junctions[ji];
                double dj = Math.Sqrt((x - j.X) * (x - j.X) + (z - j.Z) * (z - j.Z)) - (j.Radius - 8);
                if (dj < best) best = Math.Max(0, dj);
            }
        }
        return best;
    }

    private double DistanceToRoadSet(double x, double z, List<int> segIndices)
    {
        double best = AirportDistance(x, z);
        foreach (int i in segIndices)
        {
            var s = segs[i];
            best = Math.Min(best, SegDistance(s, x, z, out _));
            if (s.JctA >= 0)
            {
                var j = junctions[s.JctA];
                double dj = Math.Sqrt((x - j.X) * (x - j.X) + (z - j.Z) * (z - j.Z)) - (j.Radius - 8);
                if (dj < best) best = Math.Max(0, dj);
            }
            if (s.JctB >= 0)
            {
                var j = junctions[s.JctB];
                double dj = Math.Sqrt((x - j.X) * (x - j.X) + (z - j.Z) * (z - j.Z)) - (j.Radius - 8);
                if (dj < best) best = Math.Max(0, dj);
            }
        }
        return best;
    }

    private double NearRoadDistance(double x, double z) => DistanceToRoadSet(x, z, nearSegs);

    /// <summary>道路（橋・交差点・滑走路・都市街路）の上にいるか。</summary>
    public bool OnRoad(double x, double z, double width = 9)
    {
        if (AirportDistance(x, z) < width) return true;
        foreach (int i in nearSegs)
        {
            var s = segs[i];
            if (SegDistance(s, x, z, out _) < width) return true;
            if (s.JctA >= 0)
            {
                var j = junctions[s.JctA];
                if ((x - j.X) * (x - j.X) + (z - j.Z) * (z - j.Z) < (j.Radius + width - 8) * (j.Radius + width - 8)) return true;
            }
            if (s.JctB >= 0)
            {
                var j = junctions[s.JctB];
                if ((x - j.X) * (x - j.X) + (z - j.Z) * (z - j.Z) < (j.Radius + width - 8) * (j.Radius + width - 8)) return true;
            }
        }
        return TryGetCityStreetInfo(x, z, out double stDist, out _, out _) && stDist <= Math.Max(5.3, width - 3.5);
    }

    private bool HasHorizStreetEdge(long kx, long kz)
    {
        long cx = FloorDiv(kx, 4), cz = FloorDiv(kz, 4);
        var chunk = EnsureStreetTopology(cx, cz);
        return chunk.HasStreets && chunk.HGrid[kx - cx * 4, kz - cz * 4];
    }

    private bool HasVertStreetEdge(long kx, long kz)
    {
        long cx = FloorDiv(kx, 4), cz = FloorDiv(kz, 4);
        var chunk = EnsureStreetTopology(cx, cz);
        return chunk.HasStreets && chunk.VGrid[kx - cx * 4, kz - cz * 4];
    }

    private bool TryGetCityStreetInfo(double x, double z, out double distFromCenter, out float streetOffsetY, out bool onSidewalk)
    {
        const double gridStep = CityCell * 2;
        const double roadHW = 3.8;
        const double walkHW = 5.2;
        const double chamfer = 0.85;
        const double outerSlope = walkHW + 0.30;

        long nx = (long)Math.Floor(x / gridStep + 0.5);
        long nz = (long)Math.Floor(z / gridStep + 0.5);
        double dxN = x - nx * gridStep, dzN = z - nz * gridStep;
        double ax = Math.Abs(dxN), az = Math.Abs(dzN);

        if (ax > outerSlope && az > outerSlope)
        {
            distFromCenter = double.MaxValue;
            streetOffsetY = 0f;
            onSidewalk = false;
            return false;
        }

        static float EdgeHeightOffset(double d)
        {
            if (d <= roadHW - 0.15) return 0f;
            if (d < roadHW + 0.15) return Smooth(roadHW - 0.15, roadHW + 0.15, d) * 0.11f;
            if (d <= walkHW - 0.10) return 0.11f;
            return (1f - Smooth(walkHW - 0.10, outerSlope, d)) * 0.11f;
        }

        if (ax <= outerSlope && az <= outerSlope)
        {
            bool hasE = HasHorizStreetEdge(nx, nz);
            bool hasW = HasHorizStreetEdge(nx - 1, nz);
            bool hasN = HasVertStreetEdge(nx, nz);
            bool hasS = HasVertStreetEdge(nx, nz - 1);
            if (!hasE && !hasW && !hasN && !hasS)
            {
                distFromCenter = double.MaxValue;
                streetOffsetY = 0f;
                onSidewalk = false;
                return false;
            }
            if (hasN && hasS && !hasE && !hasW)
            {
                distFromCenter = ax;
                onSidewalk = ax > roadHW;
                streetOffsetY = EdgeHeightOffset(ax);
                return true;
            }
            if (hasE && hasW && !hasN && !hasS)
            {
                distFromCenter = az;
                onSidewalk = az > roadHW;
                streetOffsetY = EdgeHeightOffset(az);
                return true;
            }

            bool openX = dxN >= 0 ? hasE : hasW;
            bool openZ = dzN >= 0 ? hasN : hasS;
            bool onAsphalt = (ax <= roadHW && (az <= roadHW || openZ))
                || (az <= roadHW && openX)
                || (openX && openZ && ax + az <= roadHW * 2.0 + chamfer);

            if (onAsphalt)
            {
                onSidewalk = false;
                distFromCenter = Math.Min(ax, az);
                streetOffsetY = 0f;
                return true;
            }

            onSidewalk = true;
            double outerOver = Math.Max(ax > walkHW ? ax - walkHW : 0.0, az > walkHW ? az - walkHW : 0.0);
            if (outerOver > 0.0)
            {
                distFromCenter = walkHW + outerOver;
                streetOffsetY = (1f - Smooth(0.0, outerSlope - walkHW, outerOver)) * 0.11f;
                return true;
            }

            double overAsphalt = openX && openZ
                ? (ax + az - (roadHW * 2.0 + chamfer)) * 0.7071
                : Math.Min(!openX && ax > roadHW ? ax - roadHW : double.MaxValue, !openZ && az > roadHW ? az - roadHW : double.MaxValue);
            if (overAsphalt == double.MaxValue) overAsphalt = 0.0;
            distFromCenter = roadHW + Math.Max(0.0, overAsphalt);
            streetOffsetY = Smooth(0.0, 0.30, Math.Max(0.0, overAsphalt)) * 0.11f;
            return true;
        }

        if (ax > outerSlope)
        {
            long kxSeg = (long)Math.Floor(x / gridStep);
            if (!HasHorizStreetEdge(kxSeg, nz))
            {
                distFromCenter = double.MaxValue;
                streetOffsetY = 0f;
                onSidewalk = false;
                return false;
            }
            distFromCenter = az;
            onSidewalk = az > roadHW;
            streetOffsetY = EdgeHeightOffset(az);
            return true;
        }

        long kzSeg = (long)Math.Floor(z / gridStep);
        if (!HasVertStreetEdge(nx, kzSeg))
        {
            distFromCenter = double.MaxValue;
            streetOffsetY = 0f;
            onSidewalk = false;
            return false;
        }
        distFromCenter = ax;
        onSidewalk = ax > roadHW;
        streetOffsetY = EdgeHeightOffset(ax);
        return true;
    }

    private static string DirName(double dx, double dz)
        => Math.Abs(dx) >= Math.Abs(dz) ? (dx >= 0 ? "東" : "西") : (dz >= 0 ? "北" : "南");

    private string GetJunctionName(Junction j)
    {
        var (placeName, d) = NearestPlace(j.X, j.Z);
        string baseName = d < 1200 ? placeName : j.City.Name;
        bool hasMegaBridge = false, hasExpressway = false;
        foreach (var arm in j.Arms)
        {
            var t = segs[arm.SegIndex].Road.Type;
            if (t == RoadType.MegaBridge) hasMegaBridge = true;
            else if (t == RoadType.Expressway) hasExpressway = true;
        }
        if (hasMegaBridge) return $"{baseName}大橋";
        if (hasExpressway) return $"{baseName}IC";
        if (j.Arms.Count >= 4) return $"{baseName}中央";
        return $"{baseName}駅前";
    }

    private static (int SigIdx, bool PedGreen) GetJunctionSignalState(Junction j, int armIndex, float time)
    {
        double axis0 = j.Arms[0].Angle;
        int phase = Math.Abs(Math.Cos(j.Arms[armIndex].Angle - axis0)) >= 0.58 ? 0 : 1;
        float cycle = (time + phase * 9f) % 18f;
        int sigIdx = cycle < 7.0f ? 0 : cycle < 8.5f ? 1 : 2; // 0:青 1:黄 2:赤
        bool pedGreen = phase == 0 ? cycle < 6.0f : cycle >= 9.0f && cycle < 15.0f;
        return (sigIdx, pedGreen);
    }

    private static (int NsState, int EwState) GetCityCrossSignalState(long kx, long kz, float time)
    {
        long gx = kx >> 1, gz = kz >> 1;
        float nsCycle = (time + (((gx + gz) & 1) * 4.5f)) % 18f;
        int nsState = nsCycle < 7.0f ? 0 : nsCycle < 8.4f ? 1 : 2;
        int ewState = nsCycle < 9.0f ? 2 : nsCycle < 16.0f ? 0 : nsCycle < 17.4f ? 1 : 2;
        return (nsState, ewState);
    }

    private string GetStreetCrossName(long kx, long kz)
    {
        const double gridStep = CityCell * 2;
        double wx = kx * gridStep, wz = kz * gridStep;
        var (placeName, d) = NearestPlace(wx, wz);
        Place nearestPl = Places[0];
        double best = double.MaxValue;
        foreach (var pl in Places)
        {
            double dd = (pl.X - wx) * (pl.X - wx) + (pl.Z - wz) * (pl.Z - wz);
            if (dd < best) { best = dd; nearestPl = pl; }
        }
        if (d < 220)
        {
            string[] cores = { "本町", "中央", "駅前", "大通" };
            int idx = (int)(((kx >> 1) & 1) + (((kz >> 1) & 1) << 1));
            if ((kx & 1) != 0 || (kz & 1) != 0)
                return $"{placeName}{cores[idx]}仲";
            return $"{placeName}{cores[idx]}";
        }
        string dir = DirName(wx - nearestPl.X, wz - nearestPl.Z);
        long relX = Math.Abs(kx - (long)Math.Round(nearestPl.X / gridStep));
        long relZ = Math.Abs(kz - (long)Math.Round(nearestPl.Z / gridStep));
        long blockNo = ((relX * 3 + relZ) % 8) + 1;
        if (d < 440 && (kx & 1) == 0 && (kz & 1) == 0)
        {
            string[] avenues = { "表通り", "大通り", "栄通り", "新道" };
            int ai = (int)(((kx >> 1) & 1) + (((kz >> 1) & 1) << 1));
            return $"{placeName}{dir}{avenues[ai]}";
        }
        return $"{placeName}{dir}{blockNo}丁目";
    }

    /// <summary>都市スタート時に、ビルや草地・交差点の中央を避けて最寄り道路の停止線手前へ配置する。</summary>
    public (double X, double Z, float Heading) FindSafeRoadSpawn(double cx, double cz)
    {
        Junction? bestJct = null;
        double bestJctD2 = 450.0 * 450.0;
        foreach (var j in junctions)
        {
            double d2 = (j.X - cx) * (j.X - cx) + (j.Z - cz) * (j.Z - cz);
            if (j.Arms.Count >= 2 && d2 < bestJctD2)
            {
                bestJctD2 = d2;
                bestJct = j;
            }
        }
        if (bestJct != null)
        {
            foreach (var arm in bestJct.Arms)
            {
                var s = segs[arm.SegIndex];
                if (arm.Trim + 18.0 >= s.Len * 0.45) continue;
                double dx = arm.OutDx, dz = arm.OutDz;
                double nx = -dz, nz = dx;
                // 青看(Trim+17.5)より手前に配置して看板・信号が両方見渡せる位置から開始する
                double spawnDist = Math.Min(s.Len * 0.43, arm.Trim + 33.0);
                double sx = bestJct.X + dx * spawnDist - nx * 2.2;
                double sz = bestJct.Z + dz * spawnDist - nz * 2.2;
                if (HitBlock(sx, sz, RoadY + 1f, 2.2f) != null) continue;
                float hdg = (float)((Math.Atan2(-dx, -dz) * 180.0 / Math.PI + 360.0) % 360.0);
                return (sx, sz, hdg);
            }
        }

        const double gridStep = CityCell * 2;
        long nx0 = (long)Math.Round(cx / gridStep);
        long nz0 = (long)Math.Round(cz / gridStep);
        double bestStD2 = double.MaxValue;
        (double X, double Z, float Heading)? bestSt = null;
        for (long dx = -3; dx <= 3; dx++)
        {
            for (long dz = -3; dz <= 3; dz++)
            {
                long kx = nx0 + dx, kz = nz0 + dz;
                if (HasVertStreetEdge(kx, kz))
                {
                    double sx = kx * gridStep - 1.9;
                    double sz = (kz + 0.72) * gridStep;
                    double d2 = (sx - cx) * (sx - cx) + (sz - cz) * (sz - cz);
                    if (d2 < bestStD2 && HitBlock(sx, sz, StreetY(sx, sz) + 1f, 2.2f) == null)
                    {
                        bestStD2 = d2;
                        bestSt = (sx, sz, 0f);
                    }
                }
                if (HasHorizStreetEdge(kx, kz))
                {
                    double sx = (kx + 0.72) * gridStep;
                    double sz = kz * gridStep + 1.9;
                    double d2 = (sx - cx) * (sx - cx) + (sz - cz) * (sz - cz);
                    if (d2 < bestStD2 && HitBlock(sx, sz, StreetY(sx, sz) + 1f, 2.2f) == null)
                    {
                        bestStD2 = d2;
                        bestSt = (sx, sz, 90f);
                    }
                }
            }
        }
        if (bestSt is { } st) return st;

        if (HitBlock(cx, cz, SurfaceY(cx, cz) + 1f, 2.2f) != null)
        {
            for (int r = 1; r <= 6; r++)
            {
                for (int a = 0; a < 8; a++)
                {
                    double ang = a * Math.PI * 0.25;
                    double tx = cx + Math.Sin(ang) * (r * 12.0);
                    double tz = cz + Math.Cos(ang) * (r * 12.0);
                    if (HitBlock(tx, tz, SurfaceY(tx, tz) + 1f, 2.2f) == null)
                        return (tx, tz, 0f);
                }
            }
        }
        return (cx, cz, 0f);
    }

    public (string RoadLabel, bool OnSidewalk, string? AheadLabel, double? AheadDist) GetRoadNavSummary(double x, double z, float headingDeg)
    {
        double hx = Math.Sin(headingDeg * Math.PI / 180.0);
        double hz = Math.Cos(headingDeg * Math.PI / 180.0);

        int bestSeg = -1;
        double bestSegDist = 11.0;
        double bestSegT = 0;
        foreach (int i in nearSegs)
        {
            double sd = SegDistance(segs[i], x, z, out double t);
            if (sd < bestSegDist)
            {
                bestSegDist = sd;
                bestSeg = i;
                bestSegT = t;
            }
        }
        if (bestSeg >= 0)
        {
            var s = segs[bestSeg];
            double dot = s.Dx * hx + s.Dz * hz;
            int aheadJi = dot >= 0 ? s.JctB : s.JctA;
            if (aheadJi < 0) aheadJi = dot >= 0 ? s.JctA : s.JctB;
            string? aheadName = null;
            double? aheadDist = null;
            if (aheadJi >= 0)
            {
                var j = junctions[aheadJi];
                double jdx = j.X - x, jdz = j.Z - z;
                double jd = Math.Sqrt(jdx * jdx + jdz * jdz);
                if (jd > 18 && jd < 4000 && (jdx * hx + jdz * hz) / jd > 0.25)
                {
                    aheadName = GetJunctionName(j);
                    aheadDist = jd;
                }
            }
            string typeTag = s.Road.Type switch
            {
                RoadType.Expressway => "（高速）",
                RoadType.MegaBridge => "（海上橋）",
                _ => "",
            };
            return ($"{s.Road.Name}{typeTag}", false, aheadName, aheadDist);
        }

        foreach (var j in junctions)
        {
            double jd2 = (j.X - x) * (j.X - x) + (j.Z - z) * (j.Z - z);
            if (jd2 <= (j.Radius + 5.0) * (j.Radius + 5.0))
                return ($"交差点：{GetJunctionName(j)}", false, null, null);
        }

        foreach (var ap in airports)
        {
            double adx = x - ap.X, adz = z - ap.Z;
            double along = adx * ap.Dx + adz * ap.Dz;
            double perp = Math.Abs(-adx * ap.Dz + adz * ap.Dx);
            if (Math.Abs(along) <= 320 && perp <= 26)
                return ($"滑走路：{ap.Name}", false, null, null);
        }

        if (TryGetCityStreetInfo(x, z, out _, out _, out bool onSidewalk))
        {
            const double gridStep = CityCell * 2;
            long nx = (long)Math.Floor(x / gridStep + 0.5);
            long nz = (long)Math.Floor(z / gridStep + 0.5);
            double ax = Math.Abs(x - nx * gridStep), az = Math.Abs(z - nz * gridStep);
            bool alongEW = (ax <= 5.5 && az <= 5.5) ? Math.Abs(hx) >= Math.Abs(hz) : ax > az;

            string? aheadName = null;
            double? aheadDist = null;
            if (alongEW)
            {
                int dir = hx >= 0 ? 1 : -1;
                long kzLine = nz;
                long startKx = (long)Math.Floor(x / gridStep) + (dir > 0 ? 1 : 0);
                for (int step = 0; step < 5; step++)
                {
                    long kxNode = startKx + step * dir;
                    double tx = kxNode * gridStep, tz = kzLine * gridStep;
                    double d = Math.Sqrt((tx - x) * (tx - x) + (tz - z) * (tz - z));
                    if (d < 12) continue;
                    bool hasN = HasVertStreetEdge(kxNode, kzLine);
                    bool hasS = HasVertStreetEdge(kxNode, kzLine - 1);
                    if (hasN || hasS)
                    {
                        aheadName = GetStreetCrossName(kxNode, kzLine);
                        aheadDist = d;
                        break;
                    }
                    bool cont = dir > 0 ? HasHorizStreetEdge(kxNode, kzLine) : HasHorizStreetEdge(kxNode - 1, kzLine);
                    if (!cont) break;
                }
            }
            else
            {
                int dir = hz >= 0 ? 1 : -1;
                long kxLine = nx;
                long startKz = (long)Math.Floor(z / gridStep) + (dir > 0 ? 1 : 0);
                for (int step = 0; step < 5; step++)
                {
                    long kzNode = startKz + step * dir;
                    double tx = kxLine * gridStep, tz = kzNode * gridStep;
                    double d = Math.Sqrt((tx - x) * (tx - x) + (tz - z) * (tz - z));
                    if (d < 12) continue;
                    bool hasE = HasHorizStreetEdge(kxLine, kzNode);
                    bool hasW = HasHorizStreetEdge(kxLine - 1, kzNode);
                    if (hasE || hasW)
                    {
                        aheadName = GetStreetCrossName(kxLine, kzNode);
                        aheadDist = d;
                        break;
                    }
                    bool cont = dir > 0 ? HasVertStreetEdge(kxLine, kzNode) : HasVertStreetEdge(kxLine, kzNode - 1);
                    if (!cont) break;
                }
            }

            var (placeName, _) = NearestPlace(x, z);
            string axisLabel = alongEW ? "東西通り" : "南北通り";
            return ($"一般道：{placeName} {axisLabel}", onSidewalk, aheadName, aheadDist);
        }

        if (Altitude > 2f) return ("上空飛行", false, null, null);
        if (IsInWater(x, z)) return ("水上・海上", false, null, null);
        return ("フリー走行（一般エリア）", false, null, null);
    }
}
