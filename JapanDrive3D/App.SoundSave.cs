using Raylib_cs;
using static JapanDrive.Draw;

namespace JapanDrive;

/// <summary>サウンドの再生とセーブデータの読み書き。</summary>
public sealed partial class App
{
    private SaveData save = new();
    private bool Persist => shotFile == null || demoPersist;   // 確認用のデモ実行ではセーブしない
    private bool demoPersist;
    private float saveTimer;
    private bool saveFailed;
    private int lastViolations, lastCrashes, lastToll;
    private bool clearRecorded;
    private double lastStepDist;

    private void LoadSave()
    {
        if (!Persist) return;
        save = SaveData.Load();
        foreach (var (k, v) in save.Stamps) stamps[k] = v;
        destroyed = save.Destroyed;
        if (Enum.TryParse(save.Vehicle, out VehicleKind kind) && Array.IndexOf(PlayerKinds, kind) >= 0) playerKind = kind;
        Audio.BgmOn = save.Bgm;
        Audio.SfxOn = save.Sfx;
        Audio.MasterVolume = Math.Clamp(save.MasterVolume, 0f, 1f);
        Audio.BgmVolume = Math.Clamp(save.BgmVolume, 0f, 1f);
        Audio.SfxVolume = Math.Clamp(save.SfxVolume, 0f, 1f);
        if (!demoSpeedLimitSet) freeSpeedLimit = save.FreeSpeedLimit;
        if (!demoMt) manualTransmission = save.ManualTransmission;
        if (!string.IsNullOrWhiteSpace(save.PlayerName))
            playerName = save.PlayerName.Trim()[..Math.Min(save.PlayerName.Trim().Length, Multiplayer.RoomProtocol.MaxNameLength)];
        playerColorIndex = Math.Clamp(save.PlayerColorIndex, 0, Multiplayer.RoomProtocol.ColorCount - 1);
    }

    private void SaveNow()
    {
        if (!Persist) return;
        save.Stamps = new Dictionary<string, double>(stamps);
        save.Destroyed = destroyed;
        save.Vehicle = playerKind.ToString();
        save.Bgm = Audio.BgmOn;
        save.Sfx = Audio.SfxOn;
        save.MasterVolume = Audio.MasterVolume;
        save.BgmVolume = Audio.BgmVolume;
        save.SfxVolume = Audio.SfxVolume;
        save.FreeSpeedLimit = freeSpeedLimit;
        save.ManualTransmission = manualTransmission;
        save.PlayerName = playerName;
        save.PlayerColorIndex = playerColorIndex;
        if (freeRoam && free != null && !title)
        {
            save.FreeX = free.PX;
            save.FreeZ = free.PZ;
            save.FreeHeading = onMoon ? earthHeading : heading;
        }
        if (!title && !freeRoam)
            save.Tour = game.Cleared ? null : game.CaptureTour(playerKind.ToString());
        saveFailed = !save.Save();
        saveTimer = 0;
    }

    /// <summary>日本一周を達成したら記録を残す。</summary>
    private void RecordClear()
    {
        double minutes = game.GameMinutes - game.StartMinutes;
        bool best = save.BestTourMinutes <= 0 || minutes < save.BestTourMinutes;
        save.TourClears++;
        if (best) save.BestTourMinutes = minutes;
        if (save.BestTourCost <= 0 || game.TotalPaid < save.BestTourCost) save.BestTourCost = game.TotalPaid;
        if (best) game.AddLog("自己ベスト更新！");
        SaveNow();
    }

    private void HandleAudioKeys()
    {
        if (Raylib.IsKeyPressed(KeyboardKey.F2)) ToggleBgm();
        if (Raylib.IsKeyPressed(KeyboardKey.F3)) ToggleSfx();
        if (Raylib.IsKeyPressed(KeyboardKey.F4)) ToggleFreeSpeedLimit();
    }

    private void ToggleBgm()
    {
        Audio.BgmOn = !Audio.BgmOn;
        if (!title) game.AddLog(Audio.BgmOn ? "BGM：ON" : "BGM：OFF");
        SaveNow();
    }

