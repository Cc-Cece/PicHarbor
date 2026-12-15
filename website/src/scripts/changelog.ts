import type { ChangelogI18n } from '~/i18n/translations';

const REPOS = [
  { key: 'desktop', repo: 'Cc-Cece/PicHarbor' },
  { key: 'mobile', repo: 'Cc-Cece/PicHarbor-Mobile' },
] as const;

type PlatformKey = (typeof REPOS)[number]['key'];
type FilterKey = 'all' | PlatformKey;

const PER_PAGE = 30;
const PAGE_SIZE = 10;
const MAX_HIGHLIGHTS = 6;
const CACHE_TTL_MS = 10 * 60 * 1000;

interface GitHubRelease {
  tag_name: string;
  draft: boolean;
  prerelease: boolean;
  published_at: string;
  html_url: string;
  body?: string;
}

interface ChangelogEntry {
  platform: PlatformKey;
  tag: string;
  prerelease: boolean;
  publishedAt: string;
  url: string;
  highlights: string[];
}

function stripMarkdown(text: string): string {
  return text
    .replace(/!\[([^\]]*)\]\([^)]*\)/g, '')
    .replace(/\[([^\]]+)\]\([^)]*\)/g, '$1')
    .replace(/\*\*([^*]+)\*\*/g, '$1')
    .replace(/\*([^*]+)\*/g, '$1')
    .replace(/`([^`]+)`/g, '$1')
    .replace(/\s+/g, ' ')
    .trim();
}

export function parseHighlights(body: string, headings: string[]): string[] {
  if (!body) return [];
  const lines = body.split(/\r?\n/);
  const headingPattern = /^#{1,3}\s+(.+?)\s*#*\s*$/;

  for (const heading of headings) {
    const start = lines.findIndex((line) => {
      const match = line.match(headingPattern);
      return match !== null && match[1].trim().toLowerCase() === heading.toLowerCase();
    });
    if (start < 0) continue;
    const bullets: string[] = [];
    for (let i = start + 1; i < lines.length; i++) {
      if (headingPattern.test(lines[i])) break;
      const bullet = lines[i].match(/^\s*[-*]\s+(.*)$/);
      if (bullet) {
        const text = stripMarkdown(bullet[1]);
        if (text) bullets.push(text);
      }
    }
    if (bullets.length > 0) return bullets.slice(0, MAX_HIGHLIGHTS);
  }

  const allBullets = lines
    .map((line) => line.match(/^\s*[-*]\s+(.*)$/)?.[1])
    .filter((text): text is string => Boolean(text))
    .map(stripMarkdown)
    .filter(Boolean);
  if (allBullets.length > 0) return allBullets.slice(0, MAX_HIGHLIGHTS);

  return lines
    .map((line) => line.trim())
    .filter((line) => line && !line.startsWith('#') && !line.startsWith('!'))
    .map(stripMarkdown)
    .filter(Boolean)
    .slice(0, 3);
}

async function fetchReleasesPage(platform: PlatformKey, page: number): Promise<GitHubRelease[]> {
  const cacheKey = `picharbor-changelog-${platform}-${page}`;
  try {
    const cachedRaw = sessionStorage.getItem(cacheKey);
    if (cachedRaw) {
      const cached = JSON.parse(cachedRaw) as { ts: number; releases: GitHubRelease[] };
      if (cached && Array.isArray(cached.releases) && Date.now() - cached.ts < CACHE_TTL_MS) {
        return cached.releases;
      }
    }
  } catch {
    // Ignore cache errors and fetch fresh data.
  }

  const repo = REPOS.find((item) => item.key === platform)?.repo;
  const res = await fetch(`https://api.github.com/repos/${repo}/releases?per_page=${PER_PAGE}&page=${page}`, {
    headers: { Accept: 'application/vnd.github+json' },
  });
  if (!res.ok) throw new Error(`GitHub API ${res.status}`);
  const data = (await res.json()) as GitHubRelease[];
  const published = Array.isArray(data) ? data.filter((rel) => !rel.draft) : [];
  try {
    sessionStorage.setItem(cacheKey, JSON.stringify({ ts: Date.now(), releases: published }));
  } catch {
    // Cache is best-effort only.
  }
  return published;
}

