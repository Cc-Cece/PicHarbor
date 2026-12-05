import type { DownloadI18n } from '~/i18n/translations';

const DESKTOP_REPO = 'Cc-Cece/PicHarbor';
const DESKTOP_RELEASES_API = `https://api.github.com/repos/${DESKTOP_REPO}/releases?per_page=50`;
const DESKTOP_RELEASES_URL = `https://github.com/${DESKTOP_REPO}/releases`;
const QQ_GROUP_URL = 'https://qm.qq.com/q/sTkhSX5HBo';
const MOBILE_VAULT_URL = '/mobile-vault.json';
const MOBILE_UNLOCK_STORAGE_KEY = 'picharbor-mobile-unlock';
const DESKTOP_CACHE_KEY = 'picharbor-desktop-releases-cache-v1';
const DESKTOP_CACHE_TTL_MS = 10 * 60 * 1000;
const MIN_PBKDF2_ITERATIONS = 200000;

type Platform = 'windows' | 'macos' | 'linux' | 'docker' | 'android' | 'ios';
type Variant = 'gui' | 'server' | 'cli';
type Channel = 'beta' | 'stable';

interface GitHubAsset {
  name: string;
  size: number;
  browser_download_url: string;
}

interface GitHubRelease {
  tag_name: string;
  draft: boolean;
  prerelease: boolean;
  published_at: string;
  html_url: string;
  assets?: GitHubAsset[];
}

interface NormalizedAsset {
  name: string;
  arch: string;
  archLabel: string;
  priority?: number;
  size: number;
  url: string;
  sha256Url: string;
}

interface ChannelRelease {
  tag: string;
  prerelease: boolean;
  publishedAt: string;
  releaseUrl: string;
  assets: NormalizedAsset[];
}

interface MobileChannelEntry {
  tag: string;
  prerelease: boolean;
  publishedAt: string;
  releaseUrl: string;
  android?: NormalizedAsset[];
  ios?: NormalizedAsset[];
}

interface MobilePayload {
  version: number;
  releasesApiUrl?: string;
  releasesPageUrl?: string;
  guides?: {
    ios?: { zh?: string; en?: string };
    android?: { zh?: string; en?: string };
  };
  channels: {
    beta?: MobileChannelEntry;
    stable?: MobileChannelEntry;
  };
}

interface VaultFile {
  schemaVersion: number;
  vaultId: string;
  kdf: {
    name: string;
    hash: string;
    iterations: number;
    salt: string;
  };
  cipher: {
    name: string;
    iv: string;
  };
  ciphertext: string;
}

function escapeHtml(value: unknown): string {
  return String(value ?? '')
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;')
    .replaceAll("'", '&#39;');
}

function formatTemplate(template: string, vars: Record<string, string | number>): string {
  let out = template;
  for (const [key, val] of Object.entries(vars)) {
    out = out.replaceAll(`{${key}}`, String(val));
  }
  return out;
}

function formatBytes(bytes: number): string {
  if (!Number.isFinite(bytes) || bytes <= 0) return '';
  const units = ['B', 'KB', 'MB', 'GB'];
  let value = bytes;
  let idx = 0;
  while (value >= 1024 && idx < units.length - 1) {
    value /= 1024;
    idx++;
  }
  return `${value.toFixed(idx >= 2 ? 1 : 0)} ${units[idx]}`;
}

function formatDate(isoString: string): string {
  if (!isoString) return '';
  const d = new Date(isoString);
  if (Number.isNaN(d.getTime())) return '';
  const y = d.getFullYear();
  const m = String(d.getMonth() + 1).padStart(2, '0');
  const day = String(d.getDate()).padStart(2, '0');
  return `${y}-${m}-${day}`;
}

export function detectInitialSelection(
  uaInput = navigator.userAgent,
  platformInput = navigator.platform,
  maxTouchPointsInput = navigator.maxTouchPoints
): { platform: Platform; variant: Variant | null } {
  const ua = String(uaInput ?? '');
  const plat = String(platformInput ?? '');
  const touchPoints = Number(maxTouchPointsInput ?? 0);

  if (/iPhone|iPad|iPod/i.test(ua) || (/Macintosh/i.test(ua) && touchPoints > 1)) {
    return { platform: 'ios', variant: null };
  }
  if (/Android/i.test(ua)) {
    return { platform: 'android', variant: null };
  }
  if (/Windows|Win32|Win64/i.test(ua)) {
    return { platform: 'windows', variant: 'gui' };
  }
  if (/Macintosh|Mac OS X|MacIntel|MacARM/i.test(ua)) {
    return { platform: 'macos', variant: 'server' };
  }
  if (/Linux|X11/i.test(ua)) {
    return { platform: 'linux', variant: 'server' };
  }
  if (/Win/i.test(plat)) {
    return { platform: 'windows', variant: 'gui' };
  }
  if (/Mac/i.test(plat)) {
    return { platform: 'macos', variant: 'server' };
  }
  if (/Linux/i.test(plat)) {
    return { platform: 'linux', variant: 'server' };
  }
  return { platform: 'windows', variant: 'gui' };
}

function getAvailableVariants(platform: Platform): Variant[] {
  if (platform === 'windows') return ['gui', 'server', 'cli'];
  if (platform === 'macos' || platform === 'linux') return ['server', 'cli'];
  return [];
}

