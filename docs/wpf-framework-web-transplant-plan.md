# PicHarbor WPF 框架向 Web 前端纯粹移植方案

> **文档状态**：研究与方案设计（当前分支 `refactor/appservices-stage1`，本回合不写实现代码）  
> **目标**：彻底放弃当前 Web v2 前端（`src/PicHarbor.Server/wwwroot/`），以已打磨成熟的 WPF 桌面端（`src/PicHarbor.Gui` + `src/PicHarbor.AppServices`）为架构蓝本，将 WPF 的信息架构、状态与命令模型、页面语义与交互一致性完整移植到 Web 前端；视觉沿用 Style C「桌面工具风」与深色模式，后端已完成能力保留并补齐缺口。  
> **红线**：不改 `main` 分支；不改 WPF 的 XAML 与 `StringResources.*.xaml`；不触碰真实账号/密钥/用户数据；PicHarbor 绝不自建本地清理/删除照片功能（释放空间走 Google Photos 官方功能）。

---

## 1. WPF 框架的解剖：优秀架构要素与代码依据

通读 `src/PicHarbor.Gui`（117 个源码文件）与 `src/PicHarbor.AppServices`（39 个跨平台应用服务文件）后，WPF 版之所以体验扎实、结构清晰，核心不在于 WPF 控件外观，而在于以下 **7 项框架层设计**：

### 1.1 顶层壳层与一致的两栏空间骨架
- **单一主窗口 + 顶栏 4 主 Tab**：`src/PicHarbor.Gui/MainWindow.xaml:57-134` 定义了 48px 顶栏，左侧品牌标识、居中 4 个胶囊主 Tab（`备份` / `图库` / `云同步与回传` / `设置`，对应 `SelectedTabIndex` `0..3`）、右侧状态动作（锁定/最小化/关闭）。
- **页面统一两栏结构**：主体区 `MainWindow.xaml:139-2578` 下四个页面均采用「左侧导航/控制栏 + 右侧主画布」：
  - 备份页（Tab 0）：左侧 `290px` 设备 Hero 面板（顶部 `[iPhone | FTP | 无线配对]` 三段切换，中部设备态与悬停微操作，底部主行动按钮）+ 右侧画布（`存储与概览` / `状态与设备历史`）。
  - 图库页（Tab 1）、云同步页（Tab 2）、设置页（Tab 3）：左侧 `220px` 分类/子页导航栏 + 右侧主工作区。
- **右下角浮动任务中心（含场景避让规则）**：`MainWindow.xaml:3578-3687` 与 `MainViewModel.cs:111-118` 定义了悬浮球 `ShowTaskBall` 与抽屉面板 `TaskManagerOverlay`。核心语义：`SelectedTabIndex != 1 && (SelectedTabIndex == 0 || HasVisibleTaskCard)`——**图库页（Tab 1）是纯浏览场景，悬浮球严格隐藏**；备份页常驻；其余页仅在有可见任务卡片时浮现。
- **统一层级模态栈**：`MainWindow.xaml:2580-3576` 与 `Controls/PclModalHost.cs:15-120` 统一管理所有弹窗（范围选择、统一待传列表、传输明细表、重命名、Android FTP 配置、预览灯箱），并由 `MainViewModel.IsAnyModalOpen`（`MainViewModel.cs:737-748`）汇总模态状态。

### 1.2 单一协调者（Shell Store）+ 常驻挂载的导航状态模型
- **中央协调者**：`src/PicHarbor.Gui/ViewModels/MainViewModel.cs`（1,717 行）是全应用唯一的壳层状态中心，预先实例化全部 11 个子 ViewModel（`BackupVM`、`AndroidBackupVM`、`IPhoneSyncVM`、`AndroidSyncVM`、`GooglePhotosVM`、`StatusVM`、`SearchVM`、`ReorganizeVM`、`SyncFolderMaintenanceVM`、`SettingsVM`、`Wireless`，见 `MainViewModel.cs:144-164`）。
- **五个正交整型状态轴**：导航完全由 5 个状态值驱动（`MainViewModel.cs:52-65`）：
  - `SelectedTabIndex`（0 备份 / 1 图库 / 2 云同步 / 3 设置）
  - `SelectedDeviceIndex`（0 iPhone / 1 Android FTP / 2 无线配对）
  - `BackupSubTabIndex`（0 概览 / 1 状态与历史）
  - `SyncSubTabIndex`（0 Google Photos / 1 回传 iPhone / 2 回传 Android）
  - `SettingsSubTabIndex`（0 备份 / 1 图库与选择 / 2 云同步与回传 / 3 内置工具 / 4 安全 / 5 其他）
- **常驻挂载、切换不销毁**：所有页面通过 `Visibility` 切换而非路由销毁重建（`MainWindow.xaml:144-154` 等），切 Tab 后图库滚动位置、筛选条件、表单草稿、任务进度全部无损保留；`Controls/PclPageHost.cs:17-100` 在可见性变化时提供统一轻量的入场过渡。

### 1.3 命令系统与拉取式集中任务注册表
- **声明式命令**：全工程基于 `CommunityToolkit.Mvvm`（`[ObservableProperty]`、`[RelayCommand]`、`CanExecute`、`NotifyCanExecuteChangedFor`），按钮可用态与异步执行态天然绑定，无手工禁用/恢复按钮的散落代码。
- **UI 无关的任务注册表**：`src/PicHarbor.AppServices/Main/TransferTaskRegistry.cs:10-254` 与 `ITransferTaskRegistry.cs` 把 5 类长任务（`"iphone-backup"`、`"android-backup"`、`"google"`、`"iphone-sync"`、`"android-sync"`）抽象为统一的快照拉取模型：
  - 汇总全局状态：`IsAnyRunning`、`HasVisibleCard`、`TotalSpeedText`、`TotalRemainingFilesText`。
  - 统一的卡片生命周期：`JustStarted` 时自动展开任务中心一次（`MainViewModel.cs:1416`）；结束后卡片保留在抽屉中直到用户显式 `Dismiss(key)`（`TransferTaskRegistry.cs:199-225`）。
  - 优雅暂停语义：基于 `TransferPauseGate`（`MainViewModel.cs:1331-1342`），区分「正在暂停（等待当前文件完成）」与「已暂停」，不粗暴中断半截文件。
