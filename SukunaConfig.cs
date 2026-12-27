using System;
using System.IO;
using System.Linq;
using Engine;
using Engine.Input;

namespace Game {
    /// <summary>宿傩模组独立按键配置：读取 modinfo Settings，同步本地 YSm/sukuna_keys.txt，持久化重启有效。</summary>
    public static class SukunaConfig {
        public const string PackageName = "scsukuna";
        public const string GroupId = "SukunaKeyGroup";
        public const string DestructionGroupId = "SukunaDestructionGroup";
        public const string DestructionSettingId = "AllowBlockDestruction";
        public static bool AllowTechniqueBlockDestruction = true;
        /// <summary>统一破坏权限：开关开启=全部技能可破块；开关关闭=仅大技能与领域可破块（majorSkill=true）。</summary>
        public static bool IsBlockDestructionAllowed(bool majorSkill) => majorSkill || AllowTechniqueBlockDestruction;
        public static Key KeySwitch = Key.C;
        public static Key KeyCast = Key.B;
        public static Key KeyDomain = Key.V;
        public static readonly Key[] AllowedKeys = {
            Key.C, Key.B, Key.V, Key.G, Key.H, Key.J, Key.K, Key.L, Key.N, Key.M, Key.R, Key.T, Key.U, Key.X, Key.Y, Key.Z, Key.F, Key.P
        };
        static string FilePath => Path.Combine("YSm", "sukuna_keys.txt");

        public static string SwitchName => KeyName(KeySwitch);
        public static string CastName => KeyName(KeyCast);
        public static string DomainName => KeyName(KeyDomain);

        public static string KeyName(Key key) {
            string s = key.ToString();
            if (s.StartsWith("Number")) return s.Substring(6);
            return s.ToUpperInvariant();
        }

        public static string NameOf(Key k) => KeyName(k);

        public static bool TryParse(string s, out Key key) {
            key = Key.A;
            if (string.IsNullOrWhiteSpace(s)) return false;
            s = s.Trim().ToUpperInvariant();
            foreach (Key k in AllowedKeys) {
                if (KeyName(k) == s) { key = k; return true; }
            }
            if (Enum.TryParse(s, true, out key)) return true;
            return false;
        }

        public static bool IsUsedByOther(string keyName, string myItemId) {
            string a = KeyName(KeySwitch), b = KeyName(KeyCast), c = KeyName(KeyDomain);
            if (myItemId != "KeySwitch" && a == keyName) return true;
            if (myItemId != "KeyCast" && b == keyName) return true;
            if (myItemId != "KeyDomain" && c == keyName) return true;
            return false;
        }

        public static void Load() {
            // 以模组设置界面（ModSettings）为准，并同步写入本地 YSm/sukuna_keys.txt，保证 UI 与键位检测一致
            bool gotAny = false;
            if (TryGetSetting("KeySwitch", out string s) && TryParse(s, out Key k1)) { KeySwitch = k1; gotAny = true; }
            if (TryGetSetting("KeyCast", out s) && TryParse(s, out Key k2)) { KeyCast = k2; gotAny = true; }
            if (TryGetSetting("KeyDomain", out s) && TryParse(s, out Key k3)) { KeyDomain = k3; gotAny = true; }
            if (!gotAny && File.Exists(FilePath)) {
                try {
                    foreach (string line in File.ReadAllLines(FilePath)) {
                        string[] p = line.Split('=');
                        if (p.Length != 2) continue;
                        if (TryParse(p[1], out Key k)) {
                            if (p[0].Trim() == "KeySwitch") { KeySwitch = k; gotAny = true; }
                            else if (p[0].Trim() == "KeyCast") { KeyCast = k; gotAny = true; }
                            else if (p[0].Trim() == "KeyDomain") { KeyDomain = k; gotAny = true; }
                        }
                    }
                } catch { }
            }
            bool gotBool = false;
            try { if (ModSettingsManager.TryGet(out bool bv, PackageName, DestructionGroupId, DestructionSettingId)) { AllowTechniqueBlockDestruction = bv; gotBool = true; } } catch { }
            if (!gotBool && File.Exists(FilePath)) {
                try {
                    foreach (string line in File.ReadAllLines(FilePath)) {
                        string[] p = line.Split('=');
                        if (p.Length == 2 && p[0].Trim() == DestructionSettingId) {
                            string v = p[1].Trim();
                            AllowTechniqueBlockDestruction = v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
                        }
                    }
                } catch { }
            }
            NormalizeConflicts("KeyDomain");
            SaveFile();
            Log.Information($"[Sukuna] 当前键位：切换={SwitchName}, 释放={CastName}, 领域={DomainName}；术式方块破坏开关={(AllowTechniqueBlockDestruction ? "开（全部宿傩/五条悟技能与领域均可破块）" : "关（仅大技能与领域可破块：网格斩/空间斩/伏魔御厨子/大苍/150%大茈/无量空处）")}");
        }

