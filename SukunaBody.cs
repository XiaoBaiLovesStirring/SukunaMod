using System;
using System.Collections.Generic;
using Engine;
using Engine.Input;
using GameEntitySystem;

namespace Game {
    /// <summary>
    /// 两面宿傩肉体强化 + 全天候反转术式（RCT）。
    /// 严格基于 SurvivalcraftAPI 1.9.6 真实源码：
    /// - 力量/受击/速度使用 ComponentFactors 的 m_strengthFactors / m_resilienceFactors / m_speedFactors（OnFactorsUpdate 每帧追加，不重复叠乘）
    /// - ComponentHealth.Health 为 0~1 归一化值，等效 5 倍血通过 ResilienceFactor=5 + 独立抗性字段×5 实现
    /// - 常驻 RCT 自动治愈/清负面；领域展开期间熔断，收束后 4 秒冷却再恢复
    /// </summary>
    public static class SukunaBody {
        public const float StrengthMultiplier = 4f;
        public const float ResilienceMultiplier = 5f;
        public const float SpeedMultiplier = 1.55f;
        public const float RctCooldownDuration = 0f;
        public const float HpMax = 120f;             // 宿傩 / 五条悟统一 120 点总血量（ComponentHealth.Health 仍为 0~1 归一化）
        public const float ResiliencePoints = 8f;    // 统一 8 点抗性：8% 减伤 + AttackResilience=8
        public const float RctHealPointsPerSecond = 10f; // 每秒自动回复 10 点血量（=10/120 归一化）
        public const float RctHealPerSecond = RctHealPointsPerSecond / HpMax;
        public const float KnockbackFactor = 10f;    // 旧版基准（保留）
        public const float LightAttackPowerScale = 0.45f;  // 轻击：伤害缩小，不大面积破块
        public const float LightImpulseScale = 3.0f;       // 轻击：轻微击退（实测 1~2 格）
        public const float HeavyChargeSeconds = 0.55f;     // 长按左键达到此时间后松开触发重击
        public const float HeavyImpulse = 30f;             // 重击击飞冲量（起手）
        public const float HeavyDriveSeconds = 0.95f;      // 重击持续推力时长：抵消地面/水体阻力，保证稳定 >10 格击飞
        public const float HeavyDriveSpeed = 17f;          // 重击持续推力水平速度
        public const float HeavyDamage = 0.35f;            // 重击额外伤害（归一化 Health）
        public const float HeavyRange = 7.5f;              // 重击正前方锥形范围

        public static float RctCooldownTimer;
        public static bool IsAwakenedAny => SukunaSystem.IsSukunaAwakened || SukunaSystem.IsGojoAwakened;
        public static bool IsRctActive => IsAwakenedAny && !SukunaSystem.IsRctLocked;
        public static bool IsRctBroken => IsAwakenedAny && SukunaSystem.IsRctLocked;
        static long s_lastInjuryLogMs;
        public static void InitInjuryHook() { /* 伤害折算走 ModLoader.CalculateCreatureInjuryAmount 钩子；AI 冻结走 VoidAiGuard */ }

        class HealthBaseline {
            public float HealFactor, AirCapacity, MagmaResilience, CrushResilience, SpikeResilience, ExplosionResilience, AirLackResilience, VoidDamageFactor;
            public float AttackResilience, FallResilience;
            public bool RegenerateLifeEnabled = true;
            public bool Captured;
        }

        class LaunchTrack {
            public float Age, NextDamageTime, NextLogTime;
            public Vector3 LastCenter;
            public bool HasLastCenter;
            public bool Heavy;
            public Vector3 StartPos;
            public bool StartSet;
            public float MaxHorizontalDisp;
            public int TotalBroken;
            public float MaxSpeedSeen;
            public Vector3 HeavyDir;
        }

        static readonly Dictionary<ComponentHealth, HealthBaseline> s_baselines = new();
        static readonly Dictionary<ComponentBody, LaunchTrack> s_launched = new();
        static bool s_wasDomain;
        static bool s_wasAwakened;
        static bool s_awaitFactorLog;
        static float s_factorLogDelay;
        static float s_rctLogTimer, s_moteTimer, s_cleanseTimer, s_brokenLogTimer;
        static float s_lastHealLogHealth = -1f, s_lastHealLogTime;
        static string s_lastCleanseReport = "";
        static long s_launchLogMs;
        static bool s_leftWasDown, s_leftCharged;
        static bool s_testAttackBypassDig;
        static bool s_leftHadEntityHit;
        static long s_leftLastEntityHitMs;
        static bool s_leftSawDigging;
        static long s_leftDigCancelLogMs;
        static float s_leftHoldTime, s_heavyReleaseWindow;

        public static void Reset() {
            RestoreAllBaselines();
            s_launched.Clear();
            RctCooldownTimer = 0f;
            s_wasDomain = false;
            s_wasAwakened = false;
            s_awaitFactorLog = false;
            s_factorLogDelay = 0f;
            s_rctLogTimer = 0f;
            s_moteTimer = 0f;
            s_cleanseTimer = 0f;
            s_brokenLogTimer = 0f;
            s_lastHealLogHealth = -1f;
            s_lastHealLogTime = 0f;
            s_lastCleanseReport = "";
            s_launchLogMs = 0;
            s_leftWasDown = false;
            s_leftCharged = false;
            s_leftHoldTime = 0f;
            s_heavyReleaseWindow = 0f;
        }

        static HealthBaseline GetBaseline(ComponentHealth h) {
            if (!s_baselines.TryGetValue(h, out HealthBaseline b)) {
                b = new HealthBaseline {
                    HealFactor = h.HealFactor,
                    AttackResilience = h.AttackResilience,
                    FallResilience = h.FallResilience,
                    AirCapacity = h.AirCapacity,
                    MagmaResilience = h.MagmaResilience,
                    CrushResilience = h.CrushResilience,
                    SpikeResilience = h.SpikeResilience,
                    ExplosionResilience = h.ExplosionResilience,
                    AirLackResilience = h.AirLackResilience,
                    VoidDamageFactor = h.VoidDamageFactor,
                    RegenerateLifeEnabled = h.m_regenerateLifeEnabled,
                    Captured = true
                };
                s_baselines[h] = b;
            }
            return b;
        }

