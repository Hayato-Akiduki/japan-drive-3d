using System.Numerics;
using Raylib_cs;
using static JapanDrive.Draw;
using PointF = System.Drawing.PointF;

namespace JapanDrive;

/// <summary>フリーモードの自由走行で走る他の車（高速道路の上を走る）。</summary>
public sealed class FreeCar
{
    public int Seg;
    public double T;
    public int Dir;
    public float Lane, Speed, CurSpeed, Dist;
    public Color Color;
    public VehicleKind Kind;
    public double X, Z;
    public float Heading;
    public bool OnStreet;
    public long StreetKx, StreetKz;
    public int StreetDx, StreetDz;
    public double StreetFrac;
    public bool Flying;
    public float Y, Vy, Vx, Vz, Roll, Spin, FlyTime;
}

/// <summary>市街地の建物の種類。</summary>
public enum BuildingKind : byte { House, ShopLow, Apartment, Commercial, Skyscraper, Warehouse }

/// <summary>町の建物（ぶつかる・壊せる）。</summary>
public sealed class Block
{
    public double X, Z;
    public float W, D, H, BaseY;
    public float TopY => BaseY + H;
    public int Tone, Seed;
    public BuildingKind Kind;
    public byte Style, FrontDir; // FrontDir: 0:+X, 1:-X, 2:+Z, 3:-Z
    public bool Destroyed;
}

/// <summary>建物が建つ場所（高速道路の都市と、地図にない町）。</summary>
public sealed class Place
{
    public required string Name;
    public double X, Z;
    public float Radius;
    public int Tier;
    public List<Block>? Blocks;
}

/// <summary>
/// フリーモードの世界：日本地図をそのまま3Dにしたオープンワールド。
/// 座標はメートル（X が東、Z が北）。地図の1度を <see cref="M"/> メートルに縮めている（実際の約15分の1）。
/// 山は実際の位置と標高（高さは実際の 0.12 倍）で地形になっていて、登ったりぶつかったりできる。
/// 描画はプレイヤー位置を原点にする（遠くまで走っても精度が落ちない）。
/// </summary>
public sealed partial class FreeWorld : IDisposable
{
    public const double M = 7500;
    public const float VScale = 0.12f;         // 実際の標高 → ゲームの高さ
    public const float SeaY = -1.2f;           // 海底・川底の高さ
    public const float WaterY = -0.45f;        // 水面（海・川・湖）の高さ
    public const float RoadY = 0.18f;          // 道路面の高さ（地面とのZファイティング・草のめり込みを防ぐ）
    private const double G = 25;               // 地面のマス目
    private static readonly double Cos36 = Math.Cos(36 * Math.PI / 180);

    private readonly Scene scene;
    private readonly Random rng = new();
    public double PX, PZ;
    private Vector3 cam;

    /// <summary>描画範囲（m）。高く飛ぶほど広くなる。</summary>
    public double ViewRadius = 1000;
    public float Altitude;

    private sealed class Seg
    {
        public required double Ax, Az, Bx, Bz;
        public required Road Road;
        public required double Len, Dx, Dz;
        public double TrimA = 0, TrimB = 0;
        public int JctA = -1, JctB = -1;
        public int NextSegA = -1, NextSegB = -1;
    }

    private sealed class CurveJoint
    {
        public required double X, Z;
        public required int SegA, SegB;
        public required Road Road;
    }

    private sealed class JunctionArm
    {
        public required int SegIndex;
        public required bool IsA;
        public required double Angle;
        public required double OutDx, OutDz;
        public double Trim;
    }

    private sealed class Junction
    {
        public required City City;
        public required double X, Z;
        public required float Radius;
        public required List<JunctionArm> Arms;
    }

    private readonly record struct Peak(string Name, double X, double Z, float H, float R, float Elev);
    public readonly record struct AirportInfo(string Name, double X, double Z, float Heading, double Dx, double Dz);
    private readonly record struct RoofTri(Vector3 P0, Vector3 P1, Vector3 P2, Color C0, Color C1, Color C2);
    private readonly record struct RoofBeacon(double X, float Y, double Z, float Dist, bool Phase);
    private readonly record struct RoofSpire(double X, float Y0, float Y1, double Z, float Dist);

