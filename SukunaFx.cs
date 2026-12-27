using System;
using System.Collections.Generic;
using Engine;
using Engine.Graphics;

namespace Game {
    /// <summary>宿傩术式世界特效（精修版）：0.06~0.13 格细锐多层光刃（白炽内芯 + 深绯红/暗黑窄边 + 半透明拖尾）、
    /// 细亮网格斩、单张 2D 神龛立绘 Billboard、Cube-Plane 斜切半块（原贴图上下半块 + 单批处理合并）。</summary>
    public class SukunaFxSystem : ParticleSystemBase {
        // 仅本地验收 F11 拍照冻结：冻结后神龛停在当前“正后方”位置，便于转身拍摄；不影响正常游玩
        public static bool PreviewFreezeFollow = false;
        public class QuadFx {
            public Texture2D Tex; public Vector3 A, B, C, D; public Vector2 UA, UB, UC, UD;
            public Color Col; public float T, Life; public bool Additive; public float Delay;
        }
        public class BeamFx {
            public Vector3 A, B, Side; public float Width; public Color Core, Edge;
            public float T, Life, Delay; public Texture2D Tex; public bool Void, Gojo;
        }
        public class ArcFx {
            public Texture2D Tex; public List<Vector3> Pts = new(); public float Width;
            public Color Col, Core, Edge; public float T, Life, Delay; public bool Thick;
        }
        public class GridFx {
            public Vector3 Origin, U, V, F; public float HalfU, HalfV, Depth; public Texture2D Tex;
            public Color Col; public float T, Life;
        }
        public class ShrineFx {
            public Vector3 Pos; public float T, Life, Scale; public Color Col; public Texture2D Tex;
            public float Delay, RiseDur, RiseFrom, Yaw; public bool Is3D;
            // 领域展开神龛跟随：始终位于玩家正后方，并随玩家朝向实时旋转对齐
            public ComponentPlayer FollowOwner;
            public float FollowBehind, FollowHeightOffset;
        }
        public class MoteFx {
            public Vector3 Pos, Vel; public float T, Life, Size; public Color Col;
        }
        public class OrbFx {
            public Vector3 Pos; public float Radius; public Color Col, Core;
            public float T, Life; public int Style; public float Spin; public bool Manual;
        }
        /// <summary>轻量结构体：大苍吸取方块合批渲染（不创建任何实体/Pickable，数千块仅 CPU 结构体 + FlatBatch 一次提交）。</summary>
        public struct GojoCubeDebris {
            public Vector3 Pos, Vel;
            public float Angle, Radius, YOff, Spin, Rot, RotSpeed, Size, Age, Life, GroundY;
            public Color Color;
            public int Mode; // 0=绕大苍公转 1=松手爆炸飞散 2=落地静止
        }
        public readonly List<GojoCubeDebris> GojoDebris = new();
        public class VoidDomeFx {
            public Vector3 Center; public float Radius, T, Life, Alpha;
        }
        public class Face {
            public List<Vector3> Pts = new(); public List<Vector2> Uvs = new(); public bool Cap;
        }
        public class SliceFx {
            public Vector3 Origin; public Vector3 SlideVec;
            public List<Face> Upper = new(), Lower = new();
            public float T, Hold = 0.25f, SlideDur = 1.25f, Life = 5.2f;
            public Texture2D Atlas, CapTex; public bool Void;
        }
        public class EntityCutFx {
            public Vector3 Origin, Right, Fwd, SlideVec;
            public float CutLocalY, Height, Width, Depth;
            public float T, Hold = 0.16f, SlideDur = 1.65f, Life = 7.0f;
            public bool Humanoid, IsPlayer;
            public string Label;
        }
        public struct WorldCutCell { public int X, Y, Z, Value; public float Order; }
        public class WorldCutBatchFx {
            public VertexPositionColorTexture[] SideVerts, CapVerts;
            public int[] SideIndices, CapIndices;
            public Texture2D Atlas, CapTex;
            public Vector3 SlideDir, Normal;
            public float T, Life = 5.6f;
        }
        static Shader s_worldCutShader;
        static bool s_worldCutShaderTried;
        public readonly List<WorldCutBatchFx> WorldCutBatches = new();
        public int WorldCutBatchesTotalVerts {
            get {
                int n = 0;
                for (int i = 0; i < WorldCutBatches.Count; i++) {
                    var b = WorldCutBatches[i];
                    if (b.SideVerts != null) n += b.SideVerts.Length;
                    if (b.CapVerts != null) n += b.CapVerts.Length;
                }
                return n;
            }
        }

        // 同屏上限：防止领域/连斩堆积糊屏
        public const int MaxBeams = 96, MaxArcs = 26, MaxGrids = 2, MaxShrines = 4, MaxSlices = 900, MaxMotes = 180;
        public const float BladeWidth = 0.2f;
        public readonly List<QuadFx> Quads = new();
        public readonly List<BeamFx> Beams = new();
        public readonly List<ArcFx> Arcs = new();
        public readonly List<GridFx> Grids = new();
        public readonly List<ShrineFx> Shrines = new();
        public readonly List<SliceFx> Slices = new();
        public readonly List<EntityCutFx> EntityCuts = new();
        public readonly List<MoteFx> Motes = new();
        public readonly List<OrbFx> Orbs = new();
        public readonly List<VoidDomeFx> VoidDomes = new();

        public bool Empty => Quads.Count == 0 && Beams.Count == 0 && Arcs.Count == 0 && Grids.Count == 0 && Shrines.Count == 0 && Slices.Count == 0 && EntityCuts.Count == 0 && Motes.Count == 0 && Orbs.Count == 0 && VoidDomes.Count == 0 && WorldCutBatches.Count == 0 && GojoDebris.Count == 0;

        /// <summary>身份切换/洗白果/领域归属隔离：立即清除所有领域视觉（神龛、结界穹顶、球体、光束、弧光、网格、粒子），保留已切开的静态地形切片。</summary>
        public void ClearDomainFx() {
            try {
                Shrines.Clear(); VoidDomes.Clear(); Orbs.Clear(); Beams.Clear(); Arcs.Clear(); Grids.Clear(); Motes.Clear();
            } catch { }
        }

        static Vector2 FaceUvSlot(int face, int slot, Vector3 p) {
            float lu, lv;
            switch (face) {
                case 0: case 1: lu = p.Z; lv = p.Y; break;
                case 2: case 3: lu = p.X; lv = p.Z; break;
                default: lu = p.X; lv = p.Y; break;
            }
            float u0 = (slot % 16) / 16f, v0 = (slot / 16) / 16f;
            return new Vector2(u0 + MathUtils.Clamp(lu, 0f, 1f) / 16f, v0 + MathUtils.Clamp(lv, 0f, 1f) / 16f);
        }

        static bool BlockSolidAt(SubsystemTerrain terrain, int x, int y, int z) {
            try {
                int v = terrain.Terrain.GetCellValue(x, y, z);
                int c = Terrain.ExtractContents(v);
                if (c <= 0 || c >= BlocksManager.Blocks.Length) return false;
                Block b = BlocksManager.Blocks[c];
                if (b is BedrockBlock) return false;
                return b.IsCollidable_(v);
            } catch { return false; }
        }

        static void QueueCutQuad(List<VertexPositionColorTexture> verts, List<int> idx, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector2 ua, Vector2 ub, Vector2 uc, Vector2 ud, Color col) {
            int n = verts.Count;
            verts.Add(new VertexPositionColorTexture(a, col, ua));
            verts.Add(new VertexPositionColorTexture(b, col, ub));
            verts.Add(new VertexPositionColorTexture(c, col, uc));
            verts.Add(new VertexPositionColorTexture(d, col, ud));
            idx.Add(n); idx.Add(n + 1); idx.Add(n + 2);
            idx.Add(n); idx.Add(n + 2); idx.Add(n + 3);
        }

        static long WorldCutKey(int x, int y, int z) => ((long)(x & 0x1FFFFFF) << 34) | ((long)(z & 0x1FFFFFF) << 9) | (long)(y & 0x1FF);

        static int ClipFacePoly(Vector3[] inPts, float[] inD, int inCount, bool keepUpper, Vector3[] outPts) {
            int cnt = 0;
            for (int i = 0; i < inCount; i++) {
                int j = (i + 1) % inCount;
                float di = inD[i], dj = inD[j];
                bool inI = keepUpper ? di >= -1e-5f : di <= 1e-5f;
                bool inJ = keepUpper ? dj >= -1e-5f : dj <= 1e-5f;
                if (inI && cnt < 8) outPts[cnt++] = inPts[i];
                if (inI != inJ && cnt < 8) {
                    float den = di - dj;
                    float t = MathF.Abs(den) > 1e-8f ? MathUtils.Clamp(di / den, 0f, 1f) : 0.5f;
                    outPts[cnt++] = inPts[i] + (inPts[j] - inPts[i]) * t;
                }
            }
            return cnt;
        }

        static void QueueCutPoly(List<VertexPositionColorTexture> verts, List<int> idx, Vector3 origin, int face, int slot, Vector3[] pts, int count, Color col) {
            if (count < 3) return;
            int baseN = verts.Count;
            for (int i = 0; i < count; i++) {
                Vector3 lp = pts[i];
                verts.Add(new VertexPositionColorTexture(origin + lp, col, FaceUvSlot(face, slot, lp)));
            }
            for (int i = 1; i < count - 1; i++) {
                idx.Add(baseN); idx.Add(baseN + i); idx.Add(baseN + i + 1);
            }
        }

        static void QueueCapFan(List<VertexPositionColorTexture> verts, List<int> idx, Vector3 origin, Vector3[] cap, int count,
            Vector3 R, Vector3 F, Color col) {
            if (count < 3) return;
            int baseN = verts.Count;
            Vector3 cLocal = new Vector3(0.5f, 0.5f, 0.5f);
            for (int i = 0; i < count; i++) {
                Vector3 lp = cap[i];
                Vector3 rel = lp - cLocal;
                float u = MathUtils.Clamp(0.5f + Vector3.Dot(rel, R) * 0.55f, 0.02f, 0.98f);
                float v = MathUtils.Clamp(0.5f + Vector3.Dot(rel, F) * 0.55f, 0.02f, 0.98f);
                verts.Add(new VertexPositionColorTexture(origin + lp, col, new Vector2(u, v)));
            }
            for (int i = 1; i < count - 1; i++) {
                idx.Add(baseN); idx.Add(baseN + i); idx.Add(baseN + i + 1);
            }
        }

        /// <summary>世界切面批处理 Mesh：每条 1000 格条带一次性合并成一个顶点/索引批次（无逐块实体、无逐帧重建），
        /// 对任意三维切平面 (P0,N) 做真实 Cube-Plane 剖切：原贴图面按半空间裁切并插值 UV，切面生成平面 cap 多边形，
        /// GPU 顶点着色器按切面法线方向 + 横向错位滑落并露出黑缝截面。</summary>
        public int AddWorldCutBatch(SubsystemTerrain terrain, List<WorldCutCell> cells, HashSet<long> cutKeys, Vector3 planeOrigin,
            Vector3 slideDir, Vector3 planeNormal, Texture2D atlas, Texture2D capTex) {
            if (cells == null || cells.Count == 0 || atlas == null) return 0;
            Vector3 N = planeNormal.LengthSquared() > 1e-6f ? Vector3.Normalize(planeNormal) : Vector3.UnitY;
            Vector3 R = slideDir.LengthSquared() > 1e-6f ? Vector3.Normalize(slideDir) : Vector3.UnitX;
            Vector3 F = Vector3.Cross(R, N);
            if (F.LengthSquared() < 1e-5f) F = Vector3.UnitZ;
            F = Vector3.Normalize(F);
            Vector3 P0 = planeOrigin;
            float absNx = MathF.Abs(N.X), absNy = MathF.Abs(N.Y), absNz = MathF.Abs(N.Z);
            float halfExt = 0.5f * (absNx + absNy + absNz);

            int est = cells.Count * 28;
            var sv = new List<VertexPositionColorTexture>(est);
            var si = new List<int>(cells.Count * 48);
            var cv = new List<VertexPositionColorTexture>(cells.Count * 12);
            var ci = new List<int>(cells.Count * 18);

            Vector3[][] faces = {
                new[]{ new Vector3(0,0,0), new Vector3(0,0,1), new Vector3(0,1,1), new Vector3(0,1,0) }, // -X
                new[]{ new Vector3(1,0,0), new Vector3(1,1,0), new Vector3(1,1,1), new Vector3(1,0,1) }, // +X
                new[]{ new Vector3(0,0,0), new Vector3(1,0,0), new Vector3(1,0,1), new Vector3(0,0,1) }, // -Y
                new[]{ new Vector3(0,1,0), new Vector3(0,1,1), new Vector3(1,1,1), new Vector3(1,1,0) }, // +Y
                new[]{ new Vector3(0,0,0), new Vector3(0,1,0), new Vector3(1,1,0), new Vector3(1,0,0) }, // -Z
                new[]{ new Vector3(0,0,1), new Vector3(1,0,1), new Vector3(1,1,1), new Vector3(0,1,1) }  // +Z
            };
            int[] nOffX = { -1, 1, 0, 0, 0, 0 };
            int[] nOffY = { 0, 0, -1, 1, 0, 0 };
            int[] nOffZ = { 0, 0, 0, 0, -1, 1 };

            Vector3[] cube = {
                new Vector3(0,0,0), new Vector3(0,0,1), new Vector3(0,1,0), new Vector3(0,1,1),
                new Vector3(1,0,0), new Vector3(1,0,1), new Vector3(1,1,0), new Vector3(1,1,1)
            };
            int[,] cubeEdges = {
                {0,1},{0,2},{0,4},{1,3},{1,5},{2,3},{2,6},{3,7},{4,5},{4,6},{5,7},{6,7}
            };
            float[] cubeD = new float[8];
            Vector3[] faceIn = new Vector3[4];
            float[] faceD = new float[4];
            Vector3[] clipBuf = new Vector3[8];
            Vector3[] capBuf = new Vector3[12];
            float[] capAng = new float[12];

            int added = 0;
            foreach (WorldCutCell cell in cells) {
                Vector3 origin = new Vector3(cell.X, cell.Y, cell.Z);
                // 计算 8 角到切平面有符号距离；平面未真正横穿方块内部则跳过（切面只切其横穿到的方块）
                float minD = float.MaxValue, maxD = float.MinValue;
                for (int ci8 = 0; ci8 < 8; ci8++) {
                    Vector3 lp = cube[ci8];
                    float d = (origin.X + lp.X - P0.X) * N.X + (origin.Y + lp.Y - P0.Y) * N.Y + (origin.Z + lp.Z - P0.Z) * N.Z;
                    cubeD[ci8] = d;
                    if (d < minD) minD = d;
                    if (d > maxD) maxD = d;
                }
                if (maxD <= 1e-4f || minD >= -1e-4f) continue;
                int content = Terrain.ExtractContents(cell.Value);
                Block block = null;
                try { block = BlocksManager.Blocks[content]; } catch { }
                if (block == null) continue;
                int[] slots = new int[6];
                for (int f = 0; f < 6; f++) { try { slots[f] = block.GetFaceTextureSlot(f, cell.Value); } catch { slots[f] = 0; } }
                bool[] skipFace = new bool[6];
                for (int f = 0; f < 6; f++) {
                    int nx = cell.X + nOffX[f], ny = cell.Y + nOffY[f], nz = cell.Z + nOffZ[f];
                    bool neighborCut = cutKeys != null && cutKeys.Contains(WorldCutKey(nx, ny, nz));
                    skipFace[f] = neighborCut || BlockSolidAt(terrain, nx, ny, nz);
                }
                int hash = (cell.X * 73856093) ^ (cell.Z * 19349663) ^ (cell.Y * 83492791);
                byte delayByte = (byte)(Math.Abs(hash) & 255);
                byte signByte = ((hash >> 3) & 1) == 0 ? (byte)0 : (byte)255;

                for (int half = 0; half < 2; half++) {
                    bool upper = half == 1;
                    byte halfByte = (byte)(upper ? 255 : 0);
                    // 6 个原贴图侧面：按半空间裁切，保留原方块 UV（UV 由裁切后的局部坐标解析计算）
                    for (int f = 0; f < 6; f++) {
                        if (skipFace[f]) continue;
                        for (int k = 0; k < 4; k++) faceIn[k] = faces[f][k];
                        for (int k = 0; k < 4; k++) {
                            Vector3 lp = faceIn[k];
                            faceD[k] = (origin.X + lp.X - P0.X) * N.X + (origin.Y + lp.Y - P0.Y) * N.Y + (origin.Z + lp.Z - P0.Z) * N.Z;
                        }
                        int cnt = ClipFacePoly(faceIn, faceD, 4, upper, clipBuf);
                        if (cnt < 3) continue;
                        byte br = (byte)(f == 3 ? 252 : f == 2 ? 142 : f == 1 ? 224 : f == 0 ? 190 : f == 5 ? 210 : 176);
                        QueueCutPoly(sv, si, origin, f, slots[f], clipBuf, cnt, new Color(halfByte, signByte, br, delayByte));
                    }
                }

                // 切面 cap：平面与立方体 12 条棱的交点构成凸多边形（3~6 边），排序后扇形三角化
                if (capTex != null) {
                    int capCount = 0;
                    for (int e = 0; e < 12; e++) {
                        int a = cubeEdges[e, 0], b = cubeEdges[e, 1];
                        float da = cubeD[a], db = cubeD[b];
                        if (MathF.Abs(da) <= 1e-5f) {
                            bool dup = false; Vector3 pa = cube[a];
                            for (int c = 0; c < capCount; c++) if ((capBuf[c] - pa).LengthSquared() < 1e-8f) { dup = true; break; }
                            if (!dup && capCount < 12) capBuf[capCount++] = pa;
                        }
                        if ((da > 1e-5f && db < -1e-5f) || (da < -1e-5f && db > 1e-5f)) {
                            float t = MathUtils.Clamp(da / (da - db), 0f, 1f);
                            Vector3 p = cube[a] + (cube[b] - cube[a]) * t;
                            bool dup = false;
                            for (int c = 0; c < capCount; c++) if ((capBuf[c] - p).LengthSquared() < 1e-8f) { dup = true; break; }
                            if (!dup && capCount < 12) capBuf[capCount++] = p;
                        }
                    }
                    if (capCount >= 3) {
                        Vector3 ctr = Vector3.Zero;
                        for (int c = 0; c < capCount; c++) ctr += capBuf[c];
                        ctr /= capCount;
                        for (int c = 0; c < capCount; c++) {
                            Vector3 rel = capBuf[c] - ctr;
                            capAng[c] = MathF.Atan2(Vector3.Dot(rel, F), Vector3.Dot(rel, R));
                        }
                        // 小规模插入排序（按切面内极角围绕法线 N 顺序排列）
                        for (int i = 0; i < capCount; i++) {
                            float keyA = capAng[i]; Vector3 keyP = capBuf[i]; int j = i - 1;
                            while (j >= 0 && capAng[j] > keyA) { capAng[j + 1] = capAng[j]; capBuf[j + 1] = capBuf[j]; j--; }
                            capAng[j + 1] = keyA; capBuf[j + 1] = keyP;
                        }
                        // 下半块 cap（朝上）与上半块 cap（朝下）各生成一套，随各自半块滑落露出黑缝
                        QueueCapFan(cv, ci, origin, capBuf, capCount, R, F, new Color((byte)0, signByte, (byte)238, delayByte));
                        QueueCapFan(cv, ci, origin, capBuf, capCount, R, F, new Color((byte)255, signByte, (byte)238, delayByte));
                    }
                }
                added++;
            }
            if (added == 0 || si.Count == 0) return 0;
            var batch = new WorldCutBatchFx {
                SideVerts = sv.ToArray(), SideIndices = si.ToArray(),
                CapVerts = cv.Count > 0 ? cv.ToArray() : null, CapIndices = ci.Count > 0 ? ci.ToArray() : null,
                Atlas = atlas, CapTex = capTex,
                SlideDir = R, Normal = N, T = 0f, Life = 5.6f
            };
            WorldCutBatches.Add(batch);
            return added;
        }

