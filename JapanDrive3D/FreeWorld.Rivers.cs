using System.Numerics;
using Raylib_cs;
using static JapanDrive.Draw;
using PointF = System.Drawing.PointF;

namespace JapanDrive;

// FreeWorld：河川（堤防・護岸・水流）の構築と描画
public sealed partial class FreeWorld
{
    // ---------------- 河川（滑らかな堤防・護岸・アニメーション水流） ----------------

    private readonly struct BankProfile
    {
        public readonly float D0, D1, D2, D3, D4, D5, D6;
        public readonly float Y0, Y1, Y2, Y3, Y4, Y5, Y6;
        public readonly float IsUrban, RoadClear, PlainAllowed, Noise, BankWeight;

        public BankProfile(
            float d0, float d1, float d2, float d3, float d4, float d5, float d6,
            float y0, float y1, float y2, float y3, float y4, float y5, float y6,
            float isUrban, float roadClear, float plainAllowed, float noise, float bankWeight)
        {
            D0 = d0; D1 = d1; D2 = d2; D3 = d3; D4 = d4; D5 = d5; D6 = d6;
            Y0 = y0; Y1 = y1; Y2 = y2; Y3 = y3; Y4 = y4; Y5 = y5; Y6 = y6;
            IsUrban = isUrban; RoadClear = roadClear; PlainAllowed = plainAllowed;
            Noise = noise; BankWeight = bankWeight;
        }

        public float EvalY(double dist)
        {
            float d = (float)dist;
            if (d <= D1) return LerpF(Y0, Y1, (d - D0) / Math.Max(0.1f, D1 - D0));
            if (d <= D2) return LerpF(Y1, Y2, (d - D1) / Math.Max(0.1f, D2 - D1));
            if (d <= D3) return LerpF(Y2, Y3, (d - D2) / Math.Max(0.1f, D3 - D2));
            if (d <= D4) return LerpF(Y3, Y4, (d - D3) / Math.Max(0.1f, D4 - D3));
            if (d <= D5) return LerpF(Y4, Y5, (d - D4) / Math.Max(0.1f, D5 - D4));
            if (d <= D6) return LerpF(Y5, Y6, (d - D5) / Math.Max(0.1f, D6 - D5));
            return Y6;
        }
    }

    private static float LerpF(float a, float b, float t) => a + (b - a) * Math.Clamp(t, 0f, 1f);

    private bool IsInsideCityGrid(double x, double z)
    {
        foreach (var pl in Places)
        {
            double r = pl.Radius * 0.96;
            double dx = x - pl.X, dz = z - pl.Z;
            if (Math.Abs(dx) < r && Math.Abs(dz) < r && dx * dx + dz * dz < r * r)
                return true;
        }
        return false;
    }

