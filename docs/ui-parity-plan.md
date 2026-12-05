# PicHarbor Web UI 对齐实施计划（UI Parity Round）

日期：2026-12-02  
分支：`refactor/appservices-stage1`（不合并 `main`，不推送）  
需求来源：[ui-parity-round-2026-12-02.md](ui-parity-round-2026-12-02.md)  
总原则：**Server Web 是 WPF 的网页版**——形态不同，但操作与体验高度一致。凡 WPF 有的框架、文案、顺序、图标、动画、交互路径，Web 默认原样对齐；仅在形态确有必要时调整（Web 独有的登录/端口/远程访问、浏览器原生滚动），且措辞与术语与 WPF 保持一致。

---

## 1. 图标全量对齐（PCL 矢量图标转 SVG 精灵图）

### 1.1 提取方式与构建接入
- **唯一事实源**：`src/PicHarbor.Gui/Themes/PclTheme.xaml`（第 18–44 行，25 个 `PclIcon*` `Geometry` 资源，另含 3 处控件内联 `<Path>`：折叠箭头、复选框对勾、下拉箭头）。
- **自动化提取脚本**：新增 `tools/extract_pcl_icons.py`（支持 `--check` 门禁），解析 `PclTheme.xaml` 中所有 `PclIcon*` `Geometry` 路径数据，计算每条 Path 的包围盒作为精准 `viewBox`，生成统一 SVG 精灵图 `src/PicHarbor.Server/wwwroot/icons/pcl-icons.svg`（每个图标一个 `<symbol id="pcl-...">`）。
- **前端复用组件**：新增 `wwwroot/js/components/icons.js` 导出 `icon(name, cls)` 辅助函数（生成 `<svg class="pcl-icon ..."><use href="/icons/pcl-icons.svg#pcl-..."/></svg>`），并在 `app.css` 中统一 `fill: currentColor`，随主题与按钮态自动着色。
- **Segoe MDL2 字形等价替换**：
  - `MainWindow.xaml` 配对连接 Hero 悬停菜单 2 处：`&#xE946;`（Info → `pcl-info`）、`&#xE72C;`（Refresh → 复用 `pcl-refresh`）。
  - `PclGalleryWebControl.xaml` 查看器/播放器工具栏 11 处：`Play`、`Pause`、`Mute`、`Volume`、`RotateLeft`、`RotateRight`、`ZoomOut`、`ZoomIn`、`OpenExternal`、`RevealFolder`、`ChevronLeft`/`ChevronRight`/`Close`，一并收入精灵图（不依赖 Windows 专属字体，Windows/macOS/Linux 三端一致）。

### 1.2 全站图标落点清单
| 位置 | WPF 图标键 | Web 精灵 ID | 落点文件 |
|---|---|---|---|
| 顶栏品牌 Logo | `PclIconGallery` | `pcl-gallery` | `index.html` |
| 顶栏 4 主 Tab（备份/图库/同步/设置） | `PclIconLaunch` / `PclIconGallery` / `PclIconCloud` / `PclIconSettings` | `pcl-launch` / `pcl-gallery` / `pcl-cloud` / `pcl-settings` | `index.html` |
| 顶栏「立即锁定」按钮 | `PclIconLock` | `pcl-lock` | `index.html` |
| 备份左栏三段 Tab（iPhone / FTP / 配对连接） | `PclIconPhone` / `PclIconAndroid` / `PclIconPairing` | `pcl-phone` / `pcl-android` / `pcl-pairing` | `index.html` |
| 备份 Hero 插图（iPhone / Android） | `PclIconGallery` / `PclIconAndroid` | `pcl-gallery` / `pcl-android` | `backup-view.js` |
| 备份 Hero 悬停菜单（重命名/连接参数/刷新/重扫/连接信息） | `PclIconRefresh` + `Info`(`&#xE946;`) 等 | `pcl-edit` / `pcl-cloud` / `pcl-refresh` / `pcl-info` | `backup-view.js` |
| 备份右栏子 Tab（概况 / 记录） | `PclIconLaunch` / `PclIconList` | `pcl-launch` / `pcl-list` | `backup-view.js` |
| 图库侧栏（全部/照片/视频/截图/待传） | `PclIconGallery` / `PclIconGallery` / `PclIconVideo` / `PclIconPhone` / `PclIconList` | 对应 `pcl-*` | `gallery-view.js` |
| 图库搜索框 / 列表占位 / 打开目录 | `PclIconSearch` / `PclIconGallery` / `PclIconFolder` | `pcl-search` / `pcl-gallery` / `pcl-folder` | `gallery-view.js` |
| 查看器工具栏与浮层控制（播放/暂停/静音/音量/旋转/缩放/外部打开/定位/上下张/关闭） | `PclGalleryWebControl.xaml` MDL2 字形 | `pcl-play` / `pcl-pause` / `pcl-mute` / `pcl-volume` / `pcl-rotate-l` / `pcl-rotate-r` / `pcl-zoom-out` / `pcl-zoom-in` / `pcl-open-ext` / `pcl-folder` / `pcl-chevron-l` / `pcl-chevron-r` / `pcl-close` | `viewer.js` |
| 同步侧栏（Google 相册 / 同步到 iPhone / 同步到 Android） | `PclIconCloud` / `PclIconPhone` / `PclIconAndroid` | `pcl-cloud` / `pcl-phone` / `pcl-android` | `index.html` |
| 设置侧栏 7 项（备份/图库/同步/工具/安全/其它/更多） | `PclIconStorage` / `PclIconGallery` / `PclIconCloud` / `PclIconSetup` / `PclIconLock` / `PclIconSettings` / `PclIconSetup` | 对应 `pcl-*` | `index.html` |
| 弹窗关闭、提示条关闭、任务抽屉关闭 | `PclIconClose` | `pcl-close` | `modal-stack.js`, `task-dock.js` |
| 悬浮任务球 | `PclIconList` | `pcl-list` | `task-dock.js` |
| 折叠卡片箭头 / 复选框 / 下拉框 | `PclTheme.xaml` 内联 Path | `pcl-chevron-down` / `pcl-check-mark` | `app.css` |

