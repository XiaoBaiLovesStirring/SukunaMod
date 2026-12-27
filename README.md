# SukunaMod（咒术回战 · 宿傩与五条悟术式系统）

《生存战争》（Survivalcraft 2.4）独立模组：在生存战争中还原《咒术回战》宿傩与现代最强五条悟的术式系统。独立工程、独立 `modinfo.json` 与独立资源，**不依赖 SteveModelMod**。

- 游戏版本：Survivalcraft 2.4.18.20（API 1.9.6）
- 模组版本：1.1.0
- 安装包：`dotnet build -c Release` 自动输出 `bin/Release/SukunaMod.scmod`
- 许可证：MIT（仅代码；《咒术回战》相关名称与游戏素材版权归原权利方，仅用于学习交流）

![宿傩觉醒 · 3D 伏魔御厨子神龛](docs/screenshots/01_awaken_shrine.png)

## 主要玩法

### 宿傩
- 右击吞噬「宿傩之指」：单击啃一根，长按右键每 0.13s 连啃；啃满 20 根觉醒。
- 觉醒后获得宿傩肉体强化：力量/韧性/速度因子、生命与抗性强化、跌落免疫、反转术式持续回复。
- 术式：
  - **解（Dismantle）**：远程十字刀光切开地形。
  - **捌（Cleave）**：近身十字斩痕，强粉碎。
  - **连续解 / 连续捌**：高频多段随机圆弧刀光。
  - **网格斩（Grid Cleave）**：立体隔一空一镂空破坏。
  - **空间斩 · 斩断世界（World Cutting Slash）**：准星水平面向前 1000 格 × 左右 800 格（±400），黑白长刃 + 12×12 芒果丁棋盘（隔一破一），近景真实 Cube-Plane 剖切 + 远景 LOD。
  - **领域展开 · 伏魔御厨子**：3D 神龛、领域结界与流式领域 BGM。
- 矢量刀光：纯程序化带状 Mesh（约 0.2 格宽），不再依赖静态刀光贴图。

### 五条悟
- 六眼觉醒与术式：苍 / 赫 / 茈 / 无下限三段、无量空处领域（30 秒半球结界）、领域对抗与熔断。
- 双方统一 120 点血量、8 点抗性；反转术式 +10 点/秒并净化负面状态。
- 洗白果可立即洗净身份与进度并恢复原版属性。

![领域展开 · 伏魔御厨子](docs/screenshots/02_domain_expansion.png)

## 操作与设置

| 键 | 功能 |
|---|---|
| 右键 / 使用键 | 吞噬宿傩之指（长按连续吞噬） |
| C（可改键） | 切换术式 |
| B（可改键） | 释放当前术式 |
| V（可改键） | 领域展开 |

- 键位可在模组设置中点击切换并持久化（`ModSettings.xml` / `YSm/sukuna_keys.txt`）。
- 左下角精简 HUD：咒力条（上限 10000）+ 当前术式 + 键位提示。

## 源码结构

| 文件 | 说明 |
|---|---|
| `SukunaModLoader.cs` | 模组入口、事件钩子、输入与设置 |
| `SukunaSystem.cs` | 宿傩/五条悟核心状态、咒力、术式、领域与存档持久化 |
| `SukunaGojo.cs` | 五条悟术式（苍/赫/茈/无下限/无量空处） |
| `SukunaFx.cs` | 矢量刀光、3D 神龛、领域/裂隙特效渲染 |
| `SukunaBody.cs` | 肉体强化、轰飞与沿途破块、反转术式 |
| `SukunaItemsBlocks.cs` / `SukunaFingerBlock.cs` | 物品、方块、手指吞噬交互 |
| `SukunaHudWidget.cs` | 精简 HUD |
| `SukunaConfig.cs` / `SukunaKeySettingWidget.cs` | 配置与改键界面 |
| `AudioErrorGuard.cs` | 无音频设备环境保护 |
| `Assets/` | 贴图、模型 JSON、着色器、音效与语言文件 |

## 构建

```bash
dotnet build SukunaMod.csproj -c Release
# 输出 bin/Release/SukunaMod.scmod
```

依赖 `SurvivalcraftAPI.Survivalcraft 1.9.6` 与 `HarmonyX 2.16.1`，目标框架 `net10.0`。

## 实机截图

| 空间斩（800 宽棋盘） | 空间斩（1000 格全景） |
|---|---|
| ![空间斩800](docs/screenshots/04_world_cut.png) | ![空间斩1000](docs/screenshots/05_world_cut_1000.png) |

| 网格斩 | 一刀两断滑落 |
|---|---|
| ![网格斩](docs/screenshots/03_grid_cleave.png) | ![一刀两断](docs/screenshots/06_cleave_split.png) |

## 已知说明
- 测试环境为无头 Linux Xvfb 软件渲染（无 GPU、无音频设备）；领域 BGM 在该环境跳过实际输出，流式解码与释放流程保持就绪。
- 空间斩远景体素快切后，部分区块重建会在切缝附近短暂出现约 1 秒条纹/方块伪影（属引擎区块重建限制）。
- 工作区中的测试存档不属于仓库内容。