    private readonly struct RiverSample
    {
        public readonly double X, Z;
        public readonly double Tx, Tz;
        public readonly double Nx, Nz;
        public readonly float S;
        public readonly float HalfW;
        public readonly float LeftBank;
        public readonly float RightBank;
        public readonly float FlowFade;
        public readonly float Urban;
        public readonly float LeftRoad;
        public readonly float RightRoad;
        public readonly float LeftGround;
        public readonly float RightGround;
        public readonly bool LeftCityGrid;
        public readonly bool RightCityGrid;

        public RiverSample(
            double x, double z, double tx, double tz, double nx, double nz, float s, float halfW,
            float leftBank, float rightBank, float flowFade, float urban,
            float leftRoad, float rightRoad, float leftGround, float rightGround,
            bool leftCityGrid, bool rightCityGrid)
        {
            X = x; Z = z; Tx = tx; Tz = tz; Nx = nx; Nz = nz; S = s; HalfW = halfW;
            LeftBank = leftBank; RightBank = rightBank; FlowFade = flowFade; Urban = urban;
            LeftRoad = leftRoad; RightRoad = rightRoad; LeftGround = leftGround; RightGround = rightGround;
            LeftCityGrid = leftCityGrid; RightCityGrid = rightCityGrid;
        }
    }

    private sealed class RiverRibbon
    {
        public required string Name;
        public required int Rank;
        public required uint Seed;
        public required RiverSample[] Samples;
        public required double MinX, MaxX, MinZ, MaxZ;
        public required float TotalLength;
        public required float MaxHalfW;
    }

    private readonly record struct BakedQuad(
        double X0, float Y0, double Z0,
        double X1, float Y1, double Z1,
        double X2, float Y2, double Z2,
        double X3, float Y3, double Z3,
        Color Col, bool Lit);

    private readonly record struct BakedTri(
        double X0, float Y0, double Z0,
        double X1, float Y1, double Z1,
        double X2, float Y2, double Z2,
        Color Col, bool Lit);

    private readonly record struct BakedBeacon(double X, float Y, double Z, bool Phase);
    private readonly record struct BakedSpire(double X, float Y0, float Y1, double Z);

    private readonly record struct StreetPropNode(
        double X, double Z, long Kx, long Kz,
        bool HasN, bool HasS, bool HasE, bool HasW, bool MajorCross);

    public readonly record struct PlaqueLabel(Vector3 Pos, string Text, Vector3 OutNormal, float Scale, float Dist);
    public readonly record struct BlueSignLabel(Vector3 Pos, string TopText, string BottomText, Vector3 OutNormal, float Dist);

    private sealed class StreetChunk
    {
        public double OriginX, OriginZ;
        public long Kx0, Kz0;
        public bool HasStreets;
        public bool[,] HGrid = new bool[0, 0];
        public bool[,] VGrid = new bool[0, 0];
        public StreetPropNode[] Props = Array.Empty<StreetPropNode>();
        public List<BakedQuad>? PendingQuads;
        public Mesh[]? Meshes;
    }

    private sealed class CityChunk
    {
        public double OriginX, OriginZ;
        public readonly List<Block> Blocks = new();
        public readonly Mesh[]?[] LodMeshes = new Mesh[]?[4];
        public readonly BakedBeacon[]?[] LodBeacons = new BakedBeacon[]?[4];
        public readonly BakedSpire[]?[] LodSpires = new BakedSpire[]?[4];
        public bool BuiltNight;
        public int BuiltDestroyedCount = -1;
    }

    private readonly record struct GroundGridVert(double Wx, double Wz, float H, Color Col);

    private const double RoadBucketSize = 2000.0;
    private const double RoadBucketPad = 1350.0;
    private const double ChunkWorldSize = 4 * CityCell * 2; // 352m