        static void RestoreAllBaselines() {
            foreach (KeyValuePair<ComponentHealth, HealthBaseline> kv in s_baselines) {
                try {
                    ComponentHealth h = kv.Key;
                    HealthBaseline b = kv.Value;
                    if (h == null || b == null) continue;
                    h.HealFactor = b.HealFactor;
                    h.AttackResilience = b.AttackResilience;
                    h.FallResilience = b.FallResilience;
                    h.AirCapacity = b.AirCapacity;
                    h.MagmaResilience = b.MagmaResilience;
                    h.CrushResilience = b.CrushResilience;
                    h.SpikeResilience = b.SpikeResilience;
                    h.ExplosionResilience = b.ExplosionResilience;
                    h.AirLackResilience = b.AirLackResilience;
                    h.VoidDamageFactor = b.VoidDamageFactor;
                    h.m_regenerateLifeEnabled = b.RegenerateLifeEnabled;
                } catch { }
            }
            s_baselines.Clear();
        }

        static void ApplyIndependentFields(ComponentPlayer player) {
            if (player == null) return;
            ComponentHealth h = null;
            try { h = player.Entity.FindComponent<ComponentHealth>(); } catch { }
            if (h == null) return;
            HealthBaseline b = GetBaseline(h);
            // 120 血：Health 保持 0~1 归一化（1.0=120点），不乘算 5 倍；8 点抗性：AttackResilience=8 + 伤害钩子 8% 折算
            h.HealFactor = b.HealFactor;
            h.AttackResilience = ResiliencePoints;
            h.FallResilience = b.FallResilience;
            h.AirCapacity = b.AirCapacity;
            h.MagmaResilience = b.MagmaResilience;
            h.CrushResilience = b.CrushResilience;
            h.SpikeResilience = b.SpikeResilience;
            h.ExplosionResilience = b.ExplosionResilience;
            h.AirLackResilience = b.AirLackResilience;
            h.VoidDamageFactor = b.VoidDamageFactor;
            // 领域展开或领域对抗熔断期间：关闭自然再生与 RCT 回血；其余时间仅由 RCT 接管回血
            h.m_regenerateLifeEnabled = false;
            try {
                ComponentGui gui = player.ComponentGui;
                if (gui != null && gui.HealthBarWidget != null) {
                    // 接管 HUD 血量显示：隐藏原版血条，由 SukunaHudWidget 绘制 120 点血量条（洗白果恢复后还原）
                    gui.HealthBarWidget.IsVisible = false;
                }
            } catch { }
        }

        public static void RestoreNow(ComponentPlayer player) {
            RestoreAllBaselines();
            RctCooldownTimer = 0f;
            s_wasAwakened = false;
            s_wasDomain = false;
            s_lastHealLogHealth = -1f;
            s_lastHealLogTime = 0f;
            try {
                if (player?.ComponentGui?.HealthBarWidget != null) {
                    bool creative = player.ComponentMiner?.Inventory is ComponentCreativeInventory;
                    player.ComponentGui.HealthBarWidget.IsVisible = !creative;
                }
            } catch { }
        }

        /// <summary>宿主伤害折算钩子：仅对已觉醒的本地宿傩/五条悟生效，把原版伤害按 120 血池缩放并应用 8 点抗性（8% 减伤）。</summary>
        public static void ModifyInjuryAmount(Injury injury) {
            try {
                if (injury == null || injury.ComponentHealth == null || !(injury.Amount > 0f)) return;
                ComponentPlayer p = injury.ComponentHealth.m_componentPlayer;
                if (p == null || !IsAwakenedAny || !IsLocalPlayer(p)) return;
                if (!string.IsNullOrEmpty(injury.Cause) && injury.Cause.StartsWith("咒术", StringComparison.Ordinal)) return; // 术式伤害已按 120 标尺换算
                float raw = injury.Amount;
                float scaled = raw / HpMax * (1f - ResiliencePoints / 100f);
                injury.Amount = scaled;
                long now = Environment.TickCount64;
                if (now - s_lastInjuryLogMs > 600) {
                    s_lastInjuryLogMs = now;
                    Log.Information($"[Jujutsu][Damage] 受到伤害折算：原版伤害={raw:0.000} → 120血标尺 {scaled * HpMax:0.0}点（8点抗性减伤8%） 当前生命={injury.ComponentHealth.Health * HpMax:0.0}/{HpMax:0}");
                }
            } catch { }
        }

        public static void OnFactorsUpdate(ComponentFactors cf, float dt) {
            try {
                if (cf == null || !IsAwakenedAny) return;
                if (cf is not ComponentLevel level || level.m_componentPlayer == null) return;
                if (!IsLocalPlayer(level.m_componentPlayer)) return;
                if (SukunaSystem.IsSukunaAwakened) {
                    AddOrUpdate(level.m_strengthFactors, "SukunaStrength", StrengthMultiplier, "宿傩肉体·力量×4");
                    AddOrUpdate(level.m_speedFactors, "SukunaSpeed", SpeedMultiplier, "宿傩肉体·速度×1.55");
                } else if (SukunaSystem.IsGojoAwakened) {
                    AddOrUpdate(level.m_strengthFactors, "GojoStrength", 3.4f, "五条悟肉体·力量×3.4");
                    AddOrUpdate(level.m_speedFactors, "GojoSpeed", 1.7f, "五条悟肉体·速度×1.7");
                }
            } catch { }
        }

        static void AddOrUpdate(List<ComponentLevel.Factor> list, string name, float value, string desc) {
            if (list == null) return;
            for (int i = 0; i < list.Count; i++) {
                if (list[i] != null && list[i].Name == name) {
                    list[i].Value = value;
                    list[i].Description = desc;
                    return;
                }
            }
            list.Add(new ComponentLevel.Factor {
                Name = name,
                Value = value,
                FactorAdditionType = FactorAdditionType.Multiply,
                Description = desc
            });
        }

        static bool IsLocalPlayer(ComponentPlayer p) {
            if (p == null || p.Project == null) return false;
            ComponentPlayer local = SukunaSystem.GetPlayer(p.Project);
            return local == null || p == local;
        }

        public static bool IsAwakenedPlayerHealth(ComponentHealth h) {
            if (h == null || !IsAwakenedAny) return false;
            ComponentPlayer p = h.m_componentPlayer;
            return p != null && IsLocalPlayer(p);
        }