    /// <summary>全28河川について、橋梁・都市街区・海岸河口を整合させた3D河川メッシュ用サンプルを構築する。</summary>
    private void BuildRivers()
    {
        rivers.Clear();
        var worldPts = new List<(double X, double Z)>(512);
        var localSegs = new List<int>(64);

        foreach (var (name, rank, latLonPts) in LandRaster.Rivers)
        {
            worldPts.Clear();
            foreach (var (lat, lon) in latLonPts)
            {
                var (wx, wz) = FromLatLon(lat, lon);
                if (worldPts.Count == 0
                    || (wx - worldPts[^1].X) * (wx - worldPts[^1].X) + (wz - worldPts[^1].Z) * (wz - worldPts[^1].Z) >= 100.0)
                    worldPts.Add((wx, wz));
            }
            if (latLonPts.Length >= 2)
            {
                var last = FromLatLon(latLonPts[^1].Lat, latLonPts[^1].Lon);
                if (worldPts.Count == 0) worldPts.Add(last);
                else worldPts[^1] = last;
            }
            int n = worldPts.Count;
            if (n < 2) continue;

            double minX = double.MaxValue, maxX = double.MinValue, minZ = double.MaxValue, maxZ = double.MinValue;
            foreach (var (wx, wz) in worldPts)
            {
                if (wx < minX) minX = wx;
                if (wx > maxX) maxX = wx;
                if (wz < minZ) minZ = wz;
                if (wz > maxZ) maxZ = wz;
            }
            const double pad = 120.0;
            localSegs.Clear();
            for (int si = 0; si < segs.Count; si++)
            {
                var s = segs[si];
                double sMinX = Math.Min(s.Ax, s.Bx), sMaxX = Math.Max(s.Ax, s.Bx);
                double sMinZ = Math.Min(s.Az, s.Bz), sMaxZ = Math.Max(s.Az, s.Bz);
                if (sMaxX >= minX - pad && sMinX <= maxX + pad && sMaxZ >= minZ - pad && sMinZ <= maxZ + pad)
                    localSegs.Add(si);
            }

            // 接線・平滑法線・累積距離を算出する
            var rawTx = new double[n];
            var rawTz = new double[n];
            var cumS = new float[n];
            for (int i = 0; i < n; i++)
            {
                if (i > 0)
                {
                    double dx = worldPts[i].X - worldPts[i - 1].X, dz = worldPts[i].Z - worldPts[i - 1].Z;
                    cumS[i] = cumS[i - 1] + (float)Math.Sqrt(dx * dx + dz * dz);
                }
                int ia = Math.Max(0, i - 1), ib = Math.Min(n - 1, i + 1);
                double tx = worldPts[ib].X - worldPts[ia].X, tz = worldPts[ib].Z - worldPts[ia].Z;
                double tl = Math.Max(1e-6, Math.Sqrt(tx * tx + tz * tz));
                rawTx[i] = tx / tl;
                rawTz[i] = tz / tl;
            }
            float totalLen = Math.Max(1f, cumS[^1]);

            var rawLeftB = new float[n];
            var rawRightB = new float[n];
            var rawFlow = new float[n];
            var halfWidths = new float[n];
            var nxs = new double[n];
            var nzs = new double[n];
            var txs = new double[n];
            var tzs = new double[n];
            var leftRoad = new float[n];
            var rightRoad = new float[n];
            var leftGround = new float[n];
            var rightGround = new float[n];
            var urbanArr = new float[n];
            var leftCity = new bool[n];
            var rightCity = new bool[n];

            for (int i = 0; i < n; i++)
            {
                double sx = 0, sz = 0;
                for (int k = -1; k <= 1; k++)
                {
                    int j = Math.Clamp(i + k, 0, n - 1);
                    sx += rawTx[j];
                    sz += rawTz[j];
                }
                double sl = Math.Max(1e-6, Math.Sqrt(sx * sx + sz * sz));
                double tx = sx / sl, tz = sz / sl;
                double nx = -tz, nz = tx;
                txs[i] = tx; tzs[i] = tz;
                nxs[i] = nx; nzs[i] = nz;

                double u = cumS[i] / totalLen;
                float hw = (float)LandRaster.RiverHalfWidth(rank, u);
                halfWidths[i] = hw;

                double cx = worldPts[i].X, cz = worldPts[i].Z;
                bool lNear = IsLand(cx + nx * (hw + 30), cz + nz * (hw + 30));
                bool lMid = IsLand(cx + nx * (hw + 85), cz + nz * (hw + 85));
                bool lFar = IsLand(cx + nx * (hw + 145), cz + nz * (hw + 145));
                bool rNear = IsLand(cx - nx * (hw + 30), cz - nz * (hw + 30));
                bool rMid = IsLand(cx - nx * (hw + 85), cz - nz * (hw + 85));
                bool rFar = IsLand(cx - nx * (hw + 145), cz - nz * (hw + 145));

                rawLeftB[i] = (lNear ? 0.55f : 0f) + (lMid ? 0.45f : 0f);
                rawRightB[i] = (rNear ? 0.55f : 0f) + (rMid ? 0.45f : 0f);
                rawFlow[i] = (lFar || rFar || IsLand(cx, cz)) ? 1f : 0f;

                double rdCenter = DistanceToRoadSet(cx, cz, localSegs);
                double rdL = DistanceToRoadSet(cx + nx * (hw + 9), cz + nz * (hw + 9), localSegs);
                double rdR = DistanceToRoadSet(cx - nx * (hw + 9), cz - nz * (hw + 9), localSegs);
                float bridgeSuppress = Smooth(11.0, 23.0, rdCenter);
                leftRoad[i] = Math.Min(bridgeSuppress, Smooth(14.5, 30.0, rdL));
                rightRoad[i] = Math.Min(bridgeSuppress, Smooth(14.5, 30.0, rdR));

                leftGround[i] = Math.Max(0f, TerrainHeight(cx + nx * (hw + 26), cz + nz * (hw + 26)));
                rightGround[i] = Math.Max(0f, TerrainHeight(cx - nx * (hw + 26), cz - nz * (hw + 26)));
                urbanArr[i] = UrbanBlend(cx, cz);
                leftCity[i] = IsInsideCityGrid(cx + nx * (hw + 12), cz + nz * (hw + 12));
                rightCity[i] = IsInsideCityGrid(cx - nx * (hw + 12), cz - nz * (hw + 12));
            }

            // 河口や合流点で護岸・流水がぶつ切りにならないよう前後サンプルを滑らかに平均化する
            float SmoothWindow(float[] arr, int idx, int radius)
            {
                float sum = 0;
                int cnt = 0;
                for (int k = idx - radius; k <= idx + radius; k++)
                {
                    int j = Math.Clamp(k, 0, n - 1);
                    sum += arr[j];
                    cnt++;
                }
                return sum / cnt;
            }

            var samples = new RiverSample[n];
            for (int i = 0; i < n; i++)
            {
                float endTaper = 1f;
                if (n > 8)
                {
                    float tailDist = totalLen - cumS[i];
                    if (tailDist < 120f && rawFlow[^1] < 0.5f)
                        endTaper = Math.Clamp(tailDist / 120f, 0f, 1f);
                }
                float lb = SmoothWindow(rawLeftB, i, 3);
                float rb = SmoothWindow(rawRightB, i, 3);
                float ff = SmoothWindow(rawFlow, i, 4) * endTaper;
                samples[i] = new RiverSample(
                    worldPts[i].X, worldPts[i].Z, txs[i], tzs[i], nxs[i], nzs[i],
                    cumS[i], halfWidths[i], lb, rb, ff, urbanArr[i],
                    leftRoad[i], rightRoad[i], leftGround[i], rightGround[i],
                    leftCity[i], rightCity[i]);
            }

            rivers.Add(new RiverRibbon
            {
                Name = name,
                Rank = rank,
                Seed = StableHash(name),
                Samples = samples,
                MinX = minX,
                MaxX = maxX,
                MinZ = minZ,
                MaxZ = maxZ,
                TotalLength = totalLen,
                MaxHalfW = (float)LandRaster.RiverHalfWidth(rank, 1.0),
            });
        }
    }

