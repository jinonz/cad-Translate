; CadTranslate - CAD 图纸原位翻译插件
; 将本目录加入 AutoCAD 支持文件搜索路径，或直接用 NETLOAD 加载 CadTranslate.dll，
; 然后运行 TRANS / TRANSALL / TRANSGUI 命令。
(defun c:TRANS () (command "_.TRANS"))
(defun c:TRANSALL () (command "_.TRANSALL"))
(defun c:TRANSGUI () (command "_.TRANSGUI"))
(defun c:TRANSHELP () (command "_.TRANSHELP"))
(princ "\n CadTranslate 图纸翻译插件已加载：TRANS 选择翻译 / TRANSALL 全图翻译 / TRANSGUI 设置窗口")
(princ)
