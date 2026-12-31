# CAD 图纸原位翻译插件（CadTranslate）

AutoCAD 图纸翻译插件，使用 C# / .NET Framework 4.8。支持在线翻译 API、本地 OpenAI 兼容服务、多个模型对比，以及替换原文或保留原文追加译文。

## 兼容范围

- 当前以 **AutoCAD 2023** 的托管程序集编译和测试。
- AutoCAD 2022–2024 可针对相应版本的程序集重新编译；未逐版本验证。
- **AutoCAD 2025 起使用 .NET 8，本项目的 net48 DLL 不支持直接加载。** 自动加载清单仅覆盖 2022–2024。
- 天正 T20 对象有单独处理方式，具体效果依赖天正运行环境，建议先在图纸副本上测试。

## 构建

需要 Windows、Visual Studio 2019/2022 Build Tools（MSBuild）、.NET Framework 4.8，以及本机 AutoCAD 的 .NET API 程序集。

在项目根目录运行（按实际安装位置修改 `AcadDir`）：

```bash
MSBuild.exe CadTranslate.Acad/CadTranslate.Acad.csproj /p:Configuration=Release '/p:AcadDir=C:\Program Files\Autodesk\AutoCAD 2023'
```

主工程会同时构建 Core。输出位于 `CadTranslate.Acad/bin/Release/`。

## 安装

### 方式 A：应用包自动加载（推荐）

