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

---

## 六、补充调查与修复（Yuto 12:50 实测反馈 + 极狐构建修复）

### 1. WPF 图库缩略图自适应布局调查与对齐
- **WPF 原实现调查**（[PclGalleryWebControl.xaml.cs](file:///src/PicHarbor.Gui/Controls/PclGalleryWebControl.xaml.cs) 与 [gallery.js](file:///src/PicHarbor.Gui/WebAssets/gallery/gallery.js)）：
  - WPF 图库底层使用 `SweetAlbum` 的 **justified 行布局**，参数为 `targetRowHeight: 200`、`gap: 6`（行高固定约 200px，每张缩略图宽度按真实宽高比 `width / height` 自动计算；不足一行的尾行或单张日期组在超过 `1.5×` 行高时保持 200px 定高+自适应宽，不拉满整行）。
  - 此前 Web 端观感完全不对的根因是 `gallery-view.js` 将所有项目硬编码为 `width: 400, height: 300`（全部强行 4:3），导致竖屏照片、截图、宽屏视频与全景图全部变形为等宽大卡片。
- **Web 改法**（`gallery-view.js`）：
  - `SweetAlbum` 参数对齐 WPF（`targetRowHeight: 200`、`gap: 6`）。
  - 按媒体类型提供与 WPF 一致的初始宽高比（截图 `1179×2556`、视频 `1920×1080`、照片 `4032×3024`）。
  - 监听缩略图 `<img>` 加载完成事件（服务端已完成 EXIF 方向校正），读取 `naturalWidth / naturalHeight` 写入内存尺寸缓存 `dimensionCache`，宽高比偏差超过 `0.04` 时防抖触发 `album.setData` 重排并保持滚动位置，实现与 WPF 一致的「定高 + 宽度自适应」效果。

### 2. WPF 查看器自动播放与底部浮动工具栏调查与对齐
- **WPF 原实现调查**（[PclGalleryWebControl.xaml](file:///src/PicHarbor.Gui/Controls/PclGalleryWebControl.xaml) 与 [PclGalleryWebControl.xaml.cs](file:///src/PicHarbor.Gui/Controls/PclGalleryWebControl.xaml.cs)）：
  - **进入即播一次**：进入视频或实况照片时立即自动播放 **1 次**（`loop = false`）；默认**静音**（`previewMuted = true`，持久化至本地配置），静音切换直接放在查看器底部工具栏内（不放设置页），切换后即时生效并跨媒体保持。
  - **两套底部浮动工具栏**（`PlayerChrome`）：
    - 照片/实况模式（`PlayerTools`）：`[静音/取消静音（仅实况显示）]`、`[左旋]` `[右旋]`、`[缩小]` `[百分比]` `[放大]`、`[1:1]` `[适应]`，并支持滚轮缩放与拖拽平移。
    - 视频模式（`PlayerTransport`）：`[播放/暂停]`、`[静音/取消静音]`、`[进度条]`、`[0:00 / 0:00]`；播放结束后在画面中央弹出圆形重播按钮（`PlayerReplay`），实况播完后平滑停回静态原图。
- **Web 改法**（`lightbox.js` 与 `app.css`）：
  - 完整复刻上述自动单次播放、默认静音与 `localStorage` 持久化（`picharbor-preview-muted`）、底部双模式浮动工具栏（复用 WPF 既有 `Player*` 三语键）、中央重播按钮以及滚轮缩放/拖拽平移/键盘快捷键（`Space` 播放暂停或重播实况、`M` 切换静音）。

### 3. 全解决方案 Release 构建修复（`NETSDK1004`）
- **原因**：`PicHarbor.WebView2LoginHost` 未加入 `PicHarbor.sln`，导致解决方案级 `dotnet restore` 未生成其 `obj/project.assets.json`，构建 `PicHarbor.Server` 触发子项目编译时报错 `NETSDK1004`。
- **改法**：
  - 将 `src/PicHarbor.WebView2LoginHost/PicHarbor.WebView2LoginHost.csproj` 加入 `PicHarbor.sln`（保持 `PicHarbor.CrossPlatform.slnf` 不变，Linux/macOS 构建完全不受影响）。
  - `PicHarbor.Server.csproj` 的 `BuildWindowsWebView2LoginHost` 目标在缺少 `obj/project.assets.json` 时自动补执行一次 `Restore`，确保单项目构建与全解决方案构建均可直接通过。

---

## 七、实测反馈轮修复（Yuto 13:26 实测反馈）

### 1. 登录路线定案：删除宿主浏览器路线，统一走内嵌窗口（WebView2）
- 实测结论：宿主浏览器路线仍会被 Google 拦截，Windows 内嵌窗口（WebView2）可正常完成登录。
- 改法：
  - 彻底删除 `CdpChromiumBrowserTokenCapturer`、`GoogleLoginMethods`、`IWindowsWebView2TokenCapturer` 冗余抽象及 `FindChromiumExecutable()` 等宿主浏览器检测代码，`WindowsWebView2TokenCapturer` 直接实现 `IGoogleBrowserTokenCapturer`。
  - 清理 `ServerPreferences.GooglePhotosLoginMethod`、`SettingsEndpoints` 校验与前端登录方式下拉框及对应 3 个三语键；非 Windows 平台无 WebView2 时直接呈现手动粘贴 `oauth_token` 兜底，不再出现不可用的路线选项。

### 2. WebView2 登录窗口默认尺寸优化
- 初始参照 WPF `GoogleLoginWindow.xaml`（`Width="680" Height="800"`）设置固定像素尺寸，但在高 DPI 屏幕下 WinForms 的 `Width`/`Height` 为物理像素而非 WPF 的逻辑 DIP，观感偏小且不同分辨率下比例不一致。
- **13:47 按比例再优化**：
  - `PicHarbor.WebView2LoginHost.csproj` 显式启用 `<ApplicationHighDpiMode>PerMonitorV2</ApplicationHighDpiMode>`。
  - `GoogleWebView2LoginForm` 改为读取鼠标所在屏幕（`Screen.FromPoint(Cursor.Position)`）的工作区尺寸，按 **宽 48% × 高 84%** 比例计算目标窗口大小，并按当前显示器 `DeviceDpi / 96` 对逻辑最小/最大边界（宽 `560–1100` DIP、高 `660–1050` DIP）及工作区留白（`32` DIP）做钳制，同时在当前屏幕工作区内居中打开；底部状态栏高度同步按 DPI 缩放，保证不同分辨率与系统缩放下比例一致、表单完整清晰且不溢出。

### 3. 查看器 LIVE 按钮悬浮配色修复
- 原因：`.tool-btn:hover:not(:disabled)` 优先级高于 `.lb-live-btn.active`，鼠标悬浮激活态 LIVE 按钮时背景被覆写为浅色 `--control-hover-bg` 而文字保持白色，造成浅底浅字。
- 改法：在 `app.css` 补充 `.lb-live-btn.active:hover:not(:disabled)` 使用 `--blue-dark` 深底白字，深浅主题下均清晰可读。

### 4. 图库缩略图重复加载 / 跑马灯闪烁修复
- 原因：上一轮在前端 `<img>` `load` 回调中触发 `album.setData(state.items)` 重排，而 `SweetAlbum.setData()` 会重建已挂载瓦片 DOM，引发连续重新加载与闪烁；同时滚动时缺少 `immutable` 强缓存头。
- 改法：
  - 新增服务端纯文件头尺寸缓存 `MediaDimensionCache`（基于 `MetadataExtractor`，自动处理 EXIF 方向 5–8 宽高互换，按路径+修改时间内存缓存），在 `/api/libraries/{id}/search` 与 `/gallery` 直接返回真实 `pixelWidth` / `pixelHeight`。
  - 移除 `gallery-view.js` 中 `load` 事件触发 `album.setData()` 的重排循环，首次挂载即具备真实宽高比，零闪烁、零重复加载。
  - `/thumbnails` 响应头升级为 `Cache-Control: private, max-age=86400, immutable`。

### 5. WEBP 缩略图 415 修复
- 原因：`StbThumbnailEncoder` 未包含 `.webp`，请求 `.WEBP` 缩略图时直接返回 `415 Unsupported Media Type`。
- 改法：`StbThumbnailEncoder` 与 `FfmpegVideoMediaProcessor` 增加 `.webp` 支持（通过随包 `ffmpeg` 0 秒抽帧缩放为 JPEG 缩略图）；若宿主机缺少 `ffmpeg`，`MediaEndpoints` 自动兜底直出原 `image/webp`（浏览器原生支持），不再返回 415。

---

## 八、无头登录小工具三端原生实现（`tools/login-helper/`）

用于无头/远端服务器部署场景：用户将对应操作系统的独立轻量小工具下载到本机桌面运行，通过系统原生 WebView 完成 Google 登录并获取一次性 `oauth_token`，再粘贴回 PicHarbor 服务器的 Google 同步设置页。三端源码均独立于 `PicHarbor.sln`，不影响主解决方案构建。

### 1. 三端位置、技术栈、依赖与体积
| 平台 | 源码目录 | 技术栈 | 系统依赖 | 产物与体积 |
| --- | --- | --- | --- | --- |
| **Windows** | `tools/login-helper/windows/` | Win32 C++20 + WebView2 COM（`/MT` 静态 CRT + `WebView2LoaderStatic.lib`） | 系统 Microsoft Edge WebView2 Evergreen 运行时（仅依赖 6 个 Windows 系统 DLL） | `dist/picharbor-login-helper.exe` — 本机实测 **217,088 字节（212.0 KB）** |
| **macOS** | `tools/login-helper/macos/` | Swift + Cocoa + `WKWebView` + `WKHTTPCookieStore`（ad-hoc 签名 `.app`） | macOS 12+ 系统内置框架（无第三方依赖；`--proxy` 需 macOS 14+） | `dist/PicHarborLoginHelper.app` — 预期 < 500 KB（待 GitHub Actions `macos-latest` 构建报告实测字节数） |
| **Linux** | `tools/login-helper/linux/` | C11 + GTK3 + WebKit2GTK（`WebKitCookieManager`） | 系统运行时 `libwebkit2gtk-4.1`（或 `libwebkit2gtk-4.0`）与 `libgtk-3` | `dist/picharbor-login-helper` — 预期 < 100 KB（待 GitHub Actions `ubuntu-latest` 构建报告实测字节数） |

### 2. 三端统一行为
- **登录流程**：启动后按当前屏幕工作区 **48% × 84%** 比例居中打开（支持高 DPI 钳制，最小 `560×660`、最大 `1100×1050` 逻辑像素），打开 `https://accounts.google.com/EmbeddedSetup`，支持可选 `--proxy <url>` 参数，使用干净桌面浏览器 UA（Windows 移除 `WebView2/...`，macOS/Linux 使用标准 Safari 桌面 UA），通过导航/响应头监听 + 1 秒 Cookie 轮询捕获 `oauth_token`。
- **结果页与安全策略**：
  - 登录成功后在窗口内切换为结果页，以只读文本框展示 `oauth_token`，并提示令牌为一次性凭证且有时效限制；
  - **默认不写盘**、不写日志；
  - 提供「复制令牌」按钮（带成功/失败反馈）与「保存到文件」按钮（用户点击后才以 `0600` / 覆盖写入同目录 `picharbor-token.txt`；macOS/Linux 在同目录不可写时自动回退至用户主目录 `~/picharbor-token.txt` 并在页面展示实际路径）；
  - **窗口仅由用户点击关闭按钮退出**：复制与保存按钮均不关闭窗口；退出时自动清理临时用户数据目录（macOS 使用 `WKWebsiteDataStore.nonPersistent()` 并清理临时目录，Windows/Linux 递归删除各自临时目录）。

### 3. 本地构建与 CI 工作流
- **Windows**：`powershell -NoProfile -ExecutionPolicy Bypass -File tools\login-helper\windows\build.ps1`
- **macOS**：`bash tools/login-helper/macos/build.sh`
- **Linux**：安装 `libwebkit2gtk-4.1-dev`（或 `libwebkit2gtk-4.0-dev`）与 `pkg-config` 后运行 `bash tools/login-helper/linux/build.sh`
- **GitHub Actions**：新增 `.github/workflows/login-helper.yml`，在 `windows-latest` / `macos-latest` / `ubuntu-latest` 三端分别构建、校验体积 < 5 MB、输出字节数摘要、在 Linux 上通过 `xvfb-run` 执行窗口启动与退出冒烟测试，并上传三端产物。

### 4. 已知限制与待验证项
- **本机验证边界**：本机为 Windows 环境，已实测编译 Windows 版（212.0 KB）并完成启动/窗口/临时目录清理冒烟；macOS 与 Linux 的编译体积与 `xvfb` 冒烟需推送触发 `.github/workflows/login-helper.yml` 后查看 CI 结果。
- **真人登录验证**：三端完整 Google 账号登录、复制、保存到文件与关窗流程需由人工在对应桌面环境实测（不输入真实账号到自动化脚本）。
- **分发集成**：目前三端小工具位于 `tools/login-helper/` 独立目录，尚未接入主打包脚本自动随 Server 发行包分发。



