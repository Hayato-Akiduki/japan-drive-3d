using System.Numerics;
using Raylib_cs;
using static JapanDrive.Draw;
using PointF = System.Drawing.PointF;

namespace JapanDrive;

// FreeWorld：建物の見た目（色・形のパーツ・種類ごとの描画）
public sealed partial class FreeWorld
{
    // ---------------- 建物デザインパレット・共通幾何ヘルパー ----------------

    private static readonly Color[] HouseWalls =
    {
        Rgb(238, 230, 214), Rgb(242, 240, 234), Rgb(216, 220, 224),
        Rgb(206, 184, 154), Rgb(202, 214, 222), Rgb(108, 96, 86),
    };
    private static readonly Color[] HouseRoofs =
    {
        Rgb(44, 54, 74), Rgb(50, 52, 58), Rgb(106, 62, 46), Rgb(50, 76, 60), Rgb(128, 60, 46),
    };
    private static readonly Color[] ShopBands =
    {
        Rgb(28, 142, 86), Rgb(34, 108, 196), Rgb(218, 96, 36),
        Rgb(178, 46, 56), Rgb(120, 76, 46), Rgb(28, 128, 138),
    };
    private static readonly Color[] AptWalls =
    {
        Rgb(232, 226, 214), Rgb(206, 212, 218), Rgb(224, 204, 194), Rgb(184, 134, 114), Rgb(218, 222, 228),
    };
    private static readonly Color[] CommWalls =
    {
        Rgb(178, 184, 192), Rgb(164, 146, 134), Rgb(124, 130, 140), Rgb(214, 218, 224), Rgb(172, 130, 116),
    };
    private static readonly Color[] SkyWalls =
    {
        Rgb(166, 180, 194), Rgb(112, 132, 152), Rgb(84, 94, 110), Rgb(186, 192, 200), Rgb(176, 166, 150),
    };
    private static readonly Color[] SkyGlass =
    {
        Rgb(54, 96, 136), Rgb(46, 102, 108), Rgb(40, 54, 76), Rgb(68, 104, 134), Rgb(62, 82, 102),
    };
    private static readonly Color[] WareWalls =
    {
        Rgb(156, 164, 174), Rgb(178, 174, 166), Rgb(134, 144, 154),
    };

    private static float SideShade(int side) => side switch { 0 => 0.92f, 1 => 0.83f, 2 => 0.74f, _ => 1.00f };

    private static void SideBasis(int side, float hx, float hz,
        out float nx, out float nz, out float tx, out float tz, out float depth, out float span)
    {
        switch (side)
        {
            case 0: nx = 1; nz = 0; tx = 0; tz = 1; depth = hx; span = hz; break;   // 東 +X
            case 1: nx = -1; nz = 0; tx = 0; tz = -1; depth = hx; span = hz; break; // 西 -X
            case 2: nx = 0; nz = 1; tx = -1; tz = 0; depth = hz; span = hx; break;  // 北 +Z
            default: nx = 0; nz = -1; tx = 1; tz = 0; depth = hz; span = hx; break; // 南 -Z
        }
    }

    private static Color ShadeColor(Color c, float k) => new(
        (byte)Math.Clamp((int)(c.R * k), 0, 255),
        (byte)Math.Clamp((int)(c.G * k), 0, 255),
        (byte)Math.Clamp((int)(c.B * k), 0, 255),
        c.A);

    private static float CellHash(int seed, int a, int b, int c)
        => Scene.Hash(seed * 73856093L + a * 19349663L + b * 83492791L + c * 2654435761L);

    private void VQ(double x, float y, double z, Color c, bool lit = false)
    {
        if (bakingBlock)
        {
            qvBuf[qvCount++] = (x, y, z, c, lit);
            if (qvCount == 4)
            {
                bakeQuads.Add(new BakedQuad(
                    qvBuf[0].X, qvBuf[0].Y, qvBuf[0].Z,
                    qvBuf[1].X, qvBuf[1].Y, qvBuf[1].Z,
                    qvBuf[2].X, qvBuf[2].Y, qvBuf[2].Z,
                    qvBuf[3].X, qvBuf[3].Y, qvBuf[3].Z,
                    c, lit));
                qvCount = 0;
            }
            return;
        }
        var p = R(x, y, z);
        var col = scene.FogC(c, Vector3.Distance(p, cam), lit: lit);
        Rlgl.Color4ub(col.R, col.G, col.B, col.A);
        Rlgl.Vertex3f(p.X, p.Y, p.Z);
    }

    private void PushTri(double x0, float y0, double z0, double x1, float y1, double z1, double x2, float y2, double z2,
        float outX, float outY, float outZ, Color c, bool lit = false)
    {
        var p0 = R(x0, y0, z0);
        var p1 = R(x1, y1, z1);
        var p2 = R(x2, y2, z2);
        // 描画空間（-X反転）で外向き法線に対して必ず反時計回りになるよう補正
        var nDraw = Vector3.Cross(p1 - p0, p2 - p0);
        var outDraw = new Vector3(-outX, outY, outZ);
        bool flip = Vector3.Dot(nDraw, outDraw) < 0;
        if (bakingBlock)
        {
            if (flip)
                bakeTris.Add(new BakedTri(x0, y0, z0, x2, y2, z2, x1, y1, z1, c, lit));
            else
                bakeTris.Add(new BakedTri(x0, y0, z0, x1, y1, z1, x2, y2, z2, c, lit));
            return;
        }
        if (flip) (p1, p2) = (p2, p1);
        var col = scene.FogC(c, Vector3.Distance((p0 + p1 + p2) / 3f, cam), lit: lit);
        roofTris.Add(new RoofTri(p0, p1, p2, col, col, col));
    }

    private void PushSlopedQuad(double x0, float y0, double z0, double x1, float y1, double z1,
        double x2, float y2, double z2, double x3, float y3, double z3,
        float outX, float outY, float outZ, Color c)
    {
        PushTri(x0, y0, z0, x1, y1, z1, x2, y2, z2, outX, outY, outZ, c);
        PushTri(x0, y0, z0, x2, y2, z2, x3, y3, z3, outX, outY, outZ, c);
    }

    /// <summary>面別の疑似陰影（北南東西＋屋根）付き直方体を Quads バッチに積む。</summary>
    private void AddBuildingBox(double cx, double cz, float y0, float y1, float hx, float hz,
        Color wallCol, Color roofCol, ref int quads, bool drawTop = true, bool lit = false)
    {
        if (y1 <= y0 || hx <= 0.01f || hz <= 0.01f) return;
        double x0 = cx - hx, x1 = cx + hx, z0 = cz - hz, z1 = cz + hz;
        if (drawTop)
        {
            var tc = lit ? roofCol : ShadeColor(roofCol, 1.07f);
            VQ(x0, y1, z0, tc, lit); VQ(x1, y1, z0, tc, lit); VQ(x1, y1, z1, tc, lit); VQ(x0, y1, z1, tc, lit);
            quads++;
        }
        var cs = lit ? wallCol : ShadeColor(wallCol, SideShade(3));
        VQ(x0, y0, z0, cs, lit); VQ(x1, y0, z0, cs, lit); VQ(x1, y1, z0, cs, lit); VQ(x0, y1, z0, cs, lit);
        var cn = lit ? wallCol : ShadeColor(wallCol, SideShade(2));
        VQ(x1, y0, z1, cn, lit); VQ(x0, y0, z1, cn, lit); VQ(x0, y1, z1, cn, lit); VQ(x1, y1, z1, cn, lit);
        var ce = lit ? wallCol : ShadeColor(wallCol, SideShade(0));
        VQ(x1, y0, z0, ce, lit); VQ(x1, y0, z1, ce, lit); VQ(x1, y1, z1, ce, lit); VQ(x1, y1, z0, ce, lit);
        var cw = lit ? wallCol : ShadeColor(wallCol, SideShade(1));
        VQ(x0, y0, z1, cw, lit); VQ(x0, y0, z0, cw, lit); VQ(x0, y1, z0, cw, lit); VQ(x0, y1, z1, cw, lit);
        quads += 4;
    }