        static bool IsDigging(ComponentMiner miner) {
            try { return miner != null && (miner.DigCellFace.HasValue || miner.DigProgress > 0.001f || miner.m_digProgress > 0.001f); } catch { return false; }
        }

        public static void OnMinerHit2(ComponentMiner miner, ComponentBody targetBody, Vector3 hitPoint, Vector3 hitDirection, ref Attackment attackment) {
            try {
                if (!IsAwakenedAny) return;
                ComponentPlayer player = miner?.ComponentPlayer;
                if (player == null && miner != null) player = miner.Entity?.FindComponent<ComponentPlayer>();
                if (player == null || !IsLocalPlayer(player)) return;
                if (attackment == null || targetBody == null) return;
                if (targetBody == player.ComponentBody) return;
                if (SukunaSystem.IsGojoAwakened) {
                    if (IsDigging(miner) && !s_testAttackBypassDig) {
                        Log.Information("[Gojo][BlueFist] 检测到正在挖掘方块 → 不触发苍拳（防挖掘误触）");
                        return;
                    }
                    SukunaSystem.GojoBlueFist(player, targetBody, hitPoint, hitDirection, ref attackment);
                    return;
                }
                if (!SukunaSystem.IsSukunaAwakened) return;
                // 记录“本次左键按住期间确实对生物实体进行过近战命中”，用于长按重击判定
                s_leftHadEntityHit = true;
                s_leftLastEntityHitMs = Environment.TickCount64;
                // 不轰飞其他玩家
                try { if (targetBody.Entity?.FindComponent<ComponentPlayer>() != null) return; } catch { }
                float baseImpulse = attackment.ImpulseFactor > 0.01f ? attackment.ImpulseFactor : 2f;
                // 普通左键 = 轻击：伤害缩小、轻微击退（1~2格）、不触发轰飞破块；长按后的重击由 TriggerHeavyAttack 结算
                attackment.ImpulseFactor = baseImpulse * LightImpulseScale;
                attackment.AttackPower *= LightAttackPowerScale;
                attackment.StunTimeSet = MathF.Max(attackment.StunTimeSet ?? 0.2f, 0.22f);
                Vector3 hd = attackment.HitDirection;
                attackment.HitDirection = Vector3.Normalize(new Vector3(hd.X, MathF.Max(hd.Y, 0.08f), hd.Z));
                s_launched[targetBody] = new LaunchTrack {
                    Age = 0f,
                    NextDamageTime = 0f,
                    NextLogTime = 0f,
                    LastCenter = targetBody.Position + new Vector3(0f, MathF.Min(targetBody.BoxSize.Y * 0.5f, 1.0f), 0f),
                    HasLastCenter = true,
                    Heavy = false,
                    StartPos = targetBody.Position,
                    StartSet = true,
                    MaxHorizontalDisp = 0f,
                    TotalBroken = 0,
                    MaxSpeedSeen = 0f
                };
                SukunaSystem.SpawnLightDismantleSlash(hitPoint + hitDirection * 0.12f, hitDirection);
                SukunaSystem.PlayMeleeSound(false);
                Log.Information($"[Sukuna][Melee] 左键轻击：目标={SafeEntityName(targetBody.Entity)} 伤害倍率=×{LightAttackPowerScale:0.00} ImpulseFactor={attackment.ImpulseFactor:0.0}（轻微击退 1~2 格，不大面积破块） 特效=小型【解】十字斩");
            } catch (Exception e) {
                Log.Warning("[Sukuna][Body] OnMinerHit2 处理失败：" + e.Message);
            }
        }

        // 每帧轮询左键：按住超过 HeavyChargeSeconds 记蓄力，松开触发重击。
        // 挖掘方块时（ComponentMiner.DigCellFace 有值 / DigProgress>0）不蓄力、不触发长按【解】；
        // 只有本次按住确实对生物实体近战命中过，松开才会触发重击。
        public static void UpdateMeleeInput(ComponentPlayer player, float dt) {
            try {
                if (player == null) return;
                if (!SukunaSystem.IsSukunaAwakened || SukunaSystem.IsGojoAwakened) {
                    s_leftWasDown = false; s_leftCharged = false; s_leftHoldTime = 0f; s_heavyReleaseWindow = 0f;
                    s_leftHadEntityHit = false; s_leftSawDigging = false;
                    return;
                }
                if (s_heavyReleaseWindow > 0f) s_heavyReleaseWindow = MathF.Max(0f, s_heavyReleaseWindow - dt);
                ComponentGui gui = player.ComponentGui;
                if (gui != null && gui.ModalPanelWidget != null) {
                    s_leftWasDown = false; s_leftCharged = false; s_leftHoldTime = 0f;
                    s_leftHadEntityHit = false; s_leftSawDigging = false;
                    return;
                }
                bool down = false;
                try { down = Mouse.IsMouseButtonDown(MouseButton.Left); } catch { down = false; }

                ComponentMiner miner = null;
                try { miner = player.Entity?.FindComponent<ComponentMiner>(); } catch { }
                bool digging = false;
                try {
                    if (miner != null) {
                        digging = miner.DigCellFace.HasValue || miner.DigProgress > 0.001f || miner.m_digProgress > 0.001f;
                    }
                } catch { digging = false; }

                if (down) {
                    if (!s_leftWasDown) {
                        s_leftWasDown = true; s_leftHoldTime = 0f; s_leftCharged = false; s_leftSawDigging = false;
                        // 同一帧内 OnMinerHit2 可能先于轮询触发，保留这次命中记录
                        if (Environment.TickCount64 - s_leftLastEntityHitMs > 120) s_leftHadEntityHit = false;
                    }
                    if (digging) {
                        // 挖掘中：明确不进入蓄力，已蓄力的也立刻取消
                        bool wasCharged = s_leftCharged;
                        s_leftSawDigging = true;
                        s_leftCharged = false;
                        s_leftHoldTime = 0f;
                        long now = Environment.TickCount64;
                        if (now - s_leftDigCancelLogMs > 1200) {
                            s_leftDigCancelLogMs = now;
                            Log.Information($"[Sukuna][Melee] 检测到正在挖掘方块 DigCellFace={(miner?.DigCellFace.HasValue == true)} DigProgress={(miner != null ? miner.DigProgress : 0f):0.00} → 取消长按【解】蓄力（挖掘不触发重击）{(wasCharged ? "（已取消此前蓄力）" : "")}");
                        }
                    } else {
                        s_leftHoldTime = MathF.Min(s_leftHoldTime + dt, 6f);
                        if (!s_leftCharged && s_leftHoldTime >= HeavyChargeSeconds) {
                            s_leftCharged = true;
                            Log.Information($"[Sukuna][Melee] 左键长按蓄力达成：按住={s_leftHoldTime:0.00}s（阈值={HeavyChargeSeconds:0.00}s）已近战命中实体={s_leftHadEntityHit} → 松开且满足实体命中才触发重击·连续解");
                        }
                    }
                } else if (s_leftWasDown) {
                    bool wasCharged = s_leftCharged;
                    bool hadEntityHit = s_leftHadEntityHit;
                    bool sawDigging = s_leftSawDigging;
                    float held = s_leftHoldTime;
                    s_leftWasDown = false; s_leftCharged = false; s_leftHoldTime = 0f;
                    s_leftHadEntityHit = false; s_leftSawDigging = false;
                    if (wasCharged) {
                        if (sawDigging || digging) {
                            Log.Information($"[Sukuna][Melee] 长按左键释放被忽略：本次按住期间处于挖掘方块状态（DigCellFace/DigProgress），不触发重击【解】。");
                        } else if (!hadEntityHit) {
                            Log.Information($"[Sukuna][Melee] 长按左键释放被忽略：本次按住期间没有对生物实体造成近战命中（对空气/方块长按不触发重击【解】）。");
                        } else {
                            TriggerHeavyAttack(player, held);
                        }
                    }
                }
            } catch { }
        }

