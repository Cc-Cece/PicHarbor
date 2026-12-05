# PicHarbor alpha13 移动端第二套小屏 UI 验收报告

- **验收日期**：2026-12-03
- **实施范围**：Wave 0–3 全量落地（表现层 `≤768px` 独立模块 `mobile.css` + `js/mobile-shell.js`，与大屏 `>768px` 共用 store/API/taskRegistry/i18n，零 Server API 变更）
- **复测方法**：使用审计同款隔离实例（端口 `5082`，含 32 张多语言/长名/特殊字符/实况照片、5 行存储目录），以 Playwright + 无头 Chrome 在 **`390×844`**、**`360×740`** 及 **`1280×800` 桌面基线** 共采集 34 张复测截图（[`docs/mobile-audit-assets-after/`](mobile-audit-assets-after/)）并运行自动化 DOM 探针与实时缩放切屏校验。

---

## 1. 逐条问题修复对照表（对照 `docs/mobile-audit-2026-12-03.md`）

| 原审计项 | 严重度 | 验收状态 | 修复说明与复测证据 |
|---|---|---|---|
| **2.1 顶栏与抽屉：移动端语言切换入口消失** | 高 | **已解决** | 顶栏右侧新增 `⋯`「更多操作」Bottom Sheet，内置语言切换（简体/EN/繁體循环）、主题切换、重启服务、停止服务、退出。截图：[`mobile-more-sheet-390x844.png`](mobile-audit-assets-after/mobile-more-sheet-390x844.png) |
| **2.1 顶栏无页面标题、汉堡抽屉切 Tab 需 2–3 次点击** | 中 | **已解决** | `≤768px` 启用底部固定 4-Tab 标签栏（备份/图库/云同步/设置，含 `safe-area-inset-bottom`），顶栏左侧显示当前页标题（设置二级页显示 `←` 返回键，联动浏览器返回手势），右侧集成任务中心图标（含活跃徽标）与 `⋯` 菜单。 |
| **2.2 登录页触控目标 `<44px`** | 低 | **已解决** | 语言切换钮 `简/EN/繁`、密码框、显隐按钮均提升至 `≥44px`，实测 `390×844` / `360×740` 均 `smallTargets = 0`。截图：[`login-390x844.png`](mobile-audit-assets-after/login-390x844.png) |
| **2.3 首次设置向导触控目标 `<44px`** | 低 | **已解决** | 全局移动端表单控件、按钮与语言钮统一 `min-height: 44px`，卡片宽 `max-width: calc(100vw - 24px)`。 |
| **2.4 备份页：悬浮任务球遮挡右下角、长路径折 4 行、记录表格溢出** | 中 | **已解决** | 任务中心入口迁入顶栏，移动端隐藏悬浮球彻底消除遮挡；存储库路径在移动端精简为 `盘名 · …/尾段` 点击可展开全路径；备份记录表格加 `.mobile-card-table` 移动端卡片化。截图：[`backup-iphone-390x844.png`](mobile-audit-assets-after/backup-iphone-390x844.png) |
| **2.5 图库页：单列大图、4 行筛选栏占 185px、分类藏抽屉** | 高 | **已解决** | 移动端渲染专属 3 列紧凑 1:1 照片墙（390/360 均 3 列，流畅纵向滚动）+ 顶部横向分类胶囊（全部/照片/视频/实况/截图/检查目录/待传）+ 精简搜索栏与「筛选」Bottom Sheet + 长按 450ms 进入多选底部工具栏。截图：[`gallery-all-390x844.png`](mobile-audit-assets-after/gallery-all-390x844.png)、[`gallery-filter-sheet-390x844.png`](mobile-audit-assets-after/gallery-filter-sheet-390x844.png) |
| **2.5 查看器（Lightbox）：顶栏 6 按钮溢出、文件名挤成 30px、属性入口丢失、缺手势** | 高 | **已解决** | 移动端沉浸式纯黑全屏查看器（`z-index: 1050` 覆盖底栏）：顶栏仅留「返回 + 计数 + 属性」，底栏固定「LIVE/加入待传/下载原图/复制路径」全 `≥44px`；支持单击显隐浮层、左右滑动切图、双击缩放与修复后的双指捏合缩放；点击「属性」弹出底部上滑属性抽屉（长文件名完整折行+复制路径）。截图：[`gallery-lightbox-390x844.png`](mobile-audit-assets-after/gallery-lightbox-390x844.png)、[`gallery-lightbox-info-390x844.png`](mobile-audit-assets-after/gallery-lightbox-info-390x844.png) |
| **2.6 云同步页：缺子 Tab 入口、原生单选框过小** | 高 | **已解决** | 顶部新增可横向滚动子 Tab 胶囊（Google 相册 / 同步到 iPhone / 同步到 Android）；单选/复选行升级 `≥44px` 整行点击区（仅 2 处桌面下载小链接维持默认尺寸，不影响主操作）。截图：[`sync-google-390x844.png`](mobile-audit-assets-after/sync-google-390x844.png) |
| **2.7 设置页：8 分区藏抽屉、备份位置 5 列表格 603px 溢出、关于页链接竖排折字** | 高 | **已解决** | 设置页移动端改为「一级 8 分区列表 → 二级详情页钻取（顶栏返回）」；备份位置 5 列表格在移动端替换为「存储盘卡片」（盘名+主盘徽标+空间进度条+状态+全宽按钮）；关于页版本发布链接改为自动换行胶囊组。截图：[`settings-list-390x844.png`](mobile-audit-assets-after/settings-list-390x844.png)、[`settings-backup-390x844.png`](mobile-audit-assets-after/settings-backup-390x844.png)、[`settings-other-390x844.png`](mobile-audit-assets-after/settings-other-390x844.png) |
| **2.8 通用 `.modal-card` 560px 越界（阻断级）** | 高 | **已解决** | 移动端所有 `.modal-card` / `.modal-card-wide` 转为全宽 Bottom Sheet（`width: 100vw`, `max-height: 88dvh`, 底部 `safe-area`），停止/重启/筛选/更多弹窗实测 `exceedsW = false`、`smallTargets = 0`。截图：[`modal-stop-confirm-390x844.png`](mobile-audit-assets-after/modal-stop-confirm-390x844.png)、[`modal-restart-confirm-360x740.png`](mobile-audit-assets-after/modal-restart-confirm-360x740.png) |
| **2.8 任务中心抽屉遮罩拦截与小按钮** | 中 | **已解决** | 任务中心改为全宽 Bottom Sheet，关闭按钮 `≥44px`，实测 `smallTargets = 0`。截图：[`task-drawer-390x844.png`](mobile-audit-assets-after/task-drawer-390x844.png) |