    /// <summary>建物の指定面（side:0..3）上の座標 (u0..u1, y0..y1) に外向きクワッドを配置する。</summary>
    private void AddFaceQuad(double cx, double cz, float hx, float hz, int side,
        float u0, float u1, float y0, float y1, float outOffset, Color c, ref int quads, bool lit = false)
    {
        if (u1 <= u0 || y1 <= y0) return;
        SideBasis(side, hx, hz, out float nx, out float nz, out float tx, out float tz, out float depth, out _);
        float dist = depth + outOffset;
        double ax = cx + nx * dist + tx * u0, az = cz + nz * dist + tz * u0;
        double bx = cx + nx * dist + tx * u1, bz = cz + nz * dist + tz * u1;
        var col = lit ? c : ShadeColor(c, SideShade(side));
        VQ(ax, y0, az, col, lit);
        VQ(bx, y0, bz, col, lit);
        VQ(bx, y1, bz, col, lit);
        VQ(ax, y1, az, col, lit);
        quads++;
    }

    /// <summary>壁面から外へ突き出た立体パーツ（ベランダ・庇・袖看板）を積む。</summary>
    private void AddFaceProtrusion(double cx, double cz, float hx, float hz, int side,
        float u0, float u1, float y0, float y1, float out0, float out1, Color wallCol, Color roofCol, ref int quads, bool lit = false)
    {
        SideBasis(side, hx, hz, out float nx, out float nz, out float tx, out float tz, out float depth, out _);
        double ax = cx + nx * (depth + out0) + tx * u0, az = cz + nz * (depth + out0) + tz * u0;
        double bx = cx + nx * (depth + out1) + tx * u1, bz = cz + nz * (depth + out1) + tz * u1;
        double xMin = Math.Min(ax, bx), xMax = Math.Max(ax, bx);
        double zMin = Math.Min(az, bz), zMax = Math.Max(az, bz);
        AddBuildingBox((xMin + xMax) * 0.5, (zMin + zMax) * 0.5, y0, y1,
            (float)((xMax - xMin) * 0.5), (float)((zMax - zMin) * 0.5), wallCol, roofCol, ref quads, drawTop: true, lit: lit);
    }

    private void DrawCities(float time)
    {
        roofBeacons.Clear();
        roofSpires.Clear();

        bool night = scene.Night;
        double maxRange = Math.Max(900, ViewRadius * 0.85);
        double placeIndexRange = Math.Max(1800, ViewRadius) + 400;

        foreach (var place in Places)
        {
            if (indexedCityPlaces.Contains(place)) continue;
            double pr = placeIndexRange + place.Radius;
            if ((place.X - PX) * (place.X - PX) + (place.Z - PZ) * (place.Z - PZ) > pr * pr) continue;
            indexedCityPlaces.Add(place);
            foreach (var b in Blocks(place))
            {
                long bx = FloorDiv((long)Math.Floor(b.X / ChunkWorldSize), 1);
                long bz = FloorDiv((long)Math.Floor(b.Z / ChunkWorldSize), 1);
                var cKey = (bx, bz);
                if (!cityChunks.TryGetValue(cKey, out var cc))
                {
                    cc = new CityChunk
                    {
                        OriginX = (bx + 0.5) * ChunkWorldSize,
                        OriginZ = (bz + 0.5) * ChunkWorldSize,
                    };
                    cityChunks[cKey] = cc;
                }
                cc.Blocks.Add(b);
            }
        }

        long cx0 = FloorDiv((long)Math.Floor((PX - maxRange) / ChunkWorldSize), 1);
        long cx1 = FloorDiv((long)Math.Floor((PX + maxRange) / ChunkWorldSize), 1);
        long cz0 = FloorDiv((long)Math.Floor((PZ - maxRange) / ChunkWorldSize), 1);
        long cz1 = FloorDiv((long)Math.Floor((PZ + maxRange) / ChunkWorldSize), 1);

        BeginChunkShaderPass();
        for (long cx = cx0; cx <= cx1; cx++)
        {
            double minX = cx * ChunkWorldSize, maxX = minX + ChunkWorldSize;
            double clX = Math.Clamp(PX, minX, maxX) - PX;
            for (long cz = cz0; cz <= cz1; cz++)
            {
                double minZ = cz * ChunkWorldSize, maxZ = minZ + ChunkWorldSize;
                double clZ = Math.Clamp(PZ, minZ, maxZ) - PZ;
                double clD2 = clX * clX + clZ * clZ;
                if (clD2 > maxRange * maxRange) continue;
                if (!cityChunks.TryGetValue((cx, cz), out var cc) || cc.Blocks.Count == 0) continue;

                float clDist = (float)Math.Sqrt(clD2);
                int lod = clDist < 170f ? 0 : clDist < 480f ? 1 : clDist < 2450f ? 2 : 3;

                int destroyedCount = 0;
                foreach (var b in cc.Blocks)
                    if (b.Destroyed) destroyedCount++;

                if (cc.BuiltNight != night || cc.BuiltDestroyedCount != destroyedCount)
                {
                    for (int li = 0; li < 4; li++)
                    {
                        var oldMeshes = cc.LodMeshes[li];
                        if (oldMeshes != null)
                            foreach (var m in oldMeshes)
                                Raylib.UnloadMesh(m);
                        cc.LodMeshes[li] = null;
                        cc.LodBeacons[li] = null;
                        cc.LodSpires[li] = null;
                    }
                    cc.BuiltNight = night;
                    cc.BuiltDestroyedCount = destroyedCount;
                }

                if (cc.LodMeshes[lod] == null)
                {
                    bakeQuads.Clear();
                    bakeTris.Clear();
                    bakeBeacons.Clear();
                    bakeSpires.Clear();
                    qvCount = 0;
                    bakingBlock = true;
                    float bakeDist = lod switch { 0 => 95f, 1 => 225f, 2 => 480f, _ => 700f };
                    int dummy = 0;
                    foreach (var b in cc.Blocks)
                    {
                        if (lod == 3 && b.H < 30f && !b.Destroyed) continue;
                        if (b.Destroyed)
                            DrawRubble(b, bakeDist, ref dummy);
                        else
                            DrawBuilding(b, bakeDist, night, ref dummy);
                    }
                    bakingBlock = false;
                    cc.LodMeshes[lod] = BuildChunkMeshes(cc.OriginX, cc.OriginZ, bakeQuads, bakeTris);
                    cc.LodBeacons[lod] = bakeBeacons.ToArray();
                    cc.LodSpires[lod] = bakeSpires.ToArray();
                }

                DrawChunkMeshes(cc.OriginX, cc.OriginZ, cc.LodMeshes[lod]!);

                if (clDist < 1200f)
                {
                    float approxD = Math.Max(40f, clDist + (float)ChunkWorldSize * 0.5f);
                    var beacons = cc.LodBeacons[lod]!;
                    for (int i = 0; i < beacons.Length; i++)
                    {
                        var bc = beacons[i];
                        roofBeacons.Add(new RoofBeacon(bc.X, bc.Y, bc.Z, approxD, bc.Phase));
                    }
                    if (clDist < 600f)
                    {
                        var spires = cc.LodSpires[lod]!;
                        for (int i = 0; i < spires.Length; i++)
                        {
                            var sp = spires[i];
                            roofSpires.Add(new RoofSpire(sp.X, sp.Y0, sp.Y1, sp.Z, approxD));
                        }
                    }
                }
            }
        }

        // 高層ビル屋上の避雷針アンテナ・点滅航空障害灯
        foreach (var sp in roofSpires)
        {
            var col = scene.FogC(Rgb(198, 204, 212), sp.Dist);
            Raylib.DrawLine3D(R(sp.X, sp.Y0, sp.Z), R(sp.X, sp.Y1, sp.Z), col);
        }
        if (roofBeacons.Count > 0)
        {
            int quads = 0;
            Rlgl.Begin(DrawMode.Quads);
            foreach (var bc in roofBeacons)
            {
                bool on = ((int)(time * 1.4f) & 1) == (bc.Phase ? 1 : 0);
                var col = on ? scene.FogC(Rgb(255, 42, 42), bc.Dist, lit: true) : scene.FogC(Rgb(85, 28, 28), bc.Dist);
                float r = on ? 0.42f : 0.26f;
                var c = R(bc.X, bc.Y, bc.Z);
                float x0 = c.X - r, x1 = c.X + r, y0 = c.Y - r, y1 = c.Y + r, z0 = c.Z - r, z1 = c.Z + r;
                Rlgl.Color4ub(col.R, col.G, col.B, 255);
                Rlgl.Vertex3f(x1, y1, z0); Rlgl.Vertex3f(x0, y1, z0); Rlgl.Vertex3f(x0, y1, z1); Rlgl.Vertex3f(x1, y1, z1);
                Rlgl.Vertex3f(x0, y0, z0); Rlgl.Vertex3f(x1, y0, z0); Rlgl.Vertex3f(x1, y0, z1); Rlgl.Vertex3f(x0, y0, z1);
                Rlgl.Vertex3f(x0, y0, z1); Rlgl.Vertex3f(x1, y0, z1); Rlgl.Vertex3f(x1, y1, z1); Rlgl.Vertex3f(x0, y1, z1);
                Rlgl.Vertex3f(x1, y0, z0); Rlgl.Vertex3f(x0, y0, z0); Rlgl.Vertex3f(x0, y1, z0); Rlgl.Vertex3f(x1, y1, z0);
                Rlgl.Vertex3f(x1, y0, z1); Rlgl.Vertex3f(x1, y0, z0); Rlgl.Vertex3f(x1, y1, z0); Rlgl.Vertex3f(x1, y1, z1);
                Rlgl.Vertex3f(x0, y0, z0); Rlgl.Vertex3f(x0, y0, z1); Rlgl.Vertex3f(x0, y1, z1); Rlgl.Vertex3f(x0, y1, z0);
                quads += 6;
                if (quads >= 900)
                {
                    Rlgl.End();
                    Rlgl.Begin(DrawMode.Quads);
                    quads = 0;
                }
            }
            Rlgl.End();
        }
    }