    private readonly List<Seg> segs = new();
    private readonly List<CurveJoint> curves = new();
    private readonly List<Junction> junctions = new();
    private readonly Dictionary<(int, int), List<int>> roadSegBuckets = new();
    private readonly Dictionary<(int, int), List<int>> roadJctBuckets = new();
    private readonly List<Peak> peaks = new();
    private readonly List<AirportInfo> airports = new();
    private readonly List<RoofTri> roofTris = new(512);
    private readonly List<RoofBeacon> roofBeacons = new(128);
    private readonly List<RoofSpire> roofSpires = new(128);
    public List<PlaqueLabel> IntersectionPlaques { get; } = new(32);
    public List<BlueSignLabel> BlueSignLabels { get; } = new(32);
    private int evictFrameCounter;
    private readonly List<RiverRibbon> rivers = new();
    private readonly Dictionary<(long, long), StreetChunk> streetChunks = new();
    private readonly Dictionary<(long, long), bool> streetNodeClearCache = new();
    private readonly Dictionary<(long, long, bool), bool> streetEdgeRawCache = new();
    private readonly Dictionary<(long, long), CityChunk> cityChunks = new();
    private readonly HashSet<Place> indexedCityPlaces = new();
    private Shader chunkShader;
    private Material chunkMat;
    private bool chunkShaderReady;
    private int locChunkOffset, locCamPos, locLight, locFogColor, locFogStart, locFogSpan;
    private readonly List<BakedQuad> bakeQuads = new(256);
    private readonly List<BakedTri> bakeTris = new(32);
    private readonly List<BakedBeacon> bakeBeacons = new(8);
    private readonly List<BakedSpire> bakeSpires = new(4);
    private readonly (double X, float Y, double Z, Color Col, bool Lit)[] qvBuf = new (double, float, double, Color, bool)[4];
    private int qvCount;
    private bool bakingBlock;
    private int cachedGroundLvl = -1, cachedGroundN = -1;
    private long cachedGroundCx, cachedGroundCz;
    private GroundGridVert[] cachedGroundVerts = Array.Empty<GroundGridVert>();
    private float[] cachedGroundH = Array.Empty<float>();
    private List<int> nearSegs = new();
    private readonly Dictionary<(long, long, int), float> heightCache = new();
    private float drawTime;

    public void Dispose()
    {
        foreach (var sc in streetChunks.Values)
        {
            if (sc.Meshes != null)
                foreach (var m in sc.Meshes)
                    Raylib.UnloadMesh(m);
            sc.Meshes = null;
            sc.PendingQuads = null;
        }
        streetChunks.Clear();

        foreach (var cc in cityChunks.Values)
        {
            for (int li = 0; li < 4; li++)
            {
                var ms = cc.LodMeshes[li];
                if (ms != null)
                    foreach (var m in ms)
                        Raylib.UnloadMesh(m);
                cc.LodMeshes[li] = null;
            }
        }
        cityChunks.Clear();

        if (chunkShaderReady)
        {
            Raylib.UnloadShader(chunkShader);
            chunkShaderReady = false;
        }
    }

    private void EvictFarChunkMeshes()
    {
        if (++evictFrameCounter < 90 && streetChunks.Count <= 140 && cityChunks.Count <= 140) return;
        evictFrameCounter = 0;
        double evictDist = Math.Max(2200.0, ViewRadius + 1000.0);
        double evictD2 = evictDist * evictDist;

        if (streetChunks.Count > 100)
        {
            var stale = new List<(long, long)>();
            foreach (var (key, sc) in streetChunks)
            {
                double dx = sc.OriginX - PX, dz = sc.OriginZ - PZ;
                if (dx * dx + dz * dz > evictD2)
                    stale.Add(key);
            }
            foreach (var key in stale)
            {
                var sc = streetChunks[key];
                if (sc.Meshes != null)
                    foreach (var m in sc.Meshes)
                        Raylib.UnloadMesh(m);
                streetChunks.Remove(key);
            }
        }

        if (cityChunks.Count > 100)
        {
            foreach (var cc in cityChunks.Values)
            {
                double dx = cc.OriginX - PX, dz = cc.OriginZ - PZ;
                if (dx * dx + dz * dz <= evictD2) continue;
                for (int li = 0; li < 4; li++)
                {
                    var ms = cc.LodMeshes[li];
                    if (ms == null) continue;
                    foreach (var m in ms)
                        Raylib.UnloadMesh(m);
                    cc.LodMeshes[li] = null;
                    cc.LodBeacons[li] = null;
                    cc.LodSpires[li] = null;
                }
            }
        }

        if (streetNodeClearCache.Count > 120000) streetNodeClearCache.Clear();
        if (streetEdgeRawCache.Count > 120000) streetEdgeRawCache.Clear();
    }

