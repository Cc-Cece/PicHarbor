// PicHarbor Website JavaScript (Bilingual, Theme, Tabs, Cascading Download Selector, Mobile Encrypted Gate)

const DESKTOP_REPO = "Cc-Cece/PicHarbor";
const DESKTOP_RELEASES_API = `https://api.github.com/repos/${DESKTOP_REPO}/releases?per_page=50`;
const DESKTOP_RELEASES_URL = `https://github.com/${DESKTOP_REPO}/releases`;
const QQ_GROUP_URL = "https://qm.qq.com/q/sTkhSX5HBo";
const MOBILE_VAULT_URL = "mobile-vault.json";
const MOBILE_UNLOCK_STORAGE_KEY = "picharbor-mobile-unlock";
const DESKTOP_CACHE_KEY = "picharbor-desktop-releases-cache-v1";
const DESKTOP_CACHE_TTL_MS = 10 * 60 * 1000;
const MIN_PBKDF2_ITERATIONS = 200000;

const I18N = {
  en: {
    nav_features: "Features",
    nav_safety: "Safety",
    nav_showcase: "Showcase",
    nav_download: "Download",
    nav_docs: "Docs",

    hero_badge: "Open Source • Local-First Photo Harbor",
    hero_title_1: "Your iPhone & Android Photos,",
    hero_title_2: "Safely Backed Up.",
    hero_subtitle: "Lossless local photo & video backup for iPhone (AFC USB) and Android (FTP). Keep original quality, browse offline, and sync seamlessly.",
    btn_download_gui: "Download Desktop GUI",
    btn_qq_group: "Join QQ Group",
    btn_github: "GitHub",
    hero_notice_tag: "Beta",
    hero_notice_text: "iPhone & Android mobile apps are now in beta test. Join the QQ group to get access.",

    sec_features_tag: "Core Capabilities",
    sec_features_title: "Engineered for Reliability & Data Safety",
    sec_features_sub: "No cloud lock-in, no lossy compression, and no accidental deletion. Built on high-performance .NET 10.",

    feat_1_title: "Lossless iPhone USB Archiving",
    feat_1_desc: "Direct Apple File Conduit (AFC) protocol over USB. Eliminates MTP crashes and corrupt files while fully preserving Live Photos and RAW files.",

    feat_2_title: "Android FTP Wireless Backup",
    feat_2_desc: "Connect over local Wi-Fi via FTP to back up original photos and videos. Supports multi-device identification and smart incremental backups.",

    feat_3_title: "Offline SQLite Index & Search",
    feat_3_desc: "Instant offline search without connecting devices. Filter by date, camera model, media type, or GPS coordinates with gallery lightbox.",

    feat_4_title: "Restore & Sync to iPhone",
    feat_4_desc: "Export organized sync albums back into iOS Photos via iTunes or Apple Devices, keeping Live Photo motion pairs completely intact.",

    feat_5_title: "Android Incremental Sync",
    feat_5_desc: "High-speed FTP synchronization to Android devices. Smart journal skips already archived media to prevent duplicate transfers.",

    feat_6_title: "Google Photos Cloud Backup",
    feat_6_desc: "Integrated gpmc bridge supporting Pixel original quality (unlimited quota) or Storage Saver, with automatic retry and album grouping.",

    sec_showcase_tag: "Showcase",
    sec_showcase_title: "Simple, Fast, and Controllable",
    sec_showcase_sub: "Modern desktop app and scriptable tools sharing the same lossless local SQLite database.",

    tab_btn_iphone: "📥 iPhone USB",
    tab_btn_android: "🤖 Android FTP",
    tab_btn_restore: "🔄 Multi-Device Sync",
    tab_btn_gphotos: "☁️ Google Photos",
    tab_btn_cli: "⚡ Terminal CLI",

    tab_iphone_h3: "Native AFC High-Speed Archiving",
    tab_iphone_p: "Bypasses flaky Windows MTP. Employs atomic write pipelines and SQLite journaling so unplugging mid-copy safely resumes upon reconnect.",
    tab_iphone_li1: "Direct AFC protocol via Apple usbmuxd service",
    tab_iphone_li2: "Flexible scope: full roll, date range, or DCIM folder",
    tab_iphone_li3: "Automatic organization: month, year-month, year, or flat",

    tab_android_h3: "Back Up Android Albums to PC",
    tab_android_p: "Start an FTP server on your phone and connect in seconds. Select target albums for rapid incremental backup to local storage.",
    tab_android_li1: "Quick Wi-Fi connection via phone FTP address & port",
    tab_android_li2: "Album-level selection with device identification",
    tab_android_li3: "Keep a local gallery for offline browsing and later restore",
    tab_android_example: "Android Connection Steps",
    tab_android_example_1: "1. Start FTP server on phone (same local network)",
    tab_android_example_2: "2. Enter IP & credentials in PicHarbor GUI",
    tab_android_example_3: "3. Choose albums and local destination directory",
    tab_android_example_4: "4. Click to start incremental backup",

    tab_restore_h3: "Cross-Device Migration & Restore",
    tab_restore_p: "Effortlessly send archived photos to new phones. Synchronize back into iOS Photos, or upload directly to Android over FTP.",
    tab_restore_li1: "Retains Live Photo motion pairs and edit sidecars",
    tab_restore_li2: "Auto-pairing with device identifier",
    tab_restore_li3: "Smart incremental skip using local journal",

    tab_gphotos_h3: "Google Photos Cloud Integration",
    tab_gphotos_p: "Integrated gpmc cloud bridge with automatic token capture and support for Pixel unlimited storage tier.",
    tab_gphotos_li1: "Built-in login window to capture OAuth credentials",
    tab_gphotos_li2: "Supports Pixel Original (unlimited) or Storage Saver",
    tab_gphotos_li3: "Multi-threaded upload with automatic rate backoff",

    tab_cli_h3: "Scriptable CLI with Live Dashboard",
    tab_cli_p: "Designed for automation, headless tasks, or power users. Features real-time terminal progress indicators.",
    tab_cli_li1: "Atomic resume on Ctrl+C or disconnect",
    tab_cli_li2: "Dry-run simulation mode (--dry-run)",
    tab_cli_li3: "Offline lossless archive reorganizer",

    sec_safety_tag: "Safety by Design",
    sec_safety_title: "Keep Originals. Verify Your Backups.",
    sec_safety_sub: "Read-only architecture and atomic write pipelines ensure phone photos stay untouched and local backups stay intact.",
    safety_1_title: "Strict Read-Only Contract",
    safety_1_desc: "The core engine strictly reads media and does not import or execute any write/delete commands against connected devices.",
    safety_2_title: "Atomic Write Pipeline",
    safety_2_desc: "Transfers write to temporary files and verify byte integrity before atomic rename, preventing 0-byte corrupt files.",
    safety_3_title: "Disconnect Watchdog",
    safety_3_desc: "Active heartbeat monitor safely records completed progress if cable unplugs, smoothly resuming upon reconnection.",

    sec_download_tag: "Get Started",
    sec_download_title: "Download PicHarbor",
    sec_download_sub: "Select your platform, edition, and release channel to get the right build.",

    dl_label_platform: "Platform",
    dl_label_variant: "Edition",
    dl_label_channel: "Channel",

    dl_variant_gui: "Desktop App (WPF)",
    dl_variant_server: "Server Web Edition",
    dl_variant_cli: "Command Line (CLI)",

    dl_channel_beta: "Beta / Prerelease",
    dl_channel_stable: "Stable",

    dl_loading: "Loading latest release metadata...",
    dl_api_fallback_notice: "Unable to fetch live release data from GitHub API (rate-limited or offline). You can still download directly from the GitHub Releases page.",
    dl_no_asset_notice: "No matching package was found in the selected release. Open GitHub Releases to browse all available files.",
    dl_open_releases_btn: "Open GitHub Releases",

    dl_title_gui: "PicHarbor Desktop (WPF)",
    dl_desc_gui: "Portable single-file Windows desktop app for lossless iPhone/Android backup, offline gallery browsing, and cross-device restore.",
    dl_title_server: "PicHarbor Server (Web Edition)",
    dl_desc_server: "Self-contained single-file web server with built-in UI, thumbnail/transcode engine, USB/FTP/wireless backup, and Google Photos sync.",
    dl_title_cli: "PicHarbor CLI",
    dl_desc_cli: "Portable single-file terminal tool for automated scripts, scheduled backups, and headless archive management.",
    dl_title_docker: "PicHarbor Server (Docker)",
    dl_desc_docker: "Multi-architecture Docker build (linux/amd64 & linux/arm64) using the repository Dockerfile and docker-compose.yml. Default port: 5080.",
    dl_title_android: "PicHarbor for Android",
    dl_desc_android: "Signed Android APK for local wireless photo backup and cross-device transfer with PicHarbor Desktop / Server.",
    dl_title_ios: "PicHarbor for iOS",
    dl_desc_ios: "Unsigned iOS IPA for local wireless photo backup and transfer. Requires sideloading and periodic re-signing.",

    dl_btn_download: "Download {file}",
    dl_sha256_link: "SHA-256 Checksum",
    dl_other_arch_summary: "Other architectures & packages ({count})",
    dl_other_arch_download: "Download",

    dl_docker_compose_label: "Quick start with Docker Compose (build from source)",
    dl_docker_run_summary: "Multi-arch buildx & docker run example",
    dl_docker_doc_link: "Read Server & Docker Deployment Guide",
    dl_docker_copy: "Copy",
    cmd_copied: "Copied!",

    dl_gate_title: "Mobile Download Access Gate",
    dl_gate_desc: "To prevent redistribution and provide timely setup support, mobile builds require an access code shared in our official QQ group.",
    dl_gate_placeholder: "Enter 6-character access code",
    dl_gate_unlock_btn: "Unlock Download",
    dl_gate_unlocking: "Verifying...",
    dl_gate_qq_hint: "Don't have an access code yet?",
    dl_gate_qq_btn: "Join QQ Group for Access Code",
    dl_gate_error_empty: "Please enter the 6-character access code.",
    dl_gate_error_wrong: "Incorrect access code. Please retry in {sec}s.",
    dl_gate_error_cooldown: "Too many attempts. Please wait {sec}s before trying again.",
    dl_gate_error_vault: "Failed to load encrypted mobile release data. Please refresh the page.",
    dl_gate_error_crypto: "Your browser does not support WebCrypto (HTTPS or localhost is required).",
    dl_gate_lock_btn: "Lock / Switch access code",

    dl_ios_guide_title: "iOS Sideloading & Auto-Renewal Guide",
    dl_ios_guide_desc: "This IPA is unsigned and cannot be installed directly from Safari. Sign and install it with a sideloading tool (such as SideStore, AltStore, or Sideloadly) and enable periodic auto-refresh.",
    dl_ios_guide_link: "Read iOS Sideloading & Auto-Renewal Guide",

    dl_android_guide_title: "Android Installation Notes",
    dl_android_guide_desc: "Download the APK file and tap to install directly on your device. If prompted by Android, enable \"Install unknown apps\" for your browser or file manager in system settings.",
    dl_android_guide_link: "Read Android Quick Start Guide",

    release_notes_label: "View changelog and SHA-256 verification on",
    release_notes_link: "GitHub Releases",

    steps_title: "Quick 3-Step Setup",
    step_1_title: "1. Prepare Phone",
    step_1_desc: "iPhone: connect via USB and tap Trust. Android: turn on phone FTP server.",
    step_2_title: "2. Connect in App",
    step_2_desc: "Open PicHarbor.Gui.exe and select your device to verify connection.",
    step_3_title: "3. Start Backup",
    step_3_desc: "Choose photo albums and local directory, then start lossless backup.",

    footer_desc: "A local-first, lossless photo management and backup tool for Windows. Protecting your irreplaceable memories with engineering rigor.",
    footer_links_title: "Links",
    footer_resources_title: "Resources",
    footer_manifest: "Manifest Schema",
    footer_troubleshoot: "Troubleshooting",
    footer_license: "GNU GPLv3 License",
    footer_attrib: "Acknowledgements: Based on ideas from get-and-see (MIT), gpmc (MIT), and PCL (other).",
    footer_author_notice: "The author opposes using this project to drive traffic or for marketing. Please do not impersonate the official project or falsely claim the author's endorsement.",
    footer_copy: "PicHarbor Open Source Project. Released under GNU GPLv3."
  },
  zh: {
    nav_features: "功能特性",
    nav_safety: "安全保证",
    nav_showcase: "界面演示",
    nav_download: "下载软件",
    nav_docs: "参考文档",

    hero_badge: "开源项目 • 本地化照片安全避风港",
    hero_title_1: "iPhone 与 Android 相册",
    hero_title_2: "本地无损备份与管理",
    hero_subtitle: "iPhone 通过 USB（AFC）、Android 通过 FTP，将原始照片视频无损备份至本地电脑。支持离线图册浏览与跨设备同步。",
    btn_download_gui: "下载桌面客户端 (GUI)",
    btn_qq_group: "加入 QQ 群",
    btn_github: "访问 GitHub 仓库",
    hero_notice_tag: "移动端内测",
    hero_notice_text: "已支持 iPhone 端与安卓端内测，加群即可获取体验",

    sec_features_tag: "核心功能",
    sec_features_title: "为数据安全与绝对可靠性而设计",
    sec_features_sub: "无云端厂商锁定、无有损画质压缩、杜绝意外误删。基于高性能 .NET 10 构建。",

    feat_1_title: "iPhone USB 无损直接归档",
    feat_1_desc: "直连原生 AFC 协议，规避 Windows MTP 断连与 0 字节损坏文件，完整保留 Live Photo、RAW 与编辑关联。",

    feat_2_title: "Android FTP 无线极速备份",
    feat_2_desc: "局域网无线连接手机，选择相册极速备份原始照片视频，支持多设备标识与智能增量。",

    feat_3_title: "SQLite 离线即时检索与画廊",
    feat_3_desc: "无需插手机即可离线秒级检索。支持时间、机型、类型与 GPS 多维筛选，内置大图与视频播放。",

    feat_4_title: "一键导出恢复至 iPhone",
    feat_4_desc: "一键生成标准同步相册，配合 iTunes / Apple Devices 导回 iOS 相册，完美保留实况照片动态效果。",

    feat_5_title: "Android 极速恢复与增量同步",
    feat_5_desc: "通过 FTP 极速上传媒体至 Android 设备，基于数据库智能跳过已有文件，避免重复传输。",

    feat_6_title: "Google 相册云端备份集成",
    feat_6_desc: "集成 gpmc 桥接工具，支持 Pixel 原画（不计配额）与节省空间画质，自动按年月归类并支持重试。",

    sec_showcase_tag: "界面演示",
    sec_showcase_title: "简单、极速、一切尽在掌控",
    sec_showcase_sub: "功能完备的现代化桌面客户端与高效命令行工具，共享同一本地无损数据库。",

    tab_btn_iphone: "📥 iPhone USB 归档",
    tab_btn_android: "🤖 Android FTP 备份",
    tab_btn_restore: "🔄 跨设备同步恢复",
    tab_btn_gphotos: "☁️ Google 相册",
    tab_btn_cli: "⚡ 命令行 CLI",

    tab_iphone_h3: "真正的原生 AFC 高速无损归档",
    tab_iphone_p: "摆脱 Windows 资源管理器 MTP 协议的卡死与断流。基于原子写入机制，中途拔线重新连接自动无缝续传。",
    tab_iphone_li1: "通过 usbmuxd 服务直连原生 AFC 协议",
    tab_iphone_li2: "灵活范围：全量相机胶卷、日期区间或 DCIM 子目录",
    tab_iphone_li3: "多种目录结构：月份、年月层级、年份或平铺",

    tab_android_h3: "将 Android 相册备份到电脑",
    tab_android_p: "手机开启 FTP 服务，客户端秒级连接，选择相册即可将原始照片视频增量备份至电脑本地。",
    tab_android_li1: "局域网直连手机 FTP 地址与端口",
    tab_android_li2: "按相册选择范围，支持多设备历史识别",
    tab_android_li3: "备份后可离线浏览本地图册，支持随时恢复",
    tab_android_example: "Android 连接步骤",
    tab_android_example_1: "1. 手机在同一 Wi-Fi 下开启 FTP 服务",
    tab_android_example_2: "2. 在客户端填入地址并点击连接",
    tab_android_example_3: "3. 勾选要备份的相册与本地保存目录",
    tab_android_example_4: "4. 开始增量备份，在任务中心查看进度",

    tab_restore_h3: "多端跨设备同步与恢复",
    tab_restore_p: "轻松将备份的照片导出至新手机。既可借助 iTunes / Apple Devices 导回 iPhone，亦可通过局域网 FTP 极速同步至 Android 设备。",
    tab_restore_li1: "完整保留实况照片（Live Photo）与编辑记录",
    tab_restore_li2: "Android 端自动配对设备标识",
    tab_restore_li3: "基于数据库记录的智能增量跳过，不重复传输",

    tab_gphotos_h3: "Google 相册云端备份无缝衔接",
    tab_gphotos_p: "集成 gpmc 云端桥接工具，提供内置窗口登录认证，完整支持 Pixel 专属不计配额画质上传。",
    tab_gphotos_li1: "内置窗口自动捕获登录凭据",
    tab_gphotos_li2: "支持 Pixel 原画质（无限配额）或节省空间画质",
    tab_gphotos_li3: "多线程并发上传与网络抖动自动退避重试",

    tab_cli_h3: "可脚本化调用的命令行与实时看板",
    tab_cli_p: "专为自动化脚本、定时任务或进阶用户设计。内置美观的终端交互式实时进度看板。",
    tab_cli_li1: "Ctrl+C 或断开拔线后安全保存，可直接续传",
    tab_cli_li2: "支持仅扫描计划不实际写入的预览模式 (--dry-run)",
    tab_cli_li3: "支持电脑本地零拷贝目录重整 (reorganize)",

    sec_safety_tag: "安全设计理念",
    sec_safety_title: "保留原始文件，核验本地备份",
    sec_safety_sub: "iPhone AFC 备份仅读取相机胶卷，不修改其中的原始文件。结合传输记录与完整性校验，守护每一张照片。",
    safety_1_title: "架构级只读合约保证",
    safety_1_desc: "核心底层代码严格遵循只读协议，绝不引用、不执行任何修改或写入手机存储的指令。",
    safety_2_title: "原子写入与完整性校验",
    safety_2_desc: "文件先写入 .partial 临时文件，严格核验字节大小无误后原子重命名到位，绝无半截损坏文件。",
    safety_3_title: "断连看门狗机制",
    safety_3_desc: "毫秒级心跳检测，中途拔出手机或进入休眠时自动保存进度，重新连接后平滑断点续传。",

    sec_download_tag: "即刻体验",
    sec_download_title: "获取 PicHarbor",
    sec_download_sub: "按平台、形态与发布通道筛选，一键获取适合当前设备的版本。",

    dl_label_platform: "平台",
    dl_label_variant: "形态",
    dl_label_channel: "通道",

    dl_variant_gui: "桌面版 (WPF)",
    dl_variant_server: "Server Web 版",
    dl_variant_cli: "命令行 (CLI)",

    dl_channel_beta: "测试版",
    dl_channel_stable: "稳定版",

    dl_loading: "正在获取最新版本信息...",
    dl_api_fallback_notice: "无法从 GitHub API 获取实时版本列表（可能触发匿名限流或网络不可达），已回退至 GitHub Releases 页面。",
    dl_no_asset_notice: "当前所选版本中未找到对应安装包，可前往 GitHub Releases 页面查看全部文件。",
    dl_open_releases_btn: "前往 GitHub Releases",

    dl_title_gui: "PicHarbor 桌面版 (WPF)",
    dl_desc_gui: "适用于 Windows 的独立单文件桌面应用，支持 iPhone / Android 无损备份、离线画廊检索与跨设备恢复。",
    dl_title_server: "PicHarbor Server (Web 版)",
    dl_desc_server: "跨平台真单文件服务端，内置 Web 前端、缩略图/转码、USB/FTP/无线备份及 Google 相册同步。",
    dl_title_cli: "PicHarbor 命令行工具 (CLI)",
    dl_desc_cli: "跨平台单文件终端程序，适合自动化脚本、定时任务与无头环境备份管理。",
    dl_title_docker: "PicHarbor Server (Docker)",
    dl_desc_docker: "基于仓库根目录 Dockerfile 与 docker-compose.yml 支持 linux/amd64 与 linux/arm64 多架构自构建运行，默认监听 5080 端口。",
    dl_title_android: "PicHarbor Android 端",
    dl_desc_android: "已签名的 Android 安装包 (APK)，支持局域网无线备份与跨设备照片互传。",
    dl_title_ios: "PicHarbor iOS 端",
    dl_desc_ios: "未签名 iOS 安装包 (IPA)，支持无线备份与电脑互传，需配合侧载工具签名安装。",

    dl_btn_download: "下载 {file}",
    dl_sha256_link: "SHA-256 校验",
    dl_other_arch_summary: "其他架构与安装包 ({count})",
    dl_other_arch_download: "下载",

    dl_docker_compose_label: "使用 Docker Compose 一键构建启动",
    dl_docker_run_summary: "查看多架构 buildx 与 docker run 示例",
    dl_docker_doc_link: "查看 Server 与 Docker 部署文档",
    dl_docker_copy: "复制",
    cmd_copied: "已复制！",

    dl_gate_title: "移动端下载访问门禁",
    dl_gate_desc: "延续 QQ 群内测传统，移动端安装包需输入群内发放的 6 位访问码解锁下载。",
    dl_gate_placeholder: "请输入 6 位访问码",
    dl_gate_unlock_btn: "解锁下载",
    dl_gate_unlocking: "正在验证...",
    dl_gate_qq_hint: "还没有访问码？",
    dl_gate_qq_btn: "加入 QQ 群获取访问码",
    dl_gate_error_empty: "请输入 6 位访问码。",
    dl_gate_error_wrong: "访问码不正确，请 {sec} 秒后重试。",
    dl_gate_error_cooldown: "尝试过于频繁，请等待 {sec} 秒后再试。",
    dl_gate_error_vault: "无法加载移动端加密数据，请刷新页面后重试。",
    dl_gate_error_crypto: "当前浏览器环境不支持 WebCrypto（需通过 HTTPS 或 localhost 访问）。",
    dl_gate_lock_btn: "重新锁定 / 更换访问码",

    dl_ios_guide_title: "iOS 侧载与自刷新说明",
    dl_ios_guide_desc: "该安装包为未签名 IPA，无法在 Safari 中直接安装。请使用侧载工具（如 SideStore、AltStore、Sideloadly）签名安装并配置定期自刷新。",
    dl_ios_guide_link: "查看 iOS 侧载与自刷新指南",

    dl_android_guide_title: "Android 安装说明",
    dl_android_guide_desc: "下载 APK 后点击直接安装；如系统提示安全限制，请在系统设置中允许当前浏览器或文件管理器「安装未知来源应用」。",
    dl_android_guide_link: "查看 Android 快速上手与安装说明",

    release_notes_label: "查看版本详细更新日志与 SHA-256 校验和：",
    release_notes_link: "GitHub Releases 页面",

    steps_title: "快速上手三步法",
    step_1_title: "1. 准备手机连接",
    step_1_desc: "iPhone 用 USB 连接电脑并解锁信任；Android 在同一 Wi-Fi 下开启 FTP 服务。",
    step_2_title: "2. 在客户端中连接",
    step_2_desc: "打开 PicHarbor.Gui.exe，选择对应设备类型并完成一键连接测试。",
    step_3_title: "3. 勾选相册，开始备份",
    step_3_desc: "选择目标相册与电脑存储目录，点击即可开始无损增量归档。",

    footer_desc: "一款面向 Windows 的本地化、无损照片管理与备份工具。以严苛的工程实践守护每一份无可替代的珍贵回忆。",
    footer_links_title: "相关链接",
    footer_resources_title: "参考资料",
    footer_manifest: "数据库清单说明",
    footer_troubleshoot: "故障排除与常见问题",
    footer_license: "GNU GPLv3 开源协议",
    footer_attrib: "开源致谢：部分思路与组件参考自 get-and-see (MIT) 、 gpmc (MIT) 与 PCL (other)。",
    footer_author_notice: "作者反对利用本项目引流、营销。请勿冒充官方或虚称作者背书。",
    footer_copy: "PicHarbor 开源项目。采用 GNU GPLv3 协议开源。"
  }
};

