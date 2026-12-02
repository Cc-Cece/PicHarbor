# PicHarbor WPF → Web + Server 功能与框架移植计划

> **日期**：2026-12-02  
> **目标分支**：`refactor/appservices-stage1`  
> **基准蓝本**：`src/PicHarbor.Gui/`（WPF） + `src/PicHarbor.Vault/`  
> **移植目标**：`src/PicHarbor.Server/`（net10.0 跨平台后端 + `wwwroot/` Web 前端，Windows / macOS / Linux 三端共用）  
> **状态**：待 Yuto 审核确认（本轮仅产出计划，未改动任何实现代码）

---

## 一、目标与一致性标准

- **总目标**：以 WPF 版为蓝本，把 WPF 的核心功能、导航框架与交互流程完整移植到 Web + Server 版，达到 **90% 以上一致**。
- **「一致」定义（交互流程级对齐）**：
  - 点击某按钮/菜单出现什么弹窗、选项与文案，再点击进入什么状态、触发什么校验或进度反馈，Web 版与 WPF **一步不差**；
  - 视觉上对齐框架结构、信息层级与控件语义（四主 Tab、左窄右宽布局、折叠高级区、浮动任务球 + 抽屉、居中模态弹窗），不强求像素级复刻。
- **跨平台原则**：凡 Windows / macOS / Linux 三端都能实现的功能全部移植；具体实现手段可因平台而异（如 Windows 走原生 Vault 命名管道 / WebView2，macOS / Linux 走跨平台替代或明确提示），且不得破坏 `PicHarbor.CrossPlatform.slnf` 的跨平台构建。
- **不变红线**：
  - WPF XAML 与 `StringResources.*.xaml` 零改动，WPF 体验不变；
  - 绝不自建本地清理/释放空间删除照片功能（图库与查看器保持只读）；
  - 新字符串 `zh-CN` / `en-US` / `zh-HK` 三语齐全，复用 WPF 同一套键；Server API 返回稳定错误码，客户端本地化。

---

## 二、功能域清单与差距分析（共 13 个功能域）

> 工作量粗估定义：**小**（≤ 0.5 天）、**中**（0.5～1.5 天）、**大**（1.5～3 天）。

