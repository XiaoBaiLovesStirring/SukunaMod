using System;
using System.Collections.Generic;
using System.Reflection;
using Engine;
using Engine.Graphics;
using Engine.Input;
using Engine.Media;
using HarmonyLib;
using GameEntitySystem;

namespace Game {
    /// <summary>现代最强 · 五条悟：六眼觉醒、苍/赫/茈/无下限、无量空处、领域对抗与超级熔断。</summary>
    public static partial class SukunaSystem {
        public const float GojoMaxCurse = 5000f;
        public const float GojoCurseRegenPerSec = 20f;
        public const float GojoDomainDuration = 30f;
        public const float GojoDomainCost = 1000f;
        public const float GojoDomainRadius = 26f;
        public const float SuperMeltdownDuration = 30f;
        public const float SukunaDomainDrainPerSec = 50f; // 持续消耗：10000×0.5%=50，此项为领域维持消耗
        public const float GojoDomainDrainPerSec = 30f;   // 五条悟领域维持消耗
        public const float VoidRadius = GojoDomainRadius;

        public static float GojoCurse;
        public static int GojoSelectedSkill;
        public static int GojoInfinityMode;
        public static float GojoDomainTimer;
        public static bool IsGojoDomainActive => GojoDomainTimer > 0f && GojoDomainType == DomainType.UnlimitedVoid;
        public static float SuperMeltdownTimer;
        public static bool IsDomainClashActive;
        public static float GojoFlashTimer;
        public static string GojoChantLine = "";
        public static float GojoChantTimer;
        public static float S_GOJO_LAST_CAST_TIME;
        public static bool IsRctLocked => IsDomainActive || IsGojoDomainActive || SuperMeltdownTimer > 0f;
        public static string RctLockReason => SuperMeltdownTimer > 0f ? $"超级熔断 {SuperMeltdownTimer:0.0}s" : (IsDomainActive ? "伏魔御厨子领域展开中" : (IsGojoDomainActive ? "无量空处领域展开中" : "无"));

        public static readonly string[] GojoSkillNames = {
            "1. 术式顺转 · 苍", "2. 术式反转 · 赫", "3. 虚式 · 茈", "4. 无下限术式"
        };
        public static readonly string[] GojoSkillShortNames = { "苍", "赫", "茈", "无下限" };
        public static readonly float[] GojoSkillCosts = { 20f, 20f, 100f, 0f };
        public static readonly string[] InfinityModeNames = { "关闭", "开启（绝对屏障）", "无差别拦截+斥力弹飞" };
        static readonly string[] s_gojoChantLines = {
            "「九纲偏光 · 乌与声明 · 表里之间」",
            "「领域展开 · 无量空处」",
            "无限的信息洪流，将一切意识淹没"
        };

        class GojoProjectile {
            public int Kind; // 0 小苍, 1 赫, 2 小茈, 3 大茈
            public Vector3 Pos, PrevPos, Vel;
            public float Radius, Life, Age, LogTimer;
            public HashSet<int> Hit = new();
            public SukunaFxSystem.OrbFx Orb;
            public int BrokenCells;
        }
        class BigBlueBody { public ComponentBody Body; public float Angle, Radius, YOff, Spin; }
        class VoidLockEntry { public Entity Entity; public Vector3 Pos; public Quaternion Rot; public double Until; public double LastLog; }
        class VoidDamageEntry { public int Frame; public long LastLogMs; }

        static readonly List<GojoProjectile> s_gojoProjectiles = new();
        static bool s_bigBlueActive;
        static float s_bigBlueAge, s_bigBlueAngle, s_bigBlueCapTimer;
        static Vector3 s_bigBlueCenter;
        static SukunaFxSystem.OrbFx s_bigBlueOrb;
        // 大苍吸取方块：全部存为轻量结构体（SukunaFxSystem.GojoDebrisCube），由 PrimitivesRenderer/FlatBatch 合批渲染，不建任何重型实体
        const float BigBlueOrbitBase = 11.0f;
        const float BigBlueCenterHeight = 2.6f;
        const float BigBlueCaptureRadius = 5.0f;
        const float BigBlueAngularSpeed = 1.55f;
        static float s_bigBlueOrbitR = 11.0f;
        static float s_bigBlueCarveLogTimer, s_bigBlueCarveTotal;
        static readonly HashSet<TerrainChunk> s_bigBlueTouched = new();
        static float s_bigBlueCommitTimer;
        static readonly List<BigBlueBody> s_bigBlueBodies = new();
        static readonly Dictionary<int, VoidLockEntry> s_voidLocks = new();
        static readonly Dictionary<int, VoidDamageEntry> s_voidDamage = new();
        static Vector3 s_gojoDomainCenter;
        static float s_gojoDomainGroundY, s_gojoDomainMoteTimer, s_gojoDomainLogTimer, s_gojoDomainDamageLogTimer;
        static float s_domainClashFxTimer, s_domainClashLogTimer;
        static float s_clashCountdownLogTimer;
        static float s_infLogTimer;
        static bool s_castHeld, s_castWasDown, s_castBigStarted;
        static float s_castHoldTime;
        static long s_gojoItemUseMs;
        static bool s_gojoAwakenedThisSession;

        public static void ResetGojoFields() {
            GojoCurse = 0f; GojoSelectedSkill = 0; GojoInfinityMode = 0;
            GojoDomainTimer = 0f; GojoDomainType = DomainType.None; SuperMeltdownTimer = 0f; IsDomainClashActive = false;
            GojoFlashTimer = 0f; GojoChantLine = ""; GojoChantTimer = 0f;
        }

        public static void ResetGojoRuntime() {
            s_gojoProjectiles.Clear();
            s_bigBlueActive = false; s_bigBlueOrb = null; s_bigBlueBodies.Clear();
            s_bigBlueTouched.Clear(); s_bigBlueCommitTimer = 0f; s_bigBlueCarveTotal = 0f;
            s_bigBlueAge = 0f; s_bigBlueAngle = 0f; s_bigBlueCarveLogTimer = 0f; s_bigBlueOrbitR = 11f;
            if (Fx != null) Fx.GojoDebris.Clear();
            s_voidLocks.Clear(); s_voidDamage.Clear();
            s_gojoDomainCenter = Vector3.Zero; s_gojoDomainGroundY = 0f;
            s_gojoDomainMoteTimer = s_gojoDomainLogTimer = s_gojoDomainDamageLogTimer = 0f;
            s_domainClashFxTimer = s_domainClashLogTimer = 0f;
            s_infLogTimer = 0f;
            s_castHeld = s_castWasDown = s_castBigStarted = false; s_castHoldTime = 0f;
            GojoDomainTimer = 0f; SuperMeltdownTimer = 0f; IsDomainClashActive = false; GojoFlashTimer = 0f;
            GojoChantLine = ""; GojoChantTimer = 0f;
        }

        public static bool IsVoidBrainLocked(Entity e) {
            if (e == null) return false;
            return s_voidLocks.TryGetValue(e.Id, out VoidLockEntry v) && Time.RealTime < v.Until;
        }

        public static void TickJujutsuStatus(float d) {
            if (GojoFlashTimer > 0f) GojoFlashTimer = MathF.Max(0f, GojoFlashTimer - d);
            if (GojoChantTimer > 0f) GojoChantTimer = MathF.Max(0f, GojoChantTimer - d);
            if (GojoChantTimer <= 0f) GojoChantLine = "";
            if (SuperMeltdownTimer > 0f) {
                float before = SuperMeltdownTimer;
                SuperMeltdownTimer = MathF.Max(0f, SuperMeltdownTimer - d);
                s_clashCountdownLogTimer -= d;
                if (s_clashCountdownLogTimer <= 0f && SuperMeltdownTimer > 0f) {
                    s_clashCountdownLogTimer = 2.0f;
                    Log.Information($"[Jujutsu][Clash] 超级熔断倒计时：{SuperMeltdownTimer:0.0}s（所有术式 / 领域 / 反转术式锁死中）");
                }
                if (before > 0f && SuperMeltdownTimer <= 0f) {
                    Log.Information("[Jujutsu][Clash] 30秒超级熔断结束：术式、领域展开与反转术式全部恢复可用");
                }
            }
        }

        static string SafeEntityName(Entity e) => SukunaBody.SafeEntityName(e);

        public static void GojoBlueFist(ComponentPlayer player, ComponentBody targetBody, Vector3 hitPoint, Vector3 hitDirection, ref Attackment attackment) {
            try {
                if (player == null || targetBody == null || targetBody.Entity == null) return;
                if (SuperMeltdownTimer > 0f) {
                    Log.Information($"[Gojo][BlueFist] 超级熔断中（{SuperMeltdownTimer:0.0}s）→ 苍拳被锁死，不触发引力拉扯");
                    return;
                }
                GetView(player, out Vector3 eye, out Vector3 dir);
                Vector3 f = SafeDir(new Vector3(dir.X, 0f, dir.Z));
                Vector3 pPos = player.ComponentBody.Position;
                Vector3 front = pPos + f * 2.15f + new Vector3(0f, 0.15f, 0f);
                Vector3 from = targetBody.Position;
                ComponentHealth h = targetBody.Entity.FindComponent<ComponentHealth>();
                if (h != null && h.Health > 0f) {
                    float before = h.Health;
                    // 引力拳：不是击退，而是把目标强力拽到玩家面前；普通左键本身伤害之外追加二次伤害 40 点
                    targetBody.Position = front;
                    targetBody.Velocity = Vector3.Zero;
                    targetBody.ApplyImpulse(-f * 1.5f + Vector3.UnitY * 0.8f);
                    h.Injure(40f / 120f, player, true, "咒术·苍拳二次伤害");
                    int brokenCells = 0;
                    if (SukunaConfig.AllowTechniqueBlockDestruction) {
                        try {
                            var fistTerrain = player.Project?.FindSubsystem<SubsystemTerrain>(false);
                            if (fistTerrain != null) brokenCells = BreakSphereCount(fistTerrain, front, 1.7f);
                        } catch { }
                    }
                    Log.Information($"[Gojo][BlueFist] 左键苍拳命中：目标={SafeEntityName(targetBody.Entity)} 强力吸引 {Vector3.Distance(from, front):0.00}格 → 玩家面前2.15格（非击退） 空间压缩蓝光 追加二次伤害=40.0点（120血标尺） 破坏方块={brokenCells}（破坏开关={(SukunaConfig.AllowTechniqueBlockDestruction ? "开" : "关")}） 生命 {before:0.000}→{h.Health:0.000}");
                }
                Vector3 mid = Vector3.Lerp(from, front, 0.55f) + new Vector3(0, 0.9f, 0);
                if (Fx != null) {
                    Fx.AddOrb(mid, 0.85f, new Color(70, 155, 255), new Color(240, 250, 255), 0.36f, 0, false);
                    Vector3 side = Vector3.Normalize(Vector3.Cross(f, Vector3.UnitY));
                    for (int i = 0; i < 3; i++) {
                        Vector3 p0 = Vector3.Lerp(from, front, i / 3f) + new Vector3(0, 0.8f, 0);
                        Vector3 p1 = Vector3.Lerp(from, front, (i + 1) / 3f) + new Vector3(0, 0.8f, 0);
                        Fx.AddGojoBeam(null, p0, p1, side, 0.10f - i * 0.02f, new Color(210, 240, 255), new Color(50, 115, 255), 0.28f, i * 0.02f);
                    }
                }
                ShakeTimer = MathF.Max(ShakeTimer, 0.28f);
                PlaySnd("red_shoot", 0.85f, 1.35f);
            } catch (Exception e) { Log.Warning("[Gojo][BlueFist] 异常：" + e.Message); }
        }