let currentLang = "zh";

const state = {
  platform: "windows",
  variant: "gui",
  channel: "beta",
  desktopLoading: true,
  desktopApiFailed: false,
  desktopReleases: [], // raw non-draft GitHub releases sorted newest first
  mobileVault: null,
  mobileVaultError: false,
  mobileUnlocked: false,
  mobilePayload: null,
  mobileLiveChannels: null, // optional refreshed channels after unlock
  gateFailCount: 0,
  gateCooldownUntil: 0,
  gateErrorKey: "",
  gateBusy: false
};

function t(key, vars = null) {
  const dict = I18N[currentLang] || I18N.en;
  let str = dict[key] ?? I18N.en[key] ?? key;
  if (vars) {
    for (const [k, v] of Object.entries(vars)) {
      str = str.replaceAll(`{${k}}`, String(v));
    }
  }
  return str;
}

function escapeHtml(str) {
  return String(str ?? "")
    .replaceAll("&", "&amp;")
    .replaceAll("<", "&lt;")
    .replaceAll(">", "&gt;")
    .replaceAll('"', "&quot;")
    .replaceAll("'", "&#39;");
}

function formatBytes(bytes) {
  if (!Number.isFinite(bytes) || bytes <= 0) return "";
  const units = ["B", "KB", "MB", "GB"];
  let value = bytes;
  let idx = 0;
  while (value >= 1024 && idx < units.length - 1) {
    value /= 1024;
    idx++;
  }
  return `${value.toFixed(idx >= 2 ? 1 : 0)} ${units[idx]}`;
}