| # | 功能域 | WPF 交互流程要点 | Web 现状 | 差距 | 移植做法（含平台差异） | 工作量 |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | **主壳、导航与全局交互基础设施** | 48px 顶栏 4 主 Tab（备份/图库/云同步/设置）；右上方「立即锁定」按钮（启用 Vault 时显示）；无底栏，右下角浮动任务球；全局 `PclModalHost` 弹窗栈；`Esc` 逐层关闭弹窗/详情/任务抽屉；Sync 页 `Ctrl+V` 粘贴文件入待传列表；三语动态切换。 | 已有 4 主 Tab + Hash 路由 + 三语 + 主题切换 + 单层 `#modalHost`；缺全局 Toast 反馈、缺弹窗栈（嵌套弹窗会覆盖）、缺顶栏「立即锁定」按钮、缺 `Esc` 逐层关闭栈管理。 | 中 | 将 `#modalHost` 升级为支持栈式嵌套的弹窗管理器（如 预检弹窗 → 确认弹窗），补轻量全局 Toast（仅在操作结果反馈处使用），顶栏增加 Vault 锁定按钮（仅 Windows 且已启用 Vault 时显示），统一 `Esc` 关闭优先级。 | **小** |
| 2 | **备份总览、运行状态与设备历史** | 左 260px Hero（3 设备源）+ 右 2 子页（增量备份总览 / 运行状态与历史）。状态页含 4 指标卡 + 刷新 + DB 路径与上次备份时间 + 设备历史表；双击/右键设备打开 `DeviceBackupHistoryDialog`（左侧会话列表 + 右侧可搜索单次会话文件表 + 修正设备身份/重新绑定到手机）。 | 已有总览与状态 2 子页、指标卡与设备表；点击设备只弹出简略「最近 5 次会话」列表，无单次会话文件明细表与搜索，无「修正设备身份 / 重新绑定」，无设备重命名弹窗。 | 中 | 新增 `GET /api/libraries/{id}/devices/{udid}/sessions/{sessionId}/files` 与 `PUT /api/libraries/{id}/devices/{udid}`（重命名/修正身份）；Web 升级设备历史弹窗为双栏（会话列表 + 可搜索文件明细表 + 身份修正入口），Hero 区增加设备重命名弹窗。 | **中** |
| 3 | **iPhone USB 备份** | 左侧 Hero 悬停/操作区含「重命名 / 刷新」、主按钮「开始/停止备份」、「备份范围」弹窗（全部 / 日期范围 + 近30天/90天/1年/今年预设）、「传输日志」；首次备份弹出 `ArchiveFolderDialog` 确认不可变归档目录名（异步判重）；支持删图重备策略。 | 已有 3s 轮询探测、开始/停止、传输日志；**缺少** iPhone 备份范围弹窗、首次归档目录名确认弹窗、设备重命名、删图重备交互策略。 | 中 | `StartIPhoneBackupRequest` 补全日期范围与 `archiveFolder` 参数；新增 `GET /api/devices/iphone/archive-folder-check`；Web 补齐 iPhone 范围弹窗与首次归档目录确认弹窗。**平台差异**：Windows 完整支持 USB；macOS/Linux 首版非必需，界面提示仅 Windows 支持或走无线/Android。 | **中** |
| 4 | **Android FTP 备份** | 左侧 Hero 含「重命名 / FTP 参数 / 重新扫描」、主按钮、「备份范围」弹窗（默认/全部/日期范围/高级；相册扫描勾选 + 全选/取消 + 自定义远程路径增删 + 小图过滤滑块 10–1024 KB + 包含照片/视频 + 动态摘要）、「传输日志」；FTP 弹窗含「生成并绑定设备身份」→ 启动 `AndroidPairingDialog` 4 步实时进度（连接→读取→写入→校验 + 覆盖确认）。 | 已有 FTP 参数弹窗（含局域网发现/测试/保存）与基础范围弹窗（相册勾选、日期、媒体类型）；**缺少**默认/全部/日期/高级 4 模式切换、小图过滤滑块、动态范围摘要、设备重命名，以及 `AndroidPairingDialog` 4 步绑定设备身份流程。 | 中 | 新增 `POST /api/android/bind-identity`（返回分步进度或通过任务/SSE 推送 4 步状态 + 覆盖确认参数）；`StartAndroidBackupRequest` 补 `minImageSizeKb` 与范围模式；Web 对齐 4 模式范围弹窗与 4 步绑定弹窗。三端通用。 | **中** |
| 5 | **无线配对（Wireless Link）** | 左侧 Hero 列出已发现/配对设备，含「连接信息」弹窗（二维码 + 6 位配对码 + 证书指纹 + 本机 IP + 刷新配对码）、「刷新设备」、主按钮「开始拉取/取消」、**无线范围弹窗**（按相册/日期筛选 + 预估数量）、「传输日志」；手机主动发起传输时弹出**来电确认弹窗**（接受/拒绝）。 | 已有基础卡片直接铺开二维码/配对码/来电接受拒绝；**缺少**「开始从选中设备拉取备份」触发、无线备份范围弹窗、独立「连接信息」弹窗与传输日志弹窗，手机来电无全局弹窗拦截（切到其他 Tab 看不到）。 | 中 | 补全 `POST /api/wireless/pull`（带范围参数）与无线范围预估接口；Web 在任意 Tab 收到新来电 offer 时通过全局弹窗提醒（接受/拒绝），Hero 交互对齐 WPF 的连接信息弹窗 + 范围弹窗 + 传输日志。三端通用。 | **中** |
| 6 | **图库浏览、筛选与统一待传列表** | 左侧 5 分类（全部/视频/照片与实况/截屏/待传队列）；顶栏搜索、结果摘要、排序+升降序、网格/列表切换、刷新；筛选区（媒体类型、日期预设+自定义、相机型号、应用/重置）；Apple 编解码缺失横幅（可跳设置→图库）；多选浮动批处理栏；右键菜单；统一待传弹窗（`IsUnifiedManualModalOpen`）支持清空、批量移除；智能关联（实况配对 / AAE / RAW+JPG）在加入待传时自动补全。 | 已有 `SweetAlbum` 自适应网格、列表视图、5 分类、筛选、多选、右键菜单、待传弹窗、解码器缺失提示；**差距**：① 智能关联偏好（`autoCompleteLivePair/AaeSidecar/RawJpg`）未在 `PUT /pending` 中实际生效；② 后端已有 `hasGps`/`includeHeic` 参数但前端无对应筛选项；③ 无法在图库切换非主归档库；④ 编解码提示横幅缺少「前往设置」跳转。 | 小 | 在 `PUT /api/libraries/{id}/pending` 服务端落地智能关联自动补全（返回补全明细供前端提示）；Web 图库补 GPS/HEIC 筛选开关、归档库切换器（多库时显示）、解码器横幅跳转至设置→图库。三端通用。 | **小** |
| 7 | **查看器 / 媒体播放** | 静态图/实况/视频统一查看器：进入自动播一次（默认静音，工具栏改静音持久化）、双模式底部浮动工具栏（静态/实况：静音、左/右旋、缩小/百分比/放大、1:1、适应；视频：播放暂停、静音、进度条、时长）、中央重播按钮、滚轮缩放、拖拽平移、左右切换、`i / N` 计数、键盘快捷键（`Esc`/`←`/`→`/`+`/`-`/`0`/`1`/`Space`）、右键菜单。 | 上一轮已对齐自动单次播放、双模式浮动工具栏、缩放平移旋转、重播按钮、胶片条与 EXIF 面板；**差距**：缺少 `+`/`-`/`0`/`1` 快捷键对齐，查看器右键菜单（加入/移出待传、下载原图、复制路径）未补齐。 | 小 | 在 `lightbox.js` 补全 `+`/`-`/`0`/`1` 快捷键与查看器内右键菜单，与 WPF 操作路径一致。三端通用。 | **小** |
| 8 | **云同步：Google Photos** | 账号卡片（邮箱、登录/切换账号、退出、代理展示+跳设置）；上传策略卡片（范围：全部/手动/自定义路径、折叠子目录树与日期/无日期处理、相册模式：无/按年月/自定义）；实时预估；开始/停止；任务中心支持暂停/继续/失败重试。 | 已有账号/代理/WebView2 本地登录/手动兜底/范围树/预估/开始停止/失败重试；**差距**：① 无头/非 Windows 模式下缺少引导下载独立登录小工具（`tools/login-helper/`）的清晰入口；② 「自定义路径」仅纯文本框，缺目录浏览辅助；③ 缺少「无日期文件：包含/跳过」单选（WPF 有此项）。 | 小 | `estimate` 与 `StartGooglePhotosSyncRequest` 补 `undatedPolicy`（include/skip）；Web 同步页补「无日期文件」选项、无头场景登录小工具指引、可选服务端目录选择弹窗。三端通用（Windows 本机支持一键 WebView2，非 Windows/无头走登录小工具或手动粘贴）。 | **小** |
| 9 | **回传：同步到 iPhone 与同步到 Android** | **iPhone**：模式（年月/平铺）+ 目标同步目录（更换目录触发 Modal 3b 风险确认+必勾选 → Modal 3c 保留/全新与合并时机 → Modal 3d 合并进度）+ 范围（全部/手动+目录树+日期）+ **预检弹窗 Modal 3**（缺失配对/风险项 4 选项：取消/去设置/忽略继续/自动修复并继续）+ 导出完成后 Step 2 指引面板。<br>**Android**：FTP 连接 + 测试 + 范围 + **预检弹窗 Modal 4**（同 4 选项）+ 开始/停止。 | 已有基础表单与任务触发；**差距**：① 缺少 iPhone/Android **预检接口与 4 选项预检弹窗**（Modal 3 / 4）；② 缺少 iPhone 更换同步目录的 **3 步风险确认与合并流程**（Modal 3b/3c/3d）；③ 缺少 iPhone 导出后 Step 2 指引面板；④ 已知 Bug：`sync-view.js` 读 `res.hosts` 而接口返回 `res.devices`，导致 Android 同步页局域网发现失效，且未检查 `isInaccessible`。 | 大 | 后端新增 `POST /api/sync/iphone/preflight`、`POST /api/sync/android/preflight`、`POST /api/sync/iphone/merge`；Web 补齐预检 4 选项弹窗、iPhone 换目录风险确认+合并进度弹窗、Step 2 指引面板，并修复 `sync-view.js` 发现 Bug 与 `isInaccessible` 禁用态。**平台差异**：iPhone Step 2 在 Windows/macOS 提示打开 Apple Devices / Finder 同步，不强依赖拉起商店 App。 | **大** |
| 10 | **设置中心（备份/图库/同步/安全/其他）** | 左侧 6+1 子页：备份（无线开关、主归档盘、折叠高级：写 iPhone 无线配置、删图重备、校验模式、库维护/纳入已有库/回收写锁/回收站恢复、按设备分组、目录方案）；图库（编解码状态与安装指引、折叠高级：智能关联、文件时间校准开关）；同步（代理测试、折叠高级：画质/实况策略/跳过同名/线程/超时/重试、设备读超时、防休眠提示）；安全（Vault）；其他（语言、关于）。 | 已有 6 子页大部分表单；**差距**：① 缺少「无线监听开关」与「写 iPhone 无线配置」；② 缺少「纳入已有归档库 (`IncludeLibrary`)」与「回收写锁 (`ReclaimLibraryWriter`)」；③ 缺少图库「文件时间校准开关」与解码器状态/重检卡片；④ 缺少同步「设备读超时」滑块；⑤ 缺少安全子页的 Vault 管理区。 | 中 | 后端 `ServerPreferences` 补全对应字段并新增 `POST /api/tools/include-library`、`POST /api/tools/reclaim-writer`、`POST /api/wireless/write-iphone-config`、`GET /api/settings/capabilities/recheck`；Web 按 WPF 折叠高级区结构逐项补齐。三端通用（部分仅 Windows 项按平台显隐）。 | **中** |
| 11 | **内置工具与数据库维护** | 设置→工具含 4 大工具：① **EXIF 时间校准**（勾选修改/创建时间 + 进度条 + 更新计数）；② **目录重整理**（预览表 + 执行）；③ **数据库维护**（DB/WAL 指标 + 刷新 + **清理冗余审计历史**按保留策略 + **数据库自愈与一致性修复**带进度）；④ **iPhone 同步目录维护**（扫描当前/历史同步目录 + 逐项合并/清理/忽略）。 | 仅有目录重整理（同步 HTTP，非后台任务）、基础维护检查/回收恢复、DB 指标只读展示；**缺少**：① EXIF 时间校准工具；② 数据库冗余审计历史清理；③ 数据库自愈与一致性修复；④ iPhone 同步目录维护扫描/合并/清理/忽略；⑤ 长耗时工具未接入任务中心进度。 | 大 | 后端新增 EXIF 校准、DB 清理、DB 自愈修复、iPhone 同步目录扫描/合并/清理/忽略接口，并将长耗时工具（重整理/EXIF 校准/DB 修复）纳入 `ServerTaskManager` 经 WebSocket 推送进度；Web 工具子页对齐 WPF 4 卡片布局与交互。三端通用。 | **大** |
| 12 | **任务中心（浮动任务球与详情弹窗）** | 右下角浮动球（图库页隐藏）+ 上滑抽屉（总速度、剩余文件、各任务卡：暂停/继续/停止/清除、成功/跳过/失败详情入口、失败重试）；详情弹窗 DataGrid 按状态筛选；支持 Google 失败项重试。 | 已高度对齐（WebSocket 实时推送、浮动球、抽屉、暂停/继续/取消/清除、详情弹窗筛选、Google 失败重试）；**差距**：内置工具长任务尚未接入任务卡；详情弹窗缺少「复制路径 / 下载原图」行操作。 | 小 | 扩展 `ServerTaskKind` 接入工具类长任务；详情弹窗每行补充「复制路径 / 下载」快捷操作。三端通用。 | **小** |
| 13 | **Vault 应用锁（Windows 专项）** | 启动前解锁弹窗（密码 + 忘记密码 TOTP 重置）；顶栏「立即锁定」按钮；空闲自动锁定计时器；锁定态拦截一切媒体/任务访问；设置→安全含启用向导（4 步）、改密（旧密码或 TOTP）、TOTP 绑定/换绑二维码、关闭应用锁、移除组件。 | Server 仅能探测 `ARCHIVE_INACCESSIBLE` 并展示只读提示，**无任何 Vault 通信与解锁能力**，`IArchiveProtectionGuard` 为空实现。 | 大 | 见下方**第三节 Vault 专项设计**。Windows 走命名管道直连既有 `PicHarbor.Vault` 服务；macOS/Linux 保持不可访问提示。 | **大** |