        public static void LogJujutsuAttributes(ComponentPlayer player, string tag) {
            try {
                ComponentHealth h = player?.Entity?.FindComponent<ComponentHealth>();
                float hp = (h != null ? h.Health : 0f) * SukunaBody.HpMax;
                Log.Information($"[Jujutsu][Stats][{tag}] 身份={(IsSukunaAwakened ? "宿傩" : (IsGojoAwakened ? "五条悟" : "未觉醒"))} 总血量={(int)SukunaBody.HpMax} 当前生命={hp:0.0} 抗性={(int)SukunaBody.ResiliencePoints} 反转术式每秒回复={SukunaBody.RctHealPointsPerSecond:0}点 负面状态净化=中毒/疾病/饥饿/灼烧 熔断条件=领域展开或领域对抗30s超级熔断");
                if (IsSukunaAwakened) {
                    Log.Information("[Jujutsu][Stats][宿傩伤害表] 解=42点 捌=48点 连续解=55点 连续捌=60点 网格斩=80点 空间斩=100%最大生命真实伤害 伏魔御厨子领域=20点/秒（均按120血标尺） 咒力上限=10000；破坏开关=开：全部技能破块 / 关：仅网格斩·空间斩·领域破块");
                }
                if (IsGojoAwakened) {
                    Log.Information("[Jujutsu][Stats][五条悟] 咒力上限=5000 自动回复=20点/秒 苍拳=40伤 苍点按=20咒力/45伤 大苍长按=40咒力/60伤+击退(松键即爆) 赫=20咒力/55伤 小茈=100咒力/200伤 大茈150%=200咒力/400伤 无下限=关闭/绝对屏障/无差别斥力 无量空处=30秒半球结界+每帧2点(高血目标20点起逐帧递增封顶1000点)+AI丢失40秒；破坏开关=开：全部技能破块 / 关：仅长按大苍·150%大茈·无量空处破块");
                }
            } catch { }
        }

        static void GiveCooldownMsg(ComponentPlayer player, string text) {
            FlashTimer = MathF.Max(FlashTimer, 0.45f);
            Msg(player.ComponentGui, text, new Color(200, 225, 255));
        }

        // ===== 洗白果 / 六眼 =====
        public static void TryCleanseFromHeld(ComponentPlayer player) {
            try {
                if (player == null) return;
                long now = Environment.TickCount64;
                if (now - s_gojoItemUseMs < 300) return;
                s_gojoItemUseMs = now;
                var inv = player.ComponentMiner?.Inventory;
                if (inv == null || !IsHoldingCleanseFruit(player, out int slot)) return;
                if (!(inv is ComponentCreativeInventory)) inv.RemoveSlotItems(slot, 1);
                CleanseAll(player);
            } catch (Exception e) { Log.Warning("[Jujutsu][Cleanse] 使用洗白果异常：" + e.Message); }
        }

        public static void CleanseAll(ComponentPlayer player) {
            try {
                bool wasAny = IsSukunaAwakened || IsGojoAwakened;
                bool hadGojo = IsGojoAwakened;
                CursedIdentity oldId = Identity;
                StopDomainMusic();
                if (Fx != null && s_bigBlueOrb != null) Fx.RemoveOrb(s_bigBlueOrb);
                if (Fx != null) Fx.ClearDomainFx();
                ClearSukunaResidualForSwitch();
                ClearGojoResidualForSwitch();
                Identity = CursedIdentity.None;
                HoldingFinger = HoldingCleanseFruit = HoldingSixEyes = false;
                SukunaBody.RctCooldownTimer = 0f;
                SukunaBody.RestoreNow(player);
                try {
                    ComponentHealth h = player?.Entity?.FindComponent<ComponentHealth>();
                    if (h != null) h.Health = 1f;
                } catch { }
                SaveState(true);
                Msg(player.ComponentGui, "食用【洗白果】：已忘记一切 —— 宿傩/五条悟身份、手指与六眼进度、术式与加成倍率全部清除，恢复原版角色属性", new Color(240, 246, 255));
                Log.Information($"[Jujutsu][Cleanse] 洗白果生效：oldIdentity={oldId} wasAwakened={wasAny} hadGojo={hadGojo} newIdentity={Identity} fingers=0/20 curse=0 所选术式=0 所有未结束领域/神龛/斩击/投射物/领域音乐/定时器=已清理 原版属性=已恢复 path={StatePath}");
                PlaySnd("finger_eat", 1f, 1.25f);
                PlaySnd("unlock", 0.8f, 1.35f, 0.08f);
            } catch (Exception e) { Log.Warning("[Jujutsu][Cleanse] 洗白异常：" + e.Message); }
        }

        public static void TryAwakenGojoFromHeld(ComponentPlayer player) {
            try {
                if (player == null) return;
                long now = Environment.TickCount64;
                if (now - s_gojoItemUseMs < 300) return;
                s_gojoItemUseMs = now;
                var inv = player.ComponentMiner?.Inventory;
                if (inv == null || !IsHoldingSixEyes(player, out int slot)) return;
                if (IsSukunaAwakened) {
                    FlashTimer = 0.5f;
                    Msg(player.ComponentGui, "你已觉醒为两面宿傩：请先食用【洗白果】洗白后，才能使用【六眼】觉醒五条悟", new Color(255, 190, 120));
                    Log.Information("[Jujutsu][SixEyes] 使用被拒绝：当前已觉醒宿傩，需先食用洗白果重置身份");
                    PlaySnd("domain_slice", 0.5f, 0.7f);
                    return;
                }
                if (IsGojoAwakened) {
                    Msg(player.ComponentGui, "当前已是【现代最强 · 五条悟】——六眼已开启", new Color(160, 225, 255));
                    return;
                }
                if (!(inv is ComponentCreativeInventory)) inv.RemoveSlotItems(slot, 1);
                AwakenGojo(player);
            } catch (Exception e) { Log.Warning("[Jujutsu][SixEyes] 使用异常：" + e.Message); }
        }

        public static void AwakenGojo(ComponentPlayer player) {
            if (player == null) return;
            SukunaBody.LogSnapshot(player, "五条悟觉醒前基线");
            // 单一身份切换：强制清理宿傩所有残留（领域/神龛/斩击/音乐/术式状态）并重置技能序号
            StopDomainMusic();
            if (Fx != null) Fx.ClearDomainFx();
            ClearSukunaResidualForSwitch();
            ClearGojoResidualForSwitch();
            Identity = CursedIdentity.Gojo;
            GojoCurse = GojoMaxCurse;
            GojoSelectedSkill = 0; GojoInfinityMode = 0; GojoDomainTimer = 0f; SuperMeltdownTimer = 0f; IsDomainClashActive = false;
            AwakenFlashMax = 2.0f; AwakenFlashTimer = 2.0f;
            ShakeTimer = 1.6f;
            CastAnimType = 5; CastAnimTimer = 1.8f;
            BigMsg("现代最强 · 五条悟", "六眼 · 无下限术式", 3.0f);
            Toast("六眼开启 —— 现代最强 · 五条悟", 4.0f);
            Msg(player.ComponentGui, "【六眼】觉醒 —— 现代最强 · 五条悟", new Color(130, 215, 255));
            PlaySnd("unlock", 1f, 1.05f);
            PlaySnd("domain_open", 0.8f, 1.12f, 0.1f);
            SukunaBody.OnAwakened(player);
            SaveState(true);
            LogJujutsuAttributes(player, "五条悟觉醒");
            Log.Information($"[Jujutsu][Identity] 身份切换完成：Identity={Identity}（严格互斥）选术式=0 宿傩残留领域/神龛/斩击/音乐已清空");
        }

        public static void CycleGojoSkill(ComponentPlayer player) {
            if (!IsGojoAwakened) return;
            if (SuperMeltdownTimer > 0f) {
                FlashTimer = 0.7f;
                Log.Information($"[Jujutsu][Clash] 超级熔断中（{SuperMeltdownTimer:0.0}s）：五条悟术式切换锁死");
                GiveCooldownMsg(player, $"超级熔断中 {SuperMeltdownTimer:0.0}s —— 术式全部锁死");
                return;
            }
            GojoSelectedSkill = (GojoSelectedSkill + 1) % GojoSkillNames.Length;
            s_castHeld = false; s_castHoldTime = 0f; s_castBigStarted = false;
            PlaySnd("domain_slice", 0.55f, 1.5f);
            string extra = GojoSelectedSkill == 3 ? $"（当前模式：{InfinityModeNames[GojoInfinityMode]}）" : "";
            Toast($"五条悟术式切换：{GojoSkillNames[GojoSelectedSkill]}{extra}", 2.2f);
            Msg(player.ComponentGui, $"当前术式：{GojoSkillNames[GojoSelectedSkill]}{extra}  [{SukunaConfig.CastName}]释放", new Color(170, 225, 255));
            SaveState();
        }

        static bool CheckGojoCurse(ComponentPlayer player, float cost, string name) {
            if (!IsGojoAwakened) return false;
            if (SuperMeltdownTimer > 0f) {
                FlashTimer = 0.7f;
                Log.Information($"[Jujutsu][Clash] 超级熔断中（{SuperMeltdownTimer:0.0}s）：{name} 被锁死");
                GiveCooldownMsg(player, $"超级熔断中 {SuperMeltdownTimer:0.0}s —— 所有术式锁死");
                return false;
            }
            if (GojoCurse < cost) {
                FlashTimer = 0.7f;
                Log.Information($"[Gojo] {name} 咒力不足：需要 {cost:0}，当前 {GojoCurse:0}/{GojoMaxCurse:0}");
                GiveCooldownMsg(player, $"咒力不足！{name} 需要 {cost:0}，当前 {GojoCurse:0}");
                PlaySnd("domain_slice", 0.5f, 0.6f);
                return false;
            }
            GojoCurse -= cost;
            return true;
        }

        // ===== 五条悟输入（B 键点按 / 长按 / 松键） =====
        public static void UpdateGojo(ComponentPlayer player, float d) {
            try {
                UpdateVoidBrainLocks();
                if (!IsGojoAwakened) {
                    s_castHeld = s_castWasDown = s_castBigStarted = false; s_castHoldTime = 0f;
                    return;
                }
                if (SuperMeltdownTimer <= 0f && !IsDomainClashActive) {
                    GojoCurse = MathF.Min(GojoMaxCurse, GojoCurse + d * GojoCurseRegenPerSec);
                }
                UpdateGojoProjectiles(player, d);
                UpdateGojoDebris(d);
                UpdateBigBlue(player, d);
                UpdateInfinity(player, d);
                if (IsGojoDomainActive) UpdateGojoDomain(player, d);
            } catch (Exception e) {
                if (Time.FrameIndex % 240 == 0) Log.Warning("[Gojo] Update 异常：" + e.Message);
            }
        }