---

## 2. 动画对齐 WPF（`PclAnimation` → CSS 令牌）

### 2.1 缓动曲线换算表
来源：`src/PicHarbor.Gui/Controls/PclAnimation.cs`（全族均为 `EaseOut`）：

| WPF 曲线 | 数学定义 | CSS 令牌 | 换算 `cubic-bezier` |
|---|---|---|---|
| `EaseOutFluentWeak` | `PowerEase(2)` | `--ease-weak` | `cubic-bezier(0.25, 0.46, 0.45, 0.94)` |
| `EaseOutFluentMiddle`（默认） | `PowerEase(3)` | `--ease-middle` | `cubic-bezier(0.22, 1, 0.36, 1)` |
| `EaseOutFluentStrong` | `PowerEase(4)` | `--ease-strong` | `cubic-bezier(0.16, 1, 0.3, 1)` |
| `EaseOutFluentExtraStrong` | `PowerEase(5)` | `--ease-extra-strong` | `cubic-bezier(0.12, 1, 0.25, 1)` |
| `EaseOutFluentScroll` | `PowerEase(6)` | `--ease-scroll` | `cubic-bezier(0.08, 1, 0.2, 1)` |
| `EaseOutBack` | `BackEase(0.35)` | `--ease-back` | `cubic-bezier(0.34, 1.32, 0.64, 1)` |
| `EaseOutBackStrong` | `BackEase(0.55)` | `--ease-back-strong` | `cubic-bezier(0.34, 1.52, 0.64, 1)` |

> 滚动策略：遵循需求约定，列表/页面滚动使用浏览器原生惯性，不做 JS 滚轮模拟；程序化滚动（如回到顶部、定位分组）使用 `scroll-behavior: smooth` / `{ behavior: "smooth" }`。全站包裹 `@media (prefers-reduced-motion: reduce)` 降级为无位移即时过渡。

### 2.2 逐组件动画落点表
| 组件 | 触发态 | 动画属性与数值 | 时长 (ms) | 缓动令牌 |
|---|---|---|---|---|
| **任务中心抽屉** (`task-dock.js`) | 打开 | `opacity: 0→1` / `translateY(32px→0)` | `220` / `260` | `--ease-weak` / `--ease-strong` |
| | 关闭 | `translateY(0→24px)` / `opacity: 1→0` | `160` / `160` | `--ease-middle` |
| **Hero 悬停菜单** (`backup-view.js`) | 移入 / 移出 | `max-height: 0↔30px`, `opacity: 0↔1` | `160` / `140` | `--ease-weak` / `--ease-middle` |
| **弹窗遮罩与内容** (`modal-stack.js`) | 打开 | 遮罩 `opacity: 0→1`; 卡片 `scale(0.93→1)` | `180` / `240` | `--ease-weak` / `--ease-back` |
| | 关闭 | 遮罩与卡片 `opacity: 1→0`, `scale(1→0.95)` | `140` | `--ease-middle` |
| **卡片悬浮阴影** (`app.css`) | Hover 进 / 出 | `box-shadow` 阴影透明度增强 | `90` | `--ease-middle` |
| **可折叠卡片 / 过滤器** (`app.css`) | 展开 / 收起 | 箭头旋转 `0↔180deg`；内容 `grid-template-rows` 与 `opacity` | `250` / `180` / `150` | `--ease-extra-strong` / `--ease-middle` |
| **按钮按压与悬浮** (`app.css`) | Hover 进 / 出 | 背景与边框色 | `100` / `200` | `--ease-middle` |
| | `:active` 按压 / 松开 | `scale(0.955)` / `scale(1)` | `80` / `300` | `--ease-extra-strong` / `--ease-middle` |
| **图标按钮** (`app.css`) | 按压 / 松开 | `scale(0.8)` / `scale(1)` | `120` / `250` | `--ease-strong` / `--ease-back` |
| **悬浮任务球** (`task-dock.js`) | Hover / 按压 / 松开 | `scale(1.1)` / `scale(0.9)` / `scale(1.1)` | `120` / `60` / `200` | `--ease-middle` / `--ease-extra-strong` / `--ease-back` |
| **顶栏胶囊 Tab** (`app.css`) | 选中 / 悬浮进出 | 背景与前景色 + 胶囊滑块指示器 | `120` / `90` / `150` | `--ease-middle` |
| **侧栏导航项** (`app.css`) | 悬浮胶囊 / 左侧选中条 | `opacity`/`scale(0.85→1)`；指示条 `height: 0↔18px` | `120` / `150` | `--ease-middle` |
| **页面切换入场** (`app.css`) | 切换子页 | 卡片 `opacity: 0→1`, `translateY(-16px→0)`（25ms 错峰，最多 6 项） | `120` / `350` | `--ease-weak` / `--ease-back` |
| **复选框 / 单选框** (`app.css`) | 勾选 / 取消 | 对勾或圆点 `scale(0↔1)` | `150–180` / `120` | `--ease-back` / `--ease-middle` |
| **加载旋转指示器** (`app.css`) | 加载中 | `rotate(0→360deg)` linear infinite | `800` | `linear` |

