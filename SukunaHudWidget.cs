using System;
using Engine;
using Engine.Graphics;
using Engine.Media;

namespace Game {
    /// <summary>最终定稿极简 HUD：屏幕只保留左下角咒力条（术式名 + 咒力数值 / 10000）与手持手指本体；无按钮、无横幅、无大字、无触控 UI。</summary>
    public class SukunaHudWidget : Widget {
        BitmapFont m_font;

        public static Vector2 ScreenSize {
            get {
                try { var s = Window.Size; return new Vector2(s.X, s.Y); }
                catch { return new Vector2(1536f, 883f); }
            }
        }

        public SukunaHudWidget() {
            DesiredSize = new Vector2(float.PositiveInfinity);
            HorizontalAlignment = WidgetAlignment.Stretch;
            VerticalAlignment = WidgetAlignment.Stretch;
            IsDrawRequired = true;
            IsHitTestVisible = false;
            ClampToBounds = false;
        }

        static void TextShadow(FontBatch2D fb, string text, Vector2 pos, TextAnchor anchor, Vector2 scale, Color col, float depth = 0f) {
            if (fb == null || string.IsNullOrEmpty(text)) return;
            fb.QueueText(text, pos + new Vector2(1.8f, 1.8f), depth, new Color(0, 0, 0, (int)col.A), anchor, scale);
            fb.QueueText(text, pos, depth, col, anchor, scale);
        }

        static void EdgeVignette(FlatBatch2D flat, Vector2 sz, Color col, float depth, float thicknessFrac) {
            // 非重叠梯度环带：只在屏幕四周形成柔和暗红晕影，不叠加成整屏红罩
            int n = 8;
            float th = sz.Y * thicknessFrac;
            float sw = sz.X * thicknessFrac * 0.55f;
            for (int i = 1; i <= n; i++) {
                float t0 = (i - 1) / (float)n, t1 = i / (float)n;
                float y0 = th * t0, y1 = th * t1;
                float x0 = sw * t0, x1 = sw * t1;
                float a = (1f - t0) * (1f - t0);
                Color c = new Color(col.R, col.G, col.B, (int)(col.A * a));
                float dep = depth + 0.001f * i;
                flat.QueueQuad(new Vector2(0, y0), new Vector2(sz.X, y1), dep, c);
                flat.QueueQuad(new Vector2(0, sz.Y - y1), new Vector2(sz.X, sz.Y - y0), dep, c);
                flat.QueueQuad(new Vector2(x0, y1), new Vector2(x1, sz.Y - y1), dep, c);
                flat.QueueQuad(new Vector2(sz.X - x1, y1), new Vector2(sz.X - x0, sz.Y - y1), dep, c);
            }
        }

