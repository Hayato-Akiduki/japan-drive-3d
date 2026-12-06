using System.Numerics;
using Raylib_cs;
using static JapanDrive.Draw;
using PointF = System.Drawing.PointF;

namespace JapanDrive;

// FreeWorld：毎フレームの更新（近くの道路・他の車の走行と衝突）
public sealed partial class FreeWorld
{
    // ---------------- 更新 ----------------

    public void UpdateNear()
    {
        var list = new List<int>();
        for (int i = 0; i < segs.Count; i++)
            if (SegDistance(segs[i], PX, PZ, out _) < Math.Max(1800, ViewRadius + 500)) list.Add(i);
        nearSegs = list;
    }

    private static readonly Color[] Palette =
    {
        Rgb(240, 240, 240), Rgb(30, 30, 35), Rgb(150, 155, 165), Rgb(40, 70, 150),
        Rgb(160, 30, 40), Rgb(210, 190, 60), Rgb(60, 120, 80), Rgb(230, 230, 220),
    };

    public void UpdateTraffic(float dt, float time = -1f)
    {
        float sigTime = time >= 0f ? time : drawTime;
        const double gridStep = CityCell * 2;
        int streetCarCount = 0;

        for (int i = Cars.Count - 1; i >= 0; i--)
        {
            var c = Cars[i];
            if (c.Flying)
            {
                c.FlyTime += dt;
                c.Vy -= 20 * dt;
                c.Y += c.Vy * dt;
                c.X += c.Vx * dt;
                c.Z += c.Vz * dt;
                c.Roll += c.Spin * dt;
                if (c.Y < RoadY) { c.Y = RoadY; c.Vy = Math.Abs(c.Vy) * 0.35f; c.Vx *= 0.6f; c.Vz *= 0.6f; c.Spin *= 0.5f; }
                if (c.FlyTime > 3.2f) Cars.RemoveAt(i);
                continue;
            }

            if (c.OnStreet)
            {
                streetCarCount++;
                float targetSp = c.Speed;
                long nextKx = c.StreetKx + c.StreetDx;
                long nextKz = c.StreetKz + c.StreetDz;
                double distToNode = (1.0 - c.StreetFrac) * gridStep;

                // 主要一般道交差点（MajorCross）の信号に合わせて停止線で止まる
                if ((nextKx & 1) == 0 && (nextKz & 1) == 0 && distToNode > 6.5 && distToNode < 34.0)
                {
                    var (nsState, ewState) = GetCityCrossSignalState(nextKx, nextKz, sigTime);
                    int sig = c.StreetDz != 0 ? nsState : ewState;
                    if (sig != 0)
                    {
                        double gap = Math.Max(0.0, distToNode - 8.2);
                        targetSp = Math.Min(targetSp, (float)Math.Clamp(gap * 0.9, 0.0, c.Speed));
                    }
                }

                // 前走車との車間確保
                for (int j = 0; j < Cars.Count; j++)
                {
                    if (j == i) continue;
                    var o = Cars[j];
                    if (o.Flying || !o.OnStreet) continue;
                    if (o.StreetKx == c.StreetKx && o.StreetKz == c.StreetKz && o.StreetDx == c.StreetDx && o.StreetDz == c.StreetDz && o.StreetFrac > c.StreetFrac)
                    {
                        double gap = (o.StreetFrac - c.StreetFrac) * gridStep;
                        if (gap < 14.0)
                            targetSp = Math.Min(targetSp, o.CurSpeed * (float)Math.Clamp((gap - 6.5) / 7.5, 0.0, 1.0));
                    }
                }

                c.CurSpeed += (targetSp - c.CurSpeed) * Math.Min(1f, dt * 6f);
                c.StreetFrac += c.CurSpeed * dt / gridStep;
                c.Dist += c.CurSpeed * dt;
                if (c.StreetFrac >= 1.0)
                {
                    if (!TransferStreetCar(c, nextKx, nextKz)) { Cars.RemoveAt(i); continue; }
                }
                SetCarPos(c);
                double sdx = c.X - PX, sdz = c.Z - PZ;
                if (sdx * sdx + sdz * sdz > 650 * 650) Cars.RemoveAt(i);
                continue;
            }

            var s = segs[c.Seg];
            double len = s.Len;
            float targetSpeed = c.Speed;

            // 交差点の信号（赤・黄）に合わせて停止線手前で減速・停止する
            int aheadJi = c.Dir > 0 ? s.JctB : s.JctA;
            bool continuousNext = c.Dir > 0 ? s.NextSegB >= 0 : s.NextSegA >= 0;
            if (!continuousNext && aheadJi >= 0)
            {
                var jct = junctions[aheadJi];
                if (jct.Arms.Count >= 2)
                {
                    double distRemaining = c.Dir > 0 ? (1.0 - c.T) * len : c.T * len;
                    for (int ai = 0; ai < jct.Arms.Count; ai++)
                    {
                        if (jct.Arms[ai].SegIndex != c.Seg) continue;
                        double stopDist = jct.Arms[ai].Trim + 5.6;
                        if (distRemaining > stopDist - 1.5 && distRemaining < stopDist + 38.0)
                        {
                            var (sigIdx, _) = GetJunctionSignalState(jct, ai, sigTime);
                            if (sigIdx != 0)
                            {
                                double gap = Math.Max(0.0, distRemaining - stopDist);
                                targetSpeed = Math.Min(targetSpeed, (float)Math.Clamp(gap * 0.95, 0.0, c.Speed));
                            }
                        }
                        break;
                    }
                }
            }

            // 同車線の前走車に追いついたら減速する
            for (int j = 0; j < Cars.Count; j++)
            {
                if (j == i) continue;
                var o = Cars[j];
                if (o.Flying || o.OnStreet || o.Seg != c.Seg || o.Dir != c.Dir || Math.Abs(o.Lane - c.Lane) > 1.5f) continue;
                double deltaT = (o.T - c.T) * c.Dir;
                if (deltaT <= 0) continue;
                double gap = deltaT * len;
                if (gap < 18.0)
                    targetSpeed = Math.Min(targetSpeed, o.CurSpeed * (float)Math.Clamp((gap - 7.5) / 10.5, 0.0, 1.0));
            }

            c.CurSpeed += (targetSpeed - c.CurSpeed) * Math.Min(1f, dt * 5f);
            c.T += c.Dir * c.CurSpeed * dt / len;
            c.Dist += c.CurSpeed * dt;
            if (c.T < 0 || c.T > 1)
            {
                // 交差点に着いたら消えずに次の道路へ乗り継ぐ
                if (!TransferCarAtJunction(c)) { Cars.RemoveAt(i); continue; }
            }
            SetCarPos(c);
            double dx = c.X - PX, dz = c.Z - PZ;
            if (dx * dx + dz * dz > 1600 * 1600) Cars.RemoveAt(i);
        }

        // 幹線道路上のAI車スポーン
        int highwayCars = Cars.Count - streetCarCount;
        int tries = 0;
        while (highwayCars < 16 && nearSegs.Count > 0 && tries++ < 6)
        {
            int si = nearSegs[rng.Next(nearSegs.Count)];
            var s = segs[si];
            SegDistance(s, PX, PZ, out double t0);
            double off = (200 + rng.NextDouble() * 900) * (rng.NextDouble() < 0.5 ? -1 : 1);
            double t = t0 + off / s.Len;
            if (t < 0.02 || t > 0.98) continue;
            double roll = rng.NextDouble();
            var kind = roll < 0.22 ? VehicleKind.Truck : roll < 0.42 ? VehicleKind.Kei
                : roll < 0.65 ? VehicleKind.Minivan : roll < 0.7 ? VehicleKind.Sports : VehicleKind.Sedan;
            float baseSp = kind == VehicleKind.Truck ? 22 + (float)rng.NextDouble() * 3 : 24 + (float)rng.NextDouble() * 8;
            var car = new FreeCar
            {
                Seg = si, T = t, Dir = rng.NextDouble() < 0.5 ? 1 : -1,
                Lane = rng.NextDouble() < 0.6 ? 5.6f : 2.4f,
                Speed = baseSp, CurSpeed = baseSp,
                Color = Palette[rng.Next(Palette.Length)], Kind = kind, Y = RoadY,
            };
            SetCarPos(car);
            double dx = car.X - PX, dz = car.Z - PZ;
            if (dx * dx + dz * dz < 150 * 150) continue;
            Cars.Add(car);
            highwayCars++;
        }

        // 都市街路上のAI車スポーン
        if (Altitude < 260)
        {
            int stTries = 0;
            long baseKx = (long)Math.Floor(PX / gridStep);
            long baseKz = (long)Math.Floor(PZ / gridStep);
            while (streetCarCount < 6 && stTries++ < 8)
            {
                long kx = baseKx + rng.Next(-4, 5);
                long kz = baseKz + rng.Next(-4, 5);
                bool horiz = rng.Next(2) == 0;
                if (horiz ? !HasHorizStreetEdge(kx, kz) : !HasVertStreetEdge(kx, kz)) continue;
                int sgn = rng.Next(2) == 0 ? 1 : -1;
                long startKx = horiz && sgn < 0 ? kx + 1 : kx;
                long startKz = !horiz && sgn < 0 ? kz + 1 : kz;
                double frac = 0.15 + rng.NextDouble() * 0.7;
                double roll = rng.NextDouble();
                var kind = roll < 0.35 ? VehicleKind.Kei : roll < 0.75 ? VehicleKind.Sedan : VehicleKind.Minivan;
                float sp = 10f + (float)rng.NextDouble() * 4.5f;
                var car = new FreeCar
                {
                    OnStreet = true,
                    StreetKx = startKx, StreetKz = startKz,
                    StreetDx = horiz ? sgn : 0, StreetDz = horiz ? 0 : sgn,
                    StreetFrac = frac,
                    Speed = sp, CurSpeed = sp,
                    Color = Palette[rng.Next(Palette.Length)], Kind = kind,
                };
                SetCarPos(car);
                double dx = car.X - PX, dz = car.Z - PZ;
                if (dx * dx + dz * dz < 80 * 80) continue;
                Cars.Add(car);
                streetCarCount++;
            }
        }
    }