---

## 3. 同步页三段式、书签移除与登录小工具下载、iPhone/Android 同步页补全

### 3.1 书签小工具移除 + 登录小工具打包与下载接口
- **移除旧入口**：删除 `sync-view.js` 中的 `buildBookmarkletHref()` 及「获取 oauth_token（拖到书签栏）/ 打开 Google 授权页」UI。
- **Server 内置三端小工具打包**：
  - 约定本地打包输出与分发目录：`<ServerOutDir>/login-helper/`，包含三端文件：
    - `windows` → `picharbor-login-helper.exe`（来自 `tools/login-helper/windows/dist/`，当前已有 217 KB 产物）
    - `macos` → `PicHarborLoginHelper-macos.zip`（来自 `tools/login-helper/macos/dist/` 或 CI `login-helper.yml` 产物）
    - `linux` → `picharbor-login-helper`（来自 `tools/login-helper/linux/dist/` 或 CI 产物）
  - 在 `src/PicHarbor.Server/PicHarbor.Server.csproj` 与 `scripts/publish-server.ps1` 中条件复制存在的 `login-helper` 产物到输出目录 `login-helper/`（不阻塞无某平台产物时的本地开发构建）。
- **下载接口设计**（`src/PicHarbor.Server/Endpoints/GooglePhotosEndpoints.cs`）：
  - `GET /api/google-photos/login-helper`：返回三端元信息（`platform`、`fileName`、`bundled: bool`、`sizeBytes`、`downloadUrl`、`fallbackReleaseUrl`）。
  - `GET /api/google-photos/login-helper/{platform}`（`windows` / `macos` / `linux`）：若本地 `login-helper/` 中存在对应文件，直接以 `application/octet-stream` + `Content-Disposition: attachment` 返回下载；若缺失，返回 `302 Found` 跳转至 GitHub Releases 对应下载链接（前端亦展示外链回退）。
- **UI 呈现**：
  - 同步页手动粘贴兜底区与设置页「登录小工具」入口指向同一下载组件：Windows / macOS / Linux 三个下载按钮 + 三步简明说明（1. 下载并打开小工具 → 2. 登录 Google 并复制令牌 → 3. 粘贴下方完成授权）+ 令牌输入框与提交按钮。

### 3.2 Google 相册同步页（对齐 WPF `MainWindow.xaml` L1057–1228）
1. **授权与连接卡 (`CardGoogleAccount`)**：授权账号状态 + 登录/切换账号（Windows 走 WebView2，无头/非 Windows 展开小工具下载与粘贴区）+ 退出登录；代理通道显示 + 跳转代理设置按钮。
2. **上传策略卡 (`CardGoogleScope`) — 严格三段式**：
   - **① 基础范围 (`LabelBaseScope`)** 三单选：
     - `ScopeGoogleAll`（全量同步）
     - `ScopeGoogleManual`（自选清单同步，选中时展开计数 + `BtnViewEditPendingList` 查看/编辑待传清单弹窗）
     - `ScopeGoogleCustomTarget`（上传自定义外部目录/文件，选中时展开路径输入与浏览按钮）
   - **② 叠加过滤器 (`LabelFilterSection`)**（自定义外部目录时隐藏）：
     - 默认折叠 `Expander`：`LabelSubfolderFilter`（子目录复选树 + 未启用提示 `ScopeSubfolderFilterOffHint`）
     - 默认折叠 `Expander`：`LabelDateRangeFilter`（起始/截止日期 + 清除 + 近 30 天/近 90 天/近 1 年/今年 4 预设 + 条件显示无日期项处理单选 `ScopeUndatedInclude` / `ScopeUndatedSkip`）
     - **预计上传行**（常驻显示 `ScopeSummaryText` / `FmtGoogleScopeUpload`）
   - **③ Google 相册归档模式 (`LabelGoogleAlbumMode`)** 三单选：
     - `AlbumModeNone`（全量备份入相册库，默认）
     - `AlbumModeAuto`（按拍摄年月自动归档 `YYYY-MM`）
     - `AlbumModeCustom`（指定自定义相册名称，选中时展开 `LabelTargetAlbumName` 输入框）
3. **主操作按钮**：`BtnStartGoogleSync` / `BtnStopGoogleSync`。

### 3.3 同步到 iPhone 页（对齐 WPF `MainWindow.xaml` L1231–1372）
1. **顶部绿色说明横幅**：`BannerIPhoneSyncGuide`（Apple Devices / iTunes 流程说明）。
2. **回传媒体范围卡 (`CardIPhoneRestoreScope`)**：
   - 基础范围 2 单选：`ScopeRestoreAll`（全量回传）/ `ScopeRestoreManual`（仅回传自选清单，含待传计数与查看/编辑按钮）。
   - 叠加过滤器（默认折叠）：子目录过滤 + 日期范围过滤（同上 4 预设 + 无日期选项）。
   - 预计恢复行（实时请求服务端预览接口计算待导出数量与体积）。
3. **目标相册与回传选项卡 (`CardIPhoneTargetAlbum`)**：
   - 文件夹模式 2 单选：`FolderModeYearMonth`（按拍摄年月）/ `FolderModeFlat`（单一平面文件夹）。
   - Apple Devices 同步目录路径：`LabelAppleDevicesDir` + 只读/路径输入框 + `BtnBrowseDir`（服务端目录选择弹窗）。