    private BankProfile ComputeBankProfile(
        float halfW, float bankW, float flowFade, float roadClear, float urban,
        float outerGround, bool cityGrid, float noise, float aerialT)
    {
        float inlandMix = bankW * flowFade;
        float waterSurfY = WaterY + 0.03f + aerialT * inlandMix * 0.45f;
        float isUrban = Math.Clamp(urban + (cityGrid ? 0.65f : 0f), 0f, 1f);
        float plainAllowed = Smooth(2.2, 0.4, outerGround);

        float d0 = 0f;
        float d1 = halfW * 0.65f;
        float d2 = halfW + 1.0f;
        float d3 = halfW + LerpF(7.0f + noise * 2.5f, 3.2f, isUrban);
        float d4 = d3 + LerpF(6.2f, 5.5f, isUrban);
        float d5 = d4 + LerpF(2.6f, 2.2f, isUrban);
        float d6 = halfW + 33.0f;

        float y0 = Math.Max(SeaY + 0.16f, waterSurfY - 0.60f);
        float y1 = Math.Max(SeaY + 0.30f, waterSurfY - 0.40f);
        float y2 = waterSurfY + 0.05f;
        if (roadClear < 0.25f) y2 = Math.Min(y2, -0.10f);

        float bridgeDropY = -0.11f;
        float ruralBarY = LerpF(-0.10f, 0.07f + noise * 0.04f, roadClear);
        float urbanWallY = cityGrid ? LerpF(-0.12f, -0.02f, roadClear) : LerpF(-0.12f, 0.06f, roadClear);
        float y3 = LerpF(ruralBarY, urbanWallY, isUrban);
        if (bankW > 0.3f && roadClear > 0.25f) y3 = Math.Max(y3, waterSurfY + 0.02f);

        float hillClimb = Math.Max(0f, outerGround * 0.58f);
        float ruralCrestY = LerpF(bridgeDropY, 0.56f + noise * 0.08f, roadClear * plainAllowed) + hillClimb;
        float urbanPromY = (cityGrid ? LerpF(-0.12f, -0.02f, roadClear) : LerpF(-0.12f, 0.05f, roadClear)) + hillClimb * 0.5f;
        float y4 = LerpF(ruralCrestY, urbanPromY, isUrban);
        float y5 = y4 - LerpF(0.02f, 0.01f, isUrban);
        float outerCap = (cityGrid || roadClear < 0.35f) ? Math.Min(outerGround - 0.08f, -0.09f) : outerGround - 0.08f;
        float y6 = outerCap;

        if (bankW < 0.999f)
        {
            float seaFloor = SeaY - 0.05f;
            y2 = LerpF(seaFloor, y2, bankW);
            y3 = LerpF(seaFloor, y3, bankW);
            y4 = LerpF(seaFloor, y4, bankW);
            y5 = LerpF(seaFloor, y5, bankW);
            y6 = LerpF(seaFloor, y6, bankW);
        }

        return new BankProfile(
            d0, d1, d2, d3, d4, d5, d6,
            y0, y1, y2, y3, y4, y5, y6,
            isUrban, roadClear, plainAllowed, noise, bankW);
    }

    /// <summary>座標 (x, z) が河川チャネル・堤防範囲にあるとき、正確な河床・河川敷・堤防高さと水没判定を返す。</summary>
    private bool TryGetRiverAt(double x, double z, out float groundY, out bool inWater)
    {
        groundY = 0;
        inWater = false;
        double bestDist = double.MaxValue;
        RiverRibbon? bestRiver = null;
        int bestIdx = -1;
        double bestT = 0;
        double bestSigned = 0;

        foreach (var r in rivers)
        {
            double reach = r.MaxHalfW + 36.0;
            if (x < r.MinX - reach || x > r.MaxX + reach || z < r.MinZ - reach || z > r.MaxZ + reach)
                continue;
            var pts = r.Samples;
            for (int i = 0; i + 1 < pts.Length; i++)
            {
                var a = pts[i];
                var b = pts[i + 1];
                double abx = b.X - a.X, abz = b.Z - a.Z;
                double len2 = abx * abx + abz * abz;
                double t = len2 > 1e-6 ? Math.Clamp(((x - a.X) * abx + (z - a.Z) * abz) / len2, 0.0, 1.0) : 0.0;
                double px = a.X + abx * t, pz = a.Z + abz * t;
                double dx = x - px, dz = z - pz;
                double d2 = dx * dx + dz * dz;
                if (d2 < bestDist)
                {
                    double nx = a.Nx + (b.Nx - a.Nx) * t;
                    double nz = a.Nz + (b.Nz - a.Nz) * t;
                    bestDist = d2;
                    bestRiver = r;
                    bestIdx = i;
                    bestT = t;
                    bestSigned = dx * nx + dz * nz;
                }
            }
        }

        if (bestRiver == null || bestDist > (bestRiver.MaxHalfW + 34.0) * (bestRiver.MaxHalfW + 34.0))
            return false;

        var sa = bestRiver.Samples[bestIdx];
        var sb = bestRiver.Samples[bestIdx + 1];
        float ft = (float)bestT;
        float halfW = LerpF(sa.HalfW, sb.HalfW, ft);
        double absD = Math.Sqrt(bestDist);
        if (absD > halfW + 33.0) return false;

        bool left = bestSigned >= 0;
        float bankW = left ? LerpF(sa.LeftBank, sb.LeftBank, ft) : LerpF(sa.RightBank, sb.RightBank, ft);
        float flowFade = LerpF(sa.FlowFade, sb.FlowFade, ft);
        if (bankW < 0.08f && flowFade < 0.12f) return false;

        float roadClear = left ? LerpF(sa.LeftRoad, sb.LeftRoad, ft) : LerpF(sa.RightRoad, sb.RightRoad, ft);
        float outerG = left ? LerpF(sa.LeftGround, sb.LeftGround, ft) : LerpF(sa.RightGround, sb.RightGround, ft);
        bool cityGrid = left ? (ft < 0.5f ? sa.LeftCityGrid : sb.LeftCityGrid) : (ft < 0.5f ? sa.RightCityGrid : sb.RightCityGrid);
        float urban = LerpF(sa.Urban, sb.Urban, ft);
        float noise = Scene.Hash((long)bestRiver.Seed + bestIdx * 131L);
        var prof = ComputeBankProfile(halfW, bankW, flowFade, roadClear, urban, outerG, cityGrid, noise, 0f);

        inWater = absD <= halfW && flowFade >= 0.1f;
        groundY = prof.EvalY(absD);
        return true;
    }