function isMobilePlatform(platform: Platform): platform is 'android' | 'ios' {
  return platform === 'android' || platform === 'ios';
}

function findDesktopChecksumUrl(
  assets: GitHubAsset[],
  assetName: string,
  variant: Variant,
  releaseHtmlUrl: string
): string {
  const exact = assets.find((a) => a.name.toLowerCase() === `${assetName.toLowerCase()}.sha256`);
  if (exact) return exact.browser_download_url;

  const preferredSum =
    variant === 'server' ? 'PicHarbor.Server-SHA256SUMS.txt' : 'PicHarbor-Desktop-CLI-SHA256SUMS.txt';
  const sumFile =
    assets.find((a) => a.name.toLowerCase() === preferredSum.toLowerCase()) ||
    assets.find((a) => /SHA256SUMS\.txt$/i.test(a.name));
  return sumFile ? sumFile.browser_download_url : releaseHtmlUrl;
}

function classifyDesktopAsset(asset: GitHubAsset): {
  platform: Platform;
  variant: Variant;
  arch: string;
  archLabel: string;
  priority: number;
} | null {
  const name = asset.name || '';
  if (/\.sha256$/i.test(name) || /SHA256SUMS\.txt$/i.test(name) || /login[-_]?helper/i.test(name)) {
    return null;
  }

  if (/^PicHarbor\.Gui\.exe$/i.test(name)) {
    return { platform: 'windows', variant: 'gui', arch: 'win-x64', archLabel: 'Windows x64 (EXE)', priority: 1 };
  }
  if (/^PicHarbor\.Server-win-x64\.exe$/i.test(name)) {
    return { platform: 'windows', variant: 'server', arch: 'win-x64', archLabel: 'Windows x64 (EXE)', priority: 1 };
  }
  if (/^PicHarbor\.Server-linux-x64$/i.test(name)) {
    return { platform: 'linux', variant: 'server', arch: 'linux-x64', archLabel: 'Linux x64', priority: 1 };
  }
  if (/^PicHarbor\.Server-linux-arm64$/i.test(name)) {
    return { platform: 'linux', variant: 'server', arch: 'linux-arm64', archLabel: 'Linux ARM64', priority: 2 };
  }
  if (/^PicHarbor\.Server-osx-arm64$/i.test(name)) {
    return {
      platform: 'macos',
      variant: 'server',
      arch: 'osx-arm64',
      archLabel: 'macOS Apple Silicon (arm64)',
      priority: 1,
    };
  }
  if (/^PicHarbor\.Server-osx-x64$/i.test(name)) {
    return { platform: 'macos', variant: 'server', arch: 'osx-x64', archLabel: 'macOS Intel (x64)', priority: 2 };
  }
  if (/^PicHarbor-.*-osx-arm64\.dmg$/i.test(name)) {
    return {
      platform: 'macos',
      variant: 'server',
      arch: 'osx-arm64-dmg',
      archLabel: 'macOS Apple Silicon (DMG)',
      priority: 3,
    };
  }
  if (/^PicHarbor-.*-osx-x64\.dmg$/i.test(name)) {
    return { platform: 'macos', variant: 'server', arch: 'osx-x64-dmg', archLabel: 'macOS Intel (DMG)', priority: 4 };
  }

  if (/^picharbor-win-x64\.exe$/i.test(name) || /^picharbor\.exe$/i.test(name)) {
    return { platform: 'windows', variant: 'cli', arch: 'win-x64', archLabel: 'Windows x64 (EXE)', priority: 1 };
  }
  if (/^picharbor-linux-x64$/i.test(name)) {
    return { platform: 'linux', variant: 'cli', arch: 'linux-x64', archLabel: 'Linux x64', priority: 1 };
  }
  if (/^picharbor-linux-arm64$/i.test(name)) {
    return { platform: 'linux', variant: 'cli', arch: 'linux-arm64', archLabel: 'Linux ARM64', priority: 2 };
  }
  if (/^picharbor-osx-arm64$/i.test(name)) {
    return {
      platform: 'macos',
      variant: 'cli',
      arch: 'osx-arm64',
      archLabel: 'macOS Apple Silicon (arm64)',
      priority: 1,
    };
  }
  if (/^picharbor-osx-x64$/i.test(name)) {
    return { platform: 'macos', variant: 'cli', arch: 'osx-x64', archLabel: 'macOS Intel (x64)', priority: 2 };
  }

  return null;
}

function extractMatchingDesktopRelease(
  releases: GitHubRelease[],
  platform: Platform,
  variant: Variant | null,
  wantPrerelease: boolean
): ChannelRelease | null {
  for (const rel of releases) {
    if (Boolean(rel.prerelease) !== wantPrerelease) continue;
    const assets = Array.isArray(rel.assets) ? rel.assets : [];

    if (platform === 'docker') {
      const hasServer = assets.some((a) => /^PicHarbor\.Server-/i.test(a.name));
      if (hasServer) {
        return {
          tag: rel.tag_name,
          prerelease: Boolean(rel.prerelease),
          publishedAt: rel.published_at,
          releaseUrl: rel.html_url,
          assets: [],
        };
      }
      continue;
    }

    if (!variant) continue;

    const matched: NormalizedAsset[] = [];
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
          sha256Url: findDesktopChecksumUrl(assets, a.name, variant, rel.html_url),
        });
      }
    }

    if (matched.length > 0) {
      matched.sort((a, b) => (a.priority ?? 99) - (b.priority ?? 99));
      return {
        tag: rel.tag_name,
        prerelease: Boolean(rel.prerelease),
        publishedAt: rel.published_at,
        releaseUrl: rel.html_url,
        assets: matched,
      };
    }
  }
  return null;
}

