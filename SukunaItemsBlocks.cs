using System;
using System.Collections.Generic;
using Engine;
using Engine.Graphics;
using Engine.Media;

namespace Game {
    /// <summary>单张 2D 像素薄片物品基类（与宿傩手指一致：1×1 归一化双面 Mesh，绝不生成方盒）。</summary>
    public abstract class SukunaThinItemBlock : Block {
        protected Texture2D m_texture;
        protected readonly BlockMesh m_mesh = new();
        protected abstract string ItemId { get; }
        protected abstract string DisplayNameZh { get; }
        protected abstract Color RimColor { get; }

        public override void Initialize() {
            base.Initialize();
            string tex = "Sukuna/textures/item/" + ItemId;
            try { m_texture = ContentManager.Get<Texture2D>(tex); } catch { }
            if (m_texture == null) { try { m_texture = ContentManager.Get<Texture2D>(tex + ".png"); } catch { } }
            try {
                Image img = null;
                try { img = ContentManager.Get<Image>(tex, ".png"); } catch { }
                if (img == null) { try { img = ContentManager.Get<Image>(tex + ".png"); } catch { } }
                float u0 = 0f, v0 = 0f, u1 = 1f, v1 = 1f;
                if (img != null && img.Width > 0 && img.Height > 0) {
                    int minX = img.Width, minY = img.Height, maxX = -1, maxY = -1;
                    for (int y = 0; y < img.Height; y++)
                        for (int x = 0; x < img.Width; x++) {
                            if (!img.GetPixelFast(x, y).IsCompletelyTransparent()) {
                                if (x < minX) minX = x; if (x > maxX) maxX = x;
                                if (y < minY) minY = y; if (y > maxY) maxY = y;
                            }
                        }
                    if (maxX >= minX) {
                        u0 = minX / (float)img.Width; u1 = (maxX + 1) / (float)img.Width;
                        v0 = minY / (float)img.Height; v1 = (maxY + 1) / (float)img.Height;
                    }
                }
                BuildThinMesh(u0, v0, u1, v1);
                Console.WriteLine($"[SukunaItem:{ItemId}] 2D薄片 Mesh verts={m_mesh.Vertices.Count} tris={m_mesh.Indices.Count / 3}");
            } catch (Exception e) { Console.WriteLine($"[SukunaItem:{ItemId}] mesh err: {e.Message}"); }
            DefaultCategory = "Weapons";
            DefaultDisplayName = DisplayNameZh;
            DefaultIsInteractive = true;
        }

        void BuildThinMesh(float u0, float v0, float u1, float v1) {
            m_mesh.Vertices.Clear(); m_mesh.Indices.Clear();
            try { m_mesh.Sides?.Clear(); } catch { }
            const float z = 0.025f;
            void AddQuad(float zz, bool back) {
                int b = m_mesh.Vertices.Count;
                void V(float x, float y, float u, float v) {
                    m_mesh.Vertices.Add(new BlockMeshVertex {
                        Position = new Vector3(x, y, zz), TextureCoordinates = new Vector2(u, v),
                        Color = Color.White, Face = 0, IsEmissive = true
                    });
                }
                V(-0.5f, 0.5f, u0, v0); V(0.5f, 0.5f, u1, v0); V(-0.5f, -0.5f, u0, v1); V(0.5f, -0.5f, u1, v1);
                if (!back) {
                    m_mesh.Indices.Add(b); m_mesh.Indices.Add(b + 2); m_mesh.Indices.Add(b + 1);
                    m_mesh.Indices.Add(b + 1); m_mesh.Indices.Add(b + 2); m_mesh.Indices.Add(b + 3);
                } else {
                    m_mesh.Indices.Add(b); m_mesh.Indices.Add(b + 1); m_mesh.Indices.Add(b + 2);
                    m_mesh.Indices.Add(b + 1); m_mesh.Indices.Add(b + 3); m_mesh.Indices.Add(b + 2);
                }
            }
            AddQuad(-z, false); AddQuad(z, true);
            void Vtx(float x, float y, float zz) {
                m_mesh.Vertices.Add(new BlockMeshVertex {
                    Position = new Vector3(x, y, zz), TextureCoordinates = new Vector2((u0 + u1) * 0.5f, (v0 + v1) * 0.5f),
                    Color = RimColor, Face = 0, IsEmissive = false
                });
            }
            void Rim(float x0, float y0, float x1, float y1) {
                int b = m_mesh.Vertices.Count;
                Vtx(x0, y0, -z); Vtx(x1, y1, -z); Vtx(x0, y0, z); Vtx(x1, y1, z);
                m_mesh.Indices.Add(b); m_mesh.Indices.Add(b + 1); m_mesh.Indices.Add(b + 2);
                m_mesh.Indices.Add(b + 1); m_mesh.Indices.Add(b + 3); m_mesh.Indices.Add(b + 2);
            }
            Rim(-0.5f, 0.5f, 0.5f, 0.5f); Rim(-0.5f, -0.5f, 0.5f, -0.5f);
            Rim(-0.5f, -0.5f, -0.5f, 0.5f); Rim(0.5f, -0.5f, 0.5f, 0.5f);
        }

