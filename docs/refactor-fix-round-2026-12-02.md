# PicHarbor 桌面重构修复轮说明（2026-12-02）

分支：`refactor/appservices-stage1`（基于 `cdf010d`）

---

## 一、Google 登录双路线（可切换实测）

### 原因
`CdpChromiumBrowserTokenCapturer` 启动宿主 Chromium 后立即建立持久 CDP WebSocket 会话并每秒轮询 `Storage.getCookies` / `Network.getAllCookies`，Google 登录页检测到活动调试会话后在输入邮箱点下一步时直接拦截（「此浏览器或应用可能不安全」）。

### 改法
两条路线保持完全解耦，后续确认保留方案后可直接删除另一条：

1. **路线 A（跨平台：`browser` — 宿主浏览器）**
   - `CdpChromiumBrowserTokenCapturer` 登录期间**不再建立 CDP WebSocket 会话**。
   - 改为通过无代理本地 `HttpClient` 轮询 DevTools HTTP 接口 `http://127.0.0.1:<port>/json/list` 仅观察页面 URL 变化。
   - 若 URL 直接携带 `oauth_token=` 直接提取；若检测到登录流完成后回到完成页（`/EmbeddedSetup`、`/o/oauth2/programmatic_auth`、`#close`、`myaccount.google.com` 等），仅建立一次短暂的一次性 WebSocket 读取 Cookie 后立即关闭。
   - 若 URL 出现 `deniedsigninrejected` / `/signin/rejected`，立即返回稳定错误码 `BROWSER_LOGIN_BLOCKED_BY_GOOGLE`。
   - 保留 `--app` 窗口、临时 Profile 自动清理、代理参数（`BuildWebView2ProxyArguments`）与手动粘贴兜底。

2. **路线 B（仅 Windows：`webview2` — 内嵌窗口）**
   - 新增独立 Windows 宿主项目 `src/PicHarbor.WebView2LoginHost`（`net10.0-windows` + `Microsoft.Web.WebView2`），不加入 `PicHarbor.CrossPlatform.slnf`，不影响 Linux/macOS 构建。
   - 完整复用 WPF `GoogleLoginWindow` 逻辑：启动独立 WebView2 窗口打开 `https://accounts.google.com/EmbeddedSetup`，清除 UA 中的 `WebView2/...` 字样，透传 `BuildWebView2ProxyArguments` 代理参数，靠 Cookie / 导航事件捕获 `oauth_token` 并通过临时文件回传。
   - 服务端由 `WindowsWebView2TokenCapturer` 启动管理；Windows 下 `dotnet build` 与 `scripts/publish-server.ps1` 自动产出至 `webview2-host/`。

3. **持久化与失败兜底**
   - `ServerPreferences.GooglePhotosLoginMethod` 持久化用户选择的路线（`"browser"` / `"webview2"`）。
   - `GET /api/google-photos/auth/status` 返回 `availableLoginMethods`（Windows 为 `["browser", "webview2"]`，非 Windows 仅 `["browser"]`）和 `preferredLoginMethod`。
   - 登录失败（含被 Google 拦截、WebView2 不可用、超时）时界面显示本地化错误并自动展开手动粘贴 `oauth_token` 兜底区域。

### Yuto 实测切换与验证步骤
1. 打开 Web 界面 → **云同步** → **Google 相册**。
2. 在「Google 账号」卡片中可见 **登录方式** 下拉框（Windows 可选「宿主浏览器」/「内嵌窗口 (WebView2)」，macOS/Linux 仅走宿主浏览器）。
3. **测试路线 A**：选择「宿主浏览器」→ 点击「打开 Google 登录窗口」→ 输入邮箱与密码完成登录，确认不再触发「此浏览器或应用可能不安全」，登录成功后自动关闭窗口并显示邮箱。
4. **测试路线 B（Windows）**：退出账号 → 切换登录方式为「内嵌窗口 (WebView2)」→ 刷新页面确认选择已持久化 → 点击「打开 Google 登录窗口」→ 在弹出的 WebView2 窗口中完成登录。
5. **测试失败兜底**：如触发拦截或关闭窗口，确认页面明确展示错误原因并自动展开「手动粘贴凭据」兜底入口。

---

## 二、Vault 锁定导致归档不可访问状态

### 原因
WPF 应用锁（Vault）通过 `AclEngine` 收回用户 ACE 后，.NET 的 `File.Exists` 会吞掉 `UnauthorizedAccessException` 并静默返回 `false`，导致注册表误判 `hasArchive=false`（空白目录）、`OpenReadOnly` 抛出 `FileNotFoundException`（`DATABASE_NOT_FOUND`）、图库静默回退到本地缓存并以离线呈现。