- **统一设备监听与防抖原语**：`AppServices/Main/DeviceMonitorService.cs:10-162` 以 `2s 轮询 + 1s 超时 + Interlocked 防重入` 监测设备；`AppServices/Threading/DebouncedAction.cs` 为范围勾选提供 300ms 线程安全防抖。

### 1.4 跨页面单一事实源与一致性规则
WPF 的高质量体验来自严格的“改一处、全应用同步”不变量：
1. **唯一归档根**：`MainViewModel.DestinationPath`（`MainViewModel.cs:136-137, 579-604`）变更时通过 `SyncDestinationPath()` 同步到全部 10 个子 VM + Wireless + AppLock，并自动触发统计、磁盘空间、搜索列表与 DB 指标刷新。
2. **唯一待传列表**：`MainViewModel.UnifiedManualSelectedItems`（以 `IPhoneSyncVM.ManualSelectedItems` 为主源，`MainViewModel.cs:99, 341-348`）在图库中勾选后，实时同步至 iPhone 回传、Android 回传与 Google Photos 同步三个消费端。
3. **统一子目录范围树**：`AppServices/Scope/SubfolderTreeService.cs:12-235` + `ViewModels/SubfolderNodeViewModel.cs` 提供三态勾选树与 SQLite `TransferJournal` 持久化，被三个同步/回传页共享。
4. **跨页参数实时联动**：`MainViewModel.cs:204-246` 双向同步 `AndroidBackupVM ↔ AndroidSyncVM` 的 FTP 连接参数；将 `SettingsVM` 中的 Google 代理、线程、超时、自动重试、画质、跳过同名、Live 策略变更实时推送给 `GooglePhotosVM`。
5. **跨页直达回调**：各子 VM 通过 `NavigateToSettingsAction` / `NavigateToSearchAction`（`MainViewModel.cs:183-192`）直达目标主 Tab 与子 Tab（例如 Google 页点代理设置直达「设置 → 云同步与回传」）。

### 1.5 图库早已采用 Web 渲染引擎（可直接复用）
- `Controls/PclGalleryWebControl.xaml.cs`（2,676 行）通过 WebView2 承载 `src/PicHarbor.Gui/WebAssets/gallery/`（`sweet-album.js`、`thumbnail-loader.js`、`gallery.js`），后端由 `AppServices/Search/SearchSessionService.cs`（1,000 条分页批加载）与 `SearchQueryService` 驱动。
- `PicHarbor.Server.csproj:24-27` 与 `PicHarborServerApp.cs:90-98` **已经**把 `WebAssets/gallery` 挂载在 `/gallery-assets`。移植图库时无需重写虚拟滚动瀑布流，直接复用 `SweetAlbum` + `thumbnail-loader.js` 即可保留 WPF 的浏览手感。

### 1.6 设置体系与三语动态本地化
- **持久化**：`Config/AppSettings.cs:8-270` 采用临时文件原子替换写入 JSON，并用 DPAPI 加密敏感凭证。
- **三语唯一事实源**：`Resources/StringResources.{zh-CN,en-US,zh-HK}.xaml` 各 1,206 行，100% 键对齐；`Util/LocalizationService.cs:74-161` 切换语言时先挂载 `zh-CN` 作兜底再覆盖目标语言，再通过 `MainViewModel.ApplyLanguageToViewModels()`（`MainViewModel.cs:372-394`）刷新所有动态格式化文案与下拉项。

### 1.7 克制的错误与进度反馈体系
- 无全局泛滥的 Toast 轰炸；反馈分层清晰：
  - **常驻/过程进度**：集中收口在右下角任务中心卡片（速度、剩余数、阶段、暂停/停止）。
  - **可操作结果**：共享传输明细模态框 `DetailModal`（`MainViewModel.cs:686-735`），支持查看「已复制 / 已跳过 / 失败」逐项记录，并对 Google 失败项提供一键「重试失败项」。
  - **内联状态提示**：`PclHint` 仅在异常、缺前提或完成汇总时出现，无多余解释性长文案。

---

## 2. Web 前端移植方案

### 2.1 技术选型与工程结构原则
- **零构建原生 ES Modules（Vanilla JS + CSS）**：延续 `PicHarbor.Server` 零 Node 构建链的优势，不引入 React/Vue/打包器，直接以 `<script type="module" src="/js/main.js"></script>` 组织清晰模块，避免旧版 `app.js` 1,370 行单文件面条化。
- **视觉沿用 Style C**：完整保留 `wwwroot/app.css:1-208` 的 Style C 桌面工具风 CSS 变量、浅色/深色主题（`prefers-color-scheme` + `data-theme` 显式切换 + 首屏防闪烁脚本）和紧凑字体/边框密度。
- **编码与 UI 纪律**：
  - 代码直截了当，信任 `ShellStore` 与 API 契约的内部不变量，只在真实边界（用户输入、HTTP 错误、WebSocket 断线）做校验与处理。
  - UI 极简：删去旧 Web v2 中冗余的说明段落、装饰性徽章、重复状态文案；文字仅出现在标签、操作按钮、真实状态值与需要用户决策的边界提示处。

推荐目录布局（替换现有 `src/PicHarbor.Server/wwwroot/`）：

```text
wwwroot/
├── index.html                  # 壳层骨架（认证遮罩 + 顶栏 + 4 常驻主屏 + 任务球/抽屉 + 模态栈 + 灯箱）
├── app.css                     # Style C 视觉 Token + 深色模式 + WPF 两栏/任务抽屉/模态布局样式
├── locales/
│   ├── zh-CN.json              # 由 WPF StringResources.zh-CN.xaml 生成 + 极少 Web 专属键
│   ├── en-US.json              # 同上
│   └── zh-HK.json              # 同上
└── js/
    ├── main.js                 # 启动入口（i18n -> auth check -> ShellStore init -> WS connect）
    ├── i18n.js                 # 三语加载、浏览器语言默认、{0} 格式化、DOM 刷新与订阅通知
    ├── api.js                  # 统一 fetch 封装（credentials: same-origin, 401 自动切登录态）
    ├── shell-store.js          # 等价 MainViewModel：导航轴、主归档根、待传集合、设备态、模态栈
    ├── task-registry.js        # 等价 TransferTaskRegistry：WS 进度订阅、5 通道任务卡片、ShowTaskBall
    ├── views/
    │   ├── backup-view.js      # Tab 0：左 Hero 面板（iPhone/FTP/配对）+ 右侧概览与设备历史
    │   ├── gallery-view.js     # Tab 1：桥接 /gallery-assets/sweet-album.js + 筛选栏 + 灯箱
    │   ├── sync-view.js        # Tab 2：Google Photos + iPhone 回传 + Android 回传
    │   └── settings-view.js    # Tab 3：6 子页（备份/图库/云同步/工具/安全/其他）
    └── components/
        ├── task-dock.js        # 右下角悬浮球 + TaskManager 抽屉 + 明细表模态框
        ├── scope-tree.js       # 等价 ScopeFolderTreeControl（三态子目录树）
        ├── manual-modal.js     # 等价 UnifiedManualModal（统一待传列表管理）
        └── lightbox.js         # 全屏灯箱（图片/HEIC 大图/Live 播放/视频/胶片条/属性侧栏）
```