---

## 三、Vault 应用锁专项设计（Windows 实现，macOS / Linux 保持提示）

### 1. 架构原则（零破坏跨平台）
- `PicHarbor.Server.csproj` 继续保持 `TargetFramework=net10.0`，**不直接项目引用 `PicHarbor.Vault`**（避免引入 Windows-only TFM 破坏 Linux/macOS 构建）。
- 在 `PicHarbor.Server/Vault/` 新增跨平台抽象 `IVaultBridge`：
  - **非 Windows**：注册 `UnsupportedVaultBridge`（返回 `supported: false`，维持现有 `ARCHIVE_INACCESSIBLE` 提示）。
  - **Windows**：注册 `WindowsVaultBridge`（`OperatingSystem.IsWindows()` 守卫），直接使用 .NET 标准 `NamedPipeClientStream` 连接既有服务管道 `\\.\pipe\PicHarborVault`，收发与 `PicHarbor.Vault.Protocol` 完全一致的换行分隔 JSON（`VaultRequest` / `VaultResponse`），并校验服务端管道句柄 SID 为 `LocalSystem`（`S-1-5-18`）。
- **安全不变量复用**：
  - 密码校验（PBKDF2-SHA512 200k 次 + 5 次失败锁定 30s）、TOTP 校验（RFC 6238 + 防重放）与 NTFS ACL 授权/收回**全部在既有 `PicHarbor.Vault` 服务内完成**，Server 绝不绕过、不缓存明文密码；
  - `Unlock` 后 `PicHarbor.Vault` 的 `ProcessWatcher` 自动监控 `PicHarbor.Server.exe` 进程句柄，Server 退出或崩溃时 Vault 自动回锁；
  - 替换 `ServerNoOpProtectionGuard` 为 `ServerVaultProtectionGuard`：锁定期间拒绝所有媒体流、缩略图、图库查询（允许只读缓存目录并标明已锁定）及后台任务，锁定瞬间触发图库/查看器前端清屏。