    private static Color GrassGroundColor(double wz, float urban, float noise)
    {
        float north = Math.Clamp((float)((wz / M) - 4) / 5f, 0, 1);
        var grass = Lerp(Rgb(86 + (int)(noise * 18), 146 + (int)(noise * 14), 70), Rgb(150, 175, 130), north * 0.6f);
        if (urban > 0.01f)
        {
            var urbanCol = Rgb(140 + (int)(noise * 10), 142 + (int)(noise * 10), 146 + (int)(noise * 10));
            grass = Lerp(grass, urbanCol, urban * 0.85f);
        }
        return grass;
    }

    private (int Start, int End) VisibleRiverRange(RiverRibbon r, double extraRadius)
    {
        double lim = ViewRadius + extraRadius;
        if (PX < r.MinX - lim || PX > r.MaxX + lim || PZ < r.MinZ - lim || PZ > r.MaxZ + lim)
            return (1, 0);
        var pts = r.Samples;
        double lim2 = lim * lim;
        int start = int.MaxValue, end = -1;
        for (int i = 0; i < pts.Length; i++)
        {
            double dx = pts[i].X - PX, dz = pts[i].Z - PZ;
            if (dx * dx + dz * dz <= lim2)
            {
                if (i < start) start = i;
                if (i > end) end = i;
            }
        }
        if (end < 0) return (1, 0);
        return (Math.Max(0, start - 2), Math.Min(pts.Length - 1, end + 2));
    }

    private float CurrentAerialLift()
    {
        float byHeight = Smooth(110.0, 260.0, cam.Y);
        float byView = Smooth(1600.0, 3200.0, ViewRadius) * 0.65f;
        return Math.Clamp(Math.Max(byHeight, byView), 0f, 1f);
    }

    /// <summary>河川の河床・砂利の河原・草地堤防・都市部の護岸擁壁・川辺の小石やヨシを描画する。</summary>
    private void DrawRivers(float time)
    {
        float aerialT = CurrentAerialLift();
        foreach (var r in rivers)
        {
            var (i0, i1) = VisibleRiverRange(r, r.MaxHalfW + 80.0);
            if (i1 <= i0) continue;

            Rlgl.Begin(DrawMode.Quads);
            DrawRiverRibbonSide(r, i0, i1, true, aerialT);
            DrawRiverRibbonSide(r, i0, i1, false, aerialT);
            Rlgl.End();

            DrawRiverProps(r, i0, i1, time);
        }
    }

