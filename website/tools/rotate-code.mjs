#!/usr/bin/env node
/**
 * PicHarbor Mobile Download Vault — Access Code Rotation Script
 *
 * Encrypts mobile release metadata (Android APK & iOS IPA download URLs,
 * versions, checksums, and setup guides) into `website/mobile-vault.json`
 * using PBKDF2-SHA256 (>=200,000 iterations) + AES-256-GCM (WebCrypto-compatible).
 *
 * Usage:
 *   node website/tools/rotate-code.mjs --code <6-CHAR-CODE>
 *   PICHARBOR_ACCESS_CODE=<6-CHAR-CODE> node website/tools/rotate-code.mjs
 *   node website/tools/rotate-code.mjs --generate
 *
 * Optional flags:
 *   --out <path>        Output file path (default: website/mobile-vault.json)
 *   --input <path>      Use a local JSON payload instead of fetching GitHub API
 *   --repo <owner/name> Override GitHub mobile repository (default: Cc-Cece/PicHarbor-Mobile)
 *   --iterations <n>    PBKDF2 iterations, must be >= 200000 (default: 210000)
 *   --allow-custom      Allow access codes outside the default 6-char unambiguous alphabet
 *   --help              Show this help message
 *
 * Environment variables:
 *   PICHARBOR_ACCESS_CODE  New access code (used when --code is not supplied)
 *   GITHUB_TOKEN/GH_TOKEN  Optional GitHub token to avoid anonymous API rate limits
 */

import crypto from "node:crypto";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);

// Unambiguous uppercase alphanumeric charset (excludes 0, O, 1, I, L)
const SAFE_ALPHABET = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";
const CODE_LENGTH = 6;
const MIN_ITERATIONS = 200000;
const DEFAULT_ITERATIONS = 210000;
const DEFAULT_REPO = "Cc-Cece/PicHarbor-Mobile";
const DEFAULT_OUT = path.resolve(__dirname, "..", "public", "mobile-vault.json");

function printHelp() {
  console.log(`PicHarbor Mobile Access Code Rotation Script

Usage:
  node website/tools/rotate-code.mjs --code <6-CHAR-CODE>
  PICHARBOR_ACCESS_CODE=<CODE> node website/tools/rotate-code.mjs
  node website/tools/rotate-code.mjs --generate

Options:
  --code <CODE>       Set new access code (6 chars from ${SAFE_ALPHABET})
  --generate          Generate a random 6-char unambiguous access code and print it
  --out <path>        Output vault JSON path (default: ${DEFAULT_OUT})
  --input <path>      Read plaintext payload JSON from file instead of GitHub API
  --repo <owner/repo> Mobile GitHub repository (default: ${DEFAULT_REPO})
  --iterations <num>  PBKDF2-SHA256 iterations (>= ${MIN_ITERATIONS}, default: ${DEFAULT_ITERATIONS})
  --allow-custom      Skip strict 6-char alphabet check
  --help, -h          Show help
`);
}

function parseArgs(argv) {
  const opts = {
    code: null,
    generate: false,
    out: DEFAULT_OUT,
    input: null,
    repo: DEFAULT_REPO,
    iterations: DEFAULT_ITERATIONS,
    allowCustom: false,
    help: false
  };

  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    if (arg === "--help" || arg === "-h") {
      opts.help = true;
    } else if (arg === "--generate") {
      opts.generate = true;
    } else if (arg === "--allow-custom") {
      opts.allowCustom = true;
    } else if (arg === "--code" && argv[i + 1]) {
      opts.code = argv[++i];
    } else if (arg === "--out" && argv[i + 1]) {
      opts.out = path.resolve(argv[++i]);
    } else if (arg === "--input" && argv[i + 1]) {
      opts.input = path.resolve(argv[++i]);
    } else if (arg === "--repo" && argv[i + 1]) {
      opts.repo = argv[++i];
    } else if (arg === "--iterations" && argv[i + 1]) {
      opts.iterations = Number.parseInt(argv[++i], 10);
    } else if (!arg.startsWith("-") && !opts.code) {
      opts.code = arg;
    } else {
      throw new Error(`Unknown or incomplete argument: ${arg}`);
    }
  }
  return opts;
}

