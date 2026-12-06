using System.Numerics;
using Raylib_cs;
using static JapanDrive.Draw;
using PointF = System.Drawing.PointF;

namespace JapanDrive;

// FreeWorld：町の建物の配置と当たり判定
public sealed partial class FreeWorld
{
    // ---------------- 建物（ぶつかる・壊せる） ----------------

    private const double CityCell = 44;         // 街区の格子サイズ（2マス＝88mごとに街路を通す）

    private List<Block> Blocks(Place place)
    {
        if (place.Blocks != null) return place.Blocks;
        var list = new List<Block>();
        double radius = place.Radius;
        long i0 = (long)Math.Floor((place.X - radius) / CityCell);
        long i1 = (long)Math.Ceiling((place.X + radius) / CityCell);
        long j0 = (long)Math.Floor((place.Z - radius) / CityCell);
        long j1 = (long)Math.Ceiling((place.Z + radius) / CityCell);
        int selfOrder = Places.IndexOf(place);
        var overlapPlaces = new List<(Place P, int Order)>();
        for (int pi = 0; pi < Places.Count; pi++)
        {
            var op = Places[pi];
            if (op == place) continue;
            double lim = radius + op.Radius + CityCell;
            if (Math.Abs(op.X - place.X) <= lim && Math.Abs(op.Z - place.Z) <= lim)
                overlapPlaces.Add((op, pi));
        }
        var roadsHere = segs.Where(s => SegDistance(s, place.X, place.Z, out _) < radius + 120).ToList();
        var jctsHere = junctions.Where(j => Math.Abs(j.X - place.X) < radius + 120 && Math.Abs(j.Z - place.Z) < radius + 120).ToList();
        float maxH = place.Tier switch { 0 => 190, 1 => 115, 2 => 55, _ => 28 };

        for (long i = i0; i <= i1; i++)
        {
            for (long j = j0; j <= j1; j++)
            {
                long id = (i + 100000L) * 7919L + (j + 100000L) * 104729L;
                // 全都市で共通の88m街路格子を使うことで、隣接・重複する大都市圏でも建物が道路へ被らない
                double cellX = (i + 0.5) * CityCell;
                double cellZ = (j + 0.5) * CityCell;
                double dCell = Math.Sqrt((cellX - place.X) * (cellX - place.X) + (cellZ - place.Z) * (cellZ - place.Z));
                if (dCell > radius + CityCell * 0.5) continue;
                double selfNorm = dCell / radius;
                bool ownedByOther = false;
                foreach (var (op, opOrder) in overlapPlaces)
                {
                    double od = Math.Sqrt((cellX - op.X) * (cellX - op.X) + (cellZ - op.Z) * (cellZ - op.Z));
                    if (od <= op.Radius + CityCell * 0.5)
                    {
                        double oNorm = od / op.Radius;
                        if (oNorm < selfNorm - 1e-6 || (Math.Abs(oNorm - selfNorm) <= 1e-6 && opOrder < selfOrder))
                        {
                            ownedByOther = true;
                            break;
                        }
                    }
                }
                if (ownedByOther) continue;

                double jitterX = (Scene.Hash(id) - 0.5) * 0.11;
                double jitterZ = (Scene.Hash(id + 1) - 0.5) * 0.11;
                double x = cellX + jitterX * CityCell;
                double z = cellZ + jitterZ * CityCell;
                double d = Math.Sqrt((x - place.X) * (x - place.X) + (z - place.Z) * (z - place.Z));
                if (d > radius || Scene.Hash(id + 2) > 0.78 - d / radius * 0.38) continue;

                float w = 13 + Scene.Hash(id + 5) * 13;
                float dep = 13 + Scene.Hash(id + 6) * 13;
                double halfDiag = Math.Sqrt(w * w + dep * dep) * 0.5;

                // 四隅と中心とも陸地・平坦地（水際の斜面には建てない）であること
                if (!IsLand(x, z) || !IsLand(x - w * 0.5, z - dep * 0.5) || !IsLand(x + w * 0.5, z + dep * 0.5)
                    || !IsLand(x - w * 0.5, z + dep * 0.5) || !IsLand(x + w * 0.5, z - dep * 0.5)) continue;
                if (BaseGroundY(x, z) < -0.02f || TerrainHeight(x, z) > 3.5f) continue;
                // 高速道路・路肩・空港滑走路から建物の対角線＋余裕分（15m）以上離す
                double minRoadClearance = halfDiag + 15.0;
                if (AirportDistance(x, z) < minRoadClearance + 25.0) continue;
                if (roadsHere.Any(s => SegDistance(s, x, z, out _) < minRoadClearance)) continue;
                // 交差点広場からも確実に離す
                if (jctsHere.Any(jc => Math.Sqrt((x - jc.X) * (x - jc.X) + (z - jc.Z) * (z - jc.Z)) < jc.Radius + halfDiag + 10.0)) continue;
                // 名所の敷地内にも建てない
                bool onSpot = false;
                foreach (var (sp, spos) in SpotPos)
                {
                    if (TerrainSpots.Contains(sp)) continue;
                    double sd = Math.Sqrt((x - spos.X) * (x - spos.X) + (z - spos.Z) * (z - spos.Z));
                    if (sd < CollectRadius(sp.Type) * 0.45 + halfDiag) { onSpot = true; break; }
                }
                if (onSpot) continue;

                float near = (float)(1 - d / radius);
                float hRand = Scene.Hash(id + 3);
                float h = 8 + near * near * maxH * hRand + Scene.Hash(id + 4) * 10;
                // 郊外や中小都市の周囲では住宅街らしい低層（6.5m〜12m）の比率を上げる
                bool outerZone = place.Tier >= 2 ? near < 0.52f : near < 0.28f;
                if (outerZone && Scene.Hash(id + 8) < 0.68f)
                    h = 6.5f + Scene.Hash(id + 4) * 5.2f;

                float styleRoll = Scene.Hash(id + 9);
                BuildingKind kind =
                    h >= 54f ? BuildingKind.Skyscraper
                    : h >= 22f ? (styleRoll < (0.35f + near * 0.45f) ? BuildingKind.Commercial : BuildingKind.Apartment)
                    : h >= 12.5f ? (styleRoll < 0.56f ? BuildingKind.Apartment : BuildingKind.Commercial)
                    : (outerZone && w > 18f && dep > 18f && styleRoll < 0.28f) ? BuildingKind.Warehouse
                    : (near > 0.44f || styleRoll < 0.24f) ? BuildingKind.ShopLow
                    : BuildingKind.House;

                if (kind == BuildingKind.House)
                {
                    // 一軒家は区画より一回りコンパクトにして住宅らしい縦横比にする
                    w = Math.Min(w, 13.8f);
                    dep = Math.Min(dep, 13.8f);
                }
                else if (kind == BuildingKind.ShopLow)
                {
                    h = Math.Clamp(h, 6.0f, 10.8f);
                    w = Math.Min(w, 22.0f);
                    dep = Math.Min(dep, 22.0f);
                }
                else if (kind == BuildingKind.Warehouse)
                {
                    h = Math.Clamp(h, 7.2f, 12.2f);
                }

                // 四隅・中心の地盤高から建物の基準高さを決め、斜め地でも埋まり・浮きを防ぐ
                float y00 = BaseGroundY(x - w * 0.45, z - dep * 0.45);
                float y10 = BaseGroundY(x + w * 0.45, z - dep * 0.45);
                float y01 = BaseGroundY(x - w * 0.45, z + dep * 0.45);
                float y11 = BaseGroundY(x + w * 0.45, z + dep * 0.45);
                float baseY = Math.Max(0f, Math.Max(BaseGroundY(x, z), Math.Min(Math.Min(y00, y10), Math.Min(y01, y11)) + 0.15f));

                // 最寄り街路（88m格子）へ向く正面方向（0:+X, 1:-X, 2:+Z, 3:-Z）
                byte xFace = (i & 1) == 0 ? (byte)1 : (byte)0;
                byte zFace = (j & 1) == 0 ? (byte)3 : (byte)2;
                byte frontDir = Scene.Hash(id + 10) < 0.5f ? xFace : zFace;

                list.Add(new Block
                {
                    X = x, Z = z, H = h, BaseY = baseY,
                    W = w, D = dep,
                    Tone = (int)(Scene.Hash(id + 7) * 80),
                    Seed = (int)(id & 0x7FFFFFFF),
                    Kind = kind,
                    Style = (byte)(Scene.Hash(id + 11) * 12),
                    FrontDir = frontDir,
                });
            }
        }
        place.Blocks = list;
        return list;
    }

    /// <summary>点（半径 radius の円）が建物にめり込んでいたら、その建物を返す。</summary>
    public Block? HitBlock(double x, double z, float y, float radius)
    {
        foreach (var place in Places)
        {
            double lim = place.Radius + 60;
            if (Math.Abs(x - place.X) > lim || Math.Abs(z - place.Z) > lim) continue;
            foreach (var b in Blocks(place))
            {
                if (b.Destroyed || y > b.TopY) continue;
                if (Math.Abs(x - b.X) < b.W / 2 + radius && Math.Abs(z - b.Z) < b.D / 2 + radius) return b;
            }
        }
        return null;
    }

    /// <summary>屋根の上に乗れるように、その場所の建物の高さを返す（なければ 0）。</summary>
    public float RoofY(double x, double z)
    {
        foreach (var place in Places)
        {
            double lim = place.Radius + 60;
            if (Math.Abs(x - place.X) > lim || Math.Abs(z - place.Z) > lim) continue;
            foreach (var b in Blocks(place))
                if (!b.Destroyed && Math.Abs(x - b.X) < b.W / 2 && Math.Abs(z - b.Z) < b.D / 2) return b.TopY;
        }
        return 0;
    }
}