        void DrawHeldIcon(DrawContext dc, Texture2D tex, Vector2 sz, float alphaMul = 1f) {
            if (tex == null) return;
            TexturedBatch2D tb = dc.PrimitivesRenderer2D.TexturedBatch(tex, true, 57, DepthStencilState.None, RasterizerState.CullNoneScissor, BlendState.AlphaBlend, SamplerState.PointClamp);
            float half = sz.Y * 0.105f;
            Vector2 ctr = new Vector2(sz.X * 0.865f, sz.Y * 0.765f);
            float ang = 0.28f; float ca = MathF.Cos(ang), sa = MathF.Sin(ang);
            Vector2 Rot(float x, float y) => new Vector2(ctr.X + x * ca - y * sa, ctr.Y + x * sa + y * ca);
            Vector2 p1 = Rot(-half, -half), p2 = Rot(half, -half), p3 = Rot(half, half), p4 = Rot(-half, half);
            Vector2 sh = new Vector2(4f, 6f);
            tb.QueueQuad(p1 + sh, p2 + sh, p3 + sh, p4 + sh, 0.061f, new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1), new Color(0, 0, 0, 110));
            tb.QueueQuad(p1, p2, p3, p4, 0.060f, new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1), new Color(255, 255, 255, (int)(255 * alphaMul)));
        }

        void DrawUseButton(FlatBatch2D flat, FontBatch2D fb, Vector2 sz) {
            Vector2 c = new Vector2(sz.X * 0.875f, sz.Y * 0.845f);
            float r = MathF.Min(sz.X, sz.Y) * 0.060f;
            Color ring = new(245, 220, 150, 235);
            flat.QueueQuad(c - new Vector2(r + 4, r + 4), c + new Vector2(r + 4, r + 4), 0.062f, new Color(0, 0, 0, 150));
            flat.QueueQuad(c - new Vector2(r, r), c + new Vector2(r, r), 0.063f, new Color(38, 44, 66, 238));
            flat.QueueQuad(c - new Vector2(r, r), new Vector2(c.X + r, c.Y - r * 0.82f), 0.064f, ring * 0.9f);
            flat.QueueQuad(new Vector2(c.X - r, c.Y + r * 0.82f), c + new Vector2(r, r), 0.064f, ring * 0.9f);
            flat.QueueQuad(c - new Vector2(r, r * 0.78f), new Vector2(c.X + r, c.Y - r * 0.78f), 0.065f, new Color(52, 60, 88, 235));
            TextShadow(fb, "使用", c + new Vector2(0, -2), TextAnchor.Center, new Vector2(0.72f), new Color(255, 244, 210), 0.09f);
        }

        void DrawBar(FlatBatch2D flat, FontBatch2D fb, float px, float py, float bw, float bh, float frac, Color edge, Color c0, Color c1, string text, bool alert, float blink, Color alertEdge) {
            Vector2 a = new(px, py), b = new(px + bw, py + bh);
            flat.QueueQuad(a - new Vector2(4, 4), b + new Vector2(4, 4), 0.02f, new Color(0, 0, 0, 232));
            flat.QueueQuad(a - new Vector2(2, 2), b + new Vector2(2, 2), 0.03f, alert ? Color.Lerp(new Color(130, 12, 18, 255), alertEdge, blink) : edge);
            flat.QueueQuad(a, b, 0.04f, new Color(10, 14, 30, 248));
            frac = MathUtils.Clamp(frac, 0f, 1f);
            int segs = 40; float fillW = bw * frac;
            for (int i = 0; i < segs; i++) {
                float t0 = i / (float)segs, t1 = (i + 1) / (float)segs;
                float x0 = px + fillW * t0, x1 = px + fillW * t1;
                if (x1 <= x0 + 0.01f) continue;
                Color c = alert ? Color.Lerp(new Color(120, 14, 20, 255), new Color(255, 70, 78, 255), 0.35f + 0.65f * blink) : Color.Lerp(c0, c1, t0);
                if (!alert) c = Color.Lerp(c, new Color(215, 238, 255, 255), 0.20f * (0.5f + 0.5f * MathF.Sin(t0 * 12f + (float)Time.RealTime * 3f)));
                flat.QueueQuad(new Vector2(x0, py + 2f), new Vector2(x1, py + bh - 2f), 0.05f, c);
                flat.QueueQuad(new Vector2(x0, py + 2f), new Vector2(x1, py + bh * 0.34f), 0.06f, new Color(235, 245, 255, 70));
            }
            if (alert) flat.QueueQuad(a - new Vector2(4, 4), b + new Vector2(4, 4), 0.08f, new Color(255, 24, 32, (int)(70f + 160f * blink)));
            if (!string.IsNullOrEmpty(text)) TextShadow(fb, text, new Vector2(px + bw * 0.5f, py + bh * 0.5f), TextAnchor.Center, new Vector2(0.78f), Color.White, 0.09f);
        }

        public override void Draw(DrawContext dc) {
            Vector2 sz = ScreenSize;
            if (sz.X < 100f || sz.Y < 100f) return;
            if (m_font == null) {
                try { m_font = ContentManager.Get<BitmapFont>("Fonts/Pericles"); } catch { }
            }
            FlatBatch2D flat = dc.PrimitivesRenderer2D.FlatBatch(58, DepthStencilState.None, RasterizerState.CullNoneScissor, BlendState.AlphaBlend);
            FontBatch2D fb = m_font != null ? dc.PrimitivesRenderer2D.FontBatch(m_font, 59, DepthStencilState.None) : null;
            bool dom = SukunaSystem.IsDomainActive;
            bool gojo = SukunaSystem.IsGojoAwakened;
            bool suk = SukunaSystem.IsSukunaAwakened;
            bool any = suk || gojo;

            // 领域展开：边缘暗红晕影（伏魔御厨子）/ 深蓝信息流晕影（无量空处）
            if (dom) {
                float pulse = 0.55f + 0.45f * MathF.Sin(SukunaSystem.DomainTimer * 5f);
                EdgeVignette(flat, sz, new Color(28, 1, 4, (int)(78f + 10f * pulse)), 0.01f, 0.17f);
            } else if (SukunaSystem.IsGojoDomainActive) {
                float pulse = 0.55f + 0.45f * MathF.Sin((float)Time.RealTime * 3.2f);
                EdgeVignette(flat, sz, new Color(22, 32, 92, (int)(72f + 16f * pulse)), 0.01f, 0.19f);
            }
            // 小茈刺眼紫色强光闪烁（全屏边缘+中心光晕），大茈不触发
            if (SukunaSystem.GojoFlashTimer > 0f) {
                float k = MathUtils.Clamp(SukunaSystem.GojoFlashTimer / 0.38f, 0f, 1f);
                int a = (int)(160f * k * (0.65f + 0.35f * MathF.Abs(MathF.Sin(SukunaSystem.GojoFlashTimer * 70f))));
                flat.QueueQuad(new Vector2(0, 0), sz, 0.015f, new Color(230, 190, 255, a));
            }

            // 第一人称手持物品：宿傩手指 / 洗白果 / 六眼 均为 2D 单张像素图标
            if (SukunaSystem.HoldingFinger && !suk) DrawHeldIcon(dc, SukunaSystem.FingerIcon, sz);
            else if (SukunaSystem.HoldingCleanseFruit) DrawHeldIcon(dc, SukunaSystem.CleanseFruitIcon, sz);
            else if (SukunaSystem.HoldingSixEyes) DrawHeldIcon(dc, SukunaSystem.SixEyesIcon, sz);

            if ((SukunaSystem.HoldingFinger && !suk) || SukunaSystem.HoldingCleanseFruit || SukunaSystem.HoldingSixEyes) {
                DrawUseButton(flat, fb, sz);
            }

            if (!any) {
                if (SukunaSystem.ConsumedFingers > 0 || SukunaSystem.HoldingFinger) {
                    TextShadow(fb, $"宿傩之指  {SukunaSystem.ConsumedFingers} / {SukunaSystem.MaxFingers}", new Vector2(sz.X * 0.035f, sz.Y * 0.705f), TextAnchor.Left, new Vector2(0.78f), new Color(255, 205, 212), 0.05f);
                }
                return;
            }

            float px = sz.X * 0.035f;
            float py = sz.Y * 0.715f;
            float bw = MathF.Min(380f, sz.X * 0.36f);
            float bh = MathUtils.Clamp(sz.Y * 0.032f, 20f, 28f);
            float hpH = bh * 0.72f;
            bool rctBroken = SukunaBody.IsRctBroken;
            float blink = 0.5f + 0.5f * MathF.Abs(MathF.Sin((float)Time.RealTime * 11f));
            // 120 点血量条（接管原版血条显示）
            float hpPts = 120f;
            try {
                var pj = GameManager.Project;
                if (pj != null) {
                    var cp = SukunaSystem.GetPlayer(pj);
                    var h = cp?.Entity?.FindComponent<ComponentHealth>();
                    if (h != null) hpPts = h.Health * SukunaBody.HpMax;
                }
            } catch { }
            float hpY = py - bh - 12f;
            DrawBar(flat, fb, px, hpY, bw, hpH, hpPts / SukunaBody.HpMax, new Color(120, 28, 28, 255), new Color(210, 42, 42, 255), new Color(255, 116, 86, 255), $"生命  {hpPts:0} / 120   ·   抗性 8", false, blink, new Color(255, 60, 60, 255));

            if (gojo && !suk) {
                float frac = MathUtils.Clamp(SukunaSystem.GojoCurse / SukunaSystem.GojoMaxCurse, 0f, 1f);
                DrawBar(flat, fb, px, py, bw, bh, frac, new Color(28, 70, 138, 255), new Color(45, 135, 255, 255), new Color(185, 238, 255, 255), $"咒力  {SukunaSystem.GojoCurse:0} / {SukunaSystem.GojoMaxCurse:0}", rctBroken, blink, new Color(255, 58, 66, 255));
                if (SukunaSystem.FlashTimer > 0f) {
                    float b2 = 0.45f + 0.55f * MathF.Abs(MathF.Sin(SukunaSystem.FlashTimer * 26f));
                    flat.QueueQuad(new Vector2(px - 5, py - 5), new Vector2(px + bw + 5, py + bh + 5), 0.081f, new Color(255, 40, 48, (int)(b2 * 200f)));
                }
                if (SukunaSystem.SuperMeltdownTimer > 0f) {
                    float mb = 0.5f + 0.5f * MathF.Abs(MathF.Sin((float)Time.RealTime * 8f));
                    flat.QueueQuad(new Vector2(sz.X * 0.28f, sz.Y * 0.12f), new Vector2(sz.X * 0.72f, sz.Y * 0.235f), 0.085f, new Color(90, 0, 8, (int)(190 + 50 * mb)));
                    flat.QueueQuad(new Vector2(sz.X * 0.28f, sz.Y * 0.12f), new Vector2(sz.X * 0.72f, sz.Y * 0.128f), 0.086f, new Color(255, 50, 62, (int)(160 + 90 * mb)));
                    flat.QueueQuad(new Vector2(sz.X * 0.28f, sz.Y * 0.227f), new Vector2(sz.X * 0.72f, sz.Y * 0.235f), 0.086f, new Color(255, 50, 62, (int)(160 + 90 * mb)));
                    TextShadow(fb, $"超级熔断  {SukunaSystem.SuperMeltdownTimer:0.0}s", new Vector2(sz.X * 0.5f, sz.Y * 0.158f), TextAnchor.Center, new Vector2(1.15f), new Color(255, 90, 96), 0.09f);
                    TextShadow(fb, "所有术式 / 领域 / 反转术式 全部锁死", new Vector2(sz.X * 0.5f, sz.Y * 0.208f), TextAnchor.Center, new Vector2(0.68f), new Color(255, 208, 208), 0.09f);
                }
                int si = MathUtils.Clamp(SukunaSystem.GojoSelectedSkill, 0, SukunaSystem.GojoSkillNames.Length - 1);
                string skillLine = $"术式 {SukunaSystem.GojoSkillNames[si]}   [{SukunaConfig.CastName}]释放";
                if (si == 0) skillLine += "  (点按小苍 / 长按大苍·松键引爆)";
                else if (si == 1) skillLine += "  (耗20)";
                else if (si == 2) skillLine += "  (点按小茈100 / 长按大茈200)";
                else skillLine += $"  · 模式{ SukunaSystem.GojoInfinityMode + 1}/3：{SukunaSystem.InfinityModeNames[SukunaSystem.GojoInfinityMode]}";
                TextShadow(fb, skillLine, new Vector2(px, hpY - 30f), TextAnchor.Left, new Vector2(0.74f), rctBroken ? new Color(255, 138, 146) : new Color(205, 232, 255), 0.09f);
                string keyLine = $"切换 [{SukunaConfig.SwitchName}]   释放 [{SukunaConfig.CastName}]   领域 [{SukunaConfig.DomainName}]";
                if (rctBroken) keyLine += $"   · 反转术式停止：{SukunaSystem.RctLockReason}";
                TextShadow(fb, keyLine, new Vector2(px, py + bh + 9f), TextAnchor.Left, new Vector2(0.56f), new Color(180, 190, 220, 210), 0.09f);
                if (SukunaSystem.IsGojoDomainActive && !SukunaSystem.IsDomainClashActive) {
                    TextShadow(fb, $"无量空处  剩余 {SukunaSystem.GojoDomainTimer:0.0}s", new Vector2(sz.X * 0.5f, sz.Y * 0.085f), TextAnchor.Center, new Vector2(0.95f), new Color(180, 220, 255), 0.09f);
                }
                if (SukunaSystem.IsGojoDomainActive && SukunaSystem.IsDomainClashActive) {
                    float cb = 0.6f + 0.4f * MathF.Abs(MathF.Sin((float)Time.RealTime * 9f));
                    TextShadow(fb, "领域对抗 · 无量空处 VS 伏魔御厨子", new Vector2(sz.X * 0.5f, sz.Y * 0.075f), TextAnchor.Center, new Vector2(1.0f), new Color(255, 225, 200, (int)(190 + 60 * cb)), 0.09f);
                }
                if (SukunaSystem.GojoChantTimer > 0f && !string.IsNullOrEmpty(SukunaSystem.GojoChantLine)) {
                    float ca = MathUtils.Clamp(SukunaSystem.GojoChantTimer / 0.7f, 0f, 1f);
                    flat.QueueQuad(new Vector2(sz.X * 0.18f, sz.Y * 0.805f), new Vector2(sz.X * 0.82f, sz.Y * 0.875f), 0.082f, new Color(0, 4, 16, (int)(150 * ca)));
                    TextShadow(fb, SukunaSystem.GojoChantLine, new Vector2(sz.X * 0.5f, sz.Y * 0.84f), TextAnchor.Center, new Vector2(1.0f), new Color(225, 242, 255, (int)(255 * ca)), 0.095f);
                }
                return;
            }

            // 宿傩觉醒 HUD
            float sfrac = MathUtils.Clamp(SukunaSystem.Curse / SukunaSystem.MaxCurse, 0f, 1f);
            DrawBar(flat, fb, px, py, bw, bh, sfrac, rctBroken ? new Color(130, 12, 18, 255) : new Color(34, 56, 126, 255), new Color(52, 126, 255, 255), new Color(178, 92, 255, 255), $"咒力  {SukunaSystem.Curse:0} / {SukunaSystem.MaxCurse:0}", rctBroken, blink, new Color(255, 58, 66, 255));
            if (SukunaSystem.SuperMeltdownTimer > 0f) {
                float mb = 0.5f + 0.5f * MathF.Abs(MathF.Sin((float)Time.RealTime * 8f));
                flat.QueueQuad(new Vector2(sz.X * 0.28f, sz.Y * 0.12f), new Vector2(sz.X * 0.72f, sz.Y * 0.235f), 0.085f, new Color(90, 0, 8, (int)(190 + 50 * mb)));
                TextShadow(fb, $"超级熔断  {SukunaSystem.SuperMeltdownTimer:0.0}s", new Vector2(sz.X * 0.5f, sz.Y * 0.158f), TextAnchor.Center, new Vector2(1.15f), new Color(255, 90, 96), 0.09f);
                TextShadow(fb, "所有术式 / 领域 / 反转术式 全部锁死", new Vector2(sz.X * 0.5f, sz.Y * 0.208f), TextAnchor.Center, new Vector2(0.68f), new Color(255, 208, 208), 0.09f);
            }
            int si2 = MathUtils.Clamp(SukunaSystem.SelectedSkill, 0, 5);
            string skillLine2 = $"术式 {si2 + 1}/6 · {SukunaSystem.SkillShortNames[si2]}  [{SukunaConfig.CastName}]释放  耗 {SukunaSystem.SkillCosts[si2]:0}";
            if (rctBroken) skillLine2 += "  · 反转术式停止：" + SukunaSystem.RctLockReason;
            TextShadow(fb, skillLine2, new Vector2(px, hpY - 30f), TextAnchor.Left, new Vector2(0.76f), rctBroken ? new Color(255, 118, 126) : new Color(210, 228, 255), 0.09f);
            string keyLine2 = $"切换 [{SukunaConfig.SwitchName}]   释放 [{SukunaConfig.CastName}]   领域 [{SukunaConfig.DomainName}]";
            TextShadow(fb, keyLine2, new Vector2(px, py + bh + 9f), TextAnchor.Left, new Vector2(0.56f), new Color(180, 188, 215, 200), 0.09f);
            if (SukunaSystem.IsDomainActive && !SukunaSystem.IsDomainClashActive) {
                TextShadow(fb, $"伏魔御厨子  剩余 {SukunaSystem.DomainTimer:0.0}s", new Vector2(sz.X * 0.5f, sz.Y * 0.085f), TextAnchor.Center, new Vector2(0.95f), new Color(255, 190, 180), 0.09f);
            }
            if (SukunaSystem.IsDomainActive && SukunaSystem.IsDomainClashActive) {
                float cb = 0.6f + 0.4f * MathF.Abs(MathF.Sin((float)Time.RealTime * 9f));
                TextShadow(fb, "领域对抗 · 伏魔御厨子 VS 无量空处", new Vector2(sz.X * 0.5f, sz.Y * 0.075f), TextAnchor.Center, new Vector2(1.0f), new Color(255, 225, 200, (int)(190 + 60 * cb)), 0.09f);
            }
        }
    }
}