    private void EnsureChunkShader()
    {
        if (chunkShaderReady) return;
        chunkShaderReady = true;
        const string vs = """
            #version 330
            in vec3 vertexPosition;
            in vec2 vertexTexCoord;
            in vec4 vertexColor;
            uniform mat4 mvp;
            uniform vec3 uChunkOffset;
            uniform vec3 uCamPos;
            uniform float uLight;
            uniform vec3 uFogColor;
            uniform float uFogStart;
            uniform float uFogSpan;
            out vec4 fragColor;
            void main()
            {
                vec3 wp = vertexPosition + uChunkOffset;
                gl_Position = mvp * vec4(wp, 1.0);
                float dist = length(wp - uCamPos);
                float f = clamp((dist - uFogStart) / uFogSpan, 0.0, 1.0);
                f = f * f * (3.0 - 2.0 * f);
                vec3 baseCol = vertexColor.rgb * mix(uLight, 1.0, vertexTexCoord.x);
                fragColor = vec4(mix(baseCol, uFogColor, f), vertexColor.a);
            }
            """;
        const string fs = """
            #version 330
            in vec4 fragColor;
            out vec4 finalColor;
            void main()
            {
                finalColor = fragColor;
            }
            """;
        chunkShader = Raylib.LoadShaderFromMemory(vs, fs);
        chunkMat = Raylib.LoadMaterialDefault();
        chunkMat.Shader = chunkShader;
        locChunkOffset = Raylib.GetShaderLocation(chunkShader, "uChunkOffset");
        locCamPos = Raylib.GetShaderLocation(chunkShader, "uCamPos");
        locLight = Raylib.GetShaderLocation(chunkShader, "uLight");
        locFogColor = Raylib.GetShaderLocation(chunkShader, "uFogColor");
        locFogStart = Raylib.GetShaderLocation(chunkShader, "uFogStart");
        locFogSpan = Raylib.GetShaderLocation(chunkShader, "uFogSpan");
    }

    private void BeginChunkShaderPass()
    {
        EnsureChunkShader();
        float k = scene.FogScale;
        float fogStart = 80f * k;
        float fogSpan = Math.Max(1f, (Scene.ViewAhead - 80f) * k);
        Color fog = scene.FogColor;
        var fogVec = new Vector3(fog.R / 255f, fog.G / 255f, fog.B / 255f);
        Raylib.SetShaderValue(chunkShader, locCamPos, cam, ShaderUniformDataType.Vec3);
        Raylib.SetShaderValue(chunkShader, locLight, scene.LightLevel, ShaderUniformDataType.Float);
        Raylib.SetShaderValue(chunkShader, locFogColor, fogVec, ShaderUniformDataType.Vec3);
        Raylib.SetShaderValue(chunkShader, locFogStart, fogStart, ShaderUniformDataType.Float);
        Raylib.SetShaderValue(chunkShader, locFogSpan, fogSpan, ShaderUniformDataType.Float);
    }

    private void DrawChunkMeshes(double originX, double originZ, Mesh[] meshes)
    {
        if (meshes.Length == 0) return;
        var offset = new Vector3((float)(-(originX - PX)), 0f, (float)(originZ - PZ));
        Raylib.SetShaderValue(chunkShader, locChunkOffset, offset, ShaderUniformDataType.Vec3);
        for (int i = 0; i < meshes.Length; i++)
            Raylib.DrawMesh(meshes[i], chunkMat, Matrix4x4.Identity);
    }