function base64ToBytes(b64: string): Uint8Array<ArrayBuffer> {
  const bin = atob(b64);
  const buffer = new ArrayBuffer(bin.length);
  const bytes = new Uint8Array(buffer);
  for (let i = 0; i < bin.length; i++) {
    bytes[i] = bin.charCodeAt(i);
  }
  return bytes;
}

async function decryptMobileVault(vault: VaultFile, accessCode: string): Promise<MobilePayload> {
  if (!window.crypto || !window.crypto.subtle) {
    const err = new Error('WebCrypto unavailable') as Error & { code?: string };
    err.code = 'CRYPTO_UNAVAILABLE';
    throw err;
  }

  const iterations = Number(vault?.kdf?.iterations || 0);
  if (iterations < MIN_PBKDF2_ITERATIONS) {
    throw new Error('Invalid PBKDF2 iteration count');
  }

  const encoder = new TextEncoder();
  const keyMaterial = await window.crypto.subtle.importKey(
    'raw',
    encoder.encode(accessCode),
    'PBKDF2',
    false,
    ['deriveKey']
  );

  const aesKey = await window.crypto.subtle.deriveKey(
    {
      name: 'PBKDF2',
      salt: base64ToBytes(vault.kdf.salt),
      iterations,
      hash: vault.kdf.hash || 'SHA-256',
    },
    keyMaterial,
    { name: 'AES-GCM', length: 256 },
    false,
    ['decrypt']
  );

  const decryptedBuffer = await window.crypto.subtle.decrypt(
    {
      name: 'AES-GCM',
      iv: base64ToBytes(vault.cipher.iv),
    },
    aesKey,
    base64ToBytes(vault.ciphertext)
  );

  const jsonText = new TextDecoder().decode(decryptedBuffer);
  const payload = JSON.parse(jsonText) as MobilePayload;
  if (!payload || typeof payload !== 'object' || !payload.channels) {
    throw new Error('Malformed mobile payload');
  }
  return payload;
}

function pickDefaultChannel(channelData: { beta: ChannelRelease | null; stable: ChannelRelease | null }): Channel {
  const { beta, stable } = channelData;
  if (beta && stable) {
    const betaTime = new Date(beta.publishedAt || 0).getTime();
    const stableTime = new Date(stable.publishedAt || 0).getTime();
    return stableTime >= betaTime ? 'stable' : 'beta';
  }
  if (stable) return 'stable';
  return 'beta';
}

