using System.Numerics;
using Raylib_cs;
using static JapanDrive.Draw;
using PointF = System.Drawing.PointF;

namespace JapanDrive;

// FreeWorld：高速道路・橋・交差点の描画
public sealed partial class FreeWorld
{
    private void DrawRoads()
    {
        var asphalt = Rgb(68, 70, 76);
        var shoulder = Rgb(126, 128, 132);
        var median = Rgb(150, 150, 146);
        var white = Rgb(235, 235, 235);
        var girder = Rgb(190, 80, 55);
        var rail = Rgb(225, 225, 220);

        int quads = 0;
        Rlgl.Begin(DrawMode.Quads);
        foreach (int si in nearSegs)
        {
            var s = segs[si];
            double d0 = SegDistance(s, PX, PZ, out double t0);
            if (d0 > ViewRadius) continue;
            double len = s.Len;
            double h = Math.Sqrt(ViewRadius * ViewRadius - d0 * d0);
            double sMin = Math.Max(0, t0 * len - h), sMax = Math.Min(len, t0 * len + h);
            double dx = s.Dx, dz = s.Dz;
            double nx = -dz, nz = dx;

            void DrawSlice(double a, double b, bool inJunctionNeck, int jctIndex, int dashIdx, double medStart, double medEnd)
            {
                if (b <= a + 0.05) return;
                double ax = s.Ax + dx * a, az = s.Az + dz * a, bx = s.Ax + dx * b, bz = s.Az + dz * b;
                double mx = (ax + bx) * 0.5, mz = (az + bz) * 0.5;

                void StripRange(double sa, double sb, double w0, double w1, float y0, float y1, Color c)
                {
                    if (sb <= sa + 0.05) return;
                    double sax = s.Ax + dx * sa, saz = s.Az + dz * sa;
                    double sbx = s.Ax + dx * sb, sbz = s.Az + dz * sb;
                    V(sax + nx * w0, y0, saz + nz * w0, c);
                    V(sax + nx * w1, y1, saz + nz * w1, c);
                    V(sbx + nx * w1, y1, sbz + nz * w1, c);
                    V(sbx + nx * w0, y0, sbz + nz * w0, c);
                }
                void Strip(double w0, double w1, float y0, float y1, Color c)
                {
                    V(ax + nx * w0, y0, az + nz * w0, c);
                    V(ax + nx * w1, y1, az + nz * w1, c);
                    V(bx + nx * w1, y1, bz + nz * w1, c);
                    V(bx + nx * w0, y0, bz + nz * w0, c);
                }
                void Side(double w, float y0, float y1, Color c)
                {
                    V(ax + nx * w, y0, az + nz * w, c);
                    V(ax + nx * w, y1, az + nz * w, c);
                    V(bx + nx * w, y1, bz + nz * w, c);
                    V(bx + nx * w, y0, bz + nz * w, c);
                }

                // アスファルト本体（常に隙間なく描く）
                Strip(-8.0, 8.0, RoadY, RoadY, asphalt);

                if (!inJunctionNeck)
                {
                    // 通常区間：陸上は法面、河川上・海上は橋桁とガードレールを描画する
                    bool onLand = IsLand(mx, mz);
                    if (onLand)
                    {
                        Strip(-10.2, -8.0, -0.04f, RoadY, shoulder);
                        Strip(8.0, 10.2, RoadY, -0.04f, shoulder);
                    }
                    else
                    {
                        float deep = s.Road.Type == RoadType.MegaBridge ? -12 : SeaY;
                        var gCol = s.Road.Type == RoadType.Expressway ? Rgb(148, 152, 158) : girder;
                        Side(-8.0, deep, RoadY, gCol);
                        Side(8.0, deep, RoadY, gCol);
                        Side(-8.0, RoadY, RoadY + 1.15f, rail);
                        Side(8.0, RoadY, RoadY + 1.15f, rail);
                    }

                    StripRange(Math.Max(a, medStart), Math.Min(b, medEnd), -0.5, 0.5, RoadY + 0.04f, RoadY + 0.04f, median);
                    Strip(-7.8, -7.55, RoadY + 0.03f, RoadY + 0.03f, white);
                    Strip(7.55, 7.8, RoadY + 0.03f, RoadY + 0.03f, white);
                    if ((dashIdx & 1) == 0)
                    {
                        Strip(-4.1, -3.9, RoadY + 0.03f, RoadY + 0.03f, white);
                        Strip(3.9, 4.1, RoadY + 0.03f, RoadY + 0.03f, white);
                    }
                }
                else if (jctIndex >= 0)
                {
                    // 交差点アプローチ部：他の道路と近い内側はアスファルトで繋ぎ、外側の縁だけ白線と路肩・橋桁・ガードレールを描く
                    var jct = junctions[jctIndex];
                    double distJct = Math.Sqrt((mx - jct.X) * (mx - jct.X) + (mz - jct.Z) * (mz - jct.Z));
                    if (distJct >= jct.Radius - 1.5)
                    {
                        bool onLand = IsLand(mx, mz);
                        float deep = s.Road.Type == RoadType.MegaBridge ? -12 : SeaY;
                        var gCol = s.Road.Type == RoadType.Expressway ? Rgb(148, 152, 158) : girder;
                        bool leftFree = IsEdgeClearOfOtherArms(jct, si, mx - nx * 9.0, mz - nz * 9.0, 10.5);
                        bool rightFree = IsEdgeClearOfOtherArms(jct, si, mx + nx * 9.0, mz + nz * 9.0, 10.5);
                        if (leftFree)
                        {
                            if (onLand) Strip(-10.2, -8.0, -0.04f, RoadY, shoulder);
                            else { Side(-8.0, deep, RoadY, gCol); Side(-8.0, RoadY, RoadY + 1.15f, rail); }
                            Strip(-7.8, -7.55, RoadY + 0.03f, RoadY + 0.03f, white);
                        }
                        else Strip(-11.0, -7.8, RoadY, RoadY, asphalt);

                        if (rightFree)
                        {
                            if (onLand) Strip(8.0, 10.2, RoadY, -0.04f, shoulder);
                            else { Side(8.0, deep, RoadY, gCol); Side(8.0, RoadY, RoadY + 1.15f, rail); }
                            Strip(7.55, 7.8, RoadY + 0.03f, RoadY + 0.03f, white);
                        }
                        else Strip(7.8, 11.0, RoadY, RoadY, asphalt);
                    }
                }
                quads += 10;
                if (quads >= 900)
                {
                    Rlgl.End();
                    Rlgl.Begin(DrawMode.Quads);
                    quads = 0;
                }
            }

            const double markOffset = 5.6; // 横断歩道・停止線のスペース分だけ中央分離帯の開始位置を奥にする
            double neckA = s.JctA >= 0 ? Math.Min(s.Len * 0.45, s.TrimA + markOffset) : 0;
            double neckB = s.JctB >= 0 ? Math.Min(s.Len * 0.45, s.TrimB + markOffset) : 0;
            double bodyStart = neckA, bodyEnd = Math.Max(neckA, len - neckB);
            double medStart = (s.JctA >= 0 && junctions[s.JctA].Arms.Count >= 2) ? Math.Min(bodyEnd, neckA + 8.5) : bodyStart;
            double medEnd = (s.JctB >= 0 && junctions[s.JctB].Arms.Count >= 2) ? Math.Max(medStart, bodyEnd - 8.5) : bodyEnd;

            // 1) A側の交差点ネック区間 [0, neckA]
            if (neckA > 0 && sMin < neckA)
            {
                double na = Math.Max(0, sMin), nb = Math.Min(neckA, sMax);
                const double neckStep = 4.0;
                int nk0 = (int)Math.Floor(na / neckStep), nk1 = (int)Math.Ceiling(nb / neckStep);
                for (int k = nk0; k < nk1; k++)
                    DrawSlice(Math.Max(na, k * neckStep), Math.Min(nb, (k + 1) * neckStep), true, s.JctA, k, medStart, medEnd);
            }

            // 2) 中央の通常道路区間 [neckA, len - neckB]
            if (sMax > bodyStart && sMin < bodyEnd)
            {
                double ba = Math.Max(bodyStart, sMin), bb = Math.Min(bodyEnd, sMax);
                // 破線や橋の境界がカメラ高度でスライドしないよう固定ワールド刻み（12mの2べき乗倍）で描画
                double step = ViewRadius > 3200 ? 48.0 : ViewRadius > 1600 ? 24.0 : 12.0;
                int k0 = (int)Math.Floor(ba / step), k1 = (int)Math.Ceiling(bb / step);
                for (int k = k0; k < k1; k++)
                {
                    double a = Math.Max(ba, k * step);
                    double b = Math.Min(bb, (k + 1) * step);
                    int dashIdx = (int)Math.Floor((a + 0.01) / 12.0);
                    DrawSlice(a, b, false, -1, dashIdx, medStart, medEnd);
                }
            }

            // 3) B側の交差点ネック区間 [len - neckB, len]
            if (neckB > 0 && sMax > bodyEnd)
            {
                double na = Math.Max(bodyEnd, sMin), nb = Math.Min(len, sMax);
                const double neckStep = 4.0;
                int nk0 = (int)Math.Floor((na - bodyEnd) / neckStep), nk1 = (int)Math.Ceiling((nb - bodyEnd) / neckStep);
                for (int k = nk0; k < nk1; k++)
                    DrawSlice(Math.Max(na, bodyEnd + k * neckStep), Math.Min(nb, bodyEnd + (k + 1) * neckStep), true, s.JctB, k, medStart, medEnd);
            }
        }

        // 折れ線の中間ウェイポイント（カーブ継手）を滑らかな円盤・路肩で繋ぐ
        foreach (var cv in curves)
        {
            double dist2 = (cv.X - PX) * (cv.X - PX) + (cv.Z - PZ) * (cv.Z - PZ);
            double maxR = ViewRadius + 25;
            if (dist2 > maxR * maxR) continue;
            bool onLand = IsLand(cv.X, cv.Z);
            float deep = cv.Road.Type == RoadType.MegaBridge ? -12 : SeaY;
            var cvGirder = cv.Road.Type == RoadType.Expressway ? Rgb(148, 152, 158) : girder;
            const int cslices = 16;
            for (int i = 0; i < cslices; i++)
            {
                double a0 = i * Math.PI * 2 / cslices, a1 = (i + 1) * Math.PI * 2 / cslices;
                double amid = (a0 + a1) * 0.5;
                double s0 = Math.Sin(a0), c0 = Math.Cos(a0), s1 = Math.Sin(a1), c1 = Math.Cos(a1);
                double mx = cv.X + Math.Sin(amid) * 8.0, mz = cv.Z + Math.Cos(amid) * 8.0;
                bool outerEdge = SegDistance(segs[cv.SegA], mx, mz, out _) >= 7.3
                    && SegDistance(segs[cv.SegB], mx, mz, out _) >= 7.3;

                if (onLand)
                {
                    V(cv.X + s0 * 8.0, RoadY, cv.Z + c0 * 8.0, shoulder);
                    V(cv.X + s0 * 10.2, -0.04f, cv.Z + c0 * 10.2, shoulder);
                    V(cv.X + s1 * 10.2, -0.04f, cv.Z + c1 * 10.2, shoulder);
                    V(cv.X + s1 * 8.0, RoadY, cv.Z + c1 * 8.0, shoulder);
                }
                else if (outerEdge)
                {
                    V(cv.X + s0 * 8.0, deep, cv.Z + c0 * 8.0, cvGirder);
                    V(cv.X + s0 * 8.0, RoadY, cv.Z + c0 * 8.0, cvGirder);
                    V(cv.X + s1 * 8.0, RoadY, cv.Z + c1 * 8.0, cvGirder);
                    V(cv.X + s1 * 8.0, deep, cv.Z + c1 * 8.0, cvGirder);

                    V(cv.X + s0 * 8.0, RoadY, cv.Z + c0 * 8.0, rail);
                    V(cv.X + s0 * 8.0, RoadY + 1.15f, cv.Z + c0 * 8.0, rail);
                    V(cv.X + s1 * 8.0, RoadY + 1.15f, cv.Z + c1 * 8.0, rail);
                    V(cv.X + s1 * 8.0, RoadY, cv.Z + c1 * 8.0, rail);
                }
                if (outerEdge)
                {
                    V(cv.X + s0 * 7.55, RoadY + 0.032f, cv.Z + c0 * 7.55, white);
                    V(cv.X + s0 * 7.80, RoadY + 0.032f, cv.Z + c0 * 7.80, white);
                    V(cv.X + s1 * 7.80, RoadY + 0.032f, cv.Z + c1 * 7.80, white);
                    V(cv.X + s1 * 7.55, RoadY + 0.032f, cv.Z + c1 * 7.55, white);
                }
                V(cv.X, RoadY + 0.003f, cv.Z, asphalt);
                V(cv.X + s0 * 8.0, RoadY + 0.003f, cv.Z + c0 * 8.0, asphalt);
                V(cv.X + s1 * 8.0, RoadY + 0.003f, cv.Z + c1 * 8.0, asphalt);
                V(cv.X, RoadY + 0.003f, cv.Z, asphalt);

                V(cv.X, RoadY + 0.042f, cv.Z, median);
                V(cv.X + s0 * 0.55, RoadY + 0.042f, cv.Z + c0 * 0.55, median);
                V(cv.X + s1 * 0.55, RoadY + 0.042f, cv.Z + c1 * 0.55, median);
                V(cv.X, RoadY + 0.042f, cv.Z, median);
                quads += 6;
                if (quads >= 900)
                {
                    Rlgl.End();
                    Rlgl.Begin(DrawMode.Quads);
                    quads = 0;
                }
            }
        }
        Rlgl.End();
    }

