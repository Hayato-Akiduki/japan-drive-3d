using System.Numerics;
using Raylib_cs;
using static JapanDrive.Draw;
using PointF = System.Drawing.PointF;

namespace JapanDrive;

// FreeWorld：市街地の一般道（街路・信号・横断歩道）の構築と描画
public sealed partial class FreeWorld
{
    private float StreetY(double x, double z) => Math.Max(0.08f, BaseGroundY(x, z) + 0.05f);

    private static long FloorDiv(long a, long b) => a >= 0 ? a / b : -((-a + b - 1) / b);

    private double FullRoadDistance(double x, double z) => FastRoadDistance(x, z, 40.0);

    private bool IsRiverStreetBlocked(double x, double z, List<RiverRibbon> localRivers)
    {
        foreach (var r in localRivers)
        {
            double reach = r.MaxHalfW + 14.0;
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
                float hw = LerpF(a.HalfW, b.HalfW, (float)t);
                double limit = hw + 11.5;
                if (dx * dx + dz * dz <= limit * limit)
                {
                    float ff = LerpF(a.FlowFade, b.FlowFade, (float)t);
                    float lb = LerpF(a.LeftBank, b.LeftBank, (float)t);
                    float rb = LerpF(a.RightBank, b.RightBank, (float)t);
                    if (ff >= 0.1f || lb > 0.1f || rb > 0.1f) return true;
                }
            }
        }
        return false;
    }

    private bool IsStreetPointClear(double x, double z, List<Place> localPlaces, List<RiverRibbon> localRivers, double radiusFactor)
    {
        bool inPlace = false;
        foreach (var pl in localPlaces)
        {
            double dx = x - pl.X, dz = z - pl.Z;
            double lim = pl.Radius * radiusFactor;
            if (dx * dx + dz * dz <= lim * lim) { inPlace = true; break; }
        }
        if (!inPlace) return false;
        if (!IsLand(x, z)) return false;
        float bh = BaseGroundY(x, z);
        if (bh < -0.04f || bh > 7.5f) return false;
        if (IsRiverStreetBlocked(x, z, localRivers)) return false;
        if (AirportDistance(x, z) < 24.0) return false;
        return FullRoadDistance(x, z) >= 16.5;
    }

    private void PushOrientedBox(double ox, float oy, double oz, double fdx, double fdz,
        float lx, float ly, float lz, float w, float h, float d, Color col, float dist, ref int quads, bool lit = false)
    {
        double nx = -fdz, nz = fdx;
        float hx = w * 0.5f, hy = h * 0.5f, hz = d * 0.5f;
        float x0 = lx - hx, x1 = lx + hx;
        float y0 = oy + ly - hy, y1 = oy + ly + hy;
        float z0 = lz - hz, z1 = lz + hz;

        Color cTop = scene.FogC(lit ? col : ShadeColor(col, 1.06f), dist, lit);
        Color cFront = scene.FogC(lit ? col : ShadeColor(col, 0.96f), dist, lit);
        Color cSide = scene.FogC(lit ? col : ShadeColor(col, 0.84f), dist, lit);
        Color cBack = scene.FogC(lit ? col : ShadeColor(col, 0.76f), dist, lit);

        void Emit(float u0, float yy0, float v0, float u1, float yy1, float v1,
            float u2, float yy2, float v2, float u3, float yy3, float v3, Color c)
        {
            var p0 = R(ox + nx * u0 + fdx * v0, yy0, oz + nz * u0 + fdz * v0);
            var p1 = R(ox + nx * u1 + fdx * v1, yy1, oz + nz * u1 + fdz * v1);
            var p2 = R(ox + nx * u2 + fdx * v2, yy2, oz + nz * u2 + fdz * v2);
            var p3 = R(ox + nx * u3 + fdx * v3, yy3, oz + nz * u3 + fdz * v3);
            Rlgl.Color4ub(c.R, c.G, c.B, c.A);
            Rlgl.Vertex3f(p0.X, p0.Y, p0.Z);
            Rlgl.Vertex3f(p1.X, p1.Y, p1.Z);
            Rlgl.Vertex3f(p2.X, p2.Y, p2.Z);
            Rlgl.Vertex3f(p3.X, p3.Y, p3.Z);
        }

        // 上面・下面
        Emit(x1, y1, z0, x0, y1, z0, x0, y1, z1, x1, y1, z1, cTop);
        Emit(x0, y0, z0, x1, y0, z0, x1, y0, z1, x0, y0, z1, cBack);
        // 前面 (+z) / 背面 (-z)
        Emit(x0, y0, z1, x1, y0, z1, x1, y1, z1, x0, y1, z1, cFront);
        Emit(x1, y0, z0, x0, y0, z0, x0, y1, z0, x1, y1, z0, cBack);
        // 左右側面
        Emit(x1, y0, z1, x1, y0, z0, x1, y1, z0, x1, y1, z1, cSide);
        Emit(x0, y0, z0, x0, y0, z1, x0, y1, z1, x0, y1, z0, cSide);
        quads += 6;
        if (quads >= 900)
        {
            Rlgl.End();
            Rlgl.Begin(DrawMode.Quads);
            quads = 0;
        }
    }

    private void PushTaperedPole(double wx, float wy, double wz, float rTop, float rBot, float h, Color baseCol, float dist, ref int quads)
    {
        Color c = scene.FogC(baseCol, dist);
        Color cDark = scene.FogC(ShadeColor(baseCol, 0.85f), dist);
        var pB0 = R(wx - rBot, wy, wz - rBot);
        var pB1 = R(wx + rBot, wy, wz - rBot);
        var pB2 = R(wx + rBot, wy, wz + rBot);
        var pB3 = R(wx - rBot, wy, wz + rBot);
        var pT0 = R(wx - rTop, wy + h, wz - rTop);
        var pT1 = R(wx + rTop, wy + h, wz - rTop);
        var pT2 = R(wx + rTop, wy + h, wz + rTop);
        var pT3 = R(wx - rTop, wy + h, wz + rTop);

        void Face(Vector3 a, Vector3 b, Vector3 d, Vector3 e, Color fc)
        {
            Rlgl.Color4ub(fc.R, fc.G, fc.B, 255);
            Rlgl.Vertex3f(a.X, a.Y, a.Z);
            Rlgl.Vertex3f(b.X, b.Y, b.Z);
            Rlgl.Vertex3f(d.X, d.Y, d.Z);
            Rlgl.Vertex3f(e.X, e.Y, e.Z);
        }
        Face(pB0, pB1, pT1, pT0, c);
        Face(pB1, pB2, pT2, pT1, cDark);
        Face(pB2, pB3, pT3, pT2, c);
        Face(pB3, pB0, pT0, pT3, cDark);
        quads += 4;
        if (quads >= 900)
        {
            Rlgl.End();
            Rlgl.Begin(DrawMode.Quads);
            quads = 0;
        }
    }

    private void DrawTrafficSignalBatched(double poleX, double poleZ, float baseY, double faceDx, double faceDz,
        float armLen, float overhangDir, float poleH, float scale, int activeIdx, bool pedGreen,
        bool drawNamePlaque, float dist, ref int quads, string? plaqueName = null)
    {
        var poleCol = Rgb(168, 172, 178);
        var boxCol = Rgb(36, 40, 46);

        // 支柱とアーム（すべて Quads バッチで一括描画し、PushMatrix/DrawSphere による負荷を無くす）
        PushTaperedPole(poleX, baseY, poleZ, 0.13f * scale, 0.16f * scale, poleH, poleCol, dist, ref quads);
        float armY = poleH - 0.55f * scale;
        float hx = overhangDir * armLen;
        PushOrientedBox(poleX, baseY, poleZ, faceDx, faceDz, hx * 0.5f, armY, 0, armLen + 0.16f * scale, 0.14f * scale, 0.14f * scale, poleCol, dist, ref quads);

        if (scale >= 0.9f && dist < 240f)
        {
            var lampCol = scene.Night ? Rgb(255, 224, 145) : Rgb(230, 234, 238);
            PushOrientedBox(poleX, baseY, poleZ, faceDx, faceDz, overhangDir * 0.65f, poleH + 0.12f, 0, 1.3f, 0.12f, 0.14f, poleCol, dist, ref quads);
            PushOrientedBox(poleX, baseY, poleZ, faceDx, faceDz, overhangDir * 1.22f, poleH + 0.02f, 0, 0.36f, 0.18f, 0.26f, lampCol, dist, ref quads, lit: scene.Night);
        }

        // 横型3灯式信号機（運転者から見て左から 青・黄・赤）
        float bw = 2.38f * scale, bh = 0.74f * scale, bd = 0.44f * scale;
        PushOrientedBox(poleX, baseY, poleZ, faceDx, faceDz, hx, armY, 0, bw, bh, bd, boxCol, dist, ref quads);
        if (dist < 220f)
            PushOrientedBox(poleX, baseY, poleZ, faceDx, faceDz, hx, armY, bd * 0.45f, bw + 0.08f * scale, bh + 0.08f * scale, 0.05f * scale, Rgb(200, 206, 214), dist, ref quads);

        float[] lx = { -0.74f * scale, 0f, 0.74f * scale };
        Color[] onCols = { Rgb(35, 240, 160), Rgb(255, 205, 30), Rgb(255, 45, 45) };
        Color[] offCols = { Rgb(22, 46, 40), Rgb(52, 42, 18), Rgb(52, 22, 22) };
        for (int li = 0; li < 3; li++)
        {
            bool on = li == activeIdx;
            if (!on && dist >= 165f) continue;
            float lensS = (on ? 0.46f : 0.40f) * scale;
            PushOrientedBox(poleX, baseY, poleZ, faceDx, faceDz, hx + lx[li], armY, bd * 0.52f, lensS, lensS, 0.10f * scale, on ? onCols[li] : offCols[li], dist, ref quads, lit: on);
            if (dist < 130f)
                PushOrientedBox(poleX, baseY, poleZ, faceDx, faceDz, hx + lx[li], armY + 0.25f * scale, bd * 0.68f, 0.48f * scale, 0.08f * scale, 0.24f * scale, boxCol, dist, ref quads);
        }

        // 交差点名板（近距離のみ）
        if (drawNamePlaque && dist < 170f)
        {
            float px = hx + overhangDir * 0.25f, py = armY - 0.68f * scale;
            PushOrientedBox(poleX, baseY, poleZ, faceDx, faceDz, px, py, 0.01f, 2.02f * scale, 0.50f * scale, 0.06f * scale, Rgb(132, 138, 146), dist, ref quads);
            PushOrientedBox(poleX, baseY, poleZ, faceDx, faceDz, px, py, 0.05f, 1.96f * scale, 0.46f * scale, 0.04f * scale, Rgb(242, 244, 248), dist, ref quads);
            if (!string.IsNullOrEmpty(plaqueName))
            {
                double nx = -faceDz, nz = faceDx;
                double wx = poleX + nx * px + faceDx * 0.09, wz = poleZ + nz * px + faceDz * 0.09;
                IntersectionPlaques.Add(new PlaqueLabel(
                    R(wx, baseY + py, wz),
                    plaqueName,
                    new Vector3(-(float)faceDx, 0f, (float)faceDz),
                    scale,
                    dist));
            }
            else
            {
                PushOrientedBox(poleX, baseY, poleZ, faceDx, faceDz, px, py, 0.08f, 1.50f * scale, 0.14f * scale, 0.03f * scale, Rgb(25, 55, 115), dist, ref quads);
            }
        }

        // 歩行者用信号機（柱の中腹、近距離のみ）
        if (scale >= 0.75f && dist < 135f)
        {
            float pedY = 2.95f;
            float pDir = overhangDir > 0 ? 0.26f : -0.26f;
            PushOrientedBox(poleX, baseY, poleZ, faceDx, faceDz, pDir, pedY, 0, 0.36f, 0.72f, 0.28f, boxCol, dist, ref quads);
            var pedRed = !pedGreen ? Rgb(255, 55, 55) : Rgb(55, 22, 22);
            var pedGrn = pedGreen ? Rgb(45, 240, 155) : Rgb(20, 48, 40);
            PushOrientedBox(poleX, baseY, poleZ, faceDx, faceDz, pDir, pedY + 0.17f, 0.16f, 0.20f, 0.20f, 0.06f, pedRed, dist, ref quads, lit: !pedGreen);
            PushOrientedBox(poleX, baseY, poleZ, faceDx, faceDz, pDir, pedY - 0.17f, 0.16f, 0.20f, 0.20f, 0.06f, pedGrn, dist, ref quads, lit: pedGreen);
        }
    }

    private StreetChunk EnsureStreetTopology(long cx, long cz)
    {
        var key = (cx, cz);
        if (streetChunks.TryGetValue(key, out var cached)) return cached;

        const int chunkBlocks = 4;
        const int margin = 2;
        const double gridStep = CityCell * 2; // 88m間隔で街路を通す
        double chunkWorldSize = ChunkWorldSize; // 352m
        double centerX = (cx + 0.5) * chunkWorldSize;
        double centerZ = (cz + 0.5) * chunkWorldSize;

        double searchR = (chunkBlocks * 0.5 + margin + 1) * gridStep;
        var localPlaces = new List<Place>();
        foreach (var pl in Places)
        {
            double lim = pl.Radius + searchR;
            if (Math.Abs(pl.X - centerX) <= lim && Math.Abs(pl.Z - centerZ) <= lim)
                localPlaces.Add(pl);
        }
        if (localPlaces.Count == 0)
        {
            var empty = new StreetChunk { OriginX = centerX, OriginZ = centerZ, Kx0 = cx * chunkBlocks, Kz0 = cz * chunkBlocks, Meshes = Array.Empty<Mesh>() };
            streetChunks[key] = empty;
            return empty;
        }

        var localRivers = new List<RiverRibbon>();
        foreach (var r in rivers)
        {
            double reach = r.MaxHalfW + 20.0;
            if (r.MaxX + reach >= centerX - searchR && r.MinX - reach <= centerX + searchR
                && r.MaxZ + reach >= centerZ - searchR && r.MinZ - reach <= centerZ + searchR)
                localRivers.Add(r);
        }

        const int size = chunkBlocks + margin * 2 + 1; // 9x9 交点
        long kxBase = cx * chunkBlocks - margin;
        long kzBase = cz * chunkBlocks - margin;

        var nodeValid = new bool[size, size];
        for (int u = 0; u < size; u++)
        {
            long kx = kxBase + u;
            double x = kx * gridStep;
            for (int v = 0; v < size; v++)
            {
                long kz = kzBase + v;
                var nKey = (kx, kz);
                if (!streetNodeClearCache.TryGetValue(nKey, out bool ok))
                {
                    ok = IsStreetPointClear(x, kz * gridStep, localPlaces, localRivers, 0.91);
                    streetNodeClearCache[nKey] = ok;
                }
                nodeValid[u, v] = ok;
            }
        }

        var hRaw = new bool[size - 1, size];
        var vRaw = new bool[size, size - 1];
        for (int u = 0; u < size; u++)
        {
            long kx = kxBase + u;
            double x = kx * gridStep;
            for (int v = 0; v < size; v++)
            {
                long kz = kzBase + v;
                double z = kz * gridStep;
                if (u + 1 < size && nodeValid[u, v] && nodeValid[u + 1, v])
                {
                    var eKey = (kx, kz, true);
                    if (!streetEdgeRawCache.TryGetValue(eKey, out bool ok))
                    {
                        ok = true;
                        for (int s = 1; s < 8 && ok; s++)
                            if (!IsStreetPointClear(x + s * (gridStep / 8.0), z, localPlaces, localRivers, 0.94)) ok = false;
                        streetEdgeRawCache[eKey] = ok;
                    }
                    hRaw[u, v] = ok;
                }
                if (v + 1 < size && nodeValid[u, v] && nodeValid[u, v + 1])
                {
                    var eKey = (kx, kz, false);
                    if (!streetEdgeRawCache.TryGetValue(eKey, out bool ok))
                    {
                        ok = true;
                        for (int s = 1; s < 8 && ok; s++)
                            if (!IsStreetPointClear(x, z + s * (gridStep / 8.0), localPlaces, localRivers, 0.94)) ok = false;
                        streetEdgeRawCache[eKey] = ok;
                    }
                    vRaw[u, v] = ok;
                }
            }
        }

        // 1ブロックだけ突き出た袋小路と孤立枝を1段階で刈り込み、海岸・川岸の街路は残しつつ不自然な切れ端をなくす
        var hPeel = (bool[,])hRaw.Clone();
        var vPeel = (bool[,])vRaw.Clone();
        var toClear = new List<(int U, int V, int Dir)>();
        for (int u = 1; u < size - 1; u++)
        {
            for (int v = 1; v < size - 1; v++)
            {
                bool e = hPeel[u, v], w = hPeel[u - 1, v], n = vPeel[u, v], s = vPeel[u, v - 1];
                int deg = (e ? 1 : 0) + (w ? 1 : 0) + (n ? 1 : 0) + (s ? 1 : 0);
                if (deg == 1)
                    toClear.Add((u, v, e ? 0 : w ? 1 : n ? 2 : 3));
            }
        }
        foreach (var (u, v, dir) in toClear)
        {
            if (dir == 0) hPeel[u, v] = false;
            else if (dir == 1) hPeel[u - 1, v] = false;
            else if (dir == 2) vPeel[u, v] = false;
            else vPeel[u, v - 1] = false;
        }

        // 細長い町など3本以上つながるループを持たない成分だけは元の道を残し、1〜2本だけの孤立枝は消す
        var compId = new int[size, size];
        var compKeepPeel = new List<bool> { true };
        var q = new Queue<(int U, int V)>();
        for (int u = 0; u < size; u++)
        {
            for (int v = 0; v < size; v++)
            {
                if (compId[u, v] != 0) continue;
                bool hasInc = (u < size - 1 && hRaw[u, v]) || (u > 0 && hRaw[u - 1, v])
                    || (v < size - 1 && vRaw[u, v]) || (v > 0 && vRaw[u, v - 1]);
                if (!hasInc) continue;
                int cid = compKeepPeel.Count;
                bool hasSurvivor = false;
                int edgeDoubles = 0;
                compId[u, v] = cid;
                q.Enqueue((u, v));
                while (q.Count > 0)
                {
                    var (cu, cv) = q.Dequeue();
                    if ((cu < size - 1 && hPeel[cu, cv]) || (cu > 0 && hPeel[cu - 1, cv])
                        || (cv < size - 1 && vPeel[cu, cv]) || (cv > 0 && vPeel[cu, cv - 1]))
                        hasSurvivor = true;

                    void Visit(int nu, int nv)
                    {
                        if (compId[nu, nv] == 0) { compId[nu, nv] = cid; q.Enqueue((nu, nv)); }
                    }
                    if (cu + 1 < size && hRaw[cu, cv]) { edgeDoubles++; Visit(cu + 1, cv); }
                    if (cu > 0 && hRaw[cu - 1, cv]) { edgeDoubles++; Visit(cu - 1, cv); }
                    if (cv + 1 < size && vRaw[cu, cv]) { edgeDoubles++; Visit(cu, cv + 1); }
                    if (cv > 0 && vRaw[cu, cv - 1]) { edgeDoubles++; Visit(cu, cv - 1); }
                }
                int edgeCount = edgeDoubles / 2;
                compKeepPeel.Add(hasSurvivor || edgeCount <= 2);
            }
        }

        var hFinal = new bool[size - 1, size];
        var vFinal = new bool[size, size - 1];
        for (int u = 0; u < size; u++)
        {
            for (int v = 0; v < size; v++)
            {
                int cid = compId[u, v];
                bool usePeel = cid > 0 && compKeepPeel[cid];
                if (u + 1 < size) hFinal[u, v] = usePeel ? hPeel[u, v] : hRaw[u, v];
                if (v + 1 < size) vFinal[u, v] = usePeel ? vPeel[u, v] : vRaw[u, v];
            }
        }

        int DegreeAt(int u, int v) =>
            (hFinal[u, v] ? 1 : 0) + (hFinal[u - 1, v] ? 1 : 0) + (vFinal[u, v] ? 1 : 0) + (vFinal[u, v - 1] ? 1 : 0);

        const double roadHW = 3.8;
        const double walkHW = 5.2;
        const double jHalf = 5.2;
        const double chamfer = 0.85;
        var streetCol = Rgb(80, 82, 88);
        var walkCol = Rgb(172, 172, 168);
        var curbCol = Rgb(126, 128, 134);
        var white = Rgb(236, 236, 236);
        var amber = Rgb(245, 170, 28);

        var quads = new List<BakedQuad>(512);
        var props = new List<StreetPropNode>(16);

        void AddQ(double x0, float y0, double z0, double x1, float y1, double z1,
            double x2, float y2, double z2, double x3, float y3, double z3, Color c) =>
            quads.Add(new BakedQuad(x0, y0, z0, x1, y1, z1, x2, y2, z2, x3, y3, z3, c, false));

        void StripOnFrame(double ox, double oz, double dx, double dz, double nx, double nz,
            double d0, double d1, double w0, double w1, float dy, Color c)
        {
            double ax = ox + dx * d0, az = oz + dz * d0;
            double bx = ox + dx * d1, bz = oz + dz * d1;
            double p0x = ax + nx * w0, p0z = az + nz * w0;
            double p1x = ax + nx * w1, p1z = az + nz * w1;
            double p2x = bx + nx * w1, p2z = bz + nz * w1;
            double p3x = bx + nx * w0, p3z = bz + nz * w0;
            AddQ(p0x, StreetY(p0x, p0z) + dy, p0z,
                 p1x, StreetY(p1x, p1z) + dy, p1z,
                 p2x, StreetY(p2x, p2z) + dy, p2z,
                 p3x, StreetY(p3x, p3z) + dy, p3z, c);
        }

        void CurbWall(double p0x, double p0z, double p1x, double p1z, float hTop, Color c)
        {
            float y0 = StreetY(p0x, p0z), y1 = StreetY(p1x, p1z);
            AddQ(p0x, y0, p0z, p0x, y0 + hTop, p0z, p1x, y1 + hTop, p1z, p1x, y1, p1z, c);
        }

        void BakeFullEdge(double ox, double oz, double dx, double dz, int degStart, int degEnd)
        {
            double nx = -dz, nz = dx;
            double a = jHalf, b = gridStep - jHalf;
            float yA = StreetY(ox + dx * a, oz + dz * a);
            float yM = StreetY(ox + dx * (gridStep * 0.5), oz + dz * (gridStep * 0.5));
            float yB = StreetY(ox + dx * b, oz + dz * b);
            bool flat = Math.Abs(yA - yB) < 0.04f && Math.Abs(yM - (yA + yB) * 0.5f) < 0.04f;
            float baseY = (yA + yB) * 0.5f;

            void StripAuto(double d0, double d1, double w0, double w1, float dy, Color c)
            {
                if (!flat) { StripOnFrame(ox, oz, dx, dz, nx, nz, d0, d1, w0, w1, dy, c); return; }
                double ax = ox + dx * d0, az = oz + dz * d0;
                double bx = ox + dx * d1, bz = oz + dz * d1;
                float yt = baseY + dy;
                AddQ(ax + nx * w0, yt, az + nz * w0,
                     ax + nx * w1, yt, az + nz * w1,
                     bx + nx * w1, yt, bz + nz * w1,
                     bx + nx * w0, yt, bz + nz * w0, c);
            }

            int subSegs = flat ? 1 : 4;
            double segL = (b - a) / subSegs;
            for (int k = 0; k < subSegs; k++)
            {
                double sa = a + k * segL, sb = a + (k + 1) * segL;
                StripAuto(sa, sb, -roadHW, roadHW, 0f, streetCol);
                StripAuto(sa, sb, -roadHW + 0.12, -roadHW + 0.28, 0.022f, white);
                StripAuto(sa, sb, roadHW - 0.28, roadHW - 0.12, 0.022f, white);
                StripAuto(sa, sb, -walkHW, -roadHW, 0.11f, walkCol);
                StripAuto(sa, sb, roadHW, walkHW, 0.11f, walkCol);
                double sax = ox + dx * sa, saz = oz + dz * sa;
                double sbx = ox + dx * sb, sbz = oz + dz * sb;
                if (flat)
                {
                    AddQ(sax - nx * roadHW, baseY, saz - nz * roadHW,
                         sax - nx * roadHW, baseY + 0.11f, saz - nz * roadHW,
                         sbx - nx * roadHW, baseY + 0.11f, sbz - nz * roadHW,
                         sbx - nx * roadHW, baseY, sbz - nz * roadHW, curbCol);
                    AddQ(sax + nx * roadHW, baseY, saz + nz * roadHW,
                         sax + nx * roadHW, baseY + 0.11f, saz + nz * roadHW,
                         sbx + nx * roadHW, baseY + 0.11f, sbz + nz * roadHW,
                         sbx + nx * roadHW, baseY, sbz + nz * roadHW, curbCol);
                }
                else
                {
                    CurbWall(sax - nx * roadHW, saz - nz * roadHW, sbx - nx * roadHW, sbz - nz * roadHW, 0.11f, curbCol);
                    CurbWall(sax + nx * roadHW, saz + nz * roadHW, sbx + nx * roadHW, sbz + nz * roadHW, 0.11f, curbCol);
                }
            }

            if (degStart >= 3)
                StripAuto(7.7, 15.5, -0.09, 0.09, 0.025f, amber);
            else if (degStart == 2)
                StripAuto(7.5, 13.5, -0.08, 0.08, 0.024f, white);

            double[] dashes = { 18.0, 30.0, 41.0, 52.0, 64.0 };
            foreach (double ds in dashes)
                StripAuto(ds, ds + 6.0, -0.08, 0.08, 0.024f, white);

            if (degEnd >= 3)
                StripAuto(gridStep - 15.5, gridStep - 7.7, -0.09, 0.09, 0.025f, amber);
            else if (degEnd == 2)
                StripAuto(gridStep - 13.5, gridStep - 7.5, -0.08, 0.08, 0.024f, white);
        }

        for (int u = margin; u < margin + chunkBlocks; u++)
        {
            long kx = kxBase + u;
            double ix = kx * gridStep;
            for (int v = margin; v < margin + chunkBlocks; v++)
            {
                long kz = kzBase + v;
                double iz = kz * gridStep;

                bool hasE = hFinal[u, v], hasW = hFinal[u - 1, v], hasN = vFinal[u, v], hasS = vFinal[u, v - 1];
                int arms = (hasN ? 1 : 0) + (hasS ? 1 : 0) + (hasE ? 1 : 0) + (hasW ? 1 : 0);

                // 1) このノードから東(+X)・北(+Z)へ伸びる完全な88m街路
                if (hasE) BakeFullEdge(ix, iz, 1, 0, arms, DegreeAt(u + 1, v));
                if (hasN) BakeFullEdge(ix, iz, 0, 1, arms, DegreeAt(u, v + 1));

                if (arms == 0) continue;

                // 2) 交差点本体（全開放アームが実際の街路と1対1対応するため途切れない）
                bool straightNS = arms == 2 && hasN && hasS;
                bool straightEW = arms == 2 && hasE && hasW;

                if (straightNS || straightEW)
                {
                    double dx = straightNS ? 0 : 1, dz = straightNS ? 1 : 0;
                    double nx = -dz, nz = dx;
                    StripOnFrame(ix, iz, dx, dz, nx, nz, -jHalf, jHalf, -roadHW, roadHW, 0f, streetCol);
                    StripOnFrame(ix, iz, dx, dz, nx, nz, -jHalf, jHalf, -roadHW + 0.12, -roadHW + 0.28, 0.022f, white);
                    StripOnFrame(ix, iz, dx, dz, nx, nz, -jHalf, jHalf, roadHW - 0.28, roadHW - 0.12, 0.022f, white);
                    StripOnFrame(ix, iz, dx, dz, nx, nz, -jHalf, jHalf, -walkHW, -roadHW, 0.11f, walkCol);
                    StripOnFrame(ix, iz, dx, dz, nx, nz, -jHalf, jHalf, roadHW, walkHW, 0.11f, walkCol);
                    CurbWall(ix - dx * jHalf - nx * roadHW, iz - dz * jHalf - nz * roadHW,
                             ix + dx * jHalf - nx * roadHW, iz + dz * jHalf - nz * roadHW, 0.11f, curbCol);
                    CurbWall(ix - dx * jHalf + nx * roadHW, iz - dz * jHalf + nz * roadHW,
                             ix + dx * jHalf + nx * roadHW, iz + dz * jHalf + nz * roadHW, 0.11f, curbCol);
                    StripOnFrame(ix, iz, dx, dz, nx, nz, -3.0, 3.0, -0.08, 0.08, 0.024f, white);
                    continue;
                }

                // 中央アスファルト広場
                StripOnFrame(ix, iz, 0, 1, -1, 0, -roadHW, roadHW, -roadHW, roadHW, 0f, streetCol);

                // 4隅の歩道クワッド（外角が両方閉じているL字外側は角切りせず綺麗に繋ぐ）
                for (int sxSign = -1; sxSign <= 1; sxSign += 2)
                {
                    for (int szSign = -1; szSign <= 1; szSign += 2)
                    {
                        bool xOpen = sxSign > 0 ? hasE : hasW;
                        bool zOpen = szSign > 0 ? hasN : hasS;
                        double xIn = ix + sxSign * roadHW, xOut = ix + sxSign * walkHW;
                        double zIn = iz + szSign * roadHW, zOut = iz + szSign * walkHW;

                        if (!xOpen && !zOpen)
                        {
                            AddQ(xIn, StreetY(xIn, zIn) + 0.11f, zIn,
                                 xOut, StreetY(xOut, zIn) + 0.11f, zIn,
                                 xOut, StreetY(xOut, zOut) + 0.11f, zOut,
                                 xIn, StreetY(xIn, zOut) + 0.11f, zOut, walkCol);
                            continue;
                        }

                        double xCut = ix + sxSign * (roadHW + chamfer);
                        double zCut = iz + szSign * (roadHW + chamfer);

                        AddQ(xIn, StreetY(xIn, zIn), zIn,
                             xCut, StreetY(xCut, zIn), zIn,
                             xIn, StreetY(xIn, zCut), zCut,
                             xIn, StreetY(xIn, zIn), zIn, streetCol);

                        AddQ(xCut, StreetY(xCut, zIn) + 0.11f, zIn,
                             xOut, StreetY(xOut, zIn) + 0.11f, zIn,
                             xOut, StreetY(xOut, zOut) + 0.11f, zOut,
                             xCut, StreetY(xCut, zCut) + 0.11f, zCut, walkCol);

                        AddQ(xIn, StreetY(xIn, zCut) + 0.11f, zCut,
                             xCut, StreetY(xCut, zCut) + 0.11f, zCut,
                             xOut, StreetY(xOut, zOut) + 0.11f, zOut,
                             xIn, StreetY(xIn, zOut) + 0.11f, zOut, walkCol);

                        CurbWall(xCut, zIn, xIn, zCut, 0.11f, curbCol);
                    }
                }

                void DrawCardinalLeg(double dx, double dz, bool open)
                {
                    double nx = -dz, nz = dx;
                    if (open)
                    {
                        StripOnFrame(ix, iz, dx, dz, nx, nz, roadHW, jHalf, -roadHW, roadHW, 0f, streetCol);
                        if (arms == 2)
                        {
                            // L字コーナーの白線接続
                            bool leftOpen = (dx > 0 && hasN) || (dx < 0 && hasS) || (dz > 0 && hasW) || (dz < 0 && hasE);
                            bool rightOpen = (dx > 0 && hasS) || (dx < 0 && hasN) || (dz > 0 && hasE) || (dz < 0 && hasW);
                            if (!leftOpen) StripOnFrame(ix, iz, dx, dz, nx, nz, roadHW, jHalf, roadHW - 0.28, roadHW - 0.12, 0.022f, white);
                            if (!rightOpen) StripOnFrame(ix, iz, dx, dz, nx, nz, roadHW, jHalf, -roadHW + 0.12, -roadHW + 0.28, 0.022f, white);
                        }
                        else if (arms >= 3)
                        {
                            for (int st = -2; st <= 2; st++)
                                StripOnFrame(ix, iz, dx, dz, nx, nz, 4.0, 6.4, st * 1.45 - 0.36, st * 1.45 + 0.36, 0.025f, white);
                            StripOnFrame(ix, iz, dx, dz, nx, nz, 7.05, 7.50, -3.55, -0.22, 0.025f, white);
                        }
                    }
                    else
                    {
                        StripOnFrame(ix, iz, dx, dz, nx, nz, roadHW, jHalf, -roadHW, roadHW, 0.11f, walkCol);
                        StripOnFrame(ix, iz, dx, dz, nx, nz, roadHW - 0.28, roadHW - 0.12, -roadHW + 0.12, roadHW - 0.12, 0.022f, white);
                        CurbWall(ix + dx * roadHW - nx * roadHW, iz + dz * roadHW - nz * roadHW,
                                 ix + dx * roadHW + nx * roadHW, iz + dz * roadHW + nz * roadHW, 0.11f, curbCol);
                    }
                }

                DrawCardinalLeg(0, 1, hasN);
                DrawCardinalLeg(0, -1, hasS);
                DrawCardinalLeg(1, 0, hasE);
                DrawCardinalLeg(-1, 0, hasW);

                if (arms >= 3)
                {
                    double rOut = 1.45, rIn = 1.15;
                    for (int qIdx = 0; qIdx < 4; qIdx++)
                    {
                        double a0 = qIdx * Math.PI * 0.5, a1 = (qIdx + 1) * Math.PI * 0.5;
                        double ax0 = ix + Math.Sin(a0) * rIn, az0 = iz + Math.Cos(a0) * rIn;
                        double bx0 = ix + Math.Sin(a0) * rOut, bz0 = iz + Math.Cos(a0) * rOut;
                        double bx1 = ix + Math.Sin(a1) * rOut, bz1 = iz + Math.Cos(a1) * rOut;
                        double ax1 = ix + Math.Sin(a1) * rIn, az1 = iz + Math.Cos(a1) * rIn;
                        AddQ(ax0, StreetY(ax0, az0) + 0.025f, az0,
                             bx0, StreetY(bx0, bz0) + 0.025f, bz0,
                             bx1, StreetY(bx1, bz1) + 0.025f, bz1,
                             ax1, StreetY(ax1, az1) + 0.025f, az1, white);
                    }

                    if (FullRoadDistance(ix, iz) >= 22.0)
                        props.Add(new StreetPropNode(ix, iz, kx, kz, hasN, hasS, hasE, hasW, (kx & 1) == 0 && (kz & 1) == 0));
                }
            }
        }

        var hGrid = new bool[chunkBlocks, chunkBlocks];
        var vGrid = new bool[chunkBlocks, chunkBlocks];
        bool hasAnyEdge = false;
        for (int a = 0; a < chunkBlocks; a++)
        {
            for (int b = 0; b < chunkBlocks; b++)
            {
                bool he = hFinal[margin + a, margin + b];
                bool ve = vFinal[margin + a, margin + b];
                hGrid[a, b] = he;
                vGrid[a, b] = ve;
                if (he || ve) hasAnyEdge = true;
            }
        }

        var chunk = new StreetChunk
        {
            OriginX = centerX,
            OriginZ = centerZ,
            Kx0 = cx * chunkBlocks,
            Kz0 = cz * chunkBlocks,
            HasStreets = hasAnyEdge,
            HGrid = hGrid,
            VGrid = vGrid,
            PendingQuads = quads,
            Meshes = quads.Count == 0 ? Array.Empty<Mesh>() : null,
            Props = props.ToArray(),
        };
        streetChunks[key] = chunk;
        return chunk;
    }

    /// <summary>都市・町の内部に碁盤の目の一般道（街路と信号・横断歩道付き交差点）を描く。</summary>
    private void DrawCityStreets(float time)
    {
        if (Altitude > 550) return;
        const double maxRange = 760.0;
        long cx0 = FloorDiv((long)Math.Floor((PX - maxRange) / ChunkWorldSize), 1);
        long cx1 = FloorDiv((long)Math.Floor((PX + maxRange) / ChunkWorldSize), 1);
        long cz0 = FloorDiv((long)Math.Floor((PZ - maxRange) / ChunkWorldSize), 1);
        long cz1 = FloorDiv((long)Math.Floor((PZ + maxRange) / ChunkWorldSize), 1);

        var streetProps = new List<StreetPropNode>();
        BeginChunkShaderPass();
        for (long cx = cx0; cx <= cx1; cx++)
        {
            double minX = cx * ChunkWorldSize, maxX = minX + ChunkWorldSize;
            double clX = Math.Clamp(PX, minX, maxX) - PX;
            for (long cz = cz0; cz <= cz1; cz++)
            {
                double minZ = cz * ChunkWorldSize, maxZ = minZ + ChunkWorldSize;
                double clZ = Math.Clamp(PZ, minZ, maxZ) - PZ;
                if (clX * clX + clZ * clZ > maxRange * maxRange) continue;

                var chunk = EnsureStreetTopology(cx, cz);
                if (chunk.Meshes == null)
                {
                    chunk.Meshes = chunk.PendingQuads is { Count: > 0 }
                        ? BuildChunkMeshes(chunk.OriginX, chunk.OriginZ, chunk.PendingQuads, new List<BakedTri>(0))
                        : Array.Empty<Mesh>();
                    chunk.PendingQuads = null;
                }
                if (chunk.Meshes.Length > 0)
                    DrawChunkMeshes(chunk.OriginX, chunk.OriginZ, chunk.Meshes);

                if (Altitude < 240 && chunk.Props.Length > 0)
                {
                    foreach (var sp in chunk.Props)
                    {
                        double dx = sp.X - PX, dz = sp.Z - PZ;
                        if (dx * dx + dz * dz < 250.0 * 250.0)
                            streetProps.Add(sp);
                    }
                }
            }
        }

        // 近くの都市交差点の信号機・カーブミラー・一時停止標識をすべて1つの Quads バッチで描画
        if (streetProps.Count == 0 || Altitude >= 240) return;
        int quads = 0;
        var stopSigns = new List<(double X, float Y, double Z, float Dist)>();
        Rlgl.Begin(DrawMode.Quads);
        foreach (var sp in streetProps)
        {
            double d2 = (sp.X - PX) * (sp.X - PX) + (sp.Z - PZ) * (sp.Z - PZ);
            float dist = (float)Math.Sqrt(d2);
            if (sp.MajorCross)
            {
                var (nsState, ewState) = GetCityCrossSignalState(sp.Kx, sp.Kz, time);
                string crossName = GetStreetCrossName(sp.Kx, sp.Kz);

                void SignalCorner(bool active, double dx, double dz, int sigState, bool pedGrn)
                {
                    if (!active) return;
                    double nx = -dz, nz = dx;
                    // 日本の左側通行に合わせ、進入側(-dx,-dz方向から来る車)に対して交差点の向こう側・左奥角(-dx, -nx)に建てる
                    double px = sp.X - dx * 4.45 - nx * 4.45;
                    double pz = sp.Z - dz * 4.45 - nz * 4.45;
                    DrawTrafficSignalBatched(px, pz, StreetY(px, pz) + 0.11f, dx, dz, 2.3f, 1f, 5.4f, 0.78f, sigState, pedGrn, true, dist, ref quads, crossName);
                }

                SignalCorner(sp.HasN, 0, 1, nsState, nsState == 0);
                SignalCorner(sp.HasS, 0, -1, nsState, nsState == 0);
                SignalCorner(sp.HasE, 1, 0, ewState, ewState == 0);
                SignalCorner(sp.HasW, -1, 0, ewState, ewState == 0);
            }
            else if (d2 < 140 * 140 && Altitude < 140)
            {
                double mx = sp.X + 4.45, mz = sp.Z + 4.45;
                float my = StreetY(mx, mz) + 0.11f;
                PushTaperedPole(mx, my, mz, 0.06f, 0.07f, 2.8f, Rgb(235, 165, 35), dist, ref quads);
                PushOrientedBox(mx, my, mz, -0.707, 0.707, 0, 2.85f, 0, 0.78f, 0.78f, 0.10f, Rgb(245, 115, 20), dist, ref quads);
                PushOrientedBox(mx, my, mz, -0.707, 0.707, 0, 2.85f, 0.05f, 0.62f, 0.62f, 0.04f, Rgb(215, 228, 238), dist, ref quads);

                double sx = sp.X - 4.45, sz = sp.Z - 4.45;
                float sy = StreetY(sx, sz) + 0.11f;
                PushTaperedPole(sx, sy, sz, 0.05f, 0.05f, 2.25f, Rgb(165, 170, 175), dist, ref quads);
                stopSigns.Add((sx, sy + 2.38f, sz, dist));
            }
        }
        Rlgl.End();

        if (stopSigns.Count > 0)
        {
            Rlgl.Begin(DrawMode.Triangles);
            foreach (var st in stopSigns)
            {
                var wCol = scene.FogC(Rgb(242, 242, 242), st.Dist);
                var rCol = scene.FogC(Rgb(215, 35, 35), st.Dist);
                void TriPair(float s, float zOff, Color col)
                {
                    var pTopL = R(st.X - s, st.Y + s * 0.72f, st.Z + zOff);
                    var pTopR = R(st.X + s, st.Y + s * 0.72f, st.Z + zOff);
                    var pBot = R(st.X, st.Y - s * 0.96f, st.Z + zOff);
                    Rlgl.Color4ub(col.R, col.G, col.B, 255);
                    Rlgl.Vertex3f(pTopL.X, pTopL.Y, pTopL.Z);
                    Rlgl.Vertex3f(pTopR.X, pTopR.Y, pTopR.Z);
                    Rlgl.Vertex3f(pBot.X, pBot.Y, pBot.Z);
                }
                TriPair(0.46f, 0f, wCol);
                TriPair(0.37f, 0.02f, rCol);
                TriPair(0.37f, -0.02f, rCol);
            }
            Rlgl.End();
        }
    }
}
