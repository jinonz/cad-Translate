# CadTranslate v1.0.31

v1.0.3 的第 1 批修复，不是功能升级。

- 修复 `TRANS` 的标准 DXF 选择过滤，允许拾取天正自定义标注／引线，再按支持的对象类型筛选。
- 为识别为文字载体的 TCH 对象尝试读取文字成员；无法安全读取或写回时提示并保留原对象，不炸开、不删除。
- 修正自定义服务的模型列表提示：手填模型名不需要获取列表；自定义 POST 缺少请求体时单独提示。

已通过 78 项核心测试、服务编辑及多模型 UI 回归、50 项 AutoCAD Core Console 实体与分类检查。真实天正自定义引线仍需在加载对应组件的环境中，用图纸副本确认读取和回填效果。

关闭天正／AutoCAD，将安装包 `CadTranslate/` 内四个文件复制到 `%APPDATA%\Autodesk\ApplicationPlugins\CadTranslate.bundle\`，不要再嵌套子目录，然后重启 CAD。

安装包仅含两个插件 DLL、LSP 和加载清单，不含个人模型配置、API Key、设置文件或缓存。