### 2.2 框架要素逐项承接矩阵

| WPF 框架要素 | 移植策略 | Web 前端承接方式 |
|---|---|---|
| **顶栏 4 主 Tab + 两栏布局** (`MainWindow.xaml`) | **原样搬结构，Style C 适配视觉** | 顶栏 42px 渐变条：左品牌、中 4 胶囊 Tab（`TabBackup`/`TabGallery`/`TabSync`/`TabSettings`）、右主题切换 + 登出。主体区统一左栏（备份页 260px Hero 栏；其余页 204px 子导航）+ 右主画布；窄屏（≤820px）左栏抽屉化。 |
| **5 正交导航状态轴 + 常驻挂载** (`MainViewModel.cs:52-65`) | **原样搬状态模型 + 补 URL Hash** | 4 个 `<section class="screen">` 始终挂载，通过 `.hidden` 切换；`ShellStore` 维护 5 个状态轴并单向同步到 `location.hash`（如 `#/gallery`、`#/sync/google`），切页保留滚动位、筛选条件与输入态。 |
| **中央协调者 `MainViewModel`** | **原样搬** | `shell-store.js` 单例，基于原生 `EventTarget` 发布细粒度事件（`nav`、`root`、`pending`、`device`、`settings`、`googleAuth`、`modal`、`lang`），各视图模块订阅所需事件，彻底消灭跨模块直接操作 DOM。 |
| **命令与 `CanExecute`** (`CommunityToolkit.Mvvm`) | **等价转换** | 按钮动作通过轻量的 `runCommand(btn, asyncFn)` 包装：自动加锁防重入、禁用态同步、捕获边界错误并回写对应内联提示位。 |
| **浮动任务球 + `TransferTaskRegistry`** | **原样搬语义** | `task-registry.js` 消费 `/api/ws/progress`（断线指数退避重连 + 重连后拉取 `/api/tasks` 校准）；严格执行 `ShowTaskBall = tab !== 'gallery' && (tab === 'backup' || hasVisibleCard)`；`JustStarted` 首次自动展开抽屉，结束后保留卡片直至 `Dismiss`。 |
| **唯一归档根联动** (`SyncDestinationPath`) | **原样搬** | `ShellStore.primaryRootId` 变更（通过 `/api/settings/primary-root`）时，自动广播刷新备份概览、磁盘空间、图库列表、Google 子目录树与预估。 |
| **统一待传列表** (`UnifiedManualSelectedItems`) | **原样搬** | `ShellStore.pendingKeys`（与后端持久化待传表同步），图库卡片悬停/右键切换待传状态，同步页与回传页实时读取并共享同一个 `manual-modal.js` 管理弹窗。 |
| **图库引擎 (`PclGalleryWebControl`)** | **等价转换桥接层** | 直接复用 `/gallery-assets/sweet-album.js` 与 `thumbnail-loader.js`；用 HTTP API (`/api/libraries/{id}/search`, `/thumbnails`, `/items`) 替代 WebView2 `postMessage`；全屏灯箱沿用 Web 端已验证的覆盖层方案（图库底层保持挂载不丢滚动位）。 |
| **三语本地化 (`StringResources.*.xaml`)** | **原样搬键与译文** | 编写构建/同步脚本 `tools/sync_web_locales.py`，直接解析三份 WPF XAML（**不改动 XAML**）生成 `wwwroot/locales/{zh-CN,en-US,zh-HK}.json`，合并极小一份 `web-overlay.<lang>.json`（仅放登录/首次设密码/浏览器下载/API 错误码等 Web 独有键）。默认取 `navigator.language`，设置页支持切换并存 `localStorage`。 |
| **跨页参数联动与直达导航** | **原样搬** | 设置页修改 Google 代理/线程/画质/Live 策略或 FTP 参数后，经 `/api/settings/preferences` 落盘并通知 `ShellStore` 更新对应视图；Google 页「配置代理」直接调用 `ShellStore.navigate('settings', 'sync')`。 |

### 2.3 无法原样搬迁的 Windows 专属能力及 Web 替代

| WPF 专属能力 | 搬不了的原因 | Web 替代方案 |
|---|---|---|
| **Vault / AppLock**（Windows Service + NTFS ACL + Named Pipe） | 强依赖 Windows LocalSystem 服务、NTFS 权限与本地管道 | 沿用服务端已完成的 `ServerPasswordStore`（PBKDF2-SHA256）+ `AuthMiddleware`（`HttpOnly` Cookie）+ 本地首次设密码流程；在「设置 → 安全」提供修改密码与登出。 |
| **Windows 单 exe 自动更新** (`UpdateInstaller` + UAC) | 依赖 Win32 文件锁探测、UAC 提权与自替换 | 在「设置 → 其他」仅保留版本号展示与只读更新检查链接，更新由用户按部署方式（Docker / Tarball / `.app`）执行。 |
| **Windows Shell 集成**（资源管理器定位、默认应用打开、复制文件实体） | 浏览器沙箱无法唤起宿主机文件管理器或写入文件剪贴板 | 替换为「下载原图」（`/api/libraries/{id}/files/...`）、「复制归档相对路径」、浏览器内灯箱/视频播放器直接打开。 |
| **Apple HEIF/HEVC 商店解码器探测** (`AppleCodecProbe`) | 仅面向 Windows Microsoft Store 扩展 | 服务端统一做 HEIC 解码与 Live 图 HEVC 转码缓存（见第 5.2 节），前端彻底移除商店解码器提示。 |
| **同步阻塞式删除重备确认框** (`IDeletedPhotoDecisionPolicy`) | 服务端异步任务不能阻塞等待浏览器模态框返回值 | 改为「设置 → 备份」中的持久化布尔开关 `rebackupDeletedPhotos`，随任务启动参数传入。 |

