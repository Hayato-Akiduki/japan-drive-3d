using System.Net;
using System.Net.NetworkInformation;
using JapanDrive.Multiplayer;

namespace JapanDrive.Tests;

public class MultiplayerTests
{
    [Fact]
    public void TankBattleBlocksShotsBehindLunarDomeAndSpawnsOutsideRange()
    {
        for (int a = 1; a <= RoomProtocol.Capacity; a++)
        {
            var sa = RoomMatch.TankSpawn(a);
            for (int b = a + 1; b <= RoomProtocol.Capacity; b++)
            {
                var sb = RoomMatch.TankSpawn(b);
                double dx = sa.X - sb.X, dz = sa.Z - sb.Z;
                Assert.True(Math.Sqrt(dx * dx + dz * dz) > RoomMatch.TankRange);
            }
        }

        // メインドーム (-28, 18) を挟んで (-28, -20) から +Z 方向（Heading=0）へ撃つと遮蔽される
        var shooterBase = Pose(vehicle: "Tank", x: -28, z: -20);
        var behindDome = Pose(vehicle: "Tank", x: -28, z: 50);
        var match = new RoomMatch(RoomMode.TankBattle);
        RoomPlayer[] players = [new(1, shooterBase), new(2, behindDome)];
        var round = match.Update(players, 1, shooterBase with { StartRound = true }, 0).Match!;
        players[1] = new(2, behindDome with { Round = round.Number });

        var fireBlocked = shooterBase with { Round = round.Number, Shot = 1, Heading = 0, TurretYaw = 0 };
        players[0] = new(1, fireBlocked);
        Assert.Equal(0, match.Update(players, 1, fireBlocked, 4500).Match!.Scores.First().Points);

        // ドームより手前 (-28, 5) にいる相手には命中する
        players[1] = new(2, Pose(vehicle: "Tank", x: -28, z: 5, round: round.Number));
        var fireInFront = shooterBase with { Round = round.Number, Shot = 2, Heading = 0, TurretYaw = 0 };
        players[0] = new(1, fireInFront);
        Assert.Equal(1, match.Update(players, 1, fireInFront, 6000).Match!.Scores.First().Points);
    }

    [Fact]
    public void TailscaleAdapterDetectionHandlesNumberedTunnelsAndIgnoresLinkLocal()
    {
        var adapters = new (string Name, string Description, OperationalStatus Status, IPAddress[] Addresses)[]
        {
            ("Ethernet", "Intel Ethernet", OperationalStatus.Up, [IPAddress.Parse("192.168.1.10")]),
            ("Tailscale", "Tailscale Tunnel", OperationalStatus.Up, [IPAddress.Parse("169.254.83.107")]),
            ("Tailscale 2", "Tailscale Tunnel #2", OperationalStatus.Up,
                [IPAddress.Parse("169.254.10.20"), IPAddress.Parse("100.101.102.103")]),
        };
        Assert.Equal("100.101.102.103", DirectRoom.SelectTailscaleAddress(adapters));
        Assert.Equal("", DirectRoom.SelectTailscaleAddress(adapters[..2]));
    }