        /// <summary>由 SukunaSystem.HandleGui 的单一 switch(Identity) 入口分发；Gojo 分支独占调用，绝不触碰宿傩技能。</summary>
        public static void UpdateGojoCastInput(ComponentPlayer player, bool down, bool pressed, float d, bool modal) {
            if (Identity != CursedIdentity.Gojo) { s_castHeld = s_castWasDown = s_castBigStarted = false; s_castHoldTime = 0f; return; }
            if (modal) { s_castHeld = s_castWasDown = s_castBigStarted = false; s_castHoldTime = 0f; return; }
            bool justPressed = pressed || (!s_castWasDown && down);
            s_castWasDown = down;

            if (GojoSelectedSkill == 0) {
                // 苍：点按 → 小苍前推（玩家本体不动）；长按 ≥0.30s → 大苍环绕，松开瞬间爆炸
                if (justPressed && !s_castHeld) {
                    s_castHeld = true; s_castHoldTime = 0f; s_castBigStarted = false;
                }
                if (s_castHeld) {
                    if (down) {
                        s_castHoldTime += d;
                        if (!s_castBigStarted && s_castHoldTime >= 0.30f) {
                            if (StartBigBlue(player)) { s_castBigStarted = true; }
                        }
                        // 不设自动超时：只要按住释放键，大苍就持续在 10~12 格外盘旋；唯一引爆条件=松开释放键
                    } else {
                        if (s_castBigStarted) {
                            ExplodeBigBlue(player, "松开释放键");
                        } else if (s_castHoldTime < 0.30f) {
                            CastGojoBlueSmall(player);
                        }
                        s_castHeld = false; s_castBigStarted = false; s_castHoldTime = 0f;
                    }
                }
            } else if (GojoSelectedSkill == 1) {
                if (justPressed) CastGojoRed(player);
            } else if (GojoSelectedSkill == 2) {
                // 茈：点按 → 小茈；长按 ≥0.35s 松开 → 150% 大紫茈
                if (justPressed && !s_castHeld) { s_castHeld = true; s_castHoldTime = 0f; }
                if (s_castHeld) {
                    if (down) s_castHoldTime += d;
                    else {
                        if (s_castHoldTime >= 0.35f) CastGojoPurpleBig(player);
                        else CastGojoPurpleSmall(player);
                        s_castHeld = false; s_castHoldTime = 0f;
                    }
                }
            } else {
                // 无下限：B 键循环三模式
                if (justPressed) CycleInfinityMode(player);
            }
        }

        static void PlayGojoCastSound(string key, float pitch = 1f, float vol = 1f) {
            PlaySnd(key, vol, pitch);
        }

        static void CastGojoBlueSmall(ComponentPlayer player) {
            if (!CheckGojoCurse(player, 20f, "苍（点按）")) return;
            GetView(player, out Vector3 eye, out Vector3 dir);
            dir = SafeDir(dir);
            Vector3 pos = eye + dir * 1.15f;
            var p = new GojoProjectile { Kind = 0, Pos = pos, PrevPos = pos, Vel = dir * 24f, Radius = 0.9f, Life = 1.15f };
            p.Orb = Fx?.AddOrb(pos, 0.9f, new Color(70, 150, 255), new Color(230, 248, 255), 999f, 0, true);
            s_gojoProjectiles.Add(p);
            CastAnimTimer = 0.6f; CastAnimType = 2; ShakeTimer = MathF.Max(ShakeTimer, 0.25f);
            PlayGojoCastSound("red_shoot", 1.35f, 0.9f);
            Log.Information($"[Gojo] 术式顺转·苍（点按）：耗20咒力，剩余={GojoCurse:0}/{GojoMaxCurse:0}；玩家本体保持原地（不牵引玩家）；蓝球自前方发射沿视线推进（半径0.9 视觉，开关开启时沿途破坏方块，并吸扯实体，45点伤害） dir=({dir.X:0.00},{dir.Y:0.00},{dir.Z:0.00})");
            Msg(player.ComponentGui, "术式顺转 · 苍 —— 蓝球前推（玩家原地不动）", new Color(120, 195, 255));
        }

        static bool StartBigBlue(ComponentPlayer player) {
            if (s_bigBlueActive) return true;
            if (!CheckGojoCurse(player, 40f, "大苍（长按）")) return false;
            s_bigBlueActive = true; s_bigBlueAge = 0f; s_bigBlueCapTimer = 0f;
            Vector3 pos = player.ComponentBody.Position;
            // 强制公转轨道推远：半径 11.0 格（10.2~11.8 格区间），球缘距玩家 >=8.5 格，绝不贴脸
            float startAng = 0f;
            try { Vector3 bf = player.ComponentBody.Matrix.Forward; startAng = MathF.Atan2(bf.Z, bf.X); } catch { }
            s_bigBlueAngle = startAng;
            s_bigBlueOrbitR = BigBlueOrbitBase;
            s_bigBlueCenter = pos + new Vector3(MathF.Cos(startAng) * BigBlueOrbitBase, BigBlueCenterHeight, MathF.Sin(startAng) * BigBlueOrbitBase);
            s_bigBlueBodies.Clear();
            s_bigBlueTouched.Clear(); s_bigBlueCommitTimer = 0f; s_bigBlueCarveTotal = 0f; s_bigBlueCarveLogTimer = 0f;
            if (Fx != null) Fx.GojoDebris.Clear(); // 清掉上一轮遗留的飞散/落地合批方块，避免无限堆积
            s_bigBlueOrb = Fx?.AddOrb(s_bigBlueCenter, 2.5f, new Color(45, 120, 255), new Color(190, 230, 255), 999f, 4, true);
            ShakeTimer = MathF.Max(ShakeTimer, 0.5f);
            PlayGojoCastSound("red_shoot", 0.85f, 0.95f);
            Log.Information($"[Gojo] 长按·大苍启动：一次性耗40咒力，剩余={GojoCurse:0}/{GojoMaxCurse:0}；公转轨道=11.0格（10.2~11.8格） 球直径5格/高5格 球缘距玩家>=8.5格不贴脸；全路径不设数量上限扫描：轨道吸附半径{BigBlueCaptureRadius:0.0}格内所有非空气/非基岩实体方块100%拔起，全部轻量结构体+FlatBatch合批渲染（不建重型实体）；无自动超时，按住即持续旋转，唯一引爆条件=松开释放键（球所在位置爆炸 60点伤害+击退） center=({s_bigBlueCenter.X:0.0},{s_bigBlueCenter.Y:0.0},{s_bigBlueCenter.Z:0.0}) distToPlayer={MathF.Sqrt((s_bigBlueCenter.X-pos.X)*(s_bigBlueCenter.X-pos.X)+(s_bigBlueCenter.Z-pos.Z)*(s_bigBlueCenter.Z-pos.Z)):0.0}");
            Msg(player.ComponentGui, "大苍 —— 5 格蓝球 10 格外盘旋，按住不消失，松开释放键引爆", new Color(110, 190, 255));
            return true;
        }

        static void ExplodeBigBlue(ComponentPlayer player, string reason) {
            if (!s_bigBlueActive) return;
            s_bigBlueActive = false;
            // 先把本帧之前累积的区块几何刷新一次性提交，保证地面深沟立即显示
            try {
                var terrain = player?.Project.FindSubsystem<SubsystemTerrain>(false);
                if (terrain != null && s_bigBlueTouched.Count > 0) CommitFastClear(terrain, s_bigBlueTouched);
            } catch { }
            s_bigBlueTouched.Clear();
            if (Fx != null) {
                if (s_bigBlueOrb != null) Fx.RemoveOrb(s_bigBlueOrb);
                Fx.AddOrb(s_bigBlueCenter, 4.6f, new Color(64, 146, 255), new Color(170, 220, 255), 0.85f, 4, false);
                for (int i = 0; i < 10; i++) {
                    float a = i / 10f * MathF.Tau;
                    Vector3 d = new(MathF.Cos(a), 0.25f, MathF.Sin(a));
                    Fx.AddGojoBeam(null, s_bigBlueCenter, s_bigBlueCenter + d * 6.5f, Vector3.Cross(d, Vector3.UnitY), 0.085f, new Color(220, 245, 255), new Color(40, 100, 220), 0.45f, i * 0.015f);
                }
            }
            s_bigBlueOrb = null;
            // 松手瞬间：所有绕球公转的轻量结构体方块按径向高速炸飞，预测落点支撑高度后散落一地
            int blockCount = 0;
            if (Fx != null && Fx.GojoDebris.Count > 0) {
                var cubes = Fx.GojoDebris;
                SubsystemTerrain terrain = null;
                try { terrain = player?.Project.FindSubsystem<SubsystemTerrain>(false); } catch { }
                var groundCache = new Dictionary<long, float>();
                float fallback = s_bigBlueCenter.Y - 14f;
                int scanTop = (int)MathF.Floor(s_bigBlueCenter.Y + 10f);
                for (int i = 0; i < cubes.Count; i++) {
                    var c = cubes[i];
                    if (c.Mode != 0) continue;
                    blockCount++;
                    Vector3 radial = c.Pos - s_bigBlueCenter;
                    if (radial.LengthSquared() < 0.05f) radial = new Vector3(Rnd(-1, 1), 0.4f, Rnd(-1, 1));
                    radial = SafeDir(radial);
                    Vector3 tangent = new(-radial.Z, 0f, radial.X);
                    c.Vel = radial * Rnd(14f, 27f) + tangent * Rnd(-7f, 7f) + Vector3.UnitY * Rnd(6f, 12f);
                    c.Mode = 1; c.Age = 0f; c.Life = 10f; c.YOff = 0f; c.Spin = 0f;
                    c.RotSpeed = Rnd(-9f, 9f);
                    // 用水平速度估算落点，提前取地表高度，让方块真正砸落停在地面上
                    int landX = (int)MathF.Floor(c.Pos.X + c.Vel.X * 0.55f);
                    int landZ = (int)MathF.Floor(c.Pos.Z + c.Vel.Z * 0.55f);
                    c.GroundY = FindGojoGroundTop(terrain, landX, landZ, scanTop, groundCache, fallback);
                    cubes[i] = c;
                }
            }
            // 散落并结算生物 60 点伤害 + 强力击退
            var hit = new HashSet<int>();
            for (int i = 0; i < s_bigBlueBodies.Count; i++) {
                var bb = s_bigBlueBodies[i];
                if (bb?.Body?.Entity == null) continue;
                Vector3 center = bb.Body.Position + new Vector3(0, 0.9f, 0);
                Vector3 radial = center - s_bigBlueCenter;
                if (radial.LengthSquared() < 0.08f) radial = new Vector3(Rnd(-1, 1), 0.6f, Rnd(-1, 1));
                radial = SafeDir(radial);
                try { bb.Body.ApplyImpulse(radial * 20f + Vector3.UnitY * 6f); } catch { }
                ComponentHealth h = null; try { h = bb.Body.Entity.FindComponent<ComponentHealth>(); } catch { }
                if (h != null && h.Health > 0f && hit.Add(bb.Body.Entity.Id)) {
                    float before = h.Health;
                    h.Injure(60f / 120f, player, true, "咒术·大苍");
                    Log.Information($"[Gojo][Damage] 大苍爆炸：目标={SafeEntityName(bb.Body.Entity)} 伤害=60.0点（120血标尺） 击退=强力 生命 {before:0.000}→{h.Health:0.000}");
                }
            }
            s_bigBlueBodies.Clear();
            ShakeTimer = MathF.Max(ShakeTimer, 1.0f);
            PlaySnd("red_boom", 1f, 0.9f);
            float exD = player != null ? Vector3.Distance(player.ComponentBody.Position, s_bigBlueCenter) : 0f;
            Log.Information($"[Gojo] 大苍引爆（{reason}）：持续={s_bigBlueAge:0.0}s 爆炸中心=({s_bigBlueCenter.X:0.0},{s_bigBlueCenter.Y:0.0},{s_bigBlueCenter.Z:0.0}) 距玩家={exD:0.0}格 散落合批方块={blockCount} 累计吸取方块={s_bigBlueCarveTotal:0} 生物60点伤害+击退 一次性耗40咒力 剩余={GojoCurse:0}/{GojoMaxCurse:0}");
            Msg(player.ComponentGui, $"大苍 —— 引爆！方块散落 {blockCount} 个 · 60 点伤害 + 强力击退", new Color(120, 200, 255));
            s_bigBlueAge = 0f; s_bigBlueCarveTotal = 0f;
        }