---

## 3. 现有后端接口与移植后前端的契合点与缺口

### 3.1 已就绪可直接复用的后端能力（契合点）
- **认证与首次设密码**：`/api/health`、`/api/auth/{status,setup,login,logout,session,change-password}`（`Endpoints/AuthEndpoints.cs`）。
- **归档根与基础设置**：`GET /api/settings`、`POST /api/settings/primary-root`、`POST/DELETE /api/settings/roots`（`Endpoints/SettingsEndpoints.cs`）。
- **图库、搜索与 Live 配对**：`/api/libraries`、`/{id}/gallery`、`/{id}/search`、`/{id}/items/{*path}`、`/{id}/files/{*path}`（`Endpoints/LibraryEndpoints.cs`，已内置 `LivePhotoDetector.FindLibraryPairs` 并返回 `isLivePhoto` + `liveVideo`）。
- **缩略图与流式播放**：`/{id}/thumbnails/{*path}?size=sm|md|lg`（区域平均缩放 + 原子磁盘缓存）、`/{id}/stream/{*path}`（HTTP 206 Range，`Endpoints/MediaEndpoints.cs`）。
- **Google Photos 同步接口**：`/api/google-photos/{auth/status,auth/login,auth/logout,proxy,subfolders,estimate}`（`Endpoints/GooglePhotosEndpoints.cs`）与 `POST /api/tasks/google-photos-sync`。
- **任务管理与实时推送**：`/api/tasks/{android-backup,google-photos-sync,iphone-backup}`、`/api/tasks/{id}/{pause,resume,cancel}` 与 `WS /api/ws/progress`（`Endpoints/TaskEndpoints.cs`、`WebSocketEndpoints.cs`）。

### 3.2 后端缺口与需修改清单

| 优先级 | 缺口 / 问题 | 涉及后端位置 | 建议改动 |
|---|---|---|---|
| **P0** | **缺少 iPhone USB 设备探测接口** | `Core/Device/DeviceDetector.cs` 未暴露 HTTP 接口 | 新增 `GET /api/devices/iphone`（返回 `connected`, `deviceName`, `udid`, `productType`, `statusCode`），供备份页左 Hero 面板轮询/手动刷新（对应 `DeviceMonitorService`）。 |
| **P0** | **缺少归档统计与设备历史接口** | `LibraryEndpoints.cs` 无统计接口 | 新增 `GET /api/libraries/{libraryId}/stats`（封装 `TransferJournal` 统计总文件数、总字节数、照片/视频分布、按设备分组的最近备份记录），支撑备份页右侧概览与「状态与历史」子页（对应 `StatusViewModel`）。 |
| **P0** | **缺少偏好设置读写接口** | `ServerSettingsStore.cs:8-12` 仅存密码/主根/根列表/代理 | 扩展 `PersistedServerSettings` 并新增 `GET/PUT /api/settings/preferences`：持久化 `organizeScheme`、`groupMediaByDevice`、`rebackupDeletedPhotos`、`verificationMode`、`autoCompleteLivePair`、`autoCompleteAaeSidecar`、`autoCompleteRawJpg`、Google 上传参数（`threads`/`timeoutSeconds`/`quality`/`skipExistingFilenames`/`liveStrategy`）、Android FTP 默认连接参数（不含明文密码或经 `DataProtector` 保护）。 |
| **P0** | **缺少统一待传列表持久化接口** | 前端目前仅存内存 `Set`，刷新即丢 | 新增 `GET /api/libraries/{libraryId}/pending`、`PUT /api/libraries/{libraryId}/pending`（增量增删/清空），直接复用 `TransferJournal` 中的待传表，与 WPF 共享语义。 |
| **P0** | **缺少 Google 宿主机浏览器登录接口** | `GooglePhotosEndpoints.cs` 仅支持手动提交 `OAuthCookie`/`AuthData` | 新增 `POST /api/google-photos/auth/browser-login`、`GET /api/google-photos/auth/browser-login/status`、`POST /api/google-photos/auth/browser-login/cancel`（仅 `BindMode=local` + 本机回环可用，详见第 5.1 节）。 |
| **P0** | **任务细节与参数透传缺口** | `ServerTaskManager.cs:172-176, 483-485` | ① 将 `StartAndroidBackupRequest` 的 `IncludeScreenshots` / `IncludeHeic` / `GroupByDevice` / `DateFrom` / `DateTo` 透传到 `AndroidBackupFilterOptions`；② `GooglePhotosSync` 接入真实暂停/续传或显式标 `supportsPause: false`（修复当前只改状态位却未暂停上传的问题）；③ 新增 `GET /api/tasks/{taskId}/items` 返回已复制/已跳过/失败明细，并在 `ServerTaskStatus` 补充 `speedBytesPerSecond` 与 `supportsPause` 字段，支撑任务中心明细弹窗与 Google 失败项重试。 |
| **P0** | **HEIC 内置解码、视频封面与 HEVC 转码缓存** | `IImageThumbnailEncoder.cs:27-80`、`ServerThumbnailService.cs:35-46`、`MediaEndpoints.cs` | 替换仅靠 PATH `heif-convert` 的解码器为捆绑 `libheif`；补齐视频封面缩略图；为 Live 图/HEVC 视频增加 `?compat=h264` 转码缓存（详见第 5.2 节）。 |
| **P0** | **Dockerfile 持久化目录漂移** | `Dockerfile:49-56` | `Dockerfile` 声明了 `VOLUME ["/data/config"]` 却未设置 `PicHarbor__DataDir=/data/config`，导致 `server-settings.json` 与 `google-photos-auth.dat` 落入容器内 `~/.local/share/PicHarbor/server`、重建容器丢失。补上 `ENV PicHarbor__DataDir=/data/config`。 |
| **P1** | **缺少 Android FTP 局域网发现与相册列举** | `Core/Android/AndroidDeviceDetector.cs`、`AndroidAlbumDiscovery.cs` 未暴露 | 新增 `POST /api/android/discover` 与 `POST /api/android/albums`，免去用户手填 IP 与相册路径。 |
| **P1** | **缺少回传 iPhone / Android 任务端点** | `ServerTaskKind` 仅 3 种，缺回传 | 扩展 `ServerTaskKind` 增加 `IPhoneSync`、`AndroidSync`，接入 `Core/iPhone/IPhoneSyncEngine.cs` 与 `Core/Android/AndroidSyncEngine.cs`，解除云同步页对应子页的占位禁用态。 |
| **P2** | **缺少无线配对（WirelessLink）与维护工具接口** | `Core/Link/LinkHost.cs`、`Core/Reorganize`、`Core/Storage/LibraryMaintenanceService.cs` 未暴露 | 按需新增无线配对启停/二维码接口（支撑备份页第 3 分段「无线配对」）及设置页「内置工具」子页接口（目录重整理、图库自检、重复副本回收与恢复、DB 指标）。 |

