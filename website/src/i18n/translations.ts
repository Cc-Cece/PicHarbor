export type Lang = 'zh-CN' | 'en' | 'zh-HK';

export interface PathItem {
  id: string;
  badge: string;
  icon: string;
  title: string;
  route: string;
  description: string;
}

export interface FeatureRow {
  id: string;
  icon: string;
  title: string;
  summary: string;
  points: {
    label: string;
    detail: string;
  }[];
  desktopShot: string;
  mobileShot: string;
  desktopAlt: string;
  mobileAlt: string;
}

export interface SecurityPoint {
  icon: string;
  title: string;
  description: string;
}

export interface FormFactorItem {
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

export interface ChangelogI18n {
  openBtn: string;
  title: string;
  closeLabel: string;
  filterAll: string;
  filterDesktop: string;
  filterMobile: string;
  stableOnly: string;
  desktopBadge: string;
  mobileBadge: string;
  betaBadge: string;
  stableBadge: string;
  fullNotes: string;
  loadMore: string;
  loading: string;
  loadError: string;
  empty: string;
  viewAllGithub: string;
  highlightsHeadings: string[];
  dateLocale: string;
}

export interface SiteTranslation {
  lang: Lang;
  htmlLang: string;
  ogLocale: string;
  label: string;
  shortLabel: string;
  path: string;
  screenshotDir: string;
  seo: {
    title: string;
    description: string;
    keywords: string;
  };
  nav: {
    paths: string;
    features: string;
    platforms: string;
    download: string;
    faq: string;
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
    desktopAlt: string;
    mobileAlt: string;
  };
  paths: {
    tagline: string;
    title: string;
    subtitle: string;
    diagramAriaLabel: string;
    diagram: {
      phone: string;
      phoneSub: string;
      pcNas: string;
      pcNasSub: string;
      cloud: string;
      cloudSub: string;
      edgeDirect: string;
      edgeLocal: string;
      edgeSync: string;
    };
    items: PathItem[];
  };
  features: {
    tagline: string;
    title: string;
    subtitle: string;
    rows: FeatureRow[];
    security: {
      title: string;
      summary: string;
      items: SecurityPoint[];
    };
  };
  platforms: {
    tagline: string;
    title: string;
    subtitle: string;
    items: FormFactorItem[];
  };
  download: {
    tagline: string;
    title: string;
    subtitle: string;
    client: DownloadI18n;
  };
  changelog: ChangelogI18n;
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
    screenshotDir: '/assets/screenshots/zh-cn',
    seo: {
      title: 'PicHarbor — 照片备份，本地与云端',
      description:
        '开源照片备份与管理工具。支持手机直达 Google 相册、手机备份到电脑/NAS 本地归档，以及本地归档同步云端与回传。支持桌面版、Server Web、移动端与 CLI（GNU GPLv3）。',
      keywords:
        'PicHarbor, 照片备份, iPhone 备份, Android 备份, 本地相册, NAS 相册, Google 相册同步, 开源照片管理',
    },
    nav: {
      paths: '备份路径',
      features: '功能',
      platforms: '多端形态',
      download: '下载',
      faq: '常见问题',
      github: 'GitHub',
      themeToggle: '切换深浅主题',
      langSwitch: '切换语言',
      menuToggle: '打开菜单',
    },
    hero: {
      badge: '开源免费 · GNU GPLv3',
      title: '照片备份，本地与云端',
      subtitle:
        '手机照片可直传 Google 相册，也可经 USB、无线或 FTP 归档到电脑与 NAS，再按需同步云端或回传手机。',
      primaryCta: '前往下载',
      secondaryCta: 'GitHub',
      qqCta: 'QQ 群',
      desktopAlt: 'PicHarbor 备份总览界面（桌面）',
      mobileAlt: 'PicHarbor 手机端备份界面',
    },
    paths: {
      tagline: '备份路径',
      title: '三条路径，独立运行或自由组合',
      subtitle: '不绑定固定流程，按设备条件选择直传云端、本地归档，或两者同时启用。',
      diagramAriaLabel: '手机、电脑或 NAS 与 Google 相册之间的三条备份路径示意图',
      diagram: {
        phone: '手机',
        phoneSub: 'iOS / Android',
        pcNas: '电脑 / NAS',
        pcNasSub: '本地归档',
        cloud: 'Google 相册',
        cloudSub: '云端同步',
        edgeDirect: '① 直传（不经电脑）',
        edgeLocal: '② USB / 无线 / FTP · 回传',
        edgeSync: '③ 归档同步',
      },
      items: [
        {
          id: 'direct-cloud',
          badge: '01',
          icon: 'tabler:cloud-upload',
          title: '手机直达 Google 相册',
          route: '手机 → Google 相册',
          description: '安装移动 App 即可直接上传，无需电脑或 NAS 参与。',
        },
        {
          id: 'local-archive',
          badge: '02',
          icon: 'tabler:device-desktop',
          title: '手机归档到电脑 / NAS',
          route: '手机 ⇄ 电脑 / NAS',
          description: '经 USB、局域网无线或 FTP 增量写入本地硬盘，并支持回传手机。',
        },
        {
          id: 'archive-to-cloud',
          badge: '03',
          icon: 'tabler:arrows-transfer-up',
          title: '本地归档同步云端',
          route: '电脑 / NAS → Google 相册',
          description: '将已落盘的本地图库同步到 Google 相册，形成本地与云端双副本。',
        },
      ],
    },
    features: {
      tagline: '核心功能',
      title: '围绕原图归档、同步与检索设计',
      subtitle: '所有核心能力在不同设备形态下保持一致。',
      rows: [
        {
          id: 'backup',
          icon: 'tabler:database-import',
          title: '备份',
          summary: '增量扫描、指纹去重与字节校验，完整保留 HEIC、RAW、视频与实况照片。',
          points: [
            { label: '增量备份', detail: '自动跳过已归档文件，中断后可从断点续传。' },
            { label: '指纹去重', detail: '基于文件内容指纹跨目录、跨磁盘识别重复项。' },
            { label: '完整性校验', detail: '先写临时文件并核对字节数，通过后再原子重命名。' },
            { label: '范围选择', detail: '按相册、日期区间、媒体类型与最小体积筛选任务。' },
          ],
          desktopShot: 'desktop-01.png',
          mobileShot: 'mobile-02.png',
          desktopAlt: 'PicHarbor 桌面端备份配置与任务界面',
          mobileAlt: 'PicHarbor 移动端备份界面',
        },
        {
          id: 'sync-restore',
          icon: 'tabler:cloud-upload',
          title: '云同步与回传',
          summary: '支持 Google 相册原画质不计配额上传，以及将归档照片同步回手机。',
          points: [
            { label: '原画质不计配额', detail: '支持 Pixel 原画质（不计配额）与节省空间模式，断网自动重试。' },
            { label: '手机直传或归档同步', detail: '移动端可独立上传，电脑与 NAS 归档亦可批量同步。' },
            { label: '同步回手机', detail: '换机或清理后，可将本地归档中的照片重新传回 iPhone 或 Android。' },
          ],
          desktopShot: 'desktop-03.png',
          mobileShot: 'mobile-04.png',
          desktopAlt: 'PicHarbor 桌面端云同步与回传界面',
          mobileAlt: 'PicHarbor 移动端同步界面',
        },
        {
          id: 'gallery',
          icon: 'tabler:photo-search',
          title: '图库',
          summary: '基于本地索引的离线图库，无需连接手机即可浏览与筛选历史照片。',
          points: [
            { label: '离线检索', detail: '本地 SQLite 索引直接响应，不依赖网络或外部服务。' },
            { label: '多维筛选', detail: '按拍摄时间、来源设备、相册与照片/视频类型快速定位。' },
            { label: '普通文件存储', detail: '原图以标准目录结构保存，随时可脱离软件直接访问。' },
          ],
          desktopShot: 'desktop-02.png',
          mobileShot: 'mobile-01.png',
          desktopAlt: 'PicHarbor 桌面端离线图库与筛选界面',
          mobileAlt: 'PicHarbor 移动端图库浏览界面',
        },
      ],
      security: {
        title: '安全',
        summary: '不设账号系统，不经第三方中转，默认以只读方式保护手机原图。',
        items: [
          {
            icon: 'tabler:database-export',
            title: '数据自持',
            description: '照片与索引保存在你自己的硬盘或你指定的 Google 账号，无官方云端服务器与遥测上报。',
          },
          {
            icon: 'tabler:shield-lock',
            title: '只读采集',
            description: '备份任务只读取手机媒体，不修改、不删除设备上的原始文件，拔线或中断不影响原图。',
          },
          {
            icon: 'tabler:lock',
            title: '应用锁',
            description: '支持本地应用锁与服务端访问密码保护，发布包统一附带 SHA-256 校验值。',
          },
        ],
      },
    },
    platforms: {
      tagline: '多端形态',
      title: '同一套功能，多种运行形态',
      subtitle: '按使用习惯选择入口，备份规则与图库数据结构保持一致。',
      items: [
        {
          icon: 'tabler:app-window',
          title: '桌面版',
          description: 'Windows 单文件图形客户端，开箱即用。',
        },
        {
          icon: 'tabler:server',
          title: 'Server Web 版',
          description: '跨平台服务端与 Docker 镜像，浏览器管理本地或 NAS 图库。',
        },
        {
          icon: 'tabler:device-mobile',
          title: '移动端',
          description: 'iOS 与 Android 应用，支持直传 Google 相册及局域网无线互传。',
        },
        {
          icon: 'tabler:terminal-2',
          title: 'CLI',
          description: '跨平台命令行工具，适合脚本调用、定时任务与无头环境。',
        },
      ],
    },
    download: {
      tagline: '下载中心',
      title: '获取对应版本',
      subtitle: '实时拉取 GitHub Releases 构建；移动端安装包需凭 QQ 群访问码解锁。',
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
          android: '已签名的 Android 安装包 (APK)，支持直传 Google 相册与局域网无线互传。',
          ios: '未签名 iOS 安装包 (IPA)，支持直传 Google 相册与局域网无线互传，需使用侧载工具签名安装。',
        },
        downloadBtn: '下载',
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
    changelog: {
      openBtn: '更新日志',
      title: '更新日志',
      closeLabel: '关闭',
      filterAll: '全部',
      filterDesktop: '桌面版',
      filterMobile: '移动版',
      stableOnly: '仅正式版',
      desktopBadge: '桌面',
      mobileBadge: '移动',
      betaBadge: '测试版',
      stableBadge: '正式版',
      fullNotes: '完整说明',
      loadMore: '加载更多',
      loading: '正在加载更新日志…',
      loadError: '更新日志加载失败，请稍后重试，或直接查看 GitHub Releases。',
      empty: '暂无更新记录。',
      viewAllGithub: '在 GitHub 查看全部发布',
      highlightsHeadings: ['本版亮点', 'Highlights', '亮點'],
      dateLocale: 'zh-CN',
    },
    faq: {
      tagline: '常见问题',
      title: '常见问题',
      subtitle: '关于协议、数据流向、移动端安装与版本选择的说明。',
      items: [
        {
          question: 'PicHarbor 收费吗？开源协议是什么？',
          answer:
            '完全免费且开源，采用 GNU GPLv3 协议发布于 GitHub，无订阅费或功能限制。',
        },
        {
          question: '没有电脑或 NAS，能单独用手机端吗？',
          answer:
            '可以。安装移动 App 后即可直接将手机照片上传至 Google 相册，无需搭配电脑或 NAS。',
        },
        {
          question: '照片存放在哪里？会经过 PicHarbor 的服务器吗？',
          answer:
            '不会。PicHarbor 没有官方云端存储服务器。照片只在你的手机、自建的电脑/NAS 以及你主动配置的 Google 账号之间流转。',
        },
        {
          question: '备份会压缩画质或删除手机原图吗？',
          answer:
            '不会。本地归档保持原始文件不变，完整保留 HEIC、RAW、视频与实况照片；备份过程只读，不会修改或删除手机端原图。',
        },
        {
          question: 'iOS 为什么需要侧载？移动端为什么需要访问码？',
          answer:
            '移动端处于内测阶段，尚未上架 App Store，因此以未签名 IPA 提供（可用 SideStore、AltStore 或 Sideloadly 侧载并开启自动刷新）。访问码在官方 QQ 群公告公布，便于同步更新与排查问题。',
        },
        {
          question: '桌面版、Server Web 版、移动端与 CLI 如何选择？',
          answer:
            '仅需手机直传云端，装移动端即可；主力使用 Windows 选桌面版；在 macOS、Linux 或 NAS 长期运行选 Server Web / Docker；脚本自动化选 CLI。',
        },
      ],
    },
    cta: {
      title: '开始备份你的照片',
      subtitle: '开源免费，无账号绑定，按需选择本地或云端路径。',
      primaryBtn: '前往下载',
      secondaryBtn: 'GitHub 仓库',
    },
    footer: {
      description: '开源照片备份与管理工具，支持本地归档与云端同步。',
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
    screenshotDir: '/assets/screenshots/en',
    seo: {
      title: 'PicHarbor — Photo Backup, Local & Cloud',
      description:
        'Open-source photo backup and management. Back up directly from phone to Google Photos, archive locally to PC or NAS via USB/Wi-Fi/FTP, sync to cloud, and restore to phone. Desktop, Server Web, Mobile, and CLI (GNU GPLv3).',
      keywords:
        'PicHarbor, photo backup, iPhone backup, Android backup, NAS photo archive, Google Photos sync, open source',
    },
    nav: {
      paths: 'Backup Paths',
      features: 'Features',
      platforms: 'Editions',
      download: 'Download',
      faq: 'FAQ',
      github: 'GitHub',
      themeToggle: 'Toggle color theme',
      langSwitch: 'Switch language',
      menuToggle: 'Toggle menu',
    },
    hero: {
      badge: 'Free & Open Source · GNU GPLv3',
      title: 'Photo backup, local and cloud',
      subtitle:
        'Upload straight from your phone to Google Photos, or archive to a PC or NAS over USB, Wi-Fi, or FTP—then sync to the cloud or restore back to your phone.',
      primaryCta: 'Download',
      secondaryCta: 'GitHub',
      qqCta: 'QQ Group',
      desktopAlt: 'PicHarbor backup overview on desktop',
      mobileAlt: 'PicHarbor backup screen on mobile',
    },
    paths: {
      tagline: 'Backup Paths',
      title: 'Three paths, standalone or combined',
      subtitle: 'No fixed pipeline. Run direct cloud upload, local archiving, or both together.',
      diagramAriaLabel: 'Mesh diagram showing three backup paths between Phone, PC or NAS, and Google Photos',
      diagram: {
        phone: 'Phone',
        phoneSub: 'iOS / Android',
        pcNas: 'PC / NAS',
        pcNasSub: 'Local Archive',
        cloud: 'Google Photos',
        cloudSub: 'Cloud Sync',
        edgeDirect: '1. Direct (no PC needed)',
        edgeLocal: '2. USB / Wi-Fi / FTP · Restore',
        edgeSync: '3. Archive Sync',
      },
      items: [
        {
          id: 'direct-cloud',
          badge: '01',
          icon: 'tabler:cloud-upload',
          title: 'Phone to Google Photos',
          route: 'Phone → Google Photos',
          description: 'Install the mobile app and upload directly—no computer or NAS required.',
        },
        {
          id: 'local-archive',
          badge: '02',
          icon: 'tabler:device-desktop',
          title: 'Phone to PC / NAS',
          route: 'Phone ⇄ PC / NAS',
          description: 'Archive incrementally over USB, local Wi-Fi, or FTP, and restore back anytime.',
        },
        {
          id: 'archive-to-cloud',
          badge: '03',
          icon: 'tabler:arrows-transfer-up',
          title: 'Local Archive to Cloud',
          route: 'PC / NAS → Google Photos',
          description: 'Sync your local archive to Google Photos to keep both local and off-site copies.',
        },
      ],
    },
    features: {
      tagline: 'Features',
      title: 'Built for archiving, sync, and offline search',
      subtitle: 'One consistent feature set across every platform.',
      rows: [
        {
          id: 'backup',
          icon: 'tabler:database-import',
          title: 'Backup',
          summary: 'Incremental scans, fingerprint deduplication, and byte verification for HEIC, RAW, video, and Live Photos.',
          points: [
            { label: 'Incremental', detail: 'Skips archived items automatically and resumes safely after interruption.' },
            { label: 'Fingerprint deduplication', detail: 'Detects duplicate files by content hash across folders and drives.' },
            { label: 'Integrity verification', detail: 'Writes to a temp file, checks exact byte length, then renames atomically.' },
            { label: 'Scope filters', detail: 'Filter by album, date window, media type, and minimum file size.' },
          ],
          desktopShot: 'desktop-01.png',
          mobileShot: 'mobile-02.png',
          desktopAlt: 'PicHarbor desktop backup configuration and status',
          mobileAlt: 'PicHarbor mobile backup interface',
        },
        {
          id: 'sync-restore',
          icon: 'tabler:cloud-upload',
          title: 'Cloud Sync & Restore',
          summary: 'Upload to Google Photos in unlimited original quality and push archived photos back to a phone.',
          points: [
            { label: 'Unlimited original quality', detail: 'Supports Pixel unlimited original quality and Storage Saver with automatic retries.' },
            { label: 'Direct or archive sync', detail: 'Upload straight from mobile or batch-sync from a PC or NAS archive.' },
            { label: 'Restore to phone', detail: 'Send archived photos back to an iPhone or Android device when switching phones.' },
          ],
          desktopShot: 'desktop-03.png',
          mobileShot: 'mobile-04.png',
          desktopAlt: 'PicHarbor desktop cloud sync and restore interface',
          mobileAlt: 'PicHarbor mobile sync interface',
        },
        {
          id: 'gallery',
          icon: 'tabler:photo-search',
          title: 'Gallery',
          summary: 'Browse and filter your archived library offline without connecting a phone.',
          points: [
            { label: 'Offline search', detail: 'Backed by a local SQLite index with no network or external service required.' },
            { label: 'Structured filters', detail: 'Narrow down by date, source device, album, and photo or video type.' },
            { label: 'Plain files on disk', detail: 'Originals remain standard files you can copy or inspect without PicHarbor.' },
          ],
          desktopShot: 'desktop-02.png',
          mobileShot: 'mobile-01.png',
          desktopAlt: 'PicHarbor desktop offline gallery and filters',
          mobileAlt: 'PicHarbor mobile gallery view',
        },
      ],
      security: {
        title: 'Security',
        summary: 'No accounts, no third-party relays, and read-only phone access by default.',
        items: [
          {
            icon: 'tabler:database-export',
            title: 'Self-held data',
            description: 'Media and indexes stay on your own drives or your chosen Google account—no relay servers or telemetry.',
          },
          {
            icon: 'tabler:shield-lock',
            title: 'Read-only collection',
            description: 'Backups only read from your phone and never alter or delete original media on the device.',
          },
          {
            icon: 'tabler:lock',
            title: 'App lock',
            description: 'Optional local app lock and password-protected Server mode, plus SHA-256 checksums on every release.',
          },
        ],
      },
    },
    platforms: {
      tagline: 'Editions',
      title: 'One feature set, four form factors',
      subtitle: 'Pick the client that fits your setup—backup logic and library format stay identical.',
      items: [
        {
          icon: 'tabler:app-window',
          title: 'Desktop',
          description: 'Single-file Windows desktop app, ready to run.',
        },
        {
          icon: 'tabler:server',
          title: 'Server Web',
          description: 'Cross-platform server and Docker image with browser UI for PC or NAS.',
        },
        {
          icon: 'tabler:device-mobile',
          title: 'Mobile',
          description: 'iOS and Android apps for direct Google Photos upload and LAN transfer.',
        },
        {
          icon: 'tabler:terminal-2',
          title: 'CLI',
          description: 'Cross-platform command-line binary for scripts, cron jobs, and headless hosts.',
        },
      ],
    },
    download: {
      tagline: 'Download',
      title: 'Get PicHarbor',
      subtitle: 'Live builds from GitHub Releases. Mobile beta packages unlock with the QQ group access code.',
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
          android: 'Signed Android APK for direct Google Photos upload and wireless LAN transfer.',
          ios: 'Unsigned iOS IPA for direct Google Photos upload and wireless LAN transfer. Requires sideloading and periodic re-signing.',
        },
        downloadBtn: 'Download',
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
    changelog: {
      openBtn: 'Changelog',
      title: 'Changelog',
      closeLabel: 'Close',
      filterAll: 'All',
      filterDesktop: 'Desktop',
      filterMobile: 'Mobile',
      stableOnly: 'Stable only',
      desktopBadge: 'Desktop',
      mobileBadge: 'Mobile',
      betaBadge: 'Beta',
      stableBadge: 'Stable',
      fullNotes: 'Full notes',
      loadMore: 'Load more',
      loading: 'Loading changelog…',
      loadError: 'Failed to load the changelog. Please retry later, or view GitHub Releases directly.',
      empty: 'No releases yet.',
      viewAllGithub: 'View all releases on GitHub',
      highlightsHeadings: ['Highlights', '本版亮点', '亮點'],
      dateLocale: 'en-US',
    },
    faq: {
      tagline: 'FAQ',
      title: 'Frequently asked questions',
      subtitle: 'Licensing, data flow, mobile installation, and choosing an edition.',
      items: [
        {
          question: 'Is PicHarbor free? What license does it use?',
          answer:
            'Yes. PicHarbor is free and open source under GNU GPLv3, with no subscriptions or locked features.',
        },
        {
          question: 'Can I use the mobile app without a PC or NAS?',
          answer:
            'Yes. Install the mobile app to upload photos directly from your phone to Google Photos—no computer required.',
        },
        {
          question: 'Where are my photos stored? Does PicHarbor run a cloud server?',
          answer:
            'No. PicHarbor operates no cloud storage servers. Photos move only between your phone, your own PC/NAS, and any Google account you configure.',
        },
        {
          question: 'Will backup compress quality or delete photos from my phone?',
          answer:
            'No. Local archives keep original HEIC, RAW, video, and Live Photo files intact, and backup jobs are strictly read-only on your phone.',
        },
        {
          question: 'Why does iOS require sideloading, and why do mobile builds ask for an access code?',
          answer:
            'Mobile builds are in beta and not on the App Store yet, so iOS ships as an unsigned IPA (use SideStore, AltStore, or Sideloadly with auto-refresh). The access code is posted in the QQ group notice to coordinate beta updates and support.',
        },
        {
          question: 'Which edition should I choose?',
          answer:
            'Use Mobile alone for direct cloud upload; Desktop for Windows; Server Web or Docker for macOS, Linux, or NAS; and CLI for scripted or scheduled tasks.',
        },
      ],
    },
    cta: {
      title: 'Start backing up your photos',
      subtitle: 'Free, open source, no accounts—local archive, cloud sync, or both.',
      primaryBtn: 'Download',
      secondaryBtn: 'GitHub Repo',
    },
    footer: {
      description: 'Open-source photo backup and management for local archives and cloud sync.',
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
    screenshotDir: '/assets/screenshots/zh-hk',
    seo: {
      title: 'PicHarbor — 相片備份，本地與雲端',
      description:
        '開源相片備份與管理工具。支援手機直傳 Google 相簿、手機備份至電腦 / NAS 本地歸檔，以及本地歸檔同步雲端與回傳。提供桌面版、Server Web、手機端與 CLI（GNU GPLv3）。',
      keywords:
        'PicHarbor, 相片備份, iPhone 備份, Android 備份, 本地相簿, NAS 相簿, Google 相簿同步, 開源相片管理',
    },
    nav: {
      paths: '備份路徑',
      features: '功能',
      platforms: '多端形態',
      download: '下載',
      faq: '常見問題',
      github: 'GitHub',
      themeToggle: '切換深淺主題',
      langSwitch: '切換語言',
      menuToggle: '開啟選單',
    },
    hero: {
      badge: '開源免費 · GNU GPLv3',
      title: '相片備份，本地與雲端',
      subtitle:
        '手機相片可直接上載至 Google 相簿，亦可經 USB、無線或 FTP 歸檔至電腦與 NAS，再按需要同步雲端或回傳手機。',
      primaryCta: '前往下載',
      secondaryCta: 'GitHub',
      qqCta: 'QQ 群',
      desktopAlt: 'PicHarbor 備份總覽介面（桌面）',
      mobileAlt: 'PicHarbor 手機端備份介面',
    },
    paths: {
      tagline: '備份路徑',
      title: '三條路徑，獨立運作或自由組合',
      subtitle: '不限固定流程，按裝置條件選擇直傳雲端、本地歸檔，或兩者同時啟用。',
      diagramAriaLabel: '手機、電腦或 NAS 與 Google 相簿之間的三條備份路徑示意圖',
      diagram: {
        phone: '手機',
        phoneSub: 'iOS / Android',
        pcNas: '電腦 / NAS',
        pcNasSub: '本地歸檔',
        cloud: 'Google 相簿',
        cloudSub: '雲端同步',
        edgeDirect: '① 直傳（毋須電腦）',
        edgeLocal: '② USB / 無線 / FTP · 回傳',
        edgeSync: '③ 歸檔同步',
      },
      items: [
        {
          id: 'direct-cloud',
          badge: '01',
          icon: 'tabler:cloud-upload',
          title: '手機直達 Google 相簿',
          route: '手機 → Google 相簿',
          description: '安裝手機 App 即可直接上載，毋須電腦或 NAS 參與。',
        },
        {
          id: 'local-archive',
          badge: '02',
          icon: 'tabler:device-desktop',
          title: '手機歸檔至電腦 / NAS',
          route: '手機 ⇄ 電腦 / NAS',
          description: '經 USB、區域網絡無線或 FTP 增量寫入本地硬碟，並支援回傳手機。',
        },
        {
          id: 'archive-to-cloud',
          badge: '03',
          icon: 'tabler:arrows-transfer-up',
          title: '本地歸檔同步雲端',
          route: '電腦 / NAS → Google 相簿',
          description: '將已落盤的本地圖庫同步至 Google 相簿，同時保留本地與雲端副本。',
        },
      ],
    },
    features: {
      tagline: '核心功能',
      title: '圍繞原圖歸檔、同步與檢索設計',
      subtitle: '所有核心能力在不同裝置形態下保持一致。',
      rows: [
        {
          id: 'backup',
          icon: 'tabler:database-import',
          title: '備份',
          summary: '增量掃描、指紋去重與位元組校驗，完整保留 HEIC、RAW、影片與原況相片。',
          points: [
            { label: '增量備份', detail: '自動跳過已歸檔檔案，中斷後可從斷點續傳。' },
            { label: '指紋去重', detail: '按檔案內容指紋跨資料夾、跨硬碟識別重複項目。' },
            { label: '完整性校驗', detail: '先寫入暫存檔並核對位元組數，通過後再原子重新命名。' },
            { label: '範圍選擇', detail: '按相簿、日期區間、媒體類型與最小體積篩選任務。' },
          ],
          desktopShot: 'desktop-01.png',
          mobileShot: 'mobile-02.png',
          desktopAlt: 'PicHarbor 桌面端備份設定與任務介面',
          mobileAlt: 'PicHarbor 手機端備份介面',
        },
        {
          id: 'sync-restore',
          icon: 'tabler:cloud-upload',
          title: '雲同步與回傳',
          summary: '支援 Google 相簿原畫質不計配額上載，以及將歸檔相片同步回手機。',
          points: [
            { label: '原畫質不計配額', detail: '支援 Pixel 原畫質（不計配額）與節省空間模式，斷線自動重試。' },
            { label: '手機直傳或歸檔同步', detail: '手機端可獨立上載，電腦與 NAS 歸檔亦可批次同步。' },
            { label: '同步回手機', detail: '換機或清理後，可將本地歸檔中的相片重新傳回 iPhone 或 Android。' },
          ],
          desktopShot: 'desktop-03.png',
          mobileShot: 'mobile-04.png',
          desktopAlt: 'PicHarbor 桌面端雲同步與回傳介面',
          mobileAlt: 'PicHarbor 手機端同步介面',
        },
        {
          id: 'gallery',
          icon: 'tabler:photo-search',
          title: '圖庫',
          summary: '基於本地索引的離線圖庫，毋須連接手機即可瀏覽與篩選歷史相片。',
          points: [
            { label: '離線檢索', detail: '本地 SQLite 索引直接回應，不依賴網絡或外部服務。' },
            { label: '多維篩選', detail: '按拍攝時間、來源裝置、相簿與相片 / 影片類型快速定位。' },
            { label: '普通檔案儲存', detail: '原圖以標準資料夾結構保存，隨時可脫離軟件直接存取。' },
          ],
          desktopShot: 'desktop-02.png',
          mobileShot: 'mobile-01.png',
          desktopAlt: 'PicHarbor 桌面端離線圖庫與篩選介面',
          mobileAlt: 'PicHarbor 手機端圖庫瀏覽介面',
        },
      ],
      security: {
        title: '安全',
        summary: '不設帳戶系統，不經第三方中轉，預設以唯讀方式保護手機原圖。',
        items: [
          {
            icon: 'tabler:database-export',
            title: '資料自持',
            description: '相片與索引保存在你自己的硬碟或你指定的 Google 帳戶，沒有官方雲端伺服器與遙測上報。',
          },
          {
            icon: 'tabler:shield-lock',
            title: '唯讀採集',
            description: '備份任務只讀取手機媒體，不會修改或刪除裝置上的原始檔案，拔線或中斷不影響原圖。',
          },
          {
            icon: 'tabler:lock',
            title: '應用程式鎖',
            description: '支援本地應用程式鎖與伺服器密碼保護，發佈包統一附帶 SHA-256 校驗值。',
          },
        ],
      },
    },
    platforms: {
      tagline: '多端形態',
      title: '同一套功能，多種運行形態',
      subtitle: '按使用習慣選擇入口，備份規則與圖庫資料結構保持一致。',
      items: [
        {
          icon: 'tabler:app-window',
          title: '桌面版',
          description: 'Windows 單一檔案圖形程式，開箱即用。',
        },
        {
          icon: 'tabler:server',
          title: 'Server Web 版',
          description: '跨平台伺服器與 Docker 映像，用瀏覽器管理本地或 NAS 圖庫。',
        },
        {
          icon: 'tabler:device-mobile',
          title: '手機端',
          description: 'iOS 與 Android 應用程式，支援直傳 Google 相簿及區域網絡無線互傳。',
        },
        {
          icon: 'tabler:terminal-2',
          title: 'CLI',
          description: '跨平台指令列工具，適合腳本呼叫、定時任務與無頭環境。',
        },
      ],
    },
    download: {
      tagline: '下載中心',
      title: '取得對應版本',
      subtitle: '實時從 GitHub Releases 載入建置；手機端安裝包需憑 QQ 群訪問碼解鎖。',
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
          android: '已簽署的 Android 安裝包 (APK)，支援直傳 Google 相簿及區域網絡無線互傳。',
          ios: '未簽署 iOS 安裝包 (IPA)，支援直傳 Google 相簿及區域網絡無線互傳，需配合側載工具簽署安裝。',
        },
        downloadBtn: '下載',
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
    changelog: {
      openBtn: '更新日誌',
      title: '更新日誌',
      closeLabel: '關閉',
      filterAll: '全部',
      filterDesktop: '桌面版',
      filterMobile: '流動版',
      stableOnly: '僅正式版',
      desktopBadge: '桌面',
      mobileBadge: '流動',
      betaBadge: '測試版',
      stableBadge: '正式版',
      fullNotes: '完整說明',
      loadMore: '載入更多',
      loading: '正在載入更新日誌…',
      loadError: '更新日誌載入失敗，請稍後再試，或直接查閱 GitHub Releases。',
      empty: '暫無更新記錄。',
      viewAllGithub: '在 GitHub 查看全部發佈',
      highlightsHeadings: ['本版亮點', '本版亮点', 'Highlights'],
      dateLocale: 'zh-HK',
    },
    faq: {
      tagline: '常見問題',
      title: '常見問題',
      subtitle: '關於協議、資料流向、手機端安裝與版本選擇的說明。',
      items: [
        {
          question: 'PicHarbor 收費嗎？採用甚麼開源協議？',
          answer:
            '完全免費並開源，採用 GNU GPLv3 協議發佈於 GitHub，沒有月費訂閱或功能限制。',
        },
        {
          question: '沒有電腦或 NAS，可以單獨使用手機端嗎？',
          answer:
            '可以。安裝手機 App 後即可直接將手機相片上載至 Google 相簿，毋須搭配電腦或 NAS。',
        },
        {
          question: '相片存放在哪裏？會經過 PicHarbor 的伺服器嗎？',
          answer:
            '不會。PicHarbor 沒有官方雲端儲存伺服器。相片只會在你的手機、自建的電腦 / NAS 以及你主動設定的 Google 帳戶之間傳輸。',
        },
        {
          question: '備份會壓縮畫質或刪除手機原圖嗎？',
          answer:
            '不會。本地歸檔完整保留原始 HEIC、RAW、影片與原況相片；備份過程全程唯讀，不會修改或刪除手機端原圖。',
        },
        {
          question: 'iOS 為甚麼需要側載？手機端為甚麼需要訪問碼？',
          answer:
            '手機端仍在內測階段，尚未上架 App Store，因此以未簽署 IPA 提供（可使用 SideStore、AltStore 或 Sideloadly 側載並開啟自動續簽）。訪問碼於官方 QQ 群公告發佈，方便同步更新及排查問題。',
        },
        {
          question: '桌面版、Server Web 版、手機端與 CLI 應該點揀？',
          answer:
            '只需手機直傳雲端，裝手機端即可；主力使用 Windows 揀桌面版；於 macOS、Linux 或 NAS 長期運行揀 Server Web / Docker；腳本自動化用 CLI。',
        },
      ],
    },
    cta: {
      title: '開始備份你的相片',
      subtitle: '開源免費，不綁帳戶，按需要選擇本地或雲端路徑。',
      primaryBtn: '前往下載',
      secondaryBtn: 'GitHub 倉庫',
    },
    footer: {
      description: '開源相片備份與管理工具，支援本地歸檔與雲端同步。',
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