        public override Texture2D GetDefaultTexture(int value) => m_texture;
        public override int GetFaceTextureSlot(int face, int value) => 0;
        public override bool IsPlaceable_(int value) => false;
        public override bool IsCollidable_(int value) => false;
        public override int GetTextureSlotCount(int value) => 1;
        public override string GetCategory(int value) => "Weapons";
        public override IEnumerable<int> GetCreativeValues() { yield return Terrain.ReplaceContents(Terrain.ReplaceData(0, DefaultCreativeData), BlockIndex); }
        public override bool IsInteractive(SubsystemTerrain subsystemTerrain, int value) => true;
        public override Vector3 GetFirstPersonOffset(int value) => new Vector3(0.46f, -0.42f, 0.86f);
        public override Vector3 GetFirstPersonRotation(int value) => new Vector3(-8f, 62f, 38f);
        public override float GetFirstPersonScale(int value) => 0.62f;
        public override void GenerateTerrainVertices(BlockGeometryGenerator generator, TerrainGeometry geometry, int value, int x, int y, int z) { }

        public override void DrawBlock(PrimitivesRenderer3D primitivesRenderer, int value, Color color, float size, ref Matrix matrix, DrawBlockEnvironmentData environmentData) {
            if (m_mesh.Vertices.Count == 0 || m_texture == null) return;
            if (environmentData != null && environmentData.DrawBlockMode == DrawBlockMode.FirstPerson) return;
            if (environmentData != null && environmentData.DrawBlockMode == DrawBlockMode.UI) {
                Matrix um = matrix;
                BlocksManager.DrawMeshBlock(primitivesRenderer, m_mesh, m_texture, color, size * 0.86f, ref um, environmentData);
                return;
            }
            Matrix local = Matrix.CreateRotationX(-0.10f) * Matrix.CreateRotationY(-0.42f) * Matrix.CreateRotationZ(0.62f);
            Matrix drawMatrix = local * matrix;
            BlocksManager.DrawMeshBlock(primitivesRenderer, m_mesh, m_texture, color, size * 0.72f, ref drawMatrix, environmentData);
        }
    }

    public class SukunaCleanseFruitBlock : SukunaThinItemBlock {
        protected override string ItemId => "cleanse_fruit";
        protected override string DisplayNameZh => "洗白果";
        protected override Color RimColor => new Color(175, 205, 255, 255);
    }

    public class SukunaSixEyesBlock : SukunaThinItemBlock {
        protected override string ItemId => "six_eyes";
        protected override string DisplayNameZh => "六眼";
        protected override Color RimColor => new Color(115, 215, 255, 255);
    }
}