export function initDownloadHub(root: HTMLElement, i18n: DownloadI18n): void {
  const platformSelect = root.querySelector<HTMLSelectElement>('#platformSelect');
  const variantField = root.querySelector<HTMLElement>('#variantField');
  const variantSelect = root.querySelector<HTMLSelectElement>('#variantSelect');
  const channelField = root.querySelector<HTMLElement>('#channelField');
  const channelSelect = root.querySelector<HTMLSelectElement>('#channelSelect');
  const noticeEl = root.querySelector<HTMLElement>('#downloadNotice');
  const resultEl = root.querySelector<HTMLElement>('#downloadResult');
  const releaseLinkEl = root.querySelector<HTMLAnchorElement>('#releaseLink');

  if (!platformSelect || !resultEl) return;

  const initial = detectInitialSelection();
  const state = {
    platform: initial.platform as Platform,
    variant: initial.variant as Variant | null,
    channel: 'beta' as Channel,
    desktopLoading: true,
    desktopApiFailed: false,
    desktopReleases: [] as GitHubRelease[],
    mobileVault: null as VaultFile | null,
    mobileVaultError: false,
    mobileUnlocked: false,
    mobilePayload: null as MobilePayload | null,
    mobileLiveChannels: null as MobilePayload['channels'] | null,
    gateFailCount: 0,
    gateCooldownUntil: 0,
    gateBusy: false,
  };

  function getDesktopChannelData(platform: Platform, variant: Variant | null) {
    return {
      beta: extractMatchingDesktopRelease(state.desktopReleases, platform, variant, true),
      stable: extractMatchingDesktopRelease(state.desktopReleases, platform, variant, false),
    };
  }

  function getMobileChannelData(platform: 'android' | 'ios') {
    const source = state.mobileLiveChannels || state.mobilePayload?.channels || {};
    const result: { beta: ChannelRelease | null; stable: ChannelRelease | null } = { beta: null, stable: null };
    for (const ch of ['beta', 'stable'] as const) {
      const rel = source[ch];
      if (!rel) continue;
      const list = Array.isArray(rel[platform]) ? rel[platform] : [];
      if (list.length > 0) {
        result[ch] = {
          tag: rel.tag,
          prerelease: ch === 'beta',
          publishedAt: rel.publishedAt,
          releaseUrl: rel.releaseUrl,
          assets: list,
        };
      }
    }
    return result;
  }

  function syncVariantOptions() {
    if (!variantField || !variantSelect) return;
    const variants = getAvailableVariants(state.platform);
    if (variants.length === 0) {
      variantField.hidden = true;
      state.variant = null;
      return;
    }
    variantField.hidden = false;
    if (!state.variant || !variants.includes(state.variant)) {
      state.variant = state.platform === 'windows' ? 'gui' : variants[0];
    }
    variantSelect.innerHTML = variants
      .map((v) => `<option value="${v}">${escapeHtml(i18n.variants[v])}</option>`)
      .join('');
    variantSelect.value = state.variant;
  }

  function syncChannelSelection(preferLatestDefault: boolean) {
    if (!channelField || !channelSelect) return;

    if (isMobilePlatform(state.platform) && !state.mobileUnlocked) {
      channelField.hidden = true;
      return;
    }

    if (!isMobilePlatform(state.platform) && state.desktopApiFailed) {
      channelField.hidden = true;
      return;
    }

    const channelData = isMobilePlatform(state.platform)
      ? getMobileChannelData(state.platform)
      : getDesktopChannelData(state.platform, state.variant);

    const available: Channel[] = [];
    if (channelData.beta) available.push('beta');
    if (channelData.stable) available.push('stable');
    if (available.length === 0) available.push('beta');

    channelField.hidden = false;

    if (preferLatestDefault || !available.includes(state.channel)) {
      state.channel = pickDefaultChannel(channelData);
    }

    channelSelect.innerHTML = available
      .map((ch) => `<option value="${ch}">${escapeHtml(i18n.channels[ch])}</option>`)
      .join('');
    channelSelect.value = state.channel;
  }

  function bindCopyButtons(container: HTMLElement) {
    container.querySelectorAll<HTMLButtonElement>('[data-copy-target]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        const targetId = btn.getAttribute('data-copy-target');
        const codeEl = targetId ? container.querySelector<HTMLElement>(`#${targetId}`) : null;
        const text = codeEl?.textContent ?? '';
        if (!text) return;
        try {
          await navigator.clipboard.writeText(text);
          const original = btn.textContent;
          btn.textContent = i18n.copiedBtn;
          window.setTimeout(() => {
            btn.textContent = original;
          }, 1800);
        } catch (_) {}
      });
    });
  }

  function renderBinaryResult(
    container: HTMLElement,
    opts: { title: string; desc: string; release: ChannelRelease; extraHtml?: string }
  ) {
    const { title, desc, release, extraHtml = '' } = opts;
    const primary = release.assets[0];
    const others = release.assets.slice(1);
    const badgeClass = release.prerelease ? 'dl-badge-beta' : 'dl-badge-stable';
    const badgeText = release.prerelease ? i18n.channels.beta : i18n.channels.stable;

    const metaItems = [
      `<span class="font-mono font-semibold text-heading">${escapeHtml(release.tag)}</span>`,
      release.publishedAt ? `<span>${escapeHtml(formatDate(release.publishedAt))}</span>` : '',
      primary.size ? `<span>${escapeHtml(formatBytes(primary.size))}</span>` : '',
      `<a href="${escapeHtml(primary.sha256Url || release.releaseUrl)}" target="_blank" rel="noopener noreferrer" class="text-blue-600 dark:text-blue-400 hover:underline font-medium">${escapeHtml(i18n.sha256Link)}</a>`,
    ].filter(Boolean);

    let otherArchHtml = '';
    if (others.length > 0) {
      const rows = others
        .map(
          (asset) => `
          <div class="flex flex-col sm:flex-row sm:items-center justify-between gap-2 py-3 border-t border-slate-200 dark:border-slate-800 first:border-t-0">
            <div class="min-w-0">
              <div class="text-sm font-medium text-heading">${escapeHtml(asset.archLabel)}</div>
              <div class="text-xs text-muted font-mono break-all">${escapeHtml(asset.name)}${asset.size ? ` · ${escapeHtml(formatBytes(asset.size))}` : ''}</div>
            </div>
            <div class="flex items-center gap-3 shrink-0 text-sm">
              <a href="${escapeHtml(asset.url)}" rel="noopener noreferrer" class="font-semibold text-blue-600 dark:text-blue-400 hover:underline">${escapeHtml(i18n.otherArchDownload)}</a>
              <a href="${escapeHtml(asset.sha256Url || release.releaseUrl)}" target="_blank" rel="noopener noreferrer" class="text-muted hover:text-heading hover:underline">SHA-256</a>
            </div>
          </div>`
        )
        .join('');

      otherArchHtml = `
        <details class="mt-5 rounded-xl border border-slate-200 dark:border-slate-800 bg-page px-4 py-3">
          <summary class="cursor-pointer text-sm font-medium text-heading select-none">${escapeHtml(
            formatTemplate(i18n.otherArchSummary, { count: others.length })
          )}</summary>
          <div class="mt-2">${rows}</div>
        </details>`;
    }

    container.innerHTML = `
      <div class="flex flex-wrap items-center gap-2.5">
        <h3 class="text-heading text-xl font-bold">${escapeHtml(title)}</h3>
        <span class="${badgeClass}">${escapeHtml(badgeText)}</span>
      </div>
      <p class="mt-2 text-sm sm:text-base text-muted leading-relaxed">${escapeHtml(desc)}</p>
      <div class="mt-6 flex flex-col items-start gap-3">
        <a id="primaryDownloadBtn" href="${escapeHtml(primary.url)}" rel="noopener noreferrer" class="btn-primary w-full sm:w-auto max-w-full">
          <svg class="h-5 w-5 shrink-0" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"></path><polyline points="7 10 12 15 17 10"></polyline><line x1="12" y1="15" x2="12" y2="3"></line></svg>
          <span class="truncate">${escapeHtml(formatTemplate(i18n.downloadBtn, { file: primary.name }))}</span>
        </a>
        <div class="flex flex-wrap items-center gap-x-2.5 gap-y-1 text-xs sm:text-sm text-muted">
          ${metaItems.join('<span aria-hidden="true">·</span>')}
        </div>
      </div>
      ${otherArchHtml}
      ${extraHtml}
    `;
  }

  function renderDesktopFallback(container: HTMLElement) {
    const key = state.variant || 'gui';
    container.innerHTML = `
      <h3 class="text-heading text-xl font-bold">${escapeHtml(i18n.titles[key])}</h3>
      <p class="mt-2 text-sm sm:text-base text-muted leading-relaxed">${escapeHtml(i18n.descriptions[key])}</p>
      <div class="mt-6">
        <a id="primaryDownloadBtn" href="${escapeHtml(DESKTOP_RELEASES_URL)}" target="_blank" rel="noopener noreferrer" class="btn-primary w-full sm:w-auto">
          <span>${escapeHtml(i18n.openReleasesBtn)}</span>
        </a>
      </div>
    `;
  }

  function renderDockerResult(container: HTMLElement, release: ChannelRelease | null) {
    const tag = release?.tag || '';
    const docUrl = tag
      ? `https://github.com/${DESKTOP_REPO}/blob/${encodeURIComponent(tag)}/docs/server-deployment.md`
      : DESKTOP_RELEASES_URL;

    const composeCmd = [
      `git clone https://github.com/${DESKTOP_REPO}.git`,
      `cd PicHarbor${tag ? ` && git checkout ${tag}` : ''}`,
      `# Generate password hash via: printf '%s\\n' 'your-strong-password' | ./PicHarbor.Server --hash-password`,
      `PICHARBOR_PASSWORD_HASH='pbkdf2-sha256$...' docker compose up -d --build`,
    ].join('\n');

    const runCmd = [
      `docker buildx build --platform linux/amd64,linux/arm64 --build-arg FETCH_PYTHON_RUNTIME=true -t picharbor-server:latest .`,
      `docker run -d --name picharbor-server -p 5080:5080 \\`,
      `  -e PicHarbor__BindMode=server \\`,
      `  -e PicHarbor__PasswordHash='pbkdf2-sha256$...' \\`,
      `  -v picharbor_archive:/data/archive \\`,
      `  -v picharbor_config:/data/config \\`,
      `  -v picharbor_cache:/data/cache \\`,
      `  picharbor-server:latest`,
    ].join('\n');

    const badgeHtml = release
      ? `<span class="${release.prerelease ? 'dl-badge-beta' : 'dl-badge-stable'}">${escapeHtml(
          release.prerelease ? i18n.channels.beta : i18n.channels.stable
        )}</span>`
      : `<span class="dl-badge-stable">linux/amd64 · linux/arm64</span>`;

    const metaParts = [
      release ? `<span class="font-mono font-semibold text-heading">${escapeHtml(release.tag)}</span>` : '',
      release?.publishedAt ? `<span>${escapeHtml(formatDate(release.publishedAt))}</span>` : '',
      `<span>linux/amd64, linux/arm64</span>`,
      `<a href="${escapeHtml(docUrl)}" target="_blank" rel="noopener noreferrer" class="text-blue-600 dark:text-blue-400 hover:underline font-medium">${escapeHtml(i18n.dockerDocLink)}</a>`,
    ].filter(Boolean);

    container.innerHTML = `
      <div class="flex flex-wrap items-center gap-2.5">
        <h3 class="text-heading text-xl font-bold">${escapeHtml(i18n.titles.docker)}</h3>
        ${badgeHtml}
      </div>
      <p class="mt-2 text-sm sm:text-base text-muted leading-relaxed">${escapeHtml(i18n.descriptions.docker)}</p>

      <div class="mt-5 rounded-xl border border-slate-200 dark:border-slate-800 overflow-hidden">
        <div class="flex items-center justify-between gap-2 bg-slate-100 dark:bg-slate-800/90 px-4 py-2 text-xs font-medium text-slate-700 dark:text-slate-200">
          <span>${escapeHtml(i18n.dockerComposeLabel)}</span>
          <button type="button" data-copy-target="dockerComposeCode" class="rounded-md border border-slate-300 dark:border-slate-600 bg-white dark:bg-slate-900 px-2.5 py-1 text-xs font-medium hover:bg-slate-50 dark:hover:bg-slate-800 cursor-pointer">${escapeHtml(i18n.copyBtn)}</button>
        </div>
        <pre id="dockerComposeCode" class="dl-code-block">${escapeHtml(composeCmd)}</pre>
      </div>

      <div class="mt-3 flex flex-wrap items-center gap-x-2.5 gap-y-1 text-xs sm:text-sm text-muted">
        ${metaParts.join('<span aria-hidden="true">·</span>')}
      </div>

      <details class="mt-5 rounded-xl border border-slate-200 dark:border-slate-800 bg-page px-4 py-3">
        <summary class="cursor-pointer text-sm font-medium text-heading select-none">${escapeHtml(i18n.dockerRunSummary)}</summary>
        <div class="mt-3 rounded-xl border border-slate-200 dark:border-slate-800 overflow-hidden">
          <div class="flex items-center justify-between gap-2 bg-slate-100 dark:bg-slate-800/90 px-4 py-2 text-xs font-medium text-slate-700 dark:text-slate-200">
            <span>docker buildx / docker run</span>
            <button type="button" data-copy-target="dockerRunCode" class="rounded-md border border-slate-300 dark:border-slate-600 bg-white dark:bg-slate-900 px-2.5 py-1 text-xs font-medium hover:bg-slate-50 dark:hover:bg-slate-800 cursor-pointer">${escapeHtml(i18n.copyBtn)}</button>
          </div>
          <pre id="dockerRunCode" class="dl-code-block">${escapeHtml(runCmd)}</pre>
        </div>
      </details>
    `;

    bindCopyButtons(container);
  }

  function setGateError(msg: string) {
    const errEl = root.querySelector<HTMLElement>('#gateError');
    if (errEl) errEl.textContent = msg;
  }

  function setGateBusy(busy: boolean) {
    const btn = root.querySelector<HTMLButtonElement>('#gateSubmitBtn');
    const input = root.querySelector<HTMLInputElement>('#gateCodeInput');
    if (btn) {
      btn.disabled = busy;
      btn.textContent = busy ? i18n.gateUnlocking : i18n.gateUnlockBtn;
    }
    if (input) input.disabled = busy;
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

  async function refreshMobileLiveReleases() {
    const apiUrl = state.mobilePayload?.releasesApiUrl;
    if (!apiUrl) return;
    try {
      const res = await fetch(apiUrl, { headers: { Accept: 'application/vnd.github+json' } });
      if (!res.ok) return;
      const raw = (await res.json()) as GitHubRelease[];
      if (!Array.isArray(raw)) return;

      const published = raw
        .filter((r) => !r.draft)
        .sort((a, b) => new Date(b.published_at).getTime() - new Date(a.published_at).getTime());

      const parseRel = (rel?: GitHubRelease): MobileChannelEntry | null => {
        if (!rel) return null;
        const assets = Array.isArray(rel.assets) ? rel.assets : [];
        const findSum = (name: string) => {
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
            .map((a) => ({
              name: a.name,
              arch: /arm64/i.test(a.name) ? 'arm64' : 'universal',
              archLabel: /arm64/i.test(a.name) ? 'Android ARM64 (APK)' : 'Android (APK)',
              size: a.size,
              url: a.browser_download_url,
              sha256Url: findSum(a.name),
            })),
          ios: assets
            .filter((a) => /^PicHarbor-iOS-.*\.ipa$/i.test(a.name))
            .map((a) => ({
              name: a.name,
              arch: 'unsigned-ipa',
              archLabel: 'iOS (Unsigned IPA)',
              size: a.size,
              url: a.browser_download_url,
              sha256Url: findSum(a.name),
            })),
        };
      };

      const beta = parseRel(published.find((r) => r.prerelease));
      const stable = parseRel(published.find((r) => !r.prerelease));
      const channels: MobilePayload['channels'] = {};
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
      // Keep decrypted vault snapshot on network failure
    }
  }

  async function handleGateSubmit(rawInput: string) {
    if (state.gateBusy) return;
    const now = Date.now();
    if (now < state.gateCooldownUntil) {
      const sec = Math.ceil((state.gateCooldownUntil - now) / 1000);
      setGateError(formatTemplate(i18n.gateErrorCooldown, { sec }));
      return;
    }

    const code = String(rawInput || '').trim().toUpperCase();
    if (!code) {
      setGateError(i18n.gateErrorEmpty);
      return;
    }

    if (!state.mobileVault) {
      await loadMobileVault();
    }
    if (!state.mobileVault) {
      setGateError(i18n.gateErrorVault);
      return;
    }

    state.gateBusy = true;
    setGateBusy(true);
    setGateError('');

    try {
      const payload = await decryptMobileVault(state.mobileVault, code);
      state.mobileUnlocked = true;
      state.mobilePayload = payload;
      state.gateFailCount = 0;
      state.gateCooldownUntil = 0;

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
      const errorObj = err as { code?: string };
      if (errorObj?.code === 'CRYPTO_UNAVAILABLE') {
        setGateError(i18n.gateErrorCrypto);
      } else {
        state.gateFailCount += 1;
        const delayMs = Math.min(800 * Math.pow(2, state.gateFailCount - 1), 10000);
        state.gateCooldownUntil = Date.now() + delayMs;
        const sec = Math.max(1, Math.ceil(delayMs / 1000));
        setGateError(formatTemplate(i18n.gateErrorWrong, { sec }));
        await new Promise((resolve) => window.setTimeout(resolve, delayMs));
      }
    } finally {
      state.gateBusy = false;
      if (!state.mobileUnlocked) {
        setGateBusy(false);
      }
    }
  }

  function renderMobileGate(container: HTMLElement) {
    container.innerHTML = `
      <div class="space-y-4">
        <div class="flex items-center gap-3">
          <div class="inline-flex h-10 w-10 items-center justify-center rounded-xl bg-blue-600/10 text-blue-700 dark:bg-blue-500/15 dark:text-blue-400">
            <svg class="h-5 w-5" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="11" width="18" height="11" rx="2" ry="2"></rect><path d="M7 11V7a5 5 0 0 1 10 0v4"></path></svg>
          </div>
          <h3 class="text-heading text-lg sm:text-xl font-bold">${escapeHtml(i18n.gateTitle)}</h3>
        </div>
        <p class="text-sm sm:text-base text-muted leading-relaxed">${escapeHtml(i18n.gateDesc)}</p>
        <form id="mobileGateForm" class="flex flex-col sm:flex-row gap-3" autocomplete="off">
          <input
            id="gateCodeInput"
            type="text"
            maxlength="12"
            inputmode="text"
            spellcheck="false"
            autocomplete="off"
            placeholder="${escapeHtml(i18n.gatePlaceholder)}"
            aria-label="${escapeHtml(i18n.gatePlaceholder)}"
            class="w-full sm:max-w-xs rounded-xl border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-900 px-4 py-2.5 text-sm font-mono uppercase tracking-widest text-heading focus:outline-none focus:ring-2 focus:ring-blue-500"
          />
          <button id="gateSubmitBtn" type="submit" class="btn-primary sm:py-2.5">${escapeHtml(i18n.gateUnlockBtn)}</button>
        </form>
        <div id="gateError" role="alert" class="min-h-5 text-sm font-medium text-red-600 dark:text-red-400"></div>
        <div class="flex flex-wrap items-center gap-3 border-t border-slate-200 dark:border-slate-800 pt-4 text-sm">
          <span class="text-muted">${escapeHtml(i18n.gateQqHint)}</span>
          <a href="${escapeHtml(QQ_GROUP_URL)}" target="_blank" rel="noopener noreferrer" class="font-semibold text-blue-600 dark:text-blue-400 hover:underline">${escapeHtml(i18n.gateQqBtn)} →</a>
        </div>
      </div>
    `;

    const form = container.querySelector<HTMLFormElement>('#mobileGateForm');
    const input = container.querySelector<HTMLInputElement>('#gateCodeInput');
    if (form && input) {
      form.addEventListener('submit', (e) => {
        e.preventDefault();
        handleGateSubmit(input.value);
      });
    }
  }

  function renderMobileUnlocked(container: HTMLElement, release: ChannelRelease | null) {
    const plat = state.platform as 'android' | 'ios';
    if (!release || !release.assets || release.assets.length === 0) {
      const fallbackUrl = state.mobilePayload?.releasesPageUrl || DESKTOP_RELEASES_URL;
      container.innerHTML = `
        <h3 class="text-heading text-xl font-bold">${escapeHtml(i18n.titles[plat])}</h3>
        <p class="mt-2 text-sm text-muted">${escapeHtml(i18n.noAssetNotice)}</p>
        <div class="mt-5">
          <a id="primaryDownloadBtn" href="${escapeHtml(fallbackUrl)}" target="_blank" rel="noopener noreferrer" class="btn-primary">${escapeHtml(i18n.openReleasesBtn)}</a>
        </div>
        <div class="mt-4">
          <button type="button" id="mobileLockBtn" class="text-xs text-muted hover:text-heading underline cursor-pointer">${escapeHtml(i18n.gateLockBtn)}</button>
        </div>
      `;
      container.querySelector('#mobileLockBtn')?.addEventListener('click', lockMobileAccess);
      return;
    }

    let guideHtml = '';
    if (plat === 'ios') {
      const g = state.mobilePayload?.guides?.ios || {};
      const url = i18n.guideLang === 'zh' ? g.zh || g.en || release.releaseUrl : g.en || g.zh || release.releaseUrl;
      guideHtml = `
        <div class="mt-5 rounded-xl border border-amber-200 dark:border-amber-900/70 bg-amber-50/70 dark:bg-amber-950/30 p-4 text-sm space-y-1.5">
          <div class="font-semibold text-amber-900 dark:text-amber-200">${escapeHtml(i18n.iosGuideTitle)}</div>
          <p class="text-amber-800/90 dark:text-amber-200/80 leading-relaxed">${escapeHtml(i18n.iosGuideDesc)}</p>
          <a href="${escapeHtml(url)}" target="_blank" rel="noopener noreferrer" class="inline-flex items-center gap-1 font-semibold text-blue-700 dark:text-blue-400 hover:underline">${escapeHtml(i18n.iosGuideLink)} →</a>
        </div>`;
    } else {
      const g = state.mobilePayload?.guides?.android || {};
      const url = i18n.guideLang === 'zh' ? g.zh || g.en || release.releaseUrl : g.en || g.zh || release.releaseUrl;
      guideHtml = `
        <div class="mt-5 rounded-xl border border-slate-200 dark:border-slate-800 bg-page p-4 text-sm space-y-1.5">
          <div class="font-semibold text-heading">${escapeHtml(i18n.androidGuideTitle)}</div>
          <p class="text-muted leading-relaxed">${escapeHtml(i18n.androidGuideDesc)}</p>
          <a href="${escapeHtml(url)}" target="_blank" rel="noopener noreferrer" class="inline-flex items-center gap-1 font-semibold text-blue-600 dark:text-blue-400 hover:underline">${escapeHtml(i18n.androidGuideLink)} →</a>
        </div>`;
    }

    const lockHtml = `
      <div class="mt-4 pt-3 border-t border-slate-200 dark:border-slate-800">
        <button type="button" id="mobileLockBtn" class="text-xs text-muted hover:text-heading underline cursor-pointer">${escapeHtml(i18n.gateLockBtn)}</button>
      </div>`;

    renderBinaryResult(container, {
      title: i18n.titles[plat],
      desc: i18n.descriptions[plat],
      release,
      extraHtml: guideHtml + lockHtml,
    });

    container.querySelector('#mobileLockBtn')?.addEventListener('click', lockMobileAccess);
  }

  function renderDownloadArea() {
    platformSelect!.value = state.platform;
    syncVariantOptions();
    syncChannelSelection(false);

    if (noticeEl) {
      noticeEl.hidden = true;
      noticeEl.textContent = '';
    }

    if (isMobilePlatform(state.platform)) {
      if (!state.mobileUnlocked) {
        if (releaseLinkEl) releaseLinkEl.href = DESKTOP_RELEASES_URL;
        renderMobileGate(resultEl!);
        return;
      }
      const chData = getMobileChannelData(state.platform);
      const activeRel = chData[state.channel] || chData.beta || chData.stable;
      if (releaseLinkEl && activeRel?.releaseUrl) {
        releaseLinkEl.href = activeRel.releaseUrl;
      }
      renderMobileUnlocked(resultEl!, activeRel);
      return;
    }

    if (state.desktopLoading) {
      resultEl!.innerHTML = `<div class="py-8 text-center text-sm text-muted">${escapeHtml(i18n.loading)}</div>`;
      return;
    }

    if (state.platform === 'docker') {
      const chData = getDesktopChannelData('docker', null);
      const activeRel = chData[state.channel] || chData.beta || chData.stable;
      if (releaseLinkEl) releaseLinkEl.href = activeRel?.releaseUrl || DESKTOP_RELEASES_URL;
      renderDockerResult(resultEl!, activeRel);
      return;
    }

    if (state.desktopApiFailed) {
      if (noticeEl) {
        noticeEl.hidden = false;
        noticeEl.textContent = i18n.apiFallbackNotice;
      }
      if (releaseLinkEl) releaseLinkEl.href = DESKTOP_RELEASES_URL;
      renderDesktopFallback(resultEl!);
      return;
    }

    const chData = getDesktopChannelData(state.platform, state.variant);
    const activeRel = chData[state.channel] || chData.beta || chData.stable;
    if (!activeRel || activeRel.assets.length === 0) {
      if (noticeEl) {
        noticeEl.hidden = false;
        noticeEl.textContent = i18n.noAssetNotice;
      }
      if (releaseLinkEl) releaseLinkEl.href = DESKTOP_RELEASES_URL;
      renderDesktopFallback(resultEl!);
      return;
    }

    if (releaseLinkEl) releaseLinkEl.href = activeRel.releaseUrl || DESKTOP_RELEASES_URL;
    const variantKey = state.variant || 'gui';
    renderBinaryResult(resultEl!, {
      title: i18n.titles[variantKey],
      desc: i18n.descriptions[variantKey],
      release: activeRel,
    });
  }

  async function loadDesktopReleases() {
    state.desktopLoading = true;
    state.desktopApiFailed = false;

    try {
      const cachedRaw = sessionStorage.getItem(DESKTOP_CACHE_KEY);
      if (cachedRaw) {
        const cached = JSON.parse(cachedRaw) as { ts: number; releases: GitHubRelease[] };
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
        headers: { Accept: 'application/vnd.github+json' },
      });
      if (!res.ok) throw new Error(`HTTP ${res.status}`);
      const raw = (await res.json()) as GitHubRelease[];
      if (!Array.isArray(raw)) throw new Error('Invalid response');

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

  async function loadMobileVault() {
    try {
      const res = await fetch(MOBILE_VAULT_URL, { cache: 'no-store' });
      if (!res.ok) throw new Error(`HTTP ${res.status}`);
      const vault = (await res.json()) as VaultFile;
      if (!vault || !vault.vaultId || !vault.ciphertext || !vault.kdf || !vault.cipher) {
        throw new Error('Invalid vault schema');
      }
      state.mobileVault = vault;
      state.mobileVaultError = false;

      try {
        const savedRaw = localStorage.getItem(MOBILE_UNLOCK_STORAGE_KEY);
        if (savedRaw) {
          const saved = JSON.parse(savedRaw) as { vaultId?: string; payload?: MobilePayload };
          if (saved && saved.vaultId === vault.vaultId && saved.payload && saved.payload.channels) {
            state.mobileUnlocked = true;
            state.mobilePayload = saved.payload;
            refreshMobileLiveReleases();
          } else {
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

  platformSelect.addEventListener('change', () => {
    state.platform = platformSelect.value as Platform;
    const variants = getAvailableVariants(state.platform);
    if (variants.length > 0 && (!state.variant || !variants.includes(state.variant))) {
      state.variant = state.platform === 'windows' ? 'gui' : 'server';
    } else if (variants.length === 0) {
      state.variant = null;
    }
    syncChannelSelection(true);
    renderDownloadArea();
  });

  variantSelect?.addEventListener('change', () => {
    state.variant = variantSelect.value as Variant;
    syncChannelSelection(true);
    renderDownloadArea();
  });

  channelSelect?.addEventListener('change', () => {
    state.channel = channelSelect.value as Channel;
    renderDownloadArea();
  });

  renderDownloadArea();
  loadDesktopReleases();
  loadMobileVault();
}
