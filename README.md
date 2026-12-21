# 杀戮尖塔 2 MOD 管理器 (sts2-mod-tool)

便携单文件版《杀戮尖塔 2》MOD 管理器，不需要 Steam，数据源为尖塔补给站（https://workshop.apricityx.top）。

## 用法

把 `sts2-mod-tool.exe` 放到游戏根目录（和 `mods` 文件夹同级），双击运行会在 `http://127.0.0.1:25873/` 启动本地网页界面并自动打开浏览器。

也可以加 `--cli` 参数走终端菜单。

## 功能

- 网页卡片列表，带封面图、搜索（服务端分页）和刷新
- 每个 mod 单独放在 `mods/<标题>/` 文件夹，解包自动剥掉重复的顶层目录
- 卡片会显示「安装」「已安装」「更新」，逐个对比 `contentVersion` 判断是否有新版
- 下载列表为右侧抽屉，可设置并发数（1-16，默认 8），记录历史（`mods/.sts2-history.json`）
- 安装后检查 `mod_manifest.json` 的 `dependencies`，缺前置会弹窗询问并一键安装
- 支持导入/导出 mod 列表（`sts2-mods.json`），导入时跳过已安装的
- 能识别手动安装的 mod（按目录名、dll/json 名匹配）
- 日志写在 `mods/.sts2-tool.log`

## 构建

```
dotnet publish -r win-x64 --self-contained -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -c Release -o publish-win
```

## 作者

南拾忆 — https://github.com/NanShiyi-1125
