using System.Net;
using System.Net.Sockets;
using System.Numerics;
using JapanDrive.Multiplayer;
using Raylib_cs;
using static JapanDrive.Draw;

namespace JapanDrive;

public sealed partial class App
{
    private bool roomMenu;
    private bool roomGuideOpen;
    private bool roomEditName;
    private string playerName = "";
    private int playerColorIndex;
    private RoomMode selectedRoomMode;
    private int selectedRacePreset;
    private int selectedRoomArena;
    private RoomMode roomMode;
    private int roomArena;
    private RaceCourse? roomCourse;
    private int roomRevision;
    private RoomConfig? pendingRoomConfig;
    private bool roomConfigInFlight;
    private RoundSnapshot? roomRound;
    private bool startRoomRound;
    private int localEmoteSeq;
    private int localEmoteKind;
    private float localEmoteUntil;
    private int warpTeammateIndex;
    private readonly Dictionary<int, (int Seq, string Text, float Until)> remoteEmotes = new();
    private bool CompetitiveRoom => room != null && RoomMatch.IsCompetitive(roomMode);
    private bool IsRoomHost => room is { Ticket.Seat: 1 };
    private bool RoomLocked => roomRound?.Phase is RoundPhase.Countdown or RoundPhase.Playing;
    private bool CanEditRoom => IsRoomHost && !RoomLocked;
    private string joinCode = "";
    private string roomMessage = "";
    private Task<IRoomConnection>? openingRoom;
    private IRoomConnection? room;
    private Task<RoomSnapshot>? exchangingRoom;
    private float nextRoomUpdate;
    private float copiedUntil;
    private int roomFailures;
    private RoomPlayer[] roomPlayers = [];
    private readonly Dictionary<int, RemoteVehicle> remoteVehicles = new();

    private static readonly (string Name, Color Color)[] RoomPalette =
    [
        ("水色", Rgb(100, 221, 240)),
        ("赤", Rgb(242, 92, 92)),
        ("緑", Rgb(92, 224, 130)),
        ("黄", Rgb(255, 215, 85)),
        ("紫", Rgb(190, 128, 255)),
        ("桃", Rgb(255, 138, 196)),
        ("橙", Rgb(255, 155, 65)),
        ("白", Rgb(236, 240, 248)),
    ];

    internal static Color RoomColor(int index) => RoomPalette[Math.Clamp(index, 0, RoomPalette.Length - 1)].Color;

    private static string EmoteText(int kind) => kind switch
    {
        1 => "プップー！",
        2 => "こっち来て！",
        3 => "待って！",
        4 => "ナイス！",
        5 => "レースしよう！",
        _ => "",
    };

    private string PlayerLabel(int seat)
    {
        if (room != null && seat == room.Ticket.Seat)
            return string.IsNullOrWhiteSpace(playerName) ? $"P{seat}" : playerName.Trim();
        var p = roomPlayers.FirstOrDefault(entry => entry?.Seat == seat);
        string? name = p?.Pose?.Name?.Trim();
        return string.IsNullOrWhiteSpace(name) ? $"P{seat}" : name;
    }

    private sealed record RemoteVehicle(PlayerPose From, PlayerPose Target, float ReceivedAt);

    private static Rectangle RoomPanel(int sw, int sh, float u)
    {
        float width = Math.Min(sw - 32 * u, 670 * u);
        return new Rectangle((sw - width) / 2, (sh - 460 * u) / 2, width, 460 * u);
    }

    private void OpenRoomMenu()
    {
        roomMessage = "";
        roomGuideOpen = false;
        roomEditName = false;
        roomMenu = true;
    }

    private bool HasModeSubSelector =>
        selectedRoomMode is RoomMode.Race or RoomMode.TankBattle or RoomMode.Tag or RoomMode.Dogfight;

    private int RoomControlCount => HasModeSubSelector ? 7 : 6;

    // 0: 名前欄, 1: 招待リンク欄, 2: 作成, 3: 参加, 4: 作成モード, 5: カラー選択, 6: コース/ステージ選択
    private Rectangle RoomControl(Rectangle panel, int index, float u) => index switch
    {
        0 => new(panel.X + 24 * u, panel.Y + 104 * u, (panel.Width - 60 * u) * 0.62f, 40 * u),
        5 => new(panel.X + 36 * u + (panel.Width - 60 * u) * 0.62f, panel.Y + 104 * u, (panel.Width - 60 * u) * 0.38f, 40 * u),
        1 => new(panel.X + 24 * u, panel.Y + 184 * u, panel.Width - 48 * u, 42 * u),
        4 => new(panel.X + 24 * u, panel.Y + 246 * u,
            HasModeSubSelector ? (panel.Width - 60 * u) / 2 : panel.Width - 48 * u, 42 * u),
        6 => new(panel.X + panel.Width / 2 + 6 * u, panel.Y + 246 * u, (panel.Width - 60 * u) / 2, 42 * u),
        2 => new(panel.X + 24 * u, panel.Y + 308 * u, (panel.Width - 60 * u) / 2, 48 * u),
        _ => new(panel.X + panel.Width / 2 + 6 * u, panel.Y + 308 * u, (panel.Width - 60 * u) / 2, 48 * u),
    };

