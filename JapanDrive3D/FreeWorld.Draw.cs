using System.Numerics;
using Raylib_cs;
using static JapanDrive.Draw;
using PointF = System.Drawing.PointF;

namespace JapanDrive;

// FreeWorld：描画の入口、地面・水面・木
public sealed partial class FreeWorld
{
    // ---------------- 描画 ----------------

    private void V(double x, float y, double z, Color c, bool lit = false)
    {
        var p = R(x, y, z);
        var col = scene.FogC(c, Vector3.Distance(p, cam), lit: lit);
        Rlgl.Color4ub(col.R, col.G, col.B, 255);
        Rlgl.Vertex3f(p.X, p.Y, p.Z);
    }

    public void Draw(Vector3 cameraPos, float time)
    {
        cam = cameraPos;
        drawTime = time;
        IntersectionPlaques.Clear();
        BlueSignLabels.Clear();
        EvictFarChunkMeshes();
        scene.SetCamera(cameraPos);
        DrawGround();
        DrawRivers(time);
        DrawCityStreets(time);
        DrawAirports(time);
        DrawRoads();
        DrawRoadDetails(time);
        DrawJunctions(time);
        DrawTrees();
        DrawCities(time);
        foreach (var (spot, pos) in SpotPos)
        {
            double dx = pos.X - PX, dz = pos.Z - PZ;
            float range = (spot.Type is LandmarkType.Mountain or LandmarkType.Volcano ? 2600 : 1300) * Math.Max(1, (float)ViewRadius / 1500);
            if (dx * dx + dz * dz > range * range) continue;
            if (SmokeSpots.Contains(spot)) DrawSmoke(pos.X, pos.Z, time);
            if (TerrainSpots.Contains(spot)) continue;
            if (roadBridges.TryGetValue(spot, out var bridge))
            {
                Landmarks.Draw(scene, bridge.Model, R(pos.X, RoadY, pos.Z), time, bridge.Yaw);
                continue;
            }
            Landmarks.Draw(scene, spot, R(pos.X, IsLand(pos.X, pos.Z) ? TerrainHeight(pos.X, pos.Z) : SeaY + 1, pos.Z), time);
        }
        foreach (var c in Cars)
            scene.DrawVehicleAt(R(c.X, c.Y, c.Z), -c.Heading, c.Color, c.Kind, c.Dist / 0.33f * 57.3f % 360,
                roll: c.Roll, shadow: !c.Flying);
    }

    /// <summary>噴煙（桜島）。</summary>
    private void DrawSmoke(double x, double z, float time)
    {
        float top = TerrainHeight(x, z);
        var steam = new Color((byte)225, (byte)225, (byte)225, (byte)160);
        for (int i = 0; i < 9; i++)
        {
            float rise = (time * 6 + i * 22) % 200;
            var p = R(x + Math.Sin(i * 1.7) * 8 + rise * 0.4, top + 10 + rise, z);
            Raylib.DrawSphereEx(p, 16 + rise * 0.2f, 8, 8, scene.LandmarkFog(steam, p));
        }
    }

    private float UrbanBlend(double x, double z)
    {
        float u = 0;
        foreach (var pl in Places)
        {
            double dx = x - pl.X, dz = z - pl.Z;
            double lim = pl.Radius * 1.05;
            if (Math.Abs(dx) > lim || Math.Abs(dz) > lim) continue;
            double d = Math.Sqrt(dx * dx + dz * dz);
            if (d < lim)
            {
                float v = 1f - Smooth(pl.Radius * 0.45, lim, d);
                if (v > u) u = v;
            }
        }
        return u;
    }

    private float UrbanBlendLocal(double x, double z, List<Place> localPlaces)
    {
        float u = 0;
        foreach (var pl in localPlaces)
        {
            double dx = x - pl.X, dz = z - pl.Z;
            double lim = pl.Radius * 1.05;
            if (Math.Abs(dx) > lim || Math.Abs(dz) > lim) continue;
            double d = Math.Sqrt(dx * dx + dz * dz);
            if (d < lim)
            {
                float v = 1f - Smooth(pl.Radius * 0.45, lim, d);
                if (v > u) u = v;
            }
        }
        return u;
    }