### 2. Server API 设计
| 方法与路由 | 请求 / 响应 | 错误码 | 说明 |
| --- | --- | --- | --- |
| `GET /api/vault/status` | 响应：`{ supported, serviceAvailable, hasPassword, isUnlocked, totpBound, protectedRoots[], lockoutRemainingSeconds, idleTimeoutMinutes }` | — | 非 Windows 返回 `supported: false`；Windows 查询管道 `QueryStatus` |
| `POST /api/vault/unlock` | 请求：`{ password }`；响应：最新 status | `401 VAULT_INVALID_PASSWORD`, `429 VAULT_LOCKED_OUT`, `503 VAULT_SERVICE_UNAVAILABLE`, `403 VAULT_UNSUPPORTED_PLATFORM` | 调用管道 `Unlock`，成功后刷新 `LibraryRootRegistry` 权限状态 |
| `POST /api/vault/lock` | 无请求体；响应：最新 status | `503 VAULT_SERVICE_UNAVAILABLE` | 调用管道 `Lock`，刷新 `LibraryRootRegistry` 并通过 WebSocket 广播 `vault.locked` 事件 |
| `POST /api/vault/reset-password-totp` | 请求：`{ totpCode, newPassword }`；响应：`{ reset: true }` | `400 INVALID_REQUEST`, `401 VAULT_INVALID_TOTP`, `429 VAULT_LOCKED_OUT` | 对齐 WPF：仅重置密码、**不自动解锁**，前端切回密码解锁框 |
| `PUT /api/vault/idle-timeout` | 请求：`{ minutes }`（0 表示关闭） | `400 INVALID_REQUEST` | 持久化空闲自动锁时长（与 Web 活动心跳配合） |
| *（可选阶段二，见未决问题 Q1）* | 启用向导 / 改密 / TOTP 绑定 / 关闭应用锁 / 移除组件 | — | 需本地 UAC 提权执行，仅限 Windows `local` 模式 + loopback |