        static void UpdateBigBlue(ComponentPlayer player, float d) {
            if (!s_bigBlueActive) return;
            s_bigBlueAge += d;
            Vector3 origin = player.ComponentBody.Position;
            float prevAngle = s_bigBlueAngle;
            // 强制公转：以玩家为圆心，半径严格保持在 10.2~11.8 格，高速 360° 回旋；不插值避免穿过玩家身边
            s_bigBlueAngle += d * BigBlueAngularSpeed;
            float orbitR = MathUtils.Clamp(BigBlueOrbitBase + 0.6f * MathF.Sin(s_bigBlueAge * 1.35f), 10.2f, 11.8f);
            s_bigBlueOrbitR = orbitR;
            float centerY = origin.Y + BigBlueCenterHeight + 0.35f * MathF.Sin(s_bigBlueAge * 2.1f);
            Vector3 center = origin + new Vector3(MathF.Cos(s_bigBlueAngle) * orbitR, centerY - origin.Y, MathF.Sin(s_bigBlueAngle) * orbitR);
            s_bigBlueCenter = center;
            if (s_bigBlueOrb != null) s_bigBlueOrb.Pos = center;

            // 全路径扫描吸取：长按大苍属于大技能，无论破坏开关开/关均始终清空路径方块并加入结构体列表（无数量上限、无随机采样遗漏）
            {
                float a0 = prevAngle - 0.015f;
                float a1 = s_bigBlueAngle + 0.015f;
                CaptureBigBlueBlocks(player, origin, orbitR, centerY, a0, a1);
            }

            // 更新所有被吸住的轻量结构体方块：以“玩家→大苍球心”为轴线的环形碎块带。
            // 碎块横向半径 3.15~4.65 格 > 蓝球半径 2.5 格 → 从玩家视角永远环绕在蓝球四周旋转，蓝球完整露出不被糊住。
            var cubes = Fx?.GojoDebris;
            if (cubes != null && cubes.Count > 0) {
                Vector3 eyeP = origin + new Vector3(0f, 1.6f, 0f);
                Vector3 ringAxis = center - eyeP;
                if (ringAxis.LengthSquared() < 0.04f) ringAxis = Vector3.UnitZ;
                ringAxis = Vector3.Normalize(ringAxis);
                Vector3 ringU = Vector3.Cross(ringAxis, Vector3.UnitY);
                if (ringU.LengthSquared() < 0.02f) ringU = Vector3.Cross(ringAxis, Vector3.UnitX);
                ringU = Vector3.Normalize(ringU);
                Vector3 ringV = Vector3.Normalize(Vector3.Cross(ringAxis, ringU));
                float k = 1f - MathF.Exp(-d * 5.5f);
                for (int i = 0; i < cubes.Count; i++) {
                    var c = cubes[i];
                    if (c.Mode != 0) continue;
                    c.Age += d;
                    c.Angle += d * c.Spin;
                    c.Rot += c.RotSpeed * d;
                    float ringR = MathUtils.Clamp(c.Radius, 3.15f, 4.65f);
                    float depth = MathUtils.Clamp(c.YOff, -1f, 1f) * 1.05f + MathF.Sin(c.Age * 2.1f + i * 0.37f) * 0.18f;
                    Vector3 tp = center + ringU * (MathF.Cos(c.Angle) * ringR) + ringV * (MathF.Sin(c.Angle) * ringR) + ringAxis * depth;
                    c.Pos = c.Pos + (tp - c.Pos) * k;
                    cubes[i] = c;
                }
            }

            // 区块几何刷新每 0.07s 合批提交一次，避免逐帧重建地形网格卡顿
            s_bigBlueCommitTimer -= d;
            if (s_bigBlueCommitTimer <= 0f && s_bigBlueTouched.Count > 0) {
                s_bigBlueCommitTimer = 0.07f;
                try {
                    var terrain = player.Project.FindSubsystem<SubsystemTerrain>(false);
                    if (terrain != null) CommitFastClear(terrain, s_bigBlueTouched);
                } catch { }
                s_bigBlueTouched.Clear();
            }

            // 吸附玩家周围 16 格内的所有活体生物，拉向 11 格外的大苍球心附近盘旋（取消 16 个上限）
            try {
                var bodies = player.Project.FindSubsystem<SubsystemBodies>(false);
                if (bodies != null) {
                    Vector3 pcenter = origin + new Vector3(0f, 1f, 0f);
                    foreach (ComponentBody body in bodies.Bodies) {
                        if (body == null || body == player.ComponentBody || body.Entity == null) continue;
                        bool already = false;
                        for (int i = 0; i < s_bigBlueBodies.Count; i++) if (s_bigBlueBodies[i].Body == body) { already = true; break; }
                        if (already) continue;
                        if ((body.Position - pcenter).LengthSquared() > 16f * 16f) continue;
                        ComponentHealth h = null; try { h = body.Entity.FindComponent<ComponentHealth>(); } catch { }
                        if (h == null || h.Health <= 0f) continue;
                        s_bigBlueBodies.Add(new BigBlueBody {
                            Body = body, Angle = Rnd(0f, MathF.Tau), Radius = Rnd(2.9f, 4.5f), YOff = Rnd(-2.2f, 2.4f), Spin = Rnd(1.8f, 3.2f) * (RndInt(2) == 0 ? -1f : 1f)
                        });
                    }
                }
            } catch { }
            float pullK = MathF.Min(1f, d * 3.0f);
            for (int i = 0; i < s_bigBlueBodies.Count; i++) {
                var bb = s_bigBlueBodies[i];
                if (bb.Body == null || bb.Body.Entity == null) continue;
                bb.Angle += d * bb.Spin;
                Vector3 tp = s_bigBlueCenter + new Vector3(MathF.Cos(bb.Angle) * bb.Radius, bb.YOff + MathF.Sin(s_bigBlueAngle + i) * 0.7f, MathF.Sin(bb.Angle) * bb.Radius);
                try {
                    if ((bb.Body.Position - tp).LengthSquared() > 0.09f) bb.Body.Position = bb.Body.Position + (tp - bb.Body.Position) * pullK;
                    else bb.Body.Position = tp;
                    bb.Body.Velocity = Vector3.Zero;
                } catch { }
            }

            // 周期实况日志：证明无自动超时 & 全路径吸取数量增长
            s_bigBlueCarveLogTimer -= d;
            if (s_bigBlueCarveLogTimer <= 0f) {
                s_bigBlueCarveLogTimer = 2f;
                Log.Information($"[Gojo] 大苍盘旋中：已持续 {s_bigBlueAge:0.0}s（无自动超时，按住即持续旋转） 轨道={orbitR:0.0}格 累计吸取非空气/非基岩实体方块={s_bigBlueCarveTotal:0}（无上限·轻量结构体合批） 当前绕球方块={cubes?.Count ?? 0} 被吸生物={s_bigBlueBodies.Count}");
            }
        }

        static void CaptureBigBlueBlocks(ComponentPlayer player, Vector3 origin, float orbitR, float centerY, float a0, float a1) {
            try {
                Project project = player.Project;
                SubsystemTerrain terrain = project.FindSubsystem<SubsystemTerrain>(false);
                if (terrain == null || Fx == null) return;
                var cubes = Fx.GojoDebris;
                float capR = BigBlueCaptureRadius, capR2 = capR * capR;
                int R = (int)MathF.Ceiling(capR);
                int pFloorY = (int)MathF.Floor(origin.Y);
                float arc = MathF.Abs(a1 - a0) * orbitR;
                int steps = Math.Max(1, (int)MathF.Ceiling(arc / 0.72f));
                int added = 0;
                for (int si = 0; si <= steps; si++) {
                    float ang = a0 + (a1 - a0) * (si / (float)steps);
                    Vector3 pathC = origin + new Vector3(MathF.Cos(ang) * orbitR, centerY - origin.Y, MathF.Sin(ang) * orbitR);
                    int cx = (int)MathF.Floor(pathC.X), cy = (int)MathF.Floor(pathC.Y), cz = (int)MathF.Floor(pathC.Z);
                    for (int x = cx - R; x <= cx + R; x++) {
                        float dx = x + 0.5f - pathC.X, dx2 = dx * dx;
                        for (int z = cz - R; z <= cz + R; z++) {
                            float dz = z + 0.5f - pathC.Z, dxz = dx2 + dz * dz;
                            if (dxz > capR2) continue;
                            float pdx = x + 0.5f - origin.X, pdz = z + 0.5f - origin.Z;
                            bool protectPlayerCol = pdx * pdx + pdz * pdz < 2.8f * 2.8f;
                            for (int y = cy - R; y <= cy + R; y++) {
                                if (protectPlayerCol && y < pFloorY + 1) continue;
                                float dy = y + 0.5f - pathC.Y;
                                if (dxz + dy * dy > capR2) continue;
                                // 不要求 IsCollidable：树叶/草木等非碰撞但非空气、非基岩的实体方块同样 100% 拔起（仅排除水/岩浆/空气/基岩），实现“整片森林连叶带干卷走”
                                if (!IsBigBlueSuckable(terrain, x, y, z, out int val)) continue;
                                int content = Terrain.ExtractContents(val);
                                if (!FastClearBigBlueCell(terrain, x, y, z)) continue;
                                Vector3 cellPos = new(x + 0.5f, y + 0.5f, z + 0.5f);
                                Vector3 rel = cellPos - pathC;
                                int hash = (x * 73856093) ^ (y * 19349663) ^ (z * 83492791);
                                float ringR = 3.15f + ((hash >> 5) & 255) / 255f * 1.50f;
                                float dep = ((hash >> 13) & 255) / 255f * 2f - 1f;
                                float spin = (1.3f + (hash & 255) / 255f * 2.4f) * ((hash & 1) == 0 ? 1f : -1f);
                                cubes.Add(new SukunaFxSystem.GojoCubeDebris {
                                    Pos = cellPos, Vel = Vector3.Zero,
                                    Angle = ((hash >> 11) & 255) / 255f * MathF.Tau, Radius = ringR,
                                    YOff = dep, Spin = spin,
                                    Rot = (hash & 1023) / 1023f * MathF.Tau,
                                    RotSpeed = -4f + ((hash >> 8) & 255) / 255f * 8f,
                                    Size = 0.24f + ((hash >> 3) & 15) / 15f * 0.12f,
                                    Age = 0f, Life = 10f, GroundY = 0f,
                                    Color = BlockDebrisColor(content, x, y, z), Mode = 0
                                });
                                added++; s_bigBlueCarveTotal++;
                            }
                        }
                    }
                }
            } catch { }
        }

        static void UpdateGojoDebris(float d) {
            var cubes = Fx?.GojoDebris;
            if (cubes == null || cubes.Count == 0) return;
            for (int i = cubes.Count - 1; i >= 0; i--) {
                var c = cubes[i];
                if (c.Mode == 0) continue; // 绕球公转由 UpdateBigBlue 驱动
                if (c.Mode == 1) {
                    c.Vel.Y -= 24f * d;
                    c.Pos += c.Vel * d;
                    c.Rot += c.RotSpeed * d * 2.2f;
                    c.Age += d;
                    if (c.Pos.Y <= c.GroundY && c.Vel.Y < 0f) {
                        c.Pos.Y = c.GroundY;
                        c.Mode = 2; c.Life = 9f; c.Vel = Vector3.Zero; c.RotSpeed = 0f;
                    } else if (c.Age > 7f) {
                        c.Mode = 2; c.Life = 0.8f;
                    }
                    cubes[i] = c;
                } else {
                    c.Life -= d;
                    c.Pos += c.Vel * d;
                    if (c.Life <= 0f) cubes.RemoveAt(i);
                    else cubes[i] = c;
                }
            }
        }