    /// <summary>高速道路の街灯・キロポスト、および海上大橋の橋脚・主塔を描画する。</summary>
    private void DrawRoadDetails(float time)
    {
        if (Altitude > 550) return;
        double maxDist = Math.Min(750, ViewRadius);
        foreach (int si in nearSegs)
        {
            var s = segs[si];
            double d0 = SegDistance(s, PX, PZ, out double t0);
            if (d0 > maxDist) continue;
            double len = s.Len;
            double h = Math.Sqrt(maxDist * maxDist - d0 * d0);
            double bodyStart = Math.Min(len * 0.45, s.TrimA + 16);
            double bodyEnd = Math.Max(bodyStart, len - Math.Min(len * 0.45, s.TrimB + 16));
            double sMin = Math.Max(bodyStart, t0 * len - h);
            double sMax = Math.Min(bodyEnd, t0 * len + h);
            if (sMax <= sMin) continue;

            double dx = s.Dx, dz = s.Dz;
            double nx = -dz, nz = dx;

            const double poleStep = 90.0;
            int k0 = (int)Math.Ceiling(sMin / poleStep);
            int k1 = (int)Math.Floor(sMax / poleStep);
            for (int k = k0; k <= k1; k++)
            {
                double distAlong = k * poleStep;
                double mx = s.Ax + dx * distAlong, mz = s.Az + dz * distAlong;
                var midPos = R(mx, RoadY, mz);
                float d = Vector3.Distance(midPos, cam);
                if (d > maxDist) continue;

                bool onLand = IsLand(mx, mz);
                if (!onLand)
                {
                    // 海上橋のコンクリート橋脚
                    var pierCol = scene.FogC(Rgb(165, 168, 174), d);
                    Raylib.DrawCube(R(mx - nx * 5.8, RoadY - 6f, mz - nz * 5.8), 1.8f, 12f, 1.8f, pierCol);
                    Raylib.DrawCube(R(mx + nx * 5.8, RoadY - 6f, mz + nz * 5.8), 1.8f, 12f, 1.8f, pierCol);

                    // 3スパン（270m）ごとに吊り橋・斜張橋の主塔を建てる（海上橋のみ）
                    if (k % 3 == 0 && s.Road.Type != RoadType.Expressway)
                    {
                        var towerCol = scene.FogC(s.Road.Type == RoadType.MegaBridge ? Rgb(230, 85, 55) : Rgb(232, 235, 240), d);
                        var leftT = R(mx - nx * 8.6, RoadY, mz - nz * 8.6);
                        var rightT = R(mx + nx * 8.6, RoadY, mz + nz * 8.6);
                        Raylib.DrawCylinder(leftT, 0.9f, 1.3f, 34f, 6, towerCol);
                        Raylib.DrawCylinder(rightT, 0.9f, 1.3f, 34f, 6, towerCol);
                        Raylib.DrawLine3D(leftT + new Vector3(0, 26f, 0), rightT + new Vector3(0, 26f, 0), towerCol);
                        Raylib.DrawLine3D(leftT + new Vector3(0, 32f, 0), rightT + new Vector3(0, 32f, 0), towerCol);
                        // 航空障害灯
                        Raylib.DrawSphere(leftT + new Vector3(0, 34.6f, 0), 0.45f, scene.FogC(Rgb(255, 60, 50), d, lit: true));
                        Raylib.DrawSphere(rightT + new Vector3(0, 34.6f, 0), 0.45f, scene.FogC(Rgb(255, 60, 50), d, lit: true));
                    }
                }
                else if (d < 480)
                {
                    // 陸上の高速道路：左右交互の照明ポールと緑のキロポスト
                    int side = (k & 1) == 0 ? 1 : -1;
                    double lx = mx + nx * (8.4 * side), lz = mz + nz * (8.4 * side);
                    var poleBase = R(lx, RoadY, lz);
                    var poleCol = scene.FogC(Rgb(170, 174, 180), d);
                    Raylib.DrawCylinder(poleBase, 0.10f, 0.13f, 6.6f, 5, poleCol);
                    var lampPos = R(mx + nx * (6.6 * side), RoadY + 6.6f, mz + nz * (6.6 * side));
                    Raylib.DrawLine3D(poleBase + new Vector3(0, 6.5f, 0), lampPos, poleCol);
                    var bulbCol = scene.Night ? Rgb(255, 220, 140) : Rgb(225, 230, 235);
                    Raylib.DrawSphere(lampPos, 0.24f, scene.FogC(bulbCol, d, lit: scene.Night));
                }
            }
        }
    }