    private (int lvl, double step, long cx, long cz, int n) GroundGrid()
    {
        int lvl = 0;
        while (ViewRadius / (G * (1 << lvl)) > 48) lvl++;
        double step = G * (1 << lvl);
        return (lvl, step, (long)Math.Floor(PX / step), (long)Math.Floor(PZ / step), (int)(ViewRadius / step));
    }

    private void EnsureGroundCache(int lvl, double step, long cx, long cz, int n)
    {
        if (lvl == cachedGroundLvl && n == cachedGroundN && cx == cachedGroundCx && cz == cachedGroundCz)
            return;

        cachedGroundLvl = lvl;
        cachedGroundN = n;
        cachedGroundCx = cx;
        cachedGroundCz = cz;

        int stride = 2 * n + 1;
        int rawStride = stride + 2;
        var hRaw = new float[rawStride * rawStride];
        for (int i = -n - 1; i <= n + 1; i++)
        {
            int ri = (i + n + 1) * rawStride;
            long ix = cx + i;
            for (int j = -n - 1; j <= n + 1; j++)
                hRaw[ri + (j + n + 1)] = HeightAt(ix, cz + j, lvl, step);
        }

        double minX = (cx - n) * step, maxX = (cx + n) * step;
        double minZ = (cz - n) * step, maxZ = (cz + n) * step;
        var localPlaces = new List<Place>();
        foreach (var pl in Places)
        {
            double lim = pl.Radius * 1.05;
            if (pl.X + lim >= minX && pl.X - lim <= maxX && pl.Z + lim >= minZ && pl.Z - lim <= maxZ)
                localPlaces.Add(pl);
        }

        int total = stride * stride;
        if (cachedGroundVerts.Length != total)
        {
            cachedGroundVerts = new GroundGridVert[total];
            cachedGroundH = new float[total];
        }

        var deepFloor = Rgb(22, 72, 128);
        var sand = Rgb(212, 200, 150);
        var wetSand = Rgb(164, 152, 112);
        var wetConcrete = Rgb(116, 120, 126);

        for (int i = -n; i <= n; i++)
        {
            long ix = cx + i;
            double wx = ix * step;
            int outRow = (i + n) * stride;
            int rawRow = (i + n + 1) * rawStride;
            for (int j = -n; j <= n; j++)
            {
                long iz = cz + j;
                double wz = iz * step;
                int rawCol = j + n + 1;
                float h = hRaw[rawRow + rawCol];
                float hpx = hRaw[rawRow + rawStride + rawCol];
                float hnx = hRaw[rawRow - rawStride + rawCol];
                float hpz = hRaw[rawRow + rawCol + 1];
                float hnz = hRaw[rawRow + rawCol - 1];

                float ub = h < 15 ? UrbanBlendLocal(wx, wz, localPlaces) : 0;
                Color wetCol = ub > 0.25f ? wetConcrete : wetSand;
                Color shoreCol = ub > 0.25f ? Rgb(152, 154, 158) : sand;
                Color c;
                if (h <= SeaY + 0.05f)
                {
                    bool nearShore = hpx > SeaY + 0.05f || hnx > SeaY + 0.05f
                        || hpz > SeaY + 0.05f || hnz > SeaY + 0.05f;
                    c = nearShore ? wetCol : deepFloor;
                }
                else if (h < WaterY + 0.1f)
                {
                    float t = Math.Clamp((h - SeaY) / (WaterY - SeaY), 0, 1);
                    c = Lerp(wetCol, shoreCol, t);
                }
                else
                {
                    bool nearWater = hpx <= SeaY + 0.05f || hpz <= SeaY + 0.05f
                        || hnx <= SeaY + 0.05f || hnz <= SeaY + 0.05f;
                    if (nearWater)
                        c = shoreCol;
                    else
                    {
                        float noise = Scene.Hash(ix * 73856093L ^ iz * 19349663L);
                        float north = Math.Clamp((float)((wz / M) - 4) / 5f, 0, 1);
                        // 高さで色を変える：草原 → 森 → 高山帯 → 岩稜 → 冠雪
                        c = Lerp(Rgb(86 + (int)(noise * 18), 146 + (int)(noise * 14), 70), Rgb(150, 175, 130), north * 0.6f);
                        if (h > 25) c = Lerp(c, Rgb(52, 98, 55), Math.Clamp((h - 25) / 80, 0, 1));
                        if (h > 150) c = Lerp(c, Rgb(118, 110, 96), Math.Clamp((h - 150) / 90, 0, 1));
                        if (h > 300) c = Lerp(c, Rgb(242, 244, 248), Math.Clamp((h - 300) / 60, 0, 1));

                        // 市街地（都市・町）の中はコンクリートの街区色になじませる
                        if (ub > 0.01f)
                        {
                            var urbanCol = Rgb(140 + (int)(noise * 10), 142 + (int)(noise * 10), 146 + (int)(noise * 10));
                            c = Lerp(c, urbanCol, ub * 0.85f);
                        }

                        // 斜面の向きで明るさを変える（立体感）
                        float shade = 1 + Math.Clamp((float)((h - hpx) * 0.5 + (h - hpz) * 0.8) / (float)step * 2.2f, -0.35f, 0.25f);
                        c = new Color((byte)Math.Clamp(c.R * shade, 0, 255), (byte)Math.Clamp(c.G * shade, 0, 255), (byte)Math.Clamp(c.B * shade, 0, 255), (byte)255);
                    }
                }
                int idx = outRow + (j + n);
                cachedGroundVerts[idx] = new GroundGridVert(wx, wz, h, c);
                cachedGroundH[idx] = h;
            }
        }
    }

