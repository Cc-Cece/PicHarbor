export type Lang = 'zh-CN' | 'en' | 'zh-HK';

export interface FeatureItem {
  icon: string;
  title: string;
  description: string;
}

export interface StepItem {
  number: string;
  icon: string;
  title: string;
  description: string;
}

export interface ShowcaseItem {
  id: string;
  tabLabel: string;
  title: string;
  description: string;
  image: string;
  alt: string;
  points: string[];
}

export interface SecurityItem {
  icon: string;
  title: string;
  description: string;
}

export interface FaqItem {
  question: string;
  answer: string;
}

export interface DownloadI18n {
  platformLabel: string;
  variantLabel: string;
  channelLabel: string;
  platforms: {
    windows: string;
    macos: string;
    linux: string;
    docker: string;
    android: string;
    ios: string;
  };
  variants: {
    gui: string;
    server: string;
    cli: string;
  };
  channels: {
    beta: string;
    stable: string;
  };
  loading: string;
  apiFallbackNotice: string;
  noAssetNotice: string;
  openReleasesBtn: string;
  titles: {
    gui: string;
    server: string;
    cli: string;
    docker: string;
    android: string;
    ios: string;
  };
  descriptions: {
    gui: string;
    server: string;
    cli: string;
    docker: string;
    android: string;
    ios: string;
  };
  downloadBtn: string;
  sha256Link: string;
  otherArchSummary: string;
  otherArchDownload: string;
  dockerComposeLabel: string;
  dockerRunSummary: string;
  dockerDocLink: string;
  copyBtn: string;
  copiedBtn: string;
  gateTitle: string;
  gateDesc: string;
  gatePlaceholder: string;
  gateUnlockBtn: string;
  gateUnlocking: string;
  gateQqHint: string;
  gateQqBtn: string;
  gateErrorEmpty: string;
  gateErrorWrong: string;
  gateErrorCooldown: string;
  gateErrorVault: string;
  gateErrorCrypto: string;
  gateLockBtn: string;
  iosGuideTitle: string;
  iosGuideDesc: string;
  iosGuideLink: string;
  androidGuideTitle: string;
  androidGuideDesc: string;
  androidGuideLink: string;
  releaseNotesLabel: string;
  releaseNotesLink: string;
  guideLang: 'zh' | 'en';
}

export interface SiteTranslation {
  lang: Lang;
  htmlLang: string;
  ogLocale: string;
  label: string;
  shortLabel: string;
  path: string;
  seo: {
    title: string;
    description: string;
    keywords: string;
  };
  nav: {
    features: string;
    howItWorks: string;
    showcase: string;
    security: string;
    faq: string;
    download: string;
    github: string;
    themeToggle: string;
    langSwitch: string;
    menuToggle: string;
  };
  hero: {
    badge: string;
    title: string;
    subtitle: string;
    primaryCta: string;
    secondaryCta: string;
    qqCta: string;
    platformsNote: string;
    screenshotAlt: string;
  };
  features: {
    tagline: string;
    title: string;
    subtitle: string;
    items: FeatureItem[];
  };
  howItWorks: {
    tagline: string;
    title: string;
    subtitle: string;
    steps: StepItem[];
  };
  showcase: {
    tagline: string;
    title: string;
    subtitle: string;
    items: ShowcaseItem[];
  };
  security: {
    tagline: string;
    title: string;
    subtitle: string;
    items: SecurityItem[];
  };
  download: {
    tagline: string;
    title: string;
    subtitle: string;
    client: DownloadI18n;
  };
  faq: {
    tagline: string;
    title: string;
    subtitle: string;
    items: FaqItem[];
  };
  cta: {
    title: string;
    subtitle: string;
    primaryBtn: string;
    secondaryBtn: string;
  };
  footer: {
    description: string;
    projectHeading: string;
    communityHeading: string;
    links: {
      github: string;
      releases: string;
      docs: string;
      serverGuide: string;
      qqGroup: string;
      issues: string;
      license: string;
    };
    acknowledgements: string;
    notice: string;
    copyright: string;
  };
}

export const LANG_LIST: { lang: Lang; label: string; shortLabel: string; path: string }[] = [
  { lang: 'zh-CN', label: '简体中文', shortLabel: '简中', path: '/' },
  { lang: 'en', label: 'English', shortLabel: 'EN', path: '/en/' },
  { lang: 'zh-HK', label: '繁體中文（香港）', shortLabel: '繁中', path: '/zh-hk/' },
];

