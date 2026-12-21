# 杀戮尖塔 2 MOD 管理器 (sts2-mod-tool)

便携单文件版《杀戮尖塔 2》MOD 管理器，不需要 Steam，数据源为尖塔补给站（https://workshop.apricityx.top）。

## 下载

到 [Releases](https://github.com/NanShiyi-1125/sts2-mod-tool/releases) 下载 `sts2-mod-tool.exe`（Windows x64，单文件，不用装任何运行库）。

## 使用教程

### 1. 放到游戏目录

把 `sts2-mod-tool.exe` 复制到《杀戮尖塔 2》游戏根目录，和 `mods` 文件夹同级：

```
Slay the Spire 2/
├── mods/
└── sts2-mod-tool.exe
```

### 2. 启动

双击 `sts2-mod-tool.exe`，会自动打开浏览器访问 `http://127.0.0.1:25873/`。关掉黑框（命令行窗口）即退出程序。

也可以加参数走终端菜单：`sts2-mod-tool.exe --cli`

### 3. 搜索和安装

- 顶部搜索框输入名字，回车或等 0.3 秒自动搜索（服务端分页，不是本地过滤）
- 卡片按钮说明：
  - 「安装」：没装过，点击开始下载
  - 「已安装」：已装且是最新版
  - 「更新」：已装但补给站有新版，点击重新下载覆盖
- 每个 mod 会解包到 `mods/<mod 名字>/`，包内多套的一层同名目录会自动剥掉

### 4. 下载列表

点顶部「下载列表」打开右侧抽屉：

- 显示每个任务的 mod 名字、时间、进度、完成/失败状态
- 右上角可调并发数（1-16，默认 8），会记在浏览器里
- 历史记录保存在 `mods/.sts2-history.json`，重开程序仍能看到
- 安装失败时错误信息会显示在对应条目里

### 5. 前置依赖

装完会读取 mod 的 `mod_manifest.json` 里的 `dependencies`：

- 检测到缺少前置会弹窗询问「是否一键安装」
- 点确定后在补给站按名字搜索并自动开始下载
- 关掉弹窗也没关系，下载列表里留了「一键安装前置」按钮

### 6. 已安装列表

点顶部「已安装」展开：

- 列出所有已装 mod：名字、目录、版本号（读自 mod 的 json）
- 手动放进 mods 的、本地导入的会标「手动安装」/「本地（无法在线安装）」
- 每条有「更新」和「删除」按钮：
  - 更新：重新下载最新版覆盖安装
  - 删除：把该 mod 文件夹移到 `mods/.trash/`，不会直接删，需要时可手动恢复

### 7. 导入 / 导出

- **导出列表**：弹窗问是否把无法在线安装的 mod 一起打包
  - 确定：生成 `sts2-mods.zip`，内含在线清单 `mods-list.json` 和 `local-mods/<名字>/` 文件夹
  - 取消：只导出 `sts2-mods.json`（只有在线 mod 的 id 和标题）
- **导入列表**：支持 json / txt / zip
  - json / zip：按清单下载在线 mod，zip 里的本地 mod 直接解压进 mods
  - txt：每行一个创意工坊 id
  - 已安装的会自动跳过
- **启动自更新**：启动时检测 GitHub Release 是否有新版，有就询问是否在线更新（下载后自动替换并重启）
- **导入本地 MOD**：单独导入 zip / 7z / rar 格式的 mod 包，自动按 mod 名字建文件夹，同样会检查前置

### 8. 日志

所有操作记录在 `mods/.sts2-tool.log`，出问题可以把这个文件发出来排查。

## 常见问题

**下载不动？**
先看 `mods/.sts2-tool.log`。没有报错一般是包大在慢慢下；卡住可以把并发数调高。海外节点慢的话挂个系统代理会好很多。

**需要挂代理吗？**
不强制。程序会依次尝试描述符里的多个节点（含国内镜像），某个 403 或超时会自动换下一个；挂了系统代理程序会跟着走。

**手动装的 mod 能认吗？**
能。扫描 `mods/` 目录时按文件夹名、dll/json 名去补给站匹配，匹配上会标「手动安装」，匹配不上的显示为本地 mod。

**会替换我的存档吗？**
不会，只动 `mods/` 目录。

## 构建

```
dotnet publish -r win-x64 --self-contained -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -c Release -o publish-win
```

## 作者

南拾忆 — https://github.com/NanShiyi-1125