    private void DrawGround()
    {
        var (lvl, step, cx, cz, n) = GroundGrid();
        EnsureGroundCache(lvl, step, cx, cz, n);
        int stride = 2 * n + 1;
        int quads = 0;

        Rlgl.Begin(DrawMode.Quads);
        for (int i = -n; i < n; i++)
        {
            int r0 = (i + n) * stride;
            int r1 = r0 + stride;
            for (int j = -n; j < n; j++)
            {
                if (i * i + j * j > n * n) continue;
                int c0 = j + n;
                var v00 = cachedGroundVerts[r0 + c0];
                var v10 = cachedGroundVerts[r1 + c0];
                var v11 = cachedGroundVerts[r1 + c0 + 1];
                var v01 = cachedGroundVerts[r0 + c0 + 1];
                V(v00.Wx, v00.H, v00.Wz, v00.Col);
                V(v10.Wx, v10.H, v10.Wz, v10.Col);
                V(v11.Wx, v11.H, v11.Wz, v11.Col);
                V(v01.Wx, v01.H, v01.Wz, v01.Col);
                if (++quads >= 900)
                {
                    Rlgl.End();
                    Rlgl.Begin(DrawMode.Quads);
                    quads = 0;
                }
            }
        }
        Rlgl.End();
    }

    /// <summary>海・川・湖の水平な半透明水面を描画し、水際の境界を鮮明に表現する。</summary>
    public void DrawWater()
    {
        var (lvl, step, cx, cz, n) = GroundGrid();
        EnsureGroundCache(lvl, step, cx, cz, n);
        int stride = 2 * n + 1;
        var deepWater = Rgb(24, 96, 166);
        var shallowWater = Rgb(42, 148, 204);

        Rlgl.DrawRenderBatchActive();
        Raylib.BeginBlendMode(BlendMode.Alpha);
        Rlgl.DisableDepthMask();
        Rlgl.Begin(DrawMode.Quads);

        void WVert(double wx, double wz, float h)
        {
            var p = R(wx, WaterY, wz);
            float dist = Vector3.Distance(p, cam);
            float depth = Math.Clamp((WaterY - h) / (WaterY - SeaY), 0f, 1f);
            var baseCol = Lerp(shallowWater, deepWater, depth);
            var fogged = scene.FogC(baseCol, dist);
            float baseA = h >= WaterY ? 125f : 165f + depth * 55f;
            float fogMix = Math.Clamp(dist / (float)Math.Max(400, ViewRadius * 0.92), 0f, 1f);
            byte a = (byte)Math.Clamp(baseA + (255f - baseA) * fogMix, 0, 255);
            Rlgl.Color4ub(fogged.R, fogged.G, fogged.B, a);
            Rlgl.Vertex3f(p.X, p.Y, p.Z);
        }

        int quads = 0;
        for (int i = -n; i < n; i++)
        {
            int r0 = (i + n) * stride;
            int r1 = r0 + stride;
            for (int j = -n; j < n; j++)
            {
                if (i * i + j * j > n * n) continue;
                int c0 = j + n;
                float h00 = cachedGroundH[r0 + c0];
                float h10 = cachedGroundH[r1 + c0];
                float h11 = cachedGroundH[r1 + c0 + 1];
                float h01 = cachedGroundH[r0 + c0 + 1];
                if (Math.Min(Math.Min(h00, h10), Math.Min(h11, h01)) >= WaterY + 0.05f) continue;

                double wx0 = (cx + i) * step, wx1 = wx0 + step;
                double wz0 = (cz + j) * step, wz1 = wz0 + step;
                WVert(wx0, wz0, h00);
                WVert(wx1, wz0, h10);
                WVert(wx1, wz1, h11);
                WVert(wx0, wz1, h01);
                if (++quads >= 600)
                {
                    Rlgl.End();
                    Rlgl.Begin(DrawMode.Quads);
                    quads = 0;
                }
            }
        }
        DrawRiverWater(drawTime);
        Rlgl.End();
        Rlgl.DrawRenderBatchActive();
        Rlgl.EnableDepthMask();
        Raylib.EndBlendMode();
    }