    private void DrawRubble(Block b, float d, ref int quads)
    {
        float hx = b.W * 0.48f, hz = b.D * 0.48f;
        float by = b.BaseY;
        var scorch = Rgb(56, 54, 52);
        var conc1 = Rgb(108, 102, 95);
        var conc2 = Rgb(84, 80, 76);

        // 焦げた敷地基礎
        AddBuildingBox(b.X, b.Z, by - 0.3f, by + 0.14f, hx, hz, scorch, scorch, ref quads);
        if (d > 650) return;

        // 崩落したコンクリート塊と壁片
        for (int k = 0; k < 4; k++)
        {
            float ox = (CellHash(b.Seed, k, 1, 0) - 0.5f) * hx * 1.1f;
            float oz = (CellHash(b.Seed, k, 2, 0) - 0.5f) * hz * 1.1f;
            float rw = hx * (0.28f + CellHash(b.Seed, k, 3, 0) * 0.30f);
            float rd = hz * (0.26f + CellHash(b.Seed, k, 4, 0) * 0.30f);
            float rh = 0.8f + CellHash(b.Seed, k, 5, 0) * (b.H > 35 ? 2.4f : 1.3f);
            AddBuildingBox(b.X + ox, b.Z + oz, by + 0.12f, by + 0.12f + rh, rw, rd,
                k % 2 == 0 ? conc1 : conc2, conc1, ref quads);
        }
    }

    private void DrawBuilding(Block b, float d, bool night, ref int quads)
    {
        float hx = b.W * 0.5f, hz = b.D * 0.5f;
        float yBase = b.BaseY;
        float yGround = yBase - 0.5f;

        // 歩道側へはみ出さないコンクリート敷地土間（街区と建物をつなぐ）
        if (d < 340)
        {
            float lotM = b.Kind == BuildingKind.House ? 1.35f : Math.Min(0.55f, Math.Max(0.22f, 13.55f - Math.Max(hx, hz)));
            var lotCol = b.Kind == BuildingKind.House ? Rgb(158, 156, 150) : Rgb(144, 146, 150);
            AddBuildingBox(b.X, b.Z, yGround, yBase + 0.05f, hx + lotM, hz + lotM, Rgb(120, 122, 126), lotCol, ref quads);
        }

        switch (b.Kind)
        {
            case BuildingKind.House:
                DrawHouse(b, d, night, yGround, hx, hz, ref quads);
                break;
            case BuildingKind.ShopLow:
                DrawShopLow(b, d, night, yGround, hx, hz, ref quads);
                break;
            case BuildingKind.Warehouse:
                DrawWarehouse(b, d, night, yGround, hx, hz, ref quads);
                break;
            case BuildingKind.Apartment:
                DrawApartment(b, d, night, yGround, hx, hz, ref quads);
                break;
            case BuildingKind.Commercial:
                DrawCommercial(b, d, night, yGround, hx, hz, ref quads);
                break;
            default:
                DrawSkyscraper(b, d, night, yGround, hx, hz, ref quads);
                break;
        }
    }

