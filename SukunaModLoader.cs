using System;
using GameEntitySystem;
using Engine;
using HarmonyLib;
using Engine.Input;
using System.Reflection;

namespace Game {
    /// <summary>宿傩独立模组入口（PackageName=scsukuna）：不引用任何 SteveModelMod 程序集，可选通过 AppDomain 反射调用 WineFoxAnimator.TriggerSkillPose。</summary>
    public class SukunaModLoader : ModLoader {
        public const string PackageName = "scsukuna";

        public override void __ModInitialize() {
            ModsManager.RegisterHook("OnProjectLoaded", this);
            ModsManager.RegisterHook("OnProjectDisposed", this);
            ModsManager.RegisterHook("SubsystemUpdate", this);
            ModsManager.RegisterHook("GuiUpdate", this);
            ModsManager.RegisterHook("OnFactorsUpdate", this);
            ModsManager.RegisterHook("OnPlayerSpawned", this);
            ModsManager.RegisterHook("OnMinerHit2", this);
            ModsManager.RegisterHook("CalculateFallDamage", this);
            ModsManager.RegisterHook("OnTerrainContentsGenerated", this);
            ModsManager.RegisterHook("CalculateCreatureInjuryAmount", this);
            SukunaBody.InitInjuryHook();
            SukunaConfig.Load();
            try { if (!Engine.Audio.Mixer.m_isInitialized) SettingsManager.SoundsVolume = 0f; } catch { }
            AudioErrorGuard.Init();
            CameraKeyGuard.Init();
            UseKeyGuard.Init();
            VoidAiGuard.Init();
            Log.Information($"[SukunaMod] 独立模组已初始化：Switch={SukunaConfig.SwitchName}, Cast={SukunaConfig.CastName}, Domain={SukunaConfig.DomainName}");
        }

        public override void OnProjectLoaded(Project project) {
            SukunaConfig.Load();
            SukunaSystem.OnProjectLoaded(project);
        }

        public override void SubsystemUpdate(SubsystemUpdate subsystemUpdate, float dt) {
            if (GameManager.Project == null) return;
            SukunaSystem.SubsystemUpdate(subsystemUpdate, dt);
        }

        public override void GuiUpdate(ComponentGui componentGui) {
            AudioErrorGuard.ClearTitleSuffix();
            SukunaSystem.GuiUpdate(componentGui);
        }

        public override void OnProjectDisposed() {
            SukunaSystem.OnProjectDisposed();
        }

        public override void OnFactorsUpdate(ComponentFactors componentFactors, float dt) {
            SukunaBody.OnFactorsUpdate(componentFactors, dt);
        }

        public override bool OnPlayerSpawned(PlayerData.SpawnMode spawnMode, ComponentPlayer componentPlayer, Vector3 position) {
            SukunaSystem.OnPlayerSpawned(componentPlayer, position);
            return false;
        }

        public override void OnMinerHit2(ComponentMiner componentMiner, ComponentBody componentBody, Vector3 hitPoint, Vector3 hitDirection, ref int durabilityReduction, ref Attackment attackment) {
            SukunaBody.OnMinerHit2(componentMiner, componentBody, hitPoint, hitDirection, ref attackment);
        }

        public override void CalculateFallDamage(ComponentHealth componentHealth, ref float damage) {
            if (damage > 0f && SukunaBody.IsAwakenedPlayerHealth(componentHealth)) {
                damage = 0f;
            }
        }

        public override void OnTerrainContentsGenerated(TerrainChunk chunk) {
            SukunaSystem.OnTerrainChunkGenerated(chunk);
        }

        public override void CalculateCreatureInjuryAmount(Injury injury) {
            SukunaBody.ModifyInjuryAmount(injury);
        }

        public override void OnModSettingChanged(string[] idPath, object value) {
            if (idPath == null || idPath.Length < 2) return;
            if (idPath[0] == SukunaConfig.GroupId) {
                SukunaConfig.OnSettingChanged(idPath, value);
                Log.Information($"[Sukuna] 键位设置界面更新：{idPath[idPath.Length - 1]}={value}");
            }
            else if (idPath[0] == SukunaConfig.DestructionGroupId) {
                SukunaConfig.OnSettingChanged(idPath, value);
                Log.Information($"[Sukuna] 方块破坏设置界面更新：{idPath[idPath.Length - 1]}={value}");
            }
        }
    }

