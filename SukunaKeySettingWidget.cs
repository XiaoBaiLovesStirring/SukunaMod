using System;
using System.Xml.Linq;
using Engine;
using Engine.Input;

namespace Game {
    /// <summary>模组设置键位改绑控件：点击循环切换 AllowedKeys 中未冲突的键位，同步 ModSettings 并持久化。</summary>
    public class SukunaKeySettingWidget : UniformSpacingPanelSettingWidget {
        BevelledButtonWidget m_button;

        public override void Initialize(ModSettingItem descriptor, object currentValue, string name, string description) {
            base.Initialize(descriptor, currentValue, name, description);
            m_button = new BevelledButtonWidget {
                Style = ContentManager.Get<XElement>("Styles/ButtonStyle_310x60"),
                Text = Format(Value as string),
                VerticalAlignment = WidgetAlignment.Center,
                Margin = new Vector2(20, 0)
            };
            Assemble(m_button);
        }

        public override bool Supports(Type type) => type == typeof(string);

        string ItemId => Descriptor?.Id ?? "";

        string Format(string key) => $"键位：{key ?? "?"}  -  点击切换";

        public override void Update() {
            base.Update();
            if (m_button != null && m_button.IsClicked) {
                string cur = Value as string ?? "";
                string next = NextAvailable(cur, ItemId);
                CommitValue(next);
                m_button.Text = Format(next);
            }
        }

        static string NextAvailable(string current, string itemId) {
            int idx = Array.IndexOf(SukunaConfig.AllowedKeys, ParseKey(current));
            for (int step = 1; step <= SukunaConfig.AllowedKeys.Length; step++) {
                Key cand = SukunaConfig.AllowedKeys[(Math.Max(0, idx) + step) % SukunaConfig.AllowedKeys.Length];
                string name = SukunaConfig.KeyName(cand);
                if (!SukunaConfig.IsUsedByOther(name, itemId)) return name;
            }
            return current;
        }

        static Key ParseKey(string s) {
            return SukunaConfig.TryParse(s, out Key k) ? k : Key.C;
        }

        protected override void ApplyToControl(object newValue) {
            if (m_button != null) m_button.Text = Format(newValue as string);
        }
    }
}