        static void TriggerHeavyAttack(ComponentPlayer player, float held) {
            try {
                Project project = player?.Project;
                if (project == null) return;
                Vector3 eye = SukunaSystem.GetView(player, out Vector3 vp, out Vector3 viewDir);
                Vector3 dir = Vector3.Normalize(viewDir);
                Vector3 fflat = new Vector3(dir.X, 0f, dir.Z);
                if (fflat.LengthSquared() < 1e-4f) {
                    fflat = player.ComponentBody.Matrix.Forward; fflat.Y = 0f;
                    if (fflat.LengthSquared() < 1e-4f) fflat = Vector3.UnitZ;
                }
                fflat = Vector3.Normalize(fflat);
                int candidates = 0, hits = 0;
                SubsystemBodies bodies = null;
                try { bodies = project.FindSubsystem<SubsystemBodies>(false); } catch { }
                if (bodies != null) {
                    var targets = new List<ComponentBody>();
                    foreach (ComponentBody body in bodies.Bodies) {
                        if (body == null || body.Entity == null) continue;
                        if (body == player.ComponentBody) continue;
                        try { if (body.Entity.FindComponent<ComponentPlayer>() != null) continue; } catch { }
                        ComponentHealth h = null;
                        try { h = body.Entity.FindComponent<ComponentHealth>(); } catch { }
                        if (h == null || h.Health <= 0f) continue;
                        BoundingBox bb = body.BoundingBox;
                        Vector3 center = body.Position + new Vector3(0f, MathF.Min((bb.Max.Y - bb.Min.Y) * 0.5f, 1.0f), 0f);
                        Vector3 to = center - eye;
                        float dy = to.Y;
                        to.Y = 0f;
                        float dist = to.Length();
                        if (dist < 0.05f || dist > HeavyRange || MathF.Abs(dy) > 3.2f) continue;
                        if (Vector3.Dot(to / dist, fflat) < 0.35f) continue;
                        targets.Add(body);
                    }
                    candidates = targets.Count;
                    for (int i = 0; i < targets.Count; i++) {
                        ComponentBody body = targets[i];
                        if (body == null || body.Entity == null) continue;
                        ComponentHealth h = null;
                        try { h = body.Entity.FindComponent<ComponentHealth>(); } catch { }
                        if (h == null || h.Health <= 0f) continue;
                        float hpBefore = h.Health;
                        try { h.Injure(HeavyDamage, player, true, "宿傩·解·重击"); } catch { }
                        Vector3 to = body.Position - eye; to.Y = 0f;
                        if (to.LengthSquared() < 1e-4f) to = fflat;
                        else to = Vector3.Normalize(to);
                        Vector3 impulseDir = Vector3.Normalize(to + Vector3.UnitY * 0.22f + new Vector3(SukunaSystem.Rnd(-0.04f, 0.04f), 0f, SukunaSystem.Rnd(-0.04f, 0.04f)));
                        try { body.ApplyImpulse(impulseDir * HeavyImpulse); } catch { }
                        s_launched[body] = new LaunchTrack {
                            Age = 0f,
                            NextDamageTime = 0f,
                            NextLogTime = 0f,
                            LastCenter = body.Position + new Vector3(0f, MathF.Min(body.BoxSize.Y * 0.5f, 1.0f), 0f),
                            HasLastCenter = true,
                            Heavy = true,
                            StartPos = body.Position,
                            StartSet = true,
                            MaxHorizontalDisp = 0f,
                            TotalBroken = 0,
                            MaxSpeedSeen = 0f,
                            HeavyDir = new Vector3(impulseDir.X, 0f, impulseDir.Z).LengthSquared() > 1e-4f ? Vector3.Normalize(new Vector3(impulseDir.X, 0f, impulseDir.Z)) : fflat
                        };
                        hits++;
                        Log.Information($"[Sukuna][Melee] 重击命中：目标={SafeEntityName(body.Entity)} 伤害={hpBefore:0.00}→{h.Health:0.00} 击飞冲量={HeavyImpulse:0.0} 方向=({impulseDir.X:0.00},{impulseDir.Y:0.00},{impulseDir.Z:0.00})");
                    }
                }
                s_heavyReleaseWindow = 0.30f;
                SukunaSystem.SpawnHeavyDismantleSlashes(eye, dir);
                SukunaSystem.PlayMeleeSound(true);
                Log.Information($"[Sukuna][Melee] 长按左键重击释放：蓄力={held:0.00}s 正前方锥内目标数={candidates} 命中击飞={hits} 连续【解】斩击=10道/0.35s 击飞冲量={HeavyImpulse:0.0}+持续推力{HeavyDriveSeconds:0.00}s×{HeavyDriveSpeed:0.0}m/s（目标击退>10格，不破坏方块：方块破坏仅限世界斩/网格斩/领域） 朝向=({dir.X:0.00},{dir.Y:0.00},{dir.Z:0.00})");
            } catch (Exception e) {
                Log.Warning("[Sukuna][Melee] 重击释放异常：" + e.Message);
            }
        }