    private void DrawRiverRibbonSide(RiverRibbon r, int i0, int i1, bool left, float aerialT)
    {
        var pts = r.Samples;
        double sign = left ? 1.0 : -1.0;

        BankProfile ProfileAt(int idx)
        {
            var s = pts[idx];
            float bankW = left ? s.LeftBank : s.RightBank;
            float roadClear = left ? s.LeftRoad : s.RightRoad;
            float outerG = left ? s.LeftGround : s.RightGround;
            bool cityGrid = left ? s.LeftCityGrid : s.RightCityGrid;
            float noise = Scene.Hash((long)r.Seed + idx * 131L);
            return ComputeBankProfile(s.HalfW, bankW, s.FlowFade, roadClear, s.Urban, outerG, cityGrid, noise, aerialT);
        }

        void EmitBand(
            in RiverSample a, in RiverSample b,
            float da0, float da1, float ya0, float ya1, Color ca0, Color ca1,
            float db0, float db1, float yb0, float yb1, Color cb0, Color cb1)
        {
            V(a.X + a.Nx * sign * da0, ya0, a.Z + a.Nz * sign * da0, ca0);
            V(a.X + a.Nx * sign * da1, ya1, a.Z + a.Nz * sign * da1, ca1);
            V(b.X + b.Nx * sign * db1, yb1, b.Z + b.Nz * sign * db1, cb1);
            V(b.X + b.Nx * sign * db0, yb0, b.Z + b.Nz * sign * db0, cb0);
        }

        void StationColors(
            in RiverSample s, in BankProfile p, int idx,
            out Color c0, out Color c1, out Color c2, out Color c3Wall, out Color c3Top, out Color c4, out Color c5, out Color c6)
        {
            float n = p.Noise;
            float blockShade = (idx % 2 == 0) ? 1.0f : 0.94f;
            var silt = Lerp(Rgb(38, 60, 56), Rgb(34, 48, 52), p.IsUrban);
            var shallowPebble = Lerp(Rgb(78, 88, 80), Rgb(68, 76, 82), p.IsUrban);
            var wetShore = Lerp(Rgb(118 - (int)(n * 10), 112 - (int)(n * 8), 96), Rgb(92, 98, 104), p.IsUrban);

            var gravelBar = Rgb(176 + (int)(n * 20), 168 + (int)(n * 16), 148 + (int)(n * 14));
            var revetWall = Rgb((int)(122 * blockShade), (int)(126 * blockShade), (int)(132 * blockShade));
            c3Wall = Lerp(gravelBar, revetWall, p.IsUrban);

            var urbanProm = Rgb(186 + (int)(n * 6), 188 + (int)(n * 6), 192 + (int)(n * 6));
            c3Top = Lerp(gravelBar, urbanProm, p.IsUrban);

            var grassCol = GrassGroundColor(s.Z, s.Urban, n);
            var leveeTurf = Lerp(Rgb(80 + (int)(n * 16), 132 + (int)(n * 16), 64), grassCol, 0.45f);
            float showPath = p.RoadClear * p.PlainAllowed;
            var crestPath = Lerp(leveeTurf, Rgb(176, 172, 162), showPath * 0.92f);
            var urbanWalk = Rgb(154 + (int)(n * 8), 156 + (int)(n * 8), 160 + (int)(n * 8));

            c0 = silt;
            c1 = shallowPebble;
            c2 = wetShore;
            c4 = Lerp(leveeTurf, urbanWalk, p.IsUrban);
            c5 = Lerp(crestPath, urbanWalk, p.IsUrban);
            c6 = grassCol;
        }

        var prevS = pts[i0];
        var prevP = ProfileAt(i0);
        StationColors(prevS, prevP, i0, out var pa0, out var pa1, out var pa2, out var pa3w, out var pa3t, out var pa4, out var pa5, out var pa6);

        int emittedQuads = 0;
        for (int i = i0; i < i1; i++)
        {
            var curS = pts[i + 1];
            var curP = ProfileAt(i + 1);
            StationColors(curS, curP, i + 1, out var pb0, out var pb1, out var pb2, out var pb3w, out var pb3t, out var pb4, out var pb5, out var pb6);

            bool hasWater = prevS.FlowFade > 0.02f || curS.FlowFade > 0.02f;
            bool hasBank = prevP.BankWeight > 0.02f || curP.BankWeight > 0.02f;

            if (hasWater || hasBank)
            {
                EmitBand(prevS, curS, prevP.D0, prevP.D1, prevP.Y0, prevP.Y1, pa0, pa1, curP.D0, curP.D1, curP.Y0, curP.Y1, pb0, pb1);
                EmitBand(prevS, curS, prevP.D1, prevP.D2, prevP.Y1, prevP.Y2, pa1, pa2, curP.D1, curP.D2, curP.Y1, curP.Y2, pb1, pb2);
                emittedQuads += 2;
            }
            if (hasBank)
            {
                EmitBand(prevS, curS, prevP.D2, prevP.D3, prevP.Y2, prevP.Y3, pa2, pa3w, curP.D2, curP.D3, curP.Y2, curP.Y3, pb2, pb3w);
                EmitBand(prevS, curS, prevP.D3, prevP.D4, prevP.Y3, prevP.Y4, pa3t, pa4, curP.D3, curP.D4, curP.Y3, curP.Y4, pb3t, pb4);
                EmitBand(prevS, curS, prevP.D4, prevP.D5, prevP.Y4, prevP.Y5, pa4, pa5, curP.D4, curP.D5, curP.Y4, curP.Y5, pb4, pb5);
                EmitBand(prevS, curS, prevP.D5, prevP.D6, prevP.Y5, prevP.Y6, pa5, pa6, curP.D5, curP.D6, curP.Y5, curP.Y6, pb5, pb6);
                emittedQuads += 4;
            }

            if (emittedQuads >= 360)
            {
                Rlgl.End();
                Rlgl.Begin(DrawMode.Quads);
                emittedQuads = 0;
            }

            prevS = curS;
            prevP = curP;
            pa0 = pb0; pa1 = pb1; pa2 = pb2; pa3w = pb3w; pa3t = pb3t; pa4 = pb4; pa5 = pb5; pa6 = pb6;
        }
    }