    /// <summary>
    /// 原版默认把 V 绑定为 SwitchCameraMode；而宿傩领域展开默认也是 V。
    /// 当玩家已觉醒且按下当前绑定的领域键（默认 V）时，拦截原版相机切换，保证按 V 只做领域展开、不会莫名跳到第三人称。
    /// 玩家把领域改到其他键后，V 恢复原版切换视角功能；相机按钮点击不受影响。
    /// </summary>
    public static class CameraKeyGuard {
        static bool s_installed;
        public static void Init() {
            if (s_installed) return;
            s_installed = true;
            try {
                Harmony harmony = new("sc.sukuna.camerakey");
                MethodInfo prefix = typeof(CameraKeyGuard).GetMethod(nameof(SkipCameraChange), BindingFlags.Static | BindingFlags.NonPublic);
                MethodInfo target = typeof(SurvivalCraftModLoader).GetMethod("OnCameraChange", BindingFlags.Instance | BindingFlags.Public);
                if (target != null && prefix != null) {
                    harmony.Patch(target, prefix: new HarmonyMethod(prefix));
                    Log.Information("[SukunaMod] 已挂接领域键与 V 视角切换冲突保护。");
                }
            } catch (Exception e) { Log.Warning("[SukunaMod] CameraKeyGuard failed: " + e.Message); }
        }
        static bool SkipCameraChange() {
            try {
                if ((SukunaSystem.IsSukunaAwakened || SukunaSystem.IsGojoAwakened) && SukunaConfig.KeyDomain == Key.V && Keyboard.IsKeyDownOnce(SukunaConfig.KeyDomain)) return false;
            } catch { }
            return true;
        }
    }

    /// <summary>
    /// 手持宿傩之指时拦截 ComponentMiner 的 Use / Interact 使用入口，直接执行吞噬并吞掉原版放置/交互，
    /// 完全绕过原版饱食度与生存/创造模式限制（桌面右键、使用键、移动端交互键统一生效）。
    /// </summary>
    public static class UseKeyGuard {
        static bool s_installed;
        public static void Init() {
            if (s_installed) return;
            s_installed = true;
            try {
                Harmony harmony = new("sc.sukuna.usekey");
                MethodInfo usePrefix = typeof(UseKeyGuard).GetMethod(nameof(UsePrefix), BindingFlags.Static | BindingFlags.NonPublic);
                MethodInfo interactPrefix = typeof(UseKeyGuard).GetMethod(nameof(InteractPrefix), BindingFlags.Static | BindingFlags.NonPublic);
                MethodInfo useTarget = typeof(ComponentMiner).GetMethod("Use", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(Ray3) }, null);
                MethodInfo itTarget = typeof(ComponentMiner).GetMethod("Interact", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(TerrainRaycastResult) }, null);
                MethodInfo imTarget = typeof(ComponentMiner).GetMethod("Interact", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(MovingBlocksRaycastResult) }, null);
                if (useTarget != null && usePrefix != null) harmony.Patch(useTarget, prefix: new HarmonyMethod(usePrefix));
                if (itTarget != null && interactPrefix != null) harmony.Patch(itTarget, prefix: new HarmonyMethod(interactPrefix));
                if (imTarget != null && interactPrefix != null) harmony.Patch(imTarget, prefix: new HarmonyMethod(interactPrefix));
                Log.Information($"[SukunaMod] 右键/使用键无条件吞噬拦截已挂接（Use={useTarget != null}, Interact={itTarget != null}, MovingInteract={imTarget != null}）。");
            } catch (Exception e) { Log.Warning("[SukunaMod] UseKeyGuard failed: " + e.Message); }
        }
        static bool UsePrefix(ComponentMiner __instance, ref bool __result) {
            try {
                if (SukunaSystem.EatFingerViaUse(__instance)) { __result = true; return false; }
            } catch { }
            return true;
        }
        static bool InteractPrefix(ComponentMiner __instance, ref bool __result) {
            try {
                if (SukunaSystem.EatFingerViaUse(__instance)) { __result = true; return false; }
            } catch { }
            return true;
        }
    }
}