    private bool IsEdgeClearOfOtherArms(Junction jct, int selfSeg, double x, double z, double minDist = 8.4)
    {
        foreach (var arm in jct.Arms)
        {
            if (arm.SegIndex == selfSeg) continue;
            if (SegDistance(segs[arm.SegIndex], x, z, out _) < minDist) return false;
        }
        return true;
    }

    /// <summary>交差点（角切り歩道・誘導標示・横断歩道・停止線・矢印・信号機・青看）を描画する。</summary>
    private void DrawJunctions(float time)
    {
        var asphalt = Rgb(68, 70, 76);
        var curb = Rgb(134, 136, 142);
        var walkCol = Rgb(172, 174, 172);
        var shoulder = Rgb(126, 128, 132);
        var white = Rgb(238, 238, 238);
        var amber = Rgb(245, 170, 28);
        var islandRing = Rgb(235, 195, 55);
        var islandTop = Rgb(175, 178, 182);
        var islandGrass = Rgb(78, 138, 68);

        void QuadBar(double x0, double z0, double x1, double z1, double halfW, float y, Color c)
        {
            double ldx = x1 - x0, ldz = z1 - z0;
            double l = Math.Sqrt(ldx * ldx + ldz * ldz);
            if (l < 1e-4) return;
            double px = -ldz / l * halfW, pz = ldx / l * halfW;
            V(x0 + px, y, z0 + pz, c);
            V(x0 - px, y, z0 - pz, c);
            V(x1 - px, y, z1 - pz, c);
            V(x1 + px, y, z1 + pz, c);
        }

        void DrawPavementArrow(double cx, double cz, double dx, double dz, double nx, double nz, int turnDir)
        {
            // dx,dz は交差点から外向き。交差点へ向かう向きは (-dx, -dz)
            double ix = -dx, iz = -dz;
            float ay = RoadY + 0.036f;
            QuadBar(cx - ix * 1.9, cz - iz * 1.9, cx + ix * 1.5, cz + iz * 1.5, 0.21, ay, white);
            double tx = cx + ix * 2.05, tz = cz + iz * 2.05;
            QuadBar(tx, tz, cx + ix * 0.95 + nx * 0.65, cz + iz * 0.95 + nz * 0.65, 0.16, ay, white);
            QuadBar(tx, tz, cx + ix * 0.95 - nx * 0.65, cz + iz * 0.95 - nz * 0.65, 0.16, ay, white);

            double bx = cx - ix * 0.35, bz = cz - iz * 0.35;
            double ex = cx + ix * 0.75 + nx * (turnDir * 1.25), ez = cz + iz * 0.75 + nz * (turnDir * 1.25);
            QuadBar(bx, bz, ex, ez, 0.18, ay, white);
            QuadBar(ex + ix * 0.2 + nx * (turnDir * 0.2), ez + iz * 0.2 + nz * (turnDir * 0.2),
                    cx + ix * 0.15 + nx * (turnDir * 0.95), cz + iz * 0.15 + nz * (turnDir * 0.95), 0.14, ay, white);
            QuadBar(ex + ix * 0.2 + nx * (turnDir * 0.2), ez + iz * 0.2 + nz * (turnDir * 0.2),
                    cx + ix * 0.95 + nx * (turnDir * 0.45), cz + iz * 0.95 + nz * (turnDir * 0.45), 0.14, ay, white);
        }

        void DrawDiamondMark(double cx, double cz, double axX, double axZ, double rxX, double rxZ, double halfL, double halfW, double barW, float y)
        {
            double px0 = cx - axX * halfL, pz0 = cz - axZ * halfL;
            double px1 = cx + rxX * halfW, pz1 = cz + rxZ * halfW;
            double px2 = cx + axX * halfL, pz2 = cz + axZ * halfL;
            double px3 = cx - rxX * halfW, pz3 = cz - rxZ * halfW;
            QuadBar(px0, pz0, px1, pz1, barW, y, white);
            QuadBar(px1, pz1, px2, pz2, barW, y, white);
            QuadBar(px2, pz2, px3, pz3, barW, y, white);
            QuadBar(px3, pz3, px0, pz0, barW, y, white);
        }

        int quads = 0;
        Rlgl.Begin(DrawMode.Quads);
        foreach (var j in junctions)
        {
            double dist2 = (j.X - PX) * (j.X - PX) + (j.Z - PZ) * (j.Z - PZ);
            double maxR = ViewRadius + j.Radius + 80;
            if (dist2 > maxR * maxR) continue;

            const int slices = 64;
            float r = j.Radius;
            float rWalk = r + 2.8f;
            float rOut = r + 4.4f;

            // 円形の交差点アスファルト広場と外周の角歩道・縁石・白線
            for (int i = 0; i < slices; i++)
            {
                double a0 = i * Math.PI * 2 / slices;
                double a1 = (i + 1) * Math.PI * 2 / slices;
                double amid = (a0 + a1) * 0.5;
                double s0 = Math.Sin(a0), c0 = Math.Cos(a0);
                double s1 = Math.Sin(a1), c1 = Math.Cos(a1);

                // アスファルト円盤
                V(j.X, RoadY + 0.005f, j.Z, asphalt);
                V(j.X + s0 * r, RoadY + 0.005f, j.Z + c0 * r, asphalt);
                V(j.X + s1 * r, RoadY + 0.005f, j.Z + c1 * r, asphalt);
                V(j.X, RoadY + 0.005f, j.Z, asphalt);

                // 道路が接続していない外周部分には白線・立ち上げ縁石・歩道・法面を描く
                double x0e = j.X + s0 * r, z0e = j.Z + c0 * r;
                double x1e = j.X + s1 * r, z1e = j.Z + c1 * r;
                double mx = j.X + Math.Sin(amid) * r, mz = j.Z + Math.Cos(amid) * r;
                if (IsEdgeClearOfOtherArms(j, -1, mx, mz, 8.6)
                    && IsEdgeClearOfOtherArms(j, -1, x0e, z0e, 7.9)
                    && IsEdgeClearOfOtherArms(j, -1, x1e, z1e, 7.9))
                {
                    V(j.X + s0 * (r - 0.55), RoadY + 0.032f, j.Z + c0 * (r - 0.55), white);
                    V(j.X + s0 * (r - 0.25), RoadY + 0.032f, j.Z + c0 * (r - 0.25), white);
                    V(j.X + s1 * (r - 0.25), RoadY + 0.032f, j.Z + c1 * (r - 0.25), white);
                    V(j.X + s1 * (r - 0.55), RoadY + 0.032f, j.Z + c1 * (r - 0.55), white);

                    // 縁石の立面（道路面→歩道高さ）
                    V(x0e, RoadY, z0e, curb);
                    V(x0e, RoadY + 0.14f, z0e, curb);
                    V(x1e, RoadY + 0.14f, z1e, curb);
                    V(x1e, RoadY, z1e, curb);

                    // 歩道エプロン上面
                    V(x0e, RoadY + 0.14f, z0e, walkCol);
                    V(j.X + s0 * rWalk, RoadY + 0.14f, j.Z + c0 * rWalk, walkCol);
                    V(j.X + s1 * rWalk, RoadY + 0.14f, j.Z + c1 * rWalk, walkCol);
                    V(x1e, RoadY + 0.14f, z1e, walkCol);

                    // 外側法面
                    float outerY = IsLand(mx, mz) ? -0.04f : SeaY;
                    V(j.X + s0 * rWalk, RoadY + 0.14f, j.Z + c0 * rWalk, shoulder);
                    V(j.X + s0 * rOut, outerY, j.Z + c0 * rOut, shoulder);
                    V(j.X + s1 * rOut, outerY, j.Z + c1 * rOut, shoulder);
                    V(j.X + s1 * rWalk, RoadY + 0.14f, j.Z + c1 * rWalk, shoulder);
                    quads += 5;
                }
                else
                {
                    quads += 1;
                }
                if (quads >= 900)
                {
                    Rlgl.End();
                    Rlgl.Begin(DrawMode.Quads);
                    quads = 0;
                }
            }

            // 鋭角〜中角で合流する隣接アーム間のV字ゴア領域をアスファルトで隙間なく埋める
            if (j.Arms.Count >= 2)
            {
                for (int k = 0; k < j.Arms.Count; k++)
                {
                    var a0 = j.Arms[k];
                    var a1 = j.Arms[(k + 1) % j.Arms.Count];
                    double diff = AngleDiff(a1.Angle, a0.Angle);
                    if (diff > 0.05 && diff < 1.35)
                    {
                        double goreDist = Math.Min(80.0, Math.Min(Math.Max(a0.Trim, a1.Trim),
                            Math.Min(segs[a0.SegIndex].Len * 0.42, segs[a1.SegIndex].Len * 0.42)));
                        if (goreDist > r - 1.0)
                        {
                            double p0x = j.X + a0.OutDx * goreDist, p0z = j.Z + a0.OutDz * goreDist;
                            double p1x = j.X + a1.OutDx * goreDist, p1z = j.Z + a1.OutDz * goreDist;
                            V(j.X, RoadY + 0.002f, j.Z, asphalt);
                            V(p0x, RoadY + 0.002f, p0z, asphalt);
                            V(p1x, RoadY + 0.002f, p1z, asphalt);
                            V(j.X, RoadY + 0.002f, j.Z, asphalt);
                            quads += 1;
                        }
                    }
                }
            }

            if (j.Arms.Count == 1 && dist2 < 900 * 900)
            {
                // 終点（1方向のみ）は転回用の植栽ロータリーにする
                float ri = 3.4f;
                const int islices = 16;
                for (int i = 0; i < islices; i++)
                {
                    double a0 = i * Math.PI * 2 / islices, a1 = (i + 1) * Math.PI * 2 / islices;
                    double s0 = Math.Sin(a0), c0 = Math.Cos(a0), s1 = Math.Sin(a1), c1 = Math.Cos(a1);
                    V(j.X + s0 * ri, RoadY + 0.035f, j.Z + c0 * ri, islandRing);
                    V(j.X + s0 * (ri + 0.4), RoadY + 0.035f, j.Z + c0 * (ri + 0.4), islandRing);
                    V(j.X + s1 * (ri + 0.4), RoadY + 0.035f, j.Z + c1 * (ri + 0.4), islandRing);
                    V(j.X + s1 * ri, RoadY + 0.035f, j.Z + c1 * ri, islandRing);

                    V(j.X, RoadY + 0.16f, j.Z, islandTop);
                    V(j.X + s0 * ri, RoadY + 0.16f, j.Z + c0 * ri, islandTop);
                    V(j.X + s1 * ri, RoadY + 0.16f, j.Z + c1 * ri, islandTop);
                    V(j.X, RoadY + 0.16f, j.Z, islandTop);

                    V(j.X, RoadY + 0.19f, j.Z, islandGrass);
                    V(j.X + s0 * (ri - 0.6f), RoadY + 0.19f, j.Z + c0 * (ri - 0.6f), islandGrass);
                    V(j.X + s1 * (ri - 0.6f), RoadY + 0.19f, j.Z + c1 * (ri - 0.6f), islandGrass);
                    V(j.X, RoadY + 0.19f, j.Z, islandGrass);
                }
            }
            else if (j.Arms.Count >= 2 && dist2 < 900 * 900)
            {
                // 2方向以上の交差点は平坦な路面にして、中央ひし形マーク＋誘導破線を描く
                DrawDiamondMark(j.X, j.Z, 0, 1, 1, 0, 2.5, 2.5, 0.18, RoadY + 0.036f);

                // ほぼ直進で対向する道路同士をセンター破線で誘導する
                for (int a = 0; a < j.Arms.Count; a++)
                {
                    for (int b = a + 1; b < j.Arms.Count; b++)
                    {
                        if (AngleDiff(j.Arms[a].Angle, j.Arms[b].Angle) < 2.55) continue;
                        foreach (var arm in new[] { j.Arms[a], j.Arms[b] })
                        {
                            for (int dStep = 0; dStep < 2; dStep++)
                            {
                                double g0 = 5.0 + dStep * 6.5, g1 = g0 + 3.4;
                                if (g1 > arm.Trim - 0.5) continue;
                                QuadBar(j.X + arm.OutDx * g0, j.Z + arm.OutDz * g0,
                                        j.X + arm.OutDx * g1, j.Z + arm.OutDz * g1, 0.11, RoadY + 0.036f, white);
                            }
                        }
                    }
                }

                // 隣接する角同士を結ぶ左折ガイド破線
                if (j.Arms.Count >= 3)
                {
                    for (int k = 0; k < j.Arms.Count; k++)
                    {
                        var a0 = j.Arms[k];
                        var a1 = j.Arms[(k + 1) % j.Arms.Count];
                        double diff = AngleDiff(a1.Angle, a0.Angle);
                        if (diff < 0.9 || diff > 2.2) continue;
                        double turnR = r * 0.62;
                        for (int d = 0; d < 3; d++)
                        {
                            double t0 = 0.20 + d * 0.25, t1 = t0 + 0.12;
                            double ang0 = a0.Angle + diff * t0, ang1 = a0.Angle + diff * t1;
                            QuadBar(j.X + Math.Sin(ang0) * turnR, j.Z + Math.Cos(ang0) * turnR,
                                    j.X + Math.Sin(ang1) * turnR, j.Z + Math.Cos(ang1) * turnR, 0.12, RoadY + 0.036f, white);
                        }
                    }
                }
            }

            // 各接続道路の入口：横断歩道・左側停止線・オレンジ中央線・進路変更禁止白線・進行矢印・◇マーク
            if (dist2 < 700 * 700 && j.Arms.Count >= 2)
            {
                foreach (var arm in j.Arms)
                {
                    var seg = segs[arm.SegIndex];
                    if (arm.Trim + 7 > seg.Len * 0.45) continue;
                    double dx = arm.OutDx, dz = arm.OutDz;
                    double nx = -dz, nz = dx;
                    double baseDist = arm.Trim + 0.4;
                    double bx = j.X + dx * baseDist, bz = j.Z + dz * baseDist;

                    void ArmStrip(double d0, double d1, double w0, double w1, float y, Color c)
                    {
                        V(bx + dx * d0 + nx * w0, y, bz + dz * d0 + nz * w0, c);
                        V(bx + dx * d0 + nx * w1, y, bz + dz * d0 + nz * w1, c);
                        V(bx + dx * d1 + nx * w1, y, bz + dz * d1 + nz * w1, c);
                        V(bx + dx * d1 + nx * w0, y, bz + dz * d1 + nz * w0, c);
                    }

                    // 横断歩道（縞模様）
                    for (int s = -3; s <= 3; s++)
                        ArmStrip(0.5, 3.8, s * 1.9 - 0.43, s * 1.9 + 0.43, RoadY + 0.036f, white);

                    // 停止線（交差点へ進入する左側車線：-nx 側 -7.55m〜-0.35m）
                    ArmStrip(4.6, 5.2, -7.55, -0.35, RoadY + 0.036f, white);

                    double availOut = seg.Len * 0.44 - baseDist;
                    // 中央線のオレンジ二重実線（停止線直前まで伸ばし、分離帯と接続）
                    if (availOut > 7.0)
                    {
                        double centerEnd = Math.Min(availOut, 15.0);
                        ArmStrip(5.2, centerEnd, -0.34, -0.10, RoadY + 0.038f, amber);
                        ArmStrip(5.2, centerEnd, 0.10, 0.34, RoadY + 0.038f, amber);
                    }

                    // 進入側の進路変更禁止（白実線 -4.1〜-3.9）
                    if (availOut > 9.0)
                    {
                        double solidEnd = Math.Min(availOut, 26.0);
                        ArmStrip(5.2, solidEnd, -4.10, -3.90, RoadY + 0.038f, white);
                    }

                    // 進行方向別通行区分矢印（直進+右折 / 直進+左折）
                    if (availOut > 15.5)
                    {
                        double arrowDist = baseDist + 11.2;
                        DrawPavementArrow(j.X + dx * arrowDist - nx * 2.2, j.Z + dz * arrowDist - nz * 2.2, dx, dz, nx, nz, +1);
                        DrawPavementArrow(j.X + dx * arrowDist - nx * 5.8, j.Z + dz * arrowDist - nz * 5.8, dx, dz, nx, nz, -1);
                    }

                    // 横断歩道予告の白ひし形（◇）マーク
                    if (availOut > 25.0)
                    {
                        double diaDist = baseDist + 21.5;
                        DrawDiamondMark(j.X + dx * diaDist - nx * 2.2, j.Z + dz * diaDist - nz * 2.2, dx, dz, nx, nz, 1.85, 0.72, 0.14, RoadY + 0.036f);
                        DrawDiamondMark(j.X + dx * diaDist - nx * 5.8, j.Z + dz * diaDist - nz * 5.8, dx, dz, nx, nz, 1.85, 0.72, 0.14, RoadY + 0.036f);
                    }
                }
            }
            quads += 180;
            if (quads >= 900)
            {
                Rlgl.End();
                Rlgl.Begin(DrawMode.Quads);
                quads = 0;
            }
        }
        Rlgl.End();

        // 交差点の3Dオブジェクト（信号機・交差点名板・歩行者信号・青看・ガードパイプ）を Quads バッチで描画
        if (Altitude > 300) return;
        quads = 0;
        Rlgl.Begin(DrawMode.Quads);
        foreach (var j in junctions)
        {
            double dist2 = (j.X - PX) * (j.X - PX) + (j.Z - PZ) * (j.Z - PZ);
            if (dist2 > 420 * 420 || j.Arms.Count < 2) continue;

            // 外周歩道上の白い歩行者用ガードパイプ
            if (dist2 < 240 * 240 && Altitude < 200)
            {
                const int gSlices = 48;
                double rGuard = j.Radius + 0.6;
                var railCol = Rgb(235, 238, 240);
                for (int i = 0; i < gSlices; i++)
                {
                    double a0 = i * Math.PI * 2 / gSlices, a1 = (i + 1) * Math.PI * 2 / gSlices;
                    double amid = (a0 + a1) * 0.5;
                    double mx = j.X + Math.Sin(amid) * rGuard, mz = j.Z + Math.Cos(amid) * rGuard;
                    double x0 = j.X + Math.Sin(a0) * rGuard, z0 = j.Z + Math.Cos(a0) * rGuard;
                    double x1 = j.X + Math.Sin(a1) * rGuard, z1 = j.Z + Math.Cos(a1) * rGuard;
                    if (!IsEdgeClearOfOtherArms(j, -1, mx, mz, 9.6)
                        || !IsEdgeClearOfOtherArms(j, -1, x0, z0, 9.2)
                        || !IsEdgeClearOfOtherArms(j, -1, x1, z1, 9.2)) continue;
                    float gd = Vector3.Distance(R(mx, RoadY, mz), cam);
                    PushTaperedPole(x0, RoadY + 0.14f, z0, 0.05f, 0.05f, 0.85f, railCol, gd, ref quads);
                    double segLen = Math.Sqrt((x1 - x0) * (x1 - x0) + (z1 - z0) * (z1 - z0));
                    if (segLen > 1e-4)
                    {
                        double fdx = (x1 - x0) / segLen, fdz = (z1 - z0) / segLen;
                        double bmx = (x0 + x1) * 0.5, bmz = (z0 + z1) * 0.5;
                        PushOrientedBox(bmx, RoadY + 0.14f, bmz, fdx, fdz, 0, 0.76f, 0, 0.07f, 0.08f, (float)segLen + 0.05f, railCol, gd, ref quads);
                        PushOrientedBox(bmx, RoadY + 0.14f, bmz, fdx, fdz, 0, 0.41f, 0, 0.06f, 0.06f, (float)segLen + 0.05f, railCol, gd, ref quads);
                    }
                }
            }

            for (int ai = 0; ai < j.Arms.Count; ai++)
            {
                var arm = j.Arms[ai];
                var seg = segs[arm.SegIndex];
                if (arm.Trim + 7 > seg.Len * 0.45) continue;
                double dx = arm.OutDx, dz = arm.OutDz;
                double nx = -dz, nz = dx;

                // 左側通行に合わせ、交差点の向こう側・左奥角（far-left）を最優先で信号機を立てる
                double side = -1;
                double px = 0, pz = 0;
                bool placed = false;
                double farR = j.Radius + 1.1;
                (double candX, double candZ, double candSide, double clearance)[] sigCandidates =
                {
                    NormalizeFar(j.X, j.Z, -dx * (j.Radius * 0.85) - nx * 8.8, -dz * (j.Radius * 0.85) - nz * 8.8, farR, -1, 9.0),
                    NormalizeFar(j.X, j.Z, -dx * (j.Radius * 0.85) + nx * 8.8, -dz * (j.Radius * 0.85) + nz * 8.8, farR,  1, 9.0),
                    (j.X + dx * (arm.Trim + 0.9) - nx * 8.8, j.Z + dz * (arm.Trim + 0.9) - nz * 8.8, -1, 9.5),
                    (j.X + dx * (arm.Trim + 0.9) + nx * 8.8, j.Z + dz * (arm.Trim + 0.9) + nz * 8.8,  1, 9.5),
                };
                static (double, double, double, double) NormalizeFar(double jx, double jz, double vx, double vz, double r, double s, double cl)
                {
                    double len = Math.Sqrt(vx * vx + vz * vz);
                    return len > 1e-4 ? (jx + vx / len * r, jz + vz / len * r, s, cl) : (jx, jz, s, cl);
                }
                foreach (var (cx, cz, cSide, clearance) in sigCandidates)
                {
                    if (IsEdgeClearOfOtherArms(j, arm.SegIndex, cx, cz, clearance))
                    {
                        px = cx; pz = cz; side = cSide; placed = true;
                        break;
                    }
                }
                if (!placed) continue;

                var polePos = R(px, RoadY, pz);
                float d = Vector3.Distance(polePos, cam);
                if (d > 400) continue;

                var (sigIdx, pedGreen) = GetJunctionSignalState(j, ai, time);

                DrawTrafficSignalBatched(px, pz, RoadY, dx, dz, 4.6f, side < 0 ? 1f : -1f, 6.2f, 1.0f, sigIdx, pedGreen, true, d, ref quads, GetJunctionName(j));

                // 手前アプローチの青い方面案内標識（青看）
                if (j.Arms.Count >= 3 && d < 320 && arm.Trim + 20.5 < seg.Len * 0.44)
                {
                    double bx = j.X + dx * (arm.Trim + 17.5) - nx * 8.9;
                    double bz = j.Z + dz * (arm.Trim + 17.5) - nz * 8.9;
                    if (IsEdgeClearOfOtherArms(j, arm.SegIndex, bx, bz, 10.5))
                    {
                        float bd = Vector3.Distance(R(bx, RoadY, bz), cam);
                        var gPoleCol = Rgb(165, 170, 176);
                        var blueCol = Rgb(12, 85, 175);
                        var wCol = Rgb(242, 244, 248);
                        var backCol = Rgb(132, 138, 146);
                        PushTaperedPole(bx, RoadY, bz, 0.13f, 0.16f, 6.2f, gPoleCol, bd, ref quads);
                        PushOrientedBox(bx, RoadY, bz, dx, dz, 2.2f, 5.45f, 0, 4.5f, 0.16f, 0.16f, gPoleCol, bd, ref quads);
                        // 看板本体（背面はアルミグレー、前面は白い縁取り＋青い板面＋白い十字/直進矢印意匠）
                        PushOrientedBox(bx, RoadY, bz, dx, dz, 3.45f, 5.20f, -0.02f, 3.08f, 1.95f, 0.06f, backCol, bd, ref quads);
                        PushOrientedBox(bx, RoadY, bz, dx, dz, 3.45f, 5.20f, 0.03f, 3.02f, 1.88f, 0.04f, wCol, bd, ref quads);
                        PushOrientedBox(bx, RoadY, bz, dx, dz, 3.45f, 5.20f, 0.06f, 2.84f, 1.72f, 0.04f, blueCol, bd, ref quads);
                        PushOrientedBox(bx, RoadY, bz, dx, dz, 3.45f, 5.20f, 0.09f, 0.22f, 1.15f, 0.03f, wCol, bd, ref quads);
                        PushOrientedBox(bx, RoadY, bz, dx, dz, 3.45f, 5.10f, 0.09f, 1.65f, 0.20f, 0.03f, wCol, bd, ref quads);
                        PushOrientedBox(bx, RoadY, bz, dx, dz, 3.45f, 5.66f, 0.09f, 0.72f, 0.16f, 0.03f, wCol, bd, ref quads);
                        PushOrientedBox(bx, RoadY, bz, dx, dz, 3.45f, 5.81f, 0.09f, 0.36f, 0.16f, 0.03f, wCol, bd, ref quads);

                        if (bd < 170f)
                        {
                            string? straightDest = null, leftDest = null, rightDest = null;
                            double bestStraight = 0.45, bestLeft = 0.35, bestRight = 0.35;
                            foreach (var oa in j.Arms)
                            {
                                if (oa.SegIndex == arm.SegIndex) continue;
                                var oSeg = segs[oa.SegIndex];
                                string dest = oa.IsA ? oSeg.Road.B.Name : oSeg.Road.A.Name;
                                double dotFwd = oa.OutDx * (-dx) + oa.OutDz * (-dz);
                                double dotRight = oa.OutDx * nx + oa.OutDz * nz;
                                if (dotFwd > bestStraight) { bestStraight = dotFwd; straightDest = dest; }
                                else if (-dotRight > bestLeft) { bestLeft = -dotRight; leftDest = dest; }
                                else if (dotRight > bestRight) { bestRight = dotRight; rightDest = dest; }
                            }
                            string topText = straightDest != null ? $"↑ {straightDest}" : $"↑ {GetJunctionName(j)}";
                            string bottomText = (leftDest, rightDest) switch
                            {
                                (not null, not null) => $"← {leftDest}  {rightDest} →",
                                (not null, null) => $"← {leftDest}",
                                (null, not null) => $"{rightDest} →",
                                _ => j.City.Name,
                            };
                            double bwx = bx + nx * 3.45 + dx * 0.12;
                            double bwz = bz + nz * 3.45 + dz * 0.12;
                            BlueSignLabels.Add(new BlueSignLabel(
                                R(bwx, RoadY + 5.20f, bwz),
                                topText,
                                bottomText,
                                new Vector3(-(float)dx, 0f, (float)dz),
                                bd));
                        }
                    }
                }
            }
        }
        Rlgl.End();
    }
}