---

## 4. 实施顺序与分轮计划

每轮严格控制在可独立验收的垂直切片内，避免大爆炸重写：

| 轮次 | 目标与交付内容 | 验证方式 |
|---|---|---|
| **Round 0：基础设施与红灯清理** | 1. 修复 Linux 跨平台测试（见第 6 节）与 `Dockerfile` `PicHarbor__DataDir=/data/config`。<br>2. 新增 `tools/sync_web_locales.py`，从 WPF `StringResources.*.xaml` 生成 `wwwroot/locales/*.json`（保留 `web-overlay` 少量 Web 键）并加入单元测试检验与 XAML 的键覆盖一致性。 | Linux 下 `dotnet test PicHarbor.CrossPlatform.slnf --filter "Platform!=Windows&Category!=E2E"` 全绿；三语 JSON 键全量一致且无外部 CDN 引用。 |
| **Round 1：新壳层骨架 + 状态中心 + 设置页** | 1. 废弃旧 `wwwroot/index.html` 与 `app.js`，搭建 `js/shell-store.js`、`api.js`、`i18n.js`、4 主 Tab 常驻挂载骨架与 Style C 深浅主题。<br>2. 落地认证/首次设密码遮罩与「设置」页（备份根与偏好、图库、云同步参数、安全、语言与关于）。<br>3. 补齐后端 `GET/PUT /api/settings/preferences`。 | 更新并跑通 `WebFrontendTests`；手动/无头浏览器验收 4 Tab 切换、URL Hash、深浅色切换、三语切换、归档根增删切主根与偏好持久化。 |
| **Round 2：图库页移植 + HEIC/HEVC 媒体后端** | 1. 移植「图库」页：桥接 `/gallery-assets/sweet-album.js` + `thumbnail-loader.js`，实现筛选/搜索/排序/分类、统一待传列表（含后端持久化接口）、全屏灯箱（大图/Live 播放/视频/胶片条/属性栏）。<br>2. 服务端落地 `libheif` 捆绑解码、视频封面提取与 Live 图 HEVC -> H.264 转码缓存。 | `ThumbnailEndpointTests` / `VideoStreamingAndCachingTests` 覆盖 HEIC 解码与 H.264 转码缓存；实测切出图库再切回滚动位无损、Live 图悬停/长按流畅播放、任务球在图库页严格隐藏。 |
| **Round 3：备份页 + 集中任务中心** | 1. 后端补齐 `/api/devices/iphone`、`/api/libraries/{id}/stats`、`ServerTaskManager` 参数透传与 `/api/tasks/{id}/items`；P1 补 `/api/android/{discover,albums}`。<br>2. 前端移植「备份」页（左 Hero 面板 + 右侧概览与设备历史）与右下角 `task-dock.js`（WS 实时推送、首次启动自动展开、暂停/继续/取消、Dismiss、明细表模态框）。 | `BackupTaskEndpointsTests` / `WebSocketProgressTests` 全绿；端到端跑通 Android FTP 备份与 iPhone 备份状态流，验证暂停/取消与明细弹窗。 |
| **Round 4：云同步与回传页 + Google 宿主机登录** | 1. 后端落地 Google 宿主机独立浏览器登录（CDP 读取 `oauth_token` + 自动换取 `auth_data` + 清理临时目录，详见 5.1）。<br>2. 前端移植「云同步与回传」页（Google Photos 完整流程 + 失败项重试 + 无头模式粘贴兜底；按 P1 进度接入 iPhone/Android 回传）。<br>3. 按 P2 需求补齐无线配对与设置页「内置工具」。 | 本地桌面模式（Win/macOS/Linux）验证一键弹窗登录并自动关闭清理；`BindMode=server` / `PICHARBOR_NO_BROWSER=1` 验证自动降级粘贴兜底且拒绝远端触发浏览器；全量测试回归通过。 |

---

## 5. 两个专项技术评估

### 5.1 专项 A：Google 登录——Server 宿主机独立浏览器窗口自动提取 `oauth_token`

#### 背景与 WPF 等价性
WPF 在 `src/PicHarbor.Gui/GoogleLoginWindow.xaml.cs:30-258` 中内嵌 WebView2 打开 `https://accounts.google.com/EmbeddedSetup`，支持配置代理，通过监听导航与轮询 `CookieManager` 捕获 `HttpOnly` 的 `oauth_token` Cookie，随后调用 `GooglePhotosSyncEngine.TestAuthAsync` 经 `gpmc` 换取可长期复用的 `auth_data`（master token）。

#### 推荐实现路径：宿主机 Chromium 系浏览器 + 临时 Profile + Chrome DevTools Protocol (CDP)
**不建议读浏览器磁盘 SQLite `Cookies` 文件**——Windows Chrome/Edge 使用 DPAPI + v20 App-Bound Encryption、macOS 使用 Keychain、Linux 使用 Secret Service 加密 Cookie，跨平台离线解密极其脆弱且易触发系统钥匙串弹窗。

推荐方案由 `PicHarbor.Server` 直接拉起宿主机已安装的 Chromium 系浏览器（Chrome / Edge / Chromium / Brave），通过 **本地 CDP WebSocket** 直接读取内存中的明文 Cookie：

1. **浏览器发现**：按 OS 扫描固定安装路径与 `PATH`：
   - Windows：Microsoft Edge（系统内置，近 100% 覆盖）、Google Chrome、Brave、Chromium。
   - macOS：`/Applications/Google Chrome.app`、`Microsoft Edge.app`、`Brave Browser.app`、`Chromium.app`。
   - Linux 桌面：先检测 `DISPLAY` 或 `WAYLAND_DISPLAY` 非空，再查 `google-chrome`、`microsoft-edge`、`chromium`、`chromium-browser`、`brave-browser`（含 `/snap/bin` 与 Flatpak 入口）。