        static float FindGojoGroundTop(SubsystemTerrain terrain, int x, int z, int startY, Dictionary<long, float> cache, float fallback) {
            long key = ((long)(uint)x << 32) | (uint)z;
            if (cache != null && cache.TryGetValue(key, out float v)) return v;
            if (terrain != null && terrain.Terrain.IsCellValid(x, 0, z)) {
                for (int y = startY; y >= startY - 56; y--) {
                    if (y < 0 || y > 255) continue;
                    if (IsSolid(terrain, x, y, z, out _)) {
                        v = y + 1.30f;
                        if (cache != null) cache[key] = v;
                        return v;
                    }
                }
            }
            if (cache != null) cache[key] = fallback;
            return fallback;
        }

        static bool IsBigBlueSuckable(SubsystemTerrain terrain, int x, int y, int z, out int value) {
            value = terrain.Terrain.GetCellValue(x, y, z);
            int c = Terrain.ExtractContents(value);
            if (c <= 0 || c >= BlocksManager.Blocks.Length) return false;
            Block b = BlocksManager.Blocks[c];
            if (b is BedrockBlock) return false;
            string n = b.GetType().Name;
            if (n.Contains("Water") || n.Contains("Lava") || n.Contains("Air") || n.Contains("Void")) return false;
            return true;
        }

        static bool FastClearBigBlueCell(SubsystemTerrain terrain, int x, int y, int z) {
            // 长按大苍属于大技能：无视破坏开关，始终可破块
            if (!IsBigBlueSuckable(terrain, x, y, z, out _)) return false;
            terrain.Terrain.SetCellValueFast(x, y, z, 0);
            var ch = terrain.Terrain.GetChunkAtCell(x, z);
            if (ch != null) { ch.ModificationCounter++; s_bigBlueTouched.Add(ch); }
            return true;
        }

        static Color BlockDebrisColor(int content, int x, int y, int z) {
            Color c;
            try {
                string n = BlocksManager.Blocks[content]?.GetType().Name ?? "";
                if (n.Contains("Leaves") || n.Contains("Sapling") || n.Contains("Grass") || n.Contains("Flower") || n.Contains("Vine") || n.Contains("Plant")) c = new Color(58, 138, 48);
                else if (n.Contains("Wood") || n.Contains("Log")) c = new Color(124, 88, 50);
                else if (n.Contains("Dirt") || n.Contains("Mud") || n.Contains("Soil")) c = new Color(120, 82, 52);
                else if (n.Contains("Sand")) c = new Color(212, 192, 132);
                else if (n.Contains("Snow") || n.Contains("Ice")) c = new Color(218, 235, 246);
                else if (n.Contains("Stone") || n.Contains("Granite") || n.Contains("Cobble") || n.Contains("Basalt") || n.Contains("Gravel") || n.Contains("Ore")) c = new Color(126, 128, 132);
                else if (n.Contains("Glass")) c = new Color(180, 220, 235);
                else if (n.Contains("Water")) c = new Color(58, 110, 200);
                else c = new Color(140, 138, 130);
            } catch { c = new Color(140, 138, 130); }
            int hash = (x * 73856093) ^ (y * 19349663) ^ (z * 83492791);
            int jit = (hash & 31) - 16;
            return new Color(
                (byte)MathUtils.Clamp(c.R + jit, 0, 255),
                (byte)MathUtils.Clamp(c.G + jit, 0, 255),
                (byte)MathUtils.Clamp(c.B + jit, 0, 255), (byte)255);
        }

        static void CastGojoRed(ComponentPlayer player) {
            if (!CheckGojoCurse(player, 20f, "赫")) return;
            GetView(player, out Vector3 eye, out Vector3 dir);
            dir = SafeDir(dir);
            Vector3 pos = eye + dir * 1.15f;
            var p = new GojoProjectile { Kind = 1, Pos = pos, PrevPos = pos, Vel = dir * 62f, Radius = 0.15f, Life = 0.8f };
            p.Orb = Fx?.AddOrb(pos, 0.15f, new Color(255, 70, 45), new Color(255, 250, 235), 999f, 1, true);
            s_gojoProjectiles.Add(p);
            CastAnimTimer = 0.45f; CastAnimType = 2; ShakeTimer = MathF.Max(ShakeTimer, 0.3f);
            PlayGojoCastSound("red_shoot", 1.1f, 1f);
            Log.Information($"[Gojo] 术式反转·赫：耗20咒力，剩余={GojoCurse:0}/{GojoMaxCurse:0}；小球高0.3格/直径0.3格 高速贯穿 开关开启时破坏沿途方块 对实体55点伤害并强力轰飞");
            Msg(player.ComponentGui, "术式反转 · 赫 —— 0.3 格炽红小球高速贯穿", new Color(255, 130, 100));
        }

        static void CastGojoPurpleSmall(ComponentPlayer player) {
            if (!CheckGojoCurse(player, 100f, "虚式·茈（点按）")) return;
            GetView(player, out Vector3 eye, out Vector3 dir);
            dir = SafeDir(dir);
            Vector3 pos = eye + dir * 1.15f;
            var p = new GojoProjectile { Kind = 2, Pos = pos, PrevPos = pos, Vel = dir * 36f, Radius = 0.32f, Life = 1.35f };
            p.Orb = Fx?.AddOrb(pos, 0.32f, new Color(195, 95, 255), new Color(255, 248, 255), 999f, 2, true);
            s_gojoProjectiles.Add(p);
            GojoFlashTimer = 0.38f;
            CastAnimTimer = 0.7f; CastAnimType = 3; ShakeTimer = MathF.Max(ShakeTimer, 0.45f);
            PlayGojoCastSound("world_cut", 1.45f, 0.8f);
            PlayGojoCastSound("red_boom", 1.3f, 0.52f);
            Log.Information($"[Gojo] 虚式·茈（点按小茈）：耗100咒力，剩余={GojoCurse:0}/{GojoMaxCurse:0}；小球直径约0.64格（0.3~0.8级） 伴随刺眼紫色强光与光晕闪烁 开关开启时贯穿破坏沿途3×3方块通道 对生物200点伤害");
            Msg(player.ComponentGui, "虚式 · 茈 —— 小紫球（强光闪烁 · 3×3 通道贯穿）", new Color(220, 150, 255));
        }

        static void CastGojoPurpleBig(ComponentPlayer player) {
            if (!CheckGojoCurse(player, 200f, "150%·虚式·茈（长按）")) return;
            GetView(player, out Vector3 eye, out Vector3 dir);
            dir = SafeDir(dir);
            Vector3 pos = eye + dir * 2.8f;
            var p = new GojoProjectile { Kind = 3, Pos = pos, PrevPos = pos, Vel = dir * 16f, Radius = 2.5f, Life = 2.8f };
            p.Orb = Fx?.AddOrb(pos, 2.5f, new Color(48, 18, 110), new Color(10, 2, 24), 999f, 3, true);
            s_gojoProjectiles.Add(p);
            CastAnimTimer = 1.0f; CastAnimType = 3; ShakeTimer = MathF.Max(ShakeTimer, 0.9f);
            PlayGojoCastSound("domain_open", 0.85f, 1f);
            Log.Information($"[Gojo] 150%·虚式·茈（长按）：耗200咒力，剩余={GojoCurse:0}/{GojoMaxCurse:0}；直径5格巨型紫黑球体（深邃紫黑质感，不发刺眼强光） 大技能始终破块：大范围抹除沿途方块 对命中生物造成400点伤害");
            Msg(player.ComponentGui, "150% · 虚式「茈」—— 5 格紫黑巨球", new Color(150, 95, 235));
        }

        static void UpdateGojoProjectiles(ComponentPlayer player, float d) {
            if (s_gojoProjectiles.Count == 0) return;
            Project project = player.Project;
            SubsystemTerrain terrain = project.FindSubsystem<SubsystemTerrain>(false);
            SubsystemBodies bodies = project.FindSubsystem<SubsystemBodies>(false);
            for (int i = s_gojoProjectiles.Count - 1; i >= 0; i--) {
                var p = s_gojoProjectiles[i];
                p.Age += d;
                p.PrevPos = p.Pos;
                p.Pos += p.Vel * d;
                if (p.Orb != null) p.Orb.Pos = p.Pos;
                // 沿途方块破坏：开关开启时全部弹体可破块；关闭时仅 150% 大茈（Kind=3，大技能）可破块
                bool majorProjectile = p.Kind == 3;
                if (terrain != null && SukunaConfig.IsBlockDestructionAllowed(majorProjectile)) {
                    CarveProjectilePath(terrain, p);
                }
                // 实体效果
                if (bodies != null) {
                    Vector3 center = p.Pos;
                    float hitR = p.Kind == 0 ? 5.2f : (p.Kind == 1 ? 1.5f : (p.Kind == 2 ? 1.8f : p.Radius + 1.4f));
                    float hitR2 = hitR * hitR;
                    foreach (ComponentBody body in bodies.Bodies) {
                        if (body == player.ComponentBody || body.Entity == null) continue;
                        if ((body.Position - center).LengthSquared() > hitR2) continue;
                        ComponentHealth h = null; try { h = body.Entity.FindComponent<ComponentHealth>(); } catch { }
                        if (h == null || h.Health <= 0f) continue;
                        if (p.Kind == 0) {
                            // 苍：持续吸扯附近实体向蓝球靠拢，并对每个目标结算一次 8 点伤害
                            Vector3 pull = (center - body.Position);
                            if (pull.LengthSquared() > 0.01f) {
                                try { body.Velocity = body.Velocity * 0.68f + SafeDir(pull) * 11f + Vector3.UnitY * 1.2f; } catch { }
                            }
                            if (p.Hit.Add(body.Entity.Id)) {
                                float before = h.Health;
                                h.Injure(45f / 120f, player, true, "咒术·苍");
                                Log.Information($"[Gojo][Damage] 苍（点按小苍）：目标={SafeEntityName(body.Entity)} 伤害=45.0点（120血标尺） 吸扯=向蓝球拉扯 生命 {before:0.000}→{h.Health:0.000}");
                            }
                        } else if (p.Kind == 1) {
                            if (p.Hit.Add(body.Entity.Id)) {
                                float before = h.Health;
                                h.Injure(55f / 120f, player, true, "咒术·赫");
                                Vector3 away = SafeDir(p.Vel + Vector3.UnitY * 8f);
                                try { body.Velocity = Vector3.Zero; body.ApplyImpulse(away * 46f + Vector3.UnitY * 12f); } catch { }
                                Log.Information($"[Gojo][Damage] 赫：目标={SafeEntityName(body.Entity)} 伤害=55.0点（120血标尺） 强力轰飞 生命 {before:0.000}→{h.Health:0.000}");
                            }
                        } else if (p.Kind == 2) {
                            if (p.Hit.Add(body.Entity.Id)) {
                                float before = h.Health;
                                h.Injure(200f / 120f, player, true, "咒术·茈");
                                try { body.ApplyImpulse(SafeDir(p.Vel) * 12f + Vector3.UnitY * 4f); } catch { }
                                Log.Information($"[Gojo][Damage] 虚式·茈（小）：目标={SafeEntityName(body.Entity)} 伤害=200.0点（120血标尺） 生命 {before:0.000}→{h.Health:0.000}");
                            }
                        } else if (p.Kind == 3) {
                            if (p.Hit.Add(body.Entity.Id)) {
                                float before = h.Health;
                                h.Injure(400f / 120f, player, true, "咒术·150%茈");
                                try { body.ApplyImpulse(SafeDir(p.Vel) * 24f + Vector3.UnitY * 7f); } catch { }
                                Log.Information($"[Gojo][Damage] 150%虚式·茈（大）：目标={SafeEntityName(body.Entity)} 伤害=400.0点（120血标尺） 生命 {before:0.000}→{h.Health:0.000}");
                            }
                        }
                    }
                }
                if (p.Age >= p.Life) {
                    if (p.Orb != null && Fx != null) Fx.RemoveOrb(p.Orb);
                    if (p.Kind == 3 && Fx != null) Fx.AddOrb(p.Pos, 4.0f, new Color(50, 20, 110), new Color(8, 2, 20), 0.55f, 3, false);
                    if (p.Kind == 2 && Fx != null) Fx.AddOrb(p.Pos, 1.5f, new Color(200, 100, 255), new Color(255, 245, 255), 0.35f, 2, false);
                    if (p.Kind == 1 && Fx != null) Fx.AddOrb(p.Pos, 0.8f, new Color(255, 80, 50), new Color(255, 245, 230), 0.3f, 1, false);
                    Log.Information($"[Gojo] 术式飞行结束：kind={p.Kind} 飞行距离约={(p.Pos - p.PrevPos).Length():0.0} 终点=({p.Pos.X:0.0},{p.Pos.Y:0.0},{p.Pos.Z:0.0}) 破坏方块={p.BrokenCells} 命中实体={p.Hit.Count}");
                    s_gojoProjectiles.RemoveAt(i);
                }
            }
        }