4. **主操作按钮**：`BtnStartIPhoneSync`（开始导出）/ `BtnStopIPhoneSync`（停止回传）。
5. **导出完成步骤 2 提示卡 (`IPhoneStep2CardTitle`)**：导出完成后展示打开同步目录按钮与 Apple Devices 勾选同步提示。

### 3.4 同步到 Android 页（对齐 WPF `MainWindow.xaml` L1375–1522）
1. **顶部绿色说明横幅**：`BannerAndroidSyncGuide`（局域网 FTP 说明）。
2. **Android 设备 FTP 连接参数卡 (`CardAndroidFtpConn`)**：
   - 行 1：`LabelPhoneIp` + `LabelFtpPort`
   - 行 2：`LabelFtpUsername` + `LabelFtpPassword`
   - 行 3：`AndroidTargetDirLabel` + 只读固定目录 `/DCIM/PicHarbor/` + `BtnTestConnection`（测试连通性）+ 状态行（`TestStatus`）。
   - 与备份页 Android FTP 弹窗及共享偏好双向同步。
3. **回传恢复范围与筛选卡 (`CardAndroidRestoreScope`)**：
   - 基础范围 2 单选：`ScopeAndroidRestoreAll` / `ScopeAndroidRestoreManual`（含待传清单查看/编辑）。
   - 叠加过滤器（默认折叠）：子目录过滤 + 日期范围过滤。
   - 预计恢复行。
4. **主操作按钮**：`BtnStartAndroidSync` / `BtnStopAndroidSync`。

---

## 4. 图库合并视图（替换 `7dedb76` 单根过滤）

### 4.1 后端库级合并查询（`LibraryEndpoints.cs`）
- **替换关系**：移除 `7dedb76` 在 `ExecutePagedQuery` 中按单根 `SameRootPath(r.ArchiveRoot, root.RootPath)` 过滤的过渡止血逻辑，改为真正的 **WPF 式库级合并视图**。
- **库分组模型**：`GET /api/libraries` 按 `LibraryId` 聚合已注册存储根，返回逻辑库列表（每个库含 `libraryId`、`primaryRootId`、`displayName`、`members: [{ rootId, rootPath, storageId, online, locked, freeBytes }]`），同时向后兼容保留扁平根列表供设置页存储管理使用。
- **合并查询**：`GET /api/libraries/{libraryId}/gallery` 与 `/search` 通过 `LibraryCatalog.ReadSearchRows()` 读取该库全部成员根的逻辑去重媒体（复用 Core 的 `ReadLogicalMedia()`：按 `Size:Sha256` 去重，优先 `Available` 副本，离线根回退本地加密缓存并标记 `ReplicaState.Offline` / `Inaccessible`）。
- **每项所属根解析**：
  - 每条媒体 DTO 新增 `rootId`（映射到 `LibraryRootRegistry` 中对应的成员根 ID，未注册但存在于库成员的根自动解析或按 `storageId` 绑定）与 `availability`（`"available"` / `"offline"` / `"inaccessible"`）。
  - 缩略图（`/api/libraries/{rootId}/thumbnails/...`）、原图/流媒体（`/api/libraries/{rootId}/media/...`）、Live 视频、文件定位与下载接口**全部使用项自带的 `item.rootId`**（而非顶部当前选中的库 ID），彻底根除跨盘缩略图落空。

### 4.2 选择器语义与离线/锁定呈现
- **选择器语义**：图库侧栏选择器改为**选库（`LibraryId`）而非选盘**；当所有已纳入存储根属于同一个 `LibraryId`（绝大多数用户如 E:+D: 跨盘归档场景）时，直接呈现合并视图并隐藏多余的选盘下拉框，与 WPF 一致；仅当存在多个独立 `LibraryId` 时显示库切换器。
- **离线根呈现**：
  - 当某成员根离线或不可访问时，图库顶部显示简洁提示横幅（列出离线盘/路径），该根下的历史媒体卡片保留在时间线中并显示 `LibraryOffline`（离线）角标、使用占位图且点击给出离线提示，不发无效缩略图请求；其余在线根的媒体完全正常加载。
- **锁定态**：保留 `49b48dc` 的 Vault 锁定 5 秒轮询与切回标签页复查机制，外部解锁后自动重载合并图库。

### 4.3 待传列表与统计口径对齐 WPF
- **待传列表 (`Pending`)**：以 `SelectionKey`（有哈希项为 `#media/<sha256>`，无哈希项为规范化相对路径）作为跨根稳定键；`/api/libraries/{libraryId}/pending` 在合并清单中解析每条待传项的实际所属 `rootId` 与可用性，图库「待传」分类直接按合并结果过滤。
- **统计口径 (`/stats`)**：与 WPF `ArchiveRepository.GetStatsAsync` 完全对齐——基于 `LibraryCatalog.ReadSearchRows()` 跨根逻辑去重统计 `totalFiles`、`totalBytes`、`photosCount`、`videosCount`、`itemCount`（扣除 Live Photo 配对视频）、跨根合并 `devices`（按 `Udid` 去重）与 `lastBackupTime`（取所有成员根最新值）。

---

## 5. 备份页框架级移植（逐项对照 WPF）

目标：交互路径、区域划分、按钮名称、弹窗内容与 WPF `MainWindow.xaml`（L141–681）一步不差。

