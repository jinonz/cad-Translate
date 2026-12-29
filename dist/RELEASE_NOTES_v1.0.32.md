# CadTranslate v1.0.32

v1.0.3 的第 2 批修复。

- 修复 `TRANS` 对预选对象的处理，并统一多模型对比的选区文字读取与回填。采用译文时只写入选区中仍与当前原文匹配的对象。
- 修复多模型切换目标语言后的提示词、结果状态和默认选中行，并改善大字体下的窗口布局。MyMemory 在自动识别模式下可识别中文和含假名的日文原文。
- 改善天正文字、标注和引线的读取及回填诊断。替换沿用已成功读取的可写成员，保留原文时使用对象的可用定位信息。
- 功能区保留设置和选区翻译入口。整图翻译可运行 `TRANSALL`。

已通过 84 项核心检查、WinForms 服务设置与多模型对比回归，以及 58 项 AutoCAD 2023 Core Console 检查。翻译服务使用本地模拟接口验证。AutoCAD 桌面功能区、多文档交互和真实天正对象仍需在实际环境中验证。

关闭天正／AutoCAD，将 ZIP 中 `CadTranslate/` 内的四个文件复制到 `%APPDATA%\Autodesk\ApplicationPlugins\CadTranslate.bundle\` 后重启 CAD。安装包包含两个 DLL、LSP 和加载清单。