    /// <summary>農村・中上流の河原に川石や風になびくヨシ群生を描画して水辺のディテールを高める。</summary>
    private void DrawRiverProps(RiverRibbon r, int i0, int i1, float time)
    {
        if (Altitude > 160) return;
        const double propMaxDist2 = 520.0 * 520.0;
        var pts = r.Samples;

        Rlgl.Begin(DrawMode.Quads);
        int quads = 0;
        for (int i = i0; i <= i1; i++)
        {
            var s = pts[i];
            if (s.Urban > 0.45f) continue;
            double dx = s.X - PX, dz = s.Z - PZ;
            if (dx * dx + dz * dz > propMaxDist2) continue;

            for (int side = -1; side <= 1; side += 2)
            {
                bool left = side > 0;
                float bankW = left ? s.LeftBank : s.RightBank;
                float roadClear = left ? s.LeftRoad : s.RightRoad;
                bool cityGrid = left ? s.LeftCityGrid : s.RightCityGrid;
                if (bankW < 0.7f || roadClear < 0.65f || cityGrid) continue;

                long sid = (long)r.Seed + i * 7919L + (left ? 17L : 53L);
                float h0 = Scene.Hash(sid);
                float noise = Scene.Hash((long)r.Seed + i * 131L);
                var prof = ComputeBankProfile(
                    s.HalfW, bankW, s.FlowFade, roadClear, s.Urban,
                    left ? s.LeftGround : s.RightGround, cityGrid, noise, 0f);

                // 川石（河原と水際の礫）
                if (h0 < 0.46f)
                {
                    float lat = prof.D2 + 0.8f + Scene.Hash(sid + 1) * Math.Max(1.0f, prof.D3 - prof.D2 - 1.5f);
                    float along = (Scene.Hash(sid + 2) - 0.5f) * 16f;
                    double rx = s.X + s.Nx * side * lat + s.Tx * along;
                    double rz = s.Z + s.Nz * side * lat + s.Tz * along;
                    float ry = prof.EvalY(lat) - 0.06f;
                    float rad = 0.65f + Scene.Hash(sid + 3) * 0.85f;
                    float hRock = rad * (0.45f + Scene.Hash(sid + 4) * 0.25f);
                    var rockTop = Rgb(126, 130, 128);
                    var rockSide = Rgb(92, 96, 94);

                    V(rx - rad * 0.7f, ry + hRock, rz - rad * 0.6f, rockTop);
                    V(rx + rad * 0.7f, ry + hRock, rz - rad * 0.5f, rockTop);
                    V(rx + rad * 0.6f, ry + hRock, rz + rad * 0.7f, rockTop);
                    V(rx - rad * 0.6f, ry + hRock, rz + rad * 0.6f, rockTop);

                    V(rx - rad, ry, rz + rad, rockSide);
                    V(rx + rad, ry, rz + rad, rockSide);
                    V(rx + rad * 0.6f, ry + hRock, rz + rad * 0.7f, rockSide);
                    V(rx - rad * 0.6f, ry + hRock, rz + rad * 0.6f, rockSide);

                    V(rx + rad, ry, rz + rad, rockSide);
                    V(rx + rad, ry, rz - rad, rockSide);
                    V(rx + rad * 0.7f, ry + hRock, rz - rad * 0.5f, rockSide);
                    V(rx + rad * 0.6f, ry + hRock, rz + rad * 0.7f, rockSide);
                    quads += 3;
                }

                // 揺れるヨシ・ススキ群生（水際の湿地）
                if (Scene.Hash(sid + 9) < 0.42f)
                {
                    float lat = prof.D2 + 1.2f + Scene.Hash(sid + 10) * 3.0f;
                    float along = (Scene.Hash(sid + 11) - 0.5f) * 14f;
                    double rx = s.X + s.Nx * side * lat + s.Tx * along;
                    double rz = s.Z + s.Nz * side * lat + s.Tz * along;
                    float ry = prof.EvalY(lat) - 0.04f;
                    float sway = MathF.Sin(time * 2.2f + Scene.Hash(sid + 12) * 6.28f) * 0.22f;
                    float tall = 1.15f + Scene.Hash(sid + 13) * 0.55f;
                    var reedBase = Rgb(76, 114, 58);
                    var reedTip = Rgb(146, 152, 92);

                    V(rx - 0.28f, ry, rz - 0.1f, reedBase);
                    V(rx + 0.28f, ry, rz + 0.1f, reedBase);
                    V(rx + 0.16f + sway, ry + tall, rz + 0.08f + sway * 0.5f, reedTip);
                    V(rx - 0.16f + sway, ry + tall, rz - 0.08f + sway * 0.5f, reedTip);

                    V(rx - 0.1f, ry, rz - 0.28f, reedBase);
                    V(rx + 0.1f, ry, rz + 0.28f, reedBase);
                    V(rx + 0.08f + sway, ry + tall * 0.92f, rz + 0.16f + sway * 0.5f, reedTip);
                    V(rx - 0.08f + sway, ry + tall * 0.92f, rz - 0.16f + sway * 0.5f, reedTip);
                    quads += 2;
                }

                if (quads >= 320)
                {
                    Rlgl.End();
                    Rlgl.Begin(DrawMode.Quads);
                    quads = 0;
                }
            }
        }
        Rlgl.End();
    }

    /// <summary>DrawWater の半透明パス上で滑らかな川のグラデーション水面・岸辺の白波・下流への流水紋様を描画する。</summary>
    private void DrawRiverWater(float time)
    {
        float aerialT = CurrentAerialLift();
        foreach (var r in rivers)
        {
            var (i0, i1) = VisibleRiverRange(r, r.MaxHalfW + 80.0);
            if (i1 <= i0) continue;
            DrawRiverWaterSurface(r, i0, i1, time, aerialT);
            DrawRiverFlowStreaks(r, i0, i1, time, aerialT);
        }
    }

    private void WaterVert(double wx, float wy, double wz, Color baseCol, float baseAlpha, float flowFade)
    {
        var p = R(wx, wy, wz);
        float dist = Vector3.Distance(p, cam);
        var fogged = scene.FogC(baseCol, dist);
        float fogMix = Math.Clamp(dist / (float)Math.Max(400, ViewRadius * 0.92), 0f, 1f);
        float alpha = (baseAlpha + (255f - baseAlpha) * fogMix) * flowFade;
        Rlgl.Color4ub(fogged.R, fogged.G, fogged.B, (byte)Math.Clamp(alpha, 0, 255));
        Rlgl.Vertex3f(p.X, p.Y, p.Z);
    }

    private void OverlayWaterVert(double wx, float wy, double wz, Color baseCol, float alpha)
    {
        var p = R(wx, wy, wz);
        float dist = Vector3.Distance(p, cam);
        var fogged = scene.FogC(baseCol, dist);
        float fogMix = Math.Clamp(dist / (float)Math.Max(350, ViewRadius * 0.85), 0f, 1f);
        float a = alpha * (1f - fogMix);
        Rlgl.Color4ub(fogged.R, fogged.G, fogged.B, (byte)Math.Clamp(a, 0, 255));
        Rlgl.Vertex3f(p.X, p.Y, p.Z);
    }