function formatDate(isoString) {
  if (!isoString) return "";
  const d = new Date(isoString);
  if (Number.isNaN(d.getTime())) return "";
  const y = d.getFullYear();
  const m = String(d.getMonth() + 1).padStart(2, "0");
  const day = String(d.getDate()).padStart(2, "0");
  return `${y}-${m}-${day}`;
}

// ==================== Language / Theme / Tabs ====================

function setLanguage(lang) {
  if (!I18N[lang]) return;
  currentLang = lang;
  document.documentElement.lang = lang === "zh" ? "zh-CN" : "en";
  localStorage.setItem("picharbor-lang", lang);

  const dict = I18N[lang];
  document.querySelectorAll("[data-i18n]").forEach((el) => {
    const key = el.getAttribute("data-i18n");
    if (dict[key]) {
      el.textContent = dict[key];
    }
  });

  const langToggleBtn = document.getElementById("langToggle");
  if (langToggleBtn) {
    langToggleBtn.textContent = lang === "zh" ? "English" : "中文";
  }

  renderDownloadArea();
}

function initLanguage() {
  const saved = localStorage.getItem("picharbor-lang");
  if (saved && I18N[saved]) {
    setLanguage(saved);
  } else {
    const navLang = navigator.language || navigator.userLanguage || "";
    setLanguage(navLang.startsWith("zh") ? "zh" : "en");
  }

  const langToggleBtn = document.getElementById("langToggle");
  if (langToggleBtn) {
    langToggleBtn.addEventListener("click", () => {
      setLanguage(currentLang === "en" ? "zh" : "en");
    });
  }
}