    private void DrawHouse(Block b, float d, bool night, float yGround, float hx, float hz, ref int quads)
    {
        var wallCol = HouseWalls[b.Style % HouseWalls.Length];
        var roofCol = HouseRoofs[(b.Style + 2) % HouseRoofs.Length];
        float roofH = Math.Clamp(Math.Min(b.W, b.D) * 0.23f, 1.7f, 3.0f);
        float yEave = b.TopY - roofH;

        AddBuildingBox(b.X, b.Z, yGround, yEave - 0.14f, hx, hz, wallCol, roofCol, ref quads, drawTop: false);

        // 切妻／寄棟屋根（680m以内は斜め屋根・妻壁をしっかり描画）
        if (d < 680)
        {
            var eaveCol = Rgb(232, 232, 228);
            AddBuildingBox(b.X, b.Z, yEave - 0.14f, yEave, hx + 0.52f, hz + 0.52f, eaveCol, Rgb(70, 72, 76), ref quads, drawTop: true);
            bool hip = (b.Style & 1) == 1;
            if (hip) PushHipRoof(b.X, b.Z, hx, hz, yEave, b.TopY, 0.55f, roofCol, ref quads);
            else PushGableRoof(b.X, b.Z, hx, hz, yEave, b.TopY, 0.55f, wallCol, roofCol, ref quads);
        }
        else
        {
            AddBuildingBox(b.X, b.Z, yEave - 0.14f, b.TopY, hx, hz, wallCol, roofCol, ref quads);
        }

        if (d > 240) return;

        // 1階・2階のサッシ窓・玄関ドア・ポーチ灯
        float eaveRel = yEave - b.BaseY;
        bool twoStory = eaveRel > 5.0f;
        var sashCol = Rgb(228, 232, 236);
        var dayGlass = Rgb(48, 70, 92);
        var offGlass = Rgb(18, 24, 34);
        var doorCol = b.Style % 2 == 0 ? Rgb(105, 62, 38) : Rgb(44, 62, 88);

        // 低い外構ブロック塀・生垣（正面以外）
        if (d < 150)
        {
            var hedgeCol = b.Style % 3 == 0 ? Rgb(62, 108, 56) : Rgb(168, 164, 158);
            for (int side = 0; side < 4; side++)
            {
                if (side == b.FrontDir) continue;
                float span = (side <= 1 ? hz : hx) + 1.15f;
                AddFaceProtrusion(b.X, b.Z, hx, hz, side, -span, span, b.BaseY, b.BaseY + 0.85f, 1.05f, 1.32f, hedgeCol, hedgeCol, ref quads);
            }
        }

        for (int side = 0; side < 4; side++)
        {
            float span = side <= 1 ? hz : hx;
            bool isFront = side == b.FrontDir;
            int cols = isFront ? 2 : (span > 4.6f ? 2 : 1);

            for (int floor = 0; floor < (twoStory ? 2 : 1); floor++)
            {
                float wy0 = b.BaseY + (floor == 0 ? 1.05f : 3.55f);
                float wy1 = Math.Min(yEave - 0.32f, wy0 + 1.25f);
                if (wy1 <= wy0 + 0.3f) continue;

                if (floor == 0 && isFront)
                {
                    // 正面玄関ドア＋玄関庇＋ポーチ灯
                    float dxCenter = -span * 0.34f;
                    AddFaceQuad(b.X, b.Z, hx, hz, side, dxCenter - 0.62f, dxCenter + 0.62f, b.BaseY + 0.05f, b.BaseY + 2.20f, 0.045f, doorCol, ref quads);
                    AddFaceQuad(b.X, b.Z, hx, hz, side, dxCenter - 0.16f, dxCenter + 0.16f, b.BaseY + 0.90f, b.BaseY + 1.85f, 0.06f, night ? Rgb(255, 215, 130) : Rgb(70, 96, 118), ref quads, lit: night);
                    if (d < 130)
                    {
                        AddFaceProtrusion(b.X, b.Z, hx, hz, side, dxCenter - 0.95f, dxCenter + 0.95f, b.BaseY + 2.25f, b.BaseY + 2.48f, 0f, 0.72f, Rgb(86, 92, 102), Rgb(86, 92, 102), ref quads);
                        AddFaceQuad(b.X, b.Z, hx, hz, side, dxCenter + 0.72f, dxCenter + 0.95f, b.BaseY + 1.78f, b.BaseY + 2.02f, 0.07f, night ? Rgb(255, 228, 150) : Rgb(215, 218, 222), ref quads, lit: night);
                    }
                    // 玄関横のリビング窓
                    float wxCenter = span * 0.30f;
                    DrawFramedWindow(b.X, b.Z, hx, hz, side, wxCenter - 0.95f, wxCenter + 0.95f, wy0, wy1,
                        sashCol, dayGlass, offGlass, night, CellHash(b.Seed, floor, side, 1) < 0.68f, d < 120, ref quads);
                }
                else
                {
                    for (int c = 0; c < cols; c++)
                    {
                        float wc = cols == 1 ? 0f : (c == 0 ? -span * 0.42f : span * 0.42f);
                        float wh = Math.Min(1.05f, span * 0.25f);
                        bool winLit = night && CellHash(b.Seed, floor, side, c) < 0.56f;
                        DrawFramedWindow(b.X, b.Z, hx, hz, side, wc - wh, wc + wh, wy0, wy1,
                            sashCol, dayGlass, offGlass, night, winLit, d < 120, ref quads);
                    }
                }
            }
        }
    }

    private void DrawShopLow(Block b, float d, bool night, float yGround, float hx, float hz, ref int quads)
    {
        var wallCol = Rgb(232, 232, 230);
        var roofCol = Rgb(138, 142, 148);
        var bandCol = ShopBands[b.Style % ShopBands.Length];
        float top = b.TopY;

        AddBuildingBox(b.X, b.Z, yGround, top - 0.1f, hx, hz, wallCol, roofCol, ref quads);
        // 店舗上部パラペット看板帯
        float signH = Math.Min(1.35f, b.H * 0.20f);
        AddBuildingBox(b.X, b.Z, top - signH, top, hx + 0.14f, hz + 0.14f, bandCol, Rgb(92, 96, 102), ref quads, lit: night && d < 320);
        if (d > 260) return;

        // 看板帯の中央の白いライン装飾
        for (int side = 0; side < 4; side++)
        {
            float span = side <= 1 ? hz : hx;
            AddFaceQuad(b.X, b.Z, hx + 0.14f, hz + 0.14f, side, -span * 0.85f, span * 0.85f,
                top - signH * 0.62f, top - signH * 0.38f, 0.03f, Rgb(246, 246, 244), ref quads, lit: night);
        }

        // 道路側の1階全面ガラスショーウィンドウ・オーニング庇・袖看板
        int side2 = (b.FrontDir & 2) == 0 ? ((b.Seed & 1) == 0 ? 2 : 3) : ((b.Seed & 1) == 0 ? 0 : 1);
        for (int pass = 0; pass < 2; pass++)
        {
            int side = pass == 0 ? b.FrontDir : side2;
            float span = side <= 1 ? hz : hx;
            var glassCol = night ? Rgb(248, 242, 210) : Rgb(64, 118, 146);
            AddFaceQuad(b.X, b.Z, hx, hz, side, -span * 0.82f, span * 0.82f, b.BaseY + 0.12f, b.BaseY + 3.05f, 0.045f, glassCol, ref quads, lit: night);
            // ガラスサッシ中央扉柱
            AddFaceQuad(b.X, b.Z, hx, hz, side, -0.85f, 0.85f, b.BaseY + 0.12f, b.BaseY + 2.75f, 0.06f, night ? Rgb(255, 250, 225) : Rgb(90, 148, 178), ref quads, lit: night);
            // 店舗オーニング庇
            if (d < 150)
                AddFaceProtrusion(b.X, b.Z, hx, hz, side, -span * 0.86f, span * 0.86f, b.BaseY + 3.05f, b.BaseY + 3.45f, 0f, 0.78f, bandCol, bandCol, ref quads);
            // 突き出し袖看板（角部）
            if (pass == 0 && d < 190)
                AddFaceProtrusion(b.X, b.Z, hx, hz, side, span - 0.45f, span - 0.12f, b.BaseY + 2.8f, top - 0.3f, 0.18f, 0.92f, bandCol, bandCol, ref quads, lit: night);
        }

        // 2階部分があれば上階窓
        if (b.H > 7.4f)
            DrawWindowBands(b, b.X, b.Z, hx, hz, b.BaseY + 4.3f, top - signH - 0.5f, 3.2f, 1.35f, night, 0.45f, Rgb(46, 68, 92), d < 130, ref quads);
    }