        static bool EnsureWorldCutShader() {
            if (s_worldCutShader != null) return true;
            if (s_worldCutShaderTried) return false;
            s_worldCutShaderTried = true;
            try {
                string vsh = @"#ifdef GLSL
// <Semantic Name='POSITION' Attribute='a_position' />
// <Semantic Name='COLOR' Attribute='a_color' />
// <Semantic Name='TEXCOORD' Attribute='a_texcoord' />
#ifdef GL_ES
precision highp float;
#endif
uniform mat4 u_worldViewProjectionMatrix;
uniform vec3 u_slideDir;
uniform vec3 u_planeNormal;
uniform float u_time;
attribute vec3 a_position;
attribute vec4 a_color;
attribute vec2 a_texcoord;
varying vec2 v_texcoord;
varying vec4 v_color;
void main() {
    float isUpper = a_color.r;
    float signDir = a_color.g * 2.0 - 1.0;
    float delay = a_color.a * 0.42;
    float t = max(0.0, u_time - delay);
    float st = clamp(t / 1.35, 0.0, 1.0);
    st = st * st * (3.0 - 2.0 * st);
    vec3 sd = normalize(u_slideDir) * signDir;
    vec3 pn = normalize(u_planeNormal);
    vec3 pos = a_position;
    if (isUpper > 0.5) pos += sd * (0.55 * st) + pn * (0.58 * st) + vec3(0.0, -0.32 * st, 0.0);
    else pos += sd * (-0.10 * st) - pn * (0.13 * st) + vec3(0.0, -0.36 * st, 0.0);
    v_texcoord = a_texcoord;
    v_color = vec4(vec3(a_color.b), 1.0);
    gl_Position = u_worldViewProjectionMatrix * vec4(pos, 1.0);
    OPENGL_POSITION_FIX;
}
#endif";
                string psh = @"#ifdef GLSL
// <Sampler Name='u_samplerState' Texture='u_texture' />
#ifdef GL_ES
precision mediump float;
#endif
uniform sampler2D u_texture;
uniform float u_fade;
uniform float u_capMix;
varying vec2 v_texcoord;
varying vec4 v_color;
void main() {
    vec4 c = texture2D(u_texture, v_texcoord) * v_color;
    float luma = dot(c.rgb, vec3(0.299, 0.587, 0.114));
    c.rgb = mix(c.rgb, vec3(luma), clamp(u_capMix, 0.0, 1.0));
    c.a *= u_fade;
    if (c.a < 0.01) discard;
    gl_FragColor = c;
}
#endif";
                s_worldCutShader = new Shader(vsh, psh);
                Log.Information("[Sukuna] 空间斩批处理滑动着色器编译成功。");
                return true;
            } catch (Exception e) {
                Log.Warning("[Sukuna] 空间斩批处理着色器编译失败：" + e.Message);
                s_worldCutShader = null;
                return false;
            }
        }

        /// <summary>空间斩·一刀两断残躯：上下半身分离模型 + 中央空间裂隙。</summary>
        public void AddEntityCut(Vector3 feetOrigin, Vector3 right, Vector3 fwd, float cutLocalY, Vector3 size, bool humanoid, bool isPlayer, string label, float slideSign) {
            if (EntityCuts.Count >= 24) EntityCuts.RemoveAt(0);
            Vector3 slide = Vector3.Normalize(right) * (slideSign >= 0f ? 1.9f : -1.9f);
            EntityCuts.Add(new EntityCutFx {
                Origin = feetOrigin, Right = Vector3.Normalize(right), Fwd = Vector3.Normalize(fwd),
                CutLocalY = MathUtils.Clamp(cutLocalY, 0.08f, MathF.Max(0.09f, size.Y - 0.08f)),
                Width = MathUtils.Clamp(size.X, 0.35f, 3.2f), Height = MathUtils.Clamp(size.Y, 0.6f, 3.8f), Depth = MathUtils.Clamp(size.Z, 0.35f, 3.2f),
                SlideVec = slide, Humanoid = humanoid, IsPlayer = isPlayer, Label = label ?? "Entity"
            });
        }

        /// <summary>空间斩专用黑白宽裂隙（仅空间斩使用；普通刀光仍强制 0.2 格）。</summary>
        public void AddWorldVoidBeam(Vector3 a, Vector3 b, float width, float life, float delay = 0f) {
            AddWorldVoidBeam(a, b, Vector3.UnitY, width, life, delay);
        }

        /// <summary>空间斩专用：可指定带宽方向，让光带贴合任意三维切割平面。</summary>
        public void AddWorldVoidBeam(Vector3 a, Vector3 b, Vector3 sideDir, float width, float life, float delay = 0f) {
            if (Beams.Count >= MaxBeams) Beams.RemoveAt(0);
            Vector3 sd = sideDir.LengthSquared() > 1e-6f ? Vector3.Normalize(sideDir) : Vector3.UnitY;
            Beams.Add(new BeamFx { Tex = null, A = a, B = b, Side = sd, Width = MathUtils.Clamp(width, 0.2f, 4.0f), Core = new Color(255, 255, 255, 255), Edge = new Color(0, 0, 0, 255), Life = life, Delay = delay, Void = true });
        }

        /// <summary>常驻反转术式再生粒子：极淡暖白/冷白小光点，缓慢上浮，不遮挡视野。</summary>
        public OrbFx AddOrb(Vector3 pos, float radius, Color col, Color core, float life, int style = 0, bool manual = false) {
            OrbFx o = new OrbFx { Pos = pos, Radius = radius, Col = col, Core = core, Life = life, Style = style, Manual = manual };
            if (Orbs.Count > 90) { for (int i = 0; i < Orbs.Count; i++) if (!Orbs[i].Manual) { Orbs.RemoveAt(i); break; } }
            Orbs.Add(o);
            return o;
        }
        public void RemoveOrb(OrbFx orb) { if (orb != null) Orbs.Remove(orb); }
        public void AddVoidDome(Vector3 center, float radius, float life) {
            VoidDomes.Add(new VoidDomeFx { Center = center, Radius = radius, Life = life, Alpha = 1f });
        }
        public void AddMote(Vector3 pos, Vector3 vel, float size, float life, Color col) {
            if (Motes.Count >= MaxMotes) Motes.RemoveAt(0);
            Motes.Add(new MoteFx { Pos = pos, Vel = vel, Size = size, Life = life, Col = col });
        }

        public void AddQuad(Texture2D tex, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector2 ua, Vector2 ub, Vector2 uc, Vector2 ud, Color col, float life, bool additive = true, float delay = 0f) {
            Quads.Add(new QuadFx { Tex = tex, A = a, B = b, C = c, D = d, UA = ua, UB = ub, UC = uc, UD = ud, Col = col, Life = life, Additive = additive, Delay = delay });
        }

        public void AddSlash(Texture2D tex, Vector3 p0, Vector3 p1, Vector3 sideDir, Color col, float life, bool additive = true, float delay = 0f) {
            Vector3 s = sideDir * 0.5f;
            AddQuad(tex, p0 - s, p0 + s, p1 + s, p1 - s, new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0), col, life, additive, delay);
        }

        /// <summary>细锐光刃：强制 0.06~0.13 格宽；暗黑深绯红窄边 + 绯红辉光 + 纯白细芯 + 半透明偏移拖尾。</summary>
        /// <summary>五条悟专用蓝色能量束：独立蓝白配色与细线宽，绝不复用宿傩红/白斩击渲染。</summary>
        public void AddGojoBeam(Texture2D tex, Vector3 a, Vector3 b, Vector3 sideDir, float width, Color core, Color edge, float life, float delay = 0f) {
            Vector3 d = b - a; float len = d.Length(); if (len < 0.001f) return;
            Vector3 sd = sideDir - d / len * Vector3.Dot(sideDir, d / len);
            if (sd.LengthSquared() < 1e-6f) return;
            sd = Vector3.Normalize(sd);
            Beams.Add(new BeamFx { Tex = tex, A = a, B = b, Side = sd, Width = MathUtils.Clamp(width, 0.035f, 1.2f), Core = core, Edge = edge, Life = life, Delay = delay, Gojo = true });
        }

        public void AddBeam(Texture2D tex, Vector3 a, Vector3 b, Vector3 sideDir, float width, Color core, Color edge, float life, float delay = 0f) {
            if (Beams.Count >= MaxBeams) Beams.RemoveAt(0);
            float w = BladeWidth;
            Vector3 sd = sideDir.LengthSquared() > 1e-6f ? Vector3.Normalize(sideDir) : Vector3.UnitY;
            Beams.Add(new BeamFx { Tex = tex, A = a, B = b, Side = sd, Width = w, Core = core, Edge = edge, Life = life, Delay = delay });
        }

        /// <summary>空间斩专用：纯白核心 + 漆黑空间裂隙边缘（无任何红色）。</summary>
        public void AddVoidBeam(Vector3 a, Vector3 b, float life, float delay = 0f) {
            if (Beams.Count >= MaxBeams) Beams.RemoveAt(0);
            Beams.Add(new BeamFx { Tex = null, A = a, B = b, Side = Vector3.UnitY, Width = BladeWidth, Core = new Color(255, 255, 255, 255), Edge = new Color(0, 0, 0, 255), Life = life, Delay = delay, Void = true });
        }

        public void AddThickCross(Texture2D tex, Vector3 center, Vector3 forward, float len, float width, Color core, float life, float angle0 = 0f, float delay = 0f) {
            float w = BladeWidth;
            len = MathUtils.Clamp(len, 2f, 10f);
            Vector3 f = Vector3.Normalize(forward);
            Vector3 up = MathF.Abs(f.Y) > 0.9f ? Vector3.UnitX : Vector3.UnitY;
            Vector3 r = Vector3.Normalize(Vector3.Cross(f, up));
            Vector3 u = Vector3.Normalize(Vector3.Cross(r, f));
            Color edge = new Color(70, 6, 14, 245);
            for (int k = 0; k < 2; k++) {
                float a = angle0 + k * MathF.PI * 0.5f;
                Vector3 longAx = r * MathF.Cos(a) + u * MathF.Sin(a);
                Vector3 shortAx = -r * MathF.Sin(a) + u * MathF.Cos(a);
                Vector3 hl = longAx * (len * 0.5f);
                AddBeam(tex, center - hl, center + hl, shortAx, w, core, edge, life, delay);
            }
        }

        public void AddCross(Texture2D tex, Vector3 center, Vector3 forward, float len, float width, Color col, float life, float angle0 = 0f) {
            AddThickCross(tex, center, forward, len, width, new Color(255, 245, 250), life, angle0, 0f);
        }

        public void AddArc(Texture2D tex, List<Vector3> pts, float width, Color col, float life, float delay = 0f) {
            if (Arcs.Count >= MaxArcs) Arcs.RemoveAt(0);
            Arcs.Add(new ArcFx { Tex = tex, Pts = new List<Vector3>(pts), Width = BladeWidth, Col = col, Life = life, Delay = delay, Thick = true,
                Core = new Color(255, 248, 252), Edge = new Color(125, 10, 30) });
        }

        public void AddThickArc(List<Vector3> pts, float width, Color core, Color edge, float life, float delay = 0f) {
            if (Arcs.Count >= MaxArcs) Arcs.RemoveAt(0);
            Arcs.Add(new ArcFx { Pts = new List<Vector3>(pts), Width = BladeWidth, Core = core, Edge = edge, Life = life, Delay = delay, Thick = true });
        }

        public void AddGrid(Texture2D tex, Vector3 origin, Vector3 u, Vector3 v, Vector3 f, float halfU, float halfV, float depth, Color col, float life) {
            if (Grids.Count >= MaxGrids) Grids.RemoveAt(0);
            Grids.Add(new GridFx { Tex = tex, Origin = origin, U = Vector3.Normalize(u), V = Vector3.Normalize(v), F = Vector3.Normalize(f), HalfU = halfU, HalfV = halfV, Depth = depth, Col = col, Life = life });
        }