function generateAccessCode() {
  let code = "";
  while (code.length < CODE_LENGTH) {
    const buf = crypto.randomBytes(16);
    for (const byte of buf) {
      // Rejection sampling to avoid modulo bias
      const limit = Math.floor(256 / SAFE_ALPHABET.length) * SAFE_ALPHABET.length;
      if (byte < limit) {
        code += SAFE_ALPHABET[byte % SAFE_ALPHABET.length];
        if (code.length === CODE_LENGTH) break;
      }
    }
  }
  return code;
}

function normalizeAndValidateCode(rawCode, allowCustom) {
  const code = String(rawCode || "").trim().toUpperCase();
  if (!code) {
    throw new Error("Access code is required. Pass --code <CODE>, set PICHARBOR_ACCESS_CODE, or use --generate.");
  }
  if (!allowCustom) {
    if (code.length !== CODE_LENGTH) {
      throw new Error(`Access code must be exactly ${CODE_LENGTH} characters (got ${code.length}). Use --allow-custom to override.`);
    }
    for (const ch of code) {
      if (!SAFE_ALPHABET.includes(ch)) {
        throw new Error(`Invalid character "${ch}" in access code. Allowed unambiguous charset: ${SAFE_ALPHABET}`);
      }
    }
  }
  return code;
}

function findChecksumUrl(assets, assetName, releaseHtmlUrl) {
  const exact = assets.find((a) => a.name.toLowerCase() === `${assetName.toLowerCase()}.sha256`);
  if (exact) return exact.browser_download_url;
  const sums = assets.find((a) => /^SHA256SUMS\.txt$/i.test(a.name));
  if (sums) return sums.browser_download_url;
  return releaseHtmlUrl;
}

function extractMobileRelease(rel) {
  const assets = Array.isArray(rel.assets) ? rel.assets : [];
  const androidAssets = assets
    .filter((a) => /^PicHarbor-Android-.*\.apk$/i.test(a.name))
    .map((a, idx) => ({
      name: a.name,
      arch: /arm64/i.test(a.name) ? "arm64" : /armeabi/i.test(a.name) ? "armv7" : "universal",
      archLabel: /arm64/i.test(a.name) ? "Android ARM64 (APK)" : "Android (APK)",
      size: a.size,
      url: a.browser_download_url,
      sha256Url: findChecksumUrl(assets, a.name, rel.html_url),
      primary: idx === 0
    }));

  const iosAssets = assets
    .filter((a) => /^PicHarbor-iOS-.*\.ipa$/i.test(a.name))
    .map((a, idx) => ({
      name: a.name,
      arch: "unsigned-ipa",
      archLabel: "iOS (Unsigned IPA)",
      size: a.size,
      url: a.browser_download_url,
      sha256Url: findChecksumUrl(assets, a.name, rel.html_url),
      primary: idx === 0
    }));

  return {
    tag: rel.tag_name,
    prerelease: Boolean(rel.prerelease),
    publishedAt: rel.published_at,
    releaseUrl: rel.html_url,
    android: androidAssets,
    ios: iosAssets
  };
}