---

## 2. 自动化探针与实时切换复测结果

- **横向溢出（`horizOverflow`）**：`390×844`（15 屏）、`360×740`（15 屏）、`1280×800`（4 屏）共 34 屏全部 **`0px`**。
- **弹窗越界（`exceedsW`）**：全部 **`false`**（原审计为 `560px` 越界）。
- **表格溢出（`tablesOverflow`）**：移动端全部 **`0`**（原审计设置→备份表格 `603px` 溢出）。
- **触控目标 `<44px`**：30 个移动端复测视口中 28 个为 **`0`**（仅云同步页 2 个次要内联元素），较审计基线（单页最高 14 个）全面达标。
- **视口实时切换保留状态**：在图库页从 `1280×800` 缩放至 `390×844` 再恢复 `1280×800`，实测 `[LIVE-RESIZE] 1280->390->1280 preserved tab: mobile=gallery, desktop=gallery`，无整页重载、路由与已加载照片数据完整保留。

---

## 3. 1280px 桌面大屏无回归确认

- 复测截图：[`desktop-backup-1280x800.png`](mobile-audit-assets-after/desktop-backup-1280x800.png)、[`desktop-gallery-1280x800.png`](mobile-audit-assets-after/desktop-gallery-1280x800.png)、[`desktop-settings-backup-1280x800.png`](mobile-audit-assets-after/desktop-settings-backup-1280x800.png)、[`desktop-settings-other-1280x800.png`](mobile-audit-assets-after/desktop-settings-other-1280x800.png)。
- 所有移动端 CSS 均严格包裹在 `mobile.css` 的 `@media (max-width: 768px)` 中，桌面端顶部 4 标签栏、右侧 5 图标按钮、左侧边栏、SweetAlbum 4 列照片墙、设置→备份 5 列表格与关于页布局均与基线完全一致，无回归。
