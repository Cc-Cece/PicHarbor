# PicHarbor.Server 部署指南（真单文件与多架构 Docker）

`PicHarbor.Server` 是跨平台（.NET 10）的**真单文件自包含**服务端程序，内置 Web 前端、图库/缩略图/转码、iPhone USB / Android FTP / 无线接收 / 检查目录导入、Google 相册同步及任务中心。

---

## 1. 真单文件形态与交付矩阵

只需复制**一个可执行文件**即可运行，无需预先安装 .NET 运行时或额外目录：

| 平台 | Server 单文件 | CLI 单文件 | GUI 单文件 |
| :--- | :--- | :--- | :--- |
| Windows x64 (`win-x64`) | `PicHarbor.Server-win-x64.exe` | `picharbor-win-x64.exe` | `PicHarbor.Gui.exe` |
| Linux x64 (`linux-x64`) | `PicHarbor.Server-linux-x64` | `picharbor-linux-x64` | — |
| Linux ARM64 (`linux-arm64`) | `PicHarbor.Server-linux-arm64` | `picharbor-linux-arm64` | — |
| macOS Intel (`osx-x64`) | `PicHarbor.Server-osx-x64` | `picharbor-osx-x64` | — |
| macOS Apple Silicon (`osx-arm64`) | `PicHarbor.Server-osx-arm64` | `picharbor-osx-arm64` | — |
| Docker 多架构镜像 | `linux/amd64` + `linux/arm64` | — | — |

### 首次运行自动释放组件
单文件内置了全部随行组件（完整版 `libheif` / `libde265` / `ffmpeg`、macOS/Linux 独立 Python 运行时、Windows WebView2 登录宿主与 `PicHarbor.Vault` 服务程序、以及三端无头登录小工具）：
- 首次启动自动按 SHA-256 标记释放到 `<DataDir>/runtime-cache/`；后续启动校验一致直接复用，零重复解压开销。
- 若可执行文件旁存在同名目录（如 `native/`、`webview2-host/`、`login-helper/`），优先使用旁置目录作为本地调试回退。
- Windows 启用应用锁时，若宿主机已有 `PicHarborVault` 服务运行则直接复用；否则按需释放内置 `PicHarbor.Vault.exe` 并经 UAC 提权注册为 Windows 服务。

---

## 2. iPhone USB 连接前置（`usbmuxd`）

iPhone USB 备份与无感设备码继承依赖宿主机的 Apple USB 通信服务（`usbmuxd`）：
- **Windows**：安装 Apple Devices / iTunes（确保 `Apple Mobile Device Service` 运行）。
- **macOS**：系统自带 `usbmuxd`，无需额外安装。
- **Linux**：安装并启动 `usbmuxd`（Debian/Ubuntu：`sudo apt install usbmuxd libimobiledevice6 && sudo systemctl enable --now usbmuxd`）。

---

## 3. 启动模式、命令行参数与开机自启

打包程序默认以**静默模式**运行（不占用终端，日志写入 `<DataDir>/picharbor-server.log`，PID 写入 `<DataDir>/picharbor-server.pid`）。有头桌面环境在服务就绪后自动打开默认浏览器；Docker 容器默认前台标准模式且不打开浏览器。

### 常用启动参数
| 参数 | 说明 |
| :--- | :--- |
| `--silent` / `--console` | 静默后台模式（默认）/ 前台控制台模式（Docker 默认） |
| `--browser` / `--no-browser` | 强制打开或禁止自动打开浏览器（也支持环境变量 `PICHARBOR_NO_BROWSER=1`） |
| `--port <端口号>` | 仅本次覆盖监听端口（默认 `5080`，不写回设置） |
| `--bind <local\|server>` | 仅本次覆盖监听模式（`local` 绑定 `127.0.0.1`；`server` 绑定 `0.0.0.0`，须配置密码哈希） |
| `--data-dir <目录>` | 仅本次覆盖数据目录（配置、日志、PID 与单文件释放缓存） |
| `--status` | 查看当前运行状态、PID 与监听地址 |
| `--stop` | 停止正在运行的后台实例 |
| `--portable` | 强制就地运行，不走安装副本与静默更新检查 |
| `--hash-password` | 生成 PBKDF2-SHA256 密码哈希并退出 |

### 安装副本式开机自启
在 Web「设置 → 服务器」中开启开机自启后：
- 程序复制到平台应用目录（Windows `%LOCALAPPDATA%\PicHarbor\app\`、macOS `~/Library/Application Support/PicHarbor/app/`、Linux `~/.local/share/picharbor/app/`）并注册自启（固定 `--silent --no-browser --autostart`）。
- 后续运行更高版本原程序时，自动停止旧副本、保留 `.bak` 备份、覆盖并静默启动新副本；关闭自启保留副本；「设置 → 服务器」提供一键恢复上一版本（`.bak`）及 Linux `systemd` 单元模板。
- Windows 静默模式自带系统托盘图标（右键菜单：「打开 PicHarbor」「退出」）；重复启动时有头环境弹出操作询问窗。

---

## 4. 首次密码配置

- **本机模式（`local`，`127.0.0.1`）**：首次打开管理页直接通过网页完成一次性密码初始化（≥8 位）。
- **服务器模式（`server`，`0.0.0.0`）**：必须通过环境变量 `PicHarbor__PasswordHash` 预置 PBKDF2-SHA256 哈希：
  ```bash
  printf '%s\n' 'your-strong-password' | ./PicHarbor.Server --hash-password
  ```

---

## 5. 多架构 Docker 构建与部署（`amd64` + `arm64`）

仓库根目录 `Dockerfile` 已支持 `TARGETARCH` 多架构构建（`linux/amd64` 与 `linux/arm64`）：

```bash
# 使用 buildx 构建并推送 amd64 + arm64 多架构镜像
docker buildx create --use --name picharbor-builder || true
docker buildx build \
  --platform linux/amd64,linux/arm64 \
  --build-arg FETCH_PYTHON_RUNTIME=true \
  -t ghcr.io/<your-org>/picharbor-server:latest \
  --push .
```

运行示例：
```bash
docker run -d \
  --name picharbor-server \
  -p 5080:5080 \
  -e PicHarbor__BindMode=server \
  -e PicHarbor__PasswordHash='pbkdf2-sha256$...' \
  -v /path/to/archive:/data/archive \
  -v /path/to/config:/data/config \
  -v /path/to/cache:/data/cache \
  ghcr.io/<your-org>/picharbor-server:latest
```

---

## 6. 本地打包真单文件

```powershell
# 打包全部 5 平台真单文件
pwsh -File scripts/publish-server.ps1

# 仅打包 Windows x64 真单文件
pwsh -File scripts/publish-server.ps1 -Rids @("win-x64")

# 调试模式（保留旁置 native/ 目录）
pwsh -File scripts/publish-server.ps1 -Rids @("win-x64") -DebugSidecar
```