| 区域 | WPF 原实现 | Web 当前状态 | 本轮改造项 |
|---|---|---|---|
| **左栏宽度与三段 Tab** | 290px；`DeviceIPhone` / `BackupFtp` / `PairingTab`（均带 `PclIcon*`） | 260px；无图标；首 Tab 用 `SubBackupIPhone` | 调至 290px；补全 3 个 PCL 图标；首 Tab 键对齐 `DeviceIPhone` |
| **iPhone Hero 区** | 手机插图 + 设备型号 + 状态胶囊（绿/灰点）+ **悬停菜单**（重命名 / 刷新）+ 主按钮（开始增量备份+副标题 / 停止备份）+ 2 副按钮（备份范围 / 传输日志） | 无悬停菜单；操作按钮直接平铺；缺重命名弹窗 | 按 WPF 改为 Hero 卡片 + 160/140ms 悬停菜单（`HeroBtnRename` / `HeroBtnRefresh`）；补齐 **Modal 8 重命名弹窗**、**Modal 2 iPhone 范围弹窗**（全量/日期范围+4 预设） |
| **Android FTP Hero 区** | Android 插图 + 设备型号 + 状态胶囊 + **悬停菜单**（重命名 / 连接参数 / 重扫）+ 主按钮 + 2 副按钮（备份范围 / 传输日志） | FTP 参数直接嵌在页面或设置里，无悬停菜单 | 补齐悬停菜单（`HeroBtnRename` / `HeroBtnFtpParams` / `HeroBtnRescan`）；补齐 **Modal 9 Android FTP 连接参数弹窗**（含设备身份生成与绑定 `BtnGenerateAndBind` + 测试连通性）与 **Modal 2 Android 范围弹窗**（4 模式 + 相册复选 + 自定义路径 + 小图滑块 + 照片/视频开关 + 汇总句） |
| **无线配对 Hero 区** | 设备列表（在线/离线状态+身份状态）+ **悬停菜单**（连接信息 / 刷新）+ 主按钮（开始备份 / 取消）+ 2 副按钮（备份范围 / 传输日志） | 二维码直接铺在 Hero 区、无悬停菜单、无无线范围/日志弹窗 | 对齐 WPF：Hero 主体为设备列表；悬停菜单提供「连接信息（QR + 6 位码 + 刷新码）」与「刷新」；补齐**无线范围弹窗**（`PairingScopePanel` 同构）与**无线传输日志弹窗**；收到传入确认时弹 **Incoming Offer 确认弹窗**（含倒计时、`WirelessAccept`/`WirelessReject`） |
| **右栏子 Tab 切换** | 胶囊切换：`SubTabBackupExec`（概况）/ `SubTabBackupStatus`（记录），带图标 | 有两页但标题/卡片排版较散 | 对齐胶囊切换与图标 |
| **右栏「概况」页** | `CardStorageOverview`（存储库路径副标题 + 3 指标胶囊：已归档媒体数/已归档总大小/磁盘剩余空间 + 绿色 `CrossDriveReadyHint` 提示条） | 指标项与提示条排布未完全对齐 | 严格按 WPF 3 指标 + 跨盘就绪提示条重排 |
| **右栏「记录」页** | 3 张卡片：① `CardStatsOverview`（4 指标+刷新按钮）② `CardDbStatus`（数据库路径+上次备份时间）③ `CardConnectedDevices`（4 列历史表：设备名/型号/标识/最近连接，双击打开 **设备备份历史详情弹窗**） | 缺双击打开按会话拆分的文件历史详情弹窗 | 补齐 3 张卡结构 + 双击/操作打开 **设备备份历史详情弹窗**（左会话列表 + 右文件表含搜索/路径复制，对齐 `DeviceBackupHistoryDialog.xaml`） |
| **任务中心呈现** | 右下悬浮任务球（带 `PclIconList`）→ 680px 抽屉（左侧总速度/剩余数汇总栏 + 右侧任务卡含暂停/继续/停止/关闭 + 进度条 + 已复制/已跳过/失败明细按钮 → Modal 1） | 已有 `task-dock.js`，样式与动画待对齐 | 补齐左侧汇总栏、PCL 图标、260/160ms 抽屉动效，确保明细按钮打开同构 Modal 1 |

---

## 6. 设置页对齐与运行时核查修复

### 6.1 移除「Android 设备 FTP 连接参数」卡
- 从 `wwwroot/index.html`（`#settings-sec-sync` L376–404）与 `wwwroot/js/views/settings-view.js`（L122–129, 325–329, 445–464）移除该卡片。
- 共享偏好键（`AndroidFtpHost` / `Port` / `User`）保留在 `SharedPreferences` 与后端读写中，供备份页 Modal 9 与同步到 Android 页共同消费。
- 顺带修复调研中发现的 `settings-view.js` 两处漏网旧 store 调用：`L768` `store.getPrimaryRoot()` → `store.primaryRoot`，`L1126` `store.roots` → `store.settings.roots`（修复跨盘防重汇总不显示的 bug）。

### 6.2 设置子页与卡片/选项顺序对照表（对齐 WPF `MainWindow.xaml` L1528–2576）
子页顺序（7 项完全一致）：`备份` → `图库与选择` → `云同步与回传` → `内置工具` → `安全` → `其它` → `更多`。