    private void UpdateRoomMenu()
    {
        if (openingRoom != null) return;
        var panel = RoomPanel(Raylib.GetScreenWidth(), Raylib.GetScreenHeight(), Ui);
        var guideButton = RoomGuideButton(panel, Ui);
        if (Raylib.IsMouseButtonPressed(MouseButton.Left) && Raylib.CheckCollisionPointRec(Raylib.GetMousePosition(), guideButton))
        {
            roomGuideOpen = !roomGuideOpen;
            return;
        }
        if (roomGuideOpen)
        {
            if (Raylib.IsKeyPressed(KeyboardKey.Escape)) roomGuideOpen = false;
            return;
        }
        if (Raylib.IsKeyPressed(KeyboardKey.Escape))
        {
            SaveNow();
            roomMenu = false;
            return;
        }
        if (Raylib.IsKeyPressed(KeyboardKey.Tab)) roomEditName = !roomEditName;
        if (Raylib.IsMouseButtonPressed(MouseButton.Left))
        {
            var mouse = Raylib.GetMousePosition();
            for (int i = 0; i < RoomControlCount; i++)
            {
                if (!Raylib.CheckCollisionPointRec(mouse, RoomControl(panel, i, Ui))) continue;
                if (i == 0) roomEditName = true;
                else if (i == 1) roomEditName = false;
                else if (i == 5)
                {
                    playerColorIndex = (playerColorIndex + 1) % RoomPalette.Length;
                    Audio.Play(Audio.Select, 0.7f);
                    SaveNow();
                }
                else if (i == 4)
                {
                    selectedRoomMode = NextMode(selectedRoomMode);
                    if (selectedRoomMode == RoomMode.Dogfight && selectedRoomArena == 0) selectedRoomArena = 1;
                    Audio.Play(Audio.Select, 0.7f);
                }
                else if (i == 6)
                {
                    if (selectedRoomMode == RoomMode.Race)
                        selectedRacePreset = (selectedRacePreset + 1) % RacePresets.All.Length;
                    else
                        selectedRoomArena = NextArena(selectedRoomMode, selectedRoomArena);
                    Audio.Play(Audio.Select, 0.7f);
                }
                else ConnectRoom(join: i == 3);
                break;
            }
        }
        if (openingRoom != null) return;
        if (roomEditName)
        {
            string value = playerName;
            if (Raylib.IsKeyPressed(KeyboardKey.Backspace) && value.Length > 0) value = value[..^1];
            if ((Raylib.IsKeyDown(KeyboardKey.LeftControl) || Raylib.IsKeyDown(KeyboardKey.RightControl)) &&
                Raylib.IsKeyPressed(KeyboardKey.V))
            {
                string clipboard = (Raylib.GetClipboardText_() ?? "").Trim();
                value = new string(clipboard.Where(c => !char.IsControl(c)).Take(RoomProtocol.MaxNameLength).ToArray());
            }
            for (int key = Raylib.GetCharPressed(); key > 0; key = Raylib.GetCharPressed())
            {
                if (value.Length >= RoomProtocol.MaxNameLength || key < 32) continue;
                value += (char)key;
            }
            playerName = value;
        }
        else
        {
            string value = joinCode;
            const int maxLength = 240;
            if (Raylib.IsKeyPressed(KeyboardKey.Backspace) && value.Length > 0) value = value[..^1];
            if ((Raylib.IsKeyDown(KeyboardKey.LeftControl) || Raylib.IsKeyDown(KeyboardKey.RightControl)) &&
                Raylib.IsKeyPressed(KeyboardKey.V))
            {
                string clipboard = (Raylib.GetClipboardText_() ?? "").Trim();
                value = new string(clipboard.Where(c => c is >= '!' and <= '~').Take(maxLength).ToArray());
            }
            for (int key = Raylib.GetCharPressed(); key > 0; key = Raylib.GetCharPressed())
            {
                if (value.Length >= maxLength || key is < '!' or > '~') continue;
                value += (char)key;
            }
            joinCode = value;
        }
        if (Raylib.IsKeyPressed(KeyboardKey.Enter) || Raylib.IsKeyPressed(KeyboardKey.KpEnter))
            ConnectRoom(join: joinCode.Length > 0);
    }