    private void DrawWarehouse(Block b, float d, bool night, float yGround, float hx, float hz, ref int quads)
    {
        var wallCol = WareWalls[b.Style % WareWalls.Length];
        var roofCol = Rgb(78, 86, 98);
        float roofH = Math.Clamp(Math.Min(b.W, b.D) * 0.14f, 1.4f, 2.4f);
        float yEave = b.TopY - roofH;

        AddBuildingBox(b.X, b.Z, yGround, yEave - 0.1f, hx, hz, wallCol, roofCol, ref quads, drawTop: d >= 480);
        if (d < 480)
            PushGableRoof(b.X, b.Z, hx, hz, yEave, b.TopY, 0.35f, wallCol, roofCol, ref quads);
        else
            AddBuildingBox(b.X, b.Z, yEave - 0.1f, b.TopY, hx, hz, wallCol, roofCol, ref quads);

        if (d > 260) return;

        // 正面の大型トラックシャッター×2〜3 + 高窓連続帯
        int side = b.FrontDir;
        float span = side <= 1 ? hz : hx;
        int bays = span >= 9.0f ? 3 : 2;
        float bayW = Math.Min(3.4f, (span * 1.6f) / bays - 0.7f);
        var shutCol = Rgb(118, 124, 134);
        var frameCol = Rgb(62, 66, 74);
        for (int k = 0; k < bays; k++)
        {
            float uc = (-0.5f * (bays - 1) + k) * (span * 1.45f / bays);
            AddFaceQuad(b.X, b.Z, hx, hz, side, uc - bayW * 0.5f - 0.12f, uc + bayW * 0.5f + 0.12f, b.BaseY + 0.05f, b.BaseY + 4.35f, 0.035f, frameCol, ref quads);
            AddFaceQuad(b.X, b.Z, hx, hz, side, uc - bayW * 0.5f, uc + bayW * 0.5f, b.BaseY + 0.08f, b.BaseY + 4.15f, 0.055f, shutCol, ref quads);
        }
        // 長い庇と高窓スリット
        if (d < 150)
            AddFaceProtrusion(b.X, b.Z, hx, hz, side, -span * 0.85f, span * 0.85f, b.BaseY + 4.40f, b.BaseY + 4.68f, 0f, 0.85f, Rgb(92, 98, 108), roofCol, ref quads);
        for (int s = 0; s < 4; s++)
        {
            float sp = s <= 1 ? hz : hx;
            AddFaceQuad(b.X, b.Z, hx, hz, s, -sp * 0.82f, sp * 0.82f, yEave - 1.55f, yEave - 0.65f, 0.045f,
                night ? Rgb(220, 232, 245) : Rgb(56, 78, 96), ref quads, lit: night);
        }
    }

    private void DrawApartment(Block b, float d, bool night, float yGround, float hx, float hz, ref int quads)
    {
        var wallCol = AptWalls[b.Style % AptWalls.Length];
        var roofDeck = Rgb(106, 110, 118);
        var railCol = Lerp(wallCol, Rgb(242, 244, 246), 0.45f);
        var top = b.TopY;

        AddBuildingBox(b.X, b.Z, yGround, top - 0.02f, hx, hz, wallCol, roofDeck, ref quads);
        DrawRooftopParapetAndPenthouse(b, hx, hz, top, wallCol, roofDeck, d, hasHelipad: false, ref quads);

        // 1階エントランス庇と暗いピロティ/ガラス入口
        if (d < 240)
        {
            float fSpan = b.FrontDir <= 1 ? hz : hx;
            AddFaceQuad(b.X, b.Z, hx, hz, b.FrontDir, -2.4f, 2.4f, b.BaseY + 0.05f, b.BaseY + 2.85f, 0.04f,
                night ? Rgb(250, 224, 155) : Rgb(48, 72, 92), ref quads, lit: night);
            if (d < 150)
                AddFaceProtrusion(b.X, b.Z, hx, hz, b.FrontDir, -2.8f, 2.8f, b.BaseY + 2.85f, b.BaseY + 3.15f, 0f, 0.82f, Rgb(98, 104, 114), Rgb(98, 104, 114), ref quads);
            AddFaceQuad(b.X, b.Z, hx, hz, b.FrontDir, -fSpan * 0.85f, -3.1f, b.BaseY + 1.0f, b.BaseY + 2.25f, 0.04f, Rgb(44, 64, 86), ref quads);
            AddFaceQuad(b.X, b.Z, hx, hz, b.FrontDir, 3.1f, fSpan * 0.85f, b.BaseY + 1.0f, b.BaseY + 2.25f, 0.04f, Rgb(44, 64, 86), ref quads);
        }

        // 各階ベランダと掃き出し窓（正面＋反対面）
        int frontA = b.FrontDir;
        int frontB = b.FrontDir ^ 1;
        float floorH = 3.1f;
        float yStart = b.BaseY + 3.3f;
        float yLimit = top - 1.1f;
        float stepY = d < 280 ? floorH : d < 480 ? floorH * 2f : floorH * 3f;

        if (d < 520 || night)
        {
            for (int f = 0; yStart + f * stepY < yLimit; f++)
            {
                float fy = yStart + f * stepY;
                if (fy + 2.1f > top) break;

                for (int pass = 0; pass < 2; pass++)
                {
                    int side = pass == 0 ? frontA : frontB;
                    float span = side <= 1 ? hz : hx;
                    float uLim = span * 0.86f;

                    // バルコニー背景ガラス帯（夜は部屋単位点灯）
                    DrawFloorStrip(b, b.X, b.Z, hx, hz, side, -uLim, uLim, fy + 0.1f, fy + 2.0f,
                        night, 0.58f, Rgb(56, 82, 104), f, d < 220, true, ref quads);

                    // 立体バルコニー（近距離は3D手すり板、中距離は帯）
                    if (d < 200)
                    {
                        AddFaceProtrusion(b.X, b.Z, hx, hz, side, -uLim - 0.08f, uLim + 0.08f, fy - 0.06f, fy + 0.12f, 0f, 0.55f, railCol, railCol, ref quads);
                        AddFaceProtrusion(b.X, b.Z, hx, hz, side, -uLim - 0.08f, uLim + 0.08f, fy + 0.12f, fy + 0.94f, 0.42f, 0.55f, railCol, railCol, ref quads);
                    }
                    else if (d < 460)
                    {
                        AddFaceQuad(b.X, b.Z, hx, hz, side, -uLim, uLim, fy, fy + 0.90f, 0.16f, railCol, ref quads);
                    }
                }
            }

            // 住戸を区切る縦ピラスター柱（横縞を防ぎ住戸ごとの区画を見せる）
            if (d < 480)
                DrawVerticalMullions(b.X, b.Z, hx, hz, b.BaseY + 3.2f, top - 0.3f, ShadeColor(wallCol, 0.90f), ref quads, maxOut: 0.22f, bothFrontOnly: true, frontA: frontA, frontB: frontB);
        }

        // 側面（階段室・共用廊下窓帯＋各階の妻側採光窓）
        if (d < 360 || night)
        {
            var sideDay = Rgb(58, 84, 108);
            var sideOff = Rgb(18, 24, 36);
            var sideSash = Rgb(224, 228, 232);
            for (int side = 0; side < 4; side++)
            {
                if (side == frontA || side == frontB) continue;
                float span = side <= 1 ? hz : hx;
                if (span < 4.5f) continue;

                // 階段室縦スリット
                if (d < 360)
                    AddFaceQuad(b.X, b.Z, hx, hz, side, -0.55f, 0.55f, b.BaseY + 3.4f, top - 1.2f, 0.045f,
                        night ? Rgb(200, 222, 240) : Rgb(62, 86, 108), ref quads, lit: night);

                // 各階の妻側小窓（1階〜最上階）
                int sideCols = span >= 7.5f ? 2 : 0;
                if (sideCols > 0)
                {
                    float wStepY = d < 240 ? floorH : floorH * 2f;
                    for (int f = 0; b.BaseY + 1.2f + f * wStepY < yLimit; f++)
                    {
                        float wy0 = b.BaseY + 1.2f + f * wStepY;
                        float wy1 = Math.Min(top - 1.0f, wy0 + 1.45f);
                        if (wy1 <= wy0 + 0.4f) continue;
                        for (int sc = 0; sc < sideCols; sc++)
                        {
                            float uc = sc == 0 ? -span * 0.54f : span * 0.54f;
                            bool litWin = night && CellHash(b.Seed, f, side, sc) < 0.52f;
                            DrawFramedWindow(b.X, b.Z, hx, hz, side, uc - 0.85f, uc + 0.85f, wy0, wy1,
                                sideSash, sideDay, sideOff, night, litWin, d < 140, ref quads);
                        }
                    }
                }
            }
        }
    }