| 子页 | WPF 卡片顺序与选项顺序 | Web 独有项安置 |
|---|---|---|
| **0. 备份** (`TabBackup`) | 1. 无线接收开关卡 (`WirelessCardTitle`)<br>2. 备份位置卡 (`SettingsCardBackupLocation`：主存储盘 + 打开目录 + 归档路径 + 跨盘汇总)<br>3. 高级折叠区（默认折叠）：① 写入 iPhone 身份 ② 备份安全（重新备份已删 + 校验三单选）③ 图库自检与重复副本回收 ④ 子目录与组织格式（按设备分组 + 组织格式含 `day`） | 多存储根表格（添加/设主/删除）整合在「备份位置卡」内，替代 WPF 盘符下拉 |
| **1. 图库与选择** (`SettingsNavGallery`) | 1. 图片编解码支持卡（默认折叠，状态卡 + 重新检测）<br>2. 高级折叠区（默认折叠）：① 智能关联（Live Photo / AAE / RAW+JPG）② 文件时间校准（同步修改时间 / 创建时间） | 无 |
| **2. 云同步与回传** (`TabSync`) | 1. 代理设置卡（代理地址 + 测试连通性 + 状态）<br>2. 高级折叠区（默认折叠）：① Google 相册参数（画质/Live 策略/跳过同名/并发线程/超时/重试）② 读取超时与防休眠（设备读取超时滑块 + 阻止休眠） | 页尾（或高级区外）放「无头登录小工具入口」跳转/折叠区；**删除原 Android FTP 卡** |
| **3. 内置工具** (`SettingsNavTools`) | 平铺无高级折叠：1. 文件时间校准工具（EXIF 同步任务） 2. 照片重新组织工具（当前方案 + 目标方案含 `day` + 预览 + 执行） 3. 数据库管理（物理大小/构成 + 清理记录含永久保留/清理所有 + 修复任务） 4. iPhone 同步目录维护（扫描 + 列表 + 合并/清理/忽略） | 无（均已对齐） |
| **4. 安全** (`SettingsNavSecurity`) | 1. 应用锁卡（状态 + 空闲锁定含 10 分钟与自定义分钟 + 修改密码）<br>2. TOTP 两步验证卡<br>3. 危险操作卡（关闭应用锁） | 页尾单列「Web 访问安全卡」（Web 登录密码修改、绑定模式/端口只读状态、退出所有设备会话） |
| **5. 其它** (`SettingsNavOther`) | 1. 语言设置卡（三语切换）<br>2. 版本检查卡（仅保留只读检查最新版本 + Releases 链接，不做进程内更新）<br>3. 关于卡（版本、特性、GitHub/官网/许可证/致谢链接） | Web 主题切换（浅色/深色）与语言放同一卡 |
| **6. 更多** (`SettingsNavMore`) | `RemoteMoreControl` 动态远程页面 | 保持一致，补齐失败态提示与重试 |

### 6.3 无线接收运行时核查结论与修复
- **核查结论**：后端 `PicHarborServerApp.cs:132-146` 已在启动时调用 `ServerWirelessLinkService.Start()`，`LinkHost` 确实绑定了 TCP/TLS 监听与局域网广播；用户“没看到接收手机照片”的根因有 5 点：
  1. `backup-view.js:125-137` 仅在处于「备份页 + 配对连接子模式」时轮询 `/api/wireless/status`，切到其它页面时手机发起的 Offer 完全不可见。
  2. `backup-view.js:489-575` 从未渲染 `w.statusText` 与 `peer.transferStatus`；用户点击接受后 `offer.accepted` 变为 `true`，代码立刻隐藏该行，导致传输过程零反馈。
  3. 切换主存储根或修改 `GroupMediaByDevice`/`OrganizeScheme` 后，`ServerWirelessLinkService` 未调用 `host.UseArchive(...)`，导致接收写入旧目录。
  4. `ServerWirelessLinkService` 未订阅 `host.OfferArrived` 与 `host.Changed` 事件，无法通过 WebSocket 实时推送给前端。
  5. `settings-view.js:746-749` 吞掉了 `wirelessApi.start()`/`stop()` 异常。
- **修复方案**：
  - 服务端：`ServerWirelessLinkService` 订阅 `OfferArrived`、`Changed`、`Status`，通过现有 `WebSocketEndpoints` 广播 `wireless.offer` / `wireless.status` 事件；主根或偏好变更时自动同步 `host.UseArchive(...)`；`/api/wireless/status` 返回当前活跃传输进度与每个 peer 的 `transferStatus`。
  - 前端：全局（`main.js` / `shell-store.js`）监听 WebSocket 无线事件（并辅以低频兜底），收到传入 Offer 时弹出与 WPF 同构的确认弹窗（或提示条一键打开）；接受后在配对 Hero 与任务中心显示实时接收状态与完成提示；设置页开关报错时展示明确反馈。

### 6.4 「更多」页失败态提示与重试
- **根因**：`RemoteRuntime.cs:78` 将所有失败（缺 Python、超时 25s、网络/代理失败）折叠为 HTTP 200 `{ ok: false, error: "REMOTE_UNAVAILABLE" }`；前端 `remote-more.js:456` 在检查 `res?.ok` 前就置位 `loadedOnce = true`，导致切走再切回永不重试，且丢弃了 `res.error`。
- **修复方案**：
  - 后端 `RemoteMoreEndpoints.cs` 细化错误码（如 `REMOTE_PYTHON_MISSING`、`REMOTE_TIMEOUT`、`REMOTE_UNAVAILABLE`）并在 JSON 中返回可读诊断信息。
  - 前端 `remote-more.js` 仅在 `res?.ok && res.page` 时置位 `loadedOnce = true`；失败态展示本地化错误说明（如网络/代理/Python 环境提示）+ 醒目「重试」按钮；加载态使用统一旋转指示器。