    [Theory]
    [InlineData("japandrive://100.64.0.1:5081/AAAAAA", true)]
    [InlineData("japandrive://100.127.255.254:5081/AAAAAA", true)]
    [InlineData("japandrive://192.168.1.1:5081/AAAAAA", false)]
    [InlineData("japandrive://100.128.0.1:5081/AAAAAA", false)]
    [InlineData("japandrive://example.com:5081/AAAAAA", false)]
    [InlineData("japandrive://100.100.1.1:8080/AAAAAA", false)]
    [InlineData("AAAAAA", false)]
    public void OnlyTailscaleGameInvitesAreAccepted(string input, bool accepted) =>
        Assert.Equal(accepted, DirectRoom.TryInvite(input, out _));
    [Fact]
    public void TankBattleCountsAimedShotsOnceAndAwardsTheHighestScore()
    {
        var tank = Pose(vehicle: "Tank");
        RoomPlayer[] players = [new(1, tank), new(2, tank with { X = 60 })];
        var match = new RoomMatch(RoomMode.TankBattle);
        Assert.False(RoomMatch.CanStart([new(1, Pose()), players[1]], RoomMode.TankBattle));
        var round = match.Update(players, 1, tank with { StartRound = true }, 0).Match!;
        Assert.Equal(RoundPhase.Countdown, round.Phase);
        players[1] = new(2, tank with { X = 60, Round = round.Number });
        RoundSnapshot Fire(int shot, float yaw, long now)
        {
            var pose = tank with { Round = round.Number, Shot = shot, TurretYaw = yaw };
            players[0] = new(1, pose);
            return match.Update(players, 1, pose, now).Match!;
        }
        Assert.Equal(0, Fire(1, 0, 4500).Scores.First().Points);
        Assert.Equal(0, Fire(2, -90, 4600).Scores.First().Points);
        Assert.Equal(1, Fire(3, -90, 6000).Scores.First().Points);
        Assert.Equal(1, Fire(3, -90, 7500).Scores.First().Points);
        Assert.Equal([1], Fire(4, -90, 94000).Winners);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void EarthPresetCanBeSharedAndRacedToTheFinish(int index, bool circuit)
    {
        var course = Assert.IsType<RaceCourse>(RacePresets.All[index].Course);
        Assert.False(course.Moon);
        Assert.True(RoomProtocol.ValidCourse(course));
        Assert.Equal(circuit, course.Points[0] == course.Points[^1]);

        var match = new RoomMatch(RoomMode.Race);
        RoomPlayer[] players = [new(1, Pose(false)), new(2, Pose(false))];
        var config = new RoomConfig(RoomMode.Race, course, UpdateCourse: true);
        var snapshot = match.Update(players, 1, Pose(false, start: true, config: config), 0);
        Assert.Equal(course, snapshot.Course);
        Assert.Equal(RoundPhase.Countdown, snapshot.Match!.Phase);
        long now = 4000;
        foreach (var gate in course.Points.Skip(1))
        {
            var pose = Pose(false, x: gate.X, z: gate.Z, round: snapshot.Match!.Number);
            players[1] = new RoomPlayer(2, pose);
            snapshot = match.Update(players, 2, pose, now++);
            Assert.True(RoomProtocol.ValidSnapshot(snapshot));
        }
        Assert.Equal(RoundPhase.Finished, snapshot.Match!.Phase);
        Assert.Equal([2], snapshot.Match.Winners);
    }

    private static PlayerPose Pose(bool moon = true, string vehicle = "Sports", double x = 0, double z = 0,
        int round = 0, bool start = false, RoomConfig? config = null) =>
        new(moon, vehicle, x, z, 0, 0, 0, 0, 0, round, start, config);

    [Fact]
    public void HostCanSwitchModesWhenNotLockedAndGuestCannot()
    {
        var match = new RoomMatch(RoomMode.Free);
        RoomPlayer[] players = [new(1, Pose(moon: false)), new(2, Pose(moon: false))];

        // ゲスト（Seat 2）からのモード変更は無視される
        var guestSnap = match.Update(players, 2, Pose(moon: false, config: new RoomConfig(RoomMode.Race)), 1000);
        Assert.Equal(RoomMode.Free, guestSnap.Mode);
        Assert.Equal(0, guestSnap.Revision);

        // ホスト（Seat 1）からのモード変更は反映され、Revision が増える
        var hostSnap = match.Update(players, 1, Pose(moon: false, config: new RoomConfig(RoomMode.Race)), 1100);
        Assert.Equal(RoomMode.Race, hostSnap.Mode);
        Assert.Equal(1, hostSnap.Revision);
        Assert.NotNull(hostSnap.Match);
        Assert.Equal(RoundPhase.Waiting, hostSnap.Match!.Phase);

        // 再びフリー走行へ戻せる
        var backSnap = match.Update(players, 1, Pose(moon: true, config: new RoomConfig(RoomMode.Free)), 1200);
        Assert.Equal(RoomMode.Free, backSnap.Mode);
        Assert.Null(backSnap.Match);
        Assert.Equal(2, backSnap.Revision);
    }

    [Fact]
    public void ValidCourseEnforcesBoundsPointCountAndSpacing()
    {
        Assert.True(RoomProtocol.ValidCourse(null));
        Assert.False(RoomProtocol.ValidCourse(new RaceCourse(true, [new(0, 0)])));
        Assert.False(RoomProtocol.ValidCourse(new RaceCourse(true, [new(0, 0), new(2, 2)]))); // 5m 未満
        Assert.False(RoomProtocol.ValidCourse(new RaceCourse(true, [new(0, 0), new(950, 0)]))); // 月面エリア外
        Assert.True(RoomProtocol.ValidCourse(new RaceCourse(true, [new(0, 0), new(200, 100)])));
        Assert.True(RoomProtocol.ValidCourse(new RaceCourse(false, [new(1000, 2000), new(3500, 4200), new(1000, 2000)]))); // 周回OK

        var tooMany = Enumerable.Range(0, RoomProtocol.MaxCoursePoints + 1)
            .Select(i => new CoursePoint(i * 100, 0)).ToArray();
        Assert.False(RoomProtocol.ValidCourse(new RaceCourse(false, tooMany)));
    }

    [Fact]
    public void CustomEarthCourseSupportsRaceStartCheckpointsAndWin()
    {
        var course = new RaceCourse(false, [new(1000, 2000), new(2000, 2000), new(2000, 3500)]);
        var match = new RoomMatch(RoomMode.Free);

        var p1Start = Pose(moon: false, x: 1000, z: 2000);
        var p2Start = Pose(moon: false, x: 1000, z: 2009);
        RoomPlayer[] players = [new(1, p1Start), new(2, p2Start)];

        // ホストが地球カスタムコースを設定＆レースモードに切替
        var cfg = new RoomConfig(RoomMode.Race, course, UpdateCourse: true);
        var configured = match.Update(players, 1, Pose(moon: false, x: 1000, z: 2000, config: cfg), 10_000);
        Assert.Equal(RoomMode.Race, configured.Mode);
        Assert.Equal(course, configured.Course);
        Assert.True(RoomProtocol.ValidSnapshot(configured));
        Assert.True(RoomMatch.CanStart(players, configured.Mode, configured.Course));
        Assert.False(RoomMatch.CanStart([new(1, Pose(moon: true)), new(2, Pose(moon: true))], configured.Mode, configured.Course));

        // 試合開始（カウントダウン 4秒）
        var cd = match.Update(players, 1, Pose(moon: false, x: 1000, z: 2000, start: true), 10_100);
        Assert.Equal(RoundPhase.Countdown, cd.Match!.Phase);

        // 試合中はモード変更・コース変更を拒否
        var blocked = match.Update(players, 1, Pose(moon: false, x: 1000, z: 2000,
            config: new RoomConfig(RoomMode.Free, null, UpdateCourse: true)), 11_000);
        Assert.Equal(RoomMode.Race, blocked.Mode);
        Assert.Equal(course, blocked.Course);

        // 4秒経過で開始 → P2 がチェックポイント1・2（ゴール）を順に通過
        int round = cd.Match.Number;
        var p2AtGate1 = Pose(moon: false, x: 2010, z: 2000, round: round);
        players = [new(1, Pose(moon: false, x: 1200, z: 2000, round: round)), new(2, p2AtGate1)];
        var afterGate1 = match.Update(players, 2, p2AtGate1, 14_200);
        Assert.Equal(RoundPhase.Playing, afterGate1.Match!.Phase);
        Assert.Equal(1, afterGate1.Match.Scores.Single(s => s.Seat == 2).Points);

        var p2AtGoal = Pose(moon: false, x: 2000, z: 3490, round: round);
        players = [new(1, Pose(moon: false, x: 1500, z: 2000, round: round)), new(2, p2AtGoal)];
        var finished = match.Update(players, 2, p2AtGoal, 14_400);
        Assert.Equal(RoundPhase.Finished, finished.Match!.Phase);
        Assert.Equal([2], finished.Match.Winners);

        // 試合終了後に既定コースへリセットできる
        var reset = match.Update(players, 1, Pose(moon: false, config: new RoomConfig(RoomMode.Race, null, UpdateCourse: true)), 15_000);
        Assert.Null(reset.Course);
    }

    [Fact]
    public void RaceSpawnFacesNextCheckpointAndScalesDurationForLongEarthCourse()
    {
        // 東向き (+X) のコース
        var eastCourse = new RaceCourse(false, [new(0, 0), new(5000, 0), new(10000, 0)]);
        var s1 = RoomMatch.RaceSpawn(eastCourse, 1);
        var s4 = RoomMatch.RaceSpawn(eastCourse, 4);
        Assert.InRange(s1.Heading, 89.5f, 90.5f);
        Assert.True(Math.Abs(s1.Z - s4.Z) > 20); // 横並び
        Assert.True(RoomMatch.RaceDurationMs(eastCourse) > 180_000);
        Assert.True(RoomMatch.RaceDurationMs(eastCourse) <= (long)RoomProtocol.MaxRaceSeconds * 1000);
    }

    [Fact]
    public void DogfightScoresAirToAirHitsOnEarthAndRequiresFighter()
    {
        var f1 = Pose(moon: false, vehicle: "Fighter", x: 1000, z: 2000) with { Y = 120, Heading = 0 };
        var f2 = Pose(moon: false, vehicle: "Fighter", x: 1000, z: 2300) with { Y = 125, Heading = 180 };
        RoomPlayer[] players = [new(1, f1), new(2, f2)];

        Assert.False(RoomMatch.CanStart([new(1, Pose(moon: false, vehicle: "Sports")), players[1]], RoomMode.Dogfight, null, arena: 1));
        Assert.True(RoomMatch.CanStart(players, RoomMode.Dogfight, null, arena: 1));

        var match = new RoomMatch(RoomMode.Free);
        var cfg = new RoomConfig(RoomMode.Dogfight, Arena: 1);
        var snap = match.Update(players, 1, f1 with { StartRound = true, Config = cfg }, 0);
        Assert.Equal(RoomMode.Dogfight, snap.Mode);
        Assert.Equal(1, snap.Arena);
        Assert.Equal(RoundPhase.Countdown, snap.Match!.Phase);

        int round = snap.Match.Number;
        players[1] = new(2, f2 with { Round = round });

        // 300m 前方（射程450m内）へ機首を向けて射撃 → 命中
        var shot1 = f1 with { Round = round, Shot = 1, Heading = 0 };
        players[0] = new(1, shot1);
        var afterHit = match.Update(players, 1, shot1, 4500).Match!;
        Assert.Equal(1, afterHit.Scores.Single(s => s.Seat == 1).Points);

        // 500ms リロード未満の連射は無効
        var shotTooFast = f1 with { Round = round, Shot = 2, Heading = 0 };
        players[0] = new(1, shotTooFast);
        Assert.Equal(1, match.Update(players, 1, shotTooFast, 4800).Match!.Scores.Single(s => s.Seat == 1).Points);

        // 500ms 経過後の射撃で2点目
        var shot2 = f1 with { Round = round, Shot = 3, Heading = 0 };
        players[0] = new(1, shot2);
        Assert.Equal(2, match.Update(players, 1, shot2, 5100).Match!.Scores.Single(s => s.Seat == 1).Points);
    }

    [Fact]
    public void StampHuntTracksUnorderedLandmarksAndEndsWhenAllCollected()
    {
        var targets = new RaceCourse(false, [
            new(1000, 1000),
            new(5000, 1000),
            new(9000, 1000),
        ]);
        var match = new RoomMatch(RoomMode.Free);
        var p1 = Pose(moon: false, vehicle: "Fighter", x: 0, z: 0);
        var p2 = Pose(moon: false, vehicle: "Sports", x: 0, z: 0);
        RoomPlayer[] players = [new(1, p1), new(2, p2)];

        var cfg = new RoomConfig(RoomMode.StampHunt, targets, UpdateCourse: true);
        var snap = match.Update(players, 1, p1 with { StartRound = true, Config = cfg }, 0);
        Assert.Equal(RoomMode.StampHunt, snap.Mode);
        Assert.Equal(RoundPhase.Countdown, snap.Match!.Phase);

        int round = snap.Match.Number;
        // 順不同で 3番目 → 1番目 → 1番目重複 → 2番目 と到達
        var visit3 = p1 with { Round = round, X = 9050, Z = 1000 };
        players[0] = new(1, visit3);
        Assert.Equal(1, match.Update(players, 1, visit3, 4500).Match!.Scores.Single(s => s.Seat == 1).Points);

        var visit1 = p1 with { Round = round, X = 1000, Z = 1100 };
        players[0] = new(1, visit1);
        Assert.Equal(2, match.Update(players, 1, visit1, 5000).Match!.Scores.Single(s => s.Seat == 1).Points);

        // 同じ名所を再訪しても増えない
        Assert.Equal(2, match.Update(players, 1, visit1, 5500).Match!.Scores.Single(s => s.Seat == 1).Points);

        // 最後の名所に到達すると即座に終了＆勝利
        var visit2 = p1 with { Round = round, X = 5000, Z = 1000 };
        players[0] = new(1, visit2);
        var done = match.Update(players, 1, visit2, 6000).Match!;
        Assert.Equal(RoundPhase.Finished, done.Phase);
        Assert.Equal([1], done.Winners);
    }

    [Fact]
    public void CoopWorldIsNonCompetitiveAndProtocolValidatesNewFields()
    {
        var match = new RoomMatch(RoomMode.Free);
        RoomPlayer[] players = [new(1, Pose(moon: false)), new(2, Pose(moon: false))];
        var coopSnap = match.Update(players, 1, Pose(moon: false, config: new RoomConfig(RoomMode.CoopWorld)), 1000);
        Assert.Equal(RoomMode.CoopWorld, coopSnap.Mode);
        Assert.Null(coopSnap.Match);
        Assert.True(RoomProtocol.ValidSnapshot(coopSnap));

        // 名前・車体色・エモート・アリーナのバリデーション
        Assert.True(RoomProtocol.ValidPose(Pose(moon: false) with { Name = "ドライバー1", ColorIndex = 7, EmoteSeq = 3, EmoteKind = 5 }));
        Assert.False(RoomProtocol.ValidPose(Pose(moon: false) with { Name = new string('A', RoomProtocol.MaxNameLength + 1) }));
        Assert.False(RoomProtocol.ValidPose(Pose(moon: false) with { Name = "bad\nname" }));
        Assert.False(RoomProtocol.ValidPose(Pose(moon: false) with { ColorIndex = RoomProtocol.ColorCount }));
        Assert.False(RoomProtocol.ValidPose(Pose(moon: false) with { EmoteKind = RoomProtocol.MaxEmoteKind + 1 }));
        Assert.False(RoomProtocol.ValidConfig(new RoomConfig(RoomMode.TankBattle, Arena: RoomProtocol.MaxArena + 1)));
    }

    [Fact]
    public void AllEarthRacePresetsAreValidCourses()
    {
        var earthPresets = RacePresets.All.Where(p => p.Course is not null).ToArray();
        Assert.True(earthPresets.Length >= 6);
        foreach (var preset in earthPresets)
        {
            Assert.False(preset.Course!.Moon);
            Assert.True(RoomProtocol.ValidCourse(preset.Course), $"Invalid preset: {preset.Name}");
        }
    }
}