        // 测试热键 F12：不依赖准星，就近选取 8 格内存活非玩家生物，走与真实左键完全相同的 MeleeAttackment + OnMinerHit2 + AttackBody 链路，便于实测轻击击退距离。
        public static void TestLightAttack(ComponentPlayer player) {
            try {
                if (player == null || player.Project == null) return;
                SubsystemBodies bodies = player.Project.FindSubsystem<SubsystemBodies>(false);
                ComponentBody best = null; float bestD = 64f;
                if (bodies != null) {
                    foreach (ComponentBody b in bodies.Bodies) {
                        if (b == null || b.Entity == null || b == player.ComponentBody) continue;
                        try { if (b.Entity.FindComponent<ComponentPlayer>() != null) continue; } catch { }
                        ComponentHealth hh = null; try { hh = b.Entity.FindComponent<ComponentHealth>(); } catch { }
                        if (hh == null || hh.Health <= 0f) continue;
                        float d = Vector3.Distance(b.Position, player.ComponentBody.Position);
                        if (d < bestD) { bestD = d; best = b; }
                    }
                }
                if (best == null) { Log.Information("[Sukuna][Melee][Test] F12 轻击测试：附近 8 格内没有存活非玩家生物"); return; }
                Vector3 eye = SukunaSystem.GetView(player, out Vector3 vp, out Vector3 vd);
                Vector3 center = best.Position + new Vector3(0f, MathF.Min(best.BoxSize.Y * 0.5f, 1.0f), 0f);
                Vector3 hd = Vector3.Normalize(center - eye);
                ComponentMiner miner = player.Entity.FindComponent<ComponentMiner>();
                ComponentBody tb = best;
                Attackment atk = new MeleeAttackment(tb, player.Entity, center, hd, 1.2f);
                Log.Information($"[Sukuna][Melee][Test] F12 模拟真实左键命中：目标={SafeEntityName(tb.Entity)} 距离={bestD:0.0} 初始ImpulseFactor={atk.ImpulseFactor:0.0}");
                s_testAttackBypassDig = true;
                try { OnMinerHit2(miner, tb, center, hd, ref atk); ComponentMiner.AttackBody(atk); }
                finally { s_testAttackBypassDig = false; }
            } catch (Exception e) { Log.Warning("[Sukuna][Melee][Test] F12 异常：" + e.Message); }
        }

        public static string SafeEntityName(Entity e) {
            try {
                if (e == null) return "null";
                ComponentCreature c = e.FindComponent<ComponentCreature>();
                if (c != null && !string.IsNullOrEmpty(c.DisplayName)) return c.DisplayName;
            } catch { }
            return "Entity";
        }

        public static void OnDomainEnded() {
            // 新规则：仅在领域展开或领域对抗熔断期间停止反转术式；普通领域收束后立即恢复，不再附加 4 秒冷却
            RctCooldownTimer = 0f;
            Log.Information("[Jujutsu][RCT] 领域收束：若非领域对抗熔断，反转术式立即恢复（仅在领域展开或30秒超级熔断期间停止回血/净化）");
        }

        public static void LogSnapshot(ComponentPlayer player, string tag) {
            try {
                if (player == null) return;
                ComponentLevel level = player.ComponentLevel ?? player.Entity.FindComponent<ComponentLevel>();
                ComponentHealth h = player.Entity.FindComponent<ComponentHealth>();
                float hpPts = (h != null ? h.Health : 0f) * HpMax;
                Log.Information($"[Jujutsu][Body] {tag}：总血量={HpMax:0}点（当前 {hpPts:0.0}/{HpMax:0}，Health归一化={(h != null ? h.Health : 0f):0.000}） 抗性={ResiliencePoints:0}点 AttackResilience={(h != null ? h.AttackResilience : 0f):0.0} 反转术式=+{RctHealPointsPerSecond:0}点/秒 StrengthFactor={level?.StrengthFactor ?? 1f:0.00} SpeedFactor={level?.SpeedFactor ?? 1f:0.00} HealFactor={(h?.HealFactor ?? 0f):0.00} 自然再生={(h != null && h.m_regenerateLifeEnabled ? "开" : "关（RCT接管）")}");
            } catch { }
        }

        public static void OnAwakened(ComponentPlayer player) {
            s_wasAwakened = true;
            s_wasDomain = false;
            s_awaitFactorLog = false;
            RctCooldownTimer = 0f;
            s_lastHealLogHealth = -1f;
            s_lastHealLogTime = 0f;
            ApplyIndependentFields(player);
            try {
                ComponentHealth h = player?.Entity?.FindComponent<ComponentHealth>();
                if (h != null) h.Health = 1f; // 觉醒满血 = 120 点
            } catch { }
            Log.Information("[Jujutsu][Body] 觉醒触发：120点总血量 / 8点抗性 / 全天候反转术式 +10点每秒（领域展开或领域对抗超级熔断期间停止回血与净化）");
            LogSnapshot(player, "觉醒后实际生效");
        }