2. **启动参数（关键防风控与隔离细节）**：
   - `--user-data-dir=<tempProfileDir>`：每次登录创建独立临时目录（权限 `0700`；Linux 下建在 `$HOME/.cache/picharbor/google-login-<id>` 而非 `/tmp`，兼容 Snap/Flatpak 沙箱）。同时满足 Chrome 136+ 要求「启用 `--remote-debugging-port` 必须使用非默认用户数据目录」的硬限制。
   - `--remote-debugging-port=0`：由浏览器随机分配本地空闲端口并写入 `<tempProfileDir>/DevToolsActivePort`（避免端口冲突）。
   - `--app=https://accounts.google.com/EmbeddedSetup` + `--window-size=480,720`：呈现干净的独立应用窗口，体验最接近 WPF `GoogleLoginWindow`。
   - `--no-first-run --no-default-browser-check`；若配置了代理则复用 `GooglePhotosSyncEngine.BuildWebView2ProxyArguments(proxy)` 传入 `--proxy-server=...`。
   - **禁止传递 `--enable-automation` 或 `--headless`**，保持真实浏览器指纹，避免触发 Google 的 `"This browser or app may not be secure"` 拦截。
3. **CDP 捕获与授权交换（纯 .NET 原生实现，零外部大依赖）**：
   - Server 等待 `<tempProfileDir>/DevToolsActivePort` 生成（超时 10s），读取端口与浏览器 WebSocket 路径，用 .NET 内置 `ClientWebSocket` + `System.Text.Json` 连接 `ws://127.0.0.1:<port><wsPath>`（无需捆绑 Playwright/Puppeteer）。
   - 每秒发送 CDP `Storage.getCookies`（或 `Network.getAllCookies`）查询 `name == "oauth_token"` 且值非空的 Cookie；同时可监听目标页 URL 是否含 `oauth_token=`。
   - 一旦捕获 `oauth_token`：立即调用既有 `IGooglePhotosEngine.TestAuthAsync` 完成 master token 交换并写入 `GooglePhotosCredentialStore` -> 发送 CDP `Browser.close` -> 若 2s 未退出则 `Process.Kill(entireProcessTree: true)` -> `finally` 递归删除 `<tempProfileDir>`。
4. **前端交互流**：
   - `GET /api/google-photos/auth/status` 新增 `browserLoginAvailable: bool`（仅当 `BindMode == local`、`!PICHARBOR_NO_BROWSER`、非无头环境、且检测到可用 Chromium 系浏览器时为 `true`）。
   - 桌面本地模式：展示主按钮「打开 Google 登录窗口」，点击调 `POST /api/google-photos/auth/browser-login`，前端轮询状态（或收 WS 事件）直至完成并刷新账号邮箱；保留折叠态「手动粘贴凭证」作兜底。
   - 无头 NAS / Docker 模式（`BindMode=server` 或非本机回环请求）：`browserLoginAvailable = false`，后端接口直接返回 `403 BROWSER_LOGIN_DISABLED`，前端直接展示现有手动粘贴 `oauth_token` / `auth_data` 兜底（无冗余提示）。

#### 跨平台可行性与风险矩阵

| 运行环境 | 可行性 | 已知风险与缓解措施 |
|---|---|---|
| **Windows 桌面本地** | ★★★★★ | 系统预装 Edge，几乎零缺失；Edge/Chrome 在 `Kill(entireProcessTree: true)` 后可能有短暂文件句柄占用，清理 `<tempProfileDir>` 做 3 次短暂重试即可。 |
| **macOS 桌面本地** | ★★★★☆ | 仅装 Safari 的用户无 CDP 支持 -> `browserLoginAvailable` 自动回退为 `false` 并直接展示手动粘贴兜底；若已装 Chrome/Edge 则开箱即用。 |
| **Linux 桌面本地** | ★★★★☆ | 需检查 `DISPLAY`/`WAYLAND_DISPLAY` 防止 SSH 场景误触发；Snap 版 Chromium 不能访问 `/tmp` 下的自定义 profile -> 临时目录放 `$HOME/.cache/picharbor/`。 |
| **Docker / 无头 NAS** | N/A（走兜底） | **硬安全边界**：复用 `ISetupOriginChecker.IsLoopback` 校验请求来源 + `!options.IsWideBind`，杜绝局域网/公网用户远程在宿主机拉起浏览器；全程保留现有粘贴兜底。 |

---

### 5.2 专项 B：HEIC/HEVC——服务端捆绑 libheif 与 Live 图 HEVC 转码缓存

#### 1) HEIC 解码：从脆弱的 `CliHeicDecoder` 升级为内置 `libheif` 原生库
- **现状问题**：`src/PicHarbor.Server/Media/IImageThumbnailEncoder.cs:27-80` 依赖外部进程 `heif-convert` 且每张图落盘一次临时 PNG，桌面发布产物未附带它，Windows/macOS 环境下 HEIC 缩略图直接 `415`。
- **推荐实现路径**：
  - 保留 `IHeicDecoder` 抽象，新增 `LibHeifNativeDecoder : IHeicDecoder`（或直接输出 RGBA 像素供 `StbThumbnailEncoder` 缩放编码，省去 PNG 编解码中间步骤），通过轻量 P/Invoke 调用 `libheif` C API（`heif_context_alloc` -> `heif_context_read_from_file` -> `heif_context_get_primary_image_handle` -> `heif_decode_image(..., heif_colorspace_RGB, heif_chroma_interleaved_RGBA)`），**单张解码内存直通、无子进程开销、无临时文件**。
  - 利用 `NativeLibrary.SetDllImportResolver` 按顺序解析原生库：① `<AppContext.BaseDirectory>/native/<rid>/`（随桌面产物分发） -> ② 系统库路径（Docker `libheif1` / Homebrew / 发行版系统库）；极端情况下仍可保留 `CliHeicDecoder` 作最后兜底。
  - 缩略图预设补充 `xl`（如 2048px）或大图解码端点，让灯箱查看 HEIC 原图时不再被限制在 `lg=960px`。