    private bool TransferStreetCar(FreeCar c, long nodeKx, long nodeKz)
    {
        Span<(int dx, int dz)> opts = stackalloc (int, int)[4];
        int count = 0;
        if (HasHorizStreetEdge(nodeKx, nodeKz) && !(c.StreetDx == -1 && c.StreetDz == 0)) opts[count++] = (1, 0);
        if (HasHorizStreetEdge(nodeKx - 1, nodeKz) && !(c.StreetDx == 1 && c.StreetDz == 0)) opts[count++] = (-1, 0);
        if (HasVertStreetEdge(nodeKx, nodeKz) && !(c.StreetDx == 0 && c.StreetDz == -1)) opts[count++] = (0, 1);
        if (HasVertStreetEdge(nodeKx, nodeKz - 1) && !(c.StreetDx == 0 && c.StreetDz == 1)) opts[count++] = (0, -1);
        if (count == 0) return false;
        var chosen = opts[rng.Next(count)];
        c.StreetKx = nodeKx;
        c.StreetKz = nodeKz;
        c.StreetDx = chosen.dx;
        c.StreetDz = chosen.dz;
        c.StreetFrac = Math.Max(0.0, c.StreetFrac - 1.0);
        return true;
    }

    private bool TransferCarAtJunction(FreeCar c)
    {
        var cur = segs[c.Seg];
        if (c.T > 1 && cur.NextSegB >= 0)
        {
            c.Seg = cur.NextSegB;
            c.Dir = 1;
            c.T = 0.005;
            return true;
        }
        if (c.T < 0 && cur.NextSegA >= 0)
        {
            c.Seg = cur.NextSegA;
            c.Dir = -1;
            c.T = 0.995;
            return true;
        }
        int ji = c.T > 1 ? cur.JctB : cur.JctA;
        if (ji < 0) return false;
        var jct = junctions[ji];
        if (jct.Arms.Count == 0) return false;

        var candidates = jct.Arms.Where(a => a.SegIndex != c.Seg).ToList();
        var nextArm = candidates.Count > 0 ? candidates[rng.Next(candidates.Count)] : jct.Arms[0];
        var nextSeg = segs[nextArm.SegIndex];
        c.Seg = nextArm.SegIndex;
        c.Dir = nextArm.IsA ? 1 : -1;
        double startDist = Math.Min(nextArm.Trim * 0.6, nextSeg.Len * 0.2);
        c.T = nextArm.IsA ? startDist / nextSeg.Len : 1.0 - startDist / nextSeg.Len;
        return true;
    }