        public static void Update(ComponentPlayer player, float dt) {
            try {
                if (player == null) return;
                bool awake = IsAwakenedAny;
                if (!awake) {
                    if (s_wasAwakened) {
                        RestoreAllBaselines();
                        s_wasAwakened = false;
                        s_wasDomain = false;
                        RctCooldownTimer = 0f;
                        Log.Information("[Jujutsu][Body] 未觉醒/已洗白：已恢复原版角色属性，不注入宿傩/五条悟倍率与 120 血抗性");
                    }
                    return;
                }
                if (!s_wasAwakened) {
                    s_wasAwakened = true;
                    RctCooldownTimer = 0f;
                    ApplyIndependentFields(player);
                    Log.Information("[Jujutsu][Body] 读档/运行态检测到觉醒身份：注入 120血/8抗性 并恢复反转术式");
                    SukunaSystem.LogJujutsuAttributes(player, "读档后");
                }
                ApplyIndependentFields(player);
                bool locked = SukunaSystem.IsRctLocked;
                if (locked) {
                    if (!s_wasDomain) {
                        s_wasDomain = true;
                        s_brokenLogTimer = 0f;
                        Log.Information($"[Jujutsu][RCT] 反转术式熔断：{SukunaSystem.RctLockReason} —— 禁止自动回血、禁止清除负面状态");
                    }
                    s_rctLogTimer = 0f;
                    s_lastHealLogHealth = -1f;
                    // 熔断期每秒打印实际 Health/状态，证明未回血、未清负面
                    s_brokenLogTimer -= dt;
                    if (s_brokenLogTimer <= 0f) {
                        s_brokenLogTimer = 1.0f;
                        ComponentHealth bh = null;
                        try { bh = player.Entity.FindComponent<ComponentHealth>(); } catch { }
                        bool sickOn = player.ComponentSickness != null && player.ComponentSickness.IsSick;
                        bool fluOn = player.ComponentFlu != null && player.ComponentFlu.HasFlu;
                        ComponentOnFire fire = null;
                        try { fire = player.Entity.FindComponent<ComponentOnFire>(); } catch { }
                        Log.Information($"[Jujutsu][RCT] 熔断中（{SukunaSystem.RctLockReason}）：生命={(bh != null ? bh.Health * HpMax : 0f):0.0}/{HpMax:0} 不回血 不清状态；sick={sickOn} flu={fluOn} fire={(fire != null && fire.IsOnFire)}");
                    }
                    return;
                } else if (s_wasDomain) {
                    s_wasDomain = false;
                    Log.Information("[Jujutsu][RCT] 反转术式恢复：每秒 +10 点血量并持续净化负面状态");
                    s_rctLogTimer = 0f;
                    s_lastHealLogHealth = -1f;
                }
                DoHeal(player, dt);
                DoCleanse(player, dt);
                SpawnMotes(player, dt);
            } catch (Exception e) {
                if (Time.FrameIndex % 300 == 0) Log.Warning("[Jujutsu][Body] Update 异常：" + e.Message);
            }
        }

        static void DoHeal(ComponentPlayer player, float dt) {
            ComponentHealth h = null;
            try { h = player.Entity.FindComponent<ComponentHealth>(); } catch { }
            if (h == null || h.Health <= 0f) return;
            float hf = MathF.Max(0.01f, h.HealFactor);
            if (h.Health < 0.9995f) {
                // 目标实际恢复 10 点/秒（=10/120 归一化），Heal() 内部乘 HealFactor，这里除回去精准控制
                h.Heal((RctHealPointsPerSecond / HpMax) * dt / hf);
            }
            s_rctLogTimer -= dt;
            if (s_rctLogTimer <= 0f) {
                s_rctLogTimer = 1.0f;
                if (h.Health < 0.999f) {
                    float now = (float)Time.RealTime;
                    float curPts = h.Health * HpMax;
                    if (s_lastHealLogHealth < 0f || s_lastHealLogTime <= 0f) {
                        s_lastHealLogHealth = h.Health;
                        s_lastHealLogTime = now;
                        Log.Information($"[Jujutsu][RCT] 自动治愈中：当前生命={curPts:0.0}/{HpMax:0}（目标 +{RctHealPointsPerSecond:0}点/秒）");
                    } else {
                        float elapsed = now - s_lastHealLogTime;
                        if (elapsed >= 0.25f) {
                            float ratePts = (h.Health - s_lastHealLogHealth) * HpMax / elapsed;
                            Log.Information($"[Jujutsu][RCT] 自动治愈中：生命 {s_lastHealLogHealth * HpMax:0.0}→{curPts:0.0}（{elapsed:0.0}s 内实际 +{ratePts:0.0}点/秒，目标 +{RctHealPointsPerSecond:0}点/秒）");
                            s_lastHealLogHealth = h.Health;
                            s_lastHealLogTime = now;
                        }
                    }
                } else {
                    if (s_lastHealLogHealth >= 0f && s_lastHealLogHealth < 0.995f) {
                        Log.Information("[Jujutsu][RCT] 已恢复至满血：120/120");
                    }
                    s_lastHealLogHealth = -1f;
                    s_lastHealLogTime = 0f;
                }
            }
        }

        static void DoCleanse(ComponentPlayer player, float dt) {
            s_cleanseTimer -= dt;
            if (s_cleanseTimer > 0f) return;
            s_cleanseTimer = 0.2f;
            var cleared = new List<string>();
            try {
                ComponentSickness sick = player.ComponentSickness;
                if (sick != null && (sick.m_sicknessDuration > 0f || sick.m_greenoutDuration > 0f)) {
                    sick.m_sicknessDuration = 0f;
                    sick.m_greenoutDuration = 0f;
                    sick.m_greenoutFactor = 0f;
                    cleared.Add("生病");
                }
                ComponentFlu flu = player.ComponentFlu;
                if (flu != null && (flu.m_fluDuration > 0f || flu.m_fluOnset > 0f || flu.m_coughDuration > 0f || flu.m_sneezeDuration > 0f || flu.m_blackoutDuration > 0f)) {
                    flu.m_fluDuration = 0f;
                    flu.m_fluOnset = 0f;
                    flu.m_coughDuration = 0f;
                    flu.m_sneezeDuration = 0f;
                    flu.m_blackoutDuration = 0f;
                    flu.m_blackoutFactor = 0f;
                    cleared.Add("流感");
                }
                ComponentOnFire fire = null;
                try { fire = player.Entity.FindComponent<ComponentOnFire>(); } catch { }
                if (fire != null && fire.IsOnFire) {
                    fire.Extinguish();
                    cleared.Add("着火");
                }
                ComponentVitalStats vital = player.ComponentVitalStats;
                if (vital != null) {
                    if (vital.Food < 0.55f) { vital.Food = 0.7f; cleared.Add("饥饿"); }
                    if (vital.Stamina < 0.55f) vital.Stamina = 0.75f;
                    if (vital.Wetness > 0.05f) vital.Wetness = 0f;
                    if (vital.Temperature < 12f) { vital.Temperature = 15f; cleared.Add("低温"); }
                    else if (vital.Temperature > 18f) { vital.Temperature = 15f; cleared.Add("高温"); }
                    if (vital.Sleep < 0.35f) vital.Sleep = 0.55f;
                }
                ComponentScreenOverlays ov = player.ComponentScreenOverlays;
                if (ov != null) {
                    if (ov.GreenoutFactor > 0f) ov.GreenoutFactor = 0f;
                    if (ov.BlackoutFactor > 0f && player.ComponentSleep != null && !player.ComponentSleep.IsSleeping) ov.BlackoutFactor = 0f;
                }
            } catch { }
            if (cleared.Count > 0) {
                string report = string.Join("/", cleared);
                if (report != s_lastCleanseReport) {
                    s_lastCleanseReport = report;
                    Log.Information($"[Sukuna][RCT] 已清除负面状态：{report}");
                }
            } else {
                s_lastCleanseReport = "";
            }
        }