    private void DrawCommercial(Block b, float d, bool night, float yGround, float hx, float hz, ref int quads)
    {
        var wallCol = CommWalls[b.Style % CommWalls.Length];
        var roofDeck = Rgb(98, 104, 112);
        var trimCol = ShadeColor(wallCol, 0.84f);
        float top = b.TopY;

        AddBuildingBox(b.X, b.Z, yGround, top - 0.02f, hx, hz, wallCol, roofDeck, ref quads);
        DrawRooftopParapetAndPenthouse(b, hx, hz, top, wallCol, roofDeck, d, hasHelipad: false, ref quads);

        // 1階商業ショーウィンドウ＋庇＋街路側袖看板
        if (d < 320)
        {
            var neonCol = ShopBands[(b.Style + 1) % ShopBands.Length];
            int cornerAdj = (b.FrontDir & 2) == 0 ? (b.Seed % 2 == 0 ? 2 : 3) : (b.Seed % 2 == 0 ? 0 : 1);
            for (int pass = 0; pass < 2; pass++)
            {
                int side = pass == 0 ? b.FrontDir : cornerAdj;
                float span = side <= 1 ? hz : hx;
                AddFaceQuad(b.X, b.Z, hx, hz, side, -span * 0.84f, span * 0.84f, b.BaseY + 0.15f, b.BaseY + 3.65f, 0.045f,
                    night ? Rgb(250, 244, 212) : Rgb(56, 104, 134), ref quads, lit: night);
                if (d < 160)
                {
                    AddFaceProtrusion(b.X, b.Z, hx, hz, side, -span * 0.86f, span * 0.86f, b.BaseY + 3.70f, b.BaseY + 4.08f, 0f, 0.72f, trimCol, trimCol, ref quads);
                    if (b.H > 18f)
                    {
                        float signTop = Math.Min(top - 1.5f, b.BaseY + 13.5f);
                        float signBot = Math.Min(signTop - 2.2f, b.BaseY + 5.2f);
                        if (signTop > signBot + 1.5f)
                            AddFaceProtrusion(b.X, b.Z, hx, hz, side, span - 0.55f, span - 0.22f, signBot, signTop, 0.14f, 0.86f, neonCol, neonCol, ref quads, lit: night);
                    }
                }
            }
        }

        // 上階オフィス窓グリッド＋縦マリオン柱
        float yWin0 = b.BaseY + 4.8f;
        float yWin1 = top - 1.4f;
        DrawWindowBands(b, b.X, b.Z, hx, hz, yWin0, yWin1, 3.6f, 1.95f, night, 0.44f, Rgb(54, 84, 114), d < 250, ref quads);
        if (d < 520) DrawVerticalMullions(b.X, b.Z, hx, hz, yWin0, yWin1, wallCol, ref quads);
    }

    private void DrawSkyscraper(Block b, float d, bool night, float yGround, float hx, float hz, ref int quads)
    {
        int pIdx = b.Style % SkyWalls.Length;
        var wallCol = SkyWalls[pIdx];
        var glassCol = SkyGlass[pIdx];
        var roofDeck = Rgb(92, 98, 108);
        int shapeStyle = b.Style % 3;

        // 形状パターンによる段差セットバック（ヒープ割り当てなし）
        int tierCount = shapeStyle switch { 0 => 2, 1 => 3, _ => 1 };
        float topSx = 1f, topSz = 1f;

        for (int t = 0; t < tierCount; t++)
        {
            float frac0 = shapeStyle switch
            {
                0 => t == 0 ? 0f : 0.64f,
                1 => t == 0 ? 0f : t == 1 ? 0.46f : 0.78f,
                _ => 0f,
            };
            float frac1 = shapeStyle switch
            {
                0 => t == 0 ? 0.64f : 1f,
                1 => t == 0 ? 0.46f : t == 1 ? 0.78f : 1f,
                _ => 1f,
            };
            float scale = shapeStyle switch
            {
                0 => t == 0 ? 1.0f : 0.78f,
                1 => t == 0 ? 1.0f : t == 1 ? 0.82f : 0.64f,
                _ => 1.0f,
            };
            float ty0 = t == 0 ? yGround : b.BaseY + b.H * frac0 - 0.2f;
            float ty1 = b.BaseY + b.H * frac1;
            float thx = hx * scale, thz = hz * scale;
            topSx = scale;
            topSz = scale;
            float wallStartY = t == 0 ? b.BaseY + 4.4f : ty0 + 0.3f;
            var bodyCol = t == 0 ? wallCol : Lerp(wallCol, Rgb(208, 214, 222), 0.14f);

            AddBuildingBox(b.X, b.Z, ty0, ty1 - 0.02f, thx, thz, bodyCol, roofDeck, ref quads);

            // 1階石貼り風基壇＋入口ガラス
            if (t == 0 && d < 320)
            {
                var baseStone = Rgb(78, 84, 94);
                AddBuildingBox(b.X, b.Z, yGround, b.BaseY + 4.2f, thx + 0.12f, thz + 0.12f, baseStone, baseStone, ref quads, drawTop: false);
                AddFaceQuad(b.X, b.Z, thx + 0.12f, thz + 0.12f, b.FrontDir, -Math.Min(5.2f, (b.FrontDir <= 1 ? thz : thx) * 0.65f),
                    Math.Min(5.2f, (b.FrontDir <= 1 ? thz : thx) * 0.65f), b.BaseY + 0.15f, b.BaseY + 3.85f, 0.05f,
                    night ? Rgb(245, 240, 210) : Rgb(76, 128, 162), ref quads, lit: night);
            }

            // カーテンウォール・窓帯・縦マリオン
            float bandTop = ty1 - 1.4f;
            if (bandTop > wallStartY + 2f)
            {
                DrawWindowBands(b, b.X, b.Z, thx, thz, wallStartY, bandTop, 3.8f, 2.35f, night, 0.42f, glassCol, d < 260, ref quads);
                if (d < 560)
                    DrawVerticalMullions(b.X, b.Z, thx, thz, wallStartY, bandTop, Lerp(bodyCol, Rgb(220, 226, 234), 0.35f), ref quads);
            }
        }

        // 最上階屋上：パラペット＋ヘリポート「H」＋隅の航空障害灯＋避雷針
        float topHx = hx * topSx, topHz = hz * topSz;
        DrawRooftopParapetAndPenthouse(b, topHx, topHz, b.TopY, wallCol, roofDeck, d, hasHelipad: true, ref quads);

        // 航空障害灯（屋上四隅の2隅またはアンテナ先端）
        if (d < 1200)
        {
            bool phase = (b.Seed & 1) == 0;
            if (bakingBlock)
            {
                bakeBeacons.Add(new BakedBeacon(b.X - topHx + 0.5, b.TopY + 1.4f, b.Z - topHz + 0.5, phase));
                bakeBeacons.Add(new BakedBeacon(b.X + topHx - 0.5, b.TopY + 1.4f, b.Z + topHz - 0.5, phase));
                if (d < 600 && (b.Style % 2 == 0 || b.H > 100f))
                {
                    double antX = b.X + topHx * 0.58, antZ = b.Z + topHz * 0.58;
                    float antH = 8f + b.H * 0.08f;
                    bakeSpires.Add(new BakedSpire(antX, b.TopY, b.TopY + antH, antZ));
                    bakeBeacons.Add(new BakedBeacon(antX, b.TopY + antH + 0.25f, antZ, !phase));
                }
            }
            else
            {
                roofBeacons.Add(new RoofBeacon(b.X - topHx + 0.5, b.TopY + 1.4f, b.Z - topHz + 0.5, d, phase));
                roofBeacons.Add(new RoofBeacon(b.X + topHx - 0.5, b.TopY + 1.4f, b.Z + topHz - 0.5, d, phase));
                if (d < 600 && (b.Style % 2 == 0 || b.H > 100f))
                {
                    double antX = b.X + topHx * 0.58, antZ = b.Z + topHz * 0.58;
                    float antH = 8f + b.H * 0.08f;
                    roofSpires.Add(new RoofSpire(antX, b.TopY, b.TopY + antH, antZ, d));
                    roofBeacons.Add(new RoofBeacon(antX, b.TopY + antH + 0.25f, antZ, d, !phase));
                }
            }
        }
    }