    private void DrawRiverWaterSurface(RiverRibbon r, int i0, int i1, float time, float aerialT)
    {
        var pts = r.Samples;
        ReadOnlySpan<float> lanes = stackalloc float[] { -1.0f, -0.58f, 0.0f, 0.58f, 1.0f };
        float speed = r.Rank <= 4 ? 14f : 18f;

        float SurfaceYAt(in RiverSample s)
        {
            float inlandMix = Math.Min(s.LeftBank, s.RightBank) * s.FlowFade;
            return WaterY + 0.03f + aerialT * inlandMix * 0.45f;
        }

        Color LaneColor(in RiverSample s, int li, out float alpha)
        {
            float wave = MathF.Sin(s.S * 0.055f - time * speed * 0.25f + li * 1.15f) * 0.5f + 0.5f;
            float lift = wave * 16f;
            Color rural, city;
            if (li == 2)
            {
                rural = Rgb(22 + (int)lift, 114 + (int)lift, 152 + (int)(lift * 0.7f));
                city = Rgb(26 + (int)lift, 90 + (int)lift, 124 + (int)(lift * 0.7f));
                alpha = 212f;
            }
            else if (li == 1 || li == 3)
            {
                rural = Rgb(36 + (int)lift, 148 + (int)lift, 178 + (int)(lift * 0.7f));
                city = Rgb(42 + (int)lift, 120 + (int)lift, 154 + (int)(lift * 0.7f));
                alpha = 198f;
            }
            else
            {
                rural = Rgb(90 + (int)(lift * 0.8f), 186 + (int)(lift * 0.8f), 196 + (int)(lift * 0.6f));
                city = Rgb(78 + (int)(lift * 0.8f), 146 + (int)(lift * 0.8f), 168 + (int)(lift * 0.6f));
                alpha = 152f;
            }
            return Lerp(rural, city, s.Urban);
        }

        int quads = 0;
        for (int i = i0; i < i1; i++)
        {
            var a = pts[i];
            var b = pts[i + 1];
            if (a.FlowFade <= 0.02f && b.FlowFade <= 0.02f) continue;

            float ya = SurfaceYAt(a), yb = SurfaceYAt(b);
            for (int li = 0; li < lanes.Length - 1; li++)
            {
                float u0 = lanes[li], u1 = lanes[li + 1];
                var ca0 = LaneColor(a, li, out float aa0);
                var ca1 = LaneColor(a, li + 1, out float aa1);
                var cb0 = LaneColor(b, li, out float ab0);
                var cb1 = LaneColor(b, li + 1, out float ab1);

                WaterVert(a.X + a.Nx * a.HalfW * u0, ya, a.Z + a.Nz * a.HalfW * u0, ca0, aa0, a.FlowFade);
                WaterVert(a.X + a.Nx * a.HalfW * u1, ya, a.Z + a.Nz * a.HalfW * u1, ca1, aa1, a.FlowFade);
                WaterVert(b.X + b.Nx * b.HalfW * u1, yb, b.Z + b.Nz * b.HalfW * u1, cb1, ab1, b.FlowFade);
                WaterVert(b.X + b.Nx * b.HalfW * u0, yb, b.Z + b.Nz * b.HalfW * u0, cb0, ab0, b.FlowFade);
                quads++;
            }

            if (quads >= 320)
            {
                Rlgl.End();
                Rlgl.Begin(DrawMode.Quads);
                quads = 0;
            }
        }
    }