        public void AddShrine(Texture2D tex, Vector3 pos, float scale, float life, Color col, float delay = 0f, float riseFrom = 0f, float riseDur = 0f) {
            if (Shrines.Count >= MaxShrines) Shrines.RemoveAt(0);
            Shrines.Add(new ShrineFx { Tex = tex, Pos = pos, Scale = scale, Life = life, Col = col, Delay = delay, RiseFrom = riseFrom, RiseDur = riseDur });
        }

        public void AddShrine3D(Texture2D atlas, Vector3 basePos, float scale, float life, Color col, float delay, float riseFrom, float riseDur, float yaw) {
            if (Shrines.Count >= MaxShrines) Shrines.RemoveAt(0);
            Shrines.Add(new ShrineFx { Tex = atlas, Pos = basePos, Scale = scale, Life = life, Col = col, Delay = delay, RiseFrom = riseFrom, RiseDur = riseDur, Yaw = yaw, Is3D = true });
        }

        // 领域展开专用：神龛跟随玩家，正后方 FollowBehind 格、朝向与玩家前进方向一致（玩家回头正对神龛正面）
        public void AddShrine3DFollow(Texture2D atlas, ComponentPlayer owner, float behind, float heightOffset, float scale, float life, Color col, float delay, float riseFrom, float riseDur) {
            if (Shrines.Count >= MaxShrines) Shrines.RemoveAt(0);
            ShrineFx s = new ShrineFx { Tex = atlas, Scale = scale, Life = life, Col = col, Delay = delay, RiseFrom = riseFrom, RiseDur = riseDur, Is3D = true, FollowOwner = owner, FollowBehind = behind, FollowHeightOffset = heightOffset };
            UpdateFollowShrine(s, true);
            Shrines.Add(s);
        }

        static void UpdateFollowShrine(ShrineFx s, bool force = false) {
            if (s == null || s.FollowOwner == null) return;
            if (PreviewFreezeFollow && !force) return;
            try {
                ComponentBody body = s.FollowOwner.ComponentBody;
                if (body == null) return;
                Vector3 f = body.Matrix.Forward;
                f.Y = 0f;
                if (f.LengthSquared() < 1e-4f) f = Vector3.UnitZ;
                f = Vector3.Normalize(f);
                float groundY = MathF.Floor(body.Position.Y - 1f);
                s.Pos = new Vector3(body.Position.X, groundY + s.FollowHeightOffset, body.Position.Z) - f * s.FollowBehind;
                // 模型正面为局部 +Z：yaw=atan2(f.X,f.Z) 使正面朝向玩家前进方向（玩家转身 180° 正对神龛正面）
                s.Yaw = MathF.Atan2(f.X, f.Z);
            } catch { }
        }

        static List<Vector3> ClipPoly(List<Vector3> poly, Vector3 n, float planeD, bool keepPositive) {
            var res = new List<Vector3>();
            if (poly == null || poly.Count == 0) return res;
            float Sign(Vector3 p) => (Vector3.Dot(n, p) - planeD) * (keepPositive ? 1f : -1f);
            for (int i = 0; i < poly.Count; i++) {
                Vector3 a = poly[i], b = poly[(i + 1) % poly.Count];
                float da = Sign(a), db = Sign(b);
                bool ina = da >= -1e-5f, inb = db >= -1e-5f;
                if (ina) res.Add(a);
                if (ina != inb) {
                    float t = da / (da - db);
                    res.Add(a + (b - a) * MathUtils.Clamp(t, 0f, 1f));
                }
            }
            return res;
        }

        static Vector2 FaceUv(Vector3 p, int face, int slot) {
            float lu, lv;
            switch (face) {
                case 0: case 1: lu = p.Z; lv = p.Y; break;
                case 2: case 3: lu = p.X; lv = p.Z; break;
                default: lu = p.X; lv = p.Y; break;
            }
            float u0 = (slot % 16) / 16f, v0 = (slot / 16) / 16f;
            return new Vector2(u0 + MathUtils.Clamp(lu, 0f, 1f) / 16f, v0 + MathUtils.Clamp(lv, 0f, 1f) / 16f);
        }

        static void AddClippedFace(List<Face> dst, Vector3[] quad, int face, int slot, Vector3 n, float planeD, bool keepPositive) {
            var clipped = ClipPoly(new List<Vector3>(quad), n, planeD, keepPositive);
            if (clipped.Count < 3) return;
            var f = new Face { Cap = false };
            foreach (var p in clipped) { f.Pts.Add(p); f.Uvs.Add(FaceUv(p, face, slot)); }
            dst.Add(f);
        }

        /// <summary>Cube-Plane 裁切：对立方体 12 条棱与切平面求交，生成带原贴图 UV 的下半/上半块 + 截面多边形。</summary>
        public SliceFx AddSlice(SubsystemTerrain terrain, int x, int y, int z, int value, Vector3 planePoint, Vector3 n, Texture2D capTex) {
            Vector3 origin = new Vector3(x, y, z);
            float planeD = Vector3.Dot(n, planePoint - origin);
            int content = Terrain.ExtractContents(value);
            Block block = null;
            try { block = BlocksManager.Blocks[content]; } catch { }
            int[] slots = new int[6];
            for (int f = 0; f < 6; f++) {
                try { slots[f] = block != null ? block.GetFaceTextureSlot(f, value) : 0; } catch { slots[f] = 0; }
            }
            var lower = new List<Face>(); var upper = new List<Face>();
            bool upperPositive = n.Y >= 0f;
            Vector3[][] faces = new Vector3[][] {
                new[]{ new Vector3(0,0,0), new Vector3(0,0,1), new Vector3(0,1,1), new Vector3(0,1,0) },
                new[]{ new Vector3(1,0,0), new Vector3(1,1,0), new Vector3(1,1,1), new Vector3(1,0,1) },
                new[]{ new Vector3(0,0,0), new Vector3(1,0,0), new Vector3(1,0,1), new Vector3(0,0,1) },
                new[]{ new Vector3(0,1,0), new Vector3(0,1,1), new Vector3(1,1,1), new Vector3(1,1,0) },
                new[]{ new Vector3(0,0,0), new Vector3(0,1,0), new Vector3(1,1,0), new Vector3(1,0,0) },
                new[]{ new Vector3(0,0,1), new Vector3(1,0,1), new Vector3(1,1,1), new Vector3(0,1,1) }
            };
            for (int f = 0; f < 6; f++) {
                AddClippedFace(lower, faces[f], f, slots[f], n, planeD, !upperPositive);
                AddClippedFace(upper, faces[f], f, slots[f], n, planeD, upperPositive);
            }
            // 12 条棱求交
            Vector3[] corners = new Vector3[] { new(0,0,0), new(1,0,0), new(1,0,1), new(0,0,1), new(0,1,0), new(1,1,0), new(1,1,1), new(0,1,1) };
            int[,] edges = { {0,1},{1,2},{2,3},{3,0},{4,5},{5,6},{6,7},{7,4},{0,4},{1,5},{2,6},{3,7} };
            var pts = new List<Vector3>();
            for (int e = 0; e < 12; e++) {
                Vector3 a = corners[edges[e, 0]], b = corners[edges[e, 1]];
                float da = Vector3.Dot(n, a) - planeD, db = Vector3.Dot(n, b) - planeD;
                if (MathF.Abs(da) < 1e-4f) { if (!pts.Contains(a)) pts.Add(a); }
                if (MathF.Abs(db) < 1e-4f) { if (!pts.Contains(b)) pts.Add(b); }
                if (da * db < 0f) {
                    float t = da / (da - db);
                    Vector3 p = a + (b - a) * t;
                    if (!pts.Contains(p)) pts.Add(p);
                }
            }
            if (pts.Count >= 3) {
                Vector3 c = Vector3.Zero; foreach (var p in pts) c += p; c /= pts.Count;
                Vector3 ax = MathF.Abs(n.Y) > 0.9f ? Vector3.UnitX : Vector3.Cross(n, Vector3.UnitY);
                ax = Vector3.Normalize(ax); Vector3 ay = Vector3.Normalize(Vector3.Cross(n, ax));
                pts.Sort((p, q) => {
                    float ap = MathF.Atan2(Vector3.Dot(p - c, ay), Vector3.Dot(p - c, ax));
                    float aq = MathF.Atan2(Vector3.Dot(q - c, ay), Vector3.Dot(q - c, ax));
                    return ap.CompareTo(aq);
                });
                var cap = new Face { Cap = true };
                foreach (var p in pts) {
                    cap.Pts.Add(p);
                    float u = 0.5f + Vector3.Dot(p - c, ax) / 1.2f, v = 0.5f + Vector3.Dot(p - c, ay) / 1.2f;
                    cap.Uvs.Add(new Vector2(MathUtils.Clamp(u, 0f, 1f), MathUtils.Clamp(v, 0f, 1f)));
                }
                lower.Add(cap); upper.Add(cap);
            }
            Vector3 down = new Vector3(0, -1, 0);
            Vector3 slide = down - n * Vector3.Dot(down, n);
            if (slide.Length() < 0.15f) slide = down;
            // 沿切面滑落的位移量控制在 0.34~0.48 格（缓缓错位）
            float mag = 0.34f + ((x * 31 + y * 17 + z * 13) & 7) * 0.02f;
            return new SliceFx { Origin = origin, SlideVec = Vector3.Normalize(slide) * mag, Upper = upper, Lower = lower, Atlas = null, CapTex = capTex, Hold = 0.25f, SlideDur = 1.25f, Life = 5.2f };
        }

        public override bool Simulate(float dt) {
            void Tick<T>(List<T> list, Func<T, bool> expired) where T : class {
                for (int i = list.Count - 1; i >= 0; i--) if (expired(list[i])) list.RemoveAt(i);
            }
            foreach (var q in Quads) { if (q.Delay > 0) q.Delay -= dt; else q.T += dt; }
            Tick(Quads, q => q.Delay <= 0 && q.T > q.Life);
            foreach (var b in Beams) { if (b.Delay > 0) b.Delay -= dt; else b.T += dt; }
            Tick(Beams, b => b.Delay <= 0 && b.T > b.Life);
            foreach (var a in Arcs) { if (a.Delay > 0) a.Delay -= dt; else a.T += dt; }
            Tick(Arcs, a => a.Delay <= 0 && a.T > a.Life);
            foreach (var g in Grids) g.T += dt;
            Tick(Grids, g => g.T > g.Life);
            foreach (var s in Shrines) {
                if (s.FollowOwner != null) UpdateFollowShrine(s);
                if (s.Delay > 0) s.Delay -= dt; else s.T += dt;
            }
            Tick(Shrines, s => s.Delay <= 0 && s.T > s.Life);
            foreach (var s in Slices) s.T += dt;
            Tick(Slices, s => s.T > s.Life);
            foreach (var b in WorldCutBatches) b.T += dt;
            Tick(WorldCutBatches, b => b.T > b.Life);
            foreach (var e in EntityCuts) e.T += dt;
            Tick(EntityCuts, e => e.T > e.Life);
            for (int i = Motes.Count - 1; i >= 0; i--) {
                var m = Motes[i];
                m.T += dt;
                m.Pos += m.Vel * dt;
                if (m.T > m.Life) Motes.RemoveAt(i);
            }
            for (int i = Orbs.Count - 1; i >= 0; i--) {
                var o = Orbs[i];
                o.T += dt;
                if (o.T > o.Life) Orbs.RemoveAt(i);
            }
            for (int i = VoidDomes.Count - 1; i >= 0; i--) {
                var d = VoidDomes[i];
                d.T += dt;
                if (d.T > d.Life) VoidDomes.RemoveAt(i);
            }
            return false;
        }

        static void QueueRibbon(FlatBatch3D batch, List<Vector3> pts, float width, Color col, Vector3 view, float alphaMul = 1f) {
            for (int i = 0; i + 1 < pts.Count; i++) {
                Vector3 p0 = pts[i], p1 = pts[i + 1];
                Vector3 tan = p1 - p0;
                if (tan.LengthSquared() < 1e-8f) continue;
                tan = Vector3.Normalize(tan);
                Vector3 side = Vector3.Cross(tan, view);
                if (side.Length() < 1e-4f) side = Vector3.Cross(tan, Vector3.UnitY);
                if (side.Length() < 1e-4f) side = Vector3.UnitX;
                side = Vector3.Normalize(side) * (width * 0.5f);
                Vector3 a = p0 - side, b = p0 + side, c = p1 + side, d = p1 - side;
                batch.QueueTriangle(a, b, c, col);
                batch.QueueTriangle(a, c, d, col);
            }
        }

        static void QueueBeamQuad(FlatBatch3D batch, Vector3 a, Vector3 b, Vector3 side, float width, Color c, float shift = 0f) {
            Vector3 h = side * (width * 0.5f) + side * shift;
            Vector3 p0 = a - h, p1 = a + h, p2 = b + h, p3 = b - h;
            batch.QueueTriangle(p0, p1, p2, c);
            batch.QueueTriangle(p0, p2, p3, c);
        }

        static void QueueFace(TexturedBatch3D batch, Face f, Vector3 origin, Color mul) {
            if (f.Pts.Count < 3) return;
            for (int i = 1; i + 1 < f.Pts.Count; i++)
                batch.QueueTriangle(origin + f.Pts[0], origin + f.Pts[i], origin + f.Pts[i + 1], f.Uvs[0], f.Uvs[i], f.Uvs[i + 1], mul);
        }

        // ===== 真正 3D 神龛模型：使用所给神龛图集 (malevolent_shrine_refined.png) 的多层屋顶/梁柱/鸟居/台阶真实网格（非方块搭建、非 2D 立绘） =====
        public class MeshQuad { public Vector3 A, B, C, D; public Vector2 UA, UB, UC, UD; }
        static List<MeshQuad> s_shrineMesh;

        static void AddMQ(List<MeshQuad> m, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector2 uv0, Vector2 uv1) {
            m.Add(new MeshQuad {
                A = a, B = b, C = c, D = d,
                UA = new Vector2(uv0.X, uv1.Y), UB = new Vector2(uv1.X, uv1.Y),
                UC = new Vector2(uv1.X, uv0.Y), UD = new Vector2(uv0.X, uv0.Y)
            });
        }

        static void AddBox(List<MeshQuad> m, Vector3 c, Vector3 s, Vector2 uv0, Vector2 uv1) {
            float x0 = c.X - s.X * 0.5f, x1 = c.X + s.X * 0.5f;
            float y0 = c.Y - s.Y * 0.5f, y1 = c.Y + s.Y * 0.5f;
            float z0 = c.Z - s.Z * 0.5f, z1 = c.Z + s.Z * 0.5f;
            AddMQ(m, new Vector3(x0, y0, z1), new Vector3(x1, y0, z1), new Vector3(x1, y1, z1), new Vector3(x0, y1, z1), uv0, uv1); // front
            AddMQ(m, new Vector3(x1, y0, z0), new Vector3(x0, y0, z0), new Vector3(x0, y1, z0), new Vector3(x1, y1, z0), uv0, uv1); // back
            AddMQ(m, new Vector3(x0, y0, z0), new Vector3(x0, y0, z1), new Vector3(x0, y1, z1), new Vector3(x0, y1, z0), uv0, uv1); // left
            AddMQ(m, new Vector3(x1, y0, z1), new Vector3(x1, y0, z0), new Vector3(x1, y1, z0), new Vector3(x1, y1, z1), uv0, uv1); // right
            AddMQ(m, new Vector3(x0, y1, z1), new Vector3(x1, y1, z1), new Vector3(x1, y1, z0), new Vector3(x0, y1, z0), uv0, uv1); // top
            AddMQ(m, new Vector3(x0, y0, z0), new Vector3(x1, y0, z0), new Vector3(x1, y0, z1), new Vector3(x0, y0, z1), uv0, uv1); // bottom
        }