        static void SpawnMotes(ComponentPlayer player, float dt) {
            s_moteTimer -= dt;
            if (s_moteTimer > 0f) return;
            s_moteTimer = 0.11f;
            SukunaFxSystem fx = SukunaSystem.Fx;
            if (fx == null) return;
            try {
                Vector3 basePos = player.ComponentBody.Position;
                for (int i = 0; i < 2; i++) {
                    float ang = SukunaSystem.Rnd(0f, MathF.PI * 2f);
                    float rad = SukunaSystem.Rnd(0.35f, 0.95f);
                    Vector3 p = basePos + new Vector3(MathF.Cos(ang) * rad, SukunaSystem.Rnd(0.15f, 1.75f), MathF.Sin(ang) * rad);
                    Vector3 vel = new Vector3(SukunaSystem.Rnd(-0.1f, 0.1f), SukunaSystem.Rnd(0.22f, 0.55f), SukunaSystem.Rnd(-0.1f, 0.1f));
                    Color col = i == 0 ? new Color(255, 246, 230, 76) : new Color(235, 244, 255, 66);
                    fx.AddMote(p, vel, SukunaSystem.Rnd(0.028f, 0.05f), SukunaSystem.Rnd(0.95f, 1.55f), col);
                }
            } catch { }
        }

        public static void UpdateLaunched(Project project, float dt) {
            if (s_launched.Count == 0 || project == null) return;
            SubsystemTerrain terrain = null;
            try { terrain = project.FindSubsystem<SubsystemTerrain>(false); } catch { }
            List<ComponentBody> remove = null;
            foreach (KeyValuePair<ComponentBody, LaunchTrack> kv in s_launched) {
                ComponentBody body = kv.Key;
                LaunchTrack tr = kv.Value;
                bool dead = false;
                try {
                    if (body == null || body.Entity == null) dead = true;
                } catch { dead = true; }
                if (dead) { (remove ??= new List<ComponentBody>()).Add(body); continue; }
                tr.Age += dt;
                Vector3 pos = body.Position;
                Vector3 vel = body.Velocity;
                float speed = vel.Length();
                if (speed > tr.MaxSpeedSeen) tr.MaxSpeedSeen = speed;
                if (!tr.StartSet) { tr.StartPos = pos; tr.StartSet = true; }
                float hdisp = new Vector2(pos.X - tr.StartPos.X, pos.Z - tr.StartPos.Z).Length();
                if (hdisp > tr.MaxHorizontalDisp) tr.MaxHorizontalDisp = hdisp;
                Vector3 center = pos + new Vector3(0f, MathF.Min(body.BoxSize.Y * 0.5f, 1.0f), 0f);
                // 重击前 0.95s 持续施加水平高速推力（击飞穿墙），推力结束后再按速度衰减结束
                if (tr.Heavy && tr.Age < HeavyDriveSeconds && tr.HeavyDir.LengthSquared() > 0.1f) {
                    try {
                        body.Velocity = new Vector3(tr.HeavyDir.X * HeavyDriveSpeed, MathF.Max(vel.Y, 2.2f), tr.HeavyDir.Z * HeavyDriveSpeed);
                        vel = body.Velocity; speed = vel.Length();
                        if (speed > tr.MaxSpeedSeen) tr.MaxSpeedSeen = speed;
                    } catch { }
                }
                bool trackEnd = tr.Heavy
                    ? (tr.Age > 6.5f || (tr.Age > HeavyDriveSeconds + 0.15f && speed < 2.2f))
                    : (tr.Age > 2.2f || (tr.Age > 0.20f && speed < 0.9f));
                if (trackEnd) {
                    if (tr.Heavy) {
                        if (tr.TotalBroken > 0 || tr.MaxSpeedSeen > 8f) {
                            Log.Information($"[Sukuna][Body] 重击击飞结束：目标={SafeEntityName(body.Entity)} 水平击退距离={tr.MaxHorizontalDisp:0.00}格（要求>10格） 峰值速度={tr.MaxSpeedSeen:0.0}m/s 撞碎方块={tr.TotalBroken}");
                        }
                    } else {
                        Log.Information($"[Sukuna][Body] 轻击击退结束：目标={SafeEntityName(body.Entity)} 水平击退距离={tr.MaxHorizontalDisp:0.00}格（要求1~2格） 峰值速度={tr.MaxSpeedSeen:0.0}m/s 撞碎方块={tr.TotalBroken}（轻击不破块）");
                    }
                    (remove ??= new List<ComponentBody>()).Add(body);
                    continue;
                }
                // 方块破坏开关：普通近战重击不再破坏任何方块（即使开关开启，也只允许世界斩/网格斩/领域破块），保留击飞与生物伤害。
                if (tr.Heavy && tr.TotalBroken == 0 && tr.MaxSpeedSeen > 8f && tr.NextLogTime <= 0f) {
                    tr.NextLogTime = 0.25f;
                    Log.Information($"[Sukuna][Body] 重击飞行中：目标={SafeEntityName(body.Entity)} 当前速度={speed:0.0}m/s 水平位移={hdisp:0.00}格 撞碎方块=0（近战重击不破坏方块；仅世界斩/网格斩/领域允许破块）");
                }
                tr.LastCenter = center;
                tr.HasLastCenter = true;
            }
            if (remove != null) {
                for (int i = 0; i < remove.Count; i++) s_launched.Remove(remove[i]);
            }
        }