### 改法
- `TransferJournal.ProbeArchiveAccess` 主动探测目录与数据库读取权限，显式区分 `Accessible` / `Inaccessible` / `NotFound`，不再吞掉权限拒绝。
- `TransferJournal.OpenReadOnly` 遇到权限拒绝时抛出 `UnauthorizedAccessException`，不再伪装成 `FileNotFoundException`。
- `LibraryRoot` 与 `/api/settings`、`/api/libraries` 新增 `isInaccessible` 与 `accessState`（`accessible` / `inaccessible` / `empty`）。
- 工具接口、统计接口、媒体接口及无缓存时的图库接口对不可访问归档统一返回 HTTP `403` 与稳定错误码 `ARCHIVE_INACCESSIBLE`。
- 图库若命中本地缓存兜底，响应显式携带 `archiveInaccessible: true` / `fromCachedCatalog: true`，前端顶部展示醒目横幅提示数据可能过期并指引在 WPF 中解锁；设置页存储根目录列表显示「无权访问（已被锁定）」徽章与解锁指引。

### 是否在 Server 内提供 Vault 解锁入口的评估建议
**建议本轮仅做检测与指引，不在 Server 内开放 Vault 解锁接口。**
原因：Vault 是 Windows 独占的 `LocalSystem` 命名管道服务，解锁会直接修改 NTFS ACL 赋予当前交互用户 SID 权限，并涉及 TOTP 与 `SessionLockWatcher` 联动；若暴露在 HTTP Server 中（尤其开启局域网/公网绑定时），会引入远程爆破 Windows 目录 ACL 解锁的攻击面。后续如确需在本地桌面模式支持，应在严格限制 loopback + 复用 Vault 既有密码/TOTP 校验与限流机制的前提下单独评审落地。

---

## 三、SafePathGuard 链接解析 `UnauthorizedAccessException`

### 原因
`SafePathGuard.ValidateSymlinkContainment` 对无权访问的子目录（如真实归档中的 `M2012K11AC`）调用 `Directory.ResolveLinkTarget` 时未捕获 `UnauthorizedAccessException` / `IOException`，导致媒体请求反复抛 500 未处理异常。

### 改法
- `SafePathGuard.TryResolveInsideRoot` 新增带 `SafePathFailureReason` 和 `ILogger?` 的重载，捕获 `UnauthorizedAccessException` 与 `IOException`，记录 Warning 日志并严格拒绝路径（不放松任何越界/符号链接校验）。
- 权限拒绝返回 `SafePathFailureReason.AccessDenied`，媒体与文件接口据此返回稳定 `403 ARCHIVE_INACCESSIBLE`；其他越界路径保持 `400 PATH_TRAVERSAL_REJECTED`。
- 归档在 WPF 解锁后，用户恢复目录读取权限，`ResolveLinkTarget` 正常返回，媒体可直接访问。

---

## 四、原生媒体依赖与 Python 运行时自动获取和打包

### 原因
打包脚本仅在仓库根 `native/<rid>/` 已存在时才拷贝，无自动拉取流程；macOS/Linux 打包未调用 `tools/fetch_python_runtime.py`，且 `StandalonePythonRuntimeProvider` 在收到 `PythonDirectory` 参数时未回退检查 `<AppBaseDir>/runtimes/<rid>/`，导致 Google 同步报 `PYTHON_RUNTIME_MISSING`。

### 改法
- 新增 `native-deps.manifest.json` 与 `tools/fetch_native_deps.py`：固定版本 + SHA-256 校验，按 RID（`win-x64` / `linux-x64` / `osx-arm64` / `osx-x64`）自动拉取 `libheif 1.19.7` + `libde265` + 全部运行依赖（源自 `pillow-heif 0.22.0` 预编译 wheel）以及静态 `ffmpeg`（源自 `shaka-project/static-ffmpeg-binaries n8.1.2-2`），带本地缓存标记，获取或校验失败明确非零退出。
- `LibHeifNativeDecoder.PreloadBundledDependencies` 在 Windows 上按依赖顺序预加载同目录全部 MinGW / 编解码运行时 DLL，确保干净 Windows 机器零安装即可解码 HEIC。
- `PicHarbor.Server.csproj` 新增 `ProvisionAndCopyNativeDeps` 构建目标：`dotnet build` 自动缓存获取当前 RID 原生库并拷贝至输出目录 `native/<rid>/`，源码运行即用。
- 更新 `scripts/publish-server.ps1`、`scripts/package-macos-app.sh`、`scripts/package-linux-tarball.sh`：打包强制预取并校验原生依赖；macOS/Linux 自动预取对应 RID Python 运行时并随包分发至 `runtimes/<rid>/`；Windows 自动发布 `webview2-host/`。
- 修复 `StandalonePythonRuntimeProvider.ResolveRidDirectory`：优先检查显式目录与环境变量中的可执行文件，缺失时自动回退至 `<AppBaseDir>/runtimes/<rid>/`。
- `/api/settings` 暴露 `capabilities: { libheif, ffmpeg }`，缩略图/查看器在解码失败且对应解码库缺失时明确显示「缺少 libheif 解码库」/「缺少 ffmpeg」提示，不再静默占位。
- 同步更新 `THIRD_PARTY_NOTICES.md`。

