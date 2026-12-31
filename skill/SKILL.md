---
name: fuguang-island
description: 浮光岛 v1.4.2 Windows 液态玻璃灵动岛（MIT 开源免费、非商业）的安装、跨版本免重装升级、学习番茄钟、壁纸联动与使用排障 Skill。当用户想在自己或朋友的 Windows 电脑上安装/升级/卸载「浮光岛」灵动岛，接入已购买的 Wallpaper Engine 实时小壁纸，或使用番茄钟/一键学习/分时段鼓励、媒体小窗/字幕、屏幕使用可视化、小灵宠、全局 API 粘贴识别、Xbox 手柄防游戏干扰等功能并需要协助时执行。仅在用户明确要求安装或管理浮光岛时执行脚本，不主动改动用户系统。
---

# 浮光岛 v1.4.2 安装与部署 Skill（开源免费 · 非商业 · 一体版）

## 核心约束（必须遵守）

1. **单一一体版本 v1.4.2**：`versions\1.4.2\AuraIsland.exe`，`current.txt` 内容必须是 ASCII 无换行的 `1.4.2`。一级页签固定为 **屏幕 / 学习 / 灵宠 / 媒体 / 日常**（v1.4.2 已移除消息抽屉与快捷回复，不要再向用户承诺消息通知功能）。
2. **开源免费、MIT 许可证、非商业**：免费分享，版权署名「浮光岛开源贡献者」。包内**严禁包含或生成** `data\` 目录、用户真实 API Key、个人姓名、个人盘符安装路径或平台水印字样。
3. **Wallpaper Engine（WE）严格前提与真实机制**：
   - 前提：**使用者本人已在 Steam 购买并安装 Wallpaper Engine**。
   - 实时小壁纸是在本机对 WE 渲染窗口做只读抓帧（`PrintWindow`，不含桌面图标/任务栏），在内存中缩放推送给灵动岛背景：模糊默认 0、柔光遮罩默认 0.24、构图支持 `smart` / `fill` / `fit`，帧率 2/4/8 FPS，收起/隐藏停止抓帧，黑帧自动回退清晰静态预览。
   - **不分发任何壁纸文件、不绕过 Steam 付费、不上传壁纸、抓帧不落盘、不修改 WE 设置**。未检测到 WE 时明确告知并回退 Windows 桌面壁纸取色/默认渐变/用户本地 DIY 图。
4. **小灵宠与自定义图片非商用提醒**：内置 6 款原创萌宠与「导入图片做头像」**仅供个人学习娱乐，不用于商业用途**。使用者导入第三方角色/图片若用于商业用途须自行取得授权。
5. **学习专注与勿扰边界**：番茄钟支持正/倒计时（25/45/60 分钟档位）与一键学习（开始计时 + 勿扰 + 收起）。勿扰只关闭设备连接等非必要弹出，学习计时完成仍会提醒。分时段鼓励默认「固定文案 / 每日随机」免 Key 可用；「AI 生成」需使用者自行配置 API Key，接口失败或返回为空会自动改用本地每日随机文案且不重复重试。
6. **手柄游戏隔离红线**：Xbox 手柄服务只读 `XInputGetState`，不 Hook、不注入；游戏/全屏保护时灵动岛**不切页、不弹窗、不震动、不派发手柄指令**，西瓜键归系统 Game Bar。
7. **互不干扰**：浮光岛与「朝夕书架」等桌面组件可共存。执行脚本时**只结束可执行文件路径位于目标 `-InstallDir` 之内的 `AuraIsland.exe` 进程**，绝不结束其它软件进程。

## 包内文件结构（Skill 安装包）

- `SKILL.md`：本说明文件。
- `payload\`：干净的 v1.4.2 单版本自包含程序（`浮光岛.exe` 启动器、`current.txt`=`1.4.2`、`version.txt`=`1.4.2`、`versions\1.4.2\` 含完整自包含运行库与萌宠立绘，朋友无需安装 .NET）。
- `scripts\install.ps1`：安装与免重装升级脚本（PS 5.1 / PS 7 兼容）。复制干净程序文件到目标目录，**保留目标已有 `data\` 个人数据与 `versions\` 旧版本目录**，并默认把 `current.txt` 更新为 `1.4.2`（除非显式传 `-KeepCurrentVersion`）。
- `scripts\uninstall.ps1`：干净卸载脚本（默认保留 `data\`，加 `-RemoveData` 才删个人数据）。
- `scripts\detect-wallpaper.ps1`：WE / Steam 与当前壁纸只读检测脚本（支持 `-Json` 与 `-SimulateNoWe`）。
- `使用说明.md`、`浮光岛_v1.4.2_说明书.html`（双击浏览器可看图文版）、`LICENSE`、`NOTICE.md`。

## 执行步骤（Agent 指南）

### A. 全新安装或跨版本免重装升级（支持从 v1.2.x / v1.3 / v1.4 / v1.4.1 直接升到 1.4.2）

先向用户确认安装目录（不指定则默认 `%LOCALAPPDATA%\Programs\FuguangIsland`），确认用户**已完整解压**整个 `浮光岛Skill` 文件夹，然后执行（`<SKILL_DIR>` 为当前 `SKILL.md` 所在目录）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "<SKILL_DIR>\scripts\install.ps1" -InstallDir "<安装目录>" -DesktopShortcut -StartNow
```

参数说明（全部为 `[switch]` 开关，**不要在 PS 5.1 `-File` 调用里写 `:$false`**）：
- `-InstallDir <路径>`：目标安装目录（要免重装覆盖到旧版安装位置时，填旧版所在目录；脚本会保留其中的 `data\`）。
- `-DesktopShortcut` / `-NoDesktopShortcut`：桌面快捷方式默认创建；不想创建加 `-NoDesktopShortcut`。
- `-EnableAutoStart`：写入当前用户开机自启（用户没明确要求自启时不要加）。
- `-StartNow`：安装完立即启动。
- `-KeepCurrentVersion`：排障用——保留旧 `current.txt` 不切换版本（普通升级不要加）。

### B. 免跑脚本的软件内升级（推荐普通用户）

1. 自动检查：打开浮光岛 **设置 → 更新与版本 → 检查更新**（更新源留空即内置官方 GitHub Releases 源，内置镜像兜底）。
2. 手动导入：若离线或自动源未刷新，点 **导入更新包 (.zip)…**，直接选择 `浮光岛_v1.4.2_普通安装包.zip`、Skill 包或更新包 zip（`ImportPackageAsync` 支持三种目录结构）。
3. 弹窗选「保留旧版本（可一键回退，推荐）」或「覆盖旧版本」，完成后重启即可切换到 v1.4.2，`data\` 个人配置不丢。

### C. 检测 Wallpaper Engine 与联动小壁纸

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "<SKILL_DIR>\scripts\detect-wallpaper.ps1" -Json
```

### D. 卸载浮光岛

```powershell
# 默认保留 data\ 个人数据
powershell -NoProfile -ExecutionPolicy Bypass -File "<SKILL_DIR>\scripts\uninstall.ps1" -InstallDir "<安装目录>"

# 仅在用户明确要求彻底清除个人数据时：
powershell -NoProfile -ExecutionPolicy Bypass -File "<SKILL_DIR>\scripts\uninstall.ps1" -InstallDir "<安装目录>" -RemoveData