function initTheme() {
  const themeToggleBtn = document.getElementById("themeToggle");
  const savedTheme = localStorage.getItem("picharbor-theme");
  const prefersDark = window.matchMedia("(prefers-color-scheme: dark)").matches;

  const activeTheme = savedTheme || (prefersDark ? "dark" : "light");
  document.documentElement.setAttribute("data-theme", activeTheme);
  updateThemeIcon(activeTheme);

  if (themeToggleBtn) {
    themeToggleBtn.addEventListener("click", () => {
      const current = document.documentElement.getAttribute("data-theme");
      const next = current === "light" ? "dark" : "light";
      document.documentElement.setAttribute("data-theme", next);
      localStorage.setItem("picharbor-theme", next);
      updateThemeIcon(next);
    });
  }
}

function updateThemeIcon(theme) {
  const icon = document.getElementById("themeIcon");
  if (!icon) return;
  if (theme === "light") {
    icon.innerHTML = `<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="5"></circle><line x1="12" y1="1" x2="12" y2="3"></line><line x1="12" y1="21" x2="12" y2="23"></line><line x1="4.22" y1="4.22" x2="5.64" y2="5.64"></line><line x1="18.36" y1="18.36" x2="19.78" y2="19.78"></line><line x1="1" y1="12" x2="3" y2="12"></line><line x1="21" y1="12" x2="23" y2="12"></line><line x1="4.22" y1="19.78" x2="5.64" y2="18.36"></line><line x1="18.36" y1="5.64" x2="19.78" y2="4.22"></line></svg>`;
  } else {
    icon.innerHTML = `<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M21 12.79A9 9 0 1 1 11.21 3 7 7 0 0 0 21 12.79z"></path></svg>`;
  }
}

function initTabs() {
  const tabs = document.querySelectorAll(".tab-btn");
  tabs.forEach((tab) => {
    tab.addEventListener("click", () => {
      const targetId = tab.getAttribute("data-tab");
      document.querySelectorAll(".tab-btn").forEach((b) => b.classList.remove("active"));
      document.querySelectorAll(".tab-content").forEach((c) => c.classList.remove("active"));

      tab.classList.add("active");
      const targetContent = document.getElementById(targetId);
      if (targetContent) {
        targetContent.classList.add("active");
      }
    });
  });
}

// ==================== UA Pre-selection ====================

function detectInitialSelection(uaInput, platformInput, maxTouchPointsInput) {
  const ua = String(uaInput ?? navigator.userAgent ?? "");
  const plat = String(platformInput ?? navigator.platform ?? "");
  const touchPoints = Number(maxTouchPointsInput ?? navigator.maxTouchPoints ?? 0);

  if (/iPhone|iPad|iPod/i.test(ua) || (/Macintosh/i.test(ua) && touchPoints > 1)) {
    return { platform: "ios", variant: null };
  }
  if (/Android/i.test(ua)) {
    return { platform: "android", variant: null };
  }
  if (/Windows|Win32|Win64/i.test(ua)) {
    return { platform: "windows", variant: "gui" };
  }
  if (/Macintosh|Mac OS X|MacIntel|MacARM/i.test(ua)) {
    return { platform: "macos", variant: "server" };
  }
  if (/Linux|X11/i.test(ua)) {
    return { platform: "linux", variant: "server" };
  }
  if (/Win/i.test(plat)) {
    return { platform: "windows", variant: "gui" };
  }
  if (/Mac/i.test(plat)) {
    return { platform: "macos", variant: "server" };
  }
  if (/Linux/i.test(plat)) {
    return { platform: "linux", variant: "server" };
  }
  return { platform: "windows", variant: "gui" };
}

function getAvailableVariants(platform) {
  if (platform === "windows") return ["gui", "server", "cli"];
  if (platform === "macos" || platform === "linux") return ["server", "cli"];
  return []; // android, ios, docker hide variant selector
}

function isMobilePlatform(platform) {
  return platform === "android" || platform === "ios";
}

// ==================== Desktop/Server/CLI Asset Mapping ====================

function findDesktopChecksumUrl(assets, assetName, variant, releaseHtmlUrl) {
  const exact = assets.find((a) => a.name.toLowerCase() === `${assetName.toLowerCase()}.sha256`);
  if (exact) return exact.browser_download_url;

  const preferredSum = variant === "server"
    ? "PicHarbor.Server-SHA256SUMS.txt"
    : "PicHarbor-Desktop-CLI-SHA256SUMS.txt";
  const sumFile =
    assets.find((a) => a.name.toLowerCase() === preferredSum.toLowerCase()) ||
    assets.find((a) => /SHA256SUMS\.txt$/i.test(a.name));
  if (sumFile) return sumFile.browser_download_url;

  return releaseHtmlUrl;
}

function classifyDesktopAsset(asset) {
  const name = asset.name || "";
  // Ignore checksum files and login helpers
  if (/\.sha256$/i.test(name) || /SHA256SUMS\.txt$/i.test(name) || /login[-_]?helper/i.test(name)) {
    return null;
  }

  // Windows Desktop WPF GUI
  if (/^PicHarbor\.Gui\.exe$/i.test(name)) {
    return { platform: "windows", variant: "gui", arch: "win-x64", archLabel: "Windows x64 (EXE)", priority: 1 };
  }

  // Server Web Edition (5 platforms + macOS DMG packages)
  if (/^PicHarbor\.Server-win-x64\.exe$/i.test(name)) {
    return { platform: "windows", variant: "server", arch: "win-x64", archLabel: "Windows x64 (EXE)", priority: 1 };
  }
  if (/^PicHarbor\.Server-linux-x64$/i.test(name)) {
    return { platform: "linux", variant: "server", arch: "linux-x64", archLabel: "Linux x64", priority: 1 };
  }
  if (/^PicHarbor\.Server-linux-arm64$/i.test(name)) {
    return { platform: "linux", variant: "server", arch: "linux-arm64", archLabel: "Linux ARM64", priority: 2 };
  }
  if (/^PicHarbor\.Server-osx-arm64$/i.test(name)) {
    return { platform: "macos", variant: "server", arch: "osx-arm64", archLabel: "macOS Apple Silicon (arm64)", priority: 1 };
  }
  if (/^PicHarbor\.Server-osx-x64$/i.test(name)) {
    return { platform: "macos", variant: "server", arch: "osx-x64", archLabel: "macOS Intel (x64)", priority: 2 };
  }
  if (/^PicHarbor-.*-osx-arm64\.dmg$/i.test(name)) {
    return { platform: "macos", variant: "server", arch: "osx-arm64-dmg", archLabel: "macOS Apple Silicon (DMG)", priority: 3 };
  }
  if (/^PicHarbor-.*-osx-x64\.dmg$/i.test(name)) {
    return { platform: "macos", variant: "server", arch: "osx-x64-dmg", archLabel: "macOS Intel (DMG)", priority: 4 };
  }

  // CLI (5 platforms + legacy v2.7.1 picharbor.exe)
  if (/^picharbor-win-x64\.exe$/i.test(name) || /^picharbor\.exe$/i.test(name)) {
    return { platform: "windows", variant: "cli", arch: "win-x64", archLabel: "Windows x64 (EXE)", priority: 1 };
  }
  if (/^picharbor-linux-x64$/i.test(name)) {
    return { platform: "linux", variant: "cli", arch: "linux-x64", archLabel: "Linux x64", priority: 1 };
  }
  if (/^picharbor-linux-arm64$/i.test(name)) {
    return { platform: "linux", variant: "cli", arch: "linux-arm64", archLabel: "Linux ARM64", priority: 2 };
  }
  if (/^picharbor-osx-arm64$/i.test(name)) {
    return { platform: "macos", variant: "cli", arch: "osx-arm64", archLabel: "macOS Apple Silicon (arm64)", priority: 1 };
  }
  if (/^picharbor-osx-x64$/i.test(name)) {
    return { platform: "macos", variant: "cli", arch: "osx-x64", archLabel: "macOS Intel (x64)", priority: 2 };
  }

  return null;
}