从 [最新发布页](https://github.com/jinonz/cad-Translate/releases/latest) 下载 `CadTranslate-v1.0.32.zip`，将包内 `CadTranslate/` 文件夹中的四个文件复制到以下目录（没有该目录时新建），不要再嵌套一层子目录：

`%APPDATA%\Autodesk\ApplicationPlugins\CadTranslate.bundle\`

重启 AutoCAD 即可自动加载。压缩包仅含主插件 `CadTranslate.dll`、依赖 `CadTranslate.Core.dll`、`CadTranslate.lsp` 和自动加载清单 `PackageContents.xml`，不含本地模型配置、API Key、译文缓存或个人设置。更新不会覆盖 `%APPDATA%\CadTranslate\` 下的已有配置。

### 方式 B：拖入 LSP 加载

先按方式 A 解压并把 `CadTranslate` 文件夹放到固定位置。启动 AutoCAD 后，将该目录中的 `CadTranslate.lsp` 拖到 CAD 绘图区；若拖放未触发，也可运行 `APPLOAD` 并选中该 LSP。LSP 只注册快捷命令，不包含插件本体，因此同目录必须有 `CadTranslate.dll` 和 `CadTranslate.Core.dll`，且 DLL 应先通过自动加载清单加载或用 `NETLOAD` 加载。之后运行 `TRANS`、`TRANSALL`、`TRANSGUI` 或 `TRANSHELP`。

**单独拖入 LSP 不能完成首次安装**：LSP 不是 EXE 安装程序，必须与两个 DLL 放在一起。当前没有独立 EXE 安装器；最简单的安装方式是下载 ZIP、解压并复制到上述 bundle 目录。更新 DLL 前应关闭 AutoCAD；已经加载的程序集需要重启 AutoCAD 才能切换到新版。

## 使用

功能区的“全文翻译”按钮会给出红色风险提示，并要求确认后才开始。它扫描模型空间、布局空间和已引用的块定义，保留原文并按对象原文字色在旁边添加译文。大型图纸可能长时间卡顿。

| 命令 | 说明 |
|---|---|
| `TRANSGUI` | 设置服务、语言和回填方式，或翻译选中的对象 |
| `TRANS` | 翻译已选对象，或提示框选；有两个及以上有效服务时打开多模型对比 |
| `TRANSALL` | 按当前设置翻译模型空间中的对象 |
| `TRANSHELP` | 显示帮助和配置文件位置 |

“CAD翻译”功能区提供“设置 / 服务”和“翻译选中”。整图翻译从命令行运行 `TRANSALL`。

### 添加服务

功能区的“全文翻译”按钮和 TRANSFULL 命令会先显示风险提示，再等待确认。确认后扫描模型空间和布局空间文字、属性、标注、引线以及已引用的块定义，保留原文并按原文字色在旁边添加译文。图纸较大时可能长时间卡顿。

首次安装的服务列表为空，按需点击“＋ 添加”，已有用户配置不会被清空。

| 服务 | 配置 |
|---|---|
| Google 免费翻译 | 无需 Key；可能限流，带备用端点 |
| MyMemory | 无需 Key；受匿名配额限制 |
| Bing 免费翻译 | 无需 Key；部分网络可能被风控或返回空响应，不保证可用 |
| OpenAI 兼容 | API 地址、模型、Key；本地 localhost/127.0.0.1 服务可不填 Key |
| Anthropic Messages | API 地址、Key、模型 |
| DeepL / Google Cloud / 百度 | 对应服务地址和凭据；百度还需要 AppId |
| LibreTranslate | 自建服务地址，Key 可选 |
| 自定义模板 | 地址、方法、请求模板和响应字段路径 |

OpenAI 兼容地址可填写根地址、以 `/v1` 结尾的地址或完整 `/chat/completions` 地址。服务窗口提供连接测试和模型列表获取功能。

自定义模板支持 `$contentJson`、`$content`、`$source`、`$target`、`$model`、`$apiKey`；响应字段路径例如 `data.result`、`choices.0.message.content`。可填写可选“模型列表 URL”（独立 GET 请求，支持 `$apiKey`、`$model`、`$sourceLang`、`$targetLang`；JSON 支持 `data[].id`、`models[].name` 或 `items[]`），然后点击获取模型；留空该 URL 时仍可在模型框手动输入模型名。

免费接口可用性取决于网络、配额和服务方策略，不能保证长期可用。在线服务会接收到待翻译的图纸文字；处理保密图纸前请确认数据政策，或使用经过授权的本地服务。

### 替换原文 / 保留原文

在主窗口唯一的“翻译选项”中选择替换或保留原文，统一适用于普通 CAD 文字和天正文字。高级设置中的“原文与译文显示方式”独立保存，可选同行并列、换行或斜杠分隔；多模型结果窗口中的保留原文选项沿用此排版设置。

- **替换原文（直接翻译）**：用译文原位替换文字内容；天正接口不可用时跳过并提示，不改为叠加或炸开。
- **保留原文 + 按高级设置排版**：在“高级设置 → 普通 CAD 文字排版 → 原文与译文显示方式”中选择，设置会保存，下次打开仍然生效。

| 显示方式 | 效果 |
|---|---|
| 同行并列 | `原文  译文`（空格分隔；天正的独立译文沿文字方向接排） |
| 换行 | 原文在上、译文在下 |
| 斜杠分隔（默认） | `原文 / 译文` |

选择“换行”时，TEXT 保留原对象并在其下方创建同格式译文；块属性转为多行属性以保留所属块；MTEXT 和多重引线使用段落换行；标注使用 CAD 标注的第二行控制码。天正对象仍保留原对象，在其所属空间新增译文文字。

### 多模型对比

1. 添加并启用至少两个有效服务。
2. 运行 `TRANS` 或点击“翻译选中对象”，选择对象并按回车。
3. 结果窗口自动翻译。可切换原文和目标语言，并重新翻译。
4. 多条不同原文时，选择一个服务的已完成译文后按回车/空格、双击或点击“翻译选中全部”，会由该服务翻译并写回选区的全部不同原文；逐条按原文匹配 CAD 对象。
5. 点击“仅采用当前译文”只回填当前预览对应原文。选区中有多条不同原文时，这条路径不会翻译其余原文。


### 图纸处理范围

批量引擎支持 TEXT、MTEXT、块属性、标注覆盖文字、多重引线，以及可选的块定义文字；默认跳过中文、纯数字和空文本。修改块定义会影响所有同名块参照。多模型对比选择块参照时读取该参照的属性，不修改共享块定义。

批量引擎按段处理 MTEXT，尽量保留格式控制码。多模型对比采用整段译文，并沿用高级设置中的显示方式。追加模式下对象位置、字高等属性保持不变；选择“换行”时 TEXT 会在原文下方新增同格式译文对象。重要图纸请先备份，翻译后检查显示效果。

批量翻译可用 Esc / “取消”中止；网络请求可能需等到超时才结束。已完成部分会按执行结果回填，可尝试 AutoCAD 的撤销操作恢复。

### 天正对象保护

- 不再有独立的“天正对象处理”选项，避免与“翻译选项”重复或互相覆盖；两类文字共用 `KeepOriginal` 设置。
- 两种翻译选项均不炸开、不删除天正原对象。替换只通过天正文字接口修改内容，接口不可用时跳过并提示。
- 保留原文时，在源对象所属空间新增译文文字：同行/斜杠模式根据原文宽度估算接排位置，换行模式放在下方。“天正译文位置”只调整换行模式的下移距离，真实天正对象的字形与对齐仍需在图纸副本中检查。
- 旧 `TianzhengMode` 字段不再决定行为，保存时按统一选项同步为 `managed` / `overlay`；旧炸开模式不会被执行。

多模型对比会读取选区内受支持的天正文字、标注和引线。读不到文字时跳过对象并给出诊断；替换需要同一个文字成员可写，保留原文则需要可用的定位信息。真实天正对象的读取与回填应在加载相应组件的环境中用图纸副本验证。

## 配置安全

- `%APPDATA%\CadTranslate\settings.json` 保存设置，**API Key 为明文**。
- `%APPDATA%\CadTranslate\cache.json` 可能包含图纸原文和译文。
- 不要公开配置、缓存、用户备份或含敏感内容的测试图纸。
- 本仓库通过 `.gitignore` 排除构建产物、用户设置备份、日志和本地图纸；发布前仍须审查暂存文件。

## 发布打包

完成 Release 构建后，运行 `scripts/package-release.ps1 -Version 1.0.35`。如果构建到独立临时目录，可通过 `-PluginAssembly` 和 `-CoreAssembly` 指定已验证 DLL 的路径。脚本只从明确列出的四个输入文件生成 ZIP，不读取 `%APPDATA%\CadTranslate\` 下的配置、模型数据或缓存。安装包在 GitHub Releases 提供，源码仓库不再保留旧版 ZIP。

## 测试

`tests/mock_server.py` 是仅监听 `127.0.0.1:18080` 的本地模拟 API，不调用在线模型。

先启动模拟服务：

```bash
python tests/mock_server.py 18080
```

再在 PowerShell 运行 `tests/run-tests.ps1`，传入 MSBuild 可执行文件路径。测试包括核心编解码、默认设置、客户端、批量引擎、服务编辑窗口和多模型结果切换/采用防护。脚本输出失败时以非零状态退出。

`tests/run-cad-tests.ps1` 使用相同 MSBuild 参数，在 AutoCAD Core Console 中测试三种排版、旋转 TEXT、块属性、MTEXT、标注、天正译文位置计算和 `TRANS` 预选对象。测试使用临时数据库和 AutoCAD 随附的示例图纸副本。先运行常规测试脚本构建 Release DLL。

自动化测试不能代替 AutoCAD 内的真实交互验证。功能区、多文档交互和真实天正运行时需要在实际 CAD 环境中检查。

## 目录

- `CadTranslate.Core/`：客户端、调度、缓存、文本编解码和设置。
- `CadTranslate.Acad/`：命令、窗口、扫描、回填、天正与功能区。
- `dist/CadTranslate/`：安装清单与可选 LSP；安装包从 GitHub Releases 下载。
- `tests/`：模拟 API、核心测试和 WinForms 回归测试。
