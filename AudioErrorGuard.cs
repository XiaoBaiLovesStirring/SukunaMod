using System;
using System.Reflection;
using Engine;
using Engine.Audio;
using HarmonyLib;

namespace Game {
    /// <summary>
    /// 无音频设备（无头/远程桌面没有声卡）时，引擎 Mixer 初始化失败会让后续 Sound 构造/播放不断调用原生 OpenAL
    /// 并触发 "OPENAL ERROR: IllegalCommand"，Log.Error 还会把它写进窗口标题栏。
    /// 这里仅在 Mixer 未初始化时截断 CheckALError 系列检查，有声卡环境完全不介入、音效正常播放。
    /// </summary>
    public static class AudioErrorGuard {
        static bool s_installed;

        public static void Init() {
            if (!s_installed) {
                s_installed = true;
                try {
                    if (!Mixer.m_isInitialized) {
                        Harmony harmony = new("sc.audio.guard." + typeof(AudioErrorGuard).Assembly.GetName().Name);
                        MethodInfo prefix = typeof(AudioErrorGuard).GetMethod(nameof(SkipWhenMixerDown), BindingFlags.Static | BindingFlags.NonPublic);
                        MethodInfo m1 = typeof(Mixer).GetMethod("CheckALError", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                        MethodInfo m2 = typeof(Mixer).GetMethod("CheckALErrorFull", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                        if (m1 != null && prefix != null) harmony.Patch(m1, prefix: new HarmonyMethod(prefix));
                        if (m2 != null && prefix != null) harmony.Patch(m2, prefix: new HarmonyMethod(prefix));
                        Log.Information("[AudioGuard] 未检测到可用音频设备：已静默 OpenAL 错误检查，音效不播放但不再刷 OPENAL ERROR。");
                    }
                }
                catch (Exception e) {
                    Log.Warning("[AudioGuard] install failed: " + e.Message);
                }
            }
            ClearTitleSuffix();
        }

        // 返回 false 跳过原方法；Mixer 正常初始化时返回 true 执行原检查。
        static bool SkipWhenMixerDown() => Mixer.m_isInitialized;

        public static void ClearTitleSuffix() {
            try {
                string suffix = Window.TitleSuffix;
                bool noDevice = !Mixer.m_isInitialized;
                if (noDevice && !string.IsNullOrEmpty(suffix)) {
                    Window.TitleSuffix = string.Empty;
                }
                else if (!string.IsNullOrEmpty(suffix) && suffix.IndexOf("OPENAL", StringComparison.OrdinalIgnoreCase) >= 0) {
                    Window.TitleSuffix = string.Empty;
                }
            }
            catch { }
        }
    }
}