    private static Mesh[] BuildChunkMeshes(double originX, double originZ, List<BakedQuad> quads, List<BakedTri> tris)
    {
        if (quads.Count == 0 && tris.Count == 0) return Array.Empty<Mesh>();
        const int maxVertsPerMesh = 60000;
        var list = new List<Mesh>(2);
        int qi = 0, ti = 0;
        while (qi < quads.Count || ti < tris.Count)
        {
            int qStart = qi, tStart = ti;
            int verts = 0, triCount = 0;
            while (qi < quads.Count && verts + 4 <= maxVertsPerMesh)
            {
                verts += 4;
                triCount += 2;
                qi++;
            }
            while (ti < tris.Count && verts + 3 <= maxVertsPerMesh)
            {
                verts += 3;
                triCount += 1;
                ti++;
            }

            var mesh = new Mesh(verts, triCount);
            mesh.AllocVertices();
            mesh.AllocTexCoords();
            mesh.AllocColors();
            mesh.AllocIndices();
            var mv = mesh.VerticesAs<Vector3>();
            var mu = mesh.TexCoordsAs<Vector2>();
            var mc = mesh.ColorsAs<Color>();
            var mi = mesh.IndicesAs<ushort>();

            int vo = 0, io = 0;
            for (int k = qStart; k < qi; k++)
            {
                var q = quads[k];
                mv[vo + 0] = new Vector3((float)(-(q.X0 - originX)), q.Y0, (float)(q.Z0 - originZ));
                mv[vo + 1] = new Vector3((float)(-(q.X1 - originX)), q.Y1, (float)(q.Z1 - originZ));
                mv[vo + 2] = new Vector3((float)(-(q.X2 - originX)), q.Y2, (float)(q.Z2 - originZ));
                mv[vo + 3] = new Vector3((float)(-(q.X3 - originX)), q.Y3, (float)(q.Z3 - originZ));
                var uv = new Vector2(q.Lit ? 1f : 0f, 0f);
                mu[vo + 0] = uv; mu[vo + 1] = uv; mu[vo + 2] = uv; mu[vo + 3] = uv;
                mc[vo + 0] = q.Col; mc[vo + 1] = q.Col; mc[vo + 2] = q.Col; mc[vo + 3] = q.Col;
                ushort b = (ushort)vo;
                mi[io++] = b; mi[io++] = (ushort)(b + 1); mi[io++] = (ushort)(b + 2);
                mi[io++] = b; mi[io++] = (ushort)(b + 2); mi[io++] = (ushort)(b + 3);
                vo += 4;
            }
            for (int k = tStart; k < ti; k++)
            {
                var t = tris[k];
                mv[vo + 0] = new Vector3((float)(-(t.X0 - originX)), t.Y0, (float)(t.Z0 - originZ));
                mv[vo + 1] = new Vector3((float)(-(t.X1 - originX)), t.Y1, (float)(t.Z1 - originZ));
                mv[vo + 2] = new Vector3((float)(-(t.X2 - originX)), t.Y2, (float)(t.Z2 - originZ));
                var uv = new Vector2(t.Lit ? 1f : 0f, 0f);
                mu[vo + 0] = uv; mu[vo + 1] = uv; mu[vo + 2] = uv;
                mc[vo + 0] = t.Col; mc[vo + 1] = t.Col; mc[vo + 2] = t.Col;
                ushort b = (ushort)vo;
                mi[io++] = b; mi[io++] = (ushort)(b + 1); mi[io++] = (ushort)(b + 2);
                vo += 3;
            }

            Raylib.UploadMesh(ref mesh, false);
            list.Add(mesh);
        }
        return list.ToArray();
    }

    public List<Place> Places { get; } = new();
    public Dictionary<Spot, (double X, double Z)> SpotPos { get; } = new();
    public HashSet<Spot> TerrainSpots { get; } = new();   // 地形そのものが名所（模型は置かない）
    public HashSet<Spot> SmokeSpots { get; } = new();     // 噴煙だけ出す
    public List<FreeCar> Cars { get; } = new();
    public IReadOnlyList<(string Name, double X, double Z, float Elev)> PeakList =>
        peaks.Select(p => (p.Name, p.X, p.Z, p.Elev)).ToList();
    public IReadOnlyList<AirportInfo> Airports => airports;