function extractMatchingDesktopRelease(releases, platform, variant, wantPrerelease) {
  for (const rel of releases) {
    if (Boolean(rel.prerelease) !== wantPrerelease) continue;
    const assets = Array.isArray(rel.assets) ? rel.assets : [];

    if (platform === "docker") {
      // A release supports Docker Server if it includes PicHarbor.Server-* artifacts
      const hasServer = assets.some((a) => /^PicHarbor\.Server-/i.test(a.name));
      if (hasServer) {
        return {
          tag: rel.tag_name,
          prerelease: Boolean(rel.prerelease),
          publishedAt: rel.published_at,
          releaseUrl: rel.html_url,
          assets: []
        };
      }
      continue;
    }

    const matched = [];
    for (const a of assets) {
      const meta = classifyDesktopAsset(a);
      if (meta && meta.platform === platform && meta.variant === variant) {
        matched.push({
          name: a.name,
          arch: meta.arch,
          archLabel: meta.archLabel,
          priority: meta.priority,
          size: a.size,
          url: a.browser_download_url,
          sha256Url: findDesktopChecksumUrl(assets, a.name, variant, rel.html_url)
        });
      }
    }

    if (matched.length > 0) {
      matched.sort((a, b) => a.priority - b.priority);
      return {
        tag: rel.tag_name,
        prerelease: Boolean(rel.prerelease),
        publishedAt: rel.published_at,
        releaseUrl: rel.html_url,
        assets: matched
      };
    }
  }
  return null;
}

function getDesktopChannelData(platform, variant) {
  const beta = extractMatchingDesktopRelease(state.desktopReleases, platform, variant, true);
  const stable = extractMatchingDesktopRelease(state.desktopReleases, platform, variant, false);
  return { beta, stable };
}

function getMobileChannelData(platform) {
  const source = state.mobileLiveChannels || (state.mobilePayload && state.mobilePayload.channels) || {};
  const result = { beta: null, stable: null };
  for (const ch of ["beta", "stable"]) {
    const rel = source[ch];
    if (!rel) continue;
    const list = Array.isArray(rel[platform]) ? rel[platform] : [];
    if (list.length > 0) {
      result[ch] = {
        tag: rel.tag,
        prerelease: ch === "beta",
        publishedAt: rel.publishedAt,
        releaseUrl: rel.releaseUrl,
        assets: list
      };
    }
  }
  return result;
}

function pickDefaultChannel(channelData) {
  const { beta, stable } = channelData;
  if (beta && stable) {
    const betaTime = new Date(beta.publishedAt || 0).getTime();
    const stableTime = new Date(stable.publishedAt || 0).getTime();
    return stableTime >= betaTime ? "stable" : "beta";
  }
  if (stable) return "stable";
  return "beta";
}

// ==================== Fetching Desktop Releases ====================

async function loadDesktopReleases() {
  state.desktopLoading = true;
  state.desktopApiFailed = false;

  // Try short-lived session cache first to reduce anonymous GitHub API hits
  try {
    const cachedRaw = sessionStorage.getItem(DESKTOP_CACHE_KEY);
    if (cachedRaw) {
      const cached = JSON.parse(cachedRaw);
      if (cached && Array.isArray(cached.releases) && Date.now() - cached.ts < DESKTOP_CACHE_TTL_MS) {
        state.desktopReleases = cached.releases;
        state.desktopLoading = false;
        syncChannelSelection(true);
        renderDownloadArea();
        return;
      }
    }
  } catch (_) {}

  try {
    const res = await fetch(DESKTOP_RELEASES_API, {
      headers: { "Accept": "application/vnd.github+json" }
    });
    if (!res.ok) {
      throw new Error(`HTTP ${res.status}`);
    }
    const raw = await res.json();
    if (!Array.isArray(raw)) {
      throw new Error("Invalid response");
    }
    const published = raw
      .filter((r) => !r.draft)
      .sort((a, b) => new Date(b.published_at).getTime() - new Date(a.published_at).getTime());

    state.desktopReleases = published;
    try {
      sessionStorage.setItem(DESKTOP_CACHE_KEY, JSON.stringify({ ts: Date.now(), releases: published }));
    } catch (_) {}
  } catch (_) {
    state.desktopApiFailed = true;
    state.desktopReleases = [];
  } finally {
    state.desktopLoading = false;
    syncChannelSelection(true);
    renderDownloadArea();
  }
}

// ==================== Mobile Encrypted Vault (WebCrypto) ====================

function base64ToBytes(b64) {
  const bin = atob(b64);
  const bytes = new Uint8Array(bin.length);
  for (let i = 0; i < bin.length; i++) {
    bytes[i] = bin.charCodeAt(i);
  }
  return bytes;
}

async function decryptMobileVault(vault, accessCode) {
  if (!window.crypto || !window.crypto.subtle) {
    const err = new Error("WebCrypto unavailable");
    err.code = "CRYPTO_UNAVAILABLE";
    throw err;
  }
  const iterations = Number(vault?.kdf?.iterations || 0);
  if (iterations < MIN_PBKDF2_ITERATIONS) {
    throw new Error("Invalid PBKDF2 iteration count");
  }

  const encoder = new TextEncoder();
  const keyMaterial = await window.crypto.subtle.importKey(
    "raw",
    encoder.encode(accessCode),
    "PBKDF2",
    false,
    ["deriveKey"]
  );

  const aesKey = await window.crypto.subtle.deriveKey(
    {
      name: "PBKDF2",
      salt: base64ToBytes(vault.kdf.salt),
      iterations,
      hash: vault.kdf.hash || "SHA-256"
    },
    keyMaterial,
    { name: "AES-GCM", length: 256 },
    false,
    ["decrypt"]
  );

  const decryptedBuffer = await window.crypto.subtle.decrypt(
    {
      name: "AES-GCM",
      iv: base64ToBytes(vault.cipher.iv)
    },
    aesKey,
    base64ToBytes(vault.ciphertext)
  );

  const jsonText = new TextDecoder().decode(decryptedBuffer);
  const payload = JSON.parse(jsonText);
  if (!payload || typeof payload !== "object" || !payload.channels) {
    throw new Error("Malformed mobile payload");
  }
  return payload;
}

async function loadMobileVault() {
  try {
    const res = await fetch(MOBILE_VAULT_URL, { cache: "no-store" });
    if (!res.ok) throw new Error(`HTTP ${res.status}`);
    const vault = await res.json();
    if (!vault || !vault.vaultId || !vault.ciphertext || !vault.kdf || !vault.cipher) {
      throw new Error("Invalid vault schema");
    }
    state.mobileVault = vault;
    state.mobileVaultError = false;

    // Restore unlock state from localStorage only if vaultId matches current rotated vault
    try {
      const savedRaw = localStorage.getItem(MOBILE_UNLOCK_STORAGE_KEY);
      if (savedRaw) {
        const saved = JSON.parse(savedRaw);
        if (saved && saved.vaultId === vault.vaultId && saved.payload && saved.payload.channels) {
          state.mobileUnlocked = true;
          state.mobilePayload = saved.payload;
          refreshMobileLiveReleases();
        } else {
          // Vault rotated — invalidate stale unlock cache
          localStorage.removeItem(MOBILE_UNLOCK_STORAGE_KEY);
        }
      }
    } catch (_) {
      localStorage.removeItem(MOBILE_UNLOCK_STORAGE_KEY);
    }
  } catch (_) {
    state.mobileVaultError = true;
  }

  if (isMobilePlatform(state.platform)) {
    syncChannelSelection(true);
    renderDownloadArea();
  }
}