    private void DrawFramedWindow(double cx, double cz, float hx, float hz, int side,
        float u0, float u1, float y0, float y1, Color sashCol, Color dayGlass, Color offGlass,
        bool night, bool litWin, bool detailedFrame, ref int quads)
    {
        if (detailedFrame)
        {
            AddFaceQuad(cx, cz, hx, hz, side, u0 - 0.08f, u1 + 0.08f, y0 - 0.07f, y1 + 0.07f, 0.032f, sashCol, ref quads);
            var glass = night ? (litWin ? Rgb(255, 214, 132) : offGlass) : dayGlass;
            AddFaceQuad(cx, cz, hx, hz, side, u0, u1, y0, y1, 0.048f, glass, ref quads, lit: night && litWin);
            // 窓中央の縦桟
            float um = (u0 + u1) * 0.5f;
            AddFaceQuad(cx, cz, hx, hz, side, um - 0.04f, um + 0.04f, y0, y1, 0.062f, sashCol, ref quads);
        }
        else
        {
            var glass = night ? (litWin ? Rgb(255, 214, 132) : offGlass) : dayGlass;
            AddFaceQuad(cx, cz, hx, hz, side, u0, u1, y0, y1, 0.045f, glass, ref quads, lit: night && litWin);
        }
    }

    private void DrawFloorStrip(Block b, double cx, double cz, float hx, float hz, int side,
        float u0, float u1, float y0, float y1, bool night, float litChance, Color dayGlass,
        int floorIdx, bool perRoomNight, bool isResidential, ref int quads)
    {
        var baseGlass = night ? Rgb(18, 24, 38) : dayGlass;
        AddFaceQuad(cx, cz, hx, hz, side, u0, u1, y0, y1, 0.042f, baseGlass, ref quads);

        if (!night) return;

        float width = u1 - u0;
        int cols = perRoomNight ? Math.Clamp((int)(width / 3.4f), 2, 7) : 2;
        float step = width / cols;
        for (int c = 0; c < cols; c++)
        {
            if (CellHash(b.Seed, floorIdx, side, c) > litChance) continue;
            float lu0 = u0 + c * step + 0.18f;
            float lu1 = u0 + (c + 1) * step - 0.18f;
            bool warm = isResidential || CellHash(b.Seed, floorIdx, c, side + 9) < 0.35f;
            var wCol = warm ? Rgb(255, 212, 130) : Rgb(214, 236, 255);
            AddFaceQuad(cx, cz, hx, hz, side, lu0, lu1, y0 + 0.08f, y1 - 0.08f, 0.056f, wCol, ref quads, lit: true);
        }
    }

    private void DrawWindowBands(Block b, double cx, double cz, float hx, float hz,
        float y0, float y1, float floorH, float winH, bool night, float litChance, Color dayGlass,
        bool nearDetail, ref int quads)
    {
        if (y1 <= y0 + 1.0f) return;
        float spanH = y1 - y0;
        // 距離に応じてフロアを適切に束ねて、どの距離でも高フレームレートを保つ
        float targetBands = nearDetail ? spanH / floorH : Math.Min(12f, spanH / (floorH * 1.6f));
        int bands = Math.Max(1, (int)targetBands);
        float step = spanH / bands;
        float bandH = Math.Min(winH, step * 0.60f);

        for (int f = 0; f < bands; f++)
        {
            float by0 = y0 + f * step + (step - bandH) * 0.45f;
            float by1 = by0 + bandH;
            for (int side = 0; side < 4; side++)
            {
                float span = (side <= 1 ? hz : hx) * 0.88f;
                if (span < 1.2f) continue;
                DrawFloorStrip(b, cx, cz, hx, hz, side, -span, span, by0, by1,
                    night, litChance, dayGlass, f, nearDetail, false, ref quads);
            }
        }
    }

    private void DrawVerticalMullions(double cx, double cz, float hx, float hz, float y0, float y1, Color col, ref int quads,
        float maxOut = 0.068f, bool bothFrontOnly = false, int frontA = 0, int frontB = 1)
    {
        for (int side = 0; side < 4; side++)
        {
            if (bothFrontOnly && side != frontA && side != frontB) continue;
            float span = side <= 1 ? hz : hx;
            int mullions = Math.Clamp((int)(span / 3.4f) + 1, 3, 6);
            for (int m = 0; m < mullions; m++)
            {
                float u = -span * 0.88f + (span * 1.76f) * m / Math.Max(1, mullions - 1);
                AddFaceQuad(cx, cz, hx, hz, side, u - 0.24f, u + 0.24f, y0 - 0.2f, y1 + 0.2f, maxOut, col, ref quads);
            }
        }
    }