export const TRANSLATIONS: Record<Lang, SiteTranslation> = {
  'zh-CN': {
    lang: 'zh-CN',
    htmlLang: 'zh-CN',
    ogLocale: 'zh_CN',
    label: '简体中文',
    shortLabel: '简中',
    path: '/',
    seo: {
      title: 'PicHarbor — 本地优先的照片备份与管理工具',
      description:
        '把手机照片原画质备份到自己的电脑或 NAS，支持 USB、局域网无线和 FTP，并可按需同步到 Google 相册。提供桌面端、跨平台 Server Web 版、CLI 与 iOS / Android 移动端，免费开源（GNU GPLv3）。',
      keywords:
        'PicHarbor, 照片备份, iPhone 备份, Android 备份, 本地相册, NAS 相册, Google 相册同步, 开源照片管理',
    },
    nav: {
      features: '核心特性',
      howItWorks: '工作方式',
      showcase: '界面展示',
      security: '安全与隐私',
      faq: '常见问题',
      download: '下载',
      github: 'GitHub',
      themeToggle: '切换深浅主题',
      langSwitch: '切换语言',
      menuToggle: '打开菜单',
    },
    hero: {
      badge: '免费开源 · GNU GPLv3 · 本地优先',
      title: '把手机照片先存回自己的电脑或 NAS',
      subtitle:
        'PicHarbor 是一款本地优先的照片备份与管理工具。通过 USB、无线配对或 FTP 将 iPhone 和 Android 照片原画质归档到你的硬盘，并可按需同步到 Google 相册（支持不计配额原画质）。',
      primaryCta: '前往下载',
      secondaryCta: 'GitHub 源码',
      qqCta: '加入 QQ 群',
      platformsNote: '支持 Windows 桌面版 · 跨平台 Server Web / Docker · CLI · iOS / Android 移动端',
      screenshotAlt: 'PicHarbor 桌面端存储库概览与设备列表界面',
    },
    features: {
      tagline: '核心特性',
      title: '不依赖云盘，自己掌握每一张照片',
      subtitle: '围绕日常备份和长期保存设计，没有订阅费，也不强制上传到第三方服务器。',
      items: [
        {
          icon: 'tabler:database',
          title: '本地优先，文件直接归你所有',
          description:
            '所有照片和视频以普通文件保存在你指定的电脑硬盘或 NAS 目录，配合本地 SQLite 索引离线浏览和搜索，随时可脱离软件直接拷贝。',
        },
        {
          icon: 'tabler:usb',
          title: 'USB、无线与 FTP 多方式备份',
          description:
            'iPhone 支持原生 USB（AFC）直连与局域网无线配对；Android 支持无线配对与局域网 FTP。按文件指纹增量去重，完整保留实况照片和 RAW。',
        },
        {
          icon: 'tabler:cloud-upload',
          title: '可选同步到 Google 相册',
          description:
            '本地备份完成后，可按需把照片同步到 Google 相册，支持 Pixel 原画质（不计配额）与节省空间模式，断网自动重试。',
        },
        {
          icon: 'tabler:server',
          title: '桌面、Server Web、CLI 与移动端齐全',
          description:
            'Windows 上可直接用 WPF 桌面版；Linux、macOS 或 NAS 可运行单文件 Server Web 版或 Docker；自动化任务可用 CLI；手机端支持无线互传。',
        },
        {
          icon: 'tabler:search',
          title: '离线检索与跨设备回传',
          description:
            '不用插手机就能按时间、设备、媒体类型筛选历史照片，也能把归档的照片重新同步回 iPhone 或 Android 新设备。',
        },
        {
          icon: 'tabler:shield-check',
          title: '免费开源，数据不经第三方中转',
          description:
            '代码以 GNU GPLv3 开源，没有账号系统，不收集照片或使用数据。照片只在你的手机、电脑/NAS 以及你主动配置的云端之间流转。',
        },
      ],
    },
    howItWorks: {
      tagline: '工作方式',
      title: '三步完成备份：手机 → 电脑 / NAS → 云端',
      subtitle: '先把原图稳妥落盘，再决定是否同步到云端，顺序可控、随时可停。',
      steps: [
        {
          number: '01',
          icon: 'tabler:device-mobile',
          title: '连接你的手机',
          description:
            'iPhone 插上 USB 线并点击信任，或在局域网内扫码配对移动端；Android 开启局域网无线配对或 FTP 服务，几秒即可发现设备。',
        },
        {
          number: '02',
          icon: 'tabler:folder',
          title: '增量归档到电脑或 NAS',
          description:
            '选好相册、日期范围和本地存储目录。PicHarbor 自动跳过已备份文件，保留原始拍摄时间、HEIC/RAW 与实况照片。',
        },
        {
          number: '03',
          icon: 'tabler:cloud-upload',
          title: '按需同步云端或回传新机',
          description:
            '本地落盘后即可离线翻看图库；需要异地备份时再开启 Google 相册同步（支持不计配额原画质），换手机时也能一键回传。',
        },
      ],
    },
    showcase: {
      tagline: '界面展示',
      title: '来自实际版本的界面截图',
      subtitle: '以下截图均直接取自仓库现有桌面端与命令行界面，所见即所得。',
      items: [
        {
          id: 'overview',
          tabLabel: '存储库概览',
          title: '一目了然的设备与本地存储库状态',
          description:
            '左侧列出已连接的 iPhone、Android 和配对设备，右侧实时展示已归档数量、图库占用空间与磁盘余量，并支持跨磁盘文件指纹防重。',
          image: '/assets/screenshots/overview.png',
          alt: 'PicHarbor 桌面端存储库概览截图',
          points: [
            '同一界面切换 iPhone USB、FTP 与局域网配对连接',
            '跨驱动器文件指纹去重，避免换盘后重复归档',
            '清晰显示当前归档路径与剩余可用空间',
          ],
        },
        {
          id: 'connection',
          tabLabel: '无线扫码配对',
          title: '局域网扫码配对，无需数据线',
          description:
            '在电脑端打开连接信息即可生成配对二维码与 6 位配对码，手机端扫码即可在同一局域网内建立加密直连。',
          image: '/assets/screenshots/connection.png',
          alt: 'PicHarbor 局域网二维码配对弹窗截图',
          points: [
            '局域网直连传输，不经过外网服务器中转',
            '展示证书指纹与配对码，核对设备更直观',
            '随时可以重新生成配对码或添加新手机',
          ],
        },
        {
          id: 'scope',
          tabLabel: '备份范围与过滤',
          title: '精细控制要备份的相册与文件类型',
          description:
            '支持按日期区间、相册列表、照片/视频类型以及最小文件体积进行过滤，自动排除缓存、缩略图和回收站目录。',
          image: '/assets/screenshots/scope.png',
          alt: 'PicHarbor 备份范围与过滤设置截图',
          points: [
            '支持近 30 天、近 90 天、近 1 年或自定义日期范围',
            '可按相册单独勾选，实时统计预计备份项数与体积',
            '过滤普通小图的同时保留实况照片动态部分',
          ],
        },
        {
          id: 'cli',
          tabLabel: '命令行 CLI',
          title: '适合脚本和定时任务的终端界面',
          description:
            '命令行版本内置实时进度看板，支持断线续传、--dry-run 预览计划以及离线目录重整，方便接入自动化流程。',
          image: '/assets/cli.png',
          alt: 'PicHarbor CLI 终端实时传输进度截图',
          points: [
            '单文件可执行程序，覆盖 Windows / macOS / Linux',
            '实时显示总进度、当前文件、速率与剩余时间',
            '中断后自动保留已完成进度，重新执行直接续传',
          ],
        },
      ],
    },
    security: {
      tagline: '安全与隐私',
      title: '先保证不弄丢、不改坏，再谈功能',
      subtitle: '照片不可替代，PicHarbor 在传输协议、落盘方式和权限边界上保持克制。',
      items: [
        {
          icon: 'tabler:shield-lock',
          title: '备份过程只读不改手机原图',
          description:
            'USB（AFC）与备份任务只读取设备媒体，不修改、不删除手机相册里的原始文件，备份中断也不会影响手机端数据。',
        },
        {
          icon: 'tabler:file-check',
          title: '原子写入 + 完整性校验',
          description:
            '传输时先写入临时文件，核对字节数一致后再原子重命名到目标路径，避免半截文件或 0 字节损坏文件混入图库；所有发布包附带 SHA-256 校验。',
        },
        {
          icon: 'tabler:lock',
          title: '数据留在本地，支持应用锁',
          description:
            'PicHarbor 没有云端账号和统计上报。所有照片和数据库都在你自己的设备中；Server 模式强制密码保护，桌面版可选本地应用锁。',
        },
      ],
    },
    download: {
      tagline: '下载中心',
      title: '选择适合你设备的版本',
      subtitle: '实时拉取 GitHub Releases 最新构建；移动端安装包通过群内访问码解锁获取。',
      client: {
        platformLabel: '平台',
        variantLabel: '形态',
        channelLabel: '通道',
        platforms: {
          windows: 'Windows',
          macos: 'macOS',
          linux: 'Linux',
          docker: 'Docker (NAS / 服务器)',
          android: 'Android',
          ios: 'iOS',
        },
        variants: {
          gui: '桌面版 (WPF)',
          server: 'Server Web 版',
          cli: '命令行 (CLI)',
        },
        channels: {
          beta: '测试版',
          stable: '稳定版',
        },
        loading: '正在从 GitHub 获取最新版本信息...',
        apiFallbackNotice:
          '暂时无法连接 GitHub API（可能遇到网络限制或匿名限流），你可以直接前往 GitHub Releases 页面下载。',
        noAssetNotice: '当前所选通道未匹配到对应安装包，可前往 GitHub Releases 查看全部文件。',
        openReleasesBtn: '打开 GitHub Releases',
        titles: {
          gui: 'PicHarbor 桌面版 (WPF)',
          server: 'PicHarbor Server (Web 版)',
          cli: 'PicHarbor 命令行工具 (CLI)',
          docker: 'PicHarbor Server (Docker)',
          android: 'PicHarbor Android 端',
          ios: 'PicHarbor iOS 端',
        },
        descriptions: {
          gui: 'Windows 单文件桌面客户端，支持 iPhone / Android 备份、离线图库管理、跨设备回传和 Google 相册同步。',
          server:
            '跨平台单文件服务端，内置 Web 界面、缩略图与转码、USB / FTP / 无线备份以及 Google 相册同步，默认监听 5080 端口。',
          cli: '跨平台单文件命令行工具，适合定时脚本、无头服务器与批量归档整理。',
          docker:
            '支持 linux/amd64 与 linux/arm64 多架构自构建部署，使用仓库根目录 Dockerfile 与 docker-compose.yml，默认端口 5080。',
          android: '已签名的 Android 安装包 (APK)，用于局域网无线备份与和电脑 / Server 互传照片。',
          ios: '未签名 iOS 安装包 (IPA)，用于局域网无线备份与互传，需使用侧载工具签名安装。',
        },
        downloadBtn: '下载 {file}',
        sha256Link: 'SHA-256 校验',
        otherArchSummary: '其他架构与安装包 ({count})',
        otherArchDownload: '下载',
        dockerComposeLabel: '使用 Docker Compose 构建并启动',
        dockerRunSummary: '查看多架构 buildx 与 docker run 命令',
        dockerDocLink: '阅读 Server 与 Docker 部署文档',
        copyBtn: '复制',
        copiedBtn: '已复制',
        gateTitle: '移动端访问码验证',
        gateDesc: '移动端目前面向 QQ 群内测分发，请输入群公告中的 6 位访问码解锁下载链接。',
        gatePlaceholder: '输入 6 位访问码',
        gateUnlockBtn: '解锁下载',
        gateUnlocking: '验证中...',
        gateQqHint: '还没有访问码？',
        gateQqBtn: '加入 QQ 群获取',
        gateErrorEmpty: '请先输入 6 位访问码。',
        gateErrorWrong: '访问码不正确，请 {sec} 秒后重试。',
        gateErrorCooldown: '尝试过于频繁，请等待 {sec} 秒后再试。',
        gateErrorVault: '无法加载移动端加密清单，请刷新页面重试。',
        gateErrorCrypto: '当前浏览器环境不支持 WebCrypto（请通过 HTTPS 或 localhost 访问）。',
        gateLockBtn: '重新锁定 / 更换访问码',
        iosGuideTitle: 'iOS 侧载与定期续签说明',
        iosGuideDesc:
          '该文件为未签名 IPA，无法直接在 Safari 安装。请使用 SideStore、AltStore 或 Sideloadly 等侧载工具签名安装，并开启定期自动刷新。',
        iosGuideLink: '查看 iOS 侧载与自动刷新指南',
        androidGuideTitle: 'Android 安装提示',
        androidGuideDesc:
          '下载 APK 后直接点击安装；如果系统提示安全拦截，请在设置中允许当前浏览器或文件管理器「安装未知应用」。',
        androidGuideLink: '查看 Android 快速上手指南',
        releaseNotesLabel: '完整更新日志与校验文件请查看：',
        releaseNotesLink: 'GitHub Releases',
        guideLang: 'zh',
      },
    },
    faq: {
      tagline: '常见问题',
      title: '使用前你可能关心的问题',
      subtitle: '直接回答大家在群里和 Issue 中问得最多的几个问题。',
      items: [
        {
          question: 'PicHarbor 收费吗？开源协议是什么？',
          answer:
            '完全免费且开源，代码采用 GNU GPLv3 协议发布在 GitHub。没有会员订阅、功能锁或商业引流，也不会向你收取存储费用。',
        },
        {
          question: '我的照片数据存放在哪里？会上传到 PicHarbor 的服务器吗？',
          answer:
            '不会。PicHarbor 没有官方云端存储服务器。照片以原始文件保存在你自己指定的电脑硬盘或 NAS 目录里；只有当你主动配置并启动 Google 相册同步时，数据才会从你本机直接上传到你的 Google 账号。',
        },
        {
          question: '为什么 iOS 端需要侧载，而不是直接在 App Store 下载？',
          answer:
            '作为免费开源个人项目，目前移动端尚未上架 App Store，因此以未签名 IPA 形式提供。你可以配合 SideStore、AltStore 或 Sideloadly 侧载安装并配置自动续签；如果不方便侧载，iPhone 也可以直接通过 USB 线连电脑备份，无需安装手机端。',
        },
        {
          question: '备份会压缩画质，或者删掉手机里的照片吗？',
          answer:
            '都不会。PicHarbor 保持原始文件不变，完整保留 HEIC、RAW、视频和实况照片（Live Photo）动态配对；备份过程只读不删，手机上的原图完全由你自己决定是否清理。',
        },
        {
          question: '移动端下载为什么需要输入访问码？',
          answer:
            '移动端目前仍在内测迭代阶段，为了避免旧包被随意搬运，也方便在遇到连接或侧载问题时及时提供排查支持，访问码统一在官方 QQ 群公告中公布。',
        },
        {
          question: '桌面版、Server Web 版和 Docker 应该选哪一个？',
          answer:
            '主力用 Windows 电脑且习惯桌面软件，选「桌面版 (WPF)」最省心；想在 macOS、Linux、家庭服务器或 NAS 上长期挂着并从浏览器访问，选「Server Web 版」或「Docker」；需要写脚本做定时归档，用「命令行 (CLI)」。',
        },
      ],
    },
    cta: {
      title: '准备好给手机照片找个踏实的去处了吗？',
      subtitle: '单文件即开即用，代码完全开源。现在就可以挑一个适合自己设备的版本试试。',
      primaryBtn: '前往下载中心',
      secondaryBtn: '查看 GitHub 仓库',
    },
    footer: {
      description: '本地优先、免费开源的照片备份与管理工具。让珍贵照片稳妥留在你自己的硬盘里。',
      projectHeading: '项目与文档',
      communityHeading: '社区与协议',
      links: {
        github: 'GitHub 仓库',
        releases: '版本发布 (Releases)',
        docs: '故障排查与文档',
        serverGuide: 'Server / Docker 部署指南',
        qqGroup: '加入官方 QQ 群',
        issues: '提交问题 (Issues)',
        license: 'GNU GPLv3 开源协议',
      },
      acknowledgements: '开源致谢：部分思路与组件参考自 get-and-see (MIT)、gpmc (MIT) 与 PCL。',
      notice: '作者反对利用本项目进行引流或商业营销，请勿冒充官方或虚称作者背书。',
      copyright: '© PicHarbor 开源项目 · GNU GPLv3',
    },
  },

  en: {
    lang: 'en',
    htmlLang: 'en',
    ogLocale: 'en_US',
    label: 'English',
    shortLabel: 'EN',
    path: '/en/',
    seo: {
      title: 'PicHarbor — Local-First Photo Backup & Management',
      description:
        'Back up iPhone and Android photos in original quality to your own PC or NAS over USB, local Wi-Fi, or FTP, with optional Google Photos sync. Desktop WPF, cross-platform Server Web, CLI, and mobile apps. Free and open source (GNU GPLv3).',
      keywords:
        'PicHarbor, local photo backup, iPhone USB backup, Android FTP backup, NAS photo manager, Google Photos sync, open source',
    },
    nav: {
      features: 'Features',
      howItWorks: 'How It Works',
      showcase: 'Interface',
      security: 'Security',
      faq: 'FAQ',
      download: 'Download',
      github: 'GitHub',
      themeToggle: 'Toggle color theme',
      langSwitch: 'Switch language',
      menuToggle: 'Toggle menu',
    },
    hero: {
      badge: 'Free & Open Source · GNU GPLv3 · Local-First',
      title: 'Back up your phone photos to your own PC or NAS first',
      subtitle:
        'PicHarbor is a local-first photo backup and management tool. Archive original-quality photos and videos from iPhone and Android over USB, wireless pairing, or FTP—and optionally sync to Google Photos (including unlimited Pixel original quality).',
      primaryCta: 'Download Now',
      secondaryCta: 'View on GitHub',
      qqCta: 'Join QQ Group',
      platformsNote: 'Windows Desktop (WPF) · Cross-platform Server Web / Docker · CLI · iOS & Android',
      screenshotAlt: 'PicHarbor desktop library overview and connected devices interface',
    },
    features: {
      tagline: 'Core Features',
      title: 'Own your photo library without cloud lock-in',
      subtitle: 'Built for reliable everyday backup and long-term archiving—no subscriptions, no proprietary vaults.',
      items: [
        {
          icon: 'tabler:database',
          title: 'Local-first storage you actually control',
          description:
            'Photos and videos are saved as regular files on your PC or NAS, indexed by a local SQLite database for fast offline browsing. Copy or move your archive anytime without vendor lock-in.',
        },
        {
          icon: 'tabler:usb',
          title: 'USB, wireless pairing, and FTP backup',
          description:
            'Connect iPhones over native USB (AFC) or local wireless pairing; back up Android over wireless pairing or local FTP. Fingerprint deduplication keeps backups incremental while preserving RAW and Live Photos.',
        },
        {
          icon: 'tabler:cloud-upload',
          title: 'Optional Google Photos sync',
          description:
            'Once files are safely on your disk, optionally sync them to Google Photos with support for Pixel unlimited original quality or Storage Saver, complete with automatic retries.',
        },
        {
          icon: 'tabler:server',
          title: 'Desktop, Server Web, CLI, and Mobile',
          description:
            'Use the WPF desktop app on Windows, run the single-file Server Web edition or Docker on Linux/macOS/NAS, script headless jobs with the CLI, and transfer wirelessly from iOS/Android.',
        },
        {
          icon: 'tabler:search',
          title: 'Offline search & cross-device restore',
          description:
            'Filter archived media by date, device, or type without plugging in a phone, and export or push photos back to a new iPhone or Android device whenever needed.',
        },
        {
          icon: 'tabler:shield-check',
          title: 'Open source, zero third-party relays',
          description:
            'Licensed under GNU GPLv3 with no accounts and no telemetry. Your media moves directly between your phone, your computer/NAS, and any cloud destination you explicitly configure.',
        },
      ],
    },
    howItWorks: {
      tagline: 'How It Works',
      title: 'Three clear steps: Phone → PC / NAS → Cloud',
      subtitle: 'Land originals on your own drive first, then optionally sync to the cloud on your terms.',
      steps: [
        {
          number: '01',
          icon: 'tabler:device-mobile',
          title: 'Connect your phone',
          description:
            'Plug in an iPhone via USB and tap Trust, scan a QR code for local wireless pairing, or enable FTP on Android over the same Wi-Fi network.',
        },
        {
          number: '02',
          icon: 'tabler:folder',
          title: 'Archive incrementally to PC or NAS',
          description:
            'Pick albums, date ranges, and your target folder. PicHarbor skips already archived files and preserves original timestamps, HEIC/RAW files, and Live Photo pairs.',
        },
        {
          number: '03',
          icon: 'tabler:cloud-upload',
          title: 'Sync to cloud or restore when ready',
          description:
            'Browse your local gallery offline right away. Optionally sync to Google Photos (unlimited original quality supported) or restore albums to a new phone.',
        },
      ],
    },
    showcase: {
      tagline: 'Interface',
      title: 'Real screenshots from the application',
      subtitle: 'Taken directly from the desktop and CLI builds in this repository.',
      items: [
        {
          id: 'overview',
          tabLabel: 'Library Overview',
          title: 'Clear view of connected devices and local storage',
          description:
            'See connected iPhone, Android, and paired devices on the left alongside archived media count, total library size, free disk space, and cross-drive deduplication status.',
          image: '/assets/screenshots/overview.png',
          alt: 'PicHarbor desktop library overview screenshot',
          points: [
            'Switch between iPhone USB, FTP, and paired wireless connections in one place',
            'Cross-drive file fingerprint deduplication prevents duplicate copies',
            'Live summary of archive path, item count, and remaining disk capacity',
          ],
        },
        {
          id: 'connection',
          tabLabel: 'QR Pairing',
          title: 'Cable-free local Wi-Fi pairing via QR code',
          description:
            'Open Connection Info on desktop to show a pairing QR code and 6-digit code, then scan with the mobile app to connect directly over your local network.',
          image: '/assets/screenshots/connection.png',
          alt: 'PicHarbor local network QR pairing dialog screenshot',
          points: [
            'Direct LAN transfer without routing photos through external servers',
            'Displays certificate fingerprint and pairing code for quick verification',
            'Rotate pairing codes or pair additional phones at any time',
          ],
        },
        {
          id: 'scope',
          tabLabel: 'Backup Scope',
          title: 'Fine-grained album, date, and file-type filters',
          description:
            'Choose specific albums, date presets, photo/video toggles, and minimum file-size thresholds while automatically skipping cache, thumbnails, and trash folders.',
          image: '/assets/screenshots/scope.png',
          alt: 'PicHarbor backup scope and filter settings screenshot',
          points: [
            'Quick presets for last 30/90 days, 1 year, or custom date windows',
            'Per-album selection with live item count and size estimate',
            'Small-image filter keeps Live Photo motion companions intact',
          ],
        },
        {
          id: 'cli',
          tabLabel: 'Terminal CLI',
          title: 'Scriptable CLI with a live progress dashboard',
          description:
            'Built for scheduled jobs and headless machines with real-time throughput metrics, safe resume after interruption, --dry-run planning, and offline reorganization.',
          image: '/assets/cli.png',
          alt: 'PicHarbor CLI terminal live transfer progress screenshot',
          points: [
            'Single-file binary for Windows, macOS, and Linux',
            'Live overall progress, current file, speed, and ETA readout',
            'Safe resume after Ctrl+C or cable disconnect',
          ],
        },
      ],
    },
    security: {
      tagline: 'Security & Privacy',
      title: 'Designed to keep originals untouched and backups intact',
      subtitle: 'Photos cannot be replaced, so PicHarbor enforces strict read-only and verification boundaries.',
      items: [
        {
          icon: 'tabler:shield-lock',
          title: 'Read-only backup contract',
          description:
            'USB (AFC) and backup jobs only read from your phone. They never modify or delete original photos on the device, even if a cable is unplugged mid-transfer.',
        },
        {
          icon: 'tabler:file-check',
          title: 'Atomic writes & integrity checks',
          description:
            'Every file writes to a temporary path and passes byte-size verification before atomic rename—eliminating partial or 0-byte corrupt files. All releases ship with SHA-256 checksums.',
        },
        {
          icon: 'tabler:lock',
          title: 'Private by default, optional app lock',
          description:
            'No user accounts, no cloud relay, and no analytics. Server mode enforces password hashing, and the Windows desktop app includes an optional local vault lock.',
        },
      ],
    },
    download: {
      tagline: 'Download',
      title: 'Get PicHarbor for your device',
      subtitle:
        'Live release metadata from GitHub Releases. Mobile beta builds unlock with the access code posted in our QQ group.',
      client: {
        platformLabel: 'Platform',
        variantLabel: 'Edition',
        channelLabel: 'Channel',
        platforms: {
          windows: 'Windows',
          macos: 'macOS',
          linux: 'Linux',
          docker: 'Docker (NAS / Server)',
          android: 'Android',
          ios: 'iOS',
        },
        variants: {
          gui: 'Desktop App (WPF)',
          server: 'Server Web Edition',
          cli: 'Command Line (CLI)',
        },
        channels: {
          beta: 'Beta / Prerelease',
          stable: 'Stable',
        },
        loading: 'Fetching latest release metadata from GitHub...',
        apiFallbackNotice:
          'Could not reach the GitHub API (rate-limited or offline). You can still download all builds directly from GitHub Releases.',
        noAssetNotice:
          'No matching package was found in the selected channel. Open GitHub Releases to browse all files.',
        openReleasesBtn: 'Open GitHub Releases',
        titles: {
          gui: 'PicHarbor Desktop (WPF)',
          server: 'PicHarbor Server (Web Edition)',
          cli: 'PicHarbor CLI',
          docker: 'PicHarbor Server (Docker)',
          android: 'PicHarbor for Android',
          ios: 'PicHarbor for iOS',
        },
        descriptions: {
          gui: 'Portable single-file Windows desktop app for iPhone/Android backup, offline gallery browsing, cross-device restore, and Google Photos sync.',
          server:
            'Cross-platform single-file web server with built-in UI, thumbnail/transcode engine, USB/FTP/wireless backup, and Google Photos sync (default port 5080).',
          cli: 'Cross-platform single-file command-line tool for scripts, scheduled backups, and headless archive maintenance.',
          docker:
            'Multi-architecture Docker deployment (linux/amd64 & linux/arm64) built from the repository Dockerfile and docker-compose.yml (default port 5080).',
          android: 'Signed Android APK for wireless local backup and photo transfer with PicHarbor Desktop or Server.',
          ios: 'Unsigned iOS IPA for wireless local backup and transfer. Requires sideloading and periodic re-signing.',
        },
        downloadBtn: 'Download {file}',
        sha256Link: 'SHA-256 Checksum',
        otherArchSummary: 'Other architectures & packages ({count})',
        otherArchDownload: 'Download',
        dockerComposeLabel: 'Build & start with Docker Compose',
        dockerRunSummary: 'Show multi-arch buildx & docker run commands',
        dockerDocLink: 'Read Server & Docker Deployment Guide',
        copyBtn: 'Copy',
        copiedBtn: 'Copied',
        gateTitle: 'Mobile Access Code Gate',
        gateDesc:
          'Mobile builds are currently distributed to beta testers via our QQ group. Enter the 6-character access code from the group notice to unlock downloads.',
        gatePlaceholder: 'Enter 6-character code',
        gateUnlockBtn: 'Unlock Download',
        gateUnlocking: 'Verifying...',
        gateQqHint: 'Need an access code?',
        gateQqBtn: 'Join QQ Group',
        gateErrorEmpty: 'Please enter the 6-character access code.',
        gateErrorWrong: 'Incorrect access code. Please retry in {sec}s.',
        gateErrorCooldown: 'Too many attempts. Please wait {sec}s before trying again.',
        gateErrorVault: 'Failed to load encrypted mobile manifest. Please refresh the page.',
        gateErrorCrypto: 'WebCrypto is unavailable in this browser context (HTTPS or localhost is required).',
        gateLockBtn: 'Lock / Switch access code',
        iosGuideTitle: 'iOS Sideloading & Auto-Refresh',
        iosGuideDesc:
          'This IPA is unsigned and cannot be installed directly from Safari. Sign and install it with SideStore, AltStore, or Sideloadly and enable periodic refresh.',
        iosGuideLink: 'Read iOS Sideloading & Auto-Refresh Guide',
        androidGuideTitle: 'Android Installation Notes',
        androidGuideDesc:
          'Download the APK and tap to install. If Android blocks installation, enable "Install unknown apps" for your browser or file manager in system settings.',
        androidGuideLink: 'Read Android Quick Start Guide',
        releaseNotesLabel: 'Full changelog and checksum files on',
        releaseNotesLink: 'GitHub Releases',
        guideLang: 'en',
      },
    },
    faq: {
      tagline: 'FAQ',
      title: 'Common questions before you start',
      subtitle: 'Straight answers to the questions users ask most often.',
      items: [
        {
          question: 'Is PicHarbor free? What license does it use?',
          answer:
            'Yes—PicHarbor is completely free and open source under GNU GPLv3. There are no paid tiers, subscriptions, or storage fees.',
        },
        {
          question: 'Where are my photos stored? Does PicHarbor have a cloud server?',
          answer:
            'PicHarbor does not operate any cloud storage servers. Your photos stay as regular files on your own PC or NAS. Files only leave your local network if you explicitly configure and run Google Photos sync.',
        },
        {
          question: 'Why does the iOS app require sideloading?',
          answer:
            'As a free open-source project, the mobile beta is not published on the App Store yet, so it is distributed as an unsigned IPA for SideStore, AltStore, or Sideloadly. If you prefer not to sideload, you can back up an iPhone directly over USB without installing any iOS app.',
        },
        {
          question: 'Will backing up compress or delete photos on my phone?',
          answer:
            'No. PicHarbor copies original files bit-for-bit, preserving HEIC, RAW, video, and Live Photo pairs. Backups are strictly read-only on your phone.',
        },
        {
          question: 'Why do mobile downloads ask for an access code?',
          answer:
            'Mobile builds are still in active beta. Sharing the access code in the QQ group helps prevent outdated reposts and ensures testers can get quick setup help.',
        },
        {
          question: 'Should I choose Desktop, Server Web, or Docker?',
          answer:
            'Pick Desktop (WPF) if you primarily use a Windows PC. Pick Server Web or Docker if you want an always-on web gallery on macOS, Linux, or a NAS. Pick CLI if you automate backups via scripts.',
        },
      ],
    },
    cta: {
      title: 'Ready to bring your photo archive home?',
      subtitle: 'Single-file binaries, open-source code, and no cloud lock-in. Download the build for your platform.',
      primaryBtn: 'Go to Download Center',
      secondaryBtn: 'Browse GitHub Repo',
    },
    footer: {
      description: 'Free, open-source, local-first photo backup and management. Keep your memories on drives you own.',
      projectHeading: 'Project & Docs',
      communityHeading: 'Community & License',
      links: {
        github: 'GitHub Repository',
        releases: 'GitHub Releases',
        docs: 'Troubleshooting & Docs',
        serverGuide: 'Server / Docker Guide',
        qqGroup: 'Official QQ Group',
        issues: 'Report an Issue',
        license: 'GNU GPLv3 License',
      },
      acknowledgements: 'Acknowledgements: Inspired by ideas and components from get-and-see (MIT), gpmc (MIT), and PCL.',
      notice:
        'The author opposes using this project for traffic-driving or marketing. Do not impersonate the official project or claim endorsement.',
      copyright: '© PicHarbor Open Source Project · GNU GPLv3',
    },
  },

  'zh-HK': {
    lang: 'zh-HK',
    htmlLang: 'zh-HK',
    ogLocale: 'zh_HK',
    label: '繁體中文（香港）',
    shortLabel: '繁中',
    path: '/zh-hk/',
    seo: {
      title: 'PicHarbor — 本地優先的相片備份與管理工具',
      description:
        '將手機相片原畫質備份到自己的電腦或 NAS，支援 USB、區域網絡無線配對及 FTP，並可按需要同步至 Google 相簿。提供桌面版、跨平台 Server Web 版、CLI 及 iOS / Android 手機端，免費開源（GNU GPLv3）。',
      keywords:
        'PicHarbor, 相片備份, iPhone 備份, Android 備份, 本地相簿, NAS 相簿, Google 相簿同步, 開源相片管理',
    },
    nav: {
      features: '核心功能',
      howItWorks: '運作方式',
      showcase: '介面展示',
      security: '安全與私隱',
      faq: '常見問題',
      download: '下載',
      github: 'GitHub',
      themeToggle: '切換深淺主題',
      langSwitch: '切換語言',
      menuToggle: '開啟選單',
    },
    hero: {
      badge: '免費開源 · GNU GPLv3 · 本地優先',
      title: '將手機相片先備份回自己的電腦或 NAS',
      subtitle:
        'PicHarbor 是一款本地優先的相片備份與管理工具。透過 USB、無線配對或 FTP，將 iPhone 及 Android 相片原畫質歸檔到你的硬碟，並可按需要同步至 Google 相簿（支援不計配額原畫質）。',
      primaryCta: '前往下載',
      secondaryCta: 'GitHub 原始碼',
      qqCta: '加入 QQ 群',
      platformsNote: '支援 Windows 桌面版 · 跨平台 Server Web / Docker · CLI · iOS / Android 手機端',
      screenshotAlt: 'PicHarbor 桌面端儲存庫概覽與裝置清單介面',
    },
    features: {
      tagline: '核心功能',
      title: '不依賴雲端硬碟，自己掌握每一張相片',
      subtitle: '為日常備份及長期保存而設，沒有月費訂閱，亦不會強制上載至第三方伺服器。',
      items: [
        {
          icon: 'tabler:database',
          title: '本地優先，檔案完全由你掌控',
          description:
            '所有相片與影片以普通檔案儲存在你指定的電腦硬碟或 NAS 資料夾，配合本地 SQLite 索引離線瀏覽及搜尋，隨時可脫離軟件直接複製。',
        },
        {
          icon: 'tabler:usb',
          title: 'USB、無線與 FTP 多種備份方式',
          description:
            'iPhone 支援原生 USB（AFC）直連與區域網絡無線配對；Android 支援無線配對與區域網絡 FTP。以檔案指紋增量去重，完整保留原況相片及 RAW。',
        },
        {
          icon: 'tabler:cloud-upload',
          title: '按需要同步至 Google 相簿',
          description:
            '本地備份完成後，可按需要將相片同步至 Google 相簿，支援 Pixel 原畫質（不計配額）與節省空間模式，斷線會自動重試。',
        },
        {
          icon: 'tabler:server',
          title: '桌面、Server Web、CLI 與手機端齊備',
          description:
            'Windows 可直接使用 WPF 桌面版；Linux、macOS 或 NAS 可運行單一檔案 Server Web 版或 Docker；自動化腳本可用 CLI；手機端支援無線互傳。',
        },
        {
          icon: 'tabler:search',
          title: '離線搜尋與跨裝置回傳',
          description:
            '毋須接駁手機亦可按時間、裝置或媒體類型篩選歷史相片，亦可將已歸檔相片重新同步回新 iPhone 或 Android 手機。',
        },
        {
          icon: 'tabler:shield-check',
          title: '免費開源，資料不經第三方中轉',
          description:
            '原始碼以 GNU GPLv3 開源，不設帳戶系統，亦不收集相片或使用紀錄。相片只會在你的手機、電腦 / NAS 及你主動設定的雲端之間傳輸。',
        },
      ],
    },
    howItWorks: {
      tagline: '運作方式',
      title: '三步完成備份：手機 → 電腦 / NAS → 雲端',
      subtitle: '先把原圖穩妥存入硬碟，再決定是否同步上雲，流程清晰、隨時可暫停。',
      steps: [
        {
          number: '01',
          icon: 'tabler:device-mobile',
          title: '連接你的手機',
          description:
            'iPhone 插上 USB 線並點擊「信任」，或在區域網絡內掃碼配對手機端；Android 開啟無線配對或區域網絡 FTP 服務，數秒即可連線。',
        },
        {
          number: '02',
          icon: 'tabler:folder',
          title: '增量歸檔到電腦或 NAS',
          description:
            '選定相簿、日期範圍與本地資料夾。PicHarbor 會自動跳過已備份檔案，保留原始拍攝時間、HEIC / RAW 及原況相片。',
        },
        {
          number: '03',
          icon: 'tabler:cloud-upload',
          title: '按需要同步雲端或回傳新機',
          description:
            '本地存檔後即可離線瀏覽圖庫；需要異地備份時再啟用 Google 相簿同步（支援不計配額原畫質），換機時亦可一鍵回傳。',
        },
      ],
    },
    showcase: {
      tagline: '介面展示',
      title: '來自實際版本的介面截圖',
      subtitle: '以下截圖均直接取自倉庫現有的桌面端與指令列介面，真實呈現。',
      items: [
        {
          id: 'overview',
          tabLabel: '儲存庫概覽',
          title: '一目了然的裝置與本地儲存庫狀態',
          description:
            '左側顯示已連接的 iPhone、Android 及配對裝置，右側實時列出已歸檔數量、圖庫佔用空間與硬碟剩餘容量，並支援跨硬碟檔案指紋防重。',
          image: '/assets/screenshots/overview.png',
          alt: 'PicHarbor 桌面端儲存庫概覽截圖',
          points: [
            '同一介面切換 iPhone USB、FTP 與區域網絡配對連線',
            '跨硬碟檔案指紋去重，更換磁碟亦不怕重複歸檔',
            '清楚顯示目前歸檔路徑與剩餘可用空間',
          ],
        },
        {
          id: 'connection',
          tabLabel: '無線掃碼配對',
          title: '區域網絡掃碼配對，毋須數據線',
          description:
            '於電腦端開啟連線資訊即可顯示配對二維碼與 6 位配對碼，手機端掃描即可在同一區域網絡內建立加密直連。',
          image: '/assets/screenshots/connection.png',
          alt: 'PicHarbor 區域網絡二維碼配對視窗截圖',
          points: [
            '區域網絡直連傳輸，不經外網伺服器中轉',
            '顯示憑證指紋與配對碼，核對裝置更安心',
            '隨時可重新產生配對碼或配對新手機',
          ],
        },
        {
          id: 'scope',
          tabLabel: '備份範圍與篩選',
          title: '精準控制要備份的相簿與檔案類型',
          description:
            '支援按日期範圍、相簿清單、相片 / 影片類型及最小檔案大小進行過濾，自動排除快取、縮圖與垃圾桶資料夾。',
          image: '/assets/screenshots/scope.png',
          alt: 'PicHarbor 備份範圍與過濾設定截圖',
          points: [
            '提供近 30 日、近 90 日、近 1 年或自訂日期範圍',
            '可逐個相簿勾選，實時計算預計備份項目數與容量',
            '過濾普通細圖時仍會保留原況相片動態部分',
          ],
        },
        {
          id: 'cli',
          tabLabel: '指令列 CLI',
          title: '適合腳本與定時任務的終端介面',
          description:
            '指令列版本內建實時進度面板，支援斷線續傳、--dry-run 預覽計劃以及離線資料夾重整，方便配合自動化流程。',
          image: '/assets/cli.png',
          alt: 'PicHarbor CLI 終端實時傳輸進度截圖',
          points: [
            '單一可執行檔，支援 Windows / macOS / Linux',
            '實時顯示總進度、目前檔案、速度與預計剩餘時間',
            '中斷後自動保留已完成進度，再次執行即可續傳',
          ],
        },
      ],
    },
    security: {
      tagline: '安全與私隱',
      title: '先確保不遺失、不損毀，再談功能',
      subtitle: '相片無可替代，PicHarbor 在傳輸協議、寫入機制與權限邊界上堅持保守可靠。',
      items: [
        {
          icon: 'tabler:shield-lock',
          title: '備份過程唯讀，不改動手機原圖',
          description:
            'USB（AFC）與備份任務只會讀取裝置媒體，不會修改或刪除手機相簿內的原始檔案，即使中途拔線亦不影響手機資料。',
        },
        {
          icon: 'tabler:file-check',
          title: '原子寫入 + 完整性校驗',
          description:
            '傳輸時會先寫入暫存檔，核對位元組數無誤後才原子重新命名至目標路徑，杜絕殘缺或 0 位元組損毀檔；所有發佈包均提供 SHA-256 校驗。',
        },
        {
          icon: 'tabler:lock',
          title: '資料留於本地，支援應用程式鎖',
          description:
            'PicHarbor 沒有雲端帳戶或遙測上報。所有相片與資料庫均保存在你自己的裝置；Server 模式強制密碼保護，桌面版可選本地應用程式鎖。',
        },
      ],
    },
    download: {
      tagline: '下載中心',
      title: '選擇適合你裝置的版本',
      subtitle: '實時從 GitHub Releases 載入最新建置；手機端安裝包需輸入群內訪問碼解鎖。',
      client: {
        platformLabel: '平台',
        variantLabel: '形態',
        channelLabel: '通道',
        platforms: {
          windows: 'Windows',
          macos: 'macOS',
          linux: 'Linux',
          docker: 'Docker (NAS / 伺服器)',
          android: 'Android',
          ios: 'iOS',
        },
        variants: {
          gui: '桌面版 (WPF)',
          server: 'Server Web 版',
          cli: '指令列 (CLI)',
        },
        channels: {
          beta: '測試版',
          stable: '穩定版',
        },
        loading: '正在從 GitHub 取得最新版本資訊...',
        apiFallbackNotice:
          '暫時無法連接 GitHub API（可能遇上網絡限制或匿名限流），你仍可直接前往 GitHub Releases 頁面下載。',
        noAssetNotice: '目前所選通道未找到對應安裝包，可前往 GitHub Releases 瀏覽全部檔案。',
        openReleasesBtn: '開啟 GitHub Releases',
        titles: {
          gui: 'PicHarbor 桌面版 (WPF)',
          server: 'PicHarbor Server (Web 版)',
          cli: 'PicHarbor 指令列工具 (CLI)',
          docker: 'PicHarbor Server (Docker)',
          android: 'PicHarbor Android 端',
          ios: 'PicHarbor iOS 端',
        },
        descriptions: {
          gui: 'Windows 單一檔案桌面程式，支援 iPhone / Android 備份、離線圖庫管理、跨裝置回傳及 Google 相簿同步。',
          server:
            '跨平台單一檔案伺服器程式，內建 Web 介面、縮圖與轉碼、USB / FTP / 無線備份及 Google 相簿同步，預設監聽 5080 埠口。',
          cli: '跨平台單一檔案指令列工具，適合定時腳本、無頭伺服器與批次歸檔整理。',
          docker:
            '支援 linux/amd64 與 linux/arm64 多架構自行建置部署，採用倉庫根目錄 Dockerfile 與 docker-compose.yml，預設埠口 5080。',
          android: '已簽署的 Android 安裝包 (APK)，用於區域網絡無線備份及與電腦 / Server 互傳相片。',
          ios: '未簽署 iOS 安裝包 (IPA)，用於區域網絡無線備份與互傳，需配合側載工具簽署安裝。',
        },
        downloadBtn: '下載 {file}',
        sha256Link: 'SHA-256 校驗',
        otherArchSummary: '其他架構與安裝包 ({count})',
        otherArchDownload: '下載',
        dockerComposeLabel: '使用 Docker Compose 建置並啟動',
        dockerRunSummary: '檢視多架構 buildx 與 docker run 指令',
        dockerDocLink: '閱讀 Server 與 Docker 部署文件',
        copyBtn: '複製',
        copiedBtn: '已複製',
        gateTitle: '手機端訪問碼驗證',
        gateDesc: '手機端目前透過 QQ 群內測分發，請輸入群公告中的 6 位訪問碼以解鎖下載連結。',
        gatePlaceholder: '輸入 6 位訪問碼',
        gateUnlockBtn: '解鎖下載',
        gateUnlocking: '驗證中...',
        gateQqHint: '尚未有訪問碼？',
        gateQqBtn: '加入 QQ 群獲取',
        gateErrorEmpty: '請先輸入 6 位訪問碼。',
        gateErrorWrong: '訪問碼不正確，請 {sec} 秒後重試。',
        gateErrorCooldown: '嘗試過於頻繁，請等候 {sec} 秒後再試。',
        gateErrorVault: '無法載入手機端加密清單，請重新整理頁面再試。',
        gateErrorCrypto: '目前瀏覽器環境不支援 WebCrypto（需透過 HTTPS 或 localhost 存取）。',
        gateLockBtn: '重新鎖定 / 更換訪問碼',
        iosGuideTitle: 'iOS 側載與定期續簽說明',
        iosGuideDesc:
          '此檔案為未簽署 IPA，無法直接在 Safari 安裝。請使用 SideStore、AltStore 或 Sideloadly 等側載工具簽署安裝，並設定定期自動續簽。',
        iosGuideLink: '查閱 iOS 側載與自動續簽指南',
        androidGuideTitle: 'Android 安裝提示',
        androidGuideDesc:
          '下載 APK 後直接點擊安裝；如系統出現安全攔截，請在設定中允許目前瀏覽器或檔案管理器「安裝未知應用程式」。',
        androidGuideLink: '查閱 Android 快速上手指南',
        releaseNotesLabel: '完整更新日誌與校驗檔案請查閱：',
        releaseNotesLink: 'GitHub Releases',
        guideLang: 'zh',
      },
    },
    faq: {
      tagline: '常見問題',
      title: '使用前你可能關心的問題',
      subtitle: '直接解答大家在群組與 Issue 中最常問到的幾個問題。',
      items: [
        {
          question: 'PicHarbor 收費嗎？採用甚麼開源協議？',
          answer:
            '完全免費並開源，原始碼採用 GNU GPLv3 協議發佈於 GitHub。沒有會員月費、功能限制或商業引流，亦不會收取任何儲存費用。',
        },
        {
          question: '我的相片資料存放在哪裏？會上載到 PicHarbor 的伺服器嗎？',
          answer:
            '不會。PicHarbor 沒有官方雲端儲存伺服器。相片會以原始檔案保存在你自己指定的電腦硬碟或 NAS 資料夾；只有當你主動設定並啟動 Google 相簿同步時，資料才會由本機直接上載至你的 Google 帳戶。',
        },
        {
          question: '為甚麼 iOS 端需要側載，而不是直接在 App Store 下載？',
          answer:
            '作為免費開源個人項目，手機端內測版尚未上架 App Store，因此以未簽署 IPA 形式提供。你可以使用 SideStore、AltStore 或 Sideloadly 側載安裝並開啟自動續簽；如果不方便側載，iPhone 亦可直接用 USB 線接駁電腦備份，毋須安裝手機端。',
        },
        {
          question: '備份會壓縮畫質，或者刪除手機裏的相片嗎？',
          answer:
            '兩者都不會。PicHarbor 完整保留原始檔案，包括 HEIC、RAW、影片及原況相片（Live Photo）動態配對；備份過程全程唯讀，手機上的原圖完全由你自己決定是否清理。',
        },
        {
          question: '手機端下載為甚麼需要輸入訪問碼？',
          answer:
            '手機端仍在內測迭代階段，為了減少舊版安裝包被隨意轉載，同時方便在遇上連線或側載問題時即時協助排查，訪問碼統一於官方 QQ 群公告發佈。',
        },
        {
          question: '桌面版、Server Web 版和 Docker 應該點揀？',
          answer:
            '日常用 Windows 電腦又習慣桌面軟件，揀「桌面版 (WPF)」最直接；想在 macOS、Linux、家用伺服器或 NAS 長期運行並用瀏覽器存取，揀「Server Web 版」或「Docker」；需要寫腳本做定時歸檔，用「指令列 (CLI)」。',
        },
      ],
    },
    cta: {
      title: '準備好為手機相片找個安心的歸宿未？',
      subtitle: '單一檔案即開即用，原始碼完全公開。立即挑選適合自己裝置的版本開始備份。',
      primaryBtn: '前往下載中心',
      secondaryBtn: '瀏覽 GitHub 倉庫',
    },
    footer: {
      description: '本地優先、免費開源的相片備份與管理工具。讓珍貴相片穩妥留在你自己的硬碟之中。',
      projectHeading: '項目與文件',
      communityHeading: '社群與授權',
      links: {
        github: 'GitHub 倉庫',
        releases: '版本發佈 (Releases)',
        docs: '疑難排解與文件',
        serverGuide: 'Server / Docker 部署指南',
        qqGroup: '加入官方 QQ 群',
        issues: '回報問題 (Issues)',
        license: 'GNU GPLv3 開源協議',
      },
      acknowledgements: '開源致謝：部分思路與元件參考自 get-and-see (MIT)、gpmc (MIT) 與 PCL。',
      notice: '作者反對利用本項目進行引流或商業營銷，請勿冒充官方或虛稱作者背書。',
      copyright: '© PicHarbor 開源項目 · GNU GPLv3',
    },
  },
};