async function refreshMobileLiveReleases() {
  // Only called AFTER successful unlock, using the decrypted API URL
  const apiUrl = state.mobilePayload?.releasesApiUrl;
  if (!apiUrl) return;
  try {
    const res = await fetch(apiUrl, { headers: { "Accept": "application/vnd.github+json" } });
    if (!res.ok) return;
    const raw = await res.json();
    if (!Array.isArray(raw)) return;

    const published = raw
      .filter((r) => !r.draft)
      .sort((a, b) => new Date(b.published_at).getTime() - new Date(a.published_at).getTime());

    const parseRel = (rel) => {
      if (!rel) return null;
      const assets = Array.isArray(rel.assets) ? rel.assets : [];
      const findSum = (name) => {
        const exact = assets.find((a) => a.name.toLowerCase() === `${name.toLowerCase()}.sha256`);
        if (exact) return exact.browser_download_url;
        const sums = assets.find((a) => /^SHA256SUMS\.txt$/i.test(a.name));
        return sums ? sums.browser_download_url : rel.html_url;
      };
      return {
        tag: rel.tag_name,
        prerelease: Boolean(rel.prerelease),
        publishedAt: rel.published_at,
        releaseUrl: rel.html_url,
        android: assets
          .filter((a) => /^PicHarbor-Android-.*\.apk$/i.test(a.name))
          .map((a, idx) => ({
            name: a.name,
            arch: /arm64/i.test(a.name) ? "arm64" : "universal",
            archLabel: /arm64/i.test(a.name) ? "Android ARM64 (APK)" : "Android (APK)",
            size: a.size,
            url: a.browser_download_url,
            sha256Url: findSum(a.name),
            primary: idx === 0
          })),
        ios: assets
          .filter((a) => /^PicHarbor-iOS-.*\.ipa$/i.test(a.name))
          .map((a, idx) => ({
            name: a.name,
            arch: "unsigned-ipa",
            archLabel: "iOS (Unsigned IPA)",
            size: a.size,
            url: a.browser_download_url,
            sha256Url: findSum(a.name),
            primary: idx === 0
          }))
      };
    };

    const beta = parseRel(published.find((r) => r.prerelease));
    const stable = parseRel(published.find((r) => !r.prerelease));
    const channels = {};
    if (beta) channels.beta = beta;
    if (stable) channels.stable = stable;
    if (channels.beta || channels.stable) {
      state.mobileLiveChannels = channels;
      if (isMobilePlatform(state.platform) && state.mobileUnlocked) {
        syncChannelSelection(false);
        renderDownloadArea();
      }
    }
  } catch (_) {
    // Silent fallback to encrypted snapshot inside mobilePayload
  }
}

async function handleGateSubmit(rawInput) {
  if (state.gateBusy) return;
  const now = Date.now();
  if (now < state.gateCooldownUntil) {
    const sec = Math.ceil((state.gateCooldownUntil - now) / 1000);
    setGateError(t("dl_gate_error_cooldown", { sec }));
    return;
  }

  const code = String(rawInput || "").trim().toUpperCase();
  if (!code) {
    setGateError(t("dl_gate_error_empty"));
    return;
  }

  if (!state.mobileVault) {
    await loadMobileVault();
  }
  if (!state.mobileVault) {
    setGateError(t("dl_gate_error_vault"));
    return;
  }

  state.gateBusy = true;
  renderGateBusyState(true);

  try {
    const payload = await decryptMobileVault(state.mobileVault, code);
    state.mobileUnlocked = true;
    state.mobilePayload = payload;
    state.gateFailCount = 0;
    state.gateCooldownUntil = 0;
    state.gateErrorKey = "";

    try {
      localStorage.setItem(
        MOBILE_UNLOCK_STORAGE_KEY,
        JSON.stringify({ vaultId: state.mobileVault.vaultId, payload })
      );
    } catch (_) {}

    refreshMobileLiveReleases();
    syncChannelSelection(true);
    renderDownloadArea();
  } catch (err) {
    if (err && err.code === "CRYPTO_UNAVAILABLE") {
      setGateError(t("dl_gate_error_crypto"));
    } else {
      state.gateFailCount += 1;
      const delayMs = Math.min(800 * Math.pow(2, state.gateFailCount - 1), 10000);
      state.gateCooldownUntil = Date.now() + delayMs;
      const sec = Math.max(1, Math.ceil(delayMs / 1000));
      setGateError(t("dl_gate_error_wrong", { sec }));

      await new Promise((resolve) => setTimeout(resolve, delayMs));
    }
  } finally {
    state.gateBusy = false;
    if (!state.mobileUnlocked) {
      renderGateBusyState(false);
    }
  }
}

function setGateError(msg) {
  const errEl = document.getElementById("gateError");
  if (errEl) {
    errEl.textContent = msg;
  }
}

function renderGateBusyState(busy) {
  const btn = document.getElementById("gateSubmitBtn");
  const input = document.getElementById("gateCodeInput");
  if (btn) {
    btn.disabled = busy;
    btn.textContent = busy ? t("dl_gate_unlocking") : t("dl_gate_unlock_btn");
  }
  if (input) {
    input.disabled = busy;
  }
}

function lockMobileAccess() {
  state.mobileUnlocked = false;
  state.mobilePayload = null;
  state.mobileLiveChannels = null;
  try {
    localStorage.removeItem(MOBILE_UNLOCK_STORAGE_KEY);
  } catch (_) {}
  syncChannelSelection(true);
  renderDownloadArea();
}

// ==================== Cascading Controls & Rendering ====================

function syncVariantOptions() {
  const variantField = document.getElementById("variantField");
  const variantSelect = document.getElementById("variantSelect");
  if (!variantField || !variantSelect) return;

  const variants = getAvailableVariants(state.platform);
  if (variants.length === 0) {
    variantField.hidden = true;
    state.variant = null;
    return;
  }

  variantField.hidden = false;
  if (!variants.includes(state.variant)) {
    state.variant = variants[0];
  }

  variantSelect.innerHTML = variants
    .map((v) => `<option value="${v}">${escapeHtml(t(`dl_variant_${v}`))}</option>`)
    .join("");
  variantSelect.value = state.variant;
}

function syncChannelSelection(preferLatestDefault) {
  const channelField = document.getElementById("channelField");
  const channelSelect = document.getElementById("channelSelect");
  if (!channelField || !channelSelect) return;

  // Hide channel selector for locked mobile platforms (do not leak mobile release channels before unlock)
  if (isMobilePlatform(state.platform) && !state.mobileUnlocked) {
    channelField.hidden = true;
    return;
  }

  // When desktop API failed, hide channel selector and show fallback directly
  if (!isMobilePlatform(state.platform) && state.desktopApiFailed) {
    channelField.hidden = true;
    return;
  }

  const channelData = isMobilePlatform(state.platform)
    ? getMobileChannelData(state.platform)
    : getDesktopChannelData(state.platform, state.variant);

  const availableChannels = [];
  if (channelData.beta) availableChannels.push("beta");
  if (channelData.stable) availableChannels.push("stable");

  // Always show at least beta while loading or if only beta exists; only show stable when stable release exists
  if (availableChannels.length === 0) {
    availableChannels.push("beta");
  }

  channelField.hidden = false;

  if (preferLatestDefault || !availableChannels.includes(state.channel)) {
    state.channel = pickDefaultChannel(channelData);
  }

  channelSelect.innerHTML = availableChannels
    .map((ch) => `<option value="${ch}">${escapeHtml(t(`dl_channel_${ch}`))}</option>`)
    .join("");
  channelSelect.value = state.channel;
}

