# Orca WB2API Usage (`orca-wb2api-usage`)

<p align="center">
  <a href="#中文说明">中文说明</a> · <a href="#english">English</a>
</p>

An [Orca](https://www.onorca.dev) desktop plugin that displays your self-hosted **WorkBuddy2API (`wb2api`)** account pool quota in Orca's bottom-left status bar and opens a smooth, native floating Usage popover on click — on **Windows and macOS**.

一个用于 [Orca](https://www.onorca.dev) 桌面端的插件：在底部状态栏左侧常驻显示自建 **WorkBuddy2API (`wb2api`)** 号池额度，点击即可在左下角弹出仿原生「使用量」风格的丝滑浮窗卡片（不占用右侧边栏），支持 **Windows 与 macOS**。

---

## 中文说明

### 功能特性

- **状态栏常驻**：固定显示在 Orca 底部状态栏左侧（紧邻内置使用量条），采用与原生状态栏一致的中性字色；低额度或账号异常时自动切换告警/危险色标。
- **点击弹出原生浮窗（不占右侧边栏）**：
  - **Windows**：使用 WPF 无边框圆角阴影浮窗，常驻预热实现毫秒级弹出与 60–120fps 淡入上滑动画；
  - **macOS**：使用系统自带的 `osascript`（JXA）创建无边框原生 `NSWindow`，内嵌 `WKWebView` 渲染卡片，同样常驻预热、即点即出，**无需 Xcode、无需编译、无第三方依赖**；
  - 固定锚定在 Orca 窗口左下角状态栏正上方（状态栏高度 24px，左边距 8px），点击外部、按 `Esc` 或再次点击状态栏自动收起；
  - 顶部实时每秒倒计时显示距离下次自动刷新的剩余时间；
  - 多账号主页汇总整个号池，仅列出正在走积分的账号（默认近 30 分钟）。点击「全部账号」查看所有账号及详情。
  - 支持点击账号行展开详情（剩余/总积分、已用积分、最近过期倒计时、今日签到、Token 保活状态）；
  - 支持一键切换 **剩余 % / 已用 %**，以及在浮窗内直接修改接口地址与只读 Token。
- **联动内置刷新键**：被动监听 Orca 的用量刷新动作（`<Orca 用户数据目录>/orca-usage-readings.json`），点击内置状态栏 `↻` 刷新按钮时会自动同步刷新 `WB2API` 额度。
- **安全加密存储**：只读访问 Token 通过 Orca `secrets:own` 加密保存（Windows 凭据管理器 / macOS 钥匙串），不写入明文配置文件；本地 Worker 与浮窗之间仅通过 `127.0.0.1` 随机端口与一次性随机 Nonce 通信。

### 环境要求

- **Orca Desktop** `>= 1.4.300`
- **Windows 10 / 11** 或 **macOS 11 (Big Sur) 及以上**
  - Windows 浮窗由 `popup/wb2api-popup.exe`（WPF）提供；
  - macOS 浮窗由 `popup/macos/wb2api-popup.jxa` + `popup.html` 提供，直接运行在系统自带的 `/usr/bin/osascript` 上；
  - 状态栏轮询与额度请求本身运行在 Orca 的 Node.js Worker 中，与系统无关。
- 自建的只读额度 JSON 接口（仓库 `server/wb2api_usage_server.py` 提供了零依赖 Python 服务端实现）

### 安装方式

#### 方式一：通过 Orca CLI 从 GitHub 直接安装（推荐）

```bash
# 1. 先查看插件权限并获取审批指纹（macOS 终端 / Windows PowerShell 均可）
orca plugin install Aniubis/orca-wb2api-usage --json

# 2. 确认权限无误后，使用上一步返回的 fingerprint 完成授权安装
orca plugin install Aniubis/orca-wb2api-usage --approve <fingerprint> --json
```

#### 方式二：从 GitHub Releases 下载离线包安装

1. 前往 [Releases](https://github.com/Aniubis/orca-wb2api-usage/releases) 下载 `orca-wb2api-usage-v1.1.0.zip` 并解压到本地目录（例如 Windows `C:\plugins\orca-wb2api-usage`，macOS `~/plugins/orca-wb2api-usage`，目录中需能直接看到 `orca-plugin.json`）。
2. 运行安装命令：

```bash
# Windows PowerShell
orca plugin install "C:\plugins\orca-wb2api-usage" --json
orca plugin install "C:\plugins\orca-wb2api-usage" --approve <fingerprint> --json

# macOS 终端
orca plugin install "$HOME/plugins/orca-wb2api-usage" --json
orca plugin install "$HOME/plugins/orca-wb2api-usage" --approve <fingerprint> --json
```

#### macOS：从本地仓库/拷贝目录一键安装

如果你已经把本项目放在 Mac 上（`git clone`、AirDrop 或 `scp` 均可），可以直接运行：

```bash
bash scripts/install-macos.sh
```

脚本会依次执行 `orca plugin validate`、`orca plugin test`、`orca plugin install`，并在输出中出现审批指纹时自动带上 `--approve` 完成安装。若 `orca` 不在默认 PATH，可用 `ORCA_BIN=/path/to/orca bash scripts/install-macos.sh`。

### 配置使用

1. 安装后，Orca 底部状态栏左侧会出现 **`WB2API 未配置`**。
2. 点击它弹出浮窗，在底部的配置表单中填写：
   - **额度接口地址**：例如 `https://your-server.example.com/wb2api-usage`
   - **只读访问 Token**：你在服务端配置的 `WB2API_USAGE_TOKEN`
3. 点击 **「保存并刷新」** 即可生效。浮窗默认（跟随 Orca）在 Windows 上按 Orca 状态栏底色切换深浅配色、无法识别时跟随系统；在 macOS 上「跟随 Orca」按系统浅色/深色外观渲染。你也可以在 Orca「设置 → 插件 → WB2API 使用量」中手动选择浅色、深色或跟随系统，并调整刷新间隔、百分比模式与低额度阈值。

### macOS 原生浮窗说明

macOS 版的浮窗不依赖 Electron 的额外窗口权限，也不需要编译任何二进制：

- **宿主脚本**：`popup/macos/wb2api-popup.jxa`，由 Worker 通过 `/usr/bin/osascript -l JavaScript <脚本> --html <popup.html> --api http://127.0.0.1:<port> --nonce <nonce> --theme <mode> --resident [--hidden]` 常驻启动。
- **窗口**：无边框 `NSWindow`（`NSFloatingWindowLevel`，可跨 Space / 全屏辅助显示），内容视图按 14px 圆角裁剪并由系统绘制阴影；大小由网页实测后上报，窗口以「底边固定、向上生长」的方式平滑调整。
- **锚定**：通过 `CGWindowListCopyWindowInfo` 找到最上层的 Orca 主窗口，把卡片贴近其左下角、状态栏上方（无需辅助功能 / 屏幕录制权限）；找不到 Orca 窗口时回退到主屏左下角。
- **显隐**：点击状态栏 → Worker 记录 `toggle` 事件 → 宿主脚本在 150ms 轮询周期内取出并显示/隐藏；窗口失去键盘焦点（点外部）、按 `Esc`（网页上报 `/popup-request-hide`）或再次点击状态栏都会收起。每次显示时重新读取 Orca 窗口位置，支持多显示器。
- **主题**：`popupTheme` 为 `light` / `dark` 时给窗口设置 `NSAppearance`，网页用 `prefers-color-scheme` 跟随；`orca` / `auto` 时跟随系统外观。
- **本地桥接**：Worker 只监听 `127.0.0.1` 随机端口，所有接口都校验 `X-Nonce`（SSE 用 `?nonce=`）。macOS 相关端点：`GET /popup-poll`（事件/尺寸/主题轮询）、`POST /popup-size`、`POST /popup-request-hide`；网页端复用原有的 `/state`、`/events`、`/refresh`、`/toggle-mode`、`/save-config`、`/clear-token`。
- **排障**：浮窗没有出现时，先确认插件已启用，然后运行 `orca plugin logs wb2api-usage` 查看以 `popup:` 开头的宿主脚本输出（例如 `missing --api`, `cannot read popup html` 或 `application ...` 相关报错）。另外可以直接用浏览器打开 `popup/macos/popup.html` 预览界面（自带演示数据，支持 `?theme=light|dark&config=1&expanded=1&unconfigured=1`）。

> 说明：macOS 上 `osascript` 作为独立进程运行浮窗，Dock 与 Cmd+Tab 中不会出现它的图标；其生命周期由插件 Worker 管理，插件停用或 Orca 退出时自动结束。

### 服务端部署（`server/wb2api_usage_server.py`）

仓库内置了一个**零第三方依赖**的 Python 3.6+ 只读接口脚本，只读取 `wb2api` 的 `data/state.json`、`auths/*.json`（仅昵称/区域）和 `config.json`（仅保活开关），**绝不读取或返回任何账号 Token/Cookie**。

```bash
# 1. 生成强随机只读 Token
export WB2API_USAGE_TOKEN="wbu_$(openssl rand -hex 24)"
export WB2API_DATA_DIR="/var/lib/workbuddy2api-panel"
export WB2API_SOURCE_NAME="your-server.example.com"
export LISTEN_HOST="127.0.0.1"
export LISTEN_PORT="8086"

# 2. 启动只读接口（建议配合 systemd 与 Caddy/Nginx HTTPS 反代）
python3 server/wb2api_usage_server.py
```

Caddy 反代示例：

```caddy
handle /wb2api-usage {
    reverse_proxy 127.0.0.1:8086
}
```

#### 自定义接口 JSON 契约

如果你自己实现后端，只要 `GET <endpointUrl>`（校验 `Authorization: Bearer <token>`）返回如下结构（支持 `snake_case` 或 `camelCase`）即可兼容：

```json
{
  "ok": true,
  "fetched_at": 1797617053936,
  "source": "your-server.example.com",
  "summary": {
    "total_accounts": 1,
    "healthy_accounts": 1,
    "remaining": 4138,
    "total": 4900,
    "used": 762,
    "remaining_percent": 84.4,
    "used_percent": 15.6
  },
  "accounts": [
    {
      "id": "acc00001",
      "name": "Account1",
      "domain": "cn",
      "status": "healthy",
      "enabled": true,
      "remaining": 4138,
      "total": 4900,
      "used": 762,
      "remaining_percent": 84.4,
      "used_percent": 15.6,
      "reset_text": "5天 21小时后过期 838 积分",
      "checkin_today": true,
      "keepalive_enabled": true,
      "last_error": null
    }
  ]
}
```

账号健康判定规则：账号级 `until` 或模型级 `model_cooldowns` / `rate_limited_models` 中任一冷却时间仍在未来时，该账号的 `status` 为 `cooldown`（`last_error` 说明剩余时间与冷却模型），**不计入 `healthy_accounts`**。插件在接口返回账号状态时会按账号状态本地重算健康数，冷却账号不会出现在「号池健康」的正常计数里。

### 从源码运行测试与校验

```bash
# 校验插件清单与运行单元测试
orca plugin validate . --json
orca plugin test . --json
```

Windows 浮窗可随时使用 Windows 自带的 .NET Framework 4 编译器从 `popup/Wb2ApiPopup.cs` 重新编译：

```powershell
powershell -ExecutionPolicy Bypass -File .\popup\build.ps1
```

macOS 浮窗没有构建步骤，`popup/macos/wb2api-popup.jxa` 与 `popup/macos/popup.html` 直接由系统 `osascript` 加载；本地预览界面：

```bash
open -a Safari "file://$PWD/popup/macos/popup.html?theme=dark&config=1&expanded=1"
```

---

## English

### Features

- **Native Status Bar Indicator**: Sits on the left side of Orca's status bar right beside the built-in Usage meters, using Orca's native neutral text tone (automatically switches to warning/danger on low quota or account errors).
- **Smooth Native Floating Popover (No Right-Sidebar Clutter)**:
  - **Windows**: frameless, rounded, drop-shadowed WPF popover that stays pre-warmed in the background for instant open and GPU-cached 60–120fps fade + slide animations;
  - **macOS**: a native borderless `NSWindow` (created by the stock `/usr/bin/osascript` JXA host, no Xcode, no compiler, no third-party dependencies) hosting a `WKWebView` card — also pre-warmed for instant open;
  - Pinned cleanly to the bottom-left edge of the active Orca window (right above its 24px status bar, 8px from the left edge), auto-dismissing on blur, `Esc`, or clicking the status bar item again;
  - Live 1-second countdown to the next scheduled refresh in the header;
  - For multiple accounts, the home view shows pool totals and only accounts spending credits within the active window (30 minutes by default). Expand the pool to see every account.
  - Click any account row to expand details (remaining/total credits, used credits, nearest expiry countdown, daily check-in, token keepalive);
  - One-click toggle between **Remaining %** and **Used %**, plus inline Endpoint URL & Token settings.
- **Synced with Orca's Built-in Refresh Button**: Passively watches Orca's local usage reading file (`<Orca user data dir>/orca-usage-readings.json`) so clicking Orca's built-in `↻` refresh button automatically refreshes `WB2API` too.
- **Security First**: Stores your read-only Bearer token encrypted via Orca's `secrets:own` capability (Windows Credential Manager on Windows, Keychain on macOS — never in plain-text config). Worker-to-popover IPC binds strictly to `127.0.0.1` with a per-session random `X-Nonce`.

### Requirements

- **Orca Desktop** `>= 1.4.300`
- **Windows 10 / 11** or **macOS 11 (Big Sur) or later**
  - The Windows popover is `popup/wb2api-popup.exe` (WPF);
  - The macOS popover is `popup/macos/wb2api-popup.jxa` + `popup.html`, executed by the stock `/usr/bin/osascript`;
  - Status bar polling and quota fetching run in Orca's Node.js worker on every platform.
- A read-only quota HTTP endpoint returning JSON (a zero-dependency Python 3.6+ server is included in `server/wb2api_usage_server.py`)

### Installation

#### Option 1: Install directly from GitHub via Orca CLI (Recommended)

```bash
# 1. Inspect permissions and get the approval fingerprint
orca plugin install Aniubis/orca-wb2api-usage --json

# 2. Approve and install using the fingerprint printed above
orca plugin install Aniubis/orca-wb2api-usage --approve <fingerprint> --json
```

#### Option 2: Install from a GitHub Release zip

1. Download `orca-wb2api-usage-v1.1.0.zip` from [Releases](https://github.com/Aniubis/orca-wb2api-usage/releases) and extract it (e.g. `C:\plugins\orca-wb2api-usage` on Windows, `~/plugins/orca-wb2api-usage` on macOS — the folder must contain `orca-plugin.json` directly).
2. Install via Orca CLI:

```bash
# Windows PowerShell
orca plugin install "C:\plugins\orca-wb2api-usage" --json
orca plugin install "C:\plugins\orca-wb2api-usage" --approve <fingerprint> --json

# macOS terminal
orca plugin install "$HOME/plugins/orca-wb2api-usage" --json
orca plugin install "$HOME/plugins/orca-wb2api-usage" --approve <fingerprint> --json
```

#### macOS: one-step install from a local checkout

If this project is already on your Mac (`git clone`, AirDrop or `scp`), run:

```bash
bash scripts/install-macos.sh
```

The script runs `orca plugin validate`, `orca plugin test` and `orca plugin install`, then re-runs install with `--approve` when the output carries an approval fingerprint. If `orca` is not on your PATH: `ORCA_BIN=/path/to/orca bash scripts/install-macos.sh`.

### Configuration

1. Click **`WB2API 未配置`** in Orca's bottom-left status bar.
2. Enter your **Quota Endpoint URL** (e.g. `https://your-server.example.com/wb2api-usage`) and **Read-only Bearer Token**.
3. Click **Save & Refresh** (`保存并刷新`). On Windows, the "follow Orca" theme samples Orca's status bar brightness and falls back to the Windows theme; on macOS it follows the system light/dark appearance. **Orca Settings → Plugins → WB2API 使用量** also offers Light, Dark and System overrides, refresh interval, display mode and warning threshold.

### How the macOS popover works

The macOS card is intentionally build-free — no Xcode, no compiler, no binaries:

- **Host**: `popup/macos/wb2api-popup.jxa` is spawned by the worker via `/usr/bin/osascript -l JavaScript <script> --html <popup.html> --api http://127.0.0.1:<port> --nonce <nonce> --theme <mode> --resident [--hidden]` and stays resident.
- **Window**: a borderless `NSWindow` at `NSFloatingWindowLevel` that joins all Spaces and full-screen spaces; its content view is clipped to a 14px rounded layer and gets the native window shadow. The page reports its measured size and the window resizes bottom-anchored.
- **Anchoring**: `CGWindowListCopyWindowInfo` finds Orca's main window and pins the card to its bottom-left corner above the 24px status bar — no Accessibility or Screen Recording permission needed. Falls back to the primary screen when Orca is not found.
- **Show / hide**: the worker queues a `toggle` event, the host picks it up on its 150ms poll and shows/hides with a fade; the card also hides when the window loses key status (click outside) or when the page reports `Esc` (`POST /popup-request-hide`). The anchor is recomputed on every show, so multi-monitor setups work.
- **Theme**: `light` / `dark` set the window's `NSAppearance`; the page follows it via `prefers-color-scheme`. `orca` / `auto` inherit the system appearance.
- **Local bridge**: the worker still binds `127.0.0.1` on a random port and every endpoint requires `X-Nonce` (SSE passes `?nonce=`). macOS uses `GET /popup-poll` (events/size/theme), `POST /popup-size` and `POST /popup-request-hide`, alongside the existing `/state`, `/events`, `/refresh`, `/toggle-mode`, `/save-config` and `/clear-token`.
- **Troubleshooting**: if no popover appears, make sure the plugin is enabled and run `orca plugin logs wb2api-usage` to see the host's `popup:` log lines. You can also preview the UI directly in a browser by opening `popup/macos/popup.html` (demo data; supports `?theme=light|dark&config=1&expanded=1&unconfigured=1`).

> Note: on macOS the popover runs in an `osascript` helper process, so it shows no Dock icon and does not appear in Cmd+Tab. The plugin worker owns its lifetime; it exits when the plugin is disabled or Orca quits.

### Server Setup (`server/wb2api_usage_server.py`)

The included zero-dependency Python 3.6+ script reads only non-secret quota metadata from `wb2api` (`data/state.json`, display name/realm in `auths/*.json`, and `keepalive_enabled` in `config.json`). It **never** exposes `accessToken`, `refreshToken`, cookies, or passwords, and enforces constant-time Bearer token verification with per-IP rate limiting.

```bash
export WB2API_USAGE_TOKEN="wbu_$(openssl rand -hex 24)"
export WB2API_DATA_DIR="/var/lib/workbuddy2api-panel"
export WB2API_SOURCE_NAME="your-server.example.com"
export LISTEN_HOST="127.0.0.1"
export LISTEN_PORT="8086"

python3 server/wb2api_usage_server.py
```

Put it behind HTTPS (Caddy / Nginx) and point the plugin to `https://your-server.example.com/wb2api-usage`.

### Running Tests & Validation

```bash
orca plugin validate . --json
orca plugin test . --json
```

You can inspect and rebuild `popup/wb2api-popup.exe` from `popup/Wb2ApiPopup.cs` using Windows' built-in .NET Framework 4 compiler (`csc.exe`):

```powershell
powershell -ExecutionPolicy Bypass -File .\popup\build.ps1
```

The macOS popover needs no build step; `popup/macos/wb2api-popup.jxa` and `popup/macos/popup.html` load straight from the stock `osascript`. Preview the UI locally:

```bash
open -a Safari "file://$PWD/popup/macos/popup.html?theme=dark&config=1&expanded=1"
```

### License

[MIT](./LICENSE)