    private void SetCarPos(FreeCar c)
    {
        if (c.OnStreet)
        {
            const double gridStep = CityCell * 2;
            double cx = (c.StreetKx + c.StreetDx * c.StreetFrac) * gridStep;
            double cz = (c.StreetKz + c.StreetDz * c.StreetFrac) * gridStep;
            // 左側通行：進行方向 (StreetDx, StreetDz) の左側 (-StreetDz, StreetDx)
            c.X = cx - c.StreetDz * 1.9;
            c.Z = cz + c.StreetDx * 1.9;
            c.Y = StreetY(c.X, c.Z);
            c.Heading = (float)(Math.Atan2(c.StreetDx, c.StreetDz) * 180.0 / Math.PI);
            return;
        }
        var s = segs[c.Seg];
        double dx = s.Dx * c.Dir, dz = s.Dz * c.Dir;
        // 左側通行：進行方向の左へずらす（左向きの法線は (-dz, dx)）
        c.X = s.Ax + (s.Bx - s.Ax) * c.T - dz * c.Lane;
        c.Z = s.Az + (s.Bz - s.Az) * c.T + dx * c.Lane;
        c.Y = RoadY;
        c.Heading = (float)(Math.Atan2(dx, dz) * 180 / Math.PI);
    }

    public FreeCar? HitTest(double x, double z, float y, float radius = 2.4f)
    {
        foreach (var c in Cars)
        {
            if (c.Flying) continue;
            double dx = c.X - x, dz = c.Z - z;
            float r = radius + (c.Kind == VehicleKind.Truck ? 2.5f : 0.6f);
            if (dx * dx + dz * dz < r * r && y < (c.Kind == VehicleKind.Truck ? 4.3f : 2.5f) && y > -0.5f) return c;
        }
        return null;
    }

    public void Knock(FreeCar c, double dirX, double dirZ, float power)
    {
        c.Flying = true;
        c.FlyTime = 0;
        c.Y = RoadY + 0.2f;
        c.Vy = (c.Kind == VehicleKind.Truck ? 9 : 14) * power;
        c.Vx = (float)dirX * 9 * power + (float)(rng.NextDouble() - 0.5) * 4;
        c.Vz = (float)dirZ * 9 * power + (float)(rng.NextDouble() - 0.5) * 4;
        c.Spin = (rng.NextDouble() < 0.5 ? -1 : 1) * (220 + (float)rng.NextDouble() * 260) * power;
    }
}
