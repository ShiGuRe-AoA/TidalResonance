# 2D 光影的临时素材与替换记录

当前建筑 Tilemap 用于演示。正式建筑可能换用全新的 Sprite。换图时保留结构线编辑器和光影计算，按新素材重新估算、校正结构线。旧图的控制点只对原图案有效。

## 怎么找相关提交

从仓库根目录运行以下命令。第一条查带标识的提交，第二条查完整功能历史，包含目录迁移前的记录。

```sh
git log --oneline --fixed-strings --grep="【临时素材】"
git log --oneline -- Assets/VFX/VolumetricLight2D Assets/Editor/HeightLightPreview.cs Assets/Editor/HeightLightPreview.shader
```

- 提交前把通用功能和演示素材适配分开。临时配置、对象名特判、仅用于现有素材的调参，标题采用 `fix(vfx): 【临时素材】调整 Building4 屋檐` 这样的格式，正文写明适用对象、替换条件和要复测的效果。
- 确实需要混合提交时，标题同时加 `【临时素材】【混合】`，正文分别列出保留项和替换项。通用提交使用常规标题。
- 正式素材接入时，在对应提交正文中记录被替换的短提交号、已处理的配置和验证结果。保留本索引供历史检索。

## 早期提交索引

以下六个提交早于标识约定。**从包含 `afbc9d561` 的版本继续开发**，按职责处理混合提交。没有一个历史提交可以单独回退来移除全部临时素材支持。

| 提交 | 判断 | 保留或复查范围 |
| --- | --- | --- |
| `9ad8eee57` | 混合 | 保留只读 Scene 预览、太阳与空气散射。复查建筑名匹配和 Tilemap 扫描。 |
| `117f5b4b6` | 保留 | 独立功能目录、Editor 隔离和 Shader 路径。 |
| `12e006abe` | 混合 | 保留透明轮廓裁切。复查瓦片拼图与旧屋顶投影假设，后续已重构。 |
| `a4072d5be` | 保留 | 树木轮廓受光、长投影边缘处理。 |
| `1134dd2b0` | 保留 | 遮挡来源和自遮挡修正。该版本可用于重构前对照，尚无结构线编辑器。 |
| `afbc9d561` | 混合 | 保留 Sprite 编辑、分层体积、法线与投影。复查整栋 Tilemap 的输入、匹配及素材特定的识别参数。 |

## 正式建筑换图时

1. 在 `Tools/Tidal Resonance/光影结构线` 选择新 Sprite，检查屋脊、屋檐、墙面和接地线，保存为自己的 `Editor/Profiles/sprite_*.asset`。同一 Sprite 的实例可复用。
2. 逐项核对 `Editor/Profiles/map_*.asset`。配置按整栋瓦片图案匹配，Root 只是选择入口。同一图案可能有多个实例。确认演示对象全部停用后再单独处理对应配置和配套的 `.meta`。
3. 核对 `Editor/HeightLightPreview.cs` 的 `Classify` 中 `Building*`、`Hospital`、`NoodleStore`、`CapsHouse`、`Wine`、`Seller` 等场景名称。用新图复测 `Editor/RoofTrace.cs` 的瓦片颜色和双坡识别。保留 Sprite 也依赖的计算。
4. 若后续完全停用建筑 Tilemap，再复查 `RoofSilhouette.MapBounds`、`CellMatrix`、`Capture` 的拼图分支、`LightStructure.Key(Tilemap)`，以及两个窗口里的 Tilemap 选择和扫描。地形、水面等其他 Tilemap 不在本次替换范围内。
5. 在光影预览里对照世界法线、表面受光和仅投影。左右换光应交换坡面明暗，墙面应单独受光，缩放实例后投影应保持接地。重开编辑器确认新配置能重载。
