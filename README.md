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

从 GitHub Releases 下载 `CadTranslate-v1.0.1.zip`，解压后将其中的 `CadTranslate` 文件夹整体复制到：

`%APPDATA%\Autodesk\ApplicationPlugins\CadTranslate.bundle\`

重启 AutoCAD 即可自动加载。压缩包中有主插件 `CadTranslate.dll`、依赖 `CadTranslate.Core.dll` 和自动加载清单 `PackageContents.xml`。

### 方式 B：拖入 LSP 加载

先按方式 A 解压并把 `CadTranslate` 文件夹放到固定位置。启动 AutoCAD 后，将该目录中的 `CadTranslate.lsp` 拖到 CAD 绘图区；若拖放未触发，也可运行 `APPLOAD` 并选中该 LSP。LSP 只注册快捷命令，不包含插件本体，因此同目录必须有 `CadTranslate.dll` 和 `CadTranslate.Core.dll`，且 DLL 应先通过自动加载清单加载或用 `NETLOAD` 加载。之后运行 `TRANS`、`TRANSALL`、`TRANSGUI` 或 `TRANSHELP`。

**单独拖入 LSP 不能完成首次安装**：LSP 不是 EXE 安装程序，必须与两个 DLL 放在一起。当前没有独立 EXE 安装器；最简单的安装方式是下载 ZIP、解压并复制到上述 bundle 目录。更新 DLL 前应关闭 AutoCAD；已经加载的程序集需要重启 AutoCAD 才能切换到新版。

## 使用

| 命令 | 说明 |
|---|---|
| `TRANSGUI` | 设置服务、语言、回填方式与批量翻译 |
| `TRANS` | 选择对象后翻译；有两个及以上有效服务时打开多模型对比 |
| `TRANSALL` | 按当前设置翻译模型空间中的对象 |
| `TRANSHELP` | 显示帮助和配置文件位置 |

功能区提供“CAD翻译”入口；若未出现，可直接输入命令。

### 添加服务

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

自定义模板支持 `$contentJson`、`$content`、`$source`、`$target`、`$apiKey`；响应字段路径例如 `data.result`、`choices.0.message.content`。

免费接口可用性取决于网络、配额和服务方策略，不能保证长期可用。在线服务会接收到待翻译的图纸文字；处理保密图纸前请确认数据政策，或使用经过授权的本地服务。

### 替换原文 / 保留原文

在主窗口“回填方式”、高级设置或多模型结果窗口中选择：

- **替换原文（直接翻译）**：用译文替换文字内容。
- **保留原文 + 追加译文**：译文紧接原文，不自动插入空格或换行。

### 多模型对比

1. 添加并启用至少两个有效服务。
2. 运行 `TRANS` 或点击“翻译选中对象”，选择对象并按回车。
3. 结果窗口自动翻译。可切换原文和目标语言，并重新翻译。
4. 选择已完成的结果，按回车/空格、双击或点击“采用”。

**每次采用仅处理当前原文：只修改选区内文字与当前原文一致的对象，随后关闭窗口。其他不同原文不会被自动处理。** 切换原文会丢弃旧请求的界面结果，避免把旧译文写到新原文上。

### 图纸处理范围

批量引擎支持 TEXT、MTEXT、块属性、标注覆盖文字、多重引线，以及可选的块定义文字；默认跳过中文、纯数字和空文本。修改块定义会影响所有同名块参照。

批量引擎按段处理 MTEXT，尽量保留格式控制码。多模型对比采用整段译文：替换模式会替换原有段内格式；追加模式保留原始 Contents 并追加转义后的译文。位置、字高等对象属性不变。重要图纸请先备份，翻译后检查显示效果。

批量翻译可用 Esc / “取消”中止；网络请求可能需等到超时才结束。已完成部分会按执行结果回填，可尝试 AutoCAD 的撤销操作恢复。

### 天正文字

- 炸开后翻译：会转换对象，可能丢失天正专有属性。
- 保留原对象并叠加译文：在单独图层生成译文。
- 尝试直接修改：依赖对应天正版本提供的接口，失败时可能跳过。

无界面 AutoCAD 无法充分验证天正对象。更稳妥的方式是先用天正导出 T3 / 普通 CAD 文字，再在副本上翻译。多模型对比目前只收集直接选中的普通文字、标注覆盖文字和多重引线，不展开块定义或天正自定义对象。

## 配置安全

- `%APPDATA%\CadTranslate\settings.json` 保存设置，**API Key 为明文**。
- `%APPDATA%\CadTranslate\cache.json` 可能包含图纸原文和译文。
- 不要公开配置、缓存、用户备份或含敏感内容的测试图纸。
- 本仓库通过 `.gitignore` 排除构建产物、用户设置备份、日志和本地图纸；发布前仍须审查暂存文件。

## 测试

`tests/mock_server.py` 是仅监听 `127.0.0.1:18080` 的本地模拟 API，不调用在线模型。

先启动模拟服务：

```bash
python tests/mock_server.py 18080
```

再在 PowerShell 运行 `tests/run-tests.ps1`，传入 MSBuild 可执行文件路径。测试包括核心编解码、默认设置、客户端、批量引擎、服务编辑窗口和多模型结果切换/采用防护。脚本输出失败时以非零状态退出。

自动化测试不能代替 AutoCAD 内的真实交互验证。功能区、多文档交互和天正运行时需要在实际 CAD 环境中检查。

## 目录

- `CadTranslate.Core/`：客户端、调度、缓存、文本编解码和设置。
- `CadTranslate.Acad/`：命令、窗口、扫描、回填、天正与功能区。
- `dist/CadTranslate/`：安装清单与可选 LSP；安装包从 GitHub Releases 下载。
- `tests/`：模拟 API、核心测试和 WinForms 回归测试。