### 3. Web 交互流程对齐 WPF
1. **入口与锁定遮罩（对齐 `UnlockWindow`）**：
   - 登录 Web 会话后立即拉取 `/api/vault/status`；若 `supported && hasPassword && !isUnlocked`，弹出全屏解锁遮罩（不卸载页面壳，防止后台暴露图库），聚焦密码框，回车提交。
   - 5 次错误展示倒计时锁定提示；点击「忘记密码」切换为「6 位 TOTP + 新密码」重置面板，成功后提示并返回密码解锁面板。
   - 服务未运行/不可用时显示明确状态与排查指引。
2. **顶栏「立即锁定」与空闲自动锁**：
   - `supported && hasPassword && isUnlocked` 时，顶栏右侧显示「立即锁定」按钮，点击后调用 `POST /api/vault/lock`，WebSocket 广播 `vault.locked`，所有打开的标签页同步清空查看器并弹出解锁遮罩。
   - 前端监听用户操作并同步空闲超时，到达阈值自动调用 `POST /api/vault/lock`。
3. **归档不可访问横幅联动**：
   - 当图库/备份/设置检测到 `ARCHIVE_INACCESSIBLE`：
     - **Windows 且 Vault 服务可用**：横幅按钮直接为「立即解锁」，点击弹出解锁遮罩，解锁成功后自动重新加载当前页数据；
     - **macOS / Linux 或无 Vault 服务**：保持现有提示（说明归档在当前环境无权访问/已被锁定）。