async function fetchMobilePayload(repo) {
  const apiUrl = `https://api.github.com/repos/${repo}/releases?per_page=15`;
  const headers = {
    "Accept": "application/vnd.github+json",
    "User-Agent": "PicHarbor-Vault-Rotator"
  };
  const token = process.env.GITHUB_TOKEN || process.env.GH_TOKEN;
  if (token) {
    headers["Authorization"] = `Bearer ${token}`;
  }

  const res = await fetch(apiUrl, { headers });
  if (!res.ok) {
    const text = await res.text();
    throw new Error(`Failed to fetch ${apiUrl}: HTTP ${res.status} — ${text.slice(0, 200)}`);
  }

  const rawReleases = await res.json();
  if (!Array.isArray(rawReleases)) {
    throw new Error("Unexpected GitHub API response: expected array of releases.");
  }

  const published = rawReleases
    .filter((r) => !r.draft)
    .sort((a, b) => new Date(b.published_at).getTime() - new Date(a.published_at).getTime());

  const latestBeta = published.find((r) => r.prerelease) || null;
  const latestStable = published.find((r) => !r.prerelease) || null;

  const channels = {};
  if (latestBeta) {
    channels.beta = extractMobileRelease(latestBeta);
  }
  if (latestStable) {
    channels.stable = extractMobileRelease(latestStable);
  }

  if (!channels.beta && !channels.stable) {
    throw new Error(`No published releases found in ${repo}.`);
  }

  return {
    version: 1,
    generatedAt: new Date().toISOString(),
    repo,
    releasesApiUrl: `https://api.github.com/repos/${repo}/releases?per_page=10`,
    releasesPageUrl: `https://github.com/${repo}/releases`,
    guides: {
      ios: {
        zh: `https://github.com/${repo}/blob/main/guides/ios-auto-renewal.zh-CN.md`,
        en: `https://github.com/${repo}/blob/main/guides/ios-auto-renewal.md`
      },
      android: {
        zh: `https://github.com/${repo}/blob/main/README.zh-CN.md#%E5%BC%80%E5%A7%8B%E4%BD%BF%E7%94%A8`,
        en: `https://github.com/${repo}/blob/main/README.md#quick-start`
      }
    },
    channels
  };
}

function encryptPayload(payloadObj, accessCode, iterations) {
  if (!Number.isInteger(iterations) || iterations < MIN_ITERATIONS) {
    throw new Error(`PBKDF2 iterations must be an integer >= ${MIN_ITERATIONS}.`);
  }

  const salt = crypto.randomBytes(16);
  const iv = crypto.randomBytes(12);
  const vaultId = crypto.randomBytes(16).toString("hex");
  const key = crypto.pbkdf2Sync(Buffer.from(accessCode, "utf8"), salt, iterations, 32, "sha256");

  const cipher = crypto.createCipheriv("aes-256-gcm", key, iv);
  const plaintext = Buffer.from(JSON.stringify(payloadObj), "utf8");
  const encrypted = Buffer.concat([cipher.update(plaintext), cipher.final()]);
  const authTag = cipher.getAuthTag();
  // WebCrypto AES-GCM expects ciphertext || authTag (16 bytes) concatenated
  const combined = Buffer.concat([encrypted, authTag]);

  return {
    schemaVersion: 1,
    vaultId,
    kdf: {
      name: "PBKDF2",
      hash: "SHA-256",
      iterations,
      salt: salt.toString("base64")
    },
    cipher: {
      name: "AES-GCM",
      iv: iv.toString("base64")
    },
    ciphertext: combined.toString("base64")
  };
}

async function main() {
  const opts = parseArgs(process.argv.slice(2));
  if (opts.help) {
    printHelp();
    process.exit(0);
  }

  let accessCode;
  if (opts.generate) {
    accessCode = generateAccessCode();
  } else {
    const rawCode = opts.code || process.env.PICHARBOR_ACCESS_CODE;
    accessCode = normalizeAndValidateCode(rawCode, opts.allowCustom);
  }

  let payload;
  if (opts.input) {
    payload = JSON.parse(fs.readFileSync(opts.input, "utf8"));
  } else {
    payload = await fetchMobilePayload(opts.repo);
  }

  const vault = encryptPayload(payload, accessCode, opts.iterations);
  fs.mkdirSync(path.dirname(opts.out), { recursive: true });
  fs.writeFileSync(opts.out, JSON.stringify(vault, null, 2) + "\n", "utf8");

  console.log(`Encrypted mobile vault written to: ${opts.out}`);
  console.log(`Vault ID: ${vault.vaultId}`);
  console.log(`PBKDF2-SHA256 iterations: ${vault.kdf.iterations}`);
  const channelSummary = Object.entries(payload.channels || {})
    .map(([ch, rel]) => `${ch}=${rel.tag}`)
    .join(", ");
  console.log(`Channels encrypted: ${channelSummary}`);
  if (opts.generate) {
    console.log(`GENERATED_ACCESS_CODE=${accessCode}`);
  }
}

main().catch((err) => {
  console.error(`Error: ${err.message}`);
  process.exit(1);
});
