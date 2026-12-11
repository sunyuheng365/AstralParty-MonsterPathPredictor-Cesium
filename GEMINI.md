# MonsterPathPredictor 开发入口

本项目是 CesiumLoader 的 PVE 路线预测插件。用户要求改变点击、快捷键、选怪、虚拟走位或游戏内标注时，从实际触发该行为的插件入口实现改动。

- **点击怪物或切换锁定对象**　从 `src/MonsterPathPredictor/ModEntry.cs` 和 `Runtime/MonsterPicker.cs` 跟踪选中对象。如果问题只在重叠怪物或拖动地图后出现，把该条件带进复现步骤。
- **F10 面板或虚拟走位**　在同一项目的 `Runtime/MonsterPickerPopup*.cs` 定位控件和预览状态。修改路线计算时，同时核对 `Core/` 中的预测结果和面板显示。
- **路线与标签布局**　在仓库根目录运行 `dotnet run --project tools/OverlayPreview/OverlayPreview.csproj -c Release -- <输出目录> both`，把输出目录替换为本机路径，对照生成的 PNG 检查布局。点击命中、镜头移动后的锚点和实际渲染需在游戏内复现。

改动后执行 `dotnet test tests/MonsterPathPredictor.Tests/MonsterPathPredictor.Tests.csproj -c Release`。交付安装包时运行 `.\scripts\package.ps1` 并记录生成的 ZIP。用户要求实机验收时，用 Toys 将该包导入选中的本机实例，重启后按复现步骤核对实际表现。SDK 引用和回放认证入口见 [项目说明](README.md)。