4. **设置 → 安全子页**：
   - 保留现有「Web 会话密码修改 + 退出登录」卡片；
   - Windows 上新增「归档应用锁（Vault）」状态卡片（当前状态、受保护根目录列表、空闲自动锁设置、立即锁定/解锁按钮；若 Yuto 裁定包含完整管理，再补齐 4 步启用向导/改密/TOTP 二维码/危险区关闭与移除）。

---

## 四、明确排除项与技术受限项

### A. 已明确排除 / 首版非必需（按既定结论）
1. **系统托盘图标与最小化到托盘**：已排除（WPF 本身亦无常驻托盘）。
2. **开机自启动**：已排除（WPF 本身亦无开机自启）。
3. **系统桌面气泡通知**（如 WPF 无线来电的 `Shell_NotifyIconW` 气泡）：已排除；Web 端改为页面内全局来电弹窗提醒。
4. **macOS / Linux 上的 iPhone USB 直连备份**：首版非必需（Windows 保留；macOS/Linux 走无线配对、Android FTP 或手动导入）。

### B. 技术受限项（浏览器沙箱 / 跨平台限制，请 Yuto 裁定替代方式）
| # | WPF 原功能 | 受限原因 | 建议替代方案 |
| --- | --- | --- | --- |
| 1 | **在资源管理器中定位（`Reveal in Explorer`）、系统「打开方式」、Windows 原生「属性」弹窗、复制文件对象到剪贴板** | 浏览器沙箱禁止网页直接唤起宿主机文件管理器、Shell 属性框或写入 `CF_HDROP` 文件对象。 | 保留「下载原图」「复制路径」「查看器 EXIF 属性面板」；仅在 `local` 模式 + loopback 时，**可选**提供服务端接口调用本机文件管理器（Windows `explorer /select`、macOS `open -R`、Linux `xdg-open`）实现「在文件管理器中显示」。 |
| 2 | **统一待传列表 / 同步页的「文件拖放区」与「系统文件夹选择框」** | 浏览器 `<input type="file">` 与拖放 API 出于隐私限制不暴露本地真实绝对路径，无法直接映射为归档库内相对路径或自定义目标文件夹路径。 | ① 归档库内选图统一通过图库多选与待传列表弹窗；② 需要选本地目录处（自定义同步目标、新增归档根、iPhone 同步目录）提供**服务端目录浏览弹窗**（`GET /api/fs/browse`，仅 `local` 模式），兼顾纯文本框输入。 |
| 3 | **iPhone 同步 Step 2「一键启动 Apple Devices 商店应用」** | 浏览器无法直接启动 UWP/Store 应用，且 macOS/Linux 无此应用。 | 保留完整 Step 2 文字指引与「复制同步目录路径」（本地模式可选「在文件管理器中打开」）。 |
| 4 | **设置 → 其他「内置自动更新（`UpdateViewModel` / `UpdateInstaller`）」** | 涉及替换正在运行的可执行文件与 UAC 提权重启，三端（Windows zip/exe、macOS .app、Linux 二进制/Docker）分发形态各异。 | Web 版仅展示当前版本号、GitHub Releases 链接与（可选）只读「检查新版本」提示，不做进程内自动覆盖升级。 |
| 5 | **设置 → 更多（`RemoteMoreControl` 远程动态脚本页）** | WPF 专属 XAML 动态控件渲染器，耦合远程签名脚本协议。 | 建议 Web 首版排除（或仅留静态反馈链接），待确认。 |