        static void CarveProjectilePath(SubsystemTerrain terrain, GojoProjectile p) {
            float step = p.Kind == 3 ? 1.0f : 0.45f;
            float total = Vector3.Distance(p.PrevPos, p.Pos);
            int steps = MathUtils.Clamp((int)MathF.Ceiling(total / step), 1, 12);
            for (int s = 1; s <= steps; s++) {
                Vector3 c = p.PrevPos + (p.Pos - p.PrevPos) * (s / (float)steps);
                int cx = (int)MathF.Floor(c.X), cy = (int)MathF.Floor(c.Y), cz = (int)MathF.Floor(c.Z);
                if (p.Kind == 2) {
                    // 严格 3×3 通道：沿视线方向取横截面 3 宽 × 3 高
                    Vector3 dir = SafeDir(p.Vel);
                    Vector3 right = Perp(dir);
                    Vector3 up = Vector3.Normalize(Vector3.Cross(right, dir));
                    if (up.Y < 0) up = -up;
                    for (int u = -1; u <= 1; u++)
                        for (int v = -1; v <= 1; v++) {
                            Vector3 q = c + right * u + up * v;
                            if (BreakCell(terrain, (int)MathF.Floor(q.X), (int)MathF.Floor(q.Y), (int)MathF.Floor(q.Z), p.Kind == 3)) p.BrokenCells++;
                        }
                } else {
                    float r = p.Kind == 3 ? 2.65f : (p.Kind == 1 ? 0.55f : 1.35f);
                    int ir = (int)MathF.Ceiling(r);
                    float r2 = r * r;
                    for (int dx = -ir; dx <= ir; dx++)
                        for (int dy = -ir; dy <= ir; dy++)
                            for (int dz = -ir; dz <= ir; dz++) {
                                if (dx * dx + dy * dy + dz * dz > r2) continue;
                                if (BreakCell(terrain, cx + dx, cy + dy, cz + dz, p.Kind == 3)) p.BrokenCells++;
                            }
                }
            }
        }

        // ===== 无下限术式：三段模式 =====
        static void CycleInfinityMode(ComponentPlayer player) {
            if (!IsGojoAwakened) return;
            if (SuperMeltdownTimer > 0f) { GiveCooldownMsg(player, $"超级熔断中 {SuperMeltdownTimer:0.0}s —— 无下限被锁死"); return; }
            GojoInfinityMode = (GojoInfinityMode + 1) % 3;
            s_infLogTimer = 0f;
            PlaySnd("domain_slice", 0.6f, 1.7f);
            Log.Information($"[Gojo] 无下限术式模式切换 → 模式{GojoInfinityMode + 1}：{InfinityModeNames[GojoInfinityMode]}（2格半径）");
            Msg(player.ComponentGui, $"无下限术式 · 模式 {GojoInfinityMode + 1}/3：{InfinityModeNames[GojoInfinityMode]}", new Color(160, 225, 255));
            SaveState();
        }

        static void UpdateInfinity(ComponentPlayer player, float d) {
            if (!IsGojoAwakened || GojoInfinityMode == 0) return;
            Vector3 center = player.ComponentBody.Position + new Vector3(0f, 1.05f, 0f);
            const float R = 2.0f;
            // 无下限始终隐形：不生成任何常驻光圈/指示球/范围特效；仅保留 2 格物理拦截/斥力与日志
            s_infLogTimer -= d;
            int blockedBodies = 0, blockedPickables = 0, blockedProjectiles = 0;
            Project project = player.Project;
            try {
                var bodies = project.FindSubsystem<SubsystemBodies>(false);
                if (bodies != null) {
                    foreach (ComponentBody body in bodies.Bodies) {
                        if (body == null || body == player.ComponentBody || body.Entity == null) continue;
                        Vector3 p = body.Position + new Vector3(0, MathF.Min(body.BoxSize.Y * 0.5f, 1.0f), 0);
                        Vector3 diff = p - center;
                        float dist = diff.Length();
                        if (dist >= R + 0.15f) continue;
                        blockedBodies++;
                        Vector3 outDir = dist > 0.03f ? diff / dist : new Vector3(Rnd(-1, 1), 0.2f, Rnd(-1, 1));
                        outDir = SafeDir(outDir);
                        try {
                            if (GojoInfinityMode == 1) {
                                body.Position = center + outDir * (R + 0.18f) - new Vector3(0, MathF.Min(body.BoxSize.Y * 0.5f, 1.0f), 0);
                                body.Velocity = Vector3.Zero;
                            } else {
                                body.Position = center + outDir * (R + 0.2f) - new Vector3(0, MathF.Min(body.BoxSize.Y * 0.5f, 1.0f), 0);
                                body.Velocity = outDir * 15f + Vector3.UnitY * 2.5f;
                                body.ApplyImpulse(outDir * 14f + Vector3.UnitY * 3f);
                            }
                        } catch { }
                    }
                }
            } catch { }
            try {
                var pickables = project.FindSubsystem<SubsystemPickables>(false);
                if (pickables != null) {
                    foreach (Pickable pick in pickables.Pickables) {
                        if (pick == null) continue;
                        Vector3 diff = pick.Position - center;
                        float dist = diff.Length();
                        if (dist >= R + 0.35f) continue;
                        blockedPickables++;
                        Vector3 outDir = dist > 0.05f ? diff / dist : SafeDir(new Vector3(Rnd(-1, 1), 0.4f, Rnd(-1, 1)));
                        outDir = SafeDir(outDir);
                        try {
                            if (GojoInfinityMode == 1) {
                                pick.FlyToPosition = null;
                                pick.Position = center + outDir * (R + 0.38f);
                                pick.Velocity = Vector3.Zero;
                            } else {
                                pick.FlyToPosition = null;
                                pick.Position = center + outDir * (R + 0.42f);
                                pick.Velocity = outDir * 15f + Vector3.UnitY * 4.5f;
                            }
                        } catch { }
                    }
                }
            } catch { }
            try {
                var projectiles = project.FindSubsystem<SubsystemProjectiles>(false);
                if (projectiles != null) {
                    foreach (Projectile proj in projectiles.Projectiles) {
                        if (proj == null) continue;
                        Vector3 diff = proj.Position - center;
                        float dist = diff.Length();
                        if (dist >= R + 0.5f) continue;
                        blockedProjectiles++;
                        Vector3 outDir = dist > 0.05f ? diff / dist : Vector3.UnitX;
                        try {
                            proj.Position = center + outDir * (R + 0.55f);
                            if (GojoInfinityMode == 1) proj.Velocity = Vector3.Zero;
                            else proj.Velocity = outDir * 18f + Vector3.UnitY * 3f;
                        } catch { }
                    }
                }
            } catch { }
            if (blockedBodies + blockedPickables + blockedProjectiles > 0) {
                if (s_infLogTimer <= 0f) {
                    s_infLogTimer = 0.8f;
                    Log.Information($"[Gojo][Infinity] 模式{GojoInfinityMode + 1}（{InfinityModeNames[GojoInfinityMode]}）拦截：生物={blockedBodies} 投射物={blockedProjectiles} 掉落物={blockedPickables}（2格半径{(GojoInfinityMode == 1 ? "强行停滞拦截" : "向外强烈斥力弹飞")}）");
                }
            }
        }

        // ===== 无量空处领域 =====
        public static void CastGojoDomain(ComponentPlayer player) {
            if (Identity != CursedIdentity.Gojo) {
                Log.Warning($"[Gojo][Domain][Guard] 拒绝展开无量空处：当前 Identity={Identity}（非 Gojo）");
                return;
            }
            if (SuperMeltdownTimer > 0f) {
                FlashTimer = 0.7f;
                Log.Information($"[Jujutsu][Clash] 超级熔断中（{SuperMeltdownTimer:0.0}s）：无量空处被锁死");
                GiveCooldownMsg(player, $"超级熔断中 {SuperMeltdownTimer:0.0}s —— 领域展开锁死");
                return;
            }
            if (IsGojoDomainActive && !IsDomainClashActive) {
                EndGojoDomain(player, false);
                return;
            }
            if (IsDomainClashActive) { GiveCooldownMsg(player, "领域对抗中，无法重复展开"); return; }
            if (GojoCurse < GojoDomainCost) {
                FlashTimer = 0.7f;
                Log.Information($"[Gojo] 无量空处咒力不足：需要 {GojoDomainCost:0}，当前 {GojoCurse:0}/{GojoMaxCurse:0}");
                GiveCooldownMsg(player, $"咒力不足！无量空处需要 {GojoDomainCost:0}");
                return;
            }
            // 领域归属隔离：若检测到宿傩领域残留（旧计时器/神龛/斩击/音乐），立即彻底清除，绝不让无量空处携带宿傩内容
            if (DomainTimer > 0f || SukunaDomainType != DomainType.None) {
                Log.Warning($"[Gojo][Domain][Guard] 检测到宿傩领域残留（timer={DomainTimer:0.0} type={SukunaDomainType}）：展开无量空处前强制清除，不触发任何宿傩斩击/神龛/BGM");
                StopDomainMusic();
                if (Fx != null) Fx.ClearDomainFx();
                ClearSukunaResidualForSwitch();
            }
            GojoCurse -= GojoDomainCost;
            GojoDomainType = DomainType.UnlimitedVoid;
            GojoDomainTimer = GojoDomainDuration;
            s_gojoDomainCenter = player.ComponentBody.Position;
            s_gojoDomainGroundY = MathF.Floor(player.ComponentBody.Position.Y);
            s_gojoDomainMoteTimer = 0f; s_gojoDomainLogTimer = 0f; s_gojoDomainDamageLogTimer = 0f;
            GojoChantTimer = 3.2f; GojoChantLine = s_gojoChantLines[0];
            AwakenFlashMax = 0.35f; AwakenFlashTimer = 0.35f; ShakeTimer = 2.0f;
            CastAnimTimer = 2.0f; CastAnimType = 5;
            Fx?.AddVoidDome(s_gojoDomainCenter, GojoDomainRadius, GojoDomainDuration + 1.2f);
            BigMsg("领域展开", "无量空处 · Unlimited Void", 3.0f);
            Toast("领域展开 · 无量空处（30秒）", 3.2f);
            Msg(player.ComponentGui, "「领域展开」—— 无量空处（Unlimited Void）", new Color(130, 190, 255));
            PlaySnd("void_open", 1f, 0.92f);
            PlaySnd("domain_open", 0.85f, 1.12f, 0.14f);
            StopDomainMusic();
            PlayDomainMusic(DomainType.UnlimitedVoid); // 仅路径记录：不加载/不播放宿傩 domain_bgm，无量空处仅用吟唱+结界音效
            Log.Information($"[Gojo][Domain] 领域展开·无量空处（DomainType={GojoDomainType}）：耗{GojoDomainCost:0}咒力 剩余={GojoCurse:0}/{GojoMaxCurse:0} 持续={GojoDomainDuration:0}秒 半球穹顶半径={GojoDomainRadius:0} 中心=({s_gojoDomainCenter.X:0.0},{s_gojoDomainCenter.Y:0.0},{s_gojoDomainCenter.Z:0.0}) 效果=每帧2点伤害/最大生命>100目标每帧至少20点并逐帧递增封顶1000点/进入生物AI丢失且领域结束后仍持续40秒；音频=void_open+domain_open吟唱/结界音效，绝不播放宿傩domain_bgm、不生成任何宿傩斩击/神龛");
        }