        static void AddRoof(List<MeshQuad> m, float y0, float y1, float bw, float bd, float tw, float td, Vector2 uv0, Vector2 uv1) {
            Vector3 b0 = new(-bw * 0.5f, y0, bd * 0.5f), b1 = new(bw * 0.5f, y0, bd * 0.5f), b2 = new(bw * 0.5f, y0, -bd * 0.5f), b3 = new(-bw * 0.5f, y0, -bd * 0.5f);
            Vector3 t0 = new(-tw * 0.5f, y1, td * 0.5f), t1 = new(tw * 0.5f, y1, td * 0.5f), t2 = new(tw * 0.5f, y1, -td * 0.5f), t3 = new(-tw * 0.5f, y1, -td * 0.5f);
            AddMQ(m, b0, b1, t1, t0, uv0, uv1);
            AddMQ(m, b2, b3, t3, t2, uv0, uv1);
            AddMQ(m, b3, b0, t0, t3, uv0, uv1);
            AddMQ(m, b1, b2, t2, t1, uv0, uv1);
            AddMQ(m, t3, t2, t1, t0, uv0, uv1);
        }

        // 任意两点之间的方形截面棱柱（用于弯曲鸟居顶梁、巨大骨角、獠牙、注连绳、檐角翘起）
        static void AddBeamBox(List<MeshQuad> m, Vector3 a, Vector3 b, float halfW, float halfH, Vector2 uv0, Vector2 uv1) {
            Vector3 d = b - a;
            if (d.LengthSquared() < 1e-6f) return;
            Vector3 dir = Vector3.Normalize(d);
            Vector3 right = Vector3.Cross(dir, Vector3.UnitY);
            if (right.LengthSquared() < 0.01f) right = Vector3.UnitX; else right = Vector3.Normalize(right);
            Vector3 up = Vector3.Normalize(Vector3.Cross(right, dir));
            Vector3 r = right * halfW, u = up * halfH;
            Vector3 a0 = a - r - u, a1 = a + r - u, a2 = a + r + u, a3 = a - r + u;
            Vector3 b0 = b - r - u, b1 = b + r - u, b2 = b + r + u, b3 = b - r + u;
            AddMQ(m, a0, a1, b1, b0, uv0, uv1);
            AddMQ(m, a1, a2, b2, b1, uv0, uv1);
            AddMQ(m, a2, a3, b3, b2, uv0, uv1);
            AddMQ(m, a3, a0, b0, b3, uv0, uv1);
            AddMQ(m, a0, a3, a2, a1, uv0, uv1);
            AddMQ(m, b0, b1, b2, b3, uv0, uv1);
        }

        static void AddHorn(List<MeshQuad> m, Vector3[] pts, float r0, float r1, Vector2 uv0, Vector2 uv1) {
            for (int i = 0; i + 1 < pts.Length; i++) {
                float t = i / (float)(pts.Length - 1);
                float r = r0 + (r1 - r0) * t;
                AddBeamBox(m, pts[i], pts[i + 1], r, r, uv0, uv1);
            }
        }

        // 神龛正面/背面可单独贴骷髅或法阵的盒体
        static void AddSkullBox(List<MeshQuad> m, Vector3 c, Vector3 s, Vector2 front0, Vector2 front1, Vector2 side0, Vector2 side1, bool front = true, bool back = false, Vector2? back0 = null, Vector2? back1 = null) {
            float x0 = c.X - s.X * 0.5f, x1 = c.X + s.X * 0.5f;
            float y0 = c.Y - s.Y * 0.5f, y1 = c.Y + s.Y * 0.5f;
            float z0 = c.Z - s.Z * 0.5f, z1 = c.Z + s.Z * 0.5f;
            // 前面 (+Z)
            if (front) AddMQ(m, new Vector3(x0, y0, z1), new Vector3(x1, y0, z1), new Vector3(x1, y1, z1), new Vector3(x0, y1, z1), front0, front1);
            else AddMQ(m, new Vector3(x0, y0, z1), new Vector3(x1, y0, z1), new Vector3(x1, y1, z1), new Vector3(x0, y1, z1), side0, side1);
            // 后面 (-Z)
            if (back) {
                Vector2 b0 = back0 ?? front0, b1 = back1 ?? front1;
                // 背面从外看是左右镜像，翻转 U 保持正面观感
                m.Add(new MeshQuad {
                    A = new Vector3(x1, y0, z0), B = new Vector3(x0, y0, z0), C = new Vector3(x0, y1, z0), D = new Vector3(x1, y1, z0),
                    UA = new Vector2(b1.X, b1.Y), UB = new Vector2(b0.X, b1.Y), UC = new Vector2(b0.X, b0.Y), UD = new Vector2(b1.X, b0.Y)
                });
            } else {
                AddMQ(m, new Vector3(x1, y0, z0), new Vector3(x0, y0, z0), new Vector3(x0, y1, z0), new Vector3(x1, y1, z0), side0, side1);
            }
            AddMQ(m, new Vector3(x0, y0, z0), new Vector3(x0, y0, z1), new Vector3(x0, y1, z1), new Vector3(x0, y1, z0), side0, side1);
            AddMQ(m, new Vector3(x1, y0, z1), new Vector3(x1, y0, z0), new Vector3(x1, y1, z0), new Vector3(x1, y1, z1), side0, side1);
            AddMQ(m, new Vector3(x0, y1, z1), new Vector3(x1, y1, z1), new Vector3(x1, y1, z0), new Vector3(x0, y1, z0), side0, side1);
            AddMQ(m, new Vector3(x0, y0, z0), new Vector3(x1, y0, z0), new Vector3(x1, y0, z1), new Vector3(x0, y0, z1), side0, side1);
        }