- **多平台打包方式**：
  - 仅编译/捆绑 **解码器**（`libheif` + `libde265`，禁用 `x265`/`aom`/`rav1e` 编码器），各平台体积仅约 **2–3 MB**：
    - `win-x64`：`native/win-x64/{libheif.dll, libde265.dll}`，随 `publish-server.ps1` 复制到发布目录。
    - `osx-arm64` / `osx-x64`：`native/<rid>/{libheif.dylib, libde265.dylib}`，构建期用 `install_name_tool` 修正 `@loader_path/libde265.dylib`，随 `package-macos-app.sh` 统一 `codesign --force --deep --sign -`。
    - `linux-x64` tarball：`native/linux-x64/{libheif.so.1, libde265.so.0}`（`RPATH=$ORIGIN`），随 `package-linux-tarball.sh` 放入 `bin/native/linux-x64/`。
    - **Docker**：直接 `apt-get install -y --no-install-recommends libheif1`（Debian 官方包自带 `libde265` 插件），无需自编译，`Dockerfile` 可去掉 `libheif-examples`（若不再走 CLI）。
  - *注*：由于 `PublishProfiles/*.pubxml` 开启了 `PublishSingleFile=true`，将 `libheif` 放在二进制同级 `native/<rid>/` 目录比打进单文件自解压更干净，也能避免 macOS ad-hoc 签名与临时解压路径问题。

#### 2) Live 图 HEVC 视频转码缓存（转 H.264 播放）+ 视频封面提取
- **现状问题**：`MediaEndpoints.cs:66-100` 仅直出原始文件，Firefox 与无硬件 HEVC 解码的 Chrome/Linux 无法播放 iPhone Live Photo 的 HEVC `.mov`；同时 `ServerThumbnailService.cs:35-46` 的视频封面生成为空实现（返回 `null` / `415`）。
- **推荐实现路径**：
  - **新增 `VideoTranscodeService`（磁盘缓存 + Single-Flight 去重）**：
    - 缓存路径：`<ThumbnailCacheDir>/transcode/<hash[..2]>/<sha256>.mp4`（缓存键包含 `CacheVersion | fullPath | mtimeTicks | sizeBytes | profile`，原子写入 `.tmp` -> `File.Move`，与 `ServerThumbnailService` 风格完全一致）。
    - 并发去重：用 `ConcurrentDictionary<string, Lazy<Task<CachedVideo>>>` 防止同一视频被多个请求同时重复转码，并限制最大并发转码槽位（如 `SemaphoreSlim(2)`）避免 CPU 打满。
    - 缓存上限管理：默认 2 GB（可配 `PicHarbor:TranscodeCacheMaxBytes`），写入前按最近访问时间（atime/mtime）做轻量 LRU 清理。
  - **快速编码探测与按需转码**：
    - 解析 MP4/MOV `stsd` box（或在转码前用 `ffprobe`）判断视频轨编码：若已是 `avc1`（H.264），直接 `Results.File` 原文件直出（零转码）；若为 `hvc1`/`hev1`（HEVC），调用 `ffmpeg` 转码为广泛兼容的 H.264 MP4：
      ```text
      ffmpeg -y -i <input> -map 0:v:0 -map 0:a:0? \
        -c:v <libx264|libopenh264> -pix_fmt yuv420p -movflags +faststart \
        -preset veryfast -crf 23 -c:a aac -b:a 128k <temp.mp4>
      ```
    - Live Photo 视频仅 1.5–3 秒，单次转码约 **0.2–0.8 秒**，首次播放几乎无感，后续命中缓存直接 HTTP 206 Range 秒开。
    - 同步复用该 `ffmpeg` 能力实现 `LoadVideoPosterAsync`（截取第 0.5 秒单帧缩略图并走 `ServerThumbnailService` 缓存），补齐图库中普通视频无封面的短板。
  - **接口与前端策略**：
    - 扩展 `GET /api/libraries/{libraryId}/stream/{*relativePath}?compat=h264`（保留原 `/stream` 无参数直出原文件）。
    - 前端播放 Live 图/视频时：先检测 `video.canPlayType('video/mp4; codecs="hvc1.1.6.L93.B0"')`，不支持或触发 `MEDIA_ERR_SRC_NOT_SUPPORTED` 时自动切 `?compat=h264`（不弹报错打扰用户）。
  - **FFmpeg 分发策略**：
    - **Docker**：`Dockerfile` 运行阶段直接 `apt-get install -y --no-install-recommends ffmpeg`。
    - **桌面发布产物（4 RID）**：优先查找随包附带的裁剪版静态 `ffmpeg`（`<BaseDir>/native/<rid>/ffmpeg[.exe]`，仅编译 `mov/mp4` demuxer、`hevc/aac` decoder、`libopenh264` 或 `libx264` + `aac` + `mjpeg` encoder、`mp4` muxer，体积约 6–10 MB），其次回落宿主机 `PATH` 中的 `ffmpeg`；若均不可用，则优雅降级为原文件直出。

#### 3) 许可与合规评估
PicHarbor 本身采用 **GNU GPLv3**（见仓库根目录 `LICENSE`）：

| 组件 | 许可证 | 与 PicHarbor (GPLv3) 兼容性 | 合规与专利注意事项 |
|---|---|---|---|
| **libheif** | LGPL-3.0 | 完全兼容 | 动态链接分发，随发布包附带 `LGPL-3.0` 许可声明及版本/源码链接即可。 |
| **libde265** | LGPL-3.0 | 完全兼容 | 仅作 HEVC 解码插件动态链接；注意开源许可不涵盖 HEVC 专利，个人/开源构建与 Docker 系统包风险低，公开大规模商业分发二进制需评估专利政策。 |
| **FFmpeg + libx264（方案 A）** | GPLv3 (`--enable-gpl --enable-version3`) + GPLv2+ | 完全兼容（画质与速度最佳） | 分发预编译静态 `ffmpeg` 二进制时需履行 GPLv3 源码提供义务（在 Release 附带构建脚本与精确源码版本归档）。 |
| **FFmpeg (LGPL) + OpenH264（方案 B）** | LGPL-2.1+ + BSD-2-Clause | 完全兼容（**H.264 专利风险更低**） | Cisco 承担官方预编译 `OpenH264` 二进制的 MPEG-LA 专利费；Docker 镜像直接引用 Debian 官方 `ffmpeg` 包无额外二进制分发负担。建议桌面分发优先评估方案 B 或按需引导下载。 |

---