### 6.5 iPhone 同步目录维护行展示补齐
- 后端 `IPhoneSyncFolderMaintenanceService.ScanSyncFolders` 已返回 `DeviceName`、`FileCount`、`TotalSize`、`EquivalentCount`、`MissingCount`、`IsCurrent`、`CanMerge`/`CanCleanup`/`CanIgnore`；`7dedb76` 已修复 `item.folder` 字段名。
- 前端 `settings-view.js` 补齐与 WPF `MainWindow.xaml`（`SyncFolderMaintenanceVM`）完全一致的三行展示：
  1. 状态徽章（`SyncFolderStatusCurrent` 绿 / 其余琥珀色）+ **设备名**（`item.deviceName || "-"`）
  2. 目录路径（等宽字体）
  3. 汇总行：`"{fileCount} · {totalSizeText}"` + 非当前目录时追加 **`等价 {equivalentCount} / {fileCount}，缺失 {missingCount}`**（复用 WPF `FmtSyncItemMergeInfo`），并按 `canMerge` / `canCleanup` / `canIgnore` 精准控制三个按钮禁用态。

---

## 7. 全站文案审计方法

- **对照基线**：WPF `src/PicHarbor.Gui/Resources/StringResources.{zh-CN,en-US,zh-HK}.xaml`（当前 1120 键）vs Web `src/PicHarbor.Server/Locales/web-overlay.{zh-CN,en-US,zh-HK}.json`（当前 350 键）。
- **四步审计法**：
  1. **去重回链**：扫描 `web-overlay.zh-CN.json` 全部 350 键，凡 WPF `StringResources` 已有同义键（如标题、按钮、状态提示、表头），一律删除 overlay 键并改回引用 WPF 原键（避免同一概念两套文案）。
  2. **逐页 DOM 核对**：按 4 主 Tab + 7 设置子页 + 全部弹窗清单，逐一核对 HTML `data-i18n` 与 JS `t(...)` 调用是否使用 WPF 对应控件的原始键。
  3. **Web 独有键统一风格**：确属 Web 独有概念的键（登录/首次设密/会话、端口与绑定模式、无头登录小工具下载、多存储根管理、离线根横幅等）保留在 `web-overlay.*.json`，按 WPF 简洁直白的中文/英文/繁体术语与标点习惯统一润色，不留多余注释性废话。
  4. **自动门禁**：执行 `python tools/sync_web_locales.py` 与 `--check`，确保零遮蔽 WPF 键、三语键集 100% 对等、所有前端引用的 `t("...")` 键在合并后的 `wwwroot/locales/*.json` 中均存在（可补一条单测扫描 `wwwroot/` 零缺失键）。

---

## 8. 自检回收卡内滚动 & 登录会话持久化

### 8.1 图库自检与重复副本回收卡固定高度内滚动
- 在设置 → 备份（高级区）的「图库自检与重复副本回收」卡中，保留顶部操作按钮栏与状态行固定可见；下方的重复副本列表容器设置固定最大高度（`max-height: 280px; overflow-y: auto;`）与圆角浅底框，内部独立滚动，避免大批量副本把设置页拉长。

### 8.2 登录会话持久化设计（`SessionStore.cs` & `AuthEndpoints.cs`）
- **存储路径**：`<DataDir>/sessions.json`（通过 `ServerOptions.ResolveDataDir()` 获取，与 `server-settings.json` 同目录）。
- **安全格式**：仅持久化 `{ sessions: [{ tokenHash: "<sha256-hex>", createdAt, expiresAt }] }`，**绝不落盘明文令牌**；写入采用临时文件 + `RestrictToCurrentUser` / Unix `0600` + `File.Move(overwrite: true)` 原子替换。
- **生命周期**：
  - 启动加载：读取 `sessions.json`，过滤已过期条目，内存缓存按 `tokenHash` 索引。
  - 登录签发：生成 32 字节随机令牌返回给 Cookie，计算 SHA-256 存入内存并原子落盘。
  - 校验：对 Cookie 令牌计算 SHA-256 查表，过期则剔除并落盘。
  - 退出登录（`POST /api/auth/logout`）：吊销当前令牌哈希并落盘。
  - 修改密码（`POST /api/auth/change-password`）：注入 `SessionStore`，调用 `RevokeAll()` 清空所有持久化会话并落盘（当前操作者行为见第 9.4 节 Q1 裁定）。

---

## 9. 分阶段实施、自检、测试与待裁定问题