    public FreeWorld(Scene scene)
    {
        this.scene = scene;
        var citySegArms = MapData.Cities.ToDictionary(c => c, _ => new List<(int SegIdx, bool IsA)>());
        foreach (var r in MapData.Roads)
        {
            if (r.Type == RoadType.Ferry) continue;
            var pts = r.Points;
            int firstSeg = segs.Count;
            int count = pts.Length - 1;
            for (int k = 0; k < count; k++)
            {
                var (ax, az) = FromLatLon(pts[k].Lat, pts[k].Lon);
                var (bx, bz) = FromLatLon(pts[k + 1].Lat, pts[k + 1].Lon);
                double len = Math.Max(1, Math.Sqrt((bx - ax) * (bx - ax) + (bz - az) * (bz - az)));
                int si = segs.Count;
                segs.Add(new Seg
                {
                    Ax = ax, Az = az, Bx = bx, Bz = bz, Road = r,
                    Len = len, Dx = (bx - ax) / len, Dz = (bz - az) / len,
                    NextSegA = k > 0 ? si - 1 : -1,
                    NextSegB = k + 1 < count ? si + 1 : -1,
                });
                if (k == 0) citySegArms[r.A].Add((si, true));
                if (k == count - 1) citySegArms[r.B].Add((si, false));
                if (k > 0)
                    curves.Add(new CurveJoint { X = ax, Z = az, SegA = si - 1, SegB = si, Road = r });
            }
        }
        BuildJunctions(citySegArms);

        foreach (var (name, lat, lon, elev) in GeoFeatures.Peaks)
        {
            var (x, z) = FromLatLon(lat, lon);
            float rKm = 5 + elev / 300f;
            peaks.Add(new Peak(name, x, z, elev * VScale, (float)(rKm * M / 111.0), elev));
        }
        foreach (var (name, lat, lon, hdg) in GeoFeatures.Airports)
        {
            var (ax, az) = FromLatLon(lat, lon);
            double rad = hdg * Math.PI / 180.0;
            double dx = Math.Sin(rad), dz = Math.Cos(rad);
            // 道路から少し離した平坦な位置に滑走路を配置する
            for (int k = 0; k < 12 && RoadDistance(ax, az) < 85; k++)
            {
                ax += dz * 55;
                az -= dx * 55;
            }
            airports.Add(new AirportInfo(name, ax, az, hdg, dx, dz));
        }
        foreach (var c in MapData.Cities)
        {
            var (x, z) = CityPos(c);
            int tier = c.Name is "東京" or "大阪" or "横浜" or "名古屋" or "ソウル" or "台北" or "北京" or "上海" or "香港" or "マニラ" ? 0
                : c.IsGoal || c.Name is "釜山" or "仁川" or "大邱" or "平壌" or "瀋陽" or "大連" or "青島" or "福州" or "アモイ" or "ウラジオストク" or "ハバロフスク" or "台中" or "高雄" or "台南" or "豊原" ? 1 : 2;
            Places.Add(new Place { Name = c.Name, X = x, Z = z, Tier = tier, Radius = TierRadius(tier) });
        }
        foreach (var (name, lat, lon, tier) in GeoFeatures.Towns)
        {
            if (MapData.Cities.Any(c => c.Name == name)) continue;
            var (x, z) = FromLatLon(lat, lon);
            Places.Add(new Place { Name = name, X = x, Z = z, Tier = tier, Radius = TierRadius(tier) });
        }
        _ = LandRaster.Land(0, 0);   // 地図を先に作っておく
        BuildRoadSpatialIndex();
        BuildRivers();
        PlaceSpots();
    }