        static void EndGojoDomain(ComponentPlayer player, bool natural) {
            GojoDomainTimer = 0f;
            GojoDomainType = DomainType.None;
            if (!IsDomainActive && !IsDomainClashActive) StopDomainMusic();
            PlaySnd("domain_end", 0.9f, 1.05f);
            Log.Information($"[Gojo][Domain] 无量空处结束（{(natural ? "30秒自然结束" : "提前收束/对抗败北")}）：领域内受术者仍将维持 AI 丢失与定身 {(40.0):0} 秒（领域结束时刻 +40s）");
            if (player != null) Msg(player.ComponentGui, "无量空处 —— 结界消散（受影响生物仍将持续 AI 丢失 40 秒）", new Color(160, 210, 255));
        }

        static void UpdateGojoDomain(ComponentPlayer player, float d) {
            if (GojoDomainType != DomainType.UnlimitedVoid || GojoDomainTimer <= 0f) { GojoDomainTimer = 0f; GojoDomainType = DomainType.None; return; }
            if (IsDomainClashActive) return; // 对抗期间冻结倒计时与必中，由 UpdateDomainClash 接管
            Project project = player.Project;
            GojoDomainTimer -= d;
            s_gojoDomainLogTimer -= d;
            if (s_gojoDomainLogTimer <= 0f) {
                s_gojoDomainLogTimer = 5.0f;
                Log.Information($"[Gojo][Domain] 无量空处持续中：剩余={GojoDomainTimer:0.0}s 半径={GojoDomainRadius:0} 锁定目标数={s_voidLocks.Count} 每帧伤害结算中（低血2点/帧；>100血 20点起逐帧递增至1000）");
            }
            if (GojoDomainTimer <= 0f) { EndGojoDomain(player, true); return; }
            // 半球内星海 / 矢量信息流粒子
            s_gojoDomainMoteTimer -= d;
            if (s_gojoDomainMoteTimer <= 0f && Fx != null) {
                s_gojoDomainMoteTimer = 0.045f;
                for (int i = 0; i < 3; i++) {
                    float a = Rnd(0f, MathF.Tau), r = Rnd(2f, GojoDomainRadius * 0.9f);
                    Vector3 pos = s_gojoDomainCenter + new Vector3(MathF.Cos(a) * r, Rnd(0.4f, GojoDomainRadius * 0.62f), MathF.Sin(a) * r);
                    Vector3 vel = new Vector3(-MathF.Sin(a), Rnd(0.2f, 0.8f), MathF.Cos(a)) * Rnd(1.4f, 3.2f);
                    Color c = i == 0 ? new Color(205, 230, 255, 190) : (i == 1 ? new Color(105, 150, 255, 180) : new Color(170, 120, 255, 150));
                    Fx.AddMote(pos, vel, Rnd(0.05f, 0.11f), Rnd(1.0f, 2.0f), c);
                }
            }
            // 每帧必中伤害 + AI 丢失锁定（领域结束后仍维持40秒）
            double now = Time.RealTime;
            int affected = 0;
            try {
                var bodies = project.FindSubsystem<SubsystemBodies>(false);
                if (bodies != null) {
                    foreach (ComponentBody body in bodies.Bodies) {
                        if (body == null || body == player.ComponentBody || body.Entity == null) continue;
                        if ((body.Position - s_gojoDomainCenter).LengthSquared() > GojoDomainRadius * GojoDomainRadius) continue;
                        ComponentHealth h = null; try { h = body.Entity.FindComponent<ComponentHealth>(); } catch { }
                        if (h == null || h.Health <= 0f) continue;
                        affected++;
                        // 锁死位置/朝向 + AI 行为（VoidAiGuard），Until 刷新为 now+40s
                        if (!s_voidLocks.TryGetValue(body.Entity.Id, out VoidLockEntry le)) {
                            le = new VoidLockEntry { Entity = body.Entity, Pos = body.Position, Rot = body.Rotation, LastLog = 0 };
                            s_voidLocks[body.Entity.Id] = le;
                            Log.Information($"[Gojo][Domain] 目标进入无量空处：{SafeEntityName(body.Entity)} 立即 AI 丢失（无法移动/转向/攻击），位置锁定=({body.Position.X:0.0},{body.Position.Y:0.0},{body.Position.Z:0.0})");
                        }
                        le.Pos = body.Position; le.Rot = body.Rotation; le.Until = now + 40.0;
                        try { body.Velocity = Vector3.Zero; } catch { }
                        // 每帧伤害：低血 2 点；最大生命>100 → 至少 20 点并逐帧递增，封顶 1000 点
                        if (!s_voidDamage.TryGetValue(body.Entity.Id, out VoidDamageEntry ve)) { ve = new VoidDamageEntry(); s_voidDamage[body.Entity.Id] = ve; }
                        ve.Frame++;
                        float maxHp = EstimateMaxHp(h);
                        bool high = maxHp > 100f;
                        float dmg = high ? MathF.Min(1000f, 20f + ve.Frame * 2f) : 2f;
                        float before = h.Health;
                        h.Injure(dmg / 120f, player, true, "咒术·无量空处");
                        long nowMs = Environment.TickCount64;
                        if (ve.Frame <= 6 || nowMs - ve.LastLogMs > 900) {
                            ve.LastLogMs = nowMs;
                            Log.Information($"[Gojo][Domain] 无量空处每帧伤害：目标={SafeEntityName(body.Entity)} 最大生命统计={maxHp:0}点({(high ? ">100: 20点起逐帧递增" : "<=100: 每帧2点")}) 第{ve.Frame}帧 伤害={dmg:0.0}点 剩余生命={h.Health * 120f:0.0}/120");
                        }
                    }
                }
            } catch { }
            // 领域内漂浮「信息流」视觉（用细光刃在半球内部旋转）
            if (Fx != null && (Time.FrameIndex & 3) == 0) {
                float a = Rnd(0f, MathF.Tau);
                float r = Rnd(5f, GojoDomainRadius - 2f);
                Vector3 c = s_gojoDomainCenter + new Vector3(MathF.Cos(a) * r, Rnd(2f, 15f), MathF.Sin(a) * r);
                Vector3 ax = SafeDir(new Vector3(MathF.Cos(a + 1.57f), Rnd(-0.3f, 0.3f), MathF.Sin(a + 1.57f)));
                Fx.AddGojoBeam(null, c - ax * Rnd(2f, 4.5f), c + ax * Rnd(2f, 4.5f), Vector3.UnitY, 0.035f, new Color(215, 235, 255), new Color(80, 110, 255), 0.55f);
            }
        }

        static float EstimateMaxHp(ComponentHealth h) {
            try {
                if (h == null) return 100f;
                if (h.m_componentPlayer != null) {
                    ComponentPlayer p = h.m_componentPlayer;
                    if (p == SukunaSystem.GetPlayer(p.Project) && (IsSukunaAwakened || IsGojoAwakened)) return SukunaBody.HpMax;
                    return 100f;
                }
                return MathF.Max(20f, h.AttackResilience);
            } catch { return 100f; }
        }

        static void UpdateVoidBrainLocks() {
            if (s_voidLocks.Count == 0) return;
            double now = Time.RealTime;
            List<int> expired = null;
            long nowMs = Environment.TickCount64;
            foreach (KeyValuePair<int, VoidLockEntry> kv in s_voidLocks) {
                VoidLockEntry e = kv.Value;
                if (now >= e.Until) { (expired ??= new List<int>()).Add(kv.Key); continue; }
                try {
                    if (e.Entity == null) continue;
                    ComponentBody body = e.Entity.FindComponent<ComponentBody>();
                    if (body == null) continue;
                    body.Position = e.Pos;
                    body.Rotation = e.Rot;
                    body.Velocity = Vector3.Zero;
                } catch { }
                if (nowMs - (long)(e.LastLog * 1000.0) > 5000) {
                    e.LastLog = now;
                    Log.Information($"[Gojo][Domain] AI丢失定身持续中：目标={SafeEntityName(e.Entity)} 剩余锁定={e.Until - now:0.0}s（无法移动/转向/攻击，VoidAiGuard 行为选择器冻结）");
                }
            }
            if (expired != null) {
                for (int i = 0; i < expired.Count; i++) {
                    if (s_voidLocks.TryGetValue(expired[i], out VoidLockEntry e)) {
                        Log.Information($"[Gojo][Domain] 无量空处 AI丢失效果结束（领域结束+40秒/受术时限届满）：目标={SafeEntityName(e.Entity)} 恢复行动");
                    }
                    s_voidLocks.Remove(expired[i]);
                }
            }
        }

        // ===== 领域对抗：无量空处 vs 伏魔御厨子 =====
        static void BeginDomainClash(ComponentPlayer player) {
            IsDomainClashActive = true;
            s_domainClashFxTimer = 0f; s_domainClashLogTimer = 0f;
            ShakeTimer = MathF.Max(ShakeTimer, 4.0f);
            PlaySnd("domain_open", 1f, 0.7f);
            PlaySnd("world_cut", 0.8f, 1.1f, 0.2f);
            Log.Information($"[Jujutsu][Clash] 领域对抗触发：无量空处 vs 伏魔御厨子！边界交叠（宿傩领域中心=({s_domainCenter.X:0.0},{s_domainCenter.Y:0.0},{s_domainCenter.Z:0.0}) 五条悟领域中心=({s_gojoDomainCenter.X:0.0},{s_gojoDomainCenter.Y:0.0},{s_gojoDomainCenter.Z:0.0}) 半径={DomainRadius:0}/{GojoDomainRadius:0}）→ 双方必中效果在对撞区互相抵消；双方咒力每秒额外流失最大咒力池的0.5%（宿傩+{MaxCurse * 0.005f:0.0}/s 五条悟+{GojoMaxCurse * 0.005f:0.0}/s）并叠加领域持续消耗（宿傩+{SukunaDomainDrainPerSec:0}/s 五条悟+{GojoDomainDrainPerSec:0}/s）直到一方耗尽");
            Msg(player.ComponentGui, "领域对抗 —— 无量空处 vs 伏魔御厨子！", new Color(200, 180, 255));
        }

