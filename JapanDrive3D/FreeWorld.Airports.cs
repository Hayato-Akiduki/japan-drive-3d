using System.Numerics;
using Raylib_cs;
using static JapanDrive.Draw;
using PointF = System.Drawing.PointF;

namespace JapanDrive;

// FreeWorld：空港の描画
public sealed partial class FreeWorld
{
    /// <summary>全国の主要空港（滑走路・誘導路・管制塔・進入灯）を描画する。</summary>
    private void DrawAirports(float time)
    {
        var rwyCol = Rgb(56, 58, 64);
        var shoulderCol = Rgb(118, 120, 124);
        var taxiCol = Rgb(76, 78, 84);
        var white = Rgb(238, 238, 238);
        var yellow = Rgb(240, 200, 50);

        Rlgl.Begin(DrawMode.Quads);
        foreach (var ap in airports)
        {
            double dist2 = (ap.X - PX) * (ap.X - PX) + (ap.Z - PZ) * (ap.Z - PZ);
            double maxR = ViewRadius + 600;
            if (dist2 > maxR * maxR) continue;

            double dx = ap.Dx, dz = ap.Dz;
            double nx = -dz, nz = dx;
            const double halfL = 250;

            void Quad(double s0, double s1, double w0, double w1, float y, Color c)
            {
                double ax = ap.X + dx * s0, az = ap.Z + dz * s0;
                double bx = ap.X + dx * s1, bz = ap.Z + dz * s1;
                V(ax + nx * w0, y, az + nz * w0, c);
                V(ax + nx * w1, y, az + nz * w1, c);
                V(bx + nx * w1, y, bz + nz * w1, c);
                V(bx + nx * w0, y, bz + nz * w0, c);
            }

            // 敷地エプロン・平行誘導路
            Quad(-halfL - 15, halfL + 15, -24, 38, RoadY - 0.02f, shoulderCol);
            Quad(-halfL * 0.75, halfL * 0.75, 18, 30, RoadY, taxiCol);
            Quad(-halfL * 0.75, halfL * 0.75, 23.7, 24.3, RoadY + 0.02f, yellow);

            // 滑走路本体（500m × 26m）
            Quad(-halfL, halfL, -13, 13, RoadY + 0.01f, rwyCol);
            Quad(-halfL, halfL, -12.6, -12.1, RoadY + 0.03f, white);
            Quad(-halfL, halfL, 12.1, 12.6, RoadY + 0.03f, white);

            // センターライン破線とピアノキー標識
            for (double s = -halfL + 28; s < halfL - 28; s += 24)
                Quad(s, s + 12, -0.35, 0.35, RoadY + 0.035f, white);

            for (int k = -4; k <= 4; k++)
            {
                if (k == 0) continue;
                double w0 = k * 2.4 - 0.65, w1 = k * 2.4 + 0.65;
                Quad(-halfL + 6, -halfL + 22, w0, w1, RoadY + 0.035f, white);
                Quad(halfL - 22, halfL - 6, w0, w1, RoadY + 0.035f, white);
            }
        }
        Rlgl.End();

        // 管制塔・ターミナル・滑走路灯
        foreach (var ap in airports)
        {
            double dist2 = (ap.X - PX) * (ap.X - PX) + (ap.Z - PZ) * (ap.Z - PZ);
            if (dist2 > 1400 * 1400) continue;
            double dx = ap.Dx, dz = ap.Dz;
            double nx = -dz, nz = dx;

            // ターミナルビルと管制塔（滑走路に平行配置・滑走路横 +46m）
            double tx = ap.X + nx * 46, tz = ap.Z + nz * 46;
            var termPos = R(tx, RoadY, tz);
            float d = Vector3.Distance(termPos, cam);
            if (d < 1300)
            {
                float yaw = -(float)(Math.Atan2(dx, dz) * 180.0 / Math.PI);
                Rlgl.PushMatrix();
                Rlgl.Translatef(termPos.X, termPos.Y, termPos.Z);
                Rlgl.Rotatef(yaw, 0, 1, 0);

                var wallC = scene.FogC(Rgb(218, 224, 232), d);
                var trimC = scene.FogC(Rgb(150, 158, 170), d);
                var glassC = scene.Night
                    ? scene.FogC(Rgb(220, 235, 255), d, lit: true)
                    : scene.FogC(Rgb(66, 128, 168), d);
                var roofC = scene.FogC(Rgb(118, 126, 138), d);

                // コンコース基礎・1-2階本体・ガラスファサード・大屋根庇
                Raylib.DrawCube(new Vector3(0, 5f, 0), 18, 10, 44, wallC);
                Raylib.DrawCube(new Vector3(-9.05f, 5.2f, 0), 0.2f, 6.2f, 38, glassC); // 滑走路側大窓
                Raylib.DrawCube(new Vector3(9.05f, 4.4f, 0), 0.2f, 4.2f, 32, glassC);  // 街側大窓
                Raylib.DrawCube(new Vector3(-1f, 10.3f, 0), 21.5f, 0.9f, 47, roofC);  // 張り出し大屋根
                // 左右の搭乗ウィングとボーディングブリッジ風通路
                Raylib.DrawCube(new Vector3(-10.5f, 4.2f, -15), 5.5f, 2.8f, 3.2f, trimC);
                Raylib.DrawCube(new Vector3(-10.5f, 4.2f, 15), 5.5f, 2.8f, 3.2f, trimC);
                Raylib.DrawCube(new Vector3(-1.5f, 11.8f, 0), 8, 2.4f, 16, trimC);
                Rlgl.PopMatrix();

                var towerBase = R(tx + nx * 8 + dx * 28, RoadY, tz + nz * 8 + dz * 28);
                Raylib.DrawCylinder(towerBase, 2.6f, 3.4f, 28f, 8, scene.FogC(Rgb(228, 232, 238), d));
                Raylib.DrawCylinder(towerBase + new Vector3(0, 28f, 0), 5.0f, 3.4f, 4.6f, 8, scene.FogC(Rgb(80, 160, 210), d, lit: scene.Night));
                Raylib.DrawCylinder(towerBase + new Vector3(0, 32.6f, 0), 4.4f, 5.2f, 1.2f, 8, scene.FogC(Rgb(235, 235, 240), d));
                // 回転ビーコン灯
                bool beaconOn = ((int)(time * 4) & 1) == 0;
                var bCol = beaconOn ? Rgb(80, 255, 130) : Rgb(255, 255, 255);
                Raylib.DrawSphere(towerBase + new Vector3(0, 35.3f, 0), 0.9f, scene.FogC(bCol, d, lit: true));
            }

            // 滑走路端の誘導灯
            if (d < 750)
            {
                for (double s = -240; s <= 240; s += 40)
                {
                    var lp1 = R(ap.X + dx * s - nx * 13.5, RoadY + 0.35f, ap.Z + dz * s - nz * 13.5);
                    var lp2 = R(ap.X + dx * s + nx * 13.5, RoadY + 0.35f, ap.Z + dz * s + nz * 13.5);
                    var lCol = Math.Abs(s) > 200 ? Rgb(255, 70, 60) : Rgb(255, 235, 160);
                    Raylib.DrawSphere(lp1, 0.32f, scene.FogC(lCol, d, lit: true));
                    Raylib.DrawSphere(lp2, 0.32f, scene.FogC(lCol, d, lit: true));
                }
            }
        }
    }
}