    private void BuildRoadSpatialIndex()
    {
        roadSegBuckets.Clear();
        roadJctBuckets.Clear();
        static int BucketCoord(double v) => (int)Math.Floor(v / RoadBucketSize);
        for (int si = 0; si < segs.Count; si++)
        {
            var s = segs[si];
            int bx0 = BucketCoord(Math.Min(s.Ax, s.Bx) - RoadBucketPad);
            int bx1 = BucketCoord(Math.Max(s.Ax, s.Bx) + RoadBucketPad);
            int bz0 = BucketCoord(Math.Min(s.Az, s.Bz) - RoadBucketPad);
            int bz1 = BucketCoord(Math.Max(s.Az, s.Bz) + RoadBucketPad);
            for (int bx = bx0; bx <= bx1; bx++)
            {
                for (int bz = bz0; bz <= bz1; bz++)
                {
                    var key = (bx, bz);
                    if (!roadSegBuckets.TryGetValue(key, out var list))
                        roadSegBuckets[key] = list = new List<int>(4);
                    list.Add(si);
                }
            }
        }
        for (int ji = 0; ji < junctions.Count; ji++)
        {
            var j = junctions[ji];
            double r = j.Radius + RoadBucketPad;
            int bx0 = BucketCoord(j.X - r), bx1 = BucketCoord(j.X + r);
            int bz0 = BucketCoord(j.Z - r), bz1 = BucketCoord(j.Z + r);
            for (int bx = bx0; bx <= bx1; bx++)
            {
                for (int bz = bz0; bz <= bz1; bz++)
                {
                    var key = (bx, bz);
                    if (!roadJctBuckets.TryGetValue(key, out var list))
                        roadJctBuckets[key] = list = new List<int>(2);
                    list.Add(ji);
                }
            }
        }
    }

    private void BuildJunctions(Dictionary<City, List<(int SegIdx, bool IsA)>> citySegArms)
    {
        foreach (var c in MapData.Cities)
        {
            var rawArms = citySegArms[c];
            if (rawArms.Count == 0) continue;
            var arms = new List<JunctionArm>(rawArms.Count);
            foreach (var (si, isA) in rawArms)
            {
                var s = segs[si];
                double odx = isA ? s.Dx : -s.Dx;
                double odz = isA ? s.Dz : -s.Dz;
                arms.Add(new JunctionArm { SegIndex = si, IsA = isA, OutDx = odx, OutDz = odz, Angle = Math.Atan2(odx, odz) });
            }
            arms.Sort((a, b) => a.Angle.CompareTo(b.Angle));

            float radius = arms.Count switch { 1 => 15f, 2 => 18f, 3 => 21f, 4 => 23f, _ => 26f };
            var (cx, cz) = CityPos(c);
            int ji = junctions.Count;

            for (int k = 0; k < arms.Count; k++)
            {
                var arm = arms[k];
                double trim = radius + 1.5;
                if (arms.Count >= 2)
                {
                    var prev = arms[(k - 1 + arms.Count) % arms.Count];
                    var next = arms[(k + 1) % arms.Count];
                    double dPrev = AngleDiff(arm.Angle, prev.Angle);
                    double dNext = AngleDiff(next.Angle, arm.Angle);
                    double minAng = Math.Min(dPrev, dNext);
                    if (minAng < 2.2)
                    {
                        // 鋭角で交わる道路同士の路肩（10.2m）まで完全に離れる距離を計算する
                        double overlap = 10.4 / Math.Tan(Math.Max(0.22, minAng * 0.5));
                        trim = Math.Max(trim, overlap + 1.5);
                    }
                }
                var seg = segs[arm.SegIndex];
                arm.Trim = Math.Min(trim, Math.Min(90.0, seg.Len * 0.35));
                if (arm.IsA) { seg.TrimA = arm.Trim; seg.JctA = ji; }
                else { seg.TrimB = arm.Trim; seg.JctB = ji; }
            }

            junctions.Add(new Junction { City = c, X = cx, Z = cz, Radius = radius, Arms = arms });
        }
    }

    private static double AngleDiff(double a, double b)
    {
        double d = (a - b) % (Math.PI * 2);
        if (d < 0) d += Math.PI * 2;
        return d > Math.PI ? Math.PI * 2 - d : d;
    }

    private static float TierRadius(int tier) => tier switch { 0 => 1150, 1 => 800, 2 => 520, _ => 330 };
}