        static bool TryGetSetting(string id, out string value) {
            try { return ModSettingsManager.TryGet(out value, PackageName, GroupId, id) && !string.IsNullOrWhiteSpace(value); }
            catch { value = null; return false; }
        }

        static void NormalizeConflicts(string priorityItem) {
            var order = priorityItem == "KeySwitch" ? new[] { "KeySwitch", "KeyCast", "KeyDomain" }
                : priorityItem == "KeyCast" ? new[] { "KeyCast", "KeySwitch", "KeyDomain" }
                : new[] { "KeyDomain", "KeySwitch", "KeyCast" };
            var used = new System.Collections.Generic.HashSet<Key>();
            foreach (string id in order) {
                Key cur = id == "KeySwitch" ? KeySwitch : id == "KeyCast" ? KeyCast : KeyDomain;
                if (used.Contains(cur)) {
                    foreach (Key alt in AllowedKeys) { if (!used.Contains(alt)) { cur = alt; break; } }
                    if (id == "KeySwitch") KeySwitch = cur; else if (id == "KeyCast") KeyCast = cur; else KeyDomain = cur;
                }
                used.Add(cur);
            }
        }

        public static void OnSettingChanged(string[] path, object value) {
            if (path == null || path.Length < 2) return;
            string id = path[path.Length - 1];
            if (id == DestructionSettingId || path[0] == DestructionGroupId) {
                bool enabled;
                if (value is bool b) enabled = b;
                else {
                    string vs = (value?.ToString() ?? "").Trim();
                    enabled = vs == "1" || vs.Equals("true", StringComparison.OrdinalIgnoreCase) || vs.Equals("on", StringComparison.OrdinalIgnoreCase) || vs.Equals("开", StringComparison.OrdinalIgnoreCase);
                }
                AllowTechniqueBlockDestruction = enabled;
                SaveFile();
                string info = enabled
                    ? "术式破坏方块：开启（宿傩/五条悟全部技能含小技能与领域均可破坏方块）"
                    : "术式破坏方块：关闭（仅大技能与领域可破块：网格斩/空间斩/伏魔御厨子/长按大苍/150%大茈/无量空处；小技能与普通攻击不破块）";
                SukunaSystem.NotifySettingChanged(info);
                return;
            }
            string s = value?.ToString() ?? "";
            if (!TryParse(s, out Key k)) return;
            if (id == "KeySwitch") KeySwitch = k;
            else if (id == "KeyCast") KeyCast = k;
            else if (id == "KeyDomain") KeyDomain = k;
            else return;
            NormalizeConflicts(id);
            SaveFile();
            Log.Information($"[Sukuna] 键位已更新：切换={SwitchName}, 释放={CastName}, 领域={DomainName}");
        }

        public static void SaveFile() {
            try {
                Directory.CreateDirectory("YSm");
                File.WriteAllLines(FilePath, new[] {
                    $"KeySwitch={SwitchName}", $"KeyCast={CastName}", $"KeyDomain={DomainName}",
                    $"{DestructionSettingId}={(AllowTechniqueBlockDestruction ? "1" : "0")}"
                });
            } catch { }
        }
    }
}