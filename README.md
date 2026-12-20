# Orca WB2API Usage (`orca-wb2api-usage`)

<p align="center">
  <a href="#中文说明">中文说明</a> · <a href="#english">English</a>
</p>

An [Orca](https://www.onorca.dev) desktop plugin that displays your self-hosted **WorkBuddy2API (`wb2api`)** account pool quota in Orca's bottom-left status bar and opens a smooth, native floating Usage popover on click.

一个用于 [Orca](https://www.onorca.dev) 桌面端的插件：在底部状态栏左侧常驻显示自建 **WorkBuddy2API (`wb2api`)** 号池额度，点击即可在左下角弹出仿原生「使用量」风格的丝滑浮窗卡片（不占用右侧边栏）。

---

## 中文说明

### 功能特性

- **状态栏常驻**：固定显示在 Orca 底部状态栏左侧（紧邻内置使用量条），采用与原生状态栏一致的中性字色；低额度或账号异常时自动切换告警/危险色标。
- **点击弹出原生浮窗（不占右侧边栏）**：
  - 使用 Windows 原生 WPF 无边框圆角阴影浮窗，常驻预热实现毫秒级弹出与 60–120fps 淡入上滑动画；
  - 固定锚定在 Orca 窗口左下角状态栏正上方，点击外部、按 `Esc` 或再次点击状态栏自动收起；
  - 顶部实时每秒倒计时显示距离下次自动刷新的剩余时间；
  - 支持点击账号行展开详情（剩余/总积分、已用积分、最近过期倒计时、今日签到、Token 保活状态）；
  - 支持一键切换 **剩余 % / 已用 %**，以及在浮窗内直接修改接口地址与只读 Token。
- **联动内置刷新键**：被动监听 Orca 的用量刷新动作，点击内置状态栏 `↻` 刷新按钮时会自动同步刷新 `WB2API` 额度。
- **安全加密存储**：只读访问 Token 通过 Orca `secrets:own` 加密保存在 Windows 凭据管理器中，不写入明文配置文件；本地 Worker 与浮窗之间仅通过 `127.0.0.1` 随机端口与一次性随机 Nonce 通信。

### 环境要求

- **Orca Desktop** `>= 1.4.300`
- **Windows 10 / 11**（状态栏同步支持跨平台；点击浮窗目前使用 Windows 原生 WPF）
- 自建的只读额度 JSON 接口（仓库 `server/wb2api_usage_server.py` 提供了零依赖 Python 服务端实现）

### 安装方式

#### 方式一：通过 Orca CLI 从 GitHub 直接安装（推荐）

```powershell
# 1. 先查看插件权限并获取审批指纹
orca plugin install Aniubis/orca-wb2api-usage --json

# 2. 确认权限无误后，使用上一步返回的 fingerprint 完成授权安装
orca plugin install Aniubis/orca-wb2api-usage --approve <fingerprint> --json
```

#### 方式二：从 GitHub Releases 下载离线包安装

1. 前往 [Releases](https://github.com/Aniubis/orca-wb2api-usage/releases) 下载 `orca-wb2api-usage-v1.0.0.zip` 并解压到本地目录（例如 `C:\plugins\orca-wb2api-usage`）。
2. 运行安装命令：

```powershell
orca plugin install "C:\plugins\orca-wb2api-usage" --json
orca plugin install "C:\plugins\orca-wb2api-usage" --approve <fingerprint> --json
```

### 配置使用

1. 安装后，Orca 底部状态栏左侧会出现 **`WB2API 未配置`**。
2. 点击它弹出浮窗，在底部的配置表单中填写：
   - **额度接口地址**：例如 `https://your-server.example.com/wb2api-usage`
   - **只读访问 Token**：你在服务端配置的 `WB2API_USAGE_TOKEN`
3. 点击 **「保存并刷新」** 即可生效。浮窗默认在每次打开时根据 Orca 状态栏底色切换深浅配色，无法识别时跟随 Windows。你也可以在 Orca「设置 → 插件 → WB2API 使用量」中手动选择浅色、深色或跟随系统，并调整刷新间隔、百分比模式与低额度阈值。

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

### 从源码自行构建浮窗与运行测试

仓库中的 `popup/wb2api-popup.exe` 可随时使用 Windows 自带的 .NET Framework 4 编译器从 `popup/Wb2ApiPopup.cs` 重新编译：

```powershell
# 重新编译浮窗程序
powershell -ExecutionPolicy Bypass -File .\popup\build.ps1

# 校验插件清单与运行单元测试
orca plugin validate . --json
orca plugin test . --json
```

---

## English

### Features

- **Native Status Bar Indicator**: Sits on the left side of Orca's status bar right beside the built-in Usage meters, using Orca's native neutral text tone (automatically switches to warning/danger on low quota or account errors).
- **Smooth Native Floating Popover (No Right-Sidebar Clutter)**:
  - Frameless, rounded, drop-shadowed Windows WPF popover that stays pre-warmed in the background for instant (<16ms) open and GPU-cached 60–120fps fade + slide animations;
  - Pinned cleanly to the bottom-left edge of the active Orca window (above the status bar), auto-dismissing on blur, `Esc`, or clicking the status bar item again;
  - Live 1-second countdown to the next scheduled refresh in the header;
  - Click any account row to expand details (remaining/total credits, used credits, nearest expiry countdown, daily check-in, token keepalive);
  - One-click toggle between **Remaining %** and **Used %**, plus inline Endpoint URL & Token settings.
- **Synced with Orca's Built-in Refresh Button**: Passively watches Orca's local usage reading file so clicking Orca's built-in `↻` refresh button automatically refreshes `WB2API` too.
- **Security First**: Stores your read-only Bearer token encrypted in the Windows Credential Manager via Orca's `secrets:own` capability (never in plain-text config). Worker-to-popover IPC binds strictly to `127.0.0.1` with a per-session random `X-Nonce`.

### Requirements

- **Orca Desktop** `>= 1.4.300`
- **Windows 10 / 11** (for the native WPF floating popover; status bar polling itself runs in Node.js)
- A read-only quota HTTP endpoint returning JSON (a zero-dependency Python 3.6+ server is included in `server/wb2api_usage_server.py`)

### Installation

#### Option 1: Install directly from GitHub via Orca CLI (Recommended)

```powershell
# 1. Inspect permissions and get the approval fingerprint
orca plugin install Aniubis/orca-wb2api-usage --json

# 2. Approve and install using the fingerprint printed above
orca plugin install Aniubis/orca-wb2api-usage --approve <fingerprint> --json
```

#### Option 2: Install from a GitHub Release zip

1. Download `orca-wb2api-usage-v1.0.0.zip` from [Releases](https://github.com/Aniubis/orca-wb2api-usage/releases) and extract it (e.g. to `C:\plugins\orca-wb2api-usage`).
2. Install via Orca CLI:

```powershell
orca plugin install "C:\plugins\orca-wb2api-usage" --json
orca plugin install "C:\plugins\orca-wb2api-usage" --approve <fingerprint> --json
```

### Configuration

1. Click **`WB2API 未配置`** in Orca's bottom-left status bar.
2. Enter your **Quota Endpoint URL** (e.g. `https://your-server.example.com/wb2api-usage`) and **Read-only Bearer Token**.
3. Click **Save & Refresh** (`保存并刷新`). The popover checks Orca's status bar brightness each time it opens and falls back to the Windows theme if detection fails. **Orca Settings → Plugins → WB2API 使用量** also offers Light, Dark and System overrides, refresh interval, display mode and warning threshold.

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

### Building from Source & Testing

You can inspect and rebuild `popup/wb2api-popup.exe` from `popup/Wb2ApiPopup.cs` using Windows' built-in .NET Framework 4 compiler (`csc.exe`):

```powershell
# Rebuild the floating popover binary
powershell -ExecutionPolicy Bypass -File .\popup\build.ps1

# Validate manifest & run unit tests
orca plugin validate . --json
orca plugin test . --json
```

### License

[MIT](./LICENSE)