    private void ConnectRoom(bool join)
    {
        SaveNow();
        string input = joinCode.Trim();
        if (join && !DirectRoom.TryInvite(input, out _))
        {
            roomMessage = "開催者が F7 でコピーした Tailscale 招待リンクを貼り付けてください。";
            return;
        }
        roomMessage = join ? "ホストに接続中…" : "ルームを作成中…";
        openingRoom = join ? DirectRoom.JoinAsync(input) : DirectRoom.HostAsync(selectedRoomMode);
    }

    private void UpdateMultiplayer()
    {
        if (openingRoom is { IsCompleted: true } opening)
        {
            openingRoom = null;
            try
            {
                room = opening.GetAwaiter().GetResult();
                roomMenu = false;
                roomMessage = "";
                roomMode = room.Ticket.Mode;
                roomArena = roomMode == RoomMode.Dogfight && selectedRoomArena == 0 ? 1 : selectedRoomArena;
                roomCourse = null;
                roomRevision = 0;
                pendingRoomConfig = null;
                if (IsRoomHost)
                {
                    if (roomMode == RoomMode.Race)
                    {
                        roomCourse = RacePresets.All[selectedRacePreset].Course;
                        pendingRoomConfig = new RoomConfig(roomMode, roomCourse, UpdateCourse: true, Arena: roomArena);
                    }
                    else if (roomMode == RoomMode.StampHunt)
                    {
                        roomCourse = BuildStampHuntCourse();
                        pendingRoomConfig = new RoomConfig(roomMode, roomCourse, UpdateCourse: true, Arena: 0);
                    }
                    else if (roomArena != 0)
                    {
                        pendingRoomConfig = new RoomConfig(roomMode, null, UpdateCourse: false, Arena: roomArena);
                    }
                }
                roomConfigInFlight = false;
                courseEditing = false;
                courseDraft.Clear();
                remoteEmotes.Clear();
                localEmoteSeq = 0;
                localEmoteKind = 0;
                localEmoteUntil = 0;
                nextRoomUpdate = 0;
                copiedUntil = 0;
                StartGame(GameMode.Free);
                if (CompetitiveRoom) PrepareMatchArena();
            }
            catch (Exception exception) when (IsRoomError(exception))
            {
                roomMessage = exception is HttpRequestException ? exception.Message
                    : exception is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse }
                        ? "そのPCではすでにルームが開かれています。"
                        : "接続できませんでした。ホストの起動状態と接続先を確認してください。";
            }
        }