    private void DrawTrees()
    {
        if (Altitude > 250) return; // 高いところからは見えないので省く
        const double slot = 28;
        long cx = (long)Math.Floor(PX / slot), cz = (long)Math.Floor(PZ / slot);
        int n = (int)(480 / slot);
        for (long i = cx - n; i <= cx + n; i++)
        {
            for (long j = cz - n; j <= cz + n; j++)
            {
                long id = i * 73856093L ^ j * 19349663L;
                if (Scene.Hash(id) > 0.22f) continue;
                double x = (i + Scene.Hash(id + 1)) * slot, z = (j + Scene.Hash(id + 2)) * slot;
                // 道路・路肩・交差点から25m以内、および水辺のスロープには木を生やさない
                if (!IsLand(x, z) || BaseGroundY(x, z) < -0.02f || NearRoadDistance(x, z) < 25) continue;
                // 市街地の中心部や建物の敷地内には野生の木を生やさない
                if (UrbanBlend(x, z) > 0.35f) continue;
                float gy = TerrainHeight(x, z);
                if (gy > 330) continue;   // 雪のある山頂には木がない
                if (HitBlock(x, z, gy + 1, 5f) != null) continue;
                var p = R(x, gy, z);
                float d = Vector3.Distance(p, cam);
                if (d > 520) continue;
                float h = 6 + Scene.Hash(id + 3) * 7;
                bool pine = gy > 60 || Scene.Hash(id + 4) < 0.5f;
                Raylib.DrawCylinder(p, 0.25f, 0.35f, h * 0.35f, 5, scene.FogC(Rgb(90, 65, 45), d));
                var leaf = scene.FogC(pine ? Rgb(40, 95, 50) : Rgb(70, 130, 55), d);
                var top = p + new Vector3(0, h * 0.25f, 0);
                if (pine) Raylib.DrawCylinder(top, 0, h * 0.28f, h * 0.8f, 7, leaf);
                else Raylib.DrawSphereEx(top + new Vector3(0, h * 0.35f, 0), h * 0.3f, 6, 6, leaf);
            }
        }
    }
}