export function initChangelog(root: HTMLElement, i18n: ChangelogI18n): void {
  const openBtn = root.querySelector<HTMLButtonElement>('[data-changelog-open]');
  const dialog = root.querySelector<HTMLDialogElement>('[data-changelog-dialog]');
  const listEl = root.querySelector<HTMLElement>('[data-changelog-list]');
  const statusEl = root.querySelector<HTMLElement>('[data-changelog-status]');
  const loadMoreBtn = root.querySelector<HTMLButtonElement>('[data-changelog-load-more]');
  const filterBtns = Array.from(root.querySelectorAll<HTMLButtonElement>('[data-changelog-filter]'));
  if (!openBtn || !dialog || !listEl || !statusEl || !loadMoreBtn) return;

  const entries: Record<PlatformKey, ChangelogEntry[]> = { desktop: [], mobile: [] };
  const nextPage: Record<PlatformKey, number> = { desktop: 1, mobile: 1 };
  const hasMore: Record<PlatformKey, boolean> = { desktop: true, mobile: true };
  let filter: FilterKey = 'all';
  let stableOnly = false;
  let visibleCount = PAGE_SIZE;
  let started = false;
  let loading = false;

  const formatDate = (iso: string): string => {
    const date = new Date(iso);
    if (Number.isNaN(date.getTime())) return iso.slice(0, 10);
    return new Intl.DateTimeFormat(i18n.dateLocale, { year: 'numeric', month: 'short', day: 'numeric' }).format(date);
  };

  const filteredEntries = (): ChangelogEntry[] => {
    const merged = filter === 'all' ? [...entries.desktop, ...entries.mobile] : [...entries[filter]];
    return merged
      .filter((entry) => !stableOnly || !entry.prerelease)
      .sort((a, b) => {
      const dayA = a.publishedAt.slice(0, 10);
      const dayB = b.publishedAt.slice(0, 10);
      if (dayA !== dayB) return dayB.localeCompare(dayA);
      const byTag = b.tag.localeCompare(a.tag, undefined, { numeric: true });
      if (byTag !== 0) return byTag;
      return b.publishedAt.localeCompare(a.publishedAt);
    });
  };

  const canLoadMore = (): boolean => {
    if (filteredEntries().length > visibleCount) return true;
    return filter === 'all' ? hasMore.desktop || hasMore.mobile : hasMore[filter];
  };

  const render = (): void => {
    const visible = filteredEntries().slice(0, visibleCount);
    listEl.replaceChildren();
    for (const entry of visible) {
      const item = document.createElement('article');
      item.className = 'border-b border-slate-200/70 dark:border-slate-800/80 py-4 last:border-b-0';

      const head = document.createElement('div');
      head.className = 'flex flex-wrap items-center gap-2';

      const tag = document.createElement('span');
      tag.className = 'text-base font-bold text-heading';
      tag.textContent = entry.tag;
      head.append(tag);

      const platformBadge = document.createElement('span');
      platformBadge.className =
        'rounded-full bg-blue-100 dark:bg-blue-950 px-2 py-0.5 text-xs font-semibold text-blue-700 dark:text-blue-300';
      platformBadge.textContent = entry.platform === 'desktop' ? i18n.desktopBadge : i18n.mobileBadge;
      head.append(platformBadge);

      const channelBadge = document.createElement('span');
      channelBadge.className = entry.prerelease
        ? 'rounded-full bg-amber-100 dark:bg-amber-950 px-2 py-0.5 text-xs font-semibold text-amber-800 dark:text-amber-200'
        : 'rounded-full bg-emerald-100 dark:bg-emerald-950 px-2 py-0.5 text-xs font-semibold text-emerald-800 dark:text-emerald-200';
      channelBadge.textContent = entry.prerelease ? i18n.betaBadge : i18n.stableBadge;
      head.append(channelBadge);

      const date = document.createElement('span');
      date.className = 'ml-auto text-xs text-muted';
      date.textContent = formatDate(entry.publishedAt);
      head.append(date);
      item.append(head);

      if (entry.highlights.length > 0) {
        const list = document.createElement('ol');
        list.className = 'mt-2 list-decimal space-y-1 pl-5 text-left text-sm text-muted';
        for (const highlight of entry.highlights) {
          const li = document.createElement('li');
          li.textContent = highlight;
          list.append(li);
        }
        item.append(list);
      }

      const linkRow = document.createElement('div');
      linkRow.className = 'mt-2 flex justify-end';
      const link = document.createElement('a');
      link.className = 'text-sm font-semibold text-blue-600 dark:text-blue-400 hover:underline';
      link.href = entry.url;
      link.target = '_blank';
      link.rel = 'noopener noreferrer';
      link.textContent = `${i18n.fullNotes} →`;
      linkRow.append(link);
      item.append(linkRow);

      listEl.append(item);
    }

    if (visible.length === 0 && !loading) {
      statusEl.textContent = i18n.empty;
      statusEl.hidden = false;
    } else if (!loading) {
      statusEl.hidden = true;
    }
    loadMoreBtn.hidden = !canLoadMore();
    loadMoreBtn.disabled = loading;
  };

  const loadNextPages = async (): Promise<void> => {
    if (loading) return;
    loading = true;
    statusEl.textContent = i18n.loading;
    statusEl.hidden = false;
    render();
    try {
      const targets: PlatformKey[] = filter === 'all' ? ['desktop', 'mobile'] : [filter];
      await Promise.all(
        targets
          .filter((platform) => hasMore[platform])
          .map(async (platform) => {
            const releases = await fetchReleasesPage(platform, nextPage[platform]);
            hasMore[platform] = releases.length >= PER_PAGE;
            nextPage[platform] += 1;
            for (const rel of releases) {
              entries[platform].push({
                platform,
                tag: rel.tag_name,
                prerelease: rel.prerelease,
                publishedAt: rel.published_at,
                url: rel.html_url,
                highlights: parseHighlights(rel.body ?? '', i18n.highlightsHeadings),
              });
            }
          }),
      );
      loading = false;
      render();
    } catch (err) {
      console.error('Failed to load changelog:', err);
      loading = false;
      statusEl.textContent = i18n.loadError;
      statusEl.hidden = false;
      loadMoreBtn.hidden = true;
    }
  };

  openBtn.addEventListener('click', () => {
    if (typeof dialog.showModal === 'function') dialog.showModal();
    else dialog.setAttribute('open', '');
    if (!started) {
      started = true;
      void loadNextPages();
    }
  });

  root.querySelector('[data-changelog-close]')?.addEventListener('click', () => dialog.close());
  dialog.addEventListener('click', (event) => {
    if (event.target === dialog) dialog.close();
  });

  for (const btn of filterBtns) {
    btn.addEventListener('click', () => {
      const next = btn.dataset.changelogFilter as FilterKey | undefined;
      if (!next || next === filter) return;
      filter = next;
      visibleCount = PAGE_SIZE;
      for (const other of filterBtns) {
        const active = other === btn;
        other.setAttribute('aria-pressed', String(active));
        other.classList.toggle('changelog-filter-active', active);
      }
      render();
      if (filteredEntries().length < PAGE_SIZE && canLoadMore()) void loadNextPages();
    });
  }

  root.querySelector<HTMLInputElement>('[data-changelog-stable-only]')?.addEventListener('change', (event) => {
    stableOnly = (event.target as HTMLInputElement).checked;
    visibleCount = PAGE_SIZE;
    render();
    if (filteredEntries().length < PAGE_SIZE && canLoadMore()) void loadNextPages();
  });

  loadMoreBtn.addEventListener('click', () => {
    visibleCount += PAGE_SIZE;
    render();
    if (filteredEntries().length <= visibleCount && canLoadMore()) void loadNextPages();
  });
}