        // 宿傩专属【伏魔御厨子】神龛：巨大黑红鸟居 + 四眼巨型骨颅 + 獠牙巨口门 + 黑瓦红脊 + 骨角/骷髅祭坛
        static List<MeshQuad> BuildShrineMesh() {
            var m = new List<MeshQuad>(420);
            // 图集区域（sukuna_shrine_atlas.png）
            Vector2 R0 = new(0.006f, 0.006f), R1 = new(0.174f, 0.174f);       // 暗红漆木
            Vector2 B0 = new(0.206f, 0.006f), B1 = new(0.374f, 0.174f);       // 焦黑漆木
            Vector2 N0 = new(0.406f, 0.006f), N1 = new(0.574f, 0.174f);       // 骨白
            Vector2 T0 = new(0.606f, 0.006f), T1 = new(0.774f, 0.174f);       // 黑瓦
            Vector2 G0 = new(0.806f, 0.006f), G1 = new(0.974f, 0.174f);       // 猩红发光
            Vector2 S0 = new(0.006f, 0.206f), S1 = new(0.474f, 0.674f);       // 四眼骨颅
            Vector2 M0 = new(0.506f, 0.206f), M1 = new(0.974f, 0.674f);       // 獠牙巨口
            Vector2 C0 = new(0.666f, 0.706f), C1 = new(0.974f, 0.974f);       // 血咒法阵
            Vector2 K0 = new(0.256f, 0.706f), K1 = new(0.424f, 0.874f);       // 黑石
            Vector2 F0 = new(0.456f, 0.706f), F1 = new(0.624f, 0.874f);       // 暗血肉

            // ===== 1) 黑石基座 + 台阶 + 血红裂纹 =====
            AddBox(m, new Vector3(0, 0.5f, 0), new Vector3(21.0f, 1.0f, 14.6f), K0, K1);
            AddBox(m, new Vector3(0, 1.12f, 0), new Vector3(19.2f, 0.3f, 12.8f), B0, B1);
            AddBox(m, new Vector3(0, 0.34f, 8.2f), new Vector3(7.4f, 0.68f, 1.5f), K0, K1);
            AddBox(m, new Vector3(0, 0.68f, 7.3f), new Vector3(8.6f, 0.68f, 1.5f), K0, K1);
            AddBox(m, new Vector3(0, 1.02f, 6.4f), new Vector3(9.8f, 0.68f, 1.5f), K0, K1);
            // 台阶与基座边缘的猩红熔光
            for (int i = 0; i < 3; i++) {
                float sy = 0.12f + i * 0.34f, sz = 8.95f - i * 0.9f;
                AddBox(m, new Vector3(0, sy, sz), new Vector3(6.4f + i * 0.9f, 0.09f, 0.08f), G0, G1);
            }
            AddBox(m, new Vector3(-10.52f, 0.62f, 0), new Vector3(0.12f, 0.16f, 13.2f), G0, G1);
            AddBox(m, new Vector3(10.52f, 0.62f, 0), new Vector3(0.12f, 0.16f, 13.2f), G0, G1);

            // ===== 2) 巨大黑红鸟居（z=8.8） =====
            foreach (float px in new[] { -6.4f, 6.4f }) {
                AddBox(m, new Vector3(px, 1.55f, 8.8f), new Vector3(1.95f, 1.25f, 1.95f), B0, B1);          // 黑石柱础
                AddBox(m, new Vector3(px, 6.55f, 8.8f), new Vector3(1.25f, 10.55f, 1.25f), R0, R1);        // 朱红大柱
                AddBox(m, new Vector3(px, 2.4f, 8.8f), new Vector3(1.45f, 0.28f, 1.45f), B0, B1);           // 黑箍
                AddBox(m, new Vector3(px, 10.55f, 8.8f), new Vector3(1.46f, 0.34f, 1.46f), N0, N1);         // 骨环
                AddBox(m, new Vector3(px, 5.9f, 9.45f), new Vector3(0.16f, 6.2f, 0.08f), G0, G1);           // 柱身血纹
            }
            AddBox(m, new Vector3(0, 9.35f, 8.8f), new Vector3(15.8f, 0.68f, 0.82f), R0, R1);               // 贯梁
            AddBox(m, new Vector3(0, 11.25f, 8.8f), new Vector3(15.2f, 0.42f, 1.02f), B0, B1);              // 岛木
            AddBox(m, new Vector3(0, 12.08f, 8.8f), new Vector3(14.2f, 0.82f, 1.3f), B0, B1);               // 笠木中段
            AddBox(m, new Vector3(0, 11.64f, 8.8f), new Vector3(14.6f, 0.14f, 1.36f), R0, R1);              // 笠木红边
            // 鸟居笠木两端向上翘起（曲面分段）
            foreach (float sgn in new[] { -1f, 1f }) {
                Vector3[] pts = {
                    new Vector3(sgn * 7.0f, 12.08f, 8.8f), new Vector3(sgn * 8.4f, 12.28f, 8.8f),
                    new Vector3(sgn * 9.6f, 12.85f, 8.8f), new Vector3(sgn * 10.5f, 13.62f, 8.8f),
                    new Vector3(sgn * 10.95f, 14.4f, 8.8f)
                };
                AddHorn(m, pts, 0.55f, 0.34f, B0, B1);
                // 翘角尖端骨刺
                AddBeamBox(m, pts[4], pts[4] + new Vector3(sgn * 0.55f, 0.95f, 0), 0.2f, 0.2f, N0, N1);
            }
            // 中央匾额：黑漆底 + 血咒法阵
            AddBox(m, new Vector3(0, 10.52f, 9.02f), new Vector3(2.65f, 2.05f, 0.36f), B0, B1);
            AddMQ(m, new Vector3(-1.18f, 9.62f, 9.23f), new Vector3(1.18f, 9.62f, 9.23f), new Vector3(1.18f, 11.42f, 9.23f), new Vector3(-1.18f, 11.42f, 9.23f), C0, C1);
            AddBox(m, new Vector3(-1.45f, 10.52f, 9.12f), new Vector3(0.16f, 2.35f, 0.42f), N0, N1);
            AddBox(m, new Vector3(1.45f, 10.52f, 9.12f), new Vector3(0.16f, 2.35f, 0.42f), N0, N1);
            AddBox(m, new Vector3(0, 11.72f, 9.12f), new Vector3(3.2f, 0.18f, 0.42f), N0, N1);
            AddBox(m, new Vector3(0, 9.32f, 9.12f), new Vector3(3.2f, 0.18f, 0.42f), N0, N1);

            // 注连绳（骨白粗绳，下垂弧线）+ 悬挂小骨颅与血咒符
            Vector3 prev = new Vector3(-5.9f, 10.98f, 9.45f);
            for (int i = 1; i <= 12; i++) {
                float t = i / 12f, x = -5.9f + 11.8f * t;
                float y = 10.98f - 0.95f * (1f - MathF.Pow(t * 2f - 1f, 2f));
                Vector3 cur = new Vector3(x, y, 9.45f);
                AddBeamBox(m, prev, cur, 0.2f, 0.2f, N0, N1);
                prev = cur;
            }
            for (int i = 0; i < 5; i++) {
                float t = 0.16f + i * 0.17f, x = -5.9f + 11.8f * t;
                float y = 10.98f - 0.95f * (1f - MathF.Pow(t * 2f - 1f, 2f));
                if (i % 2 == 0) {
                    AddSkullBox(m, new Vector3(x, y - 0.62f, 9.48f), new Vector3(0.72f, 0.72f, 0.52f), S0, S1, N0, N1);
                } else {
                    AddBox(m, new Vector3(x, y - 0.68f, 9.46f), new Vector3(0.48f, 1.18f, 0.08f), B0, B1);
                    AddBox(m, new Vector3(x, y - 0.68f, 9.51f), new Vector3(0.28f, 0.82f, 0.05f), G0, G1);
                }
            }

            // ===== 3) 主殿（焦黑木 + 朱红墙板 + 骨柱） =====
            AddBox(m, new Vector3(0, 4.72f, 0), new Vector3(12.6f, 7.1f, 6.6f), B0, B1);
            // 正面朱红墙板与窗
            foreach (float sx in new[] { -1f, 1f }) {
                AddBox(m, new Vector3(sx * 4.72f, 4.6f, 3.34f), new Vector3(2.55f, 5.8f, 0.24f), R0, R1);
                AddBox(m, new Vector3(sx * 4.72f, 4.8f, 3.48f), new Vector3(1.35f, 3.35f, 0.1f), G0, G1);
                for (int b = -1; b <= 1; b++)
                    AddBox(m, new Vector3(sx * 4.72f + b * 0.46f, 4.8f, 3.56f), new Vector3(0.14f, 3.5f, 0.12f), B0, B1);
                AddBox(m, new Vector3(sx * 4.72f, 4.8f, 3.57f), new Vector3(1.5f, 0.14f, 0.12f), B0, B1);
                AddBox(m, new Vector3(sx * 4.72f, 3.3f, 3.57f), new Vector3(1.5f, 0.14f, 0.12f), B0, B1);
                AddBox(m, new Vector3(sx * 4.72f, 6.3f, 3.57f), new Vector3(1.5f, 0.14f, 0.12f), B0, B1);
            }
            // 前排朱红立柱 + 黑础 + 骨箍
            foreach (float px in new[] { -5.9f, -2.45f, 2.45f, 5.9f }) {
                AddBox(m, new Vector3(px, 4.5f, 3.55f), new Vector3(0.72f, 7.2f, 0.72f), R0, R1);
                AddBox(m, new Vector3(px, 1.15f, 3.55f), new Vector3(1.02f, 0.55f, 1.02f), B0, B1);
                AddBox(m, new Vector3(px, 8.0f, 3.55f), new Vector3(0.92f, 0.24f, 0.92f), N0, N1);
                AddBox(m, new Vector3(px, 5.8f, 4.0f), new Vector3(0.1f, 4.6f, 0.06f), G0, G1);
            }
            // 獠牙巨口正门
            AddBox(m, new Vector3(0, 4.4f, 3.44f), new Vector3(3.9f, 5.6f, 0.28f), B0, B1);
            AddMQ(m, new Vector3(-1.78f, 1.78f, 3.63f), new Vector3(1.78f, 1.78f, 3.63f), new Vector3(1.78f, 7.05f, 3.63f), new Vector3(-1.78f, 7.05f, 3.63f), M0, M1);
            // 门框血骨獠牙（左右各 5 根 + 顶部 4 根）
            for (int i = 0; i < 5; i++) {
                float fy = 2.2f + i * 1.02f;
                float len = 0.72f - MathF.Abs(i - 2) * 0.08f;
                AddBeamBox(m, new Vector3(-2.15f, fy, 3.74f), new Vector3(-2.15f + len, fy + 0.1f, 3.74f), 0.17f, 0.17f, N0, N1);
                AddBeamBox(m, new Vector3(2.15f, fy, 3.74f), new Vector3(2.15f - len, fy + 0.1f, 3.74f), 0.17f, 0.17f, N0, N1);
            }
            for (int i = 0; i < 4; i++) {
                float fx = -1.05f + i * 0.7f;
                AddBeamBox(m, new Vector3(fx, 7.32f, 3.74f), new Vector3(fx, 6.72f + MathF.Abs(i - 1.5f) * 0.08f, 3.74f), 0.17f, 0.17f, N0, N1);
            }
            // 侧面骨肋（左右各 4 根竖骨 + 2 道横骨）
            foreach (float sx in new[] { -6.42f, 6.42f }) {
                for (int i = 0; i < 4; i++)
                    AddBox(m, new Vector3(sx, 4.5f, -2.3f + i * 1.55f), new Vector3(0.46f, 6.4f, 0.36f), N0, N1);
                AddBox(m, new Vector3(sx, 3.0f, 0), new Vector3(0.32f, 0.34f, 5.8f), N0, N1);
                AddBox(m, new Vector3(sx, 6.3f, 0), new Vector3(0.32f, 0.34f, 5.8f), N0, N1);
            }
            // 背面：巨大血咒法阵 + 两侧骨肋 + 小型四眼骨颅
            AddBox(m, new Vector3(0, 4.7f, -3.38f), new Vector3(6.4f, 5.4f, 0.16f), B0, B1);
            m.Add(new MeshQuad {
                A = new Vector3(3.0f, 2.2f, -3.5f), B = new Vector3(-3.0f, 2.2f, -3.5f), C = new Vector3(-3.0f, 7.2f, -3.5f), D = new Vector3(3.0f, 7.2f, -3.5f),
                UA = new Vector2(C1.X, C1.Y), UB = new Vector2(C0.X, C1.Y), UC = new Vector2(C0.X, C0.Y), UD = new Vector2(C1.X, C0.Y)
            });
            foreach (float sx in new[] { -4.9f, 4.9f }) {
                for (int i = 0; i < 3; i++)
                    AddBox(m, new Vector3(sx, 4.6f, -3.4f), new Vector3(0.4f, 6.2f, 0.34f), N0, N1);
            }

            // ===== 4) 双层黑瓦屋顶（红脊、血檐、骨角翘檐） =====
            AddBox(m, new Vector3(0, 8.32f, 0), new Vector3(16.6f, 0.34f, 9.8f), R0, R1);
            AddBox(m, new Vector3(0, 8.62f, 0), new Vector3(17.2f, 0.38f, 10.4f), B0, B1);
            AddRoof(m, 8.75f, 10.9f, 17.2f, 10.4f, 12.6f, 6.2f, T0, T1);
            // 下层屋檐四角翘起骨角
            foreach (float sx in new[] { -1f, 1f })
                foreach (float sz in new[] { -1f, 1f }) {
                    Vector3[] epts = {
                        new Vector3(sx * 8.3f, 8.85f, sz * 4.95f), new Vector3(sx * 9.25f, 9.25f, sz * 5.55f),
                        new Vector3(sx * 9.95f, 9.95f, sz * 5.95f), new Vector3(sx * 10.25f, 10.85f, sz * 6.15f)
                    };
                    AddHorn(m, epts, 0.36f, 0.16f, B0, B1);
                    AddBeamBox(m, epts[3], epts[3] + new Vector3(sx * 0.2f, 0.55f, sz * 0.12f), 0.12f, 0.12f, N0, N1);
                }
            // 上层楼身 + 上屋顶
            AddBox(m, new Vector3(0, 11.5f, 0), new Vector3(9.8f, 2.1f, 4.9f), B0, B1);
            AddBox(m, new Vector3(0, 11.55f, 2.55f), new Vector3(7.2f, 1.4f, 0.2f), R0, R1);
            AddBox(m, new Vector3(0, 11.55f, 2.66f), new Vector3(5.2f, 0.9f, 0.08f), G0, G1);
            for (int i = -2; i <= 2; i++) AddBox(m, new Vector3(i * 1.0f, 11.55f, 2.72f), new Vector3(0.16f, 1.25f, 0.1f), B0, B1);
            AddBox(m, new Vector3(0, 12.62f, 0), new Vector3(11.4f, 0.3f, 5.8f), R0, R1);
            AddRoof(m, 12.75f, 14.95f, 11.8f, 6.2f, 5.6f, 2.3f, T0, T1);
            AddBox(m, new Vector3(0, 15.1f, 0), new Vector3(6.2f, 0.55f, 1.0f), B0, B1);
            AddBox(m, new Vector3(0, 15.43f, 0), new Vector3(5.4f, 0.14f, 0.86f), R0, R1);
            // 上屋顶檐角小骨角
            foreach (float sx in new[] { -1f, 1f })
                foreach (float sz in new[] { -1f, 1f }) {
                    Vector3[] epts = {
                        new Vector3(sx * 5.75f, 12.9f, sz * 3.0f), new Vector3(sx * 6.55f, 13.35f, sz * 3.45f),
                        new Vector3(sx * 6.95f, 14.2f, sz * 3.75f)
                    };
                    AddHorn(m, epts, 0.26f, 0.12f, B0, B1);
                }
            // 屋脊骨刺（中央最高，两侧递减）+ 两端巨角
            for (int i = -2; i <= 2; i++) {
                float h = 1.15f - MathF.Abs(i) * 0.18f;
                AddHorn(m, new[] { new Vector3(i * 1.05f, 15.42f, 0), new Vector3(i * 1.28f, 15.72f, 0), new Vector3(i * 1.45f, 15.42f + h, 0) }, 0.24f, 0.08f, N0, N1);
            }
            foreach (float sgn in new[] { -1f, 1f }) {
                Vector3[] rpts = {
                    new Vector3(sgn * 3.0f, 15.15f, 0), new Vector3(sgn * 4.2f, 15.9f, 0),
                    new Vector3(sgn * 4.95f, 17.1f, 0), new Vector3(sgn * 4.75f, 18.45f, 0)
                };
                AddHorn(m, rpts, 0.48f, 0.14f, N0, N1);
            }

            // ===== 5) 巨幅四眼骨颅（伏魔御厨子核心徽记） + 3D 骨角 + 侧颅 =====
            AddBox(m, new Vector3(0, 10.65f, 4.45f), new Vector3(4.95f, 4.95f, 2.3f), B0, B1);
            AddSkullBox(m, new Vector3(0, 10.75f, 4.68f), new Vector3(4.9f, 4.85f, 2.5f), S0, S1, N0, N1, true, false);
            // 巨颅下颚 + 獠牙
            AddBox(m, new Vector3(0, 8.06f, 4.75f), new Vector3(3.25f, 1.15f, 2.1f), N0, N1);
            AddBox(m, new Vector3(0, 7.52f, 4.85f), new Vector3(2.6f, 0.36f, 1.9f), R0, R1);
            for (int i = -2; i <= 2; i++) {
                float fx = i * 0.56f;
                AddBeamBox(m, new Vector3(fx, 8.35f, 5.75f), new Vector3(fx, 7.58f + MathF.Abs(i) * 0.08f, 5.75f), 0.16f, 0.16f, N0, N1);
            }
            // 四眼巨颅两侧上扫的巨型骨角（3D 轮廓）
            foreach (float sgn in new[] { -1f, 1f }) {
                Vector3[] hpts = {
                    new Vector3(sgn * 2.15f, 12.35f, 4.45f), new Vector3(sgn * 3.55f, 13.35f, 4.35f),
                    new Vector3(sgn * 4.8f, 14.75f, 4.2f), new Vector3(sgn * 5.45f, 16.35f, 4.05f),
                    new Vector3(sgn * 5.1f, 17.85f, 3.9f)
                };
                AddHorn(m, hpts, 0.72f, 0.2f, N0, N1);
                // 角根骨环 + 血纹
                AddBeamBox(m, new Vector3(sgn * 2.12f, 12.32f, 4.45f), new Vector3(sgn * 2.5f, 12.65f, 4.43f), 0.86f, 0.86f, B0, B1);
                AddBeamBox(m, new Vector3(sgn * 3.55f, 13.35f, 4.35f), new Vector3(sgn * 3.62f, 13.45f, 4.34f), 0.62f, 0.62f, R0, R1);
            }
            // 巨颅两侧较小四眼骨颅（共 2 个）
            foreach (float sgn in new[] { -1f, 1f }) {
                AddSkullBox(m, new Vector3(sgn * 6.55f, 9.55f, 4.95f), new Vector3(2.0f, 2.0f, 1.45f), S0, S1, N0, N1);
                AddHorn(m, new[] { new Vector3(sgn * 7.15f, 10.45f, 4.95f), new Vector3(sgn * 7.95f, 11.25f, 4.85f), new Vector3(sgn * 8.1f, 12.35f, 4.7f) }, 0.28f, 0.09f, N0, N1);
            }
            // 巨颅后方暗红血环（法阵光环）
            for (int i = 0; i < 16; i++) {
                float a0 = i / 16f * MathF.Tau, a1 = (i + 1) / 16f * MathF.Tau;
                float rr = 4.4f;
                Vector3 p0 = new Vector3(MathF.Cos(a0) * rr, 10.8f + MathF.Sin(a0) * rr, 3.2f);
                Vector3 p1 = new Vector3(MathF.Cos(a1) * rr, 10.8f + MathF.Sin(a1) * rr, 3.2f);
                AddBeamBox(m, p0, p1, 0.11f, 0.11f, G0, G1);
            }

            // ===== 6) 前方骷髅祭坛 + 血火盆（鸟居与主殿之间 z=6.4） =====
            AddBox(m, new Vector3(0, 1.35f, 6.55f), new Vector3(5.4f, 1.35f, 2.1f), K0, K1);
            AddBox(m, new Vector3(0, 1.4f, 7.62f), new Vector3(4.8f, 0.95f, 0.08f), R0, R1);
            AddBox(m, new Vector3(0, 2.1f, 6.55f), new Vector3(6.0f, 0.22f, 2.5f), B0, B1);
            for (int i = -2; i <= 2; i++) {
                float sz = (i == 0) ? 1.15f : 0.86f;
                float y = 2.21f + sz * 0.5f;
                AddSkullBox(m, new Vector3(i * 1.06f, y, 6.55f), new Vector3(sz, sz, sz * 0.8f), S0, S1, N0, N1);
            }
            // 骨烛 + 血焰
            foreach (float sx in new[] { -2.55f, 2.55f }) {
                AddBox(m, new Vector3(sx, 2.75f, 6.2f), new Vector3(0.2f, 1.05f, 0.2f), N0, N1);
                AddBox(m, new Vector3(sx, 3.38f, 6.2f), new Vector3(0.28f, 0.34f, 0.28f), G0, G1);
                AddBox(m, new Vector3(sx, 1.3f, 6.0f), new Vector3(0.95f, 0.95f, 0.95f), B0, B1);
                AddBox(m, new Vector3(sx, 1.95f, 6.0f), new Vector3(0.6f, 0.55f, 0.6f), G0, G1);
            }
            // 主殿两侧悬挂血红灯笼（黑骨笼 + 猩红内芯）
            foreach (float sx in new[] { -8.0f, 8.0f }) {
                AddBox(m, new Vector3(sx, 7.1f, 3.7f), new Vector3(0.12f, 1.7f, 0.12f), N0, N1);
                AddBox(m, new Vector3(sx, 5.6f, 3.7f), new Vector3(1.25f, 1.55f, 1.25f), B0, B1);
                AddBox(m, new Vector3(sx, 5.6f, 3.72f), new Vector3(0.86f, 1.14f, 1.3f), G0, G1);
                AddBox(m, new Vector3(sx, 6.42f, 3.7f), new Vector3(1.5f, 0.2f, 1.5f), B0, B1);
                AddBox(m, new Vector3(sx, 4.78f, 3.7f), new Vector3(1.5f, 0.2f, 1.5f), B0, B1);
            }
            return m;
        }