### 9.1 分阶段实施表（每阶段提交一次，阶段性零测试）
| 阶段 | 内容范围 | 阶段自检方式（对照 WPF） |
|---|---|---|
| **Stage 0** | **基础设施**：`extract_pcl_icons.py` + `pcl-icons.svg` + `icons.js`；`app.css` `PclAnimation` 曲线与组件动效令牌；`SessionStore` 持久化 + `RevokeAll`；Server 三端登录小工具打包配置与下载接口 | 核对 25 个 `PclIcon*` 与 MDL2 图标渲染完整；核对 `sessions.json` 仅存哈希；`node --check` 门禁 |
| **Stage 1** | **图库合并视图 + 待传/统计口径对齐**：替换 `7dedb76` 单根过滤为 `LibraryId` 合并查询；每项携带 `rootId` 与 `availability`；选择器按库语义；离线根徽章与横幅；待传跨根解析与统计逻辑去重 | 对照 WPF：E:+D: 同库合并显示、缩略图按所属根解析不落空、离线根有标记且不影响在线根、统计与待传数与 WPF 一致；`node --check` |
| **Stage 2** | **备份页框架级移植 + 无线接收运行时修复**：左栏 290px + 3 段 Tab 图标 + 3 套 Hero 悬停菜单 + Modal 2/8/9/无线范围/无线日志/设备历史详情弹窗 + 右栏概况/记录重排 + 任务中心抽屉动效 + 无线 WS 实时推送/Offer 弹窗/进度显示/`UseArchive` 联动 | 逐条对照 WPF 备份页点击路径（点哪里出什么弹窗、悬停出什么菜单、无线来电弹窗与传输状态反馈）；`node --check` |
| **Stage 3** | **同步页全面对齐**：移除书签小工具换三端下载区；Google 相册严格三段式；同步到 iPhone 完整框架（含步骤 2 卡）；同步到 Android 完整框架（含固定目录与连通性测试） | 对照 WPF 同步页三子页截图与 XAML，逐项核对卡片顺序、默认折叠态、预计行与按钮流转；`node --check` |
| **Stage 4** | **设置页对齐与细节修复**：移除设置页 Android FTP 卡；修复 `settings-view.js` 两处旧 store 调用；7 子页与卡片/选项顺序对齐 WPF；自检回收卡固定高度内滚动；同步目录维护行补齐设备名与等价/缺失数；更多页失败态提示与重试 | 逐子页对照 WPF 设置页顺序与交互；验证更多页离线失败有提示与重试、同步目录行字段完整；`node --check` |
| **Stage 5** | **全站文案审计与三语收口**：清理重复 `web-overlay` 键回链 WPF `StringResources`；逐页核对 `data-i18n` 与 `t()`；统一 Web 独有键措辞；运行 `sync_web_locales.py --check` | 三语切换逐页巡检零英文/键名泄漏、零遮蔽键；`node --check` |

### 9.2 最终综合测试安排（全部阶段完成后一次执行）
1. `python tools/extract_pcl_icons.py --check` 与 `python tools/sync_web_locales.py --check`。
2. `node --check` 覆盖 `src/PicHarbor.Server/wwwroot/` 下全部 `.js` 文件（0 失败）。
3. 全解决方案构建（`PicHarbor.sln`）+ 跨平台构建（`PicHarbor.CrossPlatform.slnf`），0 错误。
4. 全量测试套件运行（`PicHarbor.Tests`、`PicHarbor.VaultTests`、`PicHarbor.AppServices.Tests`、`PicHarbor.Server.Tests`、`PicHarbor.SafetyTests`），包含本轮新增的自动化单测：
   - 会话持久化与重启存活、退出/改密吊销测试；
   - 登录小工具下载接口（本地存在返回文件、缺失 302 回退 GitHub Releases）测试；
   - 图库多根合并查询、每项 `rootId` 解析与离线根标记测试；
   - Web 前端静态资产与 locale 键完整性检查测试。

### 9.3 主要风险与缓解
- **合并视图与现有 API 兼容**：`gallery-view.js` 与 `LibraryEndpointsTests` 部分既有断言基于 `libraryId = rootId`。缓解：当传入的 `libraryId` 是某个 `rootId` 时自动解析其所属逻辑库，保证旧测试与书签 URL 平滑过渡。
- **跨平台登录小工具本地缺失**：Windows 开发机上默认只有 `windows/dist/picharbor-login-helper.exe`，macOS/Linux 产物由 CI 生成。缓解：`.csproj` 条件打包，下载接口自动检测文件是否存在，缺失即优雅回退至 GitHub Releases 下载页。
- **无线接收真实手机联调**：单测可覆盖 `LinkHost` 模拟 Offer 与 WS 广播，真实手机端扫码/发送仍需在验收阶段做一次真机实测。

### 9.4 待 Yuto 裁定的问题清单
1. **Q1（修改 Web 登录密码后的当前会话）**：调用修改密码吊销全部历史会话后，当前正在操作的浏览器是 **（推荐）自动为其签发新会话保持在线，仅踢出其它设备**，还是连同当前浏览器一并退出要求重新登录？
2. **Q2（设置页「高级设置」默认折叠）**：WPF 设置页的备份/图库/云同步三个子页均有「高级设置」分割栏且**默认折叠**（点击展开）；Web 是否 **（推荐）原样对齐默认折叠**，还是保持全部展开？
3. **Q3（非备份页收到手机无线传输请求时的提醒方式）**：WPF 收到手机传入请求会自动切到备份页并弹出确认窗；Web 是 **（推荐）在任意页面直接弹出传入确认弹窗（不强制跳走当前浏览位置）**，还是像 WPF 一样强制切回备份页？
4. **Q4（图库多独立库切换器）**：当用户只拥有 1 个逻辑库（哪怕跨 E:+D: 多块盘）时，图库页是否 **（推荐）按 WPF 隐藏库切换器直接展示合并视图**，仅在存在 2 个及以上独立 `LibraryId` 时显示库切换器？
5. **Q5（登录小工具发布包策略）**：Server 本地构建只带当前平台已编译产物、缺失平台回退 GitHub Releases；在 CI 正式发布 Server 压缩包时，是否 **（推荐）由发布工作流拉取 `login-helper.yml` 三端产物一起打进 Server 包的 `login-helper/` 目录**？
