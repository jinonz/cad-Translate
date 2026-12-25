# CadTranslate v1.0.3

- 新增原文与译文的三种排版：同行并列、换行、斜杠分隔。设置会保存，批量翻译与多模型采用共用。
- 修复主窗口、高级设置、服务编辑窗口中的文字裁切与字段重叠。
- 自定义模板支持手动输入模型名，也可配置 GET 地址获取模型列表。
- 统一替换/保留原文选项；天正对象不炸开、不删除，独立译文按所选排版放置。

已通过 78 项核心测试、服务窗口及多模型回归、43 项 AutoCAD Core Console 实体检查。真实天正自定义对象仍需在图纸副本中检查视觉效果。

关闭天正／AutoCAD，将安装包 `CadTranslate/` 内的四个文件复制到 `%APPDATA%\Autodesk\ApplicationPlugins\CadTranslate.bundle\`，不要额外嵌套子目录，然后重新启动 CAD。

安装包仅包含两个 DLL、LSP 和加载清单，不含个人模型配置、API Key、设置文件或译文缓存；不会覆盖已有本地配置。当前 DLL 面向 AutoCAD 2023 的 .NET Framework 4.8 环境，不支持直接加载到 AutoCAD 2025 及更新版本。
