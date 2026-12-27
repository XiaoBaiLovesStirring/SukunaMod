using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Linq;
using Engine;
using Engine.Graphics;
using Engine.Audio;
using Engine.Input;
using Engine.Media;
using GameEntitySystem;
using WorldCutCell = Game.SukunaFxSystem.WorldCutCell;

namespace Game {
    /// <summary>独立 SukunaMod 总控：单根2D手指双通道吞噬、20根觉醒、动态键位、6大加粗术式、领域展开·伏魔御厨子。</summary>
    public static partial class SukunaSystem {
        public const float MaxCurse = 10000f;
        public const int MaxFingers = 20;
        public const float DomainDuration = 11f;
        public const float DomainCost = 2000f;
        public const float DomainShrineBehind = 19.5f;
        public const float DomainShrineScale = 0.86f;
        public const float DomainCooldownMax = 18f;
        public const float DomainRadius = 26f;

        /// <summary>严格互斥的觉醒身份：任何时刻只能为 None / Sukuna / Gojo 之一。</summary>
        public enum CursedIdentity { None = 0, Sukuna = 1, Gojo = 2 }
        /// <summary>激活中领域实例的归属类型：只有 MalevolentShrine 才允许神龛/斩击/宿傩领域BGM。</summary>
        public enum DomainType { None = 0, MalevolentShrine = 1, UnlimitedVoid = 2 }
        public static CursedIdentity Identity { get; private set; } = CursedIdentity.None;
        public static bool IsSukunaAwakened => Identity == CursedIdentity.Sukuna;
        public static bool IsGojoAwakened => Identity == CursedIdentity.Gojo;
        public static DomainType SukunaDomainType = DomainType.None;
        public static DomainType GojoDomainType = DomainType.None;
        public static int ConsumedFingers;
        public static float Curse;
        public static int SelectedSkill;
        public static bool HoldingFinger;
        public static bool HoldingCleanseFruit;
        public static bool HoldingSixEyes;
        public static float FlashTimer;
        public static float AwakenFlashTimer;
        public static float AwakenFlashMax = 2.2f;
        public static float SpaceFlashTimer;
        public static float ShakeTimer;
        public static float ToastTimer;
        public static string ToastText = "";
        public static float BigTitleTimer, BigTitleMax = 2.6f;
        public static string BigTitle = "", BigSub = "";
        public static float CastAnimTimer;
        public static int CastAnimType;
        public static float EatHoldTimer;
        public static float DomainTimer, DomainCooldown;
        public static bool IsDomainActive => DomainTimer > 0f && SukunaDomainType == DomainType.MalevolentShrine;
        public static SukunaFxSystem Fx;
        public static SukunaHudWidget Hud;

        static Project s_boundProject;
        static Texture2D s_texCleave, s_texDismantle, s_texWorld, s_texShrine, s_texShrineAtlas, s_texDomainRing, s_texFinger, s_texSliceAtlas, s_texCap;
        static Texture2D s_texCleanseFruit, s_texSixEyes;
        static StreamingSound s_domainMusic;
        static float s_saveCooldown;
        static float s_smoothedFps;
        static List<Vector3> s_pendingClears = new List<Vector3>();
        static float s_pendingClearTimer;
        static WorldCutJob s_worldJob;
        static readonly Dictionary<long, List<PendingCutPlane>> s_pendingChunkPlanes = new();
        static readonly Dictionary<int, long> s_entityBisectMs = new();
        static bool s_stateLoaded;
        static float s_gameDt = 0.016f;
        static bool s_fingerCursorShown;
        static int s_lastEatFrame = -1;
        static long s_lastEatMs;
        static readonly Dictionary<string, string> s_soundCache = new();

        // 领域展开状态
        static Vector3 s_domainCenter;
        static float s_domainGroundY;
        static float s_domainCarveTick, s_domainSlashTick, s_domainMobTick, s_domainRingTick;
        static float s_shrineWatchTimer, s_lastShrineLogYaw;
        static List<Vector2> s_domainCols;
        static int s_domainColIdx, s_domainCarvedCells;
        static float s_domainCarveLogTimer;
        static float s_domainDamageLogTimer;

        public static readonly string[] SkillNames = {
            "1. 捌  Cleave", "2. 解  Dismantle", "3. 连续解  Rapid Dismantle",
            "4. 连续捌  Rapid Cleave", "5. 网格斩  Grid Cleave", "6. 空间斩  World Cutting Slash"
        };
        public static readonly string[] SkillShortNames = { "捌", "解", "连续解", "连续捌", "网格斩", "空间斩" };
        // 终版数值：捌20 / 解20 / 连续解280 / 连续捌280 / 网格斩1800(未改) / 空间斩1800
        public static readonly float[] SkillCosts = { 20f, 20f, 280f, 280f, 1800f, 1800f };

        static uint s_rng = 0x9E3779B9u;
        public static float Rnd01() {
            s_rng ^= s_rng << 13; s_rng ^= s_rng >> 17; s_rng ^= s_rng << 5;
            return (s_rng & 0xFFFFFFu) / 16777216f;
        }
        static int RndInt(int n) => n <= 0 ? 0 : (int)(Rnd01() * n);
        public static float Rnd(float a, float b) => a + Rnd01() * (b - a);

        static string StatePathLegacy => Path.Combine(Directory.GetCurrentDirectory(), "YSm", "sukuna_state.txt");
        static string s_stateFilePath;
        static string s_stateWorldDir;
        static Project s_stateProject;
        static bool s_stateWorldResolved;
        static int s_localPlayerIndex;
        static string s_lastSaveLogSig = "";
        static long s_lastSaveLogMs;
        public static string StatePath => !string.IsNullOrEmpty(s_stateFilePath) ? s_stateFilePath : StatePathLegacy;

        public static Texture2D FingerIcon { get { try { var pj = GameManager.Project; if (pj != null) EnsureAssets(pj); } catch { } return s_texFinger; } }
        public static Texture2D CleanseFruitIcon { get { try { var pj = GameManager.Project; if (pj != null) EnsureAssets(pj); } catch { } return s_texCleanseFruit; } }
        public static Texture2D SixEyesIcon { get { try { var pj = GameManager.Project; if (pj != null) EnsureAssets(pj); } catch { } return s_texSixEyes; } }
        public static Texture2D GetTex(params string[] names) {
            foreach (string n in names) {
                try { Texture2D t = ContentManager.Get<Texture2D>(n); if (t != null) return t; } catch { }
            }
            return null;
        }

        static string SafeSystemPath(string path) {
            try { return Storage.GetSystemPath(path); } catch { return path; }
        }

        static int GetLocalPlayerIndex(Project project) {
            try {
                var players = project?.FindSubsystem<SubsystemPlayers>(false);
                if (players != null) {
                    if (players.ComponentPlayers.Count > 0 && players.ComponentPlayers[0].PlayerData != null) {
                        return players.ComponentPlayers[0].PlayerData.PlayerIndex;
                    }
                    if (players.m_playersData != null && players.m_playersData.Count > 0) {
                        return players.m_playersData[0].PlayerIndex;
                    }
                }
            } catch { }
            return 0;
        }

        static string ResolveStatePath(Project project, int playerIndex) {
            string worldDir = null;
            try { worldDir = project?.FindSubsystem<SubsystemGameInfo>(false)?.DirectoryName; } catch { }
            if (!string.IsNullOrEmpty(worldDir)) {
                s_stateWorldDir = worldDir;
                s_stateWorldResolved = true;
                s_stateFilePath = Storage.CombinePaths(worldDir, $"SukunaMod_state_{playerIndex}.txt");
            } else {
                s_stateWorldResolved = false;
            }
            return !string.IsNullOrEmpty(s_stateFilePath) ? s_stateFilePath : StatePathLegacy;
        }