    private void ToggleSfx()
    {
        Audio.SfxOn = !Audio.SfxOn;
        if (!title) game.AddLog(Audio.SfxOn ? "効果音：ON" : "効果音：OFF");
        SaveNow();
    }

    private void ToggleFreeSpeedLimit()
    {
        freeSpeedLimit = !freeSpeedLimit;
        Audio.Play(Audio.Select, 0.8f);
        if (!title)
        {
            if (freeRoam)
            {
                float cap = FreeSpeedCapKmh(playerKind, freeOnWater);
                game.AddLog(freeSpeedLimit
                    ? $"速度上限：ON（{VehicleName(playerKind)} 上限 {cap:0} km/h）"
                    : "速度上限：OFF（無制限）");
            }
            else
            {
                game.AddLog(freeSpeedLimit ? "フリーモード速度上限：ON（次回適用）" : "フリーモード速度上限：OFF（無制限）");
            }
        }
        SaveNow();
    }

    /// <summary>毎フレーム：エンジン音・足音・BGM・ゲーム中の出来事の音・自動セーブ。</summary>
    private void UpdateSound(float dt)
    {
        bool driving = !settingsOpen && spaceTravel == null && !title && !bigMap && !stampBook && fade < 0.9f;
        Audio.Active = driving;
        Audio.Kind = playerKind;
        Audio.Kmh = game.OnFerry ? 0 : CurrentKmh;
        Audio.Throttle = Raylib.IsKeyDown(KeyboardKey.Up) || Raylib.IsKeyDown(KeyboardKey.W) ? 1 : 0;
        Audio.Rpm = engineRpm;
        Audio.RevLimiting = revLimiting;
        Audio.Drifting = isDrifting;
        Audio.Altitude = freeRoam ? altitude : 0;
        Audio.OnWater = freeRoam ? freeOnWater : pstate == PlayerState.Water;

        // ひづめ・足音：一定の距離を進むごとに鳴らす
        if (driving && playerKind is VehicleKind.Horse or VehicleKind.Hikyaku && Math.Abs(CurrentKmh) > 1)
        {
            bool horse = playerKind == VehicleKind.Horse;
            double dist = freeRoam ? animDist : playerS;
            double stride = horse ? 3.2 : 2.4;
            float[] beats = horse ? new[] { 0f, 0.12f, 0.5f, 0.62f } : new[] { 0f, 0.5f };
            double a = lastStepDist / stride, b = dist / stride;
            if (b - a > 2) a = b - 2;
            for (double c = Math.Floor(a); c <= b; c++)
                foreach (float beat in beats)
                {
                    double at = c + beat;
                    if (at > a && at <= b) Audio.Step(horse);
                }
            lastStepDist = dist;
        }
        else lastStepDist = freeRoam ? animDist : playerS;

        // ゲームの中で起きたこと（違反・事故・料金・達成）に音をつける
        if (!title)
        {
            if (game.Violations > lastViolations) Audio.Play(Audio.Siren, 0.8f);
            if (game.Crashes > lastCrashes) Audio.Play(Audio.Crash);
            if (game.TollPaid > lastToll && !freeRoam) Audio.Play(Audio.Etc, 0.6f);
            if (game.Cleared && !clearRecorded)
            {
                clearRecorded = true;
                Audio.Play(Audio.Fanfare);
                RecordClear();
            }
        }
        lastViolations = game.Violations;
        lastCrashes = game.Crashes;
        lastToll = game.TollPaid;

        Audio.SetBgm(title ? 0 : freeRoam ? 1 : 0);
        Audio.Update();

        saveTimer += dt;
        if (saveTimer > 30 && (!title || saveFailed)) SaveNow();
    }

    /// <summary>エフェクトに合わせた効果音。</summary>
    private static void FxSound(FxKind kind, double distance, float size)
    {
        switch (kind)
        {
            case FxKind.Fire: Audio.PlayAt(Audio.Explosion, distance, Math.Min(1, size / 1.2f)); break;
            case FxKind.Splash: Audio.PlayAt(Audio.Splash, distance, Math.Min(1, size / 2f)); break;
            case FxKind.Dust: Audio.PlayAt(Audio.Thud, distance, Math.Min(1, size / 1.5f)); break;
        }
    }
}