        public static void UpdateDomainClash(ComponentPlayer player, float d) {
            bool both = IsDomainActive && IsGojoDomainActive;
            if (!IsDomainClashActive) {
                if (!both || player == null) return;
                float dist = Vector3.Distance(s_domainCenter, s_gojoDomainCenter);
                if (dist <= DomainRadius + GojoDomainRadius) BeginDomainClash(player);
                return;
            }
            if (!both) { IsDomainClashActive = false; return; }
            // 对撞点特效与震荡音效
            Vector3 mid = (s_domainCenter + s_gojoDomainCenter) * 0.5f + new Vector3(0, 4f, 0);
            bool overlap = Vector3.Distance(s_domainCenter, s_gojoDomainCenter) <= DomainRadius + GojoDomainRadius;
            if (overlap) {
                s_domainClashFxTimer -= d;
                if (s_domainClashFxTimer <= 0f && Fx != null) {
                    s_domainClashFxTimer = 0.09f;
                    Fx.AddOrb(mid + new Vector3(Rnd(-3f, 3f), Rnd(-1f, 5f), Rnd(-3f, 3f)), Rnd(0.8f, 2.2f), new Color(185, 110, 255), new Color(255, 245, 230), 0.42f, 2, false);
                    Fx.AddBeam(null, mid + new Vector3(-9f, Rnd(-3f, 3f), 0), mid + new Vector3(9f, Rnd(-3f, 3f), 0), Vector3.UnitZ, 0.16f, new Color(255, 240, 200), new Color(120, 20, 10), 0.32f);
                    Fx.AddGojoBeam(null, mid + new Vector3(0, Rnd(-3f, 3f), -9f), mid + new Vector3(0, Rnd(-3f, 3f), 9f), Vector3.UnitX, 0.16f, new Color(230, 220, 255), new Color(55, 25, 120), 0.32f);
                    if (Rnd01() < 0.35f) PlaySnd("slash2_a", 0.5f, Rnd(0.7f, 1.05f));
                    if (Rnd01() < 0.18f) PlaySnd("domain_slice", 0.55f, 0.65f);
                }
                ShakeTimer = MathF.Max(ShakeTimer, 0.4f);
            }
            // 双方咒力持续流失：最大咒力 0.5%/s + 领域维持消耗；期间不回复
            float sRate = MaxCurse * 0.005f + SukunaDomainDrainPerSec;
            float gRate = GojoMaxCurse * 0.005f + GojoDomainDrainPerSec;
            float sBefore = Curse, gBefore = GojoCurse;
            Curse = MathF.Max(0f, Curse - sRate * d);
            GojoCurse = MathF.Max(0f, GojoCurse - gRate * d);
            s_domainClashLogTimer -= d;
            if (s_domainClashLogTimer <= 0f) {
                s_domainClashLogTimer = 1.0f;
                Log.Information($"[Jujutsu][Clash] 领域对抗持续中：宿傩咒力 {sBefore:0}→{Curse:0}/{MaxCurse:0}（-{sRate:0.0}/s：0.5%={MaxCurse * 0.005f:0.0} + 维持{SukunaDomainDrainPerSec:0}）；五条悟咒力 {gBefore:0}→{GojoCurse:0}/{GojoMaxCurse:0}（-{gRate:0.0}/s：0.5%={GojoMaxCurse * 0.005f:0.0} + 维持{GojoDomainDrainPerSec:0}）；对撞区必中互相抵消");
            }
            if (Curse <= 0.01f || GojoCurse <= 0.01f) {
                bool sukunaLost = Curse <= 0.01f;
                IsDomainClashActive = false;
                SuperMeltdownTimer = SuperMeltdownDuration;
                s_clashCountdownLogTimer = 2.0f;
                if (sukunaLost && GojoCurse <= 0.01f) {
                    // 同时耗尽：双方领域崩解，均进入超级熔断（本地玩家统一承受30秒）
                    DomainTimer = 0f; GojoDomainTimer = 0f;
                    StopDomainMusic();
                    Log.Information($"[Jujutsu][Clash] 领域对抗结果：双方咒力同时耗尽 —— 伏魔御厨子与无量空处同时崩解破碎！本地玩家进入【超级熔断】{SuperMeltdownDuration:0}s（所有术式/领域/反转术式锁死）");
                    Msg(player.ComponentGui, $"领域对抗 · 双双崩解 —— 超级熔断 {SuperMeltdownDuration:0}s", new Color(255, 70, 70));
                } else if (sukunaLost) {
                    EndDomain(player, false);
                    DomainTimer = 0f; DomainCooldown = 0f;
                    SuperMeltdownTimer = SuperMeltdownDuration;
                    GojoDomainTimer = MathF.Max(GojoDomainTimer, 15f);
                    StopDomainMusic();
                    PlayDomainMusic(DomainType.UnlimitedVoid);
                    Log.Information($"[Jujutsu][Clash] 领域对抗结果：宿傩咒力耗尽 —— 【伏魔御厨子】当场崩解破碎！宿傩承受【超级熔断】{SuperMeltdownDuration:0}s（任何术式技能、领域与反转术式全部锁死）；五条悟【无量空处】完全吞没并支配战场（剩余{GojoDomainTimer:0.0}s）");
                    Msg(player.ComponentGui, $"伏魔御厨子崩解 —— 超级熔断 {SuperMeltdownDuration:0}s · 无量空处支配战场", new Color(150, 215, 255));
                } else {
                    EndGojoDomain(player, false);
                    GojoDomainTimer = 0f;
                    SuperMeltdownTimer = SuperMeltdownDuration;
                    DomainTimer = MathF.Max(DomainTimer, 12f);
                    SukunaDomainType = DomainType.MalevolentShrine;
                    StopDomainMusic();
                    PlayDomainMusic(DomainType.MalevolentShrine);
                    PlaySnd("domain_open", 1f, 0.78f);
                    Log.Information($"[Jujutsu][Clash] 领域对抗结果：五条悟咒力耗尽 —— 【无量空处】当场崩解破碎！五条悟承受【超级熔断】{SuperMeltdownDuration:0}s（任何术式技能、领域与反转术式全部锁死）；宿傩【伏魔御厨子】完全吞没并支配战场（剩余{DomainTimer:0.0}s）");
                    Msg(player.ComponentGui, $"无量空处崩解 —— 超级熔断 {SuperMeltdownDuration:0}s · 伏魔御厨子支配战场", new Color(255, 110, 110));
                }
                ShakeTimer = MathF.Max(ShakeTimer, 3.0f);
                if (Fx != null) Fx.AddOrb(mid, 7.0f, new Color(190, 140, 255), new Color(255, 250, 230), 1.1f, 2, false);
                FlashTimer = 1.0f;
                LogJujutsuAttributes(player, "领域对抗结算");
            }
        }

        static void StartDomainClashTest(ComponentPlayer player) {
            if (player == null) return;
            // 测试专用：身份仍严格唯一（Gojo），双领域通过显式 DomainType 实例模拟，不共用身份布尔
            Identity = CursedIdentity.Gojo;
            ConsumedFingers = 0; Curse = 5000f; GojoCurse = 260f; GojoSelectedSkill = 3; GojoInfinityMode = 0;
            SuperMeltdownTimer = 0f; IsDomainClashActive = false;
            SukunaDomainType = DomainType.MalevolentShrine; GojoDomainType = DomainType.UnlimitedVoid;
            s_domainCenter = player.ComponentBody.Position;
            s_domainGroundY = MathF.Floor(player.ComponentBody.Position.Y);
            s_gojoDomainCenter = player.ComponentBody.Position;
            s_gojoDomainGroundY = s_domainGroundY;
            DomainTimer = 30f; GojoDomainTimer = 30f;
            s_domainCols = new List<Vector2>();
            for (int dx = -18; dx <= 18; dx += 2) for (int dz = -18; dz <= 18; dz += 2) if (dx * dx + dz * dz <= 324) s_domainCols.Add(new Vector2(dx, dz));
            s_domainColIdx = 0;
            Fx?.AddVoidDome(s_gojoDomainCenter, GojoDomainRadius, 31f);
            Log.Information($"[Jujutsu][Clash][Test] Ctrl+F1 领域对抗测试启动：宿傩咒力={Curse:0} 五条悟咒力={GojoCurse:0}（五条悟预计约{GojoCurse / (GojoMaxCurse * 0.005f + GojoDomainDrainPerSec):0.0}s后耗尽崩解） 双领域中心均在玩家位置 半径={DomainRadius:0}/{GojoDomainRadius:0}；等待下一帧检测交叠并触发领域对抗");
        }

        static void SpawnGojoTestTarget(ComponentPlayer player, float dist = 4.2f) {
            try {
                if (player == null) return;
                Project project = player.Project;
                GetView(player, out Vector3 eye, out Vector3 dir);
                Vector3 f = SafeDir(new Vector3(dir.X, 0, dir.Z));
                Entity wolf = DatabaseManager.CreateEntity(project, "Werewolf", true);
                if (wolf == null) { Log.Warning("[Gojo][Test] 无法创建 Werewolf 测试靶"); return; }
                ComponentBody bb = wolf.FindComponent<ComponentBody>(true);
                if (bb != null) bb.Position = player.ComponentBody.Position + f * dist + new Vector3(0, 0.05f, 0);
                ComponentHealth h = wolf.FindComponent<ComponentHealth>(true);
                if (h != null) { h.AttackResilience = 150f; h.Health = 1f; }
                project.AddEntity(wolf);
                Log.Information($"[Gojo][Test] Ctrl+F6 高血量测试靶已生成：Werewolf 位于前方{dist:0.0}格，模拟最大生命=150点（>100）用于验证无量空处/无下限屏障（不产生任何范围圈特效）");
            } catch (Exception e) { Log.Warning("[Gojo][Test] 生成测试靶失败：" + e.Message); }
        }
    }

    /// <summary>无量空处 AI 丢失：领域内及领域结束后 40 秒内，直接冻结生物行为选择器，完全无法移动/转向/攻击。</summary>
    public static class VoidAiGuard {
        static bool s_installed;
        public static void Init() {
            if (s_installed) return;
            s_installed = true;
            try {
                Harmony harmony = new("sc.gojo.voidai");
                MethodInfo prefix = typeof(VoidAiGuard).GetMethod(nameof(SkipBehaviorUpdate), BindingFlags.Static | BindingFlags.NonPublic);
                MethodInfo target = typeof(ComponentBehaviorSelector).GetMethod("Update", BindingFlags.Instance | BindingFlags.Public);
                if (target != null && prefix != null) {
                    harmony.Patch(target, prefix: new HarmonyMethod(prefix));
                    Log.Information("[Gojo] 无量空处 AI 丢失行为冻结已挂接（ComponentBehaviorSelector.Update prefix）。");
                }
            } catch (Exception e) { Log.Warning("[Gojo] VoidAiGuard failed: " + e.Message); }
        }
        static bool SkipBehaviorUpdate(ComponentBehaviorSelector __instance) {
            try {
                if (__instance?.m_componentCreature?.Entity == null) return true;
                if (!SukunaSystem.IsVoidBrainLocked(__instance.m_componentCreature.Entity)) return true;
                foreach (ComponentBehavior b in __instance.m_behaviors) if (b != null && b.IsActive) b.IsActive = false;
                return false; // 跳过 AI 行为选择
            } catch { return true; }
        }
    }
}