        static void TryLoadState(Project project, bool force) {
            if (!force && s_stateLoaded) return;
            try {
                int idx = GetLocalPlayerIndex(project);
                s_localPlayerIndex = idx;
                string path = ResolveStatePath(project, idx);
                bool exists = false;
                string raw = null;
                if (s_stateWorldResolved) {
                    try {
                        exists = Storage.FileExists(path);
                        if (exists) raw = Storage.ReadAllText(path);
                    } catch { exists = false; }
                }
                if (!exists && File.Exists(StatePathLegacy)) {
                    raw = File.ReadAllText(StatePathLegacy);
                    exists = true;
                    path = StatePathLegacy;
                }
                if (!exists) {
                    Identity = CursedIdentity.None;
                    ConsumedFingers = 0; Curse = 0f; SelectedSkill = 0;
                    ResetGojoFields();
                    s_stateLoaded = true;
                    Log.Information($"[Sukuna][Persist] 读取：未找到存档文件，按旧存档兼容默认 ConsumedFingers=0/20 IsSukunaAwakened=False SelectedSkill=0 path={path} sys={SafeSystemPath(path)}");
                    SaveState(true);
                    return;
                }
                int fingers = 0, selected = 0, gskill = 0, ginf = 0;
                bool awake = false, gawake = false;
                string identityRaw = null;
                float curse = 0f, gcurse = 0f;
                foreach (string line in raw.Split('\n')) {
                    string line2 = line.Trim();
                    string[] kv = line2.Split('=', 2);
                    if (kv.Length != 2) continue;
                    string k = kv[0].Trim(), v = kv[1].Trim();
                    if (k == "ConsumedFingers") int.TryParse(v, out fingers);
                    else if (k == "IsSukunaAwakened") bool.TryParse(v, out awake);
                    else if (k == "Curse") float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out curse);
                    else if (k == "SelectedSkill") int.TryParse(v, out selected);
                    else if (k == "GojoAwakened") bool.TryParse(v, out gawake);
                    else if (k == "GojoCurse") float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out gcurse);
                    else if (k == "GojoSelectedSkill") int.TryParse(v, out gskill);
                    else if (k == "GojoInfinityMode") int.TryParse(v, out ginf);
                    else if (k == "Identity") identityRaw = v;
                }
                // 单一身份读取：新存档读 Identity；旧存档双布尔兼容并强制互斥（宿傩优先于五条悟，绝不同时成立）
                CursedIdentity loadedId = CursedIdentity.None;
                if (!string.IsNullOrEmpty(identityRaw) && Enum.TryParse(identityRaw, true, out CursedIdentity parsedId)) loadedId = parsedId;
                else if (awake) loadedId = CursedIdentity.Sukuna;
                else if (gawake) loadedId = CursedIdentity.Gojo;
                Identity = loadedId;
                if (Identity == CursedIdentity.Sukuna) {
                    ConsumedFingers = MaxFingers;
                    Curse = MathUtils.Clamp(curse, 0f, MaxCurse);
                    if (Curse <= 1000f) Curse = MaxCurse;
                    SelectedSkill = MathUtils.Clamp(selected, 0, SkillNames.Length - 1);
                    GojoCurse = 0f; GojoSelectedSkill = 0; GojoInfinityMode = 0;
                } else if (Identity == CursedIdentity.Gojo) {
                    ConsumedFingers = 0; Curse = 0f; SelectedSkill = 0;
                    GojoCurse = MathUtils.Clamp(gcurse, 0f, GojoMaxCurse);
                    if (GojoCurse <= 1f) GojoCurse = GojoMaxCurse;
                    GojoSelectedSkill = MathUtils.Clamp(gskill, 0, GojoSkillNames.Length - 1);
                    GojoInfinityMode = MathUtils.Clamp(ginf, 0, 2);
                } else {
                    ConsumedFingers = MathUtils.Clamp(fingers, 0, MaxFingers - 1);
                    Curse = 0f; SelectedSkill = 0; GojoCurse = 0f; GojoSelectedSkill = 0; GojoInfinityMode = 0;
                }
                s_stateLoaded = true;
                Log.Information($"[Sukuna][Persist] 读取成功 path={path} sys={SafeSystemPath(path)} identity={Identity}(legacyAwake={awake},legacyGojo={gawake}) fingers={ConsumedFingers}/20 selected={SelectedSkill} curse={Curse:0} gojoCurse={GojoCurse:0} gojoSkill={GojoSelectedSkill} infinity={GojoInfinityMode}");
                if (s_stateWorldResolved && path != s_stateFilePath) {
                    Log.Information($"[Sukuna][Persist] 旧存档迁移到世界目录文件：{s_stateFilePath} sys={SafeSystemPath(s_stateFilePath)}");
                    SaveState(true);
                }
            } catch (Exception e) {
                s_stateLoaded = true;
                Log.Warning("[Sukuna][Persist] 读取失败（已使用默认值不崩溃）：" + e.Message);
            }
        }

        public static void LoadState() {
            TryLoadState(GameManager.Project ?? s_stateProject, true);
        }

        public static void EnsureStateLoaded(Project project) {
            try {
                if (project == null) return;
                int idx = GetLocalPlayerIndex(project);
                string worldDir = null;
                try { worldDir = project.FindSubsystem<SubsystemGameInfo>(false)?.DirectoryName; } catch { }
                bool need = !s_stateLoaded || s_stateProject != project || s_localPlayerIndex != idx
                    || (!s_stateWorldResolved && !string.IsNullOrEmpty(worldDir));
                if (need) {
                    s_stateProject = project;
                    TryLoadState(project, true);
                }
            } catch { }
        }

        public static void SaveState(bool forceLog = false) {
            try {
                Project pj = GameManager.Project ?? s_stateProject;
                int idx = pj != null ? GetLocalPlayerIndex(pj) : s_localPlayerIndex;
                s_localPlayerIndex = idx;
                string path = ResolveStatePath(pj, idx);
                string txt = $"Version=4\nIdentity={Identity}\nConsumedFingers={ConsumedFingers}\nIsSukunaAwakened={IsSukunaAwakened}\nCurse={Curse:0.##}\nSelectedSkill={SelectedSkill}\nGojoAwakened={IsGojoAwakened}\nGojoCurse={GojoCurse:0.##}\nGojoSelectedSkill={GojoSelectedSkill}\nGojoInfinityMode={GojoInfinityMode}\nPlayerIndex={idx}\nSavedAt={DateTime.Now:yyyy-MM-dd HH:mm:ss}\n";
                if (s_stateWorldResolved && path == s_stateFilePath) {
                    Storage.CreateDirectory(s_stateWorldDir);
                    Storage.WriteAllText(path, txt);
                } else {
                    string dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.WriteAllText(path, txt);
                }
                // 同步镜像一份旧路径，保证旧版本/回退可用
                try {
                    if (path != StatePathLegacy) {
                        string d2 = Path.GetDirectoryName(StatePathLegacy);
                        if (!string.IsNullOrEmpty(d2)) Directory.CreateDirectory(d2);
                        File.WriteAllText(StatePathLegacy, txt);
                    }
                } catch { }
                string sig = $"{Identity}|{ConsumedFingers}|{SelectedSkill}|{GojoSelectedSkill}|{GojoInfinityMode}";
                long now = Environment.TickCount64;
                if (forceLog || sig != s_lastSaveLogSig || now - s_lastSaveLogMs > 15000) {
                    s_lastSaveLogSig = sig;
                    s_lastSaveLogMs = now;
                    Log.Information($"[Sukuna][Persist] 保存成功 path={path} sys={SafeSystemPath(path)} identity={Identity} fingers={ConsumedFingers}/20 selected={SelectedSkill} curse={Curse:0} gojoCurse={GojoCurse:0} bytes={txt.Length}");
                }
            } catch (Exception e) {
                Log.Warning("[Sukuna][Persist] 保存失败（不崩溃）：" + e.Message);
            }
        }

        public static void OnProjectDisposed() {
            try { SaveState(true); } catch { }
            Reset();
        }

        public static void OnPlayerSpawned(ComponentPlayer player, Vector3 position) {
            try {
                if (player == null || player.Project == null) return;
                EnsureStateLoaded(player.Project);
                int idx = player.PlayerData != null ? player.PlayerData.PlayerIndex : 0;
                Log.Information($"[Sukuna][Persist] 玩家出生/重载恢复：PlayerIndex={idx} fingers={ConsumedFingers}/20 awakened={IsSukunaAwakened} selected={SelectedSkill} curse={Curse:0} gojo={IsGojoAwakened} gojoCurse={GojoCurse:0}");
                if (IsSukunaAwakened || IsGojoAwakened) {
                    SukunaBody.OnAwakened(player);
                }
            } catch { }
        }

        public static void Reset() {
            SukunaBody.Reset();
            s_worldJob = null; s_pendingChunkPlanes.Clear(); s_entityBisectMs.Clear();
            StopDomainMusic(); s_pendingClears.Clear(); s_pendingClearTimer = 0f; s_boundProject = null; Fx = null; Hud = null; s_stateLoaded = false;
            s_stateFilePath = null; s_stateWorldDir = null; s_stateWorldResolved = false; s_stateProject = null; s_lastSaveLogSig = ""; s_lastSaveLogMs = 0;
            s_texCleave = s_texDismantle = s_texWorld = s_texShrine = s_texShrineAtlas = s_texDomainRing = s_texFinger = s_texSliceAtlas = s_texCap = s_texCleanseFruit = s_texSixEyes = null;
            Identity = CursedIdentity.None; SukunaDomainType = DomainType.None; GojoDomainType = DomainType.None;
            ConsumedFingers = 0; Curse = 0; SelectedSkill = 0;
            ResetGojoFields();
            ResetGojoRuntime();
            HoldingFinger = false; HoldingCleanseFruit = false; HoldingSixEyes = false; FlashTimer = AwakenFlashTimer = SpaceFlashTimer = ShakeTimer = ToastTimer = CastAnimTimer = EatHoldTimer = 0f;
            DomainTimer = DomainCooldown = 0f; s_domainCols = null; s_domainColIdx = 0;
            ToastText = ""; CastAnimType = 0; BigTitle = ""; BigSub = ""; BigTitleTimer = 0f; s_fingerCursorShown = false;
            s_soundCache.Clear();
        }

        static void EnsureAssets(Project project) {
            if (s_texCleave == null) s_texCleave = GetTex("Sukuna/textures/misc/slash_cleave", "Sukuna/textures/misc/slash_cleave.png");
            if (s_texDismantle == null) s_texDismantle = GetTex("Sukuna/textures/misc/slash_dismantle", "Sukuna/textures/misc/slash_dismantle.png");
            if (s_texWorld == null) s_texWorld = GetTex("Sukuna/textures/misc/slash_world", "Sukuna/textures/misc/slash_world.png");
            // 优先加载由所给神龛图集拼装的高清透明 2D 神龛立绘；加载后按单张 Billboard 渲染
            if (s_texShrine == null) s_texShrine = GetTex("Sukuna/textures/entity/shrine_billboard", "Sukuna/textures/entity/shrine_billboard.png");
            // 宿傩专属【伏魔御厨子】神龛图集（四眼骨颅/獠牙巨口/黑红漆木/骨白/血咒法阵）
            if (s_texShrineAtlas == null) s_texShrineAtlas = GetTex("Sukuna/textures/entity/sukuna_shrine_atlas", "Sukuna/textures/entity/sukuna_shrine_atlas.png");
            if (s_texShrineAtlas == null) s_texShrineAtlas = GetTex("Sukuna/textures/entity/malevolent_shrine_refined", "Sukuna/textures/entity/malevolent_shrine_refined.png");
            if (s_texDomainRing == null) s_texDomainRing = GetTex("Sukuna/textures/misc/domain_ring", "Sukuna/textures/misc/domain_ring.png");
            if (s_texFinger == null) s_texFinger = GetTex("Sukuna/textures/item/finger", "Sukuna/textures/item/finger.png");
            if (s_texCleanseFruit == null) s_texCleanseFruit = GetTex("Sukuna/textures/item/cleanse_fruit", "Sukuna/textures/item/cleanse_fruit.png");
            if (s_texSixEyes == null) s_texSixEyes = GetTex("Sukuna/textures/item/six_eyes", "Sukuna/textures/item/six_eyes.png");
            if (s_texCap == null) s_texCap = GetTex("Sukuna/textures/misc/slice_cap", "Sukuna/textures/misc/slice_cap.png");
            try {
                // 方块主图集（完整方块贴图，含 granite 等静态方块）；AnimatedBlocksTexture 仅含动态贴图，不能用于剖切半块
                if (s_texSliceAtlas == null) s_texSliceAtlas = BlocksTexturesManager.DefaultBlocksTexture;
            } catch { }
        }

        public static void PlaySnd(string key, float vol = 1f, float pitch = 1f, float delay = 0f) {
            try {
                Project project = GameManager.Project;
                if (project == null) return;
                // 无音频设备（无头/静音环境）时直接静默，避免加载或播放触发 OPENAL ERROR
                if (!Mixer.m_isInitialized || SettingsManager.SoundsVolume <= 0f) return;
                SubsystemAudio audio = project.FindSubsystem<SubsystemAudio>(false);
                if (audio == null) return;
                if (!s_soundCache.TryGetValue(key, out string resolved)) {
                    resolved = null;
                    string[] cands = {
                        "Sukuna/sounds/sukuna/" + key, "Sukuna/sounds/sukuna/" + key + ".ogg",
                        "Sukuna/sounds/" + key, "Sukuna/sounds/" + key + ".ogg"
                    };
                    foreach (string n in cands) {
                        try { if (ContentManager.Get<SoundBuffer>(n) != null) { resolved = n; break; } } catch { }
                    }
                    s_soundCache[key] = resolved;
                }
                if (!string.IsNullOrEmpty(resolved)) audio.PlaySound(resolved, MathUtils.Clamp(vol, 0f, 1f), pitch, 0f, MathUtils.Clamp(delay, 0f, 2f));
            } catch { }
        }

        /// <summary>领域展开：以 StreamingSound 流式分块解码播放领域 BGM（避免把整段 PCM 一次性塞入内存），结束/重置时释放。</summary>
        public static void PlayDomainMusic(DomainType domainType) {
            if (domainType != DomainType.MalevolentShrine) {
                // 严格音频隔离：无量空处绝不播放宿傩 45MB 领域 BGM，仅使用吟唱/结界音效
                Log.Information($"[Jujutsu][Audio] 领域={domainType}：已阻止加载宿傩领域BGM（domain_bgm），无量空处仅播自身吟唱/结界音效。");
                return;
            }
            try {
                StreamingSource src = null;
                foreach (string n in new[] { "Sukuna/sounds/sukuna/domain_bgm", "Sukuna/sounds/sukuna/domain_bgm.ogg" }) {
                    try { src = ContentManager.Get<StreamingSource>(n); if (src != null) break; } catch { }
                }
                if (src == null) { Log.Warning("[Sukuna] 领域音乐 StreamingSource 未找到：domain_bgm"); return; }
                src = src.Duplicate();
                Log.Information($"[Sukuna][Audio] 伏魔御厨子专属领域BGM流式解码启动（仅 DomainType=MalevolentShrine 允许）：bytes={src.BytesCount} channels={src.ChannelsCount} freq={src.SamplingFrequency}");
                if (!Mixer.m_isInitialized || SettingsManager.SoundsVolume <= 0f) {
                    Log.Information("[Sukuna] 当前环境无音频设备：已跳过实际输出，流式资源与释放流程保持就绪。");
                    try { src.Dispose(); } catch { }
                    return;
                }
                StopDomainMusic();
                s_domainMusic = new StreamingSound(src, 0.9f, 1f, 0f, false, true, 1f);
                s_domainMusic.Play();
            } catch (Exception e) { Log.Warning("[Sukuna] 领域音乐流式播放失败：" + e.Message); }
        }

        public static void StopDomainMusic() {
            try {
                if (s_domainMusic != null) {
                    s_domainMusic.Stop();
                    s_domainMusic.Dispose();
                    s_domainMusic = null;
                    Log.Information("[Sukuna][Audio] 领域音乐已停止并释放流式资源。");
                }
            } catch { s_domainMusic = null; }
        }

        // 最终定稿：清理全部屏幕横幅/弹窗/大字/提示框，仅写日志，HUD 只保留左下角咒力条
        public static void Toast(string text, float time = 2.2f) { ToastText = ""; ToastTimer = 0f; }
        public static void BigMsg(string title, string sub, float time = 2.6f) { BigTitle = ""; BigSub = ""; BigTitleTimer = 0f; }
        public static void Msg(ComponentGui gui, string text, Color? color = null) {
            try { if (!string.IsNullOrEmpty(text)) Log.Information("[Sukuna] " + text); } catch { }
        }

        // 设置项切换提示：设置界面操作时给玩家一条短提示（不恢复常驻 HUD，仅瞬时提示）
        public static void NotifySettingChanged(string text) {
            try {
                Log.Information("[Sukuna][Settings] " + text);
                Project project = GameManager.Project;
                ComponentPlayer p = project != null ? GetPlayer(project) : null;
                if (p?.ComponentGui != null) {
                    try { p.ComponentGui.DisplaySmallMessage(text, new Color(235, 240, 255), true, false); } catch { }
                }
                OnDestructionToggleChanged(SukunaConfig.AllowTechniqueBlockDestruction);
            } catch { }
        }

        public static void OnDestructionToggleChanged(bool enabled) {
            if (!enabled) {
                Log.Information("[Sukuna][Settings] 方块破坏开关关闭：小技能与普通攻击停止破坏方块；仅大技能与领域继续破块（网格斩/空间斩/伏魔御厨子/长按大苍/150%大茈/无量空处），空间斩批处理不受影响。");
            } else {
                Log.Information("[Sukuna][Settings] 方块破坏开关开启：宿傩与五条悟全部技能（解/捌/连续解/连续捌/苍/赫/小茈/大苍/大茈/网格斩/空间斩/领域）均可正常破坏方块。");
            }
        }

        static void TriggerYsmPose(string pose, float duration) {
            try {
                foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies()) {
                    Type t = asm.GetType("Game.WineFoxAnimator", false);
                    if (t == null) continue;
                    MethodInfo m = t.GetMethod("TriggerSkillPose", BindingFlags.Public | BindingFlags.Static);
                    if (m != null) { m.Invoke(null, new object[] { pose, duration }); return; }
                }
            } catch { }
        }

        public static ComponentPlayer GetPlayer(Project project) {
            var players = project.FindSubsystem<SubsystemPlayers>(false);
            if (players == null || players.ComponentPlayers.Count == 0) return null;
            return players.ComponentPlayers[0];
        }

        static bool IsFingerValue(int value) {
            int c = Terrain.ExtractContents(value);
            if (c <= 0 || c >= BlocksManager.Blocks.Length) return false;
            return BlocksManager.Blocks[c] is SukunaFingerBlock;
        }

        static bool IsHoldingFinger(ComponentPlayer player, out int slot, out int value) {
            slot = -1; value = 0;
            var inv = player.ComponentMiner?.Inventory;
            if (inv == null) return false;
            slot = inv.ActiveSlotIndex;
            value = inv.GetSlotValue(slot);
            return IsFingerValue(value);
        }

        static bool IsCleanseValue(int value) {
            int c = Terrain.ExtractContents(value);
            if (c <= 0 || c >= BlocksManager.Blocks.Length) return false;
            return BlocksManager.Blocks[c] is SukunaCleanseFruitBlock;
        }
        static bool IsSixEyesValue(int value) {
            int c = Terrain.ExtractContents(value);
            if (c <= 0 || c >= BlocksManager.Blocks.Length) return false;
            return BlocksManager.Blocks[c] is SukunaSixEyesBlock;
        }
        static bool IsHoldingCleanseFruit(ComponentPlayer player, out int slot) {
            slot = -1;
            var inv = player?.ComponentMiner?.Inventory;
            if (inv == null) return false;
            slot = inv.ActiveSlotIndex;
            return IsCleanseValue(inv.GetSlotValue(slot));
        }
        static bool IsHoldingSixEyes(ComponentPlayer player, out int slot) {
            slot = -1;
            var inv = player?.ComponentMiner?.Inventory;
            if (inv == null) return false;
            slot = inv.ActiveSlotIndex;
            return IsSixEyesValue(inv.GetSlotValue(slot));
        }

        public static void OnProjectLoaded(Project project) {
            s_stateLoaded = false;
            s_worldJob = null;
            s_pendingChunkPlanes.Clear();
            s_entityBisectMs.Clear();
            s_stateProject = project;
            s_stateFilePath = null; s_stateWorldDir = null; s_stateWorldResolved = false;
            s_lastSaveLogSig = ""; s_lastSaveLogMs = 0;
            SukunaBody.Reset();
            LoadState();
            EnsureAssets(project);
            SukunaConfig.Load();
        }

        public static void SubsystemUpdate(SubsystemUpdate subsystemUpdate, float dt) {
            Project project = GameManager.Project;
            if (project == null) return;
            EnsureStateLoaded(project);
            EnsureAssets(project);
            if (s_boundProject != project || Fx == null) {
                var particles = project.FindSubsystem<SubsystemParticles>(false);
                if (particles != null) {
                    Fx = new SukunaFxSystem();
                    try { particles.AddParticleSystem(Fx, true); } catch { }
                    s_boundProject = project;
                }
            }
            if (dt > 1e-4f) { float inst = 1f / dt; s_smoothedFps = s_smoothedFps <= 0f ? inst : s_smoothedFps * 0.9f + inst * 0.1f; }
            float d = MathUtils.Clamp(dt, 0f, 0.1f);
            s_gameDt = d;
            if (s_pendingClearTimer > 0f) {
                s_pendingClearTimer -= d;
                if (s_pendingClearTimer <= 0f && s_pendingClears.Count > 0) {
                    try {
                        var terrain2 = project.FindSubsystem<SubsystemTerrain>(false);
                        if (terrain2 != null) {
                            var tc = new HashSet<TerrainChunk>();
                            for (int i = 0; i < s_pendingClears.Count; i++) {
                                Vector3 p = s_pendingClears[i];
                                FastClearCell(terrain2, (int)p.X, (int)p.Y, (int)p.Z, tc, true);
                            }
                            CommitFastClear(terrain2, tc);
                            Log.Information($"[Sukuna] 空间斩延迟地形清除完成：{s_pendingClears.Count} 格，涉及 {tc.Count} 个区块");
                        }
                    } catch { }
                    s_pendingClears.Clear();
                }
            }
            FlashTimer = MathF.Max(0f, FlashTimer - d);
            AwakenFlashTimer = MathF.Max(0f, AwakenFlashTimer - d);
            SpaceFlashTimer = MathF.Max(0f, SpaceFlashTimer - d);
            ShakeTimer = MathF.Max(0f, ShakeTimer - d);
            ToastTimer = MathF.Max(0f, ToastTimer - d);
            BigTitleTimer = MathF.Max(0f, BigTitleTimer - d);
            CastAnimTimer = MathF.Max(0f, CastAnimTimer - d);
            if (DomainCooldown > 0f) DomainCooldown = MathF.Max(0f, DomainCooldown - d);
            TickJujutsuStatus(d);
            if (IsSukunaAwakened && !IsDomainClashActive && SuperMeltdownTimer <= 0f)
                Curse = MathF.Min(MaxCurse, Curse + d * (IsDomainActive ? 30f : 240f));
            s_saveCooldown -= d;
            if (s_saveCooldown <= 0f) { s_saveCooldown = 5f; SaveState(); }

            ComponentPlayer player = GetPlayer(project);
            if (player == null) { HoldingFinger = false; HoldingCleanseFruit = false; HoldingSixEyes = false; return; }
            bool holding = IsHoldingFinger(player, out int slot, out int fingerValue);
            HoldingFinger = holding;
            HoldingCleanseFruit = false; HoldingSixEyes = false;
            if (IsHoldingCleanseFruit(player, out _)) HoldingCleanseFruit = true;
            else if (IsHoldingSixEyes(player, out _)) HoldingSixEyes = true;
            if (holding && !IsSukunaAwakened) {
                bool rightOnce = false, rightHeld = false;
                try { rightOnce = Mouse.IsMouseButtonDownOnce(MouseButton.Right); rightHeld = Mouse.IsMouseButtonDown(MouseButton.Right); } catch { }
                EatHoldTimer = MathF.Max(0f, EatHoldTimer - d);
                if (rightOnce) EatOneFinger(player, slot);
                else if (rightHeld && EatHoldTimer <= 0f) { EatHoldTimer = 0.13f; EatOneFinger(player, slot); }
            } else EatHoldTimer = 0f;
            try {
                if (Mouse.IsMouseButtonDownOnce(MouseButton.Right)) {
                    if (HoldingCleanseFruit) TryCleanseFromHeld(player);
                    else if (HoldingSixEyes) TryAwakenGojoFromHeld(player);
                }
            } catch { }

            UpdateGojo(player, d);
            if (IsDomainActive && !IsDomainClashActive) UpdateDomain(player, d);
            UpdateDomainClash(player, d);
            UpdateWorldCutJob(project, d);
            SukunaBody.Update(player, d);
            SukunaBody.UpdateMeleeInput(player, d);
            SukunaBody.UpdateLaunched(project, d);
            if (ShakeTimer > 0f) {
                try { player.ComponentLocomotion.LookAngles += new Vector2(Rnd(-0.017f, 0.017f), Rnd(-0.017f, 0.017f)); } catch { }
            }
        }

        static void EatOneFinger(ComponentPlayer player, int slot) {
            if (player == null || IsSukunaAwakened || ConsumedFingers >= MaxFingers) return;
            if (IsGojoAwakened) {
                if (Environment.TickCount64 - s_lastEatMs > 800) { s_lastEatMs = Environment.TickCount64; Msg(player.ComponentGui, "当前为五条悟觉醒状态：如需吞噬宿傩之指，请先食用【洗白果】洗白", new Color(255, 190, 190)); }
                return;
            }
            if (s_lastEatFrame == (int)Engine.Time.FrameIndex) return;
            long nowMs = Environment.TickCount64;
            if (nowMs - s_lastEatMs < 110) return;
            s_lastEatMs = nowMs;
            s_lastEatFrame = (int)Engine.Time.FrameIndex;
            var inv = player.ComponentMiner?.Inventory;
            if (inv == null) return;
            if (!IsFingerValue(inv.GetSlotValue(slot))) return;
            if (!(inv is ComponentCreativeInventory)) inv.RemoveSlotItems(slot, 1);
            ConsumedFingers++;
            EatHoldTimer = 0.13f;
            CastAnimType = 7; CastAnimTimer = 0.85f;
            TriggerYsmPose("eat", 0.85f);
            PlaySnd("finger_eat", 1f, Rnd(0.94f, 1.08f));
            PlaySnd("swallow", 0.75f, 1.0f, 0.35f);
            Msg(player.ComponentGui, $"已吞噬宿傩之指：{ConsumedFingers} / {MaxFingers}", new Color(235, 70, 80));
            Toast($"已吞噬宿傩之指：{ConsumedFingers} / {MaxFingers}", 2.0f);
            SaveState(true);
            if (ConsumedFingers >= MaxFingers && !IsSukunaAwakened) Awaken(player);
        }

        /// <summary>手持物品触控/按钮统一入口：宿傩手指吞噬、洗白果洗白、六眼觉醒。</summary>
        public static void TryEatFromButton() {
            try {
                Project project = GameManager.Project;
                if (project == null) return;
                ComponentPlayer player = GetPlayer(project);
                if (player == null) return;
                TryUseHeldFromButton(player);
            } catch { }
        }

        public static bool TryUseHeldFromButton(ComponentPlayer player) {
            if (player == null) return false;
            if (IsHoldingFinger(player, out int slot, out _)) {
                if (!IsSukunaAwakened) { EatOneFinger(player, slot); return true; }
                return false;
            }
            if (IsHoldingCleanseFruit(player, out _)) { TryCleanseFromHeld(player); return true; }
            if (IsHoldingSixEyes(player, out _)) { TryAwakenGojoFromHeld(player); return true; }
            return false;
        }

        /// <summary>右键 / 使用键统一入口（Harmony 拦截 ComponentMiner，完全绕过饱食度判定）。</summary>
        public static bool EatFingerViaUse(ComponentMiner miner) {
            try {
                if (miner == null) return false;
                ComponentPlayer player = miner.Entity?.FindComponent<ComponentPlayer>();
                if (player == null) return false;
                if (IsHoldingFinger(player, out int slot, out _)) {
                    if (IsSukunaAwakened) return false;
                    EatOneFinger(player, slot);
                    return true;
                }
                if (IsHoldingCleanseFruit(player, out _)) {
                    TryCleanseFromHeld(player);
                    return true;
                }
                if (IsHoldingSixEyes(player, out _)) {
                    TryAwakenGojoFromHeld(player);
                    return true;
                }
            } catch { }
            return false;
        }

        /// <summary>清理宿傩侧所有未结束的领域实例、神龛/斩击残留、术式状态与定时器（身份切换/洗白果/觉醒对方时强制调用）。</summary>
        public static void ClearSukunaResidualForSwitch() {
            bool hadDomain = DomainTimer > 0f || SukunaDomainType != DomainType.None;
            SukunaDomainType = DomainType.None;
            DomainTimer = 0f; DomainCooldown = 0f;
            s_domainCols = null; s_domainColIdx = 0;
            s_domainCarveTick = s_domainSlashTick = s_domainMobTick = s_domainRingTick = 0f;
            SelectedSkill = 0; ConsumedFingers = 0; Curse = 0f;
            if (hadDomain) { try { SukunaBody.OnDomainEnded(); } catch { } }
        }

        /// <summary>清理五条悟侧所有未结束的无量空处、投射物、大苍/无下限状态、AI 锁定与定时器。</summary>
        public static void ClearGojoResidualForSwitch() {
            GojoDomainType = DomainType.None; GojoDomainTimer = 0f;
            GojoSelectedSkill = 0; GojoCurse = 0f; GojoInfinityMode = 0; GojoFlashTimer = 0f;
            SuperMeltdownTimer = 0f; IsDomainClashActive = false;
            s_gojoProjectiles.Clear();
            try {
                if (GameManager.Project != null && s_bigBlueTouched.Count > 0) {
                    var t = GameManager.Project.FindSubsystem<SubsystemTerrain>(false);
                    if (t != null) CommitFastClear(t, s_bigBlueTouched);
                }
            } catch { }
            s_bigBlueTouched.Clear();
            if (Fx != null) Fx.GojoDebris.Clear();
            s_bigBlueActive = false; s_bigBlueBodies.Clear();
            s_bigBlueOrb = null;
            s_bigBlueAge = 0f; s_bigBlueAngle = 0f; s_bigBlueCapTimer = 0f;
            s_bigBlueOrbitR = 11f; s_bigBlueCarveTotal = 0f; s_bigBlueCarveLogTimer = 0f; s_bigBlueCommitTimer = 0f;
            s_voidLocks.Clear(); s_voidDamage.Clear();
            s_castHeld = s_castWasDown = s_castBigStarted = false; s_castHoldTime = 0f;
            s_infLogTimer = 0f;
            GojoChantLine = ""; GojoChantTimer = 0f;
        }

        static void Awaken(ComponentPlayer player) {
            SukunaBody.LogSnapshot(player, "觉醒前基线");
            // 单一身份切换：强制清除五条悟所有残留并重置技能序号
            StopDomainMusic();
            if (Fx != null) Fx.ClearDomainFx();
            ClearGojoResidualForSwitch();
            ClearSukunaResidualForSwitch();
            Identity = CursedIdentity.Sukuna;
            ConsumedFingers = MaxFingers; SelectedSkill = 0;
            Curse = MaxCurse;
            AwakenFlashMax = 2.2f; AwakenFlashTimer = 2.2f;
            ShakeTimer = 1.9f;
            CastAnimType = 5; CastAnimTimer = 1.9f;
            BigMsg("两面宿傩 · 于此刻觉醒", "伏魔御厨子 —— 两面宿傩、于此觉醒", 3.2f);
            Toast("两面宿傩 —— 于此刻觉醒", 4.2f);
            Msg(player.ComponentGui, "「伏魔御厨子」—— 两面宿傩、于此觉醒", new Color(255, 45, 45));
            PlaySnd("unlock", 1f, 0.9f);
            PlaySnd("domain_open", 1f, 0.82f);
            TriggerYsmPose("domain", 2.0f);
            Vector3 pos = player.ComponentBody.Position;
            Vector3 dir = GetView(player, out Vector3 vp, out Vector3 vd);
            Vector3 f = SafeDir(new Vector3(vd.X, 0, vd.Z));
            Vector3 baseAw = pos + f * 9.0f + new Vector3(0, -0.7f, 0);
            float yawAw = MathF.Atan2(-f.X, -f.Z);
            if (Fx != null) {
                // 觉醒演出：真正 3D 神龛模型从地面升起 + 贴地细血环
                Fx.AddShrine3D(s_texShrineAtlas, baseAw, 0.58f, 6.0f, Color.White, 0.0f, 10f, 1.3f, yawAw);
                AddGroundRing(pos + new Vector3(0, 0.12f, 0), 4.8f, 0.2f, 3.6f, new Color(230, 24, 40));
            }
            SukunaBody.OnAwakened(player);
            LogJujutsuAttributes(player, "宿傩觉醒");
            Log.Information($"[Jujutsu][Identity] 身份切换完成：Identity={Identity}（严格互斥）选术式=0 五条悟残留领域/投射物/音效已清空");
            SaveState(true);
        }

        public static Vector3 GetView(ComponentPlayer player, out Vector3 viewPos, out Vector3 viewDir) {
            try {
                Camera cam = player.GameWidget.ActiveCamera;
                viewPos = cam.ViewPosition; viewDir = Vector3.Normalize(cam.ViewDirection);
                return viewPos;
            } catch {
                viewPos = player.ComponentBody.Position + new Vector3(0, 1.55f, 0);
                viewDir = Vector3.Normalize(new Vector3(player.ComponentBody.Rotation.X, 0, 0));
                return viewPos;
            }
        }

        static int GetFingerBlockIndex() {
            try { return BlocksManager.GetBlockIndex<SukunaFingerBlock>(true); } catch { return -1; }
        }

        static void GiveFingers(ComponentPlayer player, int count) {
            int idx = GetFingerBlockIndex();
            if (idx < 0) { Msg(player.ComponentGui, "未找到宿傩的手指方块注册"); return; }
            var inv = player.ComponentMiner.Inventory;
            int val = Terrain.MakeBlockValue(idx, 0, 0);
            for (int i = 0; i < inv.SlotsCount; i++) {
                if (IsFingerValue(inv.GetSlotValue(i))) inv.RemoveSlotItems(i, inv.GetSlotCount(i));
            }
            int target = -1;
            for (int i = 0; i < inv.SlotsCount; i++) { if (inv.GetSlotValue(i) == 0) { target = i; break; } }
            if (target < 0) target = inv.ActiveSlotIndex;
            inv.AddSlotItems(target, val, Math.Min(count, 20));
            inv.ActiveSlotIndex = target;
            Msg(player.ComponentGui, "已获得宿傩的手指 ×" + Math.Min(count, 20), new Color(255, 130, 130));
        }

        static void GiveItemBlock<T>(ComponentPlayer player, int count, string label) where T : Block {
            try {
                int idx = BlocksManager.GetBlockIndex<T>(true);
                if (idx < 0) { Log.Warning($"[Sukuna][Item] 未找到 {label} 方块注册"); return; }
                var inv = player.ComponentMiner.Inventory;
                int val = Terrain.MakeBlockValue(idx, 0, Terrain.ReplaceContents(Terrain.ReplaceData(0, BlocksManager.Blocks[idx].DefaultCreativeData), idx));
                for (int i = 0; i < inv.SlotsCount; i++) {
                    if (Terrain.ExtractContents(inv.GetSlotValue(i)) == idx) { inv.RemoveSlotItems(i, inv.GetSlotCount(i)); }
                }
                int target = -1;
                for (int i = 0; i < inv.SlotsCount; i++) { if (inv.GetSlotValue(i) == 0) { target = i; break; } }
                if (target < 0) target = inv.ActiveSlotIndex;
                inv.AddSlotItems(target, val, MathUtils.Clamp(count, 1, 20));
                Msg(player.ComponentGui, $"已获得 {label} ×{count}", new Color(200, 230, 255));
                Log.Information($"[Sukuna][Item] 发放 {label} ×{count} → 槽位 {target}");
            } catch (Exception e) { Log.Warning($"[Sukuna][Item] 发放 {label} 失败：{e.Message}"); }
        }

        public static void GuiUpdate(ComponentGui componentGui) {
            if (componentGui == null) return;
            try {
                if (componentGui.GameWidget?.GuiWidget == null || componentGui.m_componentPlayer == null) return;
                HandleGui(componentGui, componentGui.GameWidget.GuiWidget, componentGui.GameWidget.Input);
            } catch { }
        }

        static bool TapButton(Vector2 mouse, Vector2 size, float fx, float fy, float fw, float fh) {
            return mouse.X >= size.X * fx && mouse.X <= size.X * (fx + fw) && mouse.Y >= size.Y * fy && mouse.Y <= size.Y * (fy + fh);
        }

        public static void HandleGui(ComponentGui componentGui, ContainerWidget guiWidget, WidgetInput input) {
            if (componentGui == null || guiWidget == null) return;
            if (Hud == null) {
                Hud = new SukunaHudWidget();
                try { guiWidget.Children.Add(Hud); } catch { }
            } else if (!guiWidget.Children.Contains(Hud)) {
                try { guiWidget.Children.Add(Hud); } catch { }
            }
            ComponentPlayer player = componentGui.m_componentPlayer;
            if (player == null) return;
            // 统一按键入口：第一行严格 switch(单一 Identity) 分流，Gojo 分支物理上无法调用任何宿傩技能，反之亦然
            CursedIdentity keyIdentity = Identity;
            if (keyIdentity == CursedIdentity.Sukuna || keyIdentity == CursedIdentity.Gojo) {
                bool ks = false, kcTap = false, kcDown = false, kd = false;
                try {
                    ks = Keyboard.IsKeyDownOnce(SukunaConfig.KeySwitch);
                    kcTap = Keyboard.IsKeyDownOnce(SukunaConfig.KeyCast);
                    kcDown = Keyboard.IsKeyDown(SukunaConfig.KeyCast);
                    kd = Keyboard.IsKeyDownOnce(SukunaConfig.KeyDomain);
                } catch { }
                bool modalOpen = false;
                try { modalOpen = componentGui.ModalPanelWidget != null; } catch { }
                // C/B/V 即使被原版背包抢先弹出也立即关闭并走身份分支
                if (ks || kcTap || kd) {
                    try { if (componentGui.ModalPanelWidget != null) { componentGui.ModalPanelWidget = null; modalOpen = false; } } catch { }
                }
                switch (keyIdentity) {
                    case CursedIdentity.Sukuna:
                        if (!modalOpen) {
                            if (ks) CycleSkill(player);
                            if (kcTap) CastSelected(player);
                            if (kd) CastDomain(player);
                        }
                        break;
                    case CursedIdentity.Gojo:
                        if (!modalOpen) {
                            if (ks) CycleGojoSkill(player);
                            if (kd) CastGojoDomain(player);
                        }
                        UpdateGojoCastInput(player, modalOpen ? false : kcDown, modalOpen ? false : kcTap, s_gameDt, modalOpen);
                        break;
                }
            }
            // 原版背包/箱子/设置界面打开时：完全不抢占输入
            if (componentGui.ModalPanelWidget != null) return;
            bool holding = IsHoldingFinger(player, out int slot, out int fingerValue);

            // 仅保留本地测试热键（F2 展示 3D 神龛 / F3 长石山 / F6 小石山 / F4 发手指 / F5 直接觉醒 / F7 RCT测试 / F8 轰飞测试），不显示任何屏幕提示
            bool keyF1 = false, keyF2 = false, keyF3 = false, keyF4 = false, keyF5 = false, keyF6 = false, keyF7 = false, keyF8 = false, keyF9 = false, keyF10 = false, keyF11 = false, keyF12 = false;
            bool ctrlDown = false, shiftDown = false;
            try { ctrlDown = Keyboard.IsKeyDown(Key.Control); shiftDown = Keyboard.IsKeyDown(Key.Shift); } catch { }
            try {
                keyF1 = Keyboard.IsKeyDownOnce(Key.F1);
                keyF2 = Keyboard.IsKeyDownOnce(Key.F2);
                keyF3 = Keyboard.IsKeyDownOnce(Key.F3);
                keyF4 = Keyboard.IsKeyDownOnce(Key.F4);
                keyF5 = Keyboard.IsKeyDownOnce(Key.F5);
                keyF6 = Keyboard.IsKeyDownOnce(Key.F6);
                keyF7 = Keyboard.IsKeyDownOnce(Key.F7);
                keyF8 = Keyboard.IsKeyDownOnce(Key.F8);
                keyF9 = Keyboard.IsKeyDownOnce(Key.F9);
                keyF10 = Keyboard.IsKeyDownOnce(Key.F10);
                keyF11 = Keyboard.IsKeyDownOnce(Key.F11);
                keyF12 = Keyboard.IsKeyDownOnce(Key.F12);
            } catch { }

            if (keyF11) {
                SukunaFxSystem.PreviewFreezeFollow = !SukunaFxSystem.PreviewFreezeFollow;
                Log.Information($"[Sukuna][Shrine][Preview] F11 神龛跟随冻结={(SukunaFxSystem.PreviewFreezeFollow ? "开（拍照模式，神龛停在当前正后方位置）" : "关（恢复实时跟随）")}");
            }
            if (keyF2 && IsSukunaAwakened) {
                Curse = MaxCurse; ShakeTimer = 1.0f;
                GetView(player, out Vector3 eye0, out Vector3 dir0);
                PlaySnd("domain_open", 1f, 0.85f);
                Vector3 f2 = SafeDir(new Vector3(dir0.X, 0, dir0.Z));
                Vector3 base2 = player.ComponentBody.Position + f2 * 9.5f + new Vector3(0, -0.6f, 0);
                float yaw2 = MathF.Atan2(-f2.X, -f2.Z);
                Fx?.AddShrine3D(s_texShrineAtlas, base2, 0.62f, 6.0f, Color.White, 0f, 10f, 1.1f, yaw2);
            }
            if (keyF1 && ctrlDown) StartDomainClashTest(player);
            else if (keyF1) BuildSkyTestArena(player);
            if (keyF3 && ctrlDown && !IsSukunaAwakened && !IsGojoAwakened) AwakenGojo(player);
            else if (keyF3) BuildTestArena(player, 64);
            if (keyF6 && ctrlDown) SpawnGojoTestTarget(player);
            else if (keyF6) BuildTestArena(player, 18);
            if (keyF4) {
                if (!IsSukunaAwakened && !IsGojoAwakened) GiveFingers(player, 20);
                GiveItemBlock<SukunaCleanseFruitBlock>(player, 1, "洗白果");
                GiveItemBlock<SukunaSixEyesBlock>(player, 1, "六眼");
            }
            if (keyF5 && !IsSukunaAwakened && !IsGojoAwakened) { ConsumedFingers = MaxFingers; SaveState(true); Awaken(player); }
            if (keyF7 && IsSukunaAwakened) SukunaBody.TestRctDamage(player, false);
            // 无下限验收辅助：Ctrl+F9 在五条悟面前 1.85 格生成测试生物，立即验证 2 格隐形屏障的停滞/斥力（不产生任何范围特效）
            if (keyF9 && ctrlDown && IsGojoAwakened) SpawnGojoTestTarget(player, 1.85f);
            else if (keyF9 && IsSukunaAwakened) SukunaBody.TestRctDamage(player, true);
            if (keyF8 && IsSukunaAwakened) SukunaBody.BuildKnockbackTest(player);
            if (keyF10 && IsSukunaAwakened) { if (Keyboard.IsKeyDown(Key.Shift)) TriggerPlayerBisectDemo(player); else BuildEntityCutTest(player); }
            if (keyF12 && (IsSukunaAwakened || IsGojoAwakened)) SukunaBody.TestLightAttack(player);

            // 桌面右键/使用键通道：手持宿傩之指/洗白果/六眼直接使用，绕过原版饱食度
            try {
                bool rightOnce = guiWidget.Input != null && guiWidget.Input.IsMouseButtonDownOnce(MouseButton.Right);
                if (rightOnce) {
                    if (holding && !IsSukunaAwakened) { EatHoldTimer = 0f; EatOneFinger(player, slot); }
                    else if (HoldingCleanseFruit) TryCleanseFromHeld(player);
                    else if (HoldingSixEyes) TryAwakenGojoFromHeld(player);
                }
            } catch { }
            // 手持按钮（桌面鼠标点击 / 移动端轻触右下角「使用」按钮）
            try {
                bool usedButton = false;
                if (HoldingFinger && !IsSukunaAwakened || HoldingCleanseFruit || HoldingSixEyes) {
                    Vector2 ss = SukunaHudWidget.ScreenSize;
                    Vector2 btnC = new Vector2(ss.X * 0.875f, ss.Y * 0.845f);
                    float br = MathF.Min(ss.X, ss.Y) * 0.075f;
                    if (guiWidget.Input != null && guiWidget.Input.IsMouseButtonDownOnce(MouseButton.Left) && Mouse.MousePosition.HasValue) {
                        Vector2 mp = new Vector2(Mouse.MousePosition.Value.X, Mouse.MousePosition.Value.Y);
                        if (Vector2.Distance(mp, btnC) <= br) usedButton = TryUseHeldFromButton(player);
                    }
                    if (!usedButton) {
                        TouchInputWidget vw = componentGui.ViewWidget;
                        if (vw != null && vw.TouchInput.HasValue && vw.TouchInput.Value.InputType == TouchInputType.Tap) {
                            Vector2 tp = vw.TouchInput.Value.Position;
                            if (Vector2.Distance(tp, btnC) <= br) TryUseHeldFromButton(player);
                        }
                    }
                }
            } catch { }
        }

        static void BuildTestArena(ComponentPlayer player, int len = 64) {
            try {
                Project project = player.Project;
                SubsystemTerrain terrain = project.FindSubsystem<SubsystemTerrain>(true);
                GetView(player, out Vector3 eye, out Vector3 dir);
                Vector3 f = SafeDir(new Vector3(dir.X, 0, dir.Z));
                Vector3 r = new Vector3(-f.Z, 0, f.X);
                int idx = BlocksManager.GetBlockIndex(typeof(GraniteBlock), true);
                int val = Terrain.MakeBlockValue(idx, 0, 0);
                Vector3 pos = player.ComponentBody.Position;
                Vector3 baseP = pos + f * 7f;
                int oy = (int)MathF.Floor(pos.Y) - 1;
                int w = 0;
                for (int d = 0; d < len; d++) {
                    for (int u = -7; u <= 7; u++) {
                        Vector3 p = baseP + f * d + r * u;
                        int x = (int)MathF.Floor(p.X), z = (int)MathF.Floor(p.Z);
                        for (int v = 0; v < 14; v++) { terrain.ChangeCell(x, oy + v, z, val); w++; }
                    }
                }
                for (int d = -3; d < 5; d++) {
                    for (int u = -5; u <= 5; u++) {
                        Vector3 p = pos + f * d + r * u;
                        terrain.ChangeCell((int)MathF.Floor(p.X), oy, (int)MathF.Floor(p.Z), val);
                    }
                }
                Msg(player.ComponentGui, $"测试石山已生成：15×14×{len}（{w} 方块）", new Color(180, 210, 255));
            } catch (Exception e) { Msg(player.ComponentGui, "生成测试场失败：" + e.GetType().Name); }
        }

        // 测试热键 F1：在前方上方生成浮空石台（用于仰角三维空间斩“砍天空/斜上方结构”实机验收）
        static void BuildSkyTestArena(ComponentPlayer player) {
            try {
                Project project = player.Project;
                SubsystemTerrain terrain = project.FindSubsystem<SubsystemTerrain>(true);
                GetView(player, out Vector3 eye, out Vector3 dir);
                Vector3 f = SafeDir(new Vector3(dir.X, 0, dir.Z));
                Vector3 r = new Vector3(f.Z, 0, -f.X);
                int idx = BlocksManager.GetBlockIndex(typeof(GraniteBlock), true);
                int val = Terrain.MakeBlockValue(idx, 0, 0);
                Vector3 pos = player.ComponentBody.Position;
                int baseY = (int)MathF.Floor(pos.Y) + 17;
                int w = 0;
                for (int d = 15; d <= 42; d++) {
                    for (int u = -15; u <= 15; u++) {
                        Vector3 p = pos + f * d + r * u;
                        int x = (int)MathF.Floor(p.X), z = (int)MathF.Floor(p.Z);
                        for (int v = 0; v < 4; v++) { terrain.ChangeCell(x, baseY + v, z, val); w++; }
                    }
                }
                Log.Information($"[Sukuna][Test] F1 浮空测试石台已生成：31宽×28长×4厚（{w} 方块），底面高度 Y={baseY}，位于玩家前方 15~42 格；用于仰角空间斩实机验收。");
            } catch (Exception e) { Log.Warning("[Sukuna][Test] F1 浮空石台生成失败：" + e.Message); }
        }

        static void BuildEntityCutTest(ComponentPlayer player) {
            try {
                Project project = player.Project;
                SubsystemTerrain terrain = project.FindSubsystem<SubsystemTerrain>(true);
                GetView(player, out Vector3 eye, out Vector3 dir);
                Vector3 f = SafeDir(new Vector3(dir.X, 0, dir.Z));
                Vector3 r = new Vector3(-f.Z, 0, f.X);
                Vector3 pos = player.ComponentBody.Position;
                int gy = (int)MathF.Floor(pos.Y) - 1;
                int idx = BlocksManager.GetBlockIndex(typeof(GraniteBlock), true);
                int val = Terrain.MakeBlockValue(idx, 0, 0);
                // 清理前方 6 格、左右 3 格的视线与活动空间，并铺好落脚石面
                for (int d = 1; d <= 7; d++) {
                    for (int u = -3; u <= 3; u++) {
                        Vector3 p = pos + f * d + r * u;
                        int x = (int)MathF.Floor(p.X), z = (int)MathF.Floor(p.Z);
                        for (int v = 0; v <= 5; v++) {
                            if (terrain.Terrain.GetCellValue(x, gy + v, z) != 0) terrain.ChangeCell(x, gy + v, z, 0);
                        }
                        terrain.ChangeCell(x, gy, z, val);
                    }
                }
                Entity wolf = DatabaseManager.CreateEntity(project, "Werewolf", true);
                if (wolf != null) {
                    ComponentBody bb = wolf.FindComponent<ComponentBody>(true);
                    if (bb != null) {
                        bb.Position = pos + f * 3.0f + new Vector3(0f, 0.03f, 0f);
                        try { bb.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(-f.X, -f.Z)); } catch { }
                    }
                    project.AddEntity(wolf);
                    Log.Information($"[Sukuna][Test] F10 一刀两断测试：Werewolf 已生成于玩家前方 3.0 格（人形目标，水平空间斩切面将横穿胸腰触发 2.5 条悟上下半身分离）。");
                }
            } catch (Exception e) {
                Log.Warning("[Sukuna][Test] F10 失败：" + e.Message);
            }
        }

        // 单机验收辅助：在玩家前方 3.2 格调用联机玩家被伙伴空间斩命中时同一 AddEntityCut 演出（不造成伤害）
        static void TriggerPlayerBisectDemo(ComponentPlayer player) {
            try {
                if (player == null) return;
                GetView(player, out Vector3 eye, out Vector3 dir);
                Vector3 f = SafeDir(new Vector3(dir.X, 0f, dir.Z));
                Vector3 r = new Vector3(-f.Z, 0f, f.X);
                BoundingBox bb = player.ComponentBody.BoundingBox;
                Vector3 size = bb.Max - bb.Min;
                Vector3 origin = player.ComponentBody.Position + f * 3.2f + new Vector3(0f, 0.04f, 0f);
                Fx?.AddEntityCut(origin, r, f, size.Y * 0.52f, size, true, true, "2.5 条悟", 1f);
                Log.Information($"[Sukuna][Test] Shift+F10 玩家 2.5 条悟演出测试：在前方 3.2 格调用与联机被伙伴空间斩命中相同的 Fx.AddEntityCut（玩家模型，切高={size.Y * 0.52f:0.00}/{size.Y:0.00}）；单机自身不会被自身空间斩命中，联机时伙伴空间斩命中本人会走同一演出。");
            } catch (Exception e) { Log.Warning("[Sukuna][Test] Shift+F10 失败：" + e.Message); }
        }

        static void CycleSkill(ComponentPlayer player) {
            if (!IsSukunaAwakened) {
                Msg(player.ComponentGui, "尚未觉醒：请先吞噬 20 根宿傩的手指", new Color(255, 110, 110));
                return;
            }
            if (SuperMeltdownTimer > 0f) {
                FlashTimer = 0.5f;
                Msg(player.ComponentGui, $"超级熔断中 {SuperMeltdownTimer:0.0}s —— 术式切换锁死", new Color(255, 80, 90));
                return;
            }
            SelectedSkill = (SelectedSkill + 1) % SkillNames.Length;
            CastAnimType = 8; CastAnimTimer = 0.42f;
            PlaySnd("domain_slice", 0.55f, 1.45f);
            Toast($"术式切换：{SkillNames[SelectedSkill]}（[{SukunaConfig.CastName}] 释放）", 2.2f);
            Msg(player.ComponentGui, $"当前术式：{SkillNames[SelectedSkill]}", new Color(190, 220, 255));
        }

        static void CastSelected(ComponentPlayer player) {
            if (!IsSukunaAwakened) { Msg(player.ComponentGui, "尚未觉醒：请先吞噬 20 根宿傩的手指", new Color(255, 110, 110)); return; }
            if (SuperMeltdownTimer > 0f) {
                FlashTimer = 0.7f;
                Log.Information($"[Sukuna][Clash] 超级熔断中（{SuperMeltdownTimer:0.0}s）：术式释放被锁死");
                Msg(player.ComponentGui, $"超级熔断中 {SuperMeltdownTimer:0.0}s —— 术式锁死无法使用", new Color(255, 80, 90));
                return;
            }
            float cost = SkillCosts[MathUtils.Clamp(SelectedSkill, 0, SkillCosts.Length - 1)];
            if (Curse < cost) {
                FlashTimer = 0.7f;
                Toast($"咒力不足！需要 {cost:0}，当前 {Curse:0}", 1.8f);
                PlaySnd("domain_slice", 0.5f, 0.6f);
                return;
            }
            Curse -= cost;
            Log.Information($"[Sukuna] 释放 {SkillNames[SelectedSkill]} 消耗咒力={cost:0}，剩余咒力={Curse:0}/{MaxCurse:0}");
            Project project = player.Project;
            SubsystemTerrain terrain = project.FindSubsystem<SubsystemTerrain>(true);
            GetView(player, out Vector3 eye, out Vector3 dir);
            CastAnimTimer = 1.0f; CastAnimType = SelectedSkill + 1;
            switch (SelectedSkill) {
                case 0: TriggerYsmPose("cleave", 0.65f); CastCleave(player, terrain, eye, dir); break;
                case 1: TriggerYsmPose("dismantle", 0.65f); CastDismantle(player, terrain, eye, dir); break;
                case 2: TriggerYsmPose("rapid_dismantle", 1.3f); CastRapidDismantle(player, terrain, eye, dir); break;
                case 3: TriggerYsmPose("rapid_cleave", 1.4f); CastRapidCleave(player, terrain, eye, dir); break;
                case 4: TriggerYsmPose("grid", 1.4f); CastGridCleave(player, terrain, eye, dir); break;
                default: TriggerYsmPose("world", 1.9f); CastWorldCut(player, terrain, eye, dir); break;
            }
            SaveState();
        }

        static bool IsSolid(SubsystemTerrain terrain, int x, int y, int z, out int value) {
            value = terrain.Terrain.GetCellValue(x, y, z);
            int c = Terrain.ExtractContents(value);
            if (c == 0 || c >= BlocksManager.Blocks.Length) return false;
            Block b = BlocksManager.Blocks[c];
            if (b is BedrockBlock) return false;
            return b.IsCollidable_(value);
        }

        static bool BreakCell(SubsystemTerrain terrain, int x, int y, int z, bool majorSkill = false) {
            if (!SukunaConfig.IsBlockDestructionAllowed(majorSkill)) return false;
            if (IsSolid(terrain, x, y, z, out int v)) { terrain.ChangeCell(x, y, z, 0); return true; }
            return false;
        }

        // 高性能批量清除：直接写方块并只做几何重建（跳过逐格光照重算），避免 900+ 格一次性剖切卡死
        static bool FastClearCell(SubsystemTerrain terrain, int x, int y, int z, HashSet<TerrainChunk> touched, bool majorSkill = false) {
            if (!SukunaConfig.IsBlockDestructionAllowed(majorSkill)) return false;
            if (!IsSolid(terrain, x, y, z, out _)) return false;
            terrain.Terrain.SetCellValueFast(x, y, z, 0);
            var ch = terrain.Terrain.GetChunkAtCell(x, z);
            if (ch != null) { ch.ModificationCounter++; touched.Add(ch); }
            return true;
        }

        static void CommitFastClear(SubsystemTerrain terrain, HashSet<TerrainChunk> touched) {
            if (touched == null) return;
            foreach (var ch in touched) {
                try { terrain.TerrainUpdater.DowngradeChunkNeighborhoodState(ch.Coords, 1, TerrainChunkState.InvalidVertices1, true); } catch { }
            }
        }

        static int BreakSphereCount(SubsystemTerrain terrain, Vector3 center, float radius, bool majorSkill = false) {
            int broken = 0;
            int r = (int)MathF.Ceiling(radius);
            int cx = (int)MathF.Floor(center.X), cy = (int)MathF.Floor(center.Y), cz = (int)MathF.Floor(center.Z);
            float r2 = radius * radius;
            for (int x = cx - r; x <= cx + r; x++)
                for (int y = cy - r; y <= cy + r; y++)
                    for (int z = cz - r; z <= cz + r; z++) {
                        float dx = x + 0.5f - center.X, dy = y + 0.5f - center.Y, dz = z + 0.5f - center.Z;
                        if (dx * dx + dy * dy + dz * dz <= r2 && BreakCell(terrain, x, y, z, majorSkill)) broken++;
                    }
            return broken;
        }

        static void BreakSphere(SubsystemTerrain terrain, Vector3 center, float radius, bool majorSkill = false) {
            BreakSphereCount(terrain, center, radius, majorSkill);
        }

        static void DamageSphere(ComponentPlayer player, Vector3 center, float radius, float points, HashSet<int> hitOnce = null, string cause = "咒术", bool launch = true) {
            try {
                var bodies = player.Project.FindSubsystem<SubsystemBodies>(false);
                if (bodies == null) return;
                float r2 = radius * radius;
                foreach (ComponentBody body in bodies.Bodies) {
                    if (body == player.ComponentBody) continue;
                    if ((body.Position - center).LengthSquared() > r2) continue;
                    var health = body.Entity.FindComponent<ComponentHealth>();
                    if (health == null || health.Health <= 0f) continue;
                    if (hitOnce != null && !hitOnce.Add(body.Entity.Id)) continue;
                    float before = health.Health;
                    // 统一 120 血标尺：points 点伤害 = points/120 归一化生命；宿主伤害钩子对“咒术:”前缀直接采用该归一化值
                    health.Injure(points / 120f, player, true, cause);
                    Log.Information($"[Sukuna][Damage] {cause}：目标={SafeEntityName(body.Entity)} 伤害={points:0.##}点（120血标尺 {points / 120f:0.000} 归一化） 生命 {before:0.000}→{health.Health:0.000}");
                    if (launch) {
                        try { body.ApplyImpulse(new Vector3(Rnd(-1, 1), 2.2f, Rnd(-1, 1)) * MathF.Sqrt(MathF.Min(points, 40f))); } catch { }
                    }
                }
            } catch { }
        }

        static bool RayHitBlock(SubsystemTerrain terrain, Vector3 start, Vector3 dir, float maxDist, out Vector3 hit) {
            hit = start + dir * maxDist;
            for (float t = 0.3f; t <= maxDist; t += 0.25f) {
                Vector3 p = start + dir * t;
                int x = (int)MathF.Floor(p.X), y = (int)MathF.Floor(p.Y), z = (int)MathF.Floor(p.Z);
                if (IsSolid(terrain, x, y, z, out int v)) { hit = p; return true; }
            }
            return false;
        }

        public static Vector3 SafeDir(Vector3 v) { float len = v.Length(); return len > 1e-4f ? v / len : Vector3.UnitX; }
        public static Vector3 Perp(Vector3 v) {
            Vector3 up = MathF.Abs(v.Y) > 0.9f ? Vector3.UnitX : Vector3.UnitY;
            return Vector3.Normalize(Vector3.Cross(v, up));
        }

        // ===== 左键轻击 / 长按重击 的「解」斩击表现 =====
        public static void SpawnLightDismantleSlash(Vector3 hit, Vector3 dir) {
            if (Fx == null) return;
            try {
                Vector3 d = SafeDir(dir);
                Vector3 side = Perp(d);
                Fx.AddThickCross(s_texDismantle ?? s_texCleave, hit, d, 1.85f, 0.075f, new Color(255, 248, 252), 0.24f, Rnd(0f, 6.28f));
                Fx.AddBeam(null, hit - d * 0.55f, hit + d * 0.55f, side, 0.055f, new Color(255, 246, 250), new Color(82, 8, 16), 0.22f);
            } catch { }
        }

        public static void SpawnHeavyDismantleSlashes(Vector3 origin, Vector3 dir) {
            if (Fx == null) return;
            try {
                Vector3 f = SafeDir(dir);
                Vector3 right = Perp(f);
                Vector3 up = Vector3.Normalize(Vector3.Cross(right, f));
                for (int i = 0; i < 10; i++) {
                    float dist = Rnd(1.5f, 7.2f);
                    Vector3 c = origin + f * dist + right * Rnd(-1.05f, 1.05f) + up * Rnd(-0.55f, 1.05f);
                    Vector3 ax = Vector3.Normalize(f + right * Rnd(-0.62f, 0.62f) + up * Rnd(-0.42f, 0.42f));
                    Fx.AddThickCross(s_texDismantle ?? s_texCleave, c, ax, Rnd(2.2f, 4.2f), 0.095f, Color.White, Rnd(0.38f, 0.62f), Rnd(0f, 6.28f), i * 0.032f);
                    if ((i & 1) == 0) {
                        Fx.AddBeam(null, c - ax * Rnd(1.2f, 2.6f), c + ax * Rnd(1.2f, 2.6f), right, 0.07f, new Color(255, 246, 250), new Color(86, 8, 16), Rnd(0.34f, 0.55f), i * 0.032f);
                    }
                }
                Fx.AddThickCross(s_texDismantle ?? s_texCleave, origin + f * 3.2f, f, 5.6f, 0.11f, new Color(255, 250, 252), 0.55f, Rnd(0f, 6.28f));
            } catch { }
        }

        public static void PlayMeleeSound(bool heavy) {
            try {
                if (heavy) {
                    PlaySnd("slash2_" + (char)('a' + RndInt(2)), 1f, Rnd(0.92f, 1.05f));
                    PlaySnd("slash1_" + (char)('a' + RndInt(3)), 0.85f, Rnd(0.82f, 0.95f), 0.07f);
                } else {
                    PlaySnd("slash1_" + (char)('a' + RndInt(3)), 0.55f, Rnd(1.15f, 1.35f));
                }
            } catch { }
        }

        static List<Vector3> BuildLineArc(Vector3 a, Vector3 b, Vector3 bend, float amount) {
            var pts = new List<Vector3>();
            Vector3 mid = (a + b) * 0.5f + bend * amount;
            for (int i = 0; i <= 20; i++) {
                float t = i / 20f, mt = 1f - t;
                pts.Add(a * (mt * mt) + mid * (2f * mt * t) + b * (t * t));
            }
            return pts;
        }

        static void AddGroundRing(Vector3 center, float radius, float width, float life, Color core, float delay = 0f) {
            if (Fx == null) return;
            var pts = new List<Vector3>();
            for (int i = 0; i <= 48; i++) {
                float a = i / 48f * MathF.PI * 2f;
                pts.Add(center + new Vector3(MathF.Cos(a) * radius, 0f, MathF.Sin(a) * radius));
            }
            Fx.AddThickArc(pts, width, core, new Color(120, 8, 26), life, delay);
        }

        // ===== 1. 捌 Cleave：贴身高爆发，范围/威力翻倍，粗十字斩痕 =====
        static void CastCleave(ComponentPlayer player, SubsystemTerrain terrain, Vector3 eye, Vector3 dir) {
            if (!RayHitBlock(terrain, eye, dir, 6.5f, out Vector3 hit)) hit = eye + dir * 4.0f;
            Vector3 side = Perp(dir);
            // 捌：开关开启时正常切碎落点周围方块；关闭时仅保留伤害与斩击特效
            int brokenCells = SukunaConfig.AllowTechniqueBlockDestruction ? BreakSphereCount(terrain, hit, 2.4f) : 0;
            if (Fx != null) {
                Fx.AddThickCross(s_texCleave ?? s_texDismantle, hit, dir, 7.2f, 0.12f, new Color(255, 248, 252), 0.55f, Rnd(0f, 6.28f));
                Fx.AddThickCross(s_texCleave ?? s_texDismantle, hit + dir * 0.4f, dir, 4.4f, 0.09f, new Color(255, 225, 235), 0.45f, Rnd(0f, 6.28f));
                for (int i = 0; i < 7; i++) {
                    Vector3 p = hit + new Vector3(Rnd(-2.6f, 2.6f), Rnd(-2.0f, 2.6f), Rnd(-2.6f, 2.6f));
                    Vector3 ax = Vector3.Normalize(new Vector3(Rnd(-1, 1), Rnd(-1, 1), Rnd(-1, 1)));
                    Fx.AddBeam(null, p - ax * Rnd(1.0f, 2.0f), p + ax * Rnd(1.0f, 2.0f), Perp(ax), Rnd(0.06f, 0.10f), new Color(255, 238, 242), new Color(70, 4, 12), Rnd(0.28f, 0.46f), i * 0.012f);
                }
            }
            DamageSphere(player, hit, 4.8f, 48f, new HashSet<int>(), "咒术·捌");
            Log.Information($"[Sukuna] 捌 结算：伤害=48.0点（120血标尺）；实际破坏方块={brokenCells}（破坏开关={(SukunaConfig.AllowTechniqueBlockDestruction ? "开：小技能可破块" : "关：小技能不破块")}）");
            PlaySnd("slash1_" + (char)('a' + RndInt(3)), 1f, Rnd(0.9f, 1.1f));
            PlaySnd("slash2_a", 0.85f, 0.82f, 0.04f);
            ShakeTimer = MathF.Max(ShakeTimer, 0.5f);
        }

        // ===== 2. 解 Dismantle：42 格贯穿 + 深切缝 + 粗光刃 =====
        static void CastDismantle(ComponentPlayer player, SubsystemTerrain terrain, Vector3 eye, Vector3 dir) {
            Vector3 start = eye + dir * 1.2f;
            float maxD = 44f;
            RayHitBlock(terrain, eye, dir, maxD, out Vector3 hit);
            Vector3 end = hit + dir * 2.5f;
            // 解：开关开启时沿贯穿路径切出通道；关闭时仅保留贯穿刀光与生物伤害
            int brokenCells = 0;
            if (SukunaConfig.AllowTechniqueBlockDestruction) {
                for (int i = 1; i <= 12; i++) brokenCells += BreakSphereCount(terrain, eye + dir * (i * 3.6f), 1.7f);
            }
            float ang = Rnd(0f, 6.28f);
            float maxLen = MathF.Min(42f, (end - eye).Length() + 2f);
            if (Fx != null) {
                Vector3 sideDir = Perp(dir);
                Vector3 side = Vector3.Normalize(sideDir * MathF.Cos(ang) + Vector3.Cross(dir, sideDir) * MathF.Sin(ang));
                for (int k = 0; k < 2; k++) {
                    Vector3 p = eye + dir * (5.8f + k * 13f);
                    if ((p - eye).Length() > maxLen) break;
                    Fx.AddThickCross(s_texDismantle, p, dir, Rnd(3.8f, 4.8f), 0.2f, new Color(250, 248, 255), 0.44f, k * 0.02f + ang);
                }
                Fx.AddThickCross(s_texDismantle, hit + dir * 0.15f, dir, 6.4f, 0.2f, Color.White, 0.54f, ang + 0.5f);
                // 贯穿长光刃（细锐 0.11 格，白芯 + 深红边）
                Fx.AddBeam(null, start, end, side, 0.11f, Color.White, new Color(70, 5, 14), 0.6f);
                if ((hit - eye).Length() < maxD - 0.5f) {
                    for (int i = 0; i < 4; i++) {
                        Vector3 p = hit + new Vector3(Rnd(-1.2f, 1.2f), Rnd(-1.2f, 1.2f), Rnd(-1.2f, 1.2f));
                        Vector3 ax = Vector3.Normalize(new Vector3(Rnd(-1, 1), Rnd(-1, 1), Rnd(-1, 1)));
                        Fx.AddBeam(null, p - ax * Rnd(0.7f, 1.5f), p + ax * Rnd(0.7f, 1.5f), Perp(ax), 0.2f, new Color(255, 240, 245), new Color(74, 5, 14), 0.32f, i * 0.015f);
                    }
                }
            }
            var hitOnce = new HashSet<int>();
            for (int i = 1; i <= 12; i++) DamageSphere(player, eye + dir * (i * 3.6f), 2.2f, 42f, hitOnce, "咒术·解");
            Log.Information($"[Sukuna] 解 结算：伤害=42.0点（120血标尺）；实际破坏方块={brokenCells}（破坏开关={(SukunaConfig.AllowTechniqueBlockDestruction ? "开：小技能可破块" : "关：小技能不破块")}）");
            PlaySnd("slash2_" + (char)('a' + RndInt(2)), 0.95f, Rnd(1.0f, 1.15f));
            ShakeTimer = MathF.Max(ShakeTimer, 0.25f);
        }

        // ===== 3. 连续解：9~13 道随机偏转粗圆弧（点到点 + 随机曲率/随机平面法向） =====
        static void CastRapidDismantle(ComponentPlayer player, SubsystemTerrain terrain, Vector3 eye, Vector3 dir) {
            int count = 9 + RndInt(5);
            int brokenCells = 0;
            var hitOnce = new HashSet<int>();
            Vector3 f = Vector3.Normalize(dir);
            Vector3 right = Perp(f);
            Vector3 up = Vector3.Normalize(Vector3.Cross(right, f));
            for (int i = 0; i < count; i++) {
                float a0 = Rnd(0f, 6.28f), r0 = Rnd(0.4f, 2.8f);
                Vector3 P0 = eye + f * Rnd(3.2f, 5.6f) + right * (MathF.Cos(a0) * r0) + up * (MathF.Sin(a0) * r0);
                float endAng = Rnd(-0.85f, 0.85f), endDist = Rnd(16f, 32f);
                Vector3 endDir = Vector3.Normalize(f + right * MathF.Tan(endAng) * Rnd(-1f, 1f) + up * MathF.Tan(Rnd(-0.6f, 0.6f)));
                Vector3 P1 = eye + endDir * endDist;
                float rot = Rnd(0f, MathF.PI * 2f);
                Vector3 normal = Vector3.Normalize(right * MathF.Cos(rot) + up * MathF.Sin(rot));
                float curve = Rnd(0.22f, 0.65f) * (RndInt(2) == 0 ? -1f : 1f);
                Vector3 Pc = (P0 + P1) * 0.5f + normal * (curve * Vector3.Distance(P0, P1));
                Vector3 tangentJitter = Vector3.Cross(normal, P1 - P0) * Rnd(-0.28f, 0.28f);
                var pts = new List<Vector3>();
                int segs = 22;
                for (int s = 0; s <= segs; s++) {
                    float t = s / (float)segs, mt = 1f - t;
                    pts.Add(P0 * (mt * mt) + Pc * (2f * mt * t) + P1 * (t * t) + tangentJitter * (MathF.Sin(t * MathF.PI) * 0.35f));
                }
                Fx?.AddThickArc(pts, Rnd(0.08f, 0.12f), new Color(255, 248, 252), new Color(70, 5, 14), Rnd(0.48f, 0.68f), i * 0.045f);
                for (float t = 0.06f; t <= 0.98f; t += 0.08f) {
                    Vector3 p = pts[MathUtils.Clamp((int)(t * segs), 0, segs)];
                    // 开关开启时沿弧光切开方块；关闭时仅保留视觉与伤害；对每个目标单次总伤害 55 点
                    if (SukunaConfig.AllowTechniqueBlockDestruction) brokenCells += BreakSphereCount(terrain, p, 1.4f);
                    DamageSphere(player, p, 2.0f, 55f, hitOnce, "咒术·连续解");
                }
                if (i % 2 == 0) PlaySnd("slash1_" + (char)('a' + RndInt(3)), 0.8f, Rnd(1.05f, 1.35f), i * 0.045f);
            }
            ShakeTimer = MathF.Max(ShakeTimer, 0.35f);
            Log.Information($"[Sukuna] 连续解 结算：伤害=55.0点/目标（120血标尺）；实际破坏方块={brokenCells}（{count} 道连续弧光；破坏开关={(SukunaConfig.AllowTechniqueBlockDestruction ? "开：小技能可破块" : "关：小技能不破块")}）");
            PlaySnd("slash2_a", 0.9f, 1.0f);
        }

        // ===== 4. 连续捌：近身扇形高频交叉连斩，范围翻倍 =====
        static void CastRapidCleave(ComponentPlayer player, SubsystemTerrain terrain, Vector3 eye, Vector3 dir) {
            Vector3 f = Vector3.Normalize(dir);
            Vector3 right = Perp(f);
            Vector3 up = Vector3.Normalize(Vector3.Cross(right, f));
            Vector3 center = eye + f * 3.4f;
            int waves = 2;
            int brokenCells = 0;
            var hitOnce = new HashSet<int>();
            for (int w = 0; w < waves; w++) {
                Vector3 c = center + f * (w * 0.95f);
                float radius = 3.6f + w * 0.62f;
                // 连续捌：开关开启时正常炸碎扇形范围内方块；关闭时仅保留斩击视觉与生物伤害
                if (SukunaConfig.AllowTechniqueBlockDestruction) brokenCells += BreakSphereCount(terrain, c, radius + 0.5f);
                if (Fx != null) {
                    for (int k = 0; k < 2; k++) {
                        float ang = Rnd(0f, MathF.PI);
                        Vector3 side = Vector3.Normalize(right * MathF.Cos(ang) + up * MathF.Sin(ang));
                        Vector3 p0 = c - f * radius + side * Rnd(-radius * 0.6f, radius * 0.6f);
                        Vector3 p1 = c + f * radius + side * Rnd(-radius * 0.6f, radius * 0.6f);
                        Fx.AddThickCross(s_texCleave ?? s_texDismantle, (p0 + p1) * 0.5f, f, Rnd(3.6f, 4.8f), 0.2f, new Color(255, 246, 250), Rnd(0.40f, 0.56f), ang + k, w * 0.08f + k * 0.02f);
                    }
                    for (int i = 0; i < 2; i++) {
                        Vector3 p = c + new Vector3(Rnd(-radius * 0.6f, radius * 0.6f), Rnd(-radius * 0.6f, radius * 0.6f), Rnd(-radius * 0.6f, radius * 0.6f));
                        Vector3 ax = Vector3.Normalize(new Vector3(Rnd(-1, 1), Rnd(-1, 1), Rnd(-1, 1)));
                        Fx.AddBeam(null, p - ax * Rnd(0.7f, 1.3f), p + ax * Rnd(0.7f, 1.3f), Perp(ax), 0.2f, new Color(255, 235, 240), new Color(74, 5, 14), Rnd(0.28f, 0.42f), i * 0.015f);
                    }
                }
                DamageSphere(player, c, radius + 1.2f, 60f, hitOnce, "咒术·连续捌");
            }
            for (int k = 0; k < 3; k++) {
                float a = (k - 1) * 0.34f;
                Vector3 d = Vector3.Normalize(f + right * MathF.Tan(a));
                Fx?.AddBeam(s_texCleave ?? s_texDismantle, eye + d * 3.0f, eye + d * 8.0f, Vector3.Cross(d, up), 0.2f, new Color(255, 244, 248), new Color(74, 5, 14), 0.5f, k * 0.02f);
            }
            for (int i = 0; i < 8; i++) PlaySnd("slash1_" + (char)('a' + RndInt(3)), 0.95f, Rnd(0.95f, 1.25f), i * 0.05f);
            Log.Information($"[Sukuna] 连续捌 结算：伤害=60.0点/目标（120血标尺）；实际破坏方块={brokenCells}（{waves} 波扇形连斩；破坏开关={(SukunaConfig.AllowTechniqueBlockDestruction ? "开：小技能可破块" : "关：小技能不破块")}）");
            ShakeTimer = MathF.Max(ShakeTimer, 0.75f);
        }

        // ===== 5. 网格斩：粗光刃立体网格墙 + 严格模运算“隔一块空一块” =====
        static void CastGridCleave(ComponentPlayer player, SubsystemTerrain terrain, Vector3 eye, Vector3 dir) {
            Vector3 f = Vector3.Normalize(new Vector3(dir.X, MathUtils.Clamp(dir.Y, -0.55f, 0.55f), dir.Z));
            Vector3 uAxis = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, f));
            if (uAxis.Length() < 0.1f) uAxis = Vector3.UnitX;
            Vector3 vAxis = Vector3.Normalize(Vector3.Cross(f, uAxis));
            if (vAxis.Y < 0f) vAxis = -vAxis;
            Vector3 origin = eye + f * 7.0f;
            int halfU = 7, halfV = 6, depth = 15;
            var broken = new HashSet<long>();
            int destroyedCells = 0;
            // 网格斩属于大技能：无论开关开/关均允许破坏方块
            for (int d = 0; d < depth; d++) {
                for (int u = -halfU; u <= halfU; u++) {
                    for (int v = -halfV; v <= halfV; v++) {
                        if (((u + v) & 1) == 0) continue; // 严格棋盘模运算：隔一块空一块
                        Vector3 p = origin + f * d + uAxis * u + vAxis * v;
                        int x = (int)MathF.Floor(p.X), y = (int)MathF.Floor(p.Y), z = (int)MathF.Floor(p.Z);
                        long key = ((long)(x + 2000000) << 42) ^ ((long)(y + 2000000) << 21) ^ (long)(z + 2000000);
                        if (!broken.Add(key)) continue;
                        if (BreakCell(terrain, x, y, z, true)) destroyedCells++;
                        if (BreakCell(terrain, x, y + 1, z, true)) destroyedCells++;
                        if (BreakCell(terrain, x, y - 1, z, true)) destroyedCells++;
                    }
                }
            }
            Log.Information($"[Sukuna] 网格斩 结算：实际破坏方块={destroyedCells}（大技能始终允许破块；破坏开关={(SukunaConfig.AllowTechniqueBlockDestruction ? "开" : "关")}）");
            if (Fx != null) {
                Fx.AddGrid(s_texWorld ?? s_texDismantle, origin + f * 2.6f, uAxis, vAxis, f, halfU - 1.0f, halfV - 1.6f, depth - 3.5f, new Color(255, 220, 230), 1.9f);
                for (int i = 0; i < 3; i++) {
                    Vector3 c = origin + f * Rnd(5.0f, depth - 2f) + uAxis * Rnd(-4.0f, 4.0f) + vAxis * Rnd(-3.0f, 3.0f);
                    Fx.AddThickCross(s_texCleave ?? s_texDismantle, c, f, Rnd(4.0f, 5.6f), Rnd(0.08f, 0.105f), Color.White, 0.58f, Rnd(0f, 6.28f), Rnd(0f, 0.12f));
                }
                Fx.AddBeam(s_texWorld ?? s_texDismantle, origin + f * 2.2f, origin + f * (depth - 2f), vAxis, 0.11f, Color.White, new Color(74, 5, 14), 1.2f);
            }
            var gridHit = new HashSet<int>();
            foreach (int step in new[] { 4, 7, 10, 13 }) DamageSphere(player, origin + f * step, 6.0f, 80f, gridHit, "咒术·网格斩");
            Log.Information("[Sukuna] 网格斩 结算：伤害=80.0点/目标（120血标尺）");
            PlaySnd("domain_slice", 1f, 0.92f);
            PlaySnd("slash2_a", 0.85f, 0.8f, 0.12f);
            ShakeTimer = MathF.Max(ShakeTimer, 0.9f);
        }

        // ===== 6. 空间斩 · 斩断世界：沿准星三维方向发射，射线 0~1000 格 × 水平横向左右各 500 格，任意俯仰角真实 Cube-Plane =====
        static void CastWorldCut(ComponentPlayer player, SubsystemTerrain terrain, Vector3 eye, Vector3 dir) {
            long tStart = Environment.TickCount64;
            Vector3 f = Vector3.Normalize(dir);
            Vector3 playerPos = player?.ComponentBody?.Position ?? eye;
            // 横向轴：垂直于准星射线的“水平横向”，沿玩家左右展开（竖直准星时用玩家身体朝向兜底）
            Vector3 fh = new Vector3(f.X, 0f, f.Z);
            Vector3 r;
            if (fh.LengthSquared() > 1e-5f) {
                Vector3 fhn = Vector3.Normalize(fh);
                r = new Vector3(fhn.Z, 0f, -fhn.X);
            } else {
                Vector3 bf = player?.ComponentBody?.Matrix.Forward ?? Vector3.UnitZ;
                bf.Y = 0f;
                if (bf.LengthSquared() < 1e-4f) bf = Vector3.UnitZ;
                bf = Vector3.Normalize(bf);
                r = new Vector3(bf.Z, 0f, -bf.X);
            }
            if (r.LengthSquared() < 1e-5f) r = Vector3.UnitX;
            r = Vector3.Normalize(r);
            Vector3 n = Vector3.Cross(f, r); // 平面单位法线；水平瞄准时指向 +Y，上/下侧随之倾斜
            if (n.LengthSquared() < 1e-5f) n = Vector3.Cross(f, Vector3.UnitX);
            if (n.LengthSquared() < 1e-5f) n = Vector3.UnitY;
            n = Vector3.Normalize(n);

            // 1) 原点取准星真实起点（三维射线）：0~1000 格沿 F，水平横向 ±500 格沿 R
            Vector3 P0 = eye;
            const float ForwardRange = 1000f;
            const float HalfWidth = 500f;       // 左右总宽 1000 格（±500）
            const int CheckerN = 12;            // 保留：12×12 芒果丁棋盘交错破坏（隔一破一）
            float pitchDeg = MathF.Asin(MathUtils.Clamp(f.Y, -1f, 1f)) * 180f / MathF.PI;
            string angleDesc = pitchDeg > 3f ? $"仰角+{pitchDeg:0.0}°" : pitchDeg < -3f ? $"俯角{pitchDeg:0.0}°" : $"近水平{pitchDeg:0.0}°";
            bool blocksAllowed = true; // 空间斩·世界斩属于大技能：无论开关开/关均允许破坏方块

            // 2) 12×12 芒果丁棋盘正面（仅开关开启时允许；属于空间斩的批准破块效果）
            int baseY = (int)MathF.Floor(playerPos.Y - 0.01f) - 1;
            int faceBaseY = baseY - 2;
            int faceBroken = 0, faceKept = 0;
            if (blocksAllowed) {
                var faceTouched = new HashSet<TerrainChunk>();
                for (int fv = 0; fv < CheckerN; fv++) {
                    int y = faceBaseY + fv;
                    for (int fu = -(CheckerN / 2); fu < CheckerN / 2; fu++) {
                        if (((fu + fv) & 1) != 0) { faceKept++; continue; }
                        Vector3 p = P0 + r * fu;
                        int x = (int)MathF.Floor(p.X), z = (int)MathF.Floor(p.Z);
                        if (IsSolid(terrain, x, y, z, out _)) {
                            if (FastClearCell(terrain, x, y, z, faceTouched, true)) faceBroken++;
                            else faceKept++;
                        } else faceKept++;
                    }
                }
                CommitFastClear(terrain, faceTouched);
            }

            // 3) 巨型黑白斩击可视化：严格贴合切割平面（由 F 与 R 张成），随仰角/俯角倾斜
            if (Fx != null) {
                Vector3 fEnd = P0 + f * ForwardRange;
                Fx.AddWorldVoidBeam(P0, fEnd, r, 1.8f, 3.2f, 0f);
                Fx.AddWorldVoidBeam(P0 - r * HalfWidth, P0 + r * HalfWidth, f, 1.8f, 3.2f, 0f);
                foreach (float u in new[] { -250f, 250f, HalfWidth, -HalfWidth }) {
                    Vector3 o = P0 + r * u;
                    Fx.AddWorldVoidBeam(o + f * 18f, o + f * ForwardRange, r, 0.68f, 2.9f, 0.04f + MathF.Abs(u) * 0.00006f);
                }
                foreach (float v in new[] { 250f, 500f, 750f, 995f }) {
                    Vector3 c = P0 + f * v;
                    Fx.AddWorldVoidBeam(c - r * HalfWidth, c + r * HalfWidth, f, 0.72f, 2.7f, 0.03f + v * 0.00003f);
                }
            }

            // 4) 生物实体一刀两断（2.5 条悟）：三维切平面横穿范围内活体立即致命切割 + 玩家上下半身分离
            int cutEntities = CutEntitiesOnPlane(player, P0, f, r, n, ForwardRange, HalfWidth);

            // 5) 建立 20 条 1000 格长条带批处理任务；未加载区块登记为“生成时自动补切”
            int loadedChunks = 0, pendingChunks = 0;
            if (blocksAllowed) {
                var job = new WorldCutJob {
                    Project = player?.Project ?? GameManager.Project, Caster = player, Terrain = terrain,
                    P0 = P0, F = f, R = r, N = n,
                    ForwardRange = ForwardRange, HalfWidth = HalfWidth,
                    CommandLog = (int)Environment.TickCount64, StartMs = tStart, LastFrameMs = tStart,
                    EntityCutCount = cutEntities, FaceBroken = faceBroken
                };
                float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
                Vector3[] corners = {
                    P0, P0 + f * ForwardRange, P0 + r * HalfWidth, P0 - r * HalfWidth,
                    P0 + f * ForwardRange + r * HalfWidth, P0 + f * ForwardRange - r * HalfWidth
                };
                for (int i = 0; i < corners.Length; i++) {
                    minX = MathF.Min(minX, corners[i].X); maxX = MathF.Max(maxX, corners[i].X);
                    minZ = MathF.Min(minZ, corners[i].Z); maxZ = MathF.Max(maxZ, corners[i].Z);
                }
                int cx0 = (int)MathF.Floor(minX / 16f), cx1 = (int)MathF.Floor(maxX / 16f);
                int cz0 = (int)MathF.Floor(minZ / 16f), cz1 = (int)MathF.Floor(maxZ / 16f);
                var plane = new PendingCutPlane { P0 = P0, F = f, R = r, N = n, ForwardRange = ForwardRange, HalfWidth = HalfWidth };
                for (int cx = cx0; cx <= cx1; cx++) {
                    for (int cz = cz0; cz <= cz1; cz++) {
                        TerrainChunk ch = terrain.Terrain.GetChunkAtCoords(cx, cz);
                        if (ch == null) {
                            long key = ChunkKey(cx, cz);
                            if (!s_pendingChunkPlanes.TryGetValue(key, out var list)) {
                                list = new List<PendingCutPlane>();
                                s_pendingChunkPlanes[key] = list;
                            }
                            if (!list.Contains(plane)) list.Add(plane);
                            pendingChunks++;
                        } else {
                            job.ScanChunks.Add(new Point2(cx, cz));
                            loadedChunks++;
                        }
                    }
                }
                job.PendingChunks = pendingChunks;
                if (s_worldJob != null) {
                    Log.Warning("[Sukuna] 上一发空间斩批处理尚未完成，已被新一发接替（未完成条带按当前进度结束）。");
                }
                s_worldJob = job;
                Log.Information($"[Sukuna] 空间斩·斩断世界 启动（无 LOD · 三维准星方向 {angleDesc} · 水平横向各500）：玩家=({playerPos.X:0.0},{playerPos.Y:0.0},{playerPos.Z:0.0}) 准星起点=({P0.X:0.0},{P0.Y:0.0},{P0.Z:0.0}) 方向F=({f.X:0.00},{f.Y:0.00},{f.Z:0.00}) 横向R=({r.X:0.00},{r.Y:0.00},{r.Z:0.00}) 平面法线N=({n.X:0.00},{n.Y:0.00},{n.Z:0.00}) 前向=0~1000格 左侧=-500格 右侧=+500格 批次=20条带×1000格；已加载区块={loadedChunks} 待加载区块={pendingChunks}（生成时自动补切，不截断）；正面12×12棋盘破坏={faceBroken} 保留={faceKept}；被切中的生物数量={cutEntities}");
            } else {
                Log.Information($"[Sukuna] 空间斩·斩断世界 启动（方块破坏开关=关闭 · 三维准星方向 {angleDesc} · 水平横向各500）：准星起点=({P0.X:0.0},{P0.Y:0.0},{P0.Z:0.0}) 方向F=({f.X:0.00},{f.Y:0.00},{f.Z:0.00}) 横向R=({r.X:0.00},{r.Y:0.00},{r.Z:0.00}) 平面法线N=({n.X:0.00},{n.Y:0.00},{n.Z:0.00})；按开关设定跳过全部方块破坏与12×12棋盘（0块破坏），仅保留黑白三维斩击视觉与实体制伤；被切中的生物数量={cutEntities}");
            }

            ShakeTimer = MathF.Max(ShakeTimer, 2.4f);
            SpaceFlashTimer = 0.14f;
            CastAnimTimer = 1.9f; CastAnimType = 5;
            PlaySnd("world_cut", 1f, 0.9f);
            PlaySnd("domain_open", 0.85f, 0.72f, 0.12f);
            Log.Information($"[Sukuna] 空间斩消耗日志：消耗咒力={SkillCosts[5]:0}，当前剩余={Curse:0}/{MaxCurse:0}；方块破坏=大技能始终开（破坏开关={(SukunaConfig.AllowTechniqueBlockDestruction ? "开" : "关")}）");
            Msg(player.ComponentGui, $"空间斩·斩断世界（{angleDesc} · 前向1000 × 左右各500 · 无LOD三维真实剖切中 · 已切断实体 {cutEntities} · 方块破坏=大技能始终开）", new Color(235, 240, 255));
        }

        // ===== 空间斩批处理：20 条 1000 格长条带逐条推进，真实 Cube-Plane 剖切全部已加载非空气实体方块 =====
        const int WorldCutStripCount = 20;
        const float WorldCutStripWidth = 50f;
        const int WorldCutScanBudgetMs = 3;
        const int WorldCutSliceBudgetMs = 6;

        class PendingCutPlane {
            public Vector3 P0, F, R, N;
            public float ForwardRange = 1000f, HalfWidth = 500f;
        }
        class WorldCutJob {
            public Project Project; public ComponentPlayer Caster; public SubsystemTerrain Terrain;
            public Vector3 P0, F, R, N;
            public float ForwardRange = 1000f, HalfWidth = 500f;
            public List<Point2> ScanChunks = new();
            public int ScanChunkCursor, ScannedChunksTotal;
            public List<WorldCutCell>[] Strips = new List<WorldCutCell>[WorldCutStripCount];
            public int[] StripSliced = new int[WorldCutStripCount];
            public int StripCursor;
            public int TotalNonAir, TotalSlices, PendingChunks, EntityCutCount, FaceBroken;
            public int LeftNonAir, RightNonAir, LeftSlices, RightSlices;
            public int FinishedStrips;
            public long CommandLog, StartMs, ProcessStartMs, LastFrameMs, MaxFrameMs;
            public long StripStartMs, ProcessElapsedMs;
            public int Frames, ScanFrames;
            public HashSet<TerrainChunk> Touched = new();
            public HashSet<long> CutKeys = new();
            public bool ScanDone;
            public WorldCutJob() {
                for (int i = 0; i < WorldCutStripCount; i++) Strips[i] = new List<WorldCutCell>();
            }
        }

        static long ChunkKey(int cx, int cz) => ((long)cx << 32) ^ (uint)cz;
        static long WorldCutKey(int x, int y, int z) => ((long)(x & 0x1FFFFFF) << 34) | ((long)(z & 0x1FFFFFF) << 9) | (long)(y & 0x1FF);

        static bool IsCuttableValue(int value) {
            int c = Terrain.ExtractContents(value);
            if (c <= 0 || c >= BlocksManager.Blocks.Length) return false;
            Block b = BlocksManager.Blocks[c];
            if (b is BedrockBlock) return false;
            return b.IsCollidable_(value);
        }

        // 在单个区块内只遍历“切平面横穿的列/高度段”：按平面方程求 y 范围，不做整块 16×256×16 三重循环扫空气
        static void CollectCutCellsFromChunk(TerrainChunk ch, Vector3 P0, Vector3 F, Vector3 R, Vector3 N, float forwardRange, float halfWidth,
            List<WorldCutCell> cells, HashSet<long> keysOut, out int leftCount, out int rightCount) {
            leftCount = 0; rightCount = 0;
            if (ch == null || cells == null) return;
            int x0 = ch.Origin.X, z0 = ch.Origin.Y;
            float nx = N.X, ny = N.Y, nz = N.Z;
            float absNx = MathF.Abs(nx), absNy = MathF.Abs(ny), absNz = MathF.Abs(nz);
            float halfExt = 0.5f * (absNx + absNy + absNz) - 0.0008f;
            if (halfExt <= 0f) return;
            float fx = F.X, fy = F.Y, fz = F.Z;
            for (int lx = 0; lx < 16; lx++) {
                int x = x0 + lx;
                float dxc = x + 0.5f - P0.X;
                for (int lz = 0; lz < 16; lz++) {
                    int z = z0 + lz;
                    float dzc = z + 0.5f - P0.Z;
                    float lat = dxc * R.X + dzc * R.Z;
                    if (lat < -halfWidth - 0.95f || lat > halfWidth + 0.95f) continue;
                    // dc(y) = h + (y+0.5)*ny，其中 h = dxc*nx + dzc*nz - P0.Y*ny
                    float h = dxc * nx + dzc * nz - P0.Y * ny;
                    int yMin = 0, yMax = 255;
                    if (absNy > 0.02f) {
                        float a = (-halfExt - h) / ny, b = (halfExt - h) / ny;
                        float cmin = MathF.Min(a, b), cmax = MathF.Max(a, b);
                        int ymin = (int)MathF.Ceiling(cmin - 0.5f);
                        int ymax = (int)MathF.Floor(cmax - 0.5f);
                        if (ymin > yMin) yMin = ymin;
                        if (ymax < yMax) yMax = ymax;
                    } else {
                        // 近竖直切面：平面几乎与 Y 平行，只保留横向距离确实落在切面厚度内的列
                        float maxShift = absNy * 256f + 0.02f;
                        if (MathF.Abs(h) - maxShift > halfExt) continue;
                    }
                    if (yMin < 0) yMin = 0;
                    if (yMax > 255) yMax = 255;
                    if (yMin > yMax) continue;
                    if (MathF.Abs(fy) > 0.001f) {
                        // fwd(y) = dxc*fx + (y+0.5-P0.Y)*fy + dzc*fz
                        float fbase = dxc * fx + dzc * fz - P0.Y * fy + 0.5f * fy;
                        float a = (-1.0f - fbase) / fy, b = (forwardRange + 1.0f - fbase) / fy;
                        float fmin = MathF.Min(a, b), fmax = MathF.Max(a, b);
                        int ymin = (int)MathF.Floor(fmin);
                        int ymax = (int)MathF.Ceiling(fmax);
                        if (ymin > yMin) yMin = ymin;
                        if (ymax < yMax) yMax = ymax;
                        if (yMin > yMax) continue;
                    } else {
                        float fwdCol = dxc * fx + dzc * fz;
                        if (fwdCol < -1.0f || fwdCol > forwardRange + 1.0f) continue;
                    }
                    if (yMin < 0) yMin = 0;
                    if (yMax > 255) yMax = 255;
                    if (yMin > yMax) continue;
                    for (int y = yMin; y <= yMax; y++) {
                        float cy = y + 0.5f;
                        float dc = h + cy * ny;
                        if (MathF.Abs(dc) >= halfExt) continue;
                        float fwd = dxc * fx + (cy - P0.Y) * fy + dzc * fz;
                        if (fwd < -1.0f || fwd > forwardRange + 1.0f) continue;
                        int value = ch.GetCellValueFast(lx, y, lz);
                        if (!IsCuttableValue(value)) continue; // 跳过空气与非实体方块
                        cells.Add(new WorldCutCell { X = x, Y = y, Z = z, Value = value, Order = fwd });
                        if (keysOut != null) keysOut.Add(WorldCutKey(x, y, z));
                        if (lat < 0f) leftCount++; else rightCount++;
                    }
                }
            }
        }

        static void UpdateWorldCutJob(Project project, float dt) {
            WorldCutJob job = s_worldJob;
            if (job == null || project == null || job.Project != project) return;
            long frameStart = Environment.TickCount64;
            job.Frames++;
            try {
                var terrain = job.Terrain ?? project.FindSubsystem<SubsystemTerrain>(false);
                if (terrain == null) { s_worldJob = null; return; }
                job.Terrain = terrain;
                if (!job.ScanDone) {
                    UpdateWorldCutScan(job, terrain, frameStart);
                } else {
                    UpdateWorldCutSlices(job, terrain, frameStart);
                }
            } catch (Exception e) {
                Log.Warning("[Sukuna] 空间斩批处理异常：" + e.Message);
                s_worldJob = null;
            }
            long end = Environment.TickCount64;
            long frameMs = end - frameStart;
            if (frameMs > job.MaxFrameMs) job.MaxFrameMs = frameMs;
            job.LastFrameMs = end;
        }

        static void UpdateWorldCutScan(WorldCutJob job, SubsystemTerrain terrain, long frameStart) {
            long budgetStart = Environment.TickCount64;
            var temp = new List<WorldCutCell>(256);
            while (job.ScanChunkCursor < job.ScanChunks.Count) {
                if (Environment.TickCount64 - budgetStart >= WorldCutScanBudgetMs) break;
                Point2 cc = job.ScanChunks[job.ScanChunkCursor++];
                TerrainChunk ch = terrain.Terrain.GetChunkAtCoords(cc.X, cc.Y);
                if (ch == null) continue;
                job.ScannedChunksTotal++;
                temp.Clear();
                CollectCutCellsFromChunk(ch, job.P0, job.F, job.R, job.N, job.ForwardRange, job.HalfWidth, temp, null, out _, out _);
                for (int i = 0; i < temp.Count; i++) {
                    WorldCutCell cell = temp[i];
                    float dx = cell.X + 0.5f - job.P0.X, dz = cell.Z + 0.5f - job.P0.Z;
                    float lat = dx * job.R.X + dz * job.R.Z;
                    int si = MathUtils.Clamp((int)((lat + job.HalfWidth) / WorldCutStripWidth), 0, WorldCutStripCount - 1);
                    job.Strips[si].Add(cell);
                    job.CutKeys.Add(WorldCutKey(cell.X, cell.Y, cell.Z));
                    job.TotalNonAir++;
                    if (lat < 0f) job.LeftNonAir++; else job.RightNonAir++;
                }
            }
            if (job.ScanChunkCursor >= job.ScanChunks.Count) {
                for (int i = 0; i < WorldCutStripCount; i++) {
                    if (job.Strips[i].Count > 1) job.Strips[i].Sort((a, b) => a.Order.CompareTo(b.Order));
                }
                job.ScanDone = true;
                job.ProcessStartMs = Environment.TickCount64;
                job.ScanFrames = job.Frames;
                Log.Information($"[Sukuna] 空间斩批处理扫描完成：已加载区块={job.ScannedChunksTotal} 切平面横穿的非空气实体方块={job.TotalNonAir}（左侧 -500~0={job.LeftNonAir}，右侧 0~+500={job.RightNonAir}）；20 条 1000 格长条带待逐条剖切；待加载区块={job.PendingChunks} 将持续登记补切；扫描帧数={job.ScanFrames}");
            }
        }

        static void UpdateWorldCutSlices(WorldCutJob job, SubsystemTerrain terrain, long frameStart) {
            long budgetStart = Environment.TickCount64;
            while (job.StripCursor < WorldCutStripCount) {
                if (Environment.TickCount64 - budgetStart >= WorldCutSliceBudgetMs) break;
                int si = job.StripCursor;
                List<WorldCutCell> strip = job.Strips[si];
                job.StripStartMs = Environment.TickCount64;
                // 整条 1000 格长条带合并进一个统一的批处理 Mesh（任意平面裁切、保留原贴图 UV、GPU 错位滑落）
                int built = 0;
                if (strip.Count > 0 && Fx != null) {
                    built = Fx.AddWorldCutBatch(terrain, strip, job.CutKeys, job.P0, job.R, job.N, s_texSliceAtlas, s_texCap);
                }
                int cleared = 0;
                for (int i = 0; i < strip.Count; i++) {
                    WorldCutCell cell = strip[i];
                    if (FastClearCell(terrain, cell.X, cell.Y, cell.Z, job.Touched, true)) cleared++;
                }
                if (job.Touched.Count > 0) {
                    CommitFastClear(terrain, job.Touched);
                    job.Touched.Clear();
                }
                job.StripSliced[si] = built;
                job.TotalSlices += built;
                bool leftSide = si < WorldCutStripCount / 2;
                if (leftSide) { job.LeftSlices += built; } else { job.RightSlices += built; }
                float lat0 = -job.HalfWidth + si * WorldCutStripWidth;
                float lat1 = lat0 + WorldCutStripWidth;
                long batchMs = Environment.TickCount64 - job.StripStartMs;
                Log.Information($"[Sukuna] 空间斩批次 {si + 1:00}/{WorldCutStripCount} [{(leftSide ? "左侧" : "右侧")}]（准星基准横向 {lat0:0}~{lat1:0} · 沿射线长 1000 格）：非空气方块={strip.Count}，Cube-Plane 实际剖切={built}，实际清除方块={cleared}，该侧累计非空气={(leftSide ? job.LeftNonAir : job.RightNonAir)} 该侧累计剖切={(leftSide ? job.LeftSlices : job.RightSlices)}，合并Mesh顶点={(Fx != null ? Fx.WorldCutBatchesTotalVerts : 0)}，累计剖切总数={job.TotalSlices}，累计被切中的生物数量={job.EntityCutCount}，本批耗时={batchMs}ms");
                job.FinishedStrips++;
                job.StripCursor++;
            }
            if (job.Touched.Count > 0) {
                CommitFastClear(terrain, job.Touched);
                job.Touched.Clear();
            }
            if (job.StripCursor >= WorldCutStripCount) {
                long now = Environment.TickCount64;
                job.ProcessElapsedMs = now - job.ProcessStartMs;
                long totalMs = now - job.StartMs;
                Log.Information($"[Sukuna] 空间斩·斩断世界 全部批次完成（三维准星方向）：左侧 -500~0 非空气={job.LeftNonAir} 实际剖切={job.LeftSlices}；右侧 0~+500 非空气={job.RightNonAir} 实际剖切={job.RightSlices}；前向=0~1000；批次={WorldCutStripCount}；切面横穿非空气总方块={job.TotalNonAir}；Cube-Plane 实际剖切总块数={job.TotalSlices}；被切中的生物数量={job.EntityCutCount}；未加载区块登记={job.PendingChunks}（区块生成时自动补切，不截断）；批处理耗时={job.ProcessElapsedMs}ms；总耗时={totalMs}ms；处理帧数={job.Frames}；最大单帧增量={job.MaxFrameMs}ms；当前FPS≈{s_smoothedFps:0}");
                try {
                    ComponentPlayer p = job.Caster ?? GetPlayer(job.Project);
                    if (p != null) Msg(p.ComponentGui, $"空间斩·斩断世界 完成：左侧切 {job.LeftSlices} 块 / 右侧切 {job.RightSlices} 块 · 总计 {job.TotalSlices} 块 · 切断生物 {job.EntityCutCount} · 待加载区块自动补切 {job.PendingChunks}", new Color(235, 240, 255));
                } catch { }
                s_worldJob = null;
            }
        }

        // 区块生成时自动补切：凡空间斩覆盖到但当时尚未加载的区块，生成后立刻按同一三维切面/范围真实剖切
        public static void OnTerrainChunkGenerated(TerrainChunk chunk) {
            try {
                if (chunk == null) return;
                long key = ChunkKey(chunk.Coords.X, chunk.Coords.Y);
                if (!s_pendingChunkPlanes.TryGetValue(key, out var planes) || planes == null || planes.Count == 0) return;
                Project project = GameManager.Project;
                if (project == null) return;
                EnsureAssets(project);
                SubsystemTerrain terrain = project.FindSubsystem<SubsystemTerrain>(false);
                int x0 = chunk.Origin.X, z0 = chunk.Origin.Y;
                int totalNonAir = 0, totalSliced = 0;
                foreach (PendingCutPlane plane in planes) {
                    if (plane == null) continue;
                    var cells = new List<WorldCutCell>();
                    var keys = new HashSet<long>();
                    CollectCutCellsFromChunk(chunk, plane.P0, plane.F, plane.R, plane.N, plane.ForwardRange, plane.HalfWidth, cells, keys, out int leftN, out int rightN);
                    int nonAir = cells.Count, sliced = 0;
                    if (nonAir > 0) {
                        if (Fx != null) sliced = Fx.AddWorldCutBatch(terrain, cells, keys, plane.P0, plane.R, plane.N, s_texSliceAtlas, s_texCap);
                        for (int i = 0; i < cells.Count; i++) {
                            WorldCutCell c = cells[i];
                            chunk.SetCellValueFast(c.X - x0, c.Y, c.Z - z0, 0);
                        }
                        chunk.ModificationCounter++;
                    }
                    totalNonAir += nonAir; totalSliced += sliced;
                    try {
                        terrain?.TerrainUpdater?.DowngradeChunkNeighborhoodState(chunk.Coords, 1, TerrainChunkState.InvalidVertices1, true);
                    } catch { }
                    Log.Information($"[Sukuna] 空间斩区块加载补切：chunk=({chunk.Coords.X},{chunk.Coords.Y}) 切平面横穿非空气方块={nonAir}（左={leftN} 右={rightN}） Cube-Plane实际剖切={sliced}");
                }
                s_pendingChunkPlanes.Remove(key);
                if (totalNonAir > 0) Log.Information($"[Sukuna] 空间斩区块加载补切汇总：chunk=({chunk.Coords.X},{chunk.Coords.Y}) 非空气={totalNonAir} 剖切={totalSliced}");
            } catch (Exception e) {
                Log.Warning("[Sukuna] 空间斩区块加载补切失败：" + e.Message);
            }
        }

        // 生物实体一刀两断：三维切平面横穿就触发上下半身分离 + 致命切割伤害（玩家同样生效）
        static int CutEntitiesOnPlane(ComponentPlayer caster, Vector3 P0, Vector3 F, Vector3 R, Vector3 N, float forwardRange, float halfWidth) {
            int count = 0;
            try {
                Project project = caster?.Project ?? GameManager.Project;
                if (project == null) return 0;
                var bodies = project.FindSubsystem<SubsystemBodies>(false);
                if (bodies == null) return 0;
                long now = Environment.TickCount64;
                if (s_entityBisectMs.Count > 64) {
                    var expired = new List<int>();
                    foreach (var kv in s_entityBisectMs) if (now - kv.Value > 8000) expired.Add(kv.Key);
                    for (int i = 0; i < expired.Count; i++) s_entityBisectMs.Remove(expired[i]);
                }
                foreach (ComponentBody body in bodies.Bodies) {
                    if (body == null || body.Entity == null) continue;
                    Entity entity = body.Entity;
                    if (caster != null && caster.Entity == entity) continue; // 施术者本人不切自己；联机伙伴玩家照常被切
                    if (s_entityBisectMs.TryGetValue(entity.Id, out long lastMs) && now - lastMs < 8000) continue;
                    ComponentHealth health = null;
                    try { health = entity.FindComponent<ComponentHealth>(); } catch { }
                    if (health == null || health.Health <= 0f) continue;
                    BoundingBox bb = body.BoundingBox;
                    // 三维包围盒到切平面的有符号距离范围：必须真正一正一负（平面横穿身体内部）
                    float minD = 0f, maxD = 0f;
                    float[] bmin = { bb.Min.X - P0.X, bb.Min.Y - P0.Y, bb.Min.Z - P0.Z };
                    float[] bmax = { bb.Max.X - P0.X, bb.Max.Y - P0.Y, bb.Max.Z - P0.Z };
                    float[] nn = { N.X, N.Y, N.Z };
                    for (int a = 0; a < 3; a++) {
                        if (nn[a] >= 0f) { minD += nn[a] * bmin[a]; maxD += nn[a] * bmax[a]; }
                        else { minD += nn[a] * bmax[a]; maxD += nn[a] * bmin[a]; }
                    }
                    if (!(minD < -0.04f && maxD > 0.04f)) continue; // 切平面必须真正横穿身体内部
                    Vector3 center = (bb.Min + bb.Max) * 0.5f;
                    Vector3 rel = center - P0;
                    float fwd = rel.X * F.X + rel.Y * F.Y + rel.Z * F.Z;
                    float lat = rel.X * R.X + rel.Y * R.Y + rel.Z * R.Z;
                    if (fwd < -1.0f || fwd > forwardRange + 1.0f) continue;
                    if (MathF.Abs(lat) > halfWidth + 1.0f) continue;
                    ComponentCreature creature = entity.FindComponent<ComponentCreature>();
                    ComponentPlayer targetPlayer = creature as ComponentPlayer;
                    bool isPlayer = targetPlayer != null;
                    string label = isPlayer ? (targetPlayer.PlayerData?.Name ?? "Player") : (creature?.DisplayName ?? entity.GetType().Name);
                    Vector3 size = bb.Max - bb.Min;
                    bool humanoid = isPlayer || (size.Y >= 1.15f && MathF.Max(size.X, size.Z) <= 1.35f && MathF.Abs(size.X - size.Z) <= 0.38f * MathF.Max(0.2f, MathF.Max(size.X, size.Z)));
                    Vector3 fwdDir = new Vector3(F.X, 0f, F.Z);
                    if (fwdDir.LengthSquared() < 0.04f) {
                        try {
                            Vector3 look = Vector3.Transform(Vector3.UnitZ, body.Rotation);
                            look.Y = 0f;
                            if (look.LengthSquared() > 0.04f) fwdDir = look;
                            else fwdDir = Vector3.UnitZ;
                        } catch { fwdDir = Vector3.UnitZ; }
                    }
                    fwdDir = Vector3.Normalize(fwdDir);
                    // 视觉切高：按切平面与该生物竖直中心线交点计算；近竖直切面取半身高
                    float cutLocal;
                    if (MathF.Abs(N.Y) > 0.05f) {
                        float planeYatCenter = P0.Y - (N.X * (center.X - P0.X) + N.Z * (center.Z - P0.Z)) / N.Y;
                        cutLocal = planeYatCenter - bb.Min.Y;
                    } else {
                        cutLocal = size.Y * 0.5f;
                    }
                    if (isPlayer) cutLocal = size.Y * 0.52f; // 玩家 2.5 条悟演出固定在腰腹高度，保证上下半身完整分离
                    float sign = (entity.Id & 1) == 0 ? 1f : -1f;
                    if (lat < 0f) sign = -sign;
                    // 仅玩家保留“上下半身分离”演出；其他生物不生成自定义残躯，只结算致命切割
                    if (isPlayer) Fx?.AddEntityCut(bb.Min, R, fwdDir, cutLocal, size, humanoid, true, label, sign);
                    s_entityBisectMs[entity.Id] = now;
                    float before = health.Health;
                    // 空间斩（世界斩）：100% 百分比真实伤害，直接斩杀/扣除目标最大生命值的 100%
                    float beforePts = before * 120f;
                    try { health.Injure(2f, caster, true, "咒术·空间斩·100%最大生命真实伤害"); } catch { }
                    if (health.Health > 0f) {
                        try { health.Injure(20f, caster, true, "咒术·空间斩·100%最大生命真实伤害"); } catch { }
                    }
                    Log.Information($"[Sukuna][Damage] 空间斩 100%最大生命真实伤害：目标={label} 伤害={beforePts:0.0}点（最大生命120点×100%） 生命 {before:0.000}→{health.Health:0.000}");
                    count++;
                    Log.Information($"[Sukuna] 空间斩·一刀两断：目标={label} 类别={(humanoid ? "人形/玩家" : "生物")} 位置=({center.X:0.0},{center.Y:0.0},{center.Z:0.0}) 切面法线=({N.X:0.00},{N.Y:0.00},{N.Z:0.00}) 前向={fwd:0.0} 横向={lat:0.0} 局部切高={cutLocal:0.00}/{size.Y:0.00} 生命 {before:0.00}→{health.Health:0.00}（{(isPlayer ? "致命切割 + 玩家上下半身分离演出" : "致命切割；其他生物不生成自定义残躯")}）");
                }
            } catch (Exception e) {
                Log.Warning("[Sukuna] 空间斩生物切断异常：" + e.Message);
            }
            return count;
        }

        // ===== 领域展开 · 伏魔御厨子 =====
        static void CastDomain(ComponentPlayer player) {
            if (Identity != CursedIdentity.Sukuna) {
                Log.Warning($"[Sukuna][Domain][Guard] 拒绝展开伏魔御厨子：当前 Identity={Identity}（非 Sukuna）");
                return;
            }
            if (SuperMeltdownTimer > 0f) {
                FlashTimer = 0.7f;
                Log.Information($"[Sukuna][Clash] 超级熔断中（{SuperMeltdownTimer:0.0}s）：领域展开被锁死，无法使用");
                Msg(player.ComponentGui, $"超级熔断中 {SuperMeltdownTimer:0.0}s —— 领域与术式全部锁死", new Color(255, 80, 90));
                return;
            }
            if (IsDomainActive) {
                EndDomain(player, false);
                return;
            }
            if (DomainCooldown > 0f) {
                FlashTimer = 0.6f; Toast($"领域冷却中：还需 {DomainCooldown:0.0}s", 1.8f); return;
            }
            if (Curse < DomainCost) {
                FlashTimer = 0.7f; Toast($"咒力不足！领域展开需要 {DomainCost:0}", 1.8f); return;
            }
            // 领域归属隔离：若检测到五条悟无量空处残留，先彻底清理，绝不让宿傩领域继承任何五条悟内容
            if (GojoDomainTimer > 0f || GojoDomainType != DomainType.None) {
                StopDomainMusic();
                if (Fx != null) Fx.ClearDomainFx();
                ClearGojoResidualForSwitch();
            }
            Curse -= DomainCost;
            Log.Information($"[Sukuna] 释放 领域展开·伏魔御厨子（DomainType={DomainType.MalevolentShrine}） 消耗咒力={DomainCost:0}，剩余咒力={Curse:0}/{MaxCurse:0}");
            SukunaDomainType = DomainType.MalevolentShrine;
            DomainTimer = DomainDuration;
            DomainCooldown = DomainCooldownMax;
            s_domainCenter = player.ComponentBody.Position;
            s_domainGroundY = MathF.Floor(s_domainCenter.Y - 1f);
            s_domainCarveTick = s_domainSlashTick = s_domainMobTick = 0f;
            s_domainRingTick = 0.5f;
            s_domainCols = new List<Vector2>();
            int R = (int)DomainRadius;
            for (int dx = -R; dx <= R; dx++)
                for (int dz = -R; dz <= R; dz++) {
                    float r2 = dx * dx + dz * dz;
                    if (r2 <= DomainRadius * DomainRadius && r2 >= 6.25f) s_domainCols.Add(new Vector2(dx, dz));
                }
            s_domainCols = s_domainCols.OrderBy(v => v.X * v.X + v.Y * v.Y).ToList();
            s_domainColIdx = 0; s_domainCarvedCells = 0; s_domainCarveLogTimer = 1.0f;
            GetView(player, out Vector3 eye, out Vector3 dir);
            Vector3 f = SafeDir(new Vector3(dir.X, 0, dir.Z));
            Vector3 rgt = Vector3.Cross(f, Vector3.UnitY);
            if (rgt.LengthSquared() < 0.01f) rgt = Vector3.UnitX;
            rgt = Vector3.Normalize(rgt);
            // 宿傩专属【伏魔御厨子】3D 神龛：严格位于玩家正后方，领域期间每帧随玩家位置/朝向实时对齐
            Vector3 bodyFwd = f;
            try {
                Vector3 bf = player.ComponentBody.Matrix.Forward; bf.Y = 0f;
                if (bf.LengthSquared() > 1e-4f) bodyFwd = Vector3.Normalize(bf);
            } catch { }
            Vector3 shrineBase = new Vector3(s_domainCenter.X, s_domainGroundY + 0.35f, s_domainCenter.Z) - bodyFwd * DomainShrineBehind;
            float shrineYaw = MathF.Atan2(bodyFwd.X, bodyFwd.Z);
            s_shrineWatchTimer = 0.05f; s_lastShrineLogYaw = 999f;
            Log.Information($"[Sukuna][Shrine] 领域展开神龛生成：模型=伏魔御厨子(巨型黑红鸟居+四眼骨颅+獠牙巨口) 位置=玩家正后方{DomainShrineBehind:0.0}格 玩家=({s_domainCenter.X:0.0},{s_domainCenter.Y:0.0},{s_domainCenter.Z:0.0}) 玩家朝向=({bodyFwd.X:0.00},{bodyFwd.Z:0.00}) 神龛底=({shrineBase.X:0.0},{shrineBase.Y:0.0},{shrineBase.Z:0.0}) yaw={shrineYaw:0.00}");
            AwakenFlashMax = 0.24f; AwakenFlashTimer = 0.24f; ShakeTimer = 2.0f;
            CastAnimType = 9; CastAnimTimer = 2.2f;
            BigMsg("领域展开", "伏魔御厨子 · Malevolent Shrine", 2.8f);
            Toast($"领域展开 · 伏魔御厨子 · 再按 [{SukunaConfig.DomainName}] 提前收束", 3.2f);
            Msg(player.ComponentGui, "「领域展开」—— 伏魔御厨子", new Color(255, 35, 45));
            TriggerYsmPose("domain", 2.6f);
            PlaySnd("domain_open", 1f, 0.78f);
            PlaySnd("unlock", 0.9f, 0.72f, 0.15f);
            PlayDomainMusic(DomainType.MalevolentShrine);
            if (Fx != null) {
                // 真正 3D 神龛模型（所给神龛图集网格）+ 领域结界贴图 + 细血环
                Fx.AddShrine3DFollow(s_texShrineAtlas, player, DomainShrineBehind, 0.35f, DomainShrineScale, DomainDuration + 1.8f, Color.White, 0f, 14f, 1.5f);
                if (s_texDomainRing != null) {
                    float R2 = DomainRadius;
                    Fx.AddQuad(s_texDomainRing, s_domainCenter + new Vector3(-R2, 0.16f, -R2), s_domainCenter + new Vector3(R2, 0.16f, -R2),
                        s_domainCenter + new Vector3(R2, 0.16f, R2), s_domainCenter + new Vector3(-R2, 0.16f, R2),
                        new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0), new Vector2(0, 0), new Color(120, 8, 16, 52), DomainDuration + 0.8f, false);
                }
                AddGroundRing(s_domainCenter + new Vector3(0, 0.20f, 0), DomainRadius - 0.7f, 0.14f, DomainDuration + 0.6f, new Color(255, 58, 74));
                AddGroundRing(s_domainCenter + new Vector3(0, 0.24f, 0), DomainRadius - 3.0f, 0.09f, DomainDuration + 0.6f, new Color(210, 28, 44), 0.15f);
                AddGroundRing(s_domainCenter + new Vector3(0, 0.27f, 0), 5.2f, 0.08f, DomainDuration + 0.6f, new Color(235, 36, 50), 0.3f);
                // 极细边界血丝柱（0.065 格宽），只勾勒领域轮廓不挡视野
                for (int i = 0; i < 12; i++) {
                    float a = i / 12f * MathF.PI * 2f;
                    Vector3 edge = s_domainCenter + new Vector3(MathF.Cos(a), 0, MathF.Sin(a)) * (DomainRadius - 1.0f);
                    Fx.AddBeam(null, edge + new Vector3(0, 0.1f, 0), edge + new Vector3(0, 10.5f, 0), new Vector3(MathF.Cos(a), 0, MathF.Sin(a)), 0.06f, new Color(255, 180, 190), new Color(90, 8, 20), 1.6f, i * 0.03f);
                }
            }
        }

        static void EndDomain(ComponentPlayer player, bool natural) {
            DomainTimer = 0f;
            SukunaDomainType = DomainType.None;
            SukunaBody.OnDomainEnded();
            FlashTimer = 0f; AwakenFlashTimer = 0f;
            StopDomainMusic();
            Log.Information($"[Sukuna] 领域收束：累计破坏方块={s_domainCarvedCells}（领域属大技能：始终允许破块；破坏开关={(SukunaConfig.AllowTechniqueBlockDestruction ? "开" : "关")}）");
            Toast(natural ? "伏魔御厨子 · 领域收束 —— 只余涩谷荒地" : "伏魔御厨子 · 领域提前收束", 3.0f);
            PlaySnd("domain_slice", 0.85f, 0.72f);
            if (player != null) Msg(player.ComponentGui, "领域收束 —— 斩击风暴止息", new Color(255, 140, 150));
        }

        static void UpdateDomain(ComponentPlayer player, float d) {
            // 严格领域归属校验：只有 DomainType == MalevolentShrine 的实例才允许神龛跟随、宿傩斩击、削平与必中伤害
            if (SukunaDomainType != DomainType.MalevolentShrine || DomainTimer <= 0f) { DomainTimer = 0f; SukunaDomainType = DomainType.None; return; }
            if (IsDomainClashActive) return; // 领域对抗期间冻结常规领域倒计时与必中伤害（由 UpdateDomainClash 接管）
            Project project = player.Project;
            SubsystemTerrain terrain = project.FindSubsystem<SubsystemTerrain>(true);
            DomainTimer -= d;
            if (DomainTimer <= 0f) { EndDomain(player, true); return; }
            GetView(player, out _, out Vector3 vd);
            Vector3 f = SafeDir(new Vector3(vd.X, 0, vd.Z));
            // 神龛跟随校验日志：玩家转向时记录神龛实际位置始终在正后方、yaw 随朝向对齐
            s_shrineWatchTimer -= d;
            if (s_shrineWatchTimer <= 0f) {
                s_shrineWatchTimer = 0.35f;
                try {
                    Vector3 bf = player.ComponentBody.Matrix.Forward; bf.Y = 0f;
                    if (bf.LengthSquared() > 1e-4f) {
                        bf = Vector3.Normalize(bf);
                        float yaw = MathF.Atan2(bf.X, bf.Z);
                        float dy = MathF.Abs(MathF.IEEERemainder(yaw - s_lastShrineLogYaw, MathF.Tau));
                        if (dy > 0.35f && Fx != null) {
                            for (int si = Fx.Shrines.Count - 1; si >= 0; si--) {
                                var sh = Fx.Shrines[si];
                                if (!sh.Is3D || sh.FollowOwner == null) continue;
                                Vector3 pp = player.ComponentBody.Position;
                                Vector3 to = new Vector3(sh.Pos.X - pp.X, 0f, sh.Pos.Z - pp.Z);
                                float dist = to.Length();
                                float dot = dist > 0.01f ? Vector3.Dot(to / dist, bf) : 0f;
                                Log.Information($"[Sukuna][Shrine] 跟随对齐：玩家=({pp.X:0.0},{pp.Y:0.0},{pp.Z:0.0}) 朝向=({bf.X:0.00},{bf.Z:0.00}) 神龛=({sh.Pos.X:0.0},{sh.Pos.Y:0.0},{sh.Pos.Z:0.0}) 距离={dist:0.0}格 后方点积={dot:0.00}(-1.00=正后方) 神龛yaw={sh.Yaw:0.00} 玩家yaw={yaw:0.00}");
                                s_lastShrineLogYaw = yaw;
                                break;
                            }
                        }
                    }
                } catch { }
            }

            // 1) 地形毁灭级削平：按距离从中心向外螺旋，严格跳过基岩并保护玩家脚下 2.5 格支撑点
            s_domainCarveTick -= d;
            if (s_domainCarveTick <= 0f && terrain != null && s_domainCols != null) {
                s_domainCarveTick = 0.075f;
                int budget = 110;
                while (budget-- > 0 && s_domainColIdx < s_domainCols.Count) {
                    Vector2 off = s_domainCols[s_domainColIdx++];
                    int x = (int)MathF.Floor(s_domainCenter.X) + (int)off.X;
                    int z = (int)MathF.Floor(s_domainCenter.Z) + (int)off.Y;
                    float rr = off.Length();
                    float rFrac = rr / DomainRadius;
                    int depth = (int)(13f * (1f - rFrac * 0.55f));
                    int top = (int)s_domainGroundY + 68;
                    int bot = (int)s_domainGroundY - depth;
                    for (int y = bot; y <= top; y++) if (BreakCell(terrain, x, y, z, true)) s_domainCarvedCells++;
                    // 每清理若干列喷出极细斩丝，不遮挡视野
                    if ((s_domainColIdx & 7) == 0 && Fx != null) {
                        Vector3 p = new Vector3(x + 0.5f, s_domainGroundY + Rnd(1f, 11f), z + 0.5f);
                        Vector3 ax = Vector3.Normalize(new Vector3(Rnd(-1, 1), Rnd(-0.7f, 0.7f), Rnd(-1, 1)));
                        Fx.AddBeam(null, p - ax * Rnd(1.8f, 3.6f), p + ax * Rnd(1.8f, 3.6f), Perp(ax), Rnd(0.06f, 0.09f), new Color(255, 242, 246), new Color(70, 4, 12), Rnd(0.26f, 0.4f));
                    }
                }
            }
            s_domainCarveLogTimer -= d;
            if (s_domainCarveLogTimer <= 0f) {
                s_domainCarveLogTimer = 2.0f;
                Log.Information($"[Sukuna] 领域展开·地形削平：已处理列={s_domainColIdx}/{s_domainCols?.Count ?? 0} 累计破坏方块={s_domainCarvedCells}（领域属大技能：始终允许破块；破坏开关={(SukunaConfig.AllowTechniqueBlockDestruction ? "开" : "关")}）");
            }

            // 2) 漫天细密高频的锐利斩击丝（0.06~0.11 格宽，控制同屏数量，不糊屏）
            s_domainSlashTick -= d;
            if (s_domainSlashTick <= 0f && Fx != null) {
                s_domainSlashTick = 0.095f;
                for (int i = 0; i < 2; i++) {
                    float a = Rnd(0f, 6.28f), r = Rnd(4.5f, DomainRadius - 1f);
                    Vector3 c = s_domainCenter + new Vector3(MathF.Cos(a) * r, Rnd(-2f, 14f), MathF.Sin(a) * r);
                    Vector3 ax = Vector3.Normalize(new Vector3(Rnd(-1, 1), Rnd(-0.85f, 0.85f), Rnd(-1, 1)));
                    float len = Rnd(5f, 10.5f);
                    Fx.AddBeam(null, c - ax * len * 0.5f, c + ax * len * 0.5f, Perp(ax), Rnd(0.065f, 0.10f), new Color(255, 246, 250), new Color(72, 5, 14), Rnd(0.30f, 0.52f), Rnd(0f, 0.06f));
                }
                if (Rnd01() < 0.46f) {
                    // 天降细锐竖斩丝
                    float a = Rnd(0f, 6.28f), r = Rnd(4f, DomainRadius - 1f);
                    Vector3 g = s_domainCenter + new Vector3(MathF.Cos(a) * r, s_domainGroundY, MathF.Sin(a) * r);
                    Fx.AddBeam(null, g + new Vector3(0, 0.4f, 0), g + new Vector3(0, Rnd(8f, 15f), 0), new Vector3(MathF.Cos(a), 0, MathF.Sin(a)), Rnd(0.07f, 0.105f), new Color(255, 246, 250), new Color(72, 5, 14), Rnd(0.34f, 0.58f));
                }
                if (Rnd01() < 0.20f) {
                    float a = Rnd(0f, 6.28f), r = Rnd(6.5f, DomainRadius - 2f);
                    Vector3 c = s_domainCenter + new Vector3(MathF.Cos(a) * r, Rnd(0f, 12f), MathF.Sin(a) * r);
                    Vector3 n = Vector3.Normalize(new Vector3(Rnd(-1, 1), Rnd(-0.5f, 0.5f), Rnd(-1, 1)));
                    Vector3 side = Perp(n);
                    Vector3 p0 = c - side * Rnd(4.5f, 8f), p1 = c + side * Rnd(4.5f, 8f);
                    Vector3 bend = Vector3.Normalize(Vector3.Cross(n, side)) * Rnd(2.2f, 4.5f) * (RndInt(2) == 0 ? -1f : 1f);
                    List<Vector3> pts = BuildLineArc(p0, p1, bend, 0.9f);
                    Fx.AddThickArc(pts, Rnd(0.08f, 0.11f), new Color(255, 244, 248), new Color(72, 5, 14), Rnd(0.44f, 0.66f));
                }
                if (Rnd01() < 0.25f) PlaySnd("slash1_" + (char)('a' + RndInt(3)), 0.35f, Rnd(0.85f, 1.2f));
            }

            // 3) 领域必中：所有生物每秒累计 20 点切割伤害（120 血标尺），每 0.13s 按比例结算一次，附带密集交错斩痕
            s_domainMobTick -= d;
            if (s_domainMobTick <= 0f) {
                const float tick = 0.13f;
                s_domainMobTick = tick;
                float tickPoints = 20f * tick; // 20 点/秒
                try {
                    var bodies = project.FindSubsystem<SubsystemBodies>(false);
                    if (bodies != null) {
                        ComponentBody pbody = player.ComponentBody;
                        foreach (ComponentBody body in bodies.Bodies) {
                            if (body == pbody) continue;
                            if ((body.Position - s_domainCenter).LengthSquared() > DomainRadius * DomainRadius) continue;
                            var health = body.Entity.FindComponent<ComponentHealth>();
                            if (health == null || health.Health <= 0f) continue;
                            health.Injure(tickPoints / 120f, player, true, "咒术·伏魔御厨子");
                            Vector3 c = body.Position + new Vector3(0, 0.9f, 0);
                            for (int k = 0; k < 2; k++) {
                                Vector3 ax = Vector3.Normalize(new Vector3(Rnd(-1, 1), Rnd(-1, 1), Rnd(-1, 1)));
                                Fx?.AddThickCross(null, c, ax, Rnd(3.4f, 5.2f), Rnd(0.08f, 0.105f), new Color(255, 246, 250), Rnd(0.32f, 0.46f), Rnd(0f, 6.28f));
                            }
                            try { body.ApplyImpulse(new Vector3(Rnd(-1, 1), 2.5f, Rnd(-1, 1)) * 6f); } catch { }
                            s_domainDamageLogTimer -= tick;
                            if (s_domainDamageLogTimer <= 0f) {
                                s_domainDamageLogTimer = 1.0f;
                                Log.Information($"[Sukuna][Domain] 伏魔御厨子 必中切割：目标={SafeEntityName(body.Entity)} 每秒20.0点（120血标尺，本 tick {tickPoints:0.00} 点） 剩余生命={health.Health * 120f:0.0}/120");
                            }
                        }
                    }
                } catch { }
            }

            // 4) 周期扩散的暗红领域环
            s_domainRingTick -= d;
            if (s_domainRingTick <= 0f) {
                s_domainRingTick = 1.25f;
                AddGroundRing(s_domainCenter + new Vector3(0, 0.3f, 0), DomainRadius * Rnd(0.62f, 0.95f), 0.085f, 0.72f, new Color(245, 42, 58));
                if (Fx != null) {
                    Vector3 c = s_domainCenter + new Vector3(0, 2f, 0) + f * Rnd(2f, 8f);
                    Fx.AddThickCross(null, c, f, 6.5f, 0.095f, Color.White, 0.64f, Rnd(0f, 6.28f));
                }
            }
        }

        public static float ShakeOffset => ShakeTimer > 0f ? MathF.Sin(ShakeTimer * 90f) * MathF.Min(1f, ShakeTimer * 3f) : 0f;
    }
}