        public override void Draw(Camera camera) {
            if (Empty || SubsystemParticles == null) return;
            PrimitivesRenderer3D pr = SubsystemParticles.PrimitivesRenderer;
            Vector3 view = camera.ViewDirection;

            // 1) 贴图四边形
            foreach (var q in Quads) {
                if (q.Delay > 0 || q.Tex == null) continue;
                float a = 1f - MathUtils.Clamp(q.T / Math.Max(0.01f, q.Life), 0f, 1f);
                if (a <= 0.01f) continue;
                var batch = pr.TexturedBatch(q.Tex, true, 0, DepthStencilState.DepthRead, RasterizerState.CullNone, q.Additive ? BlendState.Additive : BlendState.AlphaBlend, SamplerState.PointClamp);
                batch.QueueQuad(q.A, q.B, q.C, q.D, q.UA, q.UB, q.UC, q.UD, q.Col * a);
            }

            // 1.5) 极淡再生粒子（常驻反转术式）：相机朝向小菱形光点
            if (Motes.Count > 0) {
                var mb = pr.FlatBatch(0, DepthStencilState.DepthRead, RasterizerState.CullNone, BlendState.Additive);
                Vector3 right = Vector3.Cross(view, Vector3.UnitY);
                if (right.LengthSquared() < 1e-5f) right = Vector3.UnitX;
                right = Vector3.Normalize(right);
                Vector3 up = Vector3.Normalize(Vector3.Cross(right, view));
                foreach (var m in Motes) {
                    float k = MathUtils.Clamp(m.T / Math.Max(0.01f, m.Life), 0f, 1f);
                    float a = MathF.Sin(k * MathF.PI);
                    if (a <= 0.02f) continue;
                    float sz = m.Size * (0.65f + 0.35f * a);
                    Vector3 c = m.Pos;
                    Vector3 p0 = c + right * sz;
                    Vector3 p1 = c + up * sz * 0.72f;
                    Vector3 p2 = c - right * sz;
                    Vector3 p3 = c - up * sz * 0.72f;
                    Color col = new Color(m.Col.R, m.Col.G, m.Col.B, (int)MathUtils.Clamp(m.Col.A * a, 0f, 255f));
                    mb.QueueTriangle(p0, p1, p2, col);
                    mb.QueueTriangle(p0, p2, p3, col);
                }
            }

            // 1.8) 五条悟矢量球体（苍/赫/茈）与无量空处半球结界（纯程序化矢量绘制）
            if (Orbs.Count > 0 || VoidDomes.Count > 0) {
                var alphaB = pr.FlatBatch(0, DepthStencilState.DepthRead, RasterizerState.CullNone, BlendState.AlphaBlend);
                var addB = pr.FlatBatch(0, DepthStencilState.DepthRead, RasterizerState.CullNone, BlendState.Additive);
                // 五条悟能量球实心核心：不透明、写深度、背面剔除；光晕层先绘、实心球后绘覆盖中心
                var solidB = pr.FlatBatch(0, DepthStencilState.Default, RasterizerState.CullCounterClockwise, BlendState.Opaque);
                var hiB = pr.FlatBatch(0, DepthStencilState.DepthRead, RasterizerState.CullNone, BlendState.Additive);
                Vector3 cr = Vector3.Cross(view, Vector3.UnitY);
                if (cr.LengthSquared() < 1e-5f) cr = Vector3.UnitX;
                cr = Vector3.Normalize(cr);
                Vector3 cu = Vector3.Normalize(Vector3.Cross(cr, view));
                void Disc(FlatBatch3D b, Vector3 c, float r, Color col) {
                    if (r <= 0.001f) return;
                    Vector3 prev = c + cr * r;
                    for (int i = 1; i <= 48; i++) {
                        float a = i / 48f * MathF.Tau;
                        Vector3 p = c + cr * (MathF.Cos(a) * r) + cu * (MathF.Sin(a) * r);
                        b.QueueTriangle(c, prev, p, col);
                        prev = p;
                    }
                }
                void Circle3D(FlatBatch3D b, Vector3 c, Vector3 ax, Vector3 ay, float r, Color col, float w, int seg = 28) {
                    Vector3 prev = c + ax * r;
                    for (int i = 1; i <= seg; i++) {
                        float a = i / (float)seg * MathF.Tau;
                        Vector3 p = c + ax * (MathF.Cos(a) * r) + ay * (MathF.Sin(a) * r);
                        Vector3 tan = p - prev;
                        if (tan.LengthSquared() > 1e-8f) {
                            Vector3 side = Vector3.Normalize(Vector3.Cross(tan, view)) * w;
                            b.QueueTriangle(prev - side, prev + side, p + side, col);
                            b.QueueTriangle(prev - side, p + side, p - side, col);
                        }
                        prev = p;
                    }
                }
                foreach (var d in VoidDomes) {
                    float fadeIn = MathUtils.Clamp(d.T * 2.0f, 0f, 1f);
                    float fadeOut = MathUtils.Clamp((d.Life - d.T) / 1.2f, 0f, 1f);
                    float al = d.Alpha * MathF.Min(fadeIn, fadeOut);
                    if (al <= 0.01f) continue;
                    float R = d.Radius;
                    Vector3 C = d.Center;
                    float t = d.T;
                    // 地面边界双环
                    Circle3D(addB, C + new Vector3(0, 0.08f, 0), Vector3.UnitX, Vector3.UnitZ, R, new Color(150, 190, 255, (int)(190 * al)), 0.085f, 48);
                    Circle3D(addB, C + new Vector3(0, 0.13f, 0), Vector3.UnitX, Vector3.UnitZ, R * 0.965f, new Color(70, 100, 255, (int)(130 * al)), 0.045f, 48);
                    // 半球穹顶纬线 + 经线（从地平到天顶）
                    for (int li = 1; li <= 7; li++) {
                        float lat = li / 8f * MathF.PI * 0.5f;
                        float yy = MathF.Sin(lat) * R;
                        float rr = MathF.Cos(lat) * R;
                        if (rr < 0.15f) continue;
                        int a = (int)((55 + 45 * MathF.Sin(t * 1.4f + li)) * al);
                        Circle3D(addB, C + new Vector3(0, yy, 0), Vector3.UnitX, Vector3.UnitZ, rr, new Color(105, 145, 255, a), 0.035f + 0.012f * (7 - li), 36);
                    }
                    for (int mi = 0; mi < 12; mi++) {
                        float ang = mi / 12f * MathF.Tau + t * 0.07f;
                        Vector3 radial = new(MathF.Cos(ang), 0, MathF.Sin(ang));
                        var pts = new List<Vector3>();
                        for (int k = 0; k <= 18; k++) {
                            float lat = k / 18f * MathF.PI * 0.5f;
                            pts.Add(C + radial * (MathF.Cos(lat) * R) + Vector3.UnitY * (MathF.Sin(lat) * R));
                        }
                        Color lc = mi % 3 == 0 ? new Color(210, 232, 255, (int)(160 * al)) : new Color(86, 118, 255, (int)(92 * al));
                        QueueRibbon(addB, pts, mi % 3 == 0 ? 0.055f : 0.032f, lc, view);
                    }
                    // 内部星海 / 矢量信息流：旋转弧线 + 光点
                    for (int s = 0; s < 18; s++) {
                        float phase = s * 0.349f + t * (0.24f + (s % 4) * 0.06f);
                        float rad = R * (0.25f + 0.68f * ((s * 37) % 100) / 100f);
                        float yy = 1.2f + 0.56f * R * ((s * 53) % 100) / 100f;
                        float arc = 0.65f + 0.25f * MathF.Sin(t * 2f + s);
                        var pts = new List<Vector3>();
                        Vector3 prev = Vector3.Zero;
                        for (int k = 0; k <= 10; k++) {
                            float a = phase + k / 10f * arc;
                            Vector3 p = C + new Vector3(MathF.Cos(a) * rad, yy + MathF.Sin(a * 2f + t) * 0.5f, MathF.Sin(a) * rad);
                            pts.Add(p);
                            if (k > 0 && (k & 1) == 0) {
                                float tw = 0.55f + 0.45f * MathF.Sin(t * 9f + s + k);
                                Color mc = new Color(205, 230, 255, (int)(MathUtils.Clamp(180 * al * tw, 0, 255)));
                                Vector3 rr = Vector3.Normalize(Vector3.Cross(p - prev, view)) * 0.075f;
                                addB.QueueTriangle(p - rr, p + Vector3.Normalize(view) * 0.075f, p + rr, mc);
                                addB.QueueTriangle(p - rr, p - Vector3.Normalize(view) * 0.075f, p + rr, mc);
                            }
                            prev = p;
                        }
                        if (pts.Count > 1) QueueRibbon(addB, pts, 0.035f, new Color(125, 165, 255, (int)(85 * al)), view);
                    }
                }
                Color LerpC(Color a, Color b, float t) {
                    t = MathUtils.Clamp(t, 0f, 1f);
                    return new Color((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t), (byte)255);
                }
                Vector3 camDir = Vector3.Normalize(view);
                Vector3 lightDir = Vector3.Normalize(-camDir * 0.45f + cr * 0.35f + cu * 0.62f);
                Color ShadeSphere(Vector3 n, Color deep, Color hot, Color rim) {
                    float diff = MathF.Max(0f, Vector3.Dot(n, lightDir));
                    float fres = MathF.Pow(1f - MathUtils.Clamp(Vector3.Dot(n, -camDir), 0f, 1f), 2.3f);
                    Color c0 = LerpC(deep, hot, 0.16f + 0.76f * diff);
                    c0 = LerpC(c0, rim, fres * 0.28f);
                    return new Color(c0.R, c0.G, c0.B, c0.A);
                }
                void Sphere3D(Vector3 c, float rad, Color deep, Color hot, Color rim, float spin) {
                    const int lon = 64, lat = 32;
                    float inv = 1f / (float)(lon * lat);
                    for (int i = 0; i < lat; i++) {
                        float th0 = -MathF.PI * 0.5f + MathF.PI * i / lat;
                        float th1 = -MathF.PI * 0.5f + MathF.PI * (i + 1) / lat;
                        float y0 = MathF.Sin(th0), y1 = MathF.Sin(th1);
                        float r0 = MathF.Cos(th0), r1 = MathF.Cos(th1);
                        for (int j = 0; j < lon; j++) {
                            float ph0 = MathF.Tau * j / lon + spin;
                            float ph1 = MathF.Tau * (j + 1) / lon + spin;
                            float c0x = MathF.Cos(ph0), c0z = MathF.Sin(ph0);
                            float c1x = MathF.Cos(ph1), c1z = MathF.Sin(ph1);
                            Vector3 p00 = c + new Vector3(r0 * c0x, y0, r0 * c0z) * rad;
                            Vector3 p01 = c + new Vector3(r0 * c1x, y0, r0 * c1z) * rad;
                            Vector3 p10 = c + new Vector3(r1 * c0x, y1, r1 * c0z) * rad;
                            Vector3 p11 = c + new Vector3(r1 * c1x, y1, r1 * c1z) * rad;
                            void Tri(Vector3 a, Vector3 bb, Vector3 cc) {
                                Vector3 n = Vector3.Cross(bb - a, cc - a);
                                if (n.LengthSquared() < 1e-10f) return;
                                n = Vector3.Normalize(n);
                                Vector3 mid = (a + bb + cc) / 3f - c;
                                if (Vector3.Dot(n, mid) < 0f) { Vector3 tmp = bb; bb = cc; cc = tmp; n = -n; }
                                solidB.QueueTriangle(a, bb, cc, ShadeSphere(n, deep, hot, rim));
                            }
                            Tri(p00, p10, p11);
                            Tri(p00, p11, p01);
                        }
                    }
                }
                void GlowDisc(Vector3 c, float rad, Color col, float alpha, bool additive = true) {
                    if (rad <= 0.001f || alpha <= 0.002f) return;
                    Color cc = new Color(col.R, col.G, col.B, (int)MathUtils.Clamp(alpha * 255f, 0f, 255f));
                    if (additive) Disc(addB, c, rad, cc); else Disc(alphaB, c, rad, cc);
                }
                void SurfaceArc(Vector3 c, float rad, float tilt, float a0, float span, Color col, float width) {
                    var pts = new List<Vector3>();
                    int seg = 16;
                    float ct = MathF.Cos(tilt), st = MathF.Sin(tilt);
                    for (int k = 0; k <= seg; k++) {
                        float a = a0 + span * k / seg;
                        pts.Add(c + new Vector3(ct * MathF.Cos(a), st, ct * MathF.Sin(a)) * rad);
                    }
                    QueueRibbon(hiB, pts, width, col, view);
                }
                foreach (var o in Orbs) {
                    float k = MathUtils.Clamp(o.T / Math.Max(0.01f, o.Life), 0f, 1f);
                    float fade = MathF.Min(1f, o.T * 9f) * (o.Style == 3 ? 1f : MathF.Min(1f, (1f - k) * 4f));
                    if (fade <= 0.01f) continue;
                    float pulse = 0.88f + 0.12f * MathF.Sin(o.T * 26f);
                    if (o.Style == 2) pulse = 0.82f + 0.22f * MathF.Abs(MathF.Sin(o.T * 58f));
                    float r = o.Radius * pulse;
                    Vector3 c = o.Pos;
                    int aMax = 255;
                    Color SC(Color col, float mul, float af) => new Color(col.R, col.G, col.B, (int)MathUtils.Clamp(255f * mul * fade * af, 0f, aMax));
                    float rr = r * (0.72f + 0.28f * fade);
                    float flowW = MathUtils.Clamp(rr * 0.022f, 0.008f, 0.05f);
                    float flowA = 0.26f * fade;
                    if (o.Style == 3) {
                        // 150% 大紫茈：厚重深紫黑实心球 + 收紧的柔和暗紫辉光（不发刺眼强光）
                        GlowDisc(c, rr * 1.42f, new Color(48, 8, 96), 0.30f * fade, false);
                        GlowDisc(c, rr * 1.22f, new Color(72, 18, 150), 0.32f * fade, false);
                        GlowDisc(c, rr * 1.08f, new Color(92, 30, 190), 0.26f * fade, true);
                        Sphere3D(c, rr, new Color(12, 3, 30), new Color(66, 34, 132), new Color(92, 44, 186), o.T * 0.35f);
                        Color hiCol = new Color(128, 62, 230, (int)(255 * flowA * 0.85f));
                        SurfaceArc(c, rr * 1.012f, 0.55f, o.T * 1.4f, 1.25f, hiCol, flowW);
                        SurfaceArc(c, rr * 1.012f, -0.62f, o.T * 1.4f + 2.4f, 1.05f, new Color(90, 46, 180, (int)(255 * flowA * 0.65f)), flowW * 0.85f);
                    } else if (o.Style == 2) {
                        // 小紫茈：高饱和紫白实心小球 + 刺眼紫色强光（外光晕收紧）
                        GlowDisc(c, rr * 2.30f, new Color(190, 92, 255), 0.18f * fade, true);
                        GlowDisc(c, rr * 1.78f, new Color(214, 140, 255), 0.28f * fade, true);
                        GlowDisc(c, rr * 1.34f, new Color(236, 190, 255), 0.42f * fade, true);
                        GlowDisc(c, rr * 1.10f, new Color(255, 242, 255), 0.68f * fade, true);
                        Sphere3D(c, rr, new Color(92, 18, 190), new Color(214, 150, 255), new Color(200, 92, 255), o.T * 0.8f);
                        Color hiCol = new Color(245, 215, 255, (int)(255 * flowA));
                        SurfaceArc(c, rr * 1.012f, 0.5f, o.T * 2.2f, 1.3f, hiCol, flowW);
                        SurfaceArc(c, rr * 1.012f, -0.58f, o.T * 2.2f + 2.6f, 1.0f, new Color(220, 155, 255, (int)(255 * flowA * 0.8f)), flowW * 0.85f);
                    } else if (o.Style == 1) {
                        // 赫：炽红实心小球 + 收紧的橙红辉光
                        GlowDisc(c, rr * 1.55f, new Color(255, 74, 40), 0.24f * fade, true);
                        GlowDisc(c, rr * 1.30f, new Color(255, 110, 64), 0.36f * fade, true);
                        GlowDisc(c, rr * 1.12f, new Color(255, 170, 110), 0.52f * fade, true);
                        Sphere3D(c, rr, new Color(168, 18, 6), new Color(255, 118, 58), new Color(255, 62, 26), o.T * 0.8f);
                        Color hiCol = new Color(255, 185, 120, (int)(255 * flowA * 1.1f));
                        SurfaceArc(c, rr * 1.012f, 0.54f, o.T * 2.4f, 1.2f, hiCol, flowW);
                    } else {
                        // 苍（小苍 / 5格大苍）：深湛蓝实心球 + 亮蓝流动高光，光晕收紧贴合
                        bool big = o.Style == 4;
                        GlowDisc(c, rr * (big ? 1.28f : 1.55f), new Color(28, 95, 240), (big ? 0.11f : 0.20f) * fade, true);
                        GlowDisc(c, rr * (big ? 1.14f : 1.30f), new Color(45, 130, 255), (big ? 0.15f : 0.30f) * fade, true);
                        GlowDisc(c, rr * (big ? 1.05f : 1.12f), new Color(82, 168, 255), (big ? 0.20f : 0.42f) * fade, true);
                        Sphere3D(c, rr, big ? new Color(6, 48, 168) : new Color(10, 62, 190), big ? new Color(88, 176, 255) : new Color(112, 200, 255), new Color(52, 142, 255), o.T * 0.45f);
                        Color hiCol = new Color(160, 222, 255, (int)(255 * flowA * 0.95f));
                        SurfaceArc(c, rr * 1.012f, 0.55f, o.T * 1.9f, 1.35f, hiCol, flowW);
                        SurfaceArc(c, rr * 1.012f, -0.60f, o.T * 1.9f + 2.7f, 1.05f, new Color(95, 180, 255, (int)(255 * flowA * 0.75f)), flowW * 0.85f);
                    }
                }
            }

            // 1.9) 大苍吸入方块：轻量结构体 + FlatBatch 合批渲染（顶部 + 朝向相机的两个侧面，共 3 个四边形/块）
            if (GojoDebris.Count > 0) {
                var cubeB = pr.FlatBatch(0, DepthStencilState.Default, RasterizerState.CullNone, BlendState.AlphaBlend);
                foreach (var c in GojoDebris) {
                    float alpha = 1f;
                    if (c.Mode == 2) alpha = MathUtils.Clamp(c.Life / 1.1f, 0f, 1f);
                    if (alpha <= 0.02f) continue;
                    float h = c.Size * 0.5f;
                    float co = MathF.Cos(c.Rot), si = MathF.Sin(c.Rot);
                    Vector3 ax = new Vector3(co, 0f, si) * h;
                    Vector3 az = new Vector3(-si, 0f, co) * h;
                    Vector3 ay = new Vector3(0f, h, 0f);
                    Vector3 p = c.Pos;
                    int cr = (int)MathUtils.Clamp(c.Color.R, 0, 255), cg = (int)MathUtils.Clamp(c.Color.G, 0, 255), cb = (int)MathUtils.Clamp(c.Color.B, 0, 255);
                    byte a8 = (byte)(255f * alpha);
                    Color topC = new((byte)Math.Min(255, cr + 32), (byte)Math.Min(255, cg + 32), (byte)Math.Min(255, cb + 32), a8);
                    Color sideA = new((byte)(cr * 0.82f), (byte)(cg * 0.82f), (byte)(cb * 0.82f), a8);
                    Color sideB = new((byte)(cr * 0.58f), (byte)(cg * 0.58f), (byte)(cb * 0.58f), a8);
                    // 顶面
                    cubeB.QueueQuad(p + ay - ax - az, p + ay + ax - az, p + ay + ax + az, p + ay - ax + az, topC);
                    // 朝向相机一侧的两个竖直面（view 指向相机前方，法线取 -view 分量符号）
                    if (view.X > 0f) cubeB.QueueQuad(p - ax - ay - az, p - ax - ay + az, p - ax + ay + az, p - ax + ay - az, sideA);
                    else cubeB.QueueQuad(p + ax - ay - az, p + ax - ay + az, p + ax + ay + az, p + ax + ay - az, sideA);
                    if (view.Z > 0f) cubeB.QueueQuad(p - ax - ay + az, p + ax - ay + az, p + ax + ay + az, p - ax + ay + az, sideB);
                    else cubeB.QueueQuad(p - ax - ay - az, p + ax - ay - az, p + ax + ay - az, p - ax + ay - az, sideB);
                }
            }

            // 2) 细锐分层光刃：暗黑深红窄边 -> 绯红辉光 -> 冷白细芯 + 偏移拖尾
            if (Beams.Count > 0) {
                var edgeB = pr.FlatBatch(0, DepthStencilState.DepthRead, RasterizerState.CullNone, BlendState.AlphaBlend);
                var addB = pr.FlatBatch(0, DepthStencilState.DepthRead, RasterizerState.CullNone, BlendState.Additive);
                foreach (var bm in Beams) {
                    if (bm.Delay > 0) continue;
                    float k = MathUtils.Clamp(bm.T / Math.Max(0.01f, bm.Life), 0f, 1f);
                    float a = 1f - k * k;
                    if (a <= 0.01f) continue;
                    float w = bm.Void ? MathF.Max(0.2f, bm.Width) : BladeWidth;
                    // 普通刀光维持竖直取向；空间斩黑白裂隙使用调用方指定的切平面内宽度轴（让光带严格贴合任意三维切面）
                    Vector3 tan = bm.B - bm.A;
                    if (tan.LengthSquared() < 1e-8f) continue;
                    tan = Vector3.Normalize(tan);
                    Vector3 side;
                    if (bm.Void) {
                        side = bm.Side - tan * Vector3.Dot(bm.Side, tan);
                        if (side.LengthSquared() < 1e-5f) side = Vector3.Cross(tan, camera.ViewDirection);
                        if (side.LengthSquared() < 1e-5f) side = Vector3.UnitY;
                        side = Vector3.Normalize(side);
                    } else {
                        Vector3 vs = Vector3.UnitY - tan * Vector3.Dot(Vector3.UnitY, tan);
                        side = vs.LengthSquared() > 0.12f ? Vector3.Normalize(vs) : Vector3.Cross(tan, camera.ViewDirection);
                        if (side.LengthSquared() < 1e-5f) side = bm.Side;
                        side = Vector3.Normalize(side);
                    }
                    if (bm.Void) {
                        // 黑白配色：漆黑裂隙描边 + 冷白细芯 + 黑灰衰减拖尾
                        Color vt = new Color(90, 92, 100, (int)MathUtils.Clamp(38f * a, 0f, 255f));
                        QueueBeamQuad(addB, bm.A, bm.B, side, w * 1.9f, vt, w * 0.8f);
                        Color ve = new Color(0, 0, 0, (int)MathUtils.Clamp(235f * a, 0f, 255f));
                        QueueBeamQuad(edgeB, bm.A, bm.B, side, w * 1.25f, ve);
                        Color vm = new Color(205, 215, 235, (int)MathUtils.Clamp(120f * a, 0f, 255f));
                        QueueBeamQuad(addB, bm.A, bm.B, side, w * 0.66f, vm);
                        Color vc = new Color(255, 255, 255, (int)MathUtils.Clamp(255f * a, 0f, 255f));
                        QueueBeamQuad(addB, bm.A, bm.B, side, w * 0.30f, vc);
                    } else if (bm.Gojo) {
                        // 五条悟蓝色能量束：深蓝窄边 + 亮蓝辉光 + 冰蓝细芯（无任何血红/白刃斩击观感）
                        Color trailB = new Color(18, 62, 170, (int)MathUtils.Clamp(42f * a, 0f, 255f));
                        QueueBeamQuad(addB, bm.A, bm.B, side, w * 1.7f, trailB, w * 0.5f);
                        Color gojoEdge = new Color((int)(6 * a), (int)(18 * a), (int)(60 * a), (int)MathUtils.Clamp(225f * a, 0f, 255f));
                        QueueBeamQuad(edgeB, bm.A, bm.B, side, w, gojoEdge);
                        Color glowB = new Color(32, 116, 255, (int)MathUtils.Clamp(128f * a, 0f, 255f));
                        QueueBeamQuad(addB, bm.A, bm.B, side, w * 0.70f, glowB);
                        Color coreB = new Color(205, 235, 255, (int)MathUtils.Clamp(225f * a, 0f, 255f));
                        QueueBeamQuad(addB, bm.A, bm.B, side, w * 0.34f, coreB);
                    } else {
                        // 拖尾：沿侧向轻微错位、低透明 Additive 残影
                        Color trail = new Color(120, 5, 18, (int)MathUtils.Clamp(46f * a, 0f, 255f));
                        QueueBeamQuad(addB, bm.A, bm.B, side, w * 1.65f, trail, w * 0.5f);
                        // 深暗红黑窄描边（AlphaBlend 预乘）
                        Color e = new Color((int)(74 * a), (int)(4 * a), (int)(12 * a), (int)MathUtils.Clamp(232f * a, 0f, 255f));
                        QueueBeamQuad(edgeB, bm.A, bm.B, side, w, e);
                        // 绯红辉光
                        Color mid = new Color(176, 8, 26, (int)MathUtils.Clamp(128f * a, 0f, 255f));
                        QueueBeamQuad(addB, bm.A, bm.B, side, w * 0.68f, mid);
                        // 白炽细芯
                        Color core = new Color((int)bm.Core.R, (int)bm.Core.G, (int)bm.Core.B, (int)MathUtils.Clamp(bm.Core.A * a * 0.95f, 0f, 255f));
                        QueueBeamQuad(addB, bm.A, bm.B, side, w * 0.30f, core);
                    }
                }
            }

            // 3) 弯曲细锐弧光
            if (Arcs.Count > 0) {
                var edgeB = pr.FlatBatch(0, DepthStencilState.DepthRead, RasterizerState.CullNone, BlendState.AlphaBlend);
                var addB = pr.FlatBatch(0, DepthStencilState.DepthRead, RasterizerState.CullNone, BlendState.Additive);
                foreach (var a in Arcs) {
                    if (a.Delay > 0 || a.Pts.Count < 2) continue;
                    float k = MathUtils.Clamp(a.T / Math.Max(0.01f, a.Life), 0f, 1f);
                    float alpha = 1f - k * k;
                    if (alpha <= 0.01f) continue;
                    if (a.Thick) {
                        Color tr = new Color(120, 5, 18, (int)MathUtils.Clamp(42 * alpha, 0f, 255f));
                        QueueRibbon(addB, a.Pts, a.Width * 1.8f, tr, view);
                        Color e = new Color((int)(74 * alpha), (int)(4 * alpha), (int)(12 * alpha), (int)MathUtils.Clamp(230 * alpha, 0f, 255f));
                        QueueRibbon(edgeB, a.Pts, a.Width, e, view);
                        Color m = new Color(176, 8, 26, (int)MathUtils.Clamp(128 * alpha, 0f, 255f));
                        QueueRibbon(addB, a.Pts, a.Width * 0.64f, m, view);
                        Color c = new Color((int)a.Core.R, (int)a.Core.G, (int)a.Core.B, (int)MathUtils.Clamp(a.Core.A * alpha, 0f, 255f));
                        QueueRibbon(addB, a.Pts, a.Width * 0.27f, c, view);
                    }
                    else if (a.Tex != null) {
                        var batch = pr.TexturedBatch(a.Tex, true, 0, DepthStencilState.DepthRead, RasterizerState.CullNone, BlendState.Additive, SamplerState.PointClamp);
                        Color tc = (a.Col.A > 0 ? a.Col : a.Core) * alpha;
                        for (int i = 0; i + 1 < a.Pts.Count; i++) {
                            Vector3 p0 = a.Pts[i], p1 = a.Pts[i + 1];
                            Vector3 tan = Vector3.Normalize(p1 - p0);
                            Vector3 side = Vector3.Cross(tan, view);
                            if (side.Length() < 1e-4f) side = Vector3.Cross(tan, Vector3.UnitY);
                            side = Vector3.Normalize(side) * a.Width * 0.5f;
                            float u0 = i / (float)(a.Pts.Count - 1), u1 = (i + 1) / (float)(a.Pts.Count - 1);
                            batch.QueueQuad(p0 - side, p0 + side, p1 + side, p1 - side, new Vector2(u0, 0), new Vector2(u0, 1), new Vector2(u1, 1), new Vector2(u1, 0), tc);
                        }
                    }
                }
            }

            // 4) 细亮红白网格墙（约 0.055 格细线、交叉节点小高光、无厚重红块）
            if (Grids.Count > 0) {
                var edgeB = pr.FlatBatch(0, DepthStencilState.DepthRead, RasterizerState.CullNone, BlendState.AlphaBlend);
                var addB = pr.FlatBatch(0, DepthStencilState.DepthRead, RasterizerState.CullNone, BlendState.Additive);
                void Line(Vector3 a, Vector3 b, Vector3 side, float w, Color edge, Color mid, Color core) {
                    QueueBeamQuad(edgeB, a, b, Vector3.Normalize(side), w, edge);
                    QueueBeamQuad(addB, a, b, Vector3.Normalize(side), w * 0.68f, mid);
                    QueueBeamQuad(addB, a, b, Vector3.Normalize(side), w * 0.30f, core);
                }
                foreach (var g in Grids) {
                    float k = MathUtils.Clamp(g.T / Math.Max(0.01f, g.Life), 0f, 1f);
                    float alpha = (1f - k) * (0.78f + 0.22f * MathF.Sin(g.T * 24f));
                    if (alpha <= 0.01f) continue;
                    Color edge = new Color((int)(66 * alpha), (int)(4 * alpha), (int)(11 * alpha), (int)MathUtils.Clamp(225 * alpha, 0f, 255f));
                    Color mid = new Color(180, 10, 28, (int)MathUtils.Clamp(125 * alpha, 0f, 255f));
                    Color core = new Color(255, 248, 252, (int)MathUtils.Clamp(235 * alpha, 0f, 255f));
                    int nu = (int)MathF.Floor(g.HalfU), nv = (int)MathF.Floor(g.HalfV);
                    const float LW = BladeWidth, DW = 0.18f;
                    for (int i = -nu; i <= nu; i++) {
                        Vector3 a0 = g.Origin + g.U * i - g.V * g.HalfV;
                        Vector3 a1 = g.Origin + g.U * i + g.V * g.HalfV;
                        Line(a0, a1, g.U, LW, edge, mid, core);
                    }
                    for (int j = -nv; j <= nv; j++) {
                        Vector3 a0 = g.Origin + g.V * j - g.U * g.HalfU;
                        Vector3 a1 = g.Origin + g.V * j + g.U * g.HalfU;
                        Line(a0, a1, g.V, LW, edge, mid, core);
                    }
                    for (int i = -nu; i <= nu; i += 2) {
                        Vector3 a0 = g.Origin + g.U * i - g.V * g.HalfV;
                        Line(a0, a0 + g.F * g.Depth, Vector3.Cross(g.F, g.U), DW, edge, mid, core);
                        Vector3 b0 = g.Origin + g.U * i + g.V * g.HalfV;
                        Line(b0, b0 + g.F * g.Depth, Vector3.Cross(g.F, g.U), DW, edge, mid, core);
                    }
                    for (int j = -nv; j <= nv; j += 2) {
                        Vector3 a0 = g.Origin + g.V * j - g.U * g.HalfU;
                        Line(a0, a0 + g.F * g.Depth, Vector3.Cross(g.F, g.V), DW, edge, mid, core);
                        Vector3 b0 = g.Origin + g.V * j + g.U * g.HalfU;
                        Line(b0, b0 + g.F * g.Depth, Vector3.Cross(g.F, g.V), DW, edge, mid, core);
                    }
                    // 交叉节点小高光（菱形微闪）
                    for (int i = -nu; i <= nu; i++) {
                        for (int j = -nv; j <= nv; j++) {
                            float tw = 0.55f + 0.45f * MathF.Sin(g.T * 20f + i * 1.7f + j * 2.3f);
                            Vector3 c0 = g.Origin + g.U * i + g.V * j;
                            float r = 0.11f * tw;
                            Vector3 sU = g.U * r, sV = g.V * r;
                            Color hot = new Color(255, 250, 255, (int)MathUtils.Clamp(225 * alpha * tw, 0f, 255f));
                            addB.QueueTriangle(c0 - sU, c0 + sV, c0 + sU, hot);
                            addB.QueueTriangle(c0 - sU, c0 - sV, c0 + sU, hot);
                        }
                    }
                }
            }

            // 5) 神龛：优先真正 3D 模型（所给神龛图集网格，多层屋檐/红柱/鸟居/台阶）；否则 2D Billboard
            foreach (var s in Shrines) {
                if (s.Tex == null || s.Delay > 0) continue;
                float k = MathUtils.Clamp(s.T / Math.Max(0.01f, s.Life), 0f, 1f);
                float alpha = MathF.Min(1f, s.T * 2.0f) * (1f - MathF.Max(0f, (k - 0.80f) / 0.20f));
                if (alpha <= 0.01f) continue;
                float rise = 1f;
                if (s.RiseDur > 0f) {
                    float rt = MathUtils.Clamp(s.T / s.RiseDur, 0f, 1f);
                    rise = rt * rt * (3f - 2f * rt);
                }
                float riseOff = -s.RiseFrom * (1f - rise);
                float pulse = 0.92f + 0.08f * MathF.Sin(s.T * 7.5f);
                float a = alpha * pulse;
                if (s.Is3D) {
                    if (s_shrineMesh == null) s_shrineMesh = BuildShrineMesh();
                    var batch3 = pr.TexturedBatch(s.Tex, true, 0, DepthStencilState.Default, RasterizerState.CullNone, BlendState.AlphaBlend, SamplerState.PointClamp);
                    float cs = MathF.Cos(s.Yaw), sn = MathF.Sin(s.Yaw);
                    Vector3 origin = s.Pos + new Vector3(0, riseOff, 0);
                    Color c3 = new Color(255, 236, 240, (int)MathUtils.Clamp(255f * a, 0f, 255f));
                    Vector3 Xf(Vector3 p) {
                        return origin + new Vector3((p.X * cs + p.Z * sn) * s.Scale, p.Y * s.Scale, (-p.X * sn + p.Z * cs) * s.Scale);
                    }
                    foreach (var q in s_shrineMesh)
                        batch3.QueueQuad(Xf(q.A), Xf(q.B), Xf(q.C), Xf(q.D), q.UA, q.UB, q.UC, q.UD, c3);
                    continue;
                }
                Vector3 vd = camera.ViewDirection;
                Vector3 right = Vector3.Cross(vd, Vector3.UnitY);
                if (right.Length() < 1e-3f) right = Vector3.UnitX;
                right = Vector3.Normalize(right) * (s.Scale * 0.5f);
                Vector3 up = Vector3.Normalize(Vector3.Cross(right, vd)) * (s.Scale * 0.5f);
                Vector3 ctr = s.Pos + new Vector3(0, riseOff, 0);
                var batch = pr.TexturedBatch(s.Tex, true, 0, DepthStencilState.DepthRead, RasterizerState.CullNone, BlendState.AlphaBlend, SamplerState.PointClamp);
                float gs = 1.08f;
                Vector3 gr = right * gs, gu = up * gs;
                var glow = pr.TexturedBatch(s.Tex, true, 0, DepthStencilState.DepthRead, RasterizerState.CullNone, BlendState.Additive, SamplerState.PointClamp);
                Color gc = new Color(46, 4, 10, (int)MathUtils.Clamp(40f * a, 0f, 255f));
                glow.QueueQuad(ctr - gr - gu, ctr + gr - gu, ctr + gr + gu, ctr - gr + gu,
                    new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0), new Vector2(0, 0), gc);
                Color cc = s.Col * a;
                cc.A = (byte)MathUtils.Clamp(255f * a, 0f, 255f);
                batch.QueueQuad(ctr - right - up, ctr + right - up, ctr + right + up, ctr - right + up,
                    new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0), new Vector2(0, 0), cc);
            }

            // 6) 空间斩 Cube-Plane 斜切半块：全部合并进单个贴图批次 + 单个断面批次 + 单个线框批次
            if (Slices.Count > 0) {
                Texture2D atlas = null;
                for (int i = 0; i < Slices.Count && atlas == null; i++) atlas = Slices[i].Atlas;
                if (atlas != null) {
                    var batch = pr.TexturedBatch(atlas, true, 0, DepthStencilState.Default, RasterizerState.CullNone, BlendState.AlphaBlend, SamplerState.PointClamp);
                    foreach (var s in Slices) {
                        float slideT = MathUtils.Clamp((s.T - s.Hold) / Math.Max(0.01f, s.SlideDur), 0f, 1f);
                        slideT = slideT * slideT * (3f - 2f * slideT);
                        Vector3 lowerOff = s.SlideVec * slideT;
                        float fade = MathUtils.Clamp((s.Life - s.T) / 0.6f, 0f, 1f);
                        Color mul = new Color(255, 255, 255, (int)(255 * fade));
                        foreach (var f in s.Lower) if (!f.Cap) QueueFace(batch, f, s.Origin + lowerOff, mul);
                        foreach (var f in s.Upper) if (!f.Cap) QueueFace(batch, f, s.Origin, mul);
                    }
                }
                Texture2D capTex = null;
                for (int i = 0; i < Slices.Count && capTex == null; i++) capTex = Slices[i].CapTex;
                if (capTex != null) {
                    var capBatch = pr.TexturedBatch(capTex, true, 0, DepthStencilState.Default, RasterizerState.CullNone, BlendState.AlphaBlend, SamplerState.PointClamp);
                    foreach (var s in Slices) {
                        float slideT = MathUtils.Clamp((s.T - s.Hold) / Math.Max(0.01f, s.SlideDur), 0f, 1f);
                        slideT = slideT * slideT * (3f - 2f * slideT);
                        Vector3 lowerOff = s.SlideVec * slideT;
                        float fade = MathUtils.Clamp((s.Life - s.T) / 0.6f, 0f, 1f);
                        // 深邃空间黑缝：极暗截面（下半截滑落后露出整条黑缝）
                        Color cc = s.Void ? new Color((int)(4 * fade), (int)(6 * fade), (int)(10 * fade), (int)(255 * fade))
                            : new Color((int)(46 * fade), (int)(9 * fade), (int)(18 * fade), (int)(255 * fade));
                        foreach (var f in s.Lower) if (f.Cap) QueueFace(capBatch, f, s.Origin + lowerOff, cc);
                        foreach (var f in s.Upper) if (f.Cap) QueueFace(capBatch, f, s.Origin, cc);
                    }
                }
                var lineBatch = pr.FlatBatch(0, DepthStencilState.DepthRead, RasterizerState.CullNone, BlendState.Additive);
                foreach (var s in Slices) {
                    float slideT = MathUtils.Clamp((s.T - s.Hold) / Math.Max(0.01f, s.SlideDur), 0f, 1f);
                    slideT = slideT * slideT * (3f - 2f * slideT);
                    Vector3 lowerOff = s.SlideVec * slideT;
                    float fade = MathUtils.Clamp((s.Life - s.T) / 0.6f, 0f, 1f);
                    Color pEdge = s.Void ? new Color(235, 242, 255, (int)(205 * fade)) : new Color(255, 78, 96, (int)(185 * fade));
                    for (int side = 0; side < 2; side++) {
                        Vector3 off = side == 0 ? lowerOff : Vector3.Zero;
                        var faces = side == 0 ? s.Lower : s.Upper;
                        foreach (var f in faces) {
                            if (!f.Cap || f.Pts.Count < 3) continue;
                            for (int i = 0; i < f.Pts.Count; i++)
                                lineBatch.QueueLine(s.Origin + off + f.Pts[i], s.Origin + off + f.Pts[(i + 1) % f.Pts.Count], pEdge);
                        }
                    }
                }
            }

            // 6.5) 空间斩批处理 Mesh：每批次统一顶点/索引数组 + GPU 滑动着色器（上下半块错位滑落、原贴图 UV、黑缝截面）
            if (WorldCutBatches.Count > 0 && EnsureWorldCutShader()) {
                try {
                    Display.DepthStencilState = DepthStencilState.Default;
                    Display.RasterizerState = RasterizerState.CullNone;
                    Display.BlendState = BlendState.AlphaBlend;
                    var sh = s_worldCutShader;
                    sh.GetParameter("u_worldViewProjectionMatrix", true)?.SetValue(camera.ViewProjectionMatrix);
                    SamplerState samp = SamplerState.PointClamp;
                    foreach (var b in WorldCutBatches) {
                        if (b.T > b.Life || b.SideVerts == null || b.SideIndices == null || b.SideIndices.Length == 0) continue;
                        float fade = MathUtils.Clamp((b.Life - b.T) / 0.85f, 0f, 1f);
                        sh.GetParameter("u_slideDir", true)?.SetValue(b.SlideDir);
                        sh.GetParameter("u_planeNormal", true)?.SetValue(b.Normal);
                        sh.GetParameter("u_time", true)?.SetValue(b.T);
                        sh.GetParameter("u_fade", true)?.SetValue(fade);
                        sh.GetParameter("u_capMix", true)?.SetValue(0f);
                        sh.GetParameter("u_texture", true)?.SetValue(b.Atlas);
                        sh.GetParameter("u_samplerState", true)?.SetValue(samp);
                        Display.DrawUserIndexed(PrimitiveType.TriangleList, sh, VertexPositionColorTexture.VertexDeclaration, b.SideVerts, 0, b.SideVerts.Length, b.SideIndices, 0, b.SideIndices.Length);
                        if (b.CapVerts != null && b.CapIndices != null && b.CapIndices.Length > 0 && b.CapTex != null) {
                            sh.GetParameter("u_capMix", true)?.SetValue(1f);
                            sh.GetParameter("u_texture", true)?.SetValue(b.CapTex);
                            Display.DrawUserIndexed(PrimitiveType.TriangleList, sh, VertexPositionColorTexture.VertexDeclaration, b.CapVerts, 0, b.CapVerts.Length, b.CapIndices, 0, b.CapIndices.Length);
                        }
                    }
                } catch (Exception ex) {
                    Log.Warning("[Sukuna] 空间斩批处理绘制异常：" + ex.Message);
                }
            }

            // 7) 空间斩·一刀两断：生物/玩家上下半身分离残躯（黑裂 + 白芯 + 错位滑落）
            if (EntityCuts.Count > 0) {
                var solid = pr.FlatBatch(0, DepthStencilState.Default, RasterizerState.CullNone, BlendState.AlphaBlend);
                var glow = pr.FlatBatch(0, DepthStencilState.DepthRead, RasterizerState.CullNone, BlendState.Additive);

                Color Mul(Color c, float m, float a) => new Color(
                    (int)MathUtils.Clamp(c.R * m, 0f, 255f), (int)MathUtils.Clamp(c.G * m, 0f, 255f), (int)MathUtils.Clamp(c.B * m, 0f, 255f),
                    (int)MathUtils.Clamp(255f * a, 0f, 255f));
                void Quad(FlatBatch3D b, Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Color c) {
                    b.QueueTriangle(p0, p1, p2, c); b.QueueTriangle(p0, p2, p3, c);
                }

                foreach (var e in EntityCuts) {
                    if (e.T > e.Life) continue;
                    float fade = MathUtils.Clamp((e.Life - e.T) / 0.85f, 0f, 1f);
                    if (fade <= 0.01f) continue;
                    float st = MathUtils.Clamp((e.T - e.Hold) / MathF.Max(0.01f, e.SlideDur), 0f, 1f);
                    st = st * st * (3f - 2f * st);
                    Vector3 upperOff = e.SlideVec * st + Vector3.UnitY * (-0.22f * st);
                    Vector3 lowerOff = e.SlideVec * (-0.12f * st) + Vector3.UnitY * (-0.42f * st);
                    float cutY = e.CutLocalY;
                    float H = e.Height, W = e.Width, D = e.Depth;

                    Vector3 Pt(float x, float y, float z, Vector3 off) =>
                        e.Origin + e.Right * (x * W) + Vector3.UnitY * (y + off.Y) + e.Fwd * (z * D) + new Vector3(off.X, 0f, off.Z);

                    void BoxPart(float x0, float x1, float y0, float y1, float z0, float z1, Color baseCol, Vector3 off, bool isUpper, float a) {
                        float lo = isUpper ? cutY : 0f;
                        float hi = isUpper ? H : cutY;
                        float ya = MathF.Max(y0 * H, lo), yb = MathF.Min(y1 * H, hi);
                        if (yb <= ya + 0.004f) return;
                        Vector3 p000 = Pt(x0, ya, z0, off), p100 = Pt(x1, ya, z0, off), p110 = Pt(x1, yb, z0, off), p010 = Pt(x0, yb, z0, off);
                        Vector3 p001 = Pt(x0, ya, z1, off), p101 = Pt(x1, ya, z1, off), p111 = Pt(x1, yb, z1, off), p011 = Pt(x0, yb, z1, off);
                        Quad(solid, p001, p101, p111, p011, Mul(baseCol, 1.00f, a));   // front
                        Quad(solid, p100, p000, p010, p110, Mul(baseCol, 0.62f, a));   // back
                        Quad(solid, p000, p001, p011, p010, Mul(baseCol, 0.80f, a));   // left
                        Quad(solid, p101, p100, p110, p111, Mul(baseCol, 0.88f, a));   // right
                        Quad(solid, p010, p011, p111, p110, Mul(baseCol, 1.18f, a));   // top
                        Quad(solid, p000, p100, p101, p001, Mul(baseCol, 0.45f, a));   // bottom
                    }

                    if (e.Humanoid) {
                        Color jacket = e.IsPlayer ? new Color(22, 26, 38) : new Color(30, 34, 48);
                        Color jacketHi = new Color(196, 204, 220);
                        Color pants = new Color(18, 20, 28);
                        Color skin = new Color(220, 182, 148);
                        Color hair = new Color(230, 238, 248);
                        for (int half = 0; half < 2; half++) {
                            bool up = half == 1;
                            Vector3 off = up ? upperOff : lowerOff;
                            float a = fade;
                            // 双腿
                            BoxPart(-0.34f, -0.08f, 0f, 0.52f, -0.23f, 0.23f, pants, off, up, a);
                            BoxPart(0.08f, 0.34f, 0f, 0.52f, -0.23f, 0.23f, pants, off, up, a);
                            // 髋/腰带
                            BoxPart(-0.41f, 0.41f, 0.44f, 0.58f, -0.27f, 0.27f, pants, off, up, a);
                            BoxPart(-0.42f, 0.42f, 0.53f, 0.585f, -0.28f, 0.28f, jacketHi, off, up, a);
                            // 上身制服
                            BoxPart(-0.45f, 0.45f, 0.56f, 0.86f, -0.25f, 0.25f, jacket, off, up, a);
                            BoxPart(-0.10f, 0.10f, 0.56f, 0.86f, 0.245f, 0.275f, jacketHi, off, up, a);
                            // 双臂
                            BoxPart(-0.62f, -0.45f, 0.55f, 0.86f, -0.16f, 0.16f, jacket, off, up, a);
                            BoxPart(0.45f, 0.62f, 0.55f, 0.86f, -0.16f, 0.16f, jacket, off, up, a);
                            // 脖颈/头/白发
                            BoxPart(-0.11f, 0.11f, 0.86f, 0.91f, -0.11f, 0.11f, skin, off, up, a);
                            BoxPart(-0.26f, 0.26f, 0.88f, 0.985f, -0.24f, 0.24f, skin, off, up, a);
                            BoxPart(-0.29f, 0.29f, 0.955f, 1.03f, -0.27f, 0.27f, hair, off, up, a);
                        }
                    } else {
                        Color fur = new Color(108, 74, 48);
                        Color furDark = new Color(72, 48, 32);
                        Color snout = new Color(156, 118, 84);
                        for (int half = 0; half < 2; half++) {
                            bool up = half == 1;
                            Vector3 off = up ? upperOff : lowerOff;
                            float a = fade;
                            // 四足
                            BoxPart(-0.38f, -0.22f, 0f, 0.52f, -0.34f, -0.18f, furDark, off, up, a);
                            BoxPart(0.22f, 0.38f, 0f, 0.52f, -0.34f, -0.18f, furDark, off, up, a);
                            BoxPart(-0.38f, -0.22f, 0f, 0.52f, 0.18f, 0.34f, furDark, off, up, a);
                            BoxPart(0.22f, 0.38f, 0f, 0.52f, 0.18f, 0.34f, furDark, off, up, a);
                            // 躯干
                            BoxPart(-0.46f, 0.46f, 0.45f, 0.93f, -0.44f, 0.44f, fur, off, up, a);
                            // 头与口鼻
                            BoxPart(-0.23f, 0.23f, 0.70f, 1.01f, 0.42f, 0.76f, fur, off, up, a);
                            BoxPart(-0.13f, 0.13f, 0.68f, 0.83f, 0.74f, 0.92f, snout, off, up, a);
                            // 耳
                            BoxPart(-0.22f, -0.12f, 0.99f, H, 0.48f, 0.58f, furDark, off, up, a);
                            BoxPart(0.12f, 0.22f, 0.99f, H, 0.48f, 0.58f, furDark, off, up, a);
                        }
                    }

                    // 中央空间裂隙：漆黑薄片 + 冷白描边（上半滑开后露出）
                    float sx = MathF.Max(0.48f, W * 0.52f);
                    float sz = MathF.Max(0.42f, D * 0.56f);
                    Vector3 r0 = e.Origin + e.Right * (-sx) + Vector3.UnitY * cutY + e.Fwd * (-sz);
                    Vector3 r1 = e.Origin + e.Right * (sx) + Vector3.UnitY * cutY + e.Fwd * (-sz);
                    Vector3 r2 = e.Origin + e.Right * (sx) + Vector3.UnitY * cutY + e.Fwd * (sz);
                    Vector3 r3 = e.Origin + e.Right * (-sx) + Vector3.UnitY * cutY + e.Fwd * (sz);
                    Quad(solid, r0, r1, r2, r3, new Color(1, 2, 4, (int)(242f * fade)));
                    Color rim = new Color(250, 252, 255, (int)MathUtils.Clamp(235f * fade, 0f, 255f));
                    glow.QueueLine(r0, r1, rim); glow.QueueLine(r1, r2, rim); glow.QueueLine(r2, r3, rim); glow.QueueLine(r3, r0, rim);
                    Vector3 c0 = e.Origin + Vector3.UnitY * (cutY + 0.008f);
                    Vector3 c1 = e.Origin + e.Right * (sx * 1.06f) + Vector3.UnitY * (cutY + 0.008f);
                    Vector3 c2 = e.Origin + e.Right * (sx * 1.06f) + Vector3.UnitY * (cutY + 0.008f) + e.Fwd * (sz * 0.72f);
                    Vector3 c3 = e.Origin + Vector3.UnitY * (cutY + 0.008f) + e.Fwd * (sz * 0.72f);
                    glow.QueueLine(c0, c1, new Color(255, 255, 255, (int)(150 * fade))); glow.QueueLine(c1, c2, new Color(255, 255, 255, (int)(150 * fade)));
                    glow.QueueLine(c2, c3, new Color(255, 255, 255, (int)(150 * fade))); glow.QueueLine(c3, c0, new Color(255, 255, 255, (int)(150 * fade)));
                }
            }
        }
    }
}