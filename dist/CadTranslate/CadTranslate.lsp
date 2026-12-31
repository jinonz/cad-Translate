; CadTranslate - CAD 图纸原位翻译插件
; 此 LSP 只注册快捷命令，不包含插件本体。
; 请先将本目录与两个 DLL 放入 %APPDATA%\\Autodesk\\ApplicationPlugins\\CadTranslate.bundle\\，
; 并重启 AutoCAD 自动加载；或先 NETLOAD CadTranslate.dll（Core DLL 需同目录）。
; 之后运行 TRANS / TRANSALL / TRANSFULL / TRANSGUI 命令。
(defun c:TRANS () (command "_.TRANS"))
(defun c:TRANSALL () (command "_.TRANSALL"))
(defun c:TRANSFULL () (command "_.TRANSFULL"))
(defun c:TRANSGUI () (command "_.TRANSGUI"))
(defun c:TRANSHELP () (command "_.TRANSHELP"))
(princ "\n CadTranslate 图纸翻译插件已加载：TRANS 选择翻译 / TRANSALL 全图翻译 / TRANSFULL 慎用全文翻译 / TRANSGUI 设置窗口")
(princ)