        if (room == null) return;
        if (title || !freeRoam || free == null)
        {
            LeaveMultiplayer();
            return;
        }
        if (room.Invite is { } invite && Raylib.IsKeyPressed(KeyboardKey.F7))
        {
            Raylib.SetClipboardText(invite);
            copiedUntil = time + 2.5f;
        }
        if (!settingsOpen && !stampBook && !bigMap && !courseEditing)
        {
            if (!CompetitiveRoom && Raylib.IsKeyPressed(KeyboardKey.J)) WarpToTeammate();
            if (Raylib.IsKeyPressed(KeyboardKey.L)) TriggerEmote(1);
            if (Raylib.IsKeyPressed(KeyboardKey.Y)) TriggerEmote(2);
            if (Raylib.IsKeyPressed(KeyboardKey.U)) TriggerEmote(3);
            if (Raylib.IsKeyPressed(KeyboardKey.I)) TriggerEmote(4);
            if (Raylib.IsKeyPressed(KeyboardKey.O)) TriggerEmote(5);
        }
        if (CanEditRoom && !settingsOpen && !stampBook && !courseEditing && Raylib.IsKeyPressed(KeyboardKey.F9))
            CycleRoomMode();
        if (CanEditRoom && !settingsOpen && !stampBook && !bigMap && Raylib.IsKeyPressed(KeyboardKey.F10))
        {
            bool shift = Raylib.IsKeyDown(KeyboardKey.LeftShift) || Raylib.IsKeyDown(KeyboardKey.RightShift);
            if (shift) CommitCourseDraft();
            else AddCurrentPositionToCourse();
        }
        if (CompetitiveRoom && IsRoomHost && Raylib.IsKeyPressed(KeyboardKey.F8) &&
            !RoomLocked && RoomMatch.CanStart(roomPlayers, roomMode, roomCourse, roomArena))
            startRoomRound = true;
        if (exchangingRoom is { IsCompleted: true } exchange)
        {
            exchangingRoom = null;
            bool wasConfigInFlight = roomConfigInFlight;
            roomConfigInFlight = false;
            try
            {
                var snapshot = exchange.GetAwaiter().GetResult();
                roomPlayers = snapshot.Players;
                if (pendingRoomConfig == null && (snapshot.Revision > roomRevision ||
                    (wasConfigInFlight && snapshot.Revision >= roomRevision) ||
                    (snapshot.Revision == roomRevision && (snapshot.Mode != roomMode || snapshot.Arena != roomArena || !SameCourse(snapshot.Course, roomCourse)))))
                {
                    ApplyRoomState(snapshot.Mode, snapshot.Course, snapshot.Revision, announce: !wasConfigInFlight, nextArena: snapshot.Arena);
                }
                if (CompetitiveRoom && snapshot.Match is { } match)
                {
                    if (roomRound?.Number != match.Number && match.Phase is RoundPhase.Countdown or RoundPhase.Playing)
                    {
                        courseEditing = false;
                        bigMap = false;
                        PrepareMatchArena();
                    }
                    roomRound = match;
                }
                else if (!CompetitiveRoom) roomRound = null;
                UpdateRemoteVehicles(room.Ticket.Seat);
                roomFailures = 0;
            }
            catch (Exception exception) when (IsRoomError(exception))
            {
                roomFailures++;
                if (exception is HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.Unauthorized } ||
                    roomFailures >= 3)
                {
                    LeaveMultiplayer();
                    game.AddLog("ルームとの接続が切れました。タイトルから再参加できます。");
                    return;
                }
            }
        }
        if (exchangingRoom == null && (time >= nextRoomUpdate || pendingRoomConfig != null))
        {
            nextRoomUpdate = time + 0.1f;
            var config = pendingRoomConfig;
            pendingRoomConfig = null;
            roomConfigInFlight = config != null;
            float sentTurretYaw = NormalizeSignedDeg(turretYaw + steerYaw);
            string? sentName = string.IsNullOrWhiteSpace(playerName) ? null : playerName.Trim();
            var pose = new PlayerPose(onMoon, playerKind.ToString(), moon?.PX ?? free.PX, moon?.PZ ?? free.PZ,
                freeY, heading, pitch, bank, freeKmh, roomRound?.Number ?? 0, startRoomRound, config,
                sentTurretYaw, roomMode is RoomMode.TankBattle or RoomMode.Dogfight ? tankShot : 0,
                sentName, playerColorIndex, localEmoteSeq, localEmoteKind);
            startRoomRound = false;
            exchangingRoom = room.ExchangeAsync(pose);
        }
    }

    private void TriggerEmote(int kind)
    {
        if (room == null) return;
        localEmoteSeq++;
        localEmoteKind = kind;
        localEmoteUntil = time + (kind == 1 ? 1.8f : 4.0f);
        nextRoomUpdate = 0;
        if (kind == 1) Audio.Play(Audio.Horn, 0.85f);
        else
        {
            Audio.Play(Audio.Beep, 0.45f, 1.25f);
            game.AddLog($"[{PlayerLabel(room.Ticket.Seat)}] {EmoteText(kind)}");
        }
    }

    private void WarpToTeammate(int? targetSeat = null)
    {
        if (room == null || CompetitiveRoom || free == null) return;
        var peers = remoteVehicles.OrderBy(kv => kv.Key).ToArray();
        if (peers.Length == 0)
        {
            game.AddLog("合流できる他のプレイヤーがいません。");
            return;
        }
        var picked = targetSeat is { } ts
            ? peers.FirstOrDefault(kv => kv.Key == ts)
            : peers[warpTeammateIndex++ % peers.Length];
        if (picked.Value == null) picked = peers[0];
        var pose = InterpolateRemote(picked.Value);
        if (pose.Moon && !onMoon) EnterMoon(landed: true);
        else if (!pose.Moon && onMoon) ReturnToEarth();
        if (pose.Moon && moon != null)
        {
            moon.PX = pose.X + 10;
            moon.PZ = pose.Z;
            freeY = groundLevel = Math.Max(pose.Y, moon.SurfaceY(moon.PX, moon.PZ));
            altitude = Math.Max(0, freeY - moon.SurfaceY(moon.PX, moon.PZ));
        }
        else
        {
            free.PX = pose.X + 12;
            free.PZ = pose.Z;
            free.Cars.Clear();
            free.UpdateNear();
            float surf = free.SurfaceY(free.PX, free.PZ);
            freeOnWater = !free.OnRoad(free.PX, free.PZ) && free.IsInWater(free.PX, free.PZ);
            freeY = groundLevel = Math.Max(pose.Y, freeOnWater ? Math.Max(surf, FreeWorld.WaterY - 0.68f) : surf);
            altitude = Math.Max(0, freeY - surf);
        }
        heading = pose.Heading;
        freeKmh = 0;
        carVy = 0;
        UpdateCamera(0);
        Audio.Play(Audio.Whoosh, 0.8f);
        game.AddLog($"{PlayerLabel(picked.Key)} の元へ合流しました！");
    }

    private static float NormalizeSignedDeg(float deg)
    {
        float d = (deg + 180f) % 360f;
        if (d < 0f) d += 360f;
        return d - 180f;
    }

    private static bool IsRoomError(Exception exception) =>
        exception is HttpRequestException or OperationCanceledException or SocketException or IOException or
            InvalidDataException or System.Text.Json.JsonException or System.Net.NetworkInformation.NetworkInformationException;

    private void UpdateRemoteVehicles(int localSeat)
    {
        foreach (int seat in remoteVehicles.Keys.ToArray())
            if (!roomPlayers.Any(player => player?.Seat == seat && player.Pose != null))
            {
                remoteVehicles.Remove(seat);
                remoteEmotes.Remove(seat);
            }
        foreach (var player in roomPlayers)
        {
            if (player == null || player.Seat is < 1 or > RoomProtocol.Capacity ||
                player.Seat == localSeat || player.Pose is not { } pose || !RoomProtocol.ValidPose(pose)) continue;
            var from = pose;
            if (roomMode is RoomMode.TankBattle or RoomMode.Dogfight && pose.Shot > 0 && roomRound?.Number == pose.Round &&
                (!remoteVehicles.TryGetValue(player.Seat, out var prev) ||
                 prev.Target.Round != pose.Round || prev.Target.Shot != pose.Shot))
            {
                float traceAngle = roomMode == RoomMode.Dogfight ? pose.Heading : pose.Heading - pose.TurretYaw;
                tankTraces[player.Seat] = (pose.X, pose.Z, pose.Y, traceAngle, time + 0.18f);
            }
            if (pose.EmoteSeq > 0 && pose.EmoteKind > 0 &&
                (!remoteEmotes.TryGetValue(player.Seat, out var prevEmote) || pose.EmoteSeq > prevEmote.Seq))
            {
                string txt = EmoteText(pose.EmoteKind);
                remoteEmotes[player.Seat] = (pose.EmoteSeq, txt, time + (pose.EmoteKind == 1 ? 1.8f : 4.0f));
                if (pose.EmoteKind == 1)
                {
                    if (pose.Moon == onMoon)
                    {
                        double dx = pose.X - (onMoon ? moon!.PX : free!.PX);
                        double dz = pose.Z - (onMoon ? moon!.PZ : free!.PZ);
                        float dist = (float)Math.Sqrt(dx * dx + dz * dz);
                        if (dist < 1500) Audio.Play(Audio.Horn, Math.Clamp(1f - dist / 1500f, 0.2f, 0.85f));
                    }
                }
                else
                {
                    Audio.Play(Audio.Beep, 0.45f, 1.15f);
                    game.AddLog($"[{PlayerLabel(player.Seat)}] {txt}");
                }
            }
            if (roomMode == RoomMode.CoopWorld && !pose.Moon && free != null)
            {
                foreach (var spot in Spots.All)
                {
                    if (stamps.ContainsKey(spot.Key)) continue;
                    var (sx, sz) = free.SpotPos.TryGetValue(spot, out var sp) ? sp : FreeWorld.FromMap(SpotMapPosition(spot));
                    double dx = pose.X - sx, dz = pose.Z - sz;
                    float rad = FreeWorld.CollectRadius(spot.Type);
                    if (dx * dx + dz * dz <= rad * rad)
                    {
                        stamps[spot.Key] = game.GameMinutes;
                        Audio.Play(Audio.Stamp, 0.75f);
                        game.AddLog($"{PlayerLabel(player.Seat)} が「{spot.Name}」を獲得！（チーム {stamps.Count}/{Spots.All.Count}）");
                        SaveNow();
                    }
                }
            }
            if (remoteVehicles.TryGetValue(player.Seat, out var old) && old.Target.Moon == pose.Moon)
            {
                var previous = InterpolateRemote(old);
                double dx = pose.X - previous.X, dz = pose.Z - previous.Z;
                if (dx * dx + dz * dz < 250 * 250 && Math.Abs(pose.Y - previous.Y) < 250) from = previous;
            }
            remoteVehicles[player.Seat] = new RemoteVehicle(from, pose, time);
        }
    }

    private PlayerPose InterpolateRemote(RemoteVehicle vehicle)
    {
        var from = vehicle.From;
        var target = vehicle.Target;
        float t = Math.Clamp((time - vehicle.ReceivedAt) / 0.1f, 0, 1);
        float turn = (target.Heading - from.Heading + 540) % 360 - 180;
        return target with
        {
            X = from.X + (target.X - from.X) * t, Z = from.Z + (target.Z - from.Z) * t,
            Y = from.Y + (target.Y - from.Y) * t, Heading = from.Heading + turn * t,
        };
    }

    private void LeaveMultiplayer()
    {
        if (room != null) _ = room.LeaveAsync();
        if (exchangingRoom != null) _ = IgnorePendingExchange(exchangingRoom);
        room = null;
        exchangingRoom = null;
        roomFailures = 0;
        roomMode = RoomMode.Free;
        roomArena = 0;
        roomCourse = null;
        roomRevision = 0;
        pendingRoomConfig = null;
        roomConfigInFlight = false;
        courseEditing = false;
        courseDraft.Clear();
        roomPlayers = [];
        roomRound = null;
        startRoomRound = false;
        remoteVehicles.Clear();
        remoteEmotes.Clear();
    }

    private static async Task IgnorePendingExchange(Task<RoomSnapshot> pending)
    {
        try { await pending; } catch (Exception) { }
    }

    private void DrawRemoteVehicles()
    {
        foreach (var (seat, vehicle) in remoteVehicles)
        {
            var pose = InterpolateRemote(vehicle);
            if (pose.Moon != onMoon || !Enum.TryParse<VehicleKind>(pose.Vehicle, out var kind) ||
                !PlayerKinds.Contains(kind)) continue;
            Vector3 pos = onMoon ? moon!.R(pose.X, pose.Y, pose.Z) : free!.R(pose.X, pose.Y, pose.Z);
            float distance = Vector3.Distance(pos, camera.Position);
            if (!(distance < 1200)) continue;
            Color color = roomRound is { Phase: RoundPhase.Playing } match && match.It == seat
                ? Orange : RoomColor(pose.ColorIndex);
            if (IsFlyer(kind))
            {
                Rlgl.PushMatrix();
                Rlgl.Translatef(pos.X, pos.Y, pos.Z);
                Rlgl.Rotatef(-pose.Heading, 0, 1, 0);
                Rlgl.Rotatef(-pose.Pitch, 1, 0, 0);
                Rlgl.Rotatef(pose.Bank, 0, 0, 1);
                Aircraft.Draw(scene, kind, color, distance, time * 600, gearDown: false);
                Rlgl.PopMatrix();
            }
            else scene.DrawVehicleAt(pos, -pose.Heading, color, kind, (time * pose.Speed) % 360, turretYaw: pose.TurretYaw, shadow: false);
        }
    }

    private static Rectangle RoomGuideButton(Rectangle panel, float u) =>
        new(panel.X + panel.Width - 204 * u, panel.Y + 16 * u, 180 * u, 40 * u);

    private void DrawRoomMenu(int sw, int sh, float u)
    {
        Raylib.DrawRectangle(0, 0, sw, sh, new Color(5, 10, 20, 220));
        var panel = RoomPanel(sw, sh, u);
        Panel(panel.X, panel.Y, panel.Width, panel.Height, Rgb(20, 36, 56));
        var button = RoomGuideButton(panel, u);
        bool hover = openingRoom == null && Raylib.CheckCollisionPointRec(Raylib.GetMousePosition(), button);
        Panel(button.X, button.Y, button.Width, button.Height, hover ? Rgb(39, 101, 116) : Rgb(29, 54, 77));
        TextCentered(roomGuideOpen ? "戻る（Esc）" : "友達と遊ぶ手順", button.X + button.Width / 2,
            button.Y + 10 * u, 16, Color.White);
        if (roomGuideOpen)
        {
            float x = panel.X + 24 * u;
            void Line(string value, int y) => Text(value, x, panel.Y + y * u, 16, Color.White);
            Text("友達と遊ぶ手順", x, panel.Y + 25 * u, 25, Color.White);
            Text("初回だけ：同じ Tailscale ネットワークに入る", x, panel.Y + 78 * u, 19, Orange);
            Line("1. 開催者は Tailscale にログインし、ブラウザーで管理画面を開く。", 115);
            Line("    login.tailscale.com/admin/users →「Invite users」で友達を招待。", 142);
            Line("2. 友達は届いたリンクを開き、自分のアカウントで招待を承認。", 177);
            Line("3. 友達のPCで、画面右下の Tailscale から開催者のネットワークを選ぶ。", 212);
            Line("4. 開催者の管理画面「Machines」で、両方のPCが接続中か確認。", 247);
            Text("遊ぶとき：ゲームのルームに入る", x, panel.Y + 303 * u, 19, Orange);
            Line("開催者：「新しいルームを作る」を選び、F7 でリンクをコピーして送る。", 345);
            Line("参加者：ゲームの招待リンク欄に Ctrl＋V で貼り付け、「ルームに参加」。", 382);
            return;
        }
        Text("マルチプレイ　最大4人", panel.X + 24 * u, panel.Y + 25 * u, 25, Color.White);
        Text("名前（マルチ表示用）", panel.X + 24 * u, panel.Y + 80 * u, 14, Sub);
        Text("乗り物カラー", panel.X + 36 * u + (panel.Width - 60 * u) * 0.62f, panel.Y + 80 * u, 14, Sub);
        Text("参加する場合は Tailscale 招待リンクを貼り付け", panel.X + 24 * u, panel.Y + 160 * u, 14, Sub);
        for (int i = 0; i < RoomControlCount; i++)
        {
            var rect = RoomControl(panel, i, u);
            bool active = i == 0 ? roomEditName
                : i == 1 ? !roomEditName
                : Raylib.CheckCollisionPointRec(Raylib.GetMousePosition(), rect) && openingRoom == null;
            Panel(rect.X, rect.Y, rect.Width, rect.Height, active ? Rgb(39, 101, 116) : Rgb(29, 54, 77));
            if (i == 0)
            {
                string shown = string.IsNullOrEmpty(playerName) ? "（未入力：P1〜P4）" : playerName;
                Text(shown, rect.X + 12 * u, rect.Y + 10 * u, 17, string.IsNullOrEmpty(playerName) ? Sub : Color.White);
            }
            else if (i == 1)
            {
                string value = joinCode;
                int skip = 0;
                while (skip < value.Length && Measure(value[skip..], 18).X > rect.Width - 24 * u) skip++;
                Text(value[skip..], rect.X + 12 * u, rect.Y + 10 * u, 18, Color.White);
            }
            else if (i == 5)
            {
                var (cname, col) = RoomPalette[Math.Clamp(playerColorIndex, 0, RoomPalette.Length - 1)];
                Raylib.DrawCircleV(new Vector2(rect.X + 24 * u, rect.Y + rect.Height / 2), 9 * u, col);
                Text($"色：{cname}  ▸", rect.X + 42 * u, rect.Y + 10 * u, 17, Color.White);
            }
            else if (i == 6)
            {
                string sub = selectedRoomMode == RoomMode.Race
                    ? $"コース：{RacePresets.All[selectedRacePreset].Name}  ▸"
                    : $"舞台：{ArenaName(selectedRoomMode, selectedRoomArena)}  ▸";
                TextCentered(sub, rect.X + rect.Width / 2, rect.Y + 11 * u, 16, Color.White);
            }
            else TextCentered(i == 4 ? $"作成モード：{RoomModeName(selectedRoomMode)}  ▸"
                : i == 2 ? "新しいルームを作る" : "ルームに参加", rect.X + rect.Width / 2,
                rect.Y + 12 * u, 17, Color.White);
        }
        TextCentered(roomMessage, sw / 2f, panel.Y + 374 * u, 15, Rgb(255, 220, 154));
        TextCentered("Tab：名前/リンク切替　Ctrl+V：貼り付け　Esc：戻る", sw / 2f, panel.Y + 412 * u, 13, Sub);
    }

    private void DrawRoomStatus(int sw, int sh, float u)
    {
        if (room == null) return;
        if (!bigMap && !stampBook) DrawRoomOverlay(sw, sh, u);
        int count = Math.Max(1, roomPlayers.Length);
        int otherWorld = roomPlayers.Count(player => player?.Pose is { } pose && pose.Moon != onMoon);
        string hostHint = CanEditRoom ? "　F9：モード切替" : "";
        string joinHint = !CompetitiveRoom && remoteVehicles.Count > 0 ? "　J：友達へ合流" : "";
        string coopHint = roomMode == RoomMode.CoopWorld ? $"　チーム名所 {stamps.Count}/{Spots.All.Count}" : "";
        string status = roomFailures > 0 ? "ルームに再接続中…"
            : $"ルーム {room.Ticket.Code}　{count}/{RoomProtocol.Capacity}人　[{RoomModeLabel(roomMode, roomCourse, roomArena)}]　" +
                (time < copiedUntil ? "コピーしました" : room.Invite != null ? "F7：招待リンク" : "") +
                coopHint + joinHint + hostHint + "　L：ホーン　Y/U/I/O：チャット";
        if (otherWorld > 0) status += $"　{(onMoon ? "地球" : "月")}に {otherWorld}人";
        float width = Measure(status, 14).X + 24 * u;
        Panel((sw - width) / 2, sh - 105 * u, width, 30 * u, Rgb(20, 57, 71));
        TextCentered(status, sw / 2f, sh - 98 * u, 14, Color.White);
        if (CompetitiveRoom) DrawMatchStatus(sw, sh, u);
    }

    private void DrawRoomOverlay(int sw, int sh, float u)
    {
        var look = Vector3.Normalize(camera.Target - camera.Position);
        foreach (var (seat, vehicle) in remoteVehicles)
        {
            var pose = InterpolateRemote(vehicle);
            if (pose.Moon != onMoon) continue;
            Vector3 pos = onMoon ? moon!.R(pose.X, pose.Y, pose.Z) : free!.R(pose.X, pose.Y, pose.Z);
            float dist = Vector3.Distance(pos, camera.Position);
            string distStr = dist >= 1000 ? $"{dist / 1000f:0.0}km" : $"{dist:0}m";
            string label = $"{PlayerLabel(seat)}  {distStr}";
            Color col = roomRound is { Phase: RoundPhase.Playing } match && match.It == seat
                ? Orange : RoomColor(pose.ColorIndex);
            var head = pos + Vector3.UnitY * (IsFlyer(Enum.TryParse<VehicleKind>(pose.Vehicle, out var vk) ? vk : VehicleKind.Sports) ? 6.5f : 4.2f);
            bool inFront = Vector3.Dot(head - camera.Position, look) > 0.5f;
            var sp = Raylib.GetWorldToScreen(head, camera);
            if (inFront && sp.X > 20 && sp.X < sw - 20 && sp.Y > 40 && sp.Y < sh - 80)
            {
                float lw = Measure(label, 14).X + 16 * u;
                Panel(sp.X - lw / 2, sp.Y - 26 * u, lw, 22 * u, new Color(10, 20, 34, 205));
                Raylib.DrawCircleV(new Vector2(sp.X - lw / 2 + 8 * u, sp.Y - 15 * u), 4 * u, col);
                TextCentered(label, sp.X + 4 * u, sp.Y - 23 * u, 14, Color.White);
                if (remoteEmotes.TryGetValue(seat, out var em) && time < em.Until)
                {
                    float ew = Measure(em.Text, 14).X + 18 * u;
                    Panel(sp.X - ew / 2, sp.Y - 54 * u, ew, 24 * u, new Color(255, 246, 210, 235));
                    TextCentered(em.Text, sp.X, sp.Y - 50 * u, 14, Rgb(20, 28, 40));
                }
            }
            else if (dist < 15000)
            {
                // 画面外の友達の方向インジケーター
                float ex = inFront ? sp.X : (sw - sp.X);
                float ey = inFront ? sp.Y : (sh - 120 * u);
                ex = Math.Clamp(ex, 64 * u, sw - 64 * u);
                ey = Math.Clamp(ey, 72 * u, sh - 140 * u);
                float lw = Measure(label, 12).X + 14 * u;
                Panel(ex - lw / 2, ey - 11 * u, lw, 20 * u, new Color(12, 24, 40, 175));
                TextCentered(label, ex, ey - 8 * u, 12, col);
            }
        }
        if (time < localEmoteUntil && localEmoteKind > 0)
        {
            string txt = EmoteText(localEmoteKind);
            float ew = Measure(txt, 15).X + 20 * u;
            Panel(sw / 2f - ew / 2, sh - 210 * u, ew, 26 * u, new Color(255, 246, 210, 235));
            TextCentered(txt, sw / 2f, sh - 205 * u, 15, Rgb(20, 28, 40));
        }
    }

    private void DrawRoomMapPlayers(Func<PlayerPose, Vector2> project, float u)
    {
        foreach (var (seat, vehicle) in remoteVehicles)
        {
            var pose = InterpolateRemote(vehicle);
            if (pose.Moon != onMoon) continue;
            var point = project(pose);
            int sw = Raylib.GetScreenWidth(), sh = Raylib.GetScreenHeight();
            if (!(point.X >= 0 && point.X <= sw && point.Y >= 0 && point.Y <= sh)) continue;
            Color col = RoomColor(pose.ColorIndex);
            Raylib.DrawCircleV(point, 6 * u, col);
            Text(PlayerLabel(seat), point.X + 8 * u, point.Y - 7 * u, 12, Color.White);
        }
    }
}