    private void DrawRiverFlowStreaks(RiverRibbon r, int i0, int i1, float time, float aerialT)
    {
        var pts = r.Samples;
        float speed = r.Rank <= 4 ? 19f : 23f;
        var foamCol = Rgb(228, 248, 252);
        var glintCol = Rgb(208, 242, 250);

        // 1) 岸辺の白波・さざなみリボン
        int quads = 0;
        for (int i = i0; i < i1; i++)
        {
            var a = pts[i];
            var b = pts[i + 1];
            if (a.FlowFade <= 0.05f && b.FlowFade <= 0.05f) continue;
            double dx = a.X - PX, dz = a.Z - PZ;
            if (dx * dx + dz * dz > 1400.0 * 1400.0) continue;

            float ya = WaterY + 0.042f + aerialT * Math.Min(a.LeftBank, a.RightBank) * a.FlowFade * 0.45f;
            float yb = WaterY + 0.042f + aerialT * Math.Min(b.LeftBank, b.RightBank) * b.FlowFade * 0.45f;

            for (int side = -1; side <= 1; side += 2)
            {
                float bankA = side > 0 ? a.LeftBank : a.RightBank;
                float bankB = side > 0 ? b.LeftBank : b.RightBank;
                if (bankA <= 0.1f && bankB <= 0.1f) continue;

                float pulseA = MathF.Sin(a.S * 0.11f - time * 3.6f + side * 1.9f) * 0.5f + 0.5f;
                float pulseB = MathF.Sin(b.S * 0.11f - time * 3.6f + side * 1.9f) * 0.5f + 0.5f;
                float outerU = 0.995f;
                float innerUA = 0.92f - pulseA * 0.035f;
                float innerUB = 0.92f - pulseB * 0.035f;
                float aa = (55f + pulseA * 80f) * a.FlowFade * bankA * (1f - a.Urban * 0.45f);
                float ab = (55f + pulseB * 80f) * b.FlowFade * bankB * (1f - b.Urban * 0.45f);

                OverlayWaterVert(a.X + a.Nx * side * a.HalfW * innerUA, ya, a.Z + a.Nz * side * a.HalfW * innerUA, foamCol, aa * 0.25f);
                OverlayWaterVert(a.X + a.Nx * side * a.HalfW * outerU, ya, a.Z + a.Nz * side * a.HalfW * outerU, foamCol, aa);
                OverlayWaterVert(b.X + b.Nx * side * b.HalfW * outerU, yb, b.Z + b.Nz * side * b.HalfW * outerU, foamCol, ab);
                OverlayWaterVert(b.X + b.Nx * side * b.HalfW * innerUB, yb, b.Z + b.Nz * side * b.HalfW * innerUB, foamCol, ab * 0.25f);
                quads++;
            }

            if (quads >= 320)
            {
                Rlgl.End();
                Rlgl.Begin(DrawMode.Quads);
                quads = 0;
            }
        }

        // 2) 下流へ向かって連続的に流れる滑らかな流心・細波リボン
        float sMin = pts[i0].S;
        float sMax = pts[i1].S;
        const float period = 52f;
        const float streakLen = 34f;
        ReadOnlySpan<float> baseLanes = stackalloc float[] { -0.54f, -0.18f, 0.20f, 0.56f };

        for (int li = 0; li < baseLanes.Length; li++)
        {
            float travel = (time * speed + li * 13.7f) % period;
            float firstS = MathF.Ceiling((sMin - travel) / period) * period + travel;
            int scan = i0;

            bool SampleAtS(float targetS, out double sx, out double sz, out double snx, out double snz, out float shw, out float sf, out float sy)
            {
                sx = sz = snx = snz = 0;
                shw = sf = sy = 0;
                while (scan + 1 < i1 && pts[scan + 1].S < targetS) scan++;
                if (scan >= i1 || targetS < pts[scan].S || targetS > pts[scan + 1].S) return false;
                var a = pts[scan];
                var b = pts[scan + 1];
                float t = (targetS - a.S) / Math.Max(0.1f, b.S - a.S);
                sx = a.X + (b.X - a.X) * t;
                sz = a.Z + (b.Z - a.Z) * t;
                snx = a.Nx + (b.Nx - a.Nx) * t;
                snz = a.Nz + (b.Nz - a.Nz) * t;
                shw = LerpF(a.HalfW, b.HalfW, t);
                sf = LerpF(a.FlowFade, b.FlowFade, t);
                float inland = LerpF(Math.Min(a.LeftBank, a.RightBank), Math.Min(b.LeftBank, b.RightBank), t) * sf;
                sy = WaterY + 0.044f + aerialT * inland * 0.45f;
                return true;
            }

            for (float sHead = firstS; sHead <= sMax; sHead += period)
            {
                float sTail = sHead - streakLen;
                float sMid = sHead - streakLen * 0.48f;
                if (sTail < sMin) continue;
                if (!SampleAtS(sTail, out double tx0, out double tz0, out double tnx, out double tnz, out float thw, out float tf, out float ty)) continue;
                if (!SampleAtS(sMid, out double mx0, out double mz0, out double mnx, out double mnz, out float mhw, out float mf, out float my)) continue;
                if (mf <= 0.08f) continue;
                double mdx = mx0 - PX, mdz = mz0 - PZ;
                if (mdx * mdx + mdz * mdz > 1500.0 * 1500.0) continue;
                if (!SampleAtS(sHead, out double hx0, out double hz0, out double hnx, out double hnz, out float hhw, out float hf, out float hy)) continue;

                float uTail = baseLanes[li] + MathF.Sin(sTail * 0.025f + li * 2.1f) * 0.12f;
                float uMid = baseLanes[li] + MathF.Sin(sMid * 0.025f + li * 2.1f) * 0.12f;
                float uHead = baseLanes[li] + MathF.Sin(sHead * 0.025f + li * 2.1f) * 0.12f;
                float wMid = 0.78f + (r.Rank <= 4 ? 0.28f : 0f);
                float alphaMid = 82f * mf;

                // 尾→中間（フェードイン）
                OverlayWaterVert(tx0 + tnx * thw * uTail, ty, tz0 + tnz * thw * uTail, glintCol, 0);
                OverlayWaterVert(tx0 + tnx * thw * uTail, ty, tz0 + tnz * thw * uTail, glintCol, 0);
                OverlayWaterVert(mx0 + mnx * (mhw * uMid + wMid * 0.5f), my, mz0 + mnz * (mhw * uMid + wMid * 0.5f), glintCol, alphaMid);
                OverlayWaterVert(mx0 + mnx * (mhw * uMid - wMid * 0.5f), my, mz0 + mnz * (mhw * uMid - wMid * 0.5f), glintCol, alphaMid);

                // 中間→先端（フェードアウト）
                OverlayWaterVert(mx0 + mnx * (mhw * uMid - wMid * 0.5f), my, mz0 + mnz * (mhw * uMid - wMid * 0.5f), glintCol, alphaMid);
                OverlayWaterVert(mx0 + mnx * (mhw * uMid + wMid * 0.5f), my, mz0 + mnz * (mhw * uMid + wMid * 0.5f), glintCol, alphaMid);
                OverlayWaterVert(hx0 + hnx * hhw * uHead, hy, hz0 + hnz * hhw * uHead, glintCol, 0);
                OverlayWaterVert(hx0 + hnx * hhw * uHead, hy, hz0 + hnz * hhw * uHead, glintCol, 0);
                quads += 2;

                if (quads >= 320)
                {
                    Rlgl.End();
                    Rlgl.Begin(DrawMode.Quads);
                    quads = 0;
                }
            }
        }
    }
}