        static bool BreakImpactCell(SubsystemTerrain terrain, int x, int y, int z) {
            try {
                int value = terrain.Terrain.GetCellValue(x, y, z);
                int content = Terrain.ExtractContents(value);
                if (content <= 0 || content >= BlocksManager.Blocks.Length) return false;
                Block b = BlocksManager.Blocks[content];
                if (b == null) return false;
                if (b is BedrockBlock || b is FluidBlock || b is MagmaBlock) return false;
                // 不破坏床/箱子等交互方块与基岩
                string tn = b.GetType().Name;
                if (tn.Contains("Chest") || tn.Contains("Furnace") || tn.Contains("Crafting") || tn.Contains("Door") || tn.Contains("Trap")) return false;
                if (!b.IsCollidable_(value)) return false;
                float dig = b.GetDigResilience(value);
                if (float.IsNaN(dig) || dig > 35f) return false;
                terrain.ChangeCell(x, y, z, 0);
                return true;
            } catch { return false; }
        }

        public static void TestRctDamage(ComponentPlayer player, bool withFire = false) {
            try {
                if (player == null) return;
                s_lastHealLogHealth = -1f;
                s_lastHealLogTime = 0f;
                s_rctLogTimer = 0f;
                s_brokenLogTimer = 0f;
                ComponentHealth h = player.Entity.FindComponent<ComponentHealth>();
                if (h != null) {
                    h.Health = 0.28f;
                    try { player.ComponentGui.HealthBarWidget.Value = h.Health; } catch { }
                }
                ComponentSickness sick = player.ComponentSickness;
                if (sick != null) { sick.m_sicknessDuration = 300f; sick.m_greenoutDuration = 4f; sick.m_greenoutFactor = 0.8f; }
                ComponentFlu flu = player.ComponentFlu;
                if (flu != null) { flu.m_fluDuration = 300f; flu.m_fluOnset = 0f; flu.m_coughDuration = 3f; }
                if (withFire) {
                    ComponentOnFire fire = null;
                    try { fire = player.Entity.FindComponent<ComponentOnFire>(); } catch { }
                    if (fire != null) fire.SetOnFire(null, 20f);
                }
                ComponentVitalStats vital = player.ComponentVitalStats;
                if (vital != null) { vital.Food = 0.02f; vital.Temperature = 2f; vital.Wetness = 0.9f; vital.Sleep = 0.05f; }
                Log.Information($"[Sukuna][Test] {(withFire ? "F9" : "F7")} 测试：Health=0.28，施加生病/流感/{(withFire ? "着火/" : "")}饥饿/低温/潮湿；domainActive={SukunaSystem.IsDomainActive} rctCooldown={RctCooldownTimer:0.0} rctActive={IsRctActive}");
            } catch (Exception e) { Log.Warning("[Sukuna][Test] F7/F9 失败：" + e.Message); }
        }

        public static void BuildKnockbackTest(ComponentPlayer player) {
            try {
                if (player == null) return;
                Project project = player.Project;
                SubsystemTerrain terrain = project.FindSubsystem<SubsystemTerrain>(true);
                Vector3 pos = player.ComponentBody.Position;
                Vector3 dir = Vector3.Zero;
                try { dir = player.GameWidget.ActiveCamera.ViewDirection; } catch { }
                Vector3 f = new Vector3(dir.X, 0f, dir.Z);
                if (f.LengthSquared() < 0.01f) f = new Vector3(0f, 0f, -1f);
                f = Vector3.Normalize(f);
                // 取最接近的卡迪轴构造整齐石墙
                Vector3 fAxis = MathF.Abs(f.X) >= MathF.Abs(f.Z) ? new Vector3(MathF.Sign(f.X), 0f, 0f) : new Vector3(0f, 0f, MathF.Sign(f.Z));
                if (fAxis.LengthSquared() < 0.5f) fAxis = Vector3.UnitZ;
                Vector3 rAxis = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, fAxis));
                int granite = BlocksManager.GetBlockIndex(typeof(GraniteBlock), true);
                int val = Terrain.MakeBlockValue(granite, 0, 0);
                int gy = (int)MathF.Floor(pos.Y);
                Vector3 wallCenter = pos + f * 6.5f;
                int blocks = 0;
                for (int t = 0; t < 2; t++) {
                    for (int u = -4; u <= 4; u++) {
                        for (int v = 0; v <= 6; v++) {
                            Vector3 p = wallCenter + fAxis * t + rAxis * u;
                            int x = (int)MathF.Floor(p.X), z = (int)MathF.Floor(p.Z);
                            terrain.ChangeCell(x, gy + v, z, val);
                            blocks++;
                        }
                    }
                }
                // 清除玩家与墙之间通道上空的障碍，避免影响飞行
                for (int d = 1; d <= 4; d++) {
                    for (int u = -2; u <= 2; u++) {
                        for (int v = 0; v <= 4; v++) {
                            Vector3 p = pos + fAxis * d + rAxis * u;
                            int x = (int)MathF.Floor(p.X), z = (int)MathF.Floor(p.Z);
                            if (terrain.Terrain.GetCellValue(x, gy + v, z) != 0) terrain.ChangeCell(x, gy + v, z, 0);
                        }
                    }
                }
                // 确保玩家与墙之间有落脚地
                for (int d = 1; d <= 5; d++) {
                    for (int u = -3; u <= 3; u++) {
                        Vector3 p = pos + fAxis * d + rAxis * u;
                        terrain.ChangeCell((int)MathF.Floor(p.X), gy - 1, (int)MathF.Floor(p.Z), val);
                    }
                }
                Entity bear = DatabaseManager.CreateEntity(project, "Bear", true);
                ComponentBody bb = bear.FindComponent<ComponentBody>(true);
                bb.Position = pos + f * 2.4f + new Vector3(0f, 0.1f, 0f);
                try { bb.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(-f.X, -f.Z)); } catch { }
                project.AddEntity(bear);
                Log.Information($"[Sukuna][Test] F8 轰飞测试场：Bear 已生成于玩家前方 2.4 格，石墙 9×7×2（{blocks} 块）位于前方 6.5 格，朝墙左键出拳验证轰飞撞碎。");
            } catch (Exception e) {
                Log.Warning("[Sukuna][Test] F8 失败：" + e.Message);
            }
        }
    }
}