    private void DrawRooftopParapetAndPenthouse(Block b, float hx, float hz, float top,
        Color wallCol, Color roofDeck, float d, bool hasHelipad, ref int quads)
    {
        if (d > 620) return;

        // 屋上の立ち上がり縁（パラペット）
        float ph = b.H > 50 ? 0.95f : 0.55f;
        float rimT = 0.26f;
        var rimCol = ShadeColor(wallCol, 0.90f);
        AddBuildingBox(b.X, b.Z - hz + rimT, top - 0.02f, top + ph, hx, rimT, rimCol, rimCol, ref quads);
        AddBuildingBox(b.X, b.Z + hz - rimT, top - 0.02f, top + ph, hx, rimT, rimCol, rimCol, ref quads);
        AddBuildingBox(b.X - hx + rimT, b.Z, top - 0.02f, top + ph, rimT, hz - rimT * 2, rimCol, rimCol, ref quads);
        AddBuildingBox(b.X + hx - rimT, b.Z, top - 0.02f, top + ph, rimT, hz - rimT * 2, rimCol, rimCol, ref quads);

        // ヘリポートマーク（中央を広く使って着陸目印にする）
        if (hasHelipad && d < 520 && Math.Min(hx, hz) > 5.2f)
        {
            float padR = Math.Min(hx, hz) * 0.54f;
            float py = top + 0.04f;
            var padCol = Rgb(54, 60, 68);
            VQ(b.X - padR, py, b.Z - padR, padCol); VQ(b.X + padR, py, b.Z - padR, padCol);
            VQ(b.X + padR, py, b.Z + padR, padCol); VQ(b.X - padR, py, b.Z + padR, padCol);
            quads++;

            // 黄色い「H」マーク
            float hr = padR * 0.56f, wt = Math.Max(0.32f, hr * 0.24f);
            float hy = top + 0.07f;
            var yCol = Rgb(245, 200, 38);
            void HBar(double x0, double x1, double z0, double z1)
            {
                VQ(b.X + x0, hy, b.Z + z0, yCol); VQ(b.X + x1, hy, b.Z + z0, yCol);
                VQ(b.X + x1, hy, b.Z + z1, yCol); VQ(b.X + x0, hy, b.Z + z1, yCol);
            }
            HBar(-hr, -hr + wt, -hr, hr);
            HBar(hr - wt, hr, -hr, hr);
            HBar(-hr + wt, hr - wt, -wt * 0.5, wt * 0.5);
            quads += 3;
        }
        else if (d < 460 && Math.Min(hx, hz) > 4.2f)
        {
            // 一般マンション・商業ビルの塔屋・空調設備
            var phCol = ShadeColor(wallCol, 0.84f);
            float pw = hx * 0.36f, pd = hz * 0.36f;
            AddBuildingBox(b.X - hx * 0.25f, b.Z - hz * 0.22f, top - 0.05f, top + 2.8f, pw, pd, phCol, roofDeck, ref quads);
            AddBuildingBox(b.X + hx * 0.35f, b.Z + hz * 0.30f, top - 0.05f, top + 1.45f, 1.4f, 1.0f, Rgb(192, 198, 206), Rgb(170, 176, 184), ref quads);
        }
    }

    private void PushGableRoof(double cx, double cz, float hx, float hz, float yEave, float yPeak, float ov,
        Color wallCol, Color roofCol, ref int quads)
    {
        bool ridgeX = hx >= hz;
        var sA = ShadeColor(roofCol, 1.05f);
        var sB = ShadeColor(roofCol, 0.84f);
        var ridgeCol = ShadeColor(roofCol, 0.72f);

        if (ridgeX)
        {
            float rx = hx + ov, rz = hz + ov;
            PushSlopedQuad(cx - rx, yEave, cz - rz, cx + rx, yEave, cz - rz, cx + rx, yPeak, cz, cx - rx, yPeak, cz, 0, 1, -1, sA);
            PushSlopedQuad(cx + rx, yEave, cz + rz, cx - rx, yEave, cz + rz, cx - rx, yPeak, cz, cx + rx, yPeak, cz, 0, 1, 1, sB);
            PushTri(cx + hx, yEave, cz - hz, cx + hx, yEave, cz + hz, cx + hx, yPeak, cz, 1, 0, 0, ShadeColor(wallCol, SideShade(0)));
            PushTri(cx - hx, yEave, cz + hz, cx - hx, yEave, cz - hz, cx - hx, yPeak, cz, -1, 0, 0, ShadeColor(wallCol, SideShade(1)));
            AddBuildingBox(cx, cz, yPeak - 0.06f, yPeak + 0.16f, rx, 0.14f, ridgeCol, ridgeCol, ref quads);
        }
        else
        {
            float rx = hx + ov, rz = hz + ov;
            PushSlopedQuad(cx + rx, yEave, cz - rz, cx + rx, yEave, cz + rz, cx, yPeak, cz + rz, cx, yPeak, cz - rz, 1, 1, 0, sA);
            PushSlopedQuad(cx - rx, yEave, cz + rz, cx - rx, yEave, cz - rz, cx, yPeak, cz - rz, cx, yPeak, cz + rz, -1, 1, 0, sB);
            PushTri(cx + hx, yEave, cz + hz, cx - hx, yEave, cz + hz, cx, yPeak, cz + hz, 0, 0, 1, ShadeColor(wallCol, SideShade(2)));
            PushTri(cx - hx, yEave, cz - hz, cx + hx, yEave, cz - hz, cx, yPeak, cz - hz, 0, 0, -1, ShadeColor(wallCol, SideShade(3)));
            AddBuildingBox(cx, cz, yPeak - 0.06f, yPeak + 0.16f, 0.14f, rz, ridgeCol, ridgeCol, ref quads);
        }
    }

    private void PushHipRoof(double cx, double cz, float hx, float hz, float yEave, float yPeak, float ov,
        Color roofCol, ref int quads)
    {
        float rx = hx + ov, rz = hz + ov;
        var sS = ShadeColor(roofCol, 1.06f);
        var sN = ShadeColor(roofCol, 0.80f);
        var sE = ShadeColor(roofCol, 0.96f);
        var sW = ShadeColor(roofCol, 0.88f);
        var ridgeCol = ShadeColor(roofCol, 0.72f);

        if (hx >= hz)
        {
            float tx = Math.Max(0.25f, hx - hz * 0.52f);
            PushSlopedQuad(cx - rx, yEave, cz - rz, cx + rx, yEave, cz - rz, cx + tx, yPeak, cz, cx - tx, yPeak, cz, 0, 1, -1, sS);
            PushSlopedQuad(cx + rx, yEave, cz + rz, cx - rx, yEave, cz + rz, cx - tx, yPeak, cz, cx + tx, yPeak, cz, 0, 1, 1, sN);
            PushTri(cx + rx, yEave, cz - rz, cx + rx, yEave, cz + rz, cx + tx, yPeak, cz, 1, 1, 0, sE);
            PushTri(cx - rx, yEave, cz + rz, cx - rx, yEave, cz - rz, cx - tx, yPeak, cz, -1, 1, 0, sW);
            AddBuildingBox(cx, cz, yPeak - 0.06f, yPeak + 0.14f, tx, 0.14f, ridgeCol, ridgeCol, ref quads);
        }
        else
        {
            float tz = Math.Max(0.25f, hz - hx * 0.52f);
            PushSlopedQuad(cx + rx, yEave, cz - rz, cx + rx, yEave, cz + rz, cx, yPeak, cz + tz, cx, yPeak, cz - tz, 1, 1, 0, sE);
            PushSlopedQuad(cx - rx, yEave, cz + rz, cx - rx, yEave, cz - rz, cx, yPeak, cz - tz, cx, yPeak, cz + tz, -1, 1, 0, sW);
            PushTri(cx - rx, yEave, cz - rz, cx + rx, yEave, cz - rz, cx, yPeak, cz - tz, 0, 1, -1, sS);
            PushTri(cx + rx, yEave, cz + rz, cx - rx, yEave, cz + rz, cx, yPeak, cz + tz, 0, 1, 1, sN);
            AddBuildingBox(cx, cz, yPeak - 0.06f, yPeak + 0.14f, 0.14f, tz, ridgeCol, ridgeCol, ref quads);
        }
    }
}