function renderDownloadArea() {
  const platformSelect = document.getElementById("platformSelect");
  const noticeEl = document.getElementById("downloadNotice");
  const resultEl = document.getElementById("downloadResult");
  const releaseLinkEl = document.getElementById("releaseLink");
  if (!platformSelect || !resultEl) return;

  platformSelect.value = state.platform;
  syncVariantOptions();
  syncChannelSelection(false);

  if (noticeEl) {
    noticeEl.hidden = true;
    noticeEl.className = "dl-notice";
    noticeEl.textContent = "";
  }

  // Mobile platforms (Android / iOS)
  if (isMobilePlatform(state.platform)) {
    if (!state.mobileUnlocked) {
      if (releaseLinkEl) releaseLinkEl.href = DESKTOP_RELEASES_URL;
      renderMobileGate(resultEl);
      return;
    }
    const channelData = getMobileChannelData(state.platform);
    const activeRel = channelData[state.channel] || channelData.beta || channelData.stable;
    if (releaseLinkEl && activeRel?.releaseUrl) {
      releaseLinkEl.href = activeRel.releaseUrl;
    }
    renderMobileUnlockedResult(resultEl, activeRel);
    return;
  }

  // Desktop / Server / CLI / Docker
  if (state.desktopLoading) {
    resultEl.innerHTML = `<div class="dl-loading">${escapeHtml(t("dl_loading"))}</div>`;
    return;
  }

  if (state.platform === "docker") {
    const channelData = getDesktopChannelData("docker", null);
    const activeRel = channelData[state.channel] || channelData.beta || channelData.stable;
    if (releaseLinkEl) {
      releaseLinkEl.href = activeRel?.releaseUrl || DESKTOP_RELEASES_URL;
    }
    renderDockerResult(resultEl, activeRel);
    return;
  }

  if (state.desktopApiFailed) {
    if (noticeEl) {
      noticeEl.hidden = false;
      noticeEl.className = "dl-notice dl-notice-warn";
      noticeEl.textContent = t("dl_api_fallback_notice");
    }
    if (releaseLinkEl) releaseLinkEl.href = DESKTOP_RELEASES_URL;
    renderDesktopFallbackResult(resultEl);
    return;
  }

  const channelData = getDesktopChannelData(state.platform, state.variant);
  const activeRel = channelData[state.channel] || channelData.beta || channelData.stable;

  if (!activeRel || !activeRel.assets || activeRel.assets.length === 0) {
    if (noticeEl) {
      noticeEl.hidden = false;
      noticeEl.className = "dl-notice dl-notice-warn";
      noticeEl.textContent = t("dl_no_asset_notice");
    }
    if (releaseLinkEl) releaseLinkEl.href = DESKTOP_RELEASES_URL;
    renderDesktopFallbackResult(resultEl);
    return;
  }

  if (releaseLinkEl) {
    releaseLinkEl.href = activeRel.releaseUrl || DESKTOP_RELEASES_URL;
  }
  renderBinaryResult(resultEl, {
    title: t(`dl_title_${state.variant}`),
    desc: t(`dl_desc_${state.variant}`),
    release: activeRel,
    extraHtml: ""
  });
}

function renderBinaryResult(container, { title, desc, release, extraHtml }) {
  const primary = release.assets[0];
  const others = release.assets.slice(1);
  const badgeClass = release.prerelease ? "badge-beta" : "badge-stable";
  const badgeText = release.prerelease ? t("dl_channel_beta") : t("dl_channel_stable");

  const metaParts = [
    `<span class="meta-mono">${escapeHtml(release.tag)}</span>`,
    release.publishedAt ? `<span>${escapeHtml(formatDate(release.publishedAt))}</span>` : "",
    primary.size ? `<span>${escapeHtml(formatBytes(primary.size))}</span>` : "",
    `<a href="${escapeHtml(primary.sha256Url || release.releaseUrl)}" target="_blank" rel="noopener">${escapeHtml(t("dl_sha256_link"))}</a>`
  ].filter(Boolean);

  let otherArchHtml = "";
  if (others.length > 0) {
    const items = others
      .map(
        (asset) => `
      <div class="other-arch-item">
        <div class="other-arch-info">
          <span class="other-arch-label">${escapeHtml(asset.archLabel)}</span>
          <span class="other-arch-file">${escapeHtml(asset.name)}${asset.size ? ` · ${escapeHtml(formatBytes(asset.size))}` : ""}</span>
        </div>
        <div class="other-arch-links">
          <a href="${escapeHtml(asset.url)}" rel="noopener">${escapeHtml(t("dl_other_arch_download"))}</a>
          <a href="${escapeHtml(asset.sha256Url || release.releaseUrl)}" target="_blank" rel="noopener">SHA-256</a>
        </div>
      </div>`
      )
      .join("");

    otherArchHtml = `
    <details class="other-arch-details">
      <summary>${escapeHtml(t("dl_other_arch_summary", { count: others.length }))}</summary>
      <div class="other-arch-list">${items}</div>
    </details>`;
  }

  container.innerHTML = `
    <div class="result-header">
      <h3 class="result-title">${escapeHtml(title)}</h3>
      <span class="channel-badge ${badgeClass}">${escapeHtml(badgeText)}</span>
    </div>
    <p class="result-desc">${escapeHtml(desc)}</p>
    <div class="result-primary-action">
      <a id="primaryDownloadBtn" href="${escapeHtml(primary.url)}" class="btn btn-primary btn-lg btn-download-main" rel="noopener">
        <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"></path><polyline points="7 10 12 15 17 10"></polyline><line x1="12" y1="15" x2="12" y2="3"></line></svg>
        <span>${escapeHtml(t("dl_btn_download", { file: primary.name }))}</span>
      </a>
      <div class="result-meta">${metaParts.join('<span class="meta-sep">·</span>')}</div>
    </div>
    ${otherArchHtml}
    ${extraHtml || ""}
  `;
}

function renderDesktopFallbackResult(container) {
  const variantKey = state.variant || "gui";
  container.innerHTML = `
    <div class="result-header">
      <h3 class="result-title">${escapeHtml(t(`dl_title_${variantKey}`))}</h3>
    </div>
    <p class="result-desc">${escapeHtml(t(`dl_desc_${variantKey}`))}</p>
    <div class="result-primary-action">
      <a id="primaryDownloadBtn" href="${escapeHtml(DESKTOP_RELEASES_URL)}" target="_blank" rel="noopener" class="btn btn-primary btn-lg btn-download-main">
        <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6"></path><polyline points="15 3 21 3 21 9"></polyline><line x1="10" y1="14" x2="21" y2="3"></line></svg>
        <span>${escapeHtml(t("dl_open_releases_btn"))}</span>
      </a>
    </div>
  `;
}

function renderDockerResult(container, release) {
  const tag = release?.tag || "";
  const docUrl = tag
    ? `https://github.com/${DESKTOP_REPO}/blob/${encodeURIComponent(tag)}/docs/server-deployment.md`
    : DESKTOP_RELEASES_URL;

  const composeCmd = [
    `git clone https://github.com/${DESKTOP_REPO}.git`,
    `cd PicHarbor${tag ? ` && git checkout ${tag}` : ""}`,
    `# Generate password hash & start (image: picharbor-server:latest)`,
    `PICHARBOR_PASSWORD_HASH='pbkdf2-sha256$...' docker compose up -d --build`
  ].join("\n");

  const runCmd = [
    `docker buildx build --platform linux/amd64,linux/arm64 -t picharbor-server:latest .`,
    `docker run -d --name picharbor-server -p 5080:5080 \\`,
    `  -e PicHarbor__BindMode=server \\`,
    `  -e PicHarbor__PasswordHash='pbkdf2-sha256$...' \\`,
    `  -v picharbor_archive:/data/archive \\`,
    `  -v picharbor_config:/data/config \\`,
    `  -v picharbor_cache:/data/cache \\`,
    `  picharbor-server:latest`
  ].join("\n");

  const badgeHtml = release
    ? `<span class="channel-badge ${release.prerelease ? "badge-beta" : "badge-stable"}">${escapeHtml(
        release.prerelease ? t("dl_channel_beta") : t("dl_channel_stable")
      )}</span>`
    : `<span class="channel-badge">linux/amd64 · linux/arm64</span>`;

  const metaHtml = release
    ? `<div class="result-meta">
        <span class="meta-mono">${escapeHtml(release.tag)}</span>
        <span class="meta-sep">·</span>
        <span>${escapeHtml(formatDate(release.publishedAt))}</span>
        <span class="meta-sep">·</span>
        <span>linux/amd64, linux/arm64</span>
        <span class="meta-sep">·</span>
        <a href="${escapeHtml(docUrl)}" target="_blank" rel="noopener">${escapeHtml(t("dl_docker_doc_link"))}</a>
      </div>`
    : `<div class="result-meta">
        <span>linux/amd64, linux/arm64</span>
        <span class="meta-sep">·</span>
        <a href="${escapeHtml(docUrl)}" target="_blank" rel="noopener">${escapeHtml(t("dl_docker_doc_link"))}</a>
      </div>`;

  container.innerHTML = `
    <div class="result-header">
      <h3 class="result-title">${escapeHtml(t("dl_title_docker"))}</h3>
      ${badgeHtml}
    </div>
    <p class="result-desc">${escapeHtml(t("dl_desc_docker"))}</p>
    <div class="docker-cmd-box">
      <div class="docker-cmd-header">
        <span>${escapeHtml(t("dl_docker_compose_label"))}</span>
        <button type="button" class="btn-copy-inline" data-copy-target="dockerComposeCode">${escapeHtml(t("dl_docker_copy"))}</button>
      </div>
      <pre class="docker-cmd-code" id="dockerComposeCode">${escapeHtml(composeCmd)}</pre>
    </div>
    ${metaHtml}
    <details class="other-arch-details">
      <summary>${escapeHtml(t("dl_docker_run_summary"))}</summary>
      <div style="padding: 12px 14px;">
        <div class="docker-cmd-box" style="margin-bottom: 0;">
          <div class="docker-cmd-header">
            <span>docker buildx / docker run</span>
            <button type="button" class="btn-copy-inline" data-copy-target="dockerRunCode">${escapeHtml(t("dl_docker_copy"))}</button>
          </div>
          <pre class="docker-cmd-code" id="dockerRunCode">${escapeHtml(runCmd)}</pre>
        </div>
      </div>
    </details>
  `;

  bindInlineCopyButtons(container);
}