## 6. 附带小项：Linux 下未标记 `Platform=Windows` 的 Windows 假设测试修复建议

> **说明**：仓库此前在 `0fe2633` 与 `05fbbaa` 中仅给 6 个测试文件补了 `[Trait("Platform", "Windows")]`（`PreflightChecksTests.cs:48`、`LibrarySafetyTests.cs:26`、`LibraryStorageServiceTests.cs:35`、`ExecutableReplacementTests.cs:49`、`PlatformServicesTests.cs:33`、`RemoteRuntimeTests.cs:12`）。当前研究容器环境中 `vstest <-> testhost` 回环 IPC 受阻，以下清单基于对 `PicHarbor.Tests` / `PicHarbor.SafetyTests` / `PicHarbor.AppServices.Tests` / `PicHarbor.Server.Tests` 的逐文件静态审计与源码实证；在 Round 0 实施时，应在标准 Linux Runner 上跑一次 `dotnet test PicHarbor.CrossPlatform.slnf --filter "Platform!=Windows"` 核验并按同一原则一次性收口全量失败项（含文档背景提及的 31 个失败用例）。

**治理原则**：不要“一刀切”全标 `[Trait("Platform", "Windows")]`。**核心逻辑本应跨平台的直接修 Core/断言，真正依赖 Windows 特性的才补 Trait**。

### A 类：应修复为真正跨平台（不标 Windows Trait）

| 测试位置 | 失败原因 | 修复建议 |
|---|---|---|
| `tests/PicHarbor.Tests/Reorganize/ReorganizerTests.cs:407-425`<br>`InspectPath_correctly_detects_device_prefix_and_unsorted`（8 条反斜杠 `[InlineData]` 行） | `src/PicHarbor.Core/Reorganize/Reorganizer.cs:339` 在按 `['\\', '/']` 切分前先调用了 `Path.GetDirectoryName(relativeDestPath)`，Linux 不认 `\` 导致返回空目录。 | 在 `Reorganizer.InspectPath` 入口先将 `relativeDestPath` 的 `\` 归一化为 `/`。这样既修测试，又保证 Linux/macOS 能正确读取 Windows 生成的数据库记录。 |
| `tests/PicHarbor.Tests/Organize/DateFolderOrganizerTests.cs:117-123`<br>`Sanitizes_invalid_filename_characters` | `src/PicHarbor.Core/Organize/DateFolderOrganizer.cs:150` 仅查 `Path.GetInvalidFileNameChars()`，Linux 下仅含 `\0` 与 `/`，未清洗 `< > :`。 | 在 `DateFolderOrganizer.SanitizeFileName` 中显式包含跨平台非法字符集 `< > : " / \ \| ? *`（与 `LibraryStorageService.SanitizeDeviceFolderName` 对齐）。 |
| `tests/PicHarbor.Tests/Organize/FileTimeSynchronizerTests.cs:8-32`<br>`TrySyncFileTime_UpdatesLastWriteTimeAndCreationTime` | Linux 无修改文件出生时间（`stx_btime`）的系统调用，`File.SetCreationTimeUtc` 不改变 `File.GetCreationTimeUtc`。 | 保留 `LastWriteTimeUtc` 无条件断言，对 `CreationTimeUtc` 断言加 `if (OperatingSystem.IsWindows())` 守卫（或拆出独立 `[Trait("Platform", "Windows")]` 用例）。 |

### B 类：真正 Windows 专属假设，应补 `[Trait("Platform", "Windows")]`

| 测试位置 | 失败原因 | 修复建议 |
|---|---|---|
| `tests/PicHarbor.Tests/Storage/LibrarySafetyTests.cs:360-367`<br>`Local_cache_uses_current_user_encryption` | 断言 `UserProtectedFile.Write` 落盘密文不含明文；Linux/macOS 使用 `PassthroughUserDataProtector`（靠 `0600` 权限保护而非 DPAPI 加密）。 | 补 `[Trait("Platform", "Windows")]`（同文件 L26 已有该 Trait）。 |
| `tests/PicHarbor.Tests/Storage/LibraryStorageServiceTests.cs:21-32`<br>`Resolves_system_drive_to_user_pictures` | 依赖 Windows 盘符解析（`Path.GetPathRoot` 在 Linux 返回 `"/"`，回落 `"C:"`）。 | 补 `[Trait("Platform", "Windows")]`（同文件 L35 已有该 Trait）。 |
| `tests/PicHarbor.Tests/GooglePhotos/GooglePhotosConfigTests.cs:117-153`<br>`Bundled_python_imports_gpmc_without_a_system_interpreter` | 依赖 Windows 嵌入式 `python_runtime.zip` 与 `python*._pth` 文件格式。 | 补 `[Trait("Platform", "Windows")]`。 |
| `tests/PicHarbor.Tests/E2E/FakeDeviceExeE2ETests.cs:21-65, 112-280`<br>（5 个 `[Fact]`） | `FakeDeviceExeFixture` 硬编码 `dotnet build -r win-x64` 与 `picharbor.exe`。 | 在测试类补 `[Trait("Platform", "Windows")]`（或改为按当前宿主 RID 构建并去 `.exe` 后缀）。 |

### C 类：顺手清理的潜在 Windows 耦合（当前在 Linux 碰巧通过）
- `tests/PicHarbor.Tests/Preflight/PreflightChecksTests.cs:92-119`（`\\?\` 长路径前缀测试）：可补 `[Trait("Platform", "Windows")]` 与同文件 L48 对齐。
- `tests/PicHarbor.Tests/Link/LinkHostTests.cs:201-214`（硬编码 `D:\a\IMG_1.HEIC`）：改为 `Path.Combine("a", "IMG_1.HEIC")`。
- `tests/PicHarbor.Tests/Platform/StandalonePythonRuntimeProviderTests.cs:104-114`（已有 `if (!OperatingSystem.IsWindows()) return;`）：顺手补 `[Trait("Platform", "Windows")]` 保持一致。

### CI 防回归建议
在 Linux CI workflow 中固定执行：
```bash
dotnet test PicHarbor.CrossPlatform.slnf -c Release --filter "Platform!=Windows&Category!=E2E"
```
Round 0 若在真实 Linux Runner 上跑出其余遗漏项（例如特定路径/权限/本地化相关用例），按上述 A/B 分类当场收口，确保后续每轮移植都在全绿跨平台基线上推进。