---

## 五、Web UI 问题修复（1–12）与 i18n

1. **图库卡片密度与行高一致**：将 `SweetAlbum` 参数调整为 `targetRowHeight: 152`、`gap: 4`、`lastRowMaxRatio: 1.05`，1440px 宽每行约 6 张卡片，单张日期分组不再拉成巨高行。
2. **卡片悬停/长按播放 Live**：将实况预览触发范围从微小的 `LIVE` 徽章扩展至整张 `.sp-tile` 卡片，悬停不重复重启、移出即停，触屏支持长按预览。
3. **查看器返回保持精确滚动位置**：`lightbox.js` 胶片条滚动改用容器内 `strip.scrollTo`（替代可能联动外层滚动的 `scrollIntoView`）；`gallery-view.js` 打开查看器前锁定 `savedGridScroll`，关闭后在 `requestAnimationFrame` 中精确还原。
4. **计数文案与口径统一**：隐藏 `SweetAlbum` 内置的「200 张照片」（首批加载数）标题栏，由工具栏 `#galSummary` 按真实 `totalCount` 与当前媒体分类显示「张照片 / 个视频 / 张截图 / 项」；备份概况单位改为「项」，记录页同时展示「逻辑媒体项（与概况一致）」与「总文件数（含实况视频与附属文件）」并将截图归入照片统计。
5. **查看器属性面板长文件名排版**：`.lb-props` 展宽至 `310px`，`.kv-table` 启用 `table-layout: fixed`，标签列固定 `84px` 且 `white-space: nowrap`，值列 `word-break: break-all; overflow-wrap: anywhere`。
6. **任务中心浮层白底白字**：在 `:root` 补齐 Rounds 3–4 CSS 引用的缺失变量 `--accent`、`--accent-soft`、`--card-bg`、`--text-1`、`--radius`。
7. **登录页本地化与密码显隐切换**：登录/首次设置卡片顶部加入语言切换（简/EN/繁），错误文案随语言切换实时重译；登录页、首次设置页及设置→安全页全部密码框新增显隐切换按钮。
8. **设置页下拉对齐、孤立「—」与跨平台路径示例**：`.form-row` 改为左对齐（标签固定 `150px` 紧邻控件）；同步预估未就绪时隐藏占位行不再显示孤立「—」；添加根目录路径示例按服务端 `platform` 动态区分 Windows / macOS / Linux。
9. **云同步页代理同步与按钮禁用状态**：设置页代理输入框变更即持久化并同步到 `shellStore`，未登录时同步页不再误显「直连」；iPhone 同步页探测连接状态，未连接设备时禁用「开始同步」；归档不可访问时同样禁用同步按钮。
10. **时间轴裁切、列表设备列与待传空状态居中**：调整 `.sp-timeline` 右边距与 `.sp-scroller` 右内边距防止年份被滚动条/右边缘裁切；列表接口在 EXIF 相机为空时回退推断非日期顶层设备目录名填充「设备」列；`.gal-status` 改为 Flex 水平垂直居中。
11. **Live 白边、视频加载慢、备份页留白与主题图标**：`.lb-video.is-live-overlay` 设为透明背景 + `object-fit: cover` 消除上下白边；`VideoTranscodeService` 对已是 H.264 的 `.mov` 走零转码直出，查看器视频增加 `preload="metadata"`；备份概况页补充归档摘要卡片减少无设备时的大片留白；顶栏 `#themeToggleBtn` 图标放大至 `17px`。
12. **同步预估项数与图库口径一致**：`/api/google-photos/estimate` 同步返回折叠实况配对后的 `itemCount` 与物理文件数 `totalFiles`，两者不同时显示「预计同步：X 项（共 Y 个文件）· 大小」。

所有新增字符串已补齐 `zh-CN` / `en-US` / `zh-HK` 三语并经 `tools/sync_web_locales.py` 同步，WPF XAML 与 `StringResources` 零改动。