function renderMobileGate(container) {
  container.innerHTML = `
    <div class="mobile-gate">
      <div class="gate-header">
        <div class="gate-icon">
          <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="11" width="18" height="11" rx="2" ry="2"></rect><path d="M7 11V7a5 5 0 0 1 10 0v4"></path></svg>
        </div>
        <h3>${escapeHtml(t("dl_gate_title"))}</h3>
      </div>
      <p class="gate-desc">${escapeHtml(t("dl_gate_desc"))}</p>
      <form id="mobileGateForm" class="gate-form" autocomplete="off">
        <input
          id="gateCodeInput"
          type="text"
          class="gate-input"
          maxlength="12"
          inputmode="text"
          spellcheck="false"
          autocomplete="off"
          placeholder="${escapeHtml(t("dl_gate_placeholder"))}"
          aria-label="${escapeHtml(t("dl_gate_placeholder"))}"
        />
        <button id="gateSubmitBtn" type="submit" class="btn btn-primary">${escapeHtml(t("dl_gate_unlock_btn"))}</button>
      </form>
      <div id="gateError" class="gate-error" role="alert"></div>
      <div class="gate-qq-row">
        <span class="gate-qq-hint">${escapeHtml(t("dl_gate_qq_hint"))}</span>
        <a href="${escapeHtml(QQ_GROUP_URL)}" target="_blank" rel="noopener" class="btn btn-qq-glow">
          <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M17 21v-2a4 4 0 0 0-4-4H5a4 4 0 0 0-4 4v2"></path><circle cx="9" cy="7" r="4"></circle><path d="M23 21v-2a4 4 0 0 0-3-3.87"></path><path d="M16 3.13a4 4 0 0 1 0 7.75"></path></svg>
          <span>${escapeHtml(t("dl_gate_qq_btn"))}</span>
        </a>
      </div>
    </div>
  `;

  const form = document.getElementById("mobileGateForm");
  const input = document.getElementById("gateCodeInput");
  if (form && input) {
    form.addEventListener("submit", (e) => {
      e.preventDefault();
      handleGateSubmit(input.value);
    });
  }
}

function renderMobileUnlockedResult(container, release) {
  if (!release || !release.assets || release.assets.length === 0) {
    const fallbackUrl = state.mobilePayload?.releasesPageUrl || DESKTOP_RELEASES_URL;
    container.innerHTML = `
      <div class="result-header">
        <h3 class="result-title">${escapeHtml(t(`dl_title_${state.platform}`))}</h3>
      </div>
      <p class="result-desc">${escapeHtml(t("dl_no_asset_notice"))}</p>
      <div class="result-primary-action">
        <a id="primaryDownloadBtn" href="${escapeHtml(fallbackUrl)}" target="_blank" rel="noopener" class="btn btn-primary btn-lg btn-download-main">
          <span>${escapeHtml(t("dl_open_releases_btn"))}</span>
        </a>
      </div>
      <div class="gate-lock-bar">
        <button type="button" id="mobileLockBtn" class="btn-link-muted">${escapeHtml(t("dl_gate_lock_btn"))}</button>
      </div>
    `;
    const lockBtn = document.getElementById("mobileLockBtn");
    if (lockBtn) lockBtn.addEventListener("click", lockMobileAccess);
    return;
  }

  let guideHtml = "";
  if (state.platform === "ios") {
    const iosGuides = state.mobilePayload?.guides?.ios || {};
    const guideUrl = currentLang === "zh"
      ? (iosGuides.zh || iosGuides.en || release.releaseUrl)
      : (iosGuides.en || iosGuides.zh || release.releaseUrl);
    guideHtml = `
      <div class="mobile-guide-box">
        <div class="mobile-guide-title">${escapeHtml(t("dl_ios_guide_title"))}</div>
        <p class="mobile-guide-desc">${escapeHtml(t("dl_ios_guide_desc"))}</p>
        <a href="${escapeHtml(guideUrl)}" target="_blank" rel="noopener" class="mobile-guide-link">
          <span>${escapeHtml(t("dl_ios_guide_link"))}</span>
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6"></path><polyline points="15 3 21 3 21 9"></polyline><line x1="10" y1="14" x2="21" y2="3"></line></svg>
        </a>
      </div>
    `;
  } else if (state.platform === "android") {
    const androidGuides = state.mobilePayload?.guides?.android || {};
    const guideUrl = currentLang === "zh"
      ? (androidGuides.zh || androidGuides.en || release.releaseUrl)
      : (androidGuides.en || androidGuides.zh || release.releaseUrl);
    guideHtml = `
      <div class="mobile-guide-box">
        <div class="mobile-guide-title">${escapeHtml(t("dl_android_guide_title"))}</div>
        <p class="mobile-guide-desc">${escapeHtml(t("dl_android_guide_desc"))}</p>
        <a href="${escapeHtml(guideUrl)}" target="_blank" rel="noopener" class="mobile-guide-link">
          <span>${escapeHtml(t("dl_android_guide_link"))}</span>
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6"></path><polyline points="15 3 21 3 21 9"></polyline><line x1="10" y1="14" x2="21" y2="3"></line></svg>
        </a>
      </div>
    `;
  }

  const lockBarHtml = `
    <div class="gate-lock-bar">
      <button type="button" id="mobileLockBtn" class="btn-link-muted">${escapeHtml(t("dl_gate_lock_btn"))}</button>
    </div>
  `;

  renderBinaryResult(container, {
    title: t(`dl_title_${state.platform}`),
    desc: t(`dl_desc_${state.platform}`),
    release,
    extraHtml: guideHtml + lockBarHtml
  });

  const lockBtn = document.getElementById("mobileLockBtn");
  if (lockBtn) {
    lockBtn.addEventListener("click", lockMobileAccess);
  }
}

function bindInlineCopyButtons(root) {
  root.querySelectorAll(".btn-copy-inline").forEach((btn) => {
    btn.addEventListener("click", async () => {
      const targetId = btn.getAttribute("data-copy-target");
      const codeEl = targetId ? document.getElementById(targetId) : null;
      const text = codeEl ? codeEl.textContent : "";
      if (!text) return;
      try {
        await navigator.clipboard.writeText(text);
        const original = btn.textContent;
        btn.textContent = t("cmd_copied");
        setTimeout(() => {
          btn.textContent = original;
        }, 1800);
      } catch (_) {}
    });
  });
}

function initDownloadSelector() {
  const initial = detectInitialSelection();
  state.platform = initial.platform;
  state.variant = initial.variant;

  const platformSelect = document.getElementById("platformSelect");
  const variantSelect = document.getElementById("variantSelect");
  const channelSelect = document.getElementById("channelSelect");

  if (platformSelect) {
    platformSelect.value = state.platform;
    platformSelect.addEventListener("change", () => {
      state.platform = platformSelect.value;
      const variants = getAvailableVariants(state.platform);
      if (variants.length > 0 && !variants.includes(state.variant)) {
        state.variant = state.platform === "windows" ? "gui" : "server";
      } else if (variants.length === 0) {
        state.variant = null;
      }
      syncChannelSelection(true);
      renderDownloadArea();
    });
  }

  if (variantSelect) {
    variantSelect.addEventListener("change", () => {
      state.variant = variantSelect.value;
      syncChannelSelection(true);
      renderDownloadArea();
    });
  }

  if (channelSelect) {
    channelSelect.addEventListener("change", () => {
      state.channel = channelSelect.value;
      renderDownloadArea();
    });
  }

  renderDownloadArea();
  loadDesktopReleases();
  loadMobileVault();
}

document.addEventListener("DOMContentLoaded", () => {
  initLanguage();
  initTheme();
  initTabs();
  initDownloadSelector();
});