---

## 五、实施顺序与自检方案（审核通过后一次完成）

按「先基础框架与关键阻塞项 → 再安全底座 → 再各业务功能域」的依赖顺序推进，共 7 个阶段：

| 阶段 | 内容 | 依赖 | 自检方式（对比 WPF 操作路径逐项走查） |
| --- | --- | --- | --- |
| **Stage 0：基础设施与已知 Bug 修复** | ① 弹窗栈管理器 + 全局轻量 Toast + `Esc` 栈关闭；② 修复 `sync-view.js` Android 发现读 `res.hosts` Bug 与 `isInaccessible` 禁用态；③ 可选 `GET /api/fs/browse` 目录浏览弹窗组件；④ 三语字典增量补齐框架。 | 无 | 走查嵌套弹窗打开/关闭、`Esc` 顺序；验证 Android 同步页局域网发现能列出设备。 |
| **Stage 1：Vault 应用锁（Windows）** | `IVaultBridge` + `WindowsVaultBridge`（管道直连）+ `ServerVaultProtectionGuard` + `/api/vault/*` + WebSocket `vault.locked` + Web 解锁遮罩/TOTP 重置/顶栏锁/空闲锁/安全子页。 | Stage 0 | 在真实锁定归档上走查：启动→解锁遮罩→输错密码提示→正确解锁→图库可读→点顶栏锁定→遮罩重现且媒体接口 403→关闭 Server 后 Vault 自动回锁；对比 `UnlockWindow` 交互。 |
| **Stage 2：图库、查看器与统一待传列表补齐** | `PUT /pending` 落地智能关联自动补全；图库补 GPS/HEIC 筛选、多库切换、解码器横幅跳转；查看器补 `+`/`-`/`0`/`1` 快捷键与右键菜单。 | Stage 0 | 对比 WPF 图库：勾选智能关联后添加 Live Photo 确认自动补全配对 `.MOV`；走查所有筛选组合与查看器快捷键/右键菜单。 |
| **Stage 3：备份与无线配对全流程** | 设备重命名与设备历史双栏详情弹窗；iPhone 范围弹窗 + 首次归档目录确认；Android 4 模式范围弹窗（含小图过滤）+ 4 步设备身份绑定弹窗；无线拉取/范围弹窗/连接信息弹窗/全局来电弹窗。 | Stage 0, 1 | 逐项点击 3 种设备 Hero 按钮与菜单，对比 WPF 出现的弹窗结构、选项与按钮文案是否一一对应。 |
| **Stage 4：云同步与回传预检/合并流程** | Google Photos 补无日期策略与无头登录小工具入口；iPhone/Android 补预检接口与 4 选项预检弹窗（Modal 3/4）；iPhone 补换目录 3 步风险确认与合并进度弹窗（Modal 3b/3c/3d）+ Step 2 指引面板。 | Stage 0, 2 | 故意构造缺失配对/换目录场景，逐步走查 4 选项预检弹窗与 3 步风险确认流程，与 WPF 截图逐屏比对。 |
| **Stage 5：设置中心与内置维护工具** | 补全设置缺失项（无线开关/写配置、纳入库、写锁回收、编解码状态卡片、时间校准开关、设备读超时）；补全工具 4 卡片（EXIF 校准、重整理任务化、DB 审计清理与自愈修复、iPhone 同步目录维护）；任务详情补行操作。 | Stage 0, 3 | 逐个子页对比 WPF 设置项与折叠高级区；在测试库上跑通 4 个工具并检查任务中心进度与结果反馈。 |
| **Stage 6：三语完整性、跨平台构建与全量走查** | `sync_web_locales.py` 校验三语零缺失；验证 `PicHarbor.sln`（Windows）与 `PicHarbor.CrossPlatform.slnf`（跨平台）构建；按 4 主 Tab 全路径走查并截图留档。 | Stage 1–5 | 全路径无报错、无英文/键名漏翻、无控制台 4xx/5xx 异常。 |

