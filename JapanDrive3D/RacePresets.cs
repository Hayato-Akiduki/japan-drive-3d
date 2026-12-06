using JapanDrive.Multiplayer;

namespace JapanDrive;

internal static class RacePresets
{
    internal static readonly (string Name, RaceCourse? Course)[] All =
    [
        ("東京湾一周", RoadCourse("東京", "横浜", "木更津", "千葉", "東京")),
        ("信州スプリント", RoadCourse("甲府", "岡谷", "松本", "長野")),
        ("アルプス越え", RoadCourse("チューリッヒ", "ミラノ")),
        ("パリ〜リヨン往復", RoadCourse("パリ", "リヨン", "パリ")),
        ("豪州東海岸", RoadCourse("シドニー", "キャンベラ", "メルボルン")),
        ("西海岸ハイウェイ", RoadCourse("サンフランシスコ", "サクラメント", "ロサンゼルス", "ラスベガス")),
        ("月面ラリー", null),
    ];

    private static RaceCourse RoadCourse(params string[] cities)
    {
        var points = new List<CoursePoint>();
        for (int i = 1; i < cities.Length; i++)
        {
            string from = cities[i - 1], to = cities[i];
            var road = MapData.Roads.First(r => (r.A.Name == from && r.B.Name == to) ||
                                                (r.B.Name == from && r.A.Name == to));
            var path = road.A.Name == from ? road.Points.AsEnumerable() : road.Points.Reverse();
            foreach (var p in path.Skip(i == 1 ? 0 : 1))
            {
                var (x, z) = FreeWorld.FromLatLon(p.Lat, p.Lon);
                points.Add(new CoursePoint(x, z));
            }
        }
        return new RaceCourse(false, points.ToArray());
    }
}