---

## 六、风险与未决问题（请 Yuto 裁定）

| # | 未决问题 | 推荐方案 | 理由 |
| --- | --- | --- | --- |
| **Q1** | **Vault 在 Web 端的管理范围**：仅做「状态识别 + 解锁 + 锁定 + TOTP 重置密码 + 空闲自动锁」，还是把「启用向导 / 改密 / TOTP 绑定 / 关闭应用锁 / 移除组件（需 UAC 提权）」也一并做进 Web？ | **推荐先做前者（日常解锁/锁定/TOTP 重置/空闲锁），UAC 提权管理放二期或保留在 WPF** | 解锁/锁定/TOTP 重置全部走非提权命名管道，无 UAC 弹窗卡顿且零额外宿主进程；而启用/关闭/卸载需要以管理员身份运行独立提权命令（`runas`），在浏览器发起 UAC 容易被窗口遮挡且仅限本机操作。若你希望完全摆脱 WPF 独立管理 Vault，也可在本地 Windows 模式通过独立提权子进程实现。 |
| **Q2** | **本地目录选择与「在文件管理器中定位」**：是否允许 `local` 模式 + loopback 提供服务端目录浏览弹窗（`/api/fs/browse`）与「在文件管理器中显示」（`/api/fs/reveal`）？ | **推荐允许（仅限 `local` 模式且 loopback 请求，wide-bind/远程模式自动禁用）** | 极大提升本地桌面用户的选目录与定位文件体验，贴近 WPF；严格限定 `local` + loopback 不会对局域网/公网部署引入信息泄露面。 |
| **Q3** | **已删除照片重备策略（`IDeletedPhotoDecisionPolicy`）**：Web 端是仅按「设置 → 备份 → 重备已删除照片」开关执行，还是像 WPF 一样在检测到已删照片时弹窗让用户当次选择？ | **推荐沿用设置开关，不做任务中途阻塞弹窗** | 浏览器刷新/多标签页场景下，后台任务中途挂起等前端弹窗容易死等超时；通过设置开关控制清晰可控且不阻塞后台任务。 |
| **Q4** | **无头/非 Windows 环境的 Google 登录小工具入口**：是否在 Web 同步页的手动登录区直接增加「使用登录小工具获取令牌」指引与下载/用法说明？ | **推荐增加简明指引** | 与刚完成的三端 `tools/login-helper/` 闭环，用户无需去查文档就能完成无头环境授权。 |
| **Q5** | **Web 已有但 WPF 没有的功能（深/浅主题切换、查看器 EXIF 侧边抽屉）**：是否保留？ | **推荐保留** | 两者均为正向增强且不破坏与 WPF 的操作路径一致性（尤其 EXIF 抽屉正好弥补浏览器无 Windows 属性弹窗的缺口）。 |
| **Q6** | **设置 → 更多（远程动态页）与内置自动更新**：是否在 Web 版明确排除（仅保留版本信息与 Releases 链接）？ | **推荐明确排除** | 三端分发形态（Windows/macOS/Linux/Docker）不适合走 WPF 的单 exe 覆盖升级，远程动态页也深度绑定 WPF 控件体系。 |
