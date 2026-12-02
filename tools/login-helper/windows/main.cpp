#define UNICODE
#define _UNICODE
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX

#include <windows.h>
#include <objbase.h>
#include <shellapi.h>
#include <shlwapi.h>

#include <algorithm>
#include <atomic>
#include <cmath>
#include <cwctype>
#include <functional>
#include <string>

#include <WebView2.h>
#include <WebView2EnvironmentOptions.h>

#pragma comment(lib, "user32.lib")
#pragma comment(lib, "gdi32.lib")
#pragma comment(lib, "ole32.lib")
#pragma comment(lib, "shell32.lib")
#pragma comment(lib, "advapi32.lib")
#pragma comment(lib, "shlwapi.lib")

namespace {

constexpr wchar_t kWindowClassName[] = L"PicHarborLoginHelperWindow";
constexpr wchar_t kWindowTitle[] = L"PicHarbor - Google Sign-in";
constexpr wchar_t kEmbeddedSetupUrl[] = L"https://accounts.google.com/EmbeddedSetup";
constexpr wchar_t kBackupFileName[] = L"picharbor-token.txt";
constexpr UINT_PTR kPollTimerId = 1;

enum class ExitStatus : int {
    Success = 0,
    Cancelled = 2,
    WebView2Error = 3,
    BlockedByGoogle = 4,
};

// Minimal COM smart pointer to avoid ATL/WRL dependencies.
template <typename T>
class ComPtr {
public:
    ComPtr() = default;
    ~ComPtr() { Reset(); }

    ComPtr(const ComPtr& other) : ptr_(other.ptr_) {
        if (ptr_) ptr_->AddRef();
    }
    ComPtr& operator=(const ComPtr& other) {
        if (this != &other) {
            Reset();
            ptr_ = other.ptr_;
            if (ptr_) ptr_->AddRef();
        }
        return *this;
    }
    ComPtr(ComPtr&& other) noexcept : ptr_(other.ptr_) { other.ptr_ = nullptr; }
    ComPtr& operator=(ComPtr&& other) noexcept {
        if (this != &other) {
            Reset();
            ptr_ = other.ptr_;
            other.ptr_ = nullptr;
        }
        return *this;
    }

    void Reset() {
        if (ptr_) {
            ptr_->Release();
            ptr_ = nullptr;
        }
    }

    T* Get() const { return ptr_; }
    T* operator->() const { return ptr_; }
    T** Put() {
        Reset();
        return &ptr_;
    }
    explicit operator bool() const { return ptr_ != nullptr; }

    template <typename U>
    HRESULT As(ComPtr<U>& out) const {
        if (!ptr_) return E_POINTER;
        return ptr_->QueryInterface(__uuidof(U), reinterpret_cast<void**>(out.Put()));
    }

private:
    T* ptr_ = nullptr;
};

// Generic COM callback adapter for WebView2 event/completion handlers.
template <typename TInterface, typename... TArgs>
class ComCallback final : public TInterface {
public:
    using Func = std::function<HRESULT(TArgs...)>;

    explicit ComCallback(Func fn) : fn_(std::move(fn)) {}

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == __uuidof(TInterface)) {
            *ppv = static_cast<TInterface*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }

    ULONG STDMETHODCALLTYPE AddRef() override {
        return static_cast<ULONG>(++refCount_);
    }

    ULONG STDMETHODCALLTYPE Release() override {
        ULONG count = static_cast<ULONG>(--refCount_);
        if (count == 0) {
            delete this;
        }
        return count;
    }

    HRESULT STDMETHODCALLTYPE Invoke(TArgs... args) override {
        return fn_(args...);
    }

private:
    std::atomic<long> refCount_{1};
    Func fn_;
};

template <typename TInterface, typename... TArgs, typename Fn>
ComPtr<TInterface> MakeCallback(Fn&& fn) {
    ComPtr<TInterface> ptr;
    *ptr.Put() = new ComCallback<TInterface, TArgs...>(std::forward<Fn>(fn));
    return ptr;
}

std::string WideToUtf8(const std::wstring& w) {
    if (w.empty()) return {};
    int needed = WideCharToMultiByte(CP_UTF8, 0, w.data(), static_cast<int>(w.size()), nullptr, 0, nullptr, nullptr);
    if (needed <= 0) return {};
    std::string out(static_cast<size_t>(needed), '\0');
    WideCharToMultiByte(CP_UTF8, 0, w.data(), static_cast<int>(w.size()), out.data(), needed, nullptr, nullptr);
    return out;
}

bool CopyTextToClipboardWithRetry(HWND ownerHwnd, const std::wstring& text) {
    size_t bytes = (text.size() + 1) * sizeof(wchar_t);
    for (int attempt = 0; attempt < 10; ++attempt) {
        if (OpenClipboard(ownerHwnd)) {
            bool ok = false;
            if (EmptyClipboard()) {
                HGLOBAL hMem = GlobalAlloc(GMEM_MOVEABLE, bytes);
                if (hMem) {
                    void* ptr = GlobalLock(hMem);
                    if (ptr) {
                        memcpy(ptr, text.c_str(), bytes);
                        GlobalUnlock(hMem);
                        if (SetClipboardData(CF_UNICODETEXT, hMem)) {
                            ok = true;
                        } else {
                            GlobalFree(hMem);
                        }
                    } else {
                        GlobalFree(hMem);
                    }
                }
            }
            CloseClipboard();
            if (ok) return true;
        }
        Sleep(30);
    }
    return false;
}

std::wstring GetExeDirectory() {
    std::wstring buf(MAX_PATH, L'\0');
    for (;;) {
        DWORD len = GetModuleFileNameW(nullptr, buf.data(), static_cast<DWORD>(buf.size()));
        if (len == 0) return {};
        if (len < buf.size() - 1) {
            buf.resize(len);
            break;
        }
        buf.resize(buf.size() * 2);
    }
    size_t slash = buf.find_last_of(L"\\/");
    return (slash == std::wstring::npos) ? L"." : buf.substr(0, slash);
}

bool WriteTokenBackupFile(const std::wstring& token, std::wstring& outPath) {
    std::wstring exeDir = GetExeDirectory();
    if (exeDir.empty()) return false;

    outPath = exeDir + L"\\" + kBackupFileName;
    HANDLE hFile = CreateFileW(
        outPath.c_str(),
        GENERIC_WRITE,
        0,
        nullptr,
        CREATE_ALWAYS,
        FILE_ATTRIBUTE_NORMAL,
        nullptr);
    if (hFile == INVALID_HANDLE_VALUE) {
        return false;
    }

    std::string utf8 = WideToUtf8(token);
    DWORD written = 0;
    BOOL ok = WriteFile(hFile, utf8.data(), static_cast<DWORD>(utf8.size()), &written, nullptr);
    CloseHandle(hFile);
    return ok && written == utf8.size();
}

std::wstring HtmlEscape(const std::wstring& s) {
    std::wstring out;
    out.reserve(s.size() + 16);
    for (wchar_t ch : s) {
        switch (ch) {
            case L'&': out += L"&amp;"; break;
            case L'<': out += L"&lt;"; break;
            case L'>': out += L"&gt;"; break;
            case L'"': out += L"&quot;"; break;
            case L'\'': out += L"&#39;"; break;
            default: out.push_back(ch); break;
        }
    }
    return out;
}

std::wstring BuildResultPageHtml(const std::wstring& token) {
    std::wstring escToken = HtmlEscape(token);

    std::wstring html = LR"HTML(<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>PicHarbor - 登录成功</title>
<style>
  :root { color-scheme: light dark; }
  * { box-sizing: border-box; }
  body {
    margin: 0;
    min-height: 100vh;
    display: flex;
    align-items: center;
    justify-content: center;
    padding: 24px;
    font-family: "Segoe UI", "Microsoft YaHei UI", system-ui, sans-serif;
    background: #f4f6f9;
    color: #1e293b;
  }
  .card {
    width: 100%;
    max-width: 560px;
    background: #ffffff;
    border: 1px solid #e2e8f0;
    border-radius: 14px;
    padding: 28px;
    box-shadow: 0 8px 28px rgba(15, 23, 42, 0.08);
  }
  h1 {
    margin: 0 0 8px;
    font-size: 20px;
    font-weight: 600;
    color: #0f172a;
  }
  .lead {
    margin: 0 0 18px;
    font-size: 14px;
    line-height: 1.6;
    color: #475569;
  }
  label {
    display: block;
    font-size: 13px;
    font-weight: 600;
    margin-bottom: 6px;
    color: #334155;
  }
  textarea {
    width: 100%;
    height: 112px;
    padding: 10px 12px;
    font-family: Consolas, "Cascadia Mono", monospace;
    font-size: 13px;
    line-height: 1.5;
    color: #0f172a;
    background: #f8fafc;
    border: 1px solid #cbd5e1;
    border-radius: 8px;
    resize: none;
    word-break: break-all;
  }
  textarea:focus {
    outline: 2px solid #2563eb;
    outline-offset: 1px;
  }
  .actions {
    display: flex;
    align-items: center;
    gap: 10px;
    margin-top: 14px;
    flex-wrap: wrap;
  }
  button {
    appearance: none;
    border: 1px solid transparent;
    border-radius: 8px;
    padding: 9px 18px;
    font-size: 14px;
    font-weight: 500;
    cursor: pointer;
    font-family: inherit;
  }
  .btn-primary {
    background: #2563eb;
    color: #ffffff;
  }
  .btn-primary:hover { background: #1d4ed8; }
  .btn-secondary {
    background: #ffffff;
    color: #1e293b;
    border-color: #cbd5e1;
  }
  .btn-secondary:hover { background: #f1f5f9; }
  .feedback {
    font-size: 13px;
    min-height: 20px;
    margin-left: 4px;
  }
  .feedback.ok { color: #15803d; font-weight: 500; }
  .feedback.err { color: #b91c1c; font-weight: 500; }
  .save-status {
    margin-top: 10px;
    font-size: 13px;
    line-height: 1.55;
    min-height: 20px;
    word-break: break-all;
  }
  .save-status:empty { display: none; }
  .save-status.ok { color: #15803d; }
  .save-status.err { color: #b91c1c; }
  .notice {
    margin-top: 18px;
    padding: 12px 14px;
    background: #f8fafc;
    border: 1px solid #e2e8f0;
    border-radius: 8px;
    font-size: 13px;
    line-height: 1.65;
    color: #475569;
  }
  .notice p { margin: 0 0 6px; }
  .notice p:last-child { margin-bottom: 0; }
  code {
    font-family: Consolas, "Cascadia Mono", monospace;
    font-size: 12px;
    background: #e2e8f0;
    padding: 1px 5px;
    border-radius: 4px;
    word-break: break-all;
    color: #0f172a;
  }
  @media (prefers-color-scheme: dark) {
    body { background: #0f172a; color: #e2e8f0; }
    .card { background: #1e293b; border-color: #334155; box-shadow: 0 8px 28px rgba(0, 0, 0, 0.35); }
    h1 { color: #f8fafc; }
    .lead, .notice { color: #cbd5e1; }
    label { color: #e2e8f0; }
    textarea { background: #0f172a; color: #f8fafc; border-color: #475569; }
    .btn-secondary { background: #334155; color: #f8fafc; border-color: #475569; }
    .btn-secondary:hover { background: #475569; }
    .notice { background: #0f172a; border-color: #334155; }
    code { background: #334155; color: #f8fafc; }
    .feedback.ok, .save-status.ok { color: #4ade80; }
    .feedback.err, .save-status.err { color: #f87171; }
  }
</style>
</head>
<body>
  <div class="card">
    <h1>Google 登录成功</h1>
    <p class="lead">请复制下方 oauth_token 并粘贴回 PicHarbor 服务器的 Google 同步设置页。</p>
    <label for="tokenBox">oauth_token</label>
    <textarea id="tokenBox" readonly spellcheck="false">)HTML";

    html += escToken;
    html += LR"HTML(</textarea>
    <div class="actions">
      <button type="button" id="copyBtn" class="btn-primary">复制令牌</button>
      <button type="button" id="saveBtn" class="btn-secondary">保存到文件</button>
      <span id="feedback" class="feedback" role="status" aria-live="polite"></span>
    </div>
    <div id="saveStatus" class="save-status" role="status" aria-live="polite"></div>
    <div class="notice">
      <p>此令牌为一次性凭证且有时效限制，请尽快粘贴到 PicHarbor 服务器的 Google 同步页完成绑定。</p>
      <p>默认不会将令牌写入磁盘；如需本地备份，可点击上方「保存到文件」保存至工具同目录的 <code>picharbor-token.txt</code>。使用完毕后请点击窗口右上角关闭按钮退出。</p>
    </div>
  </div>
<script>
  const tokenBox = document.getElementById('tokenBox');
  const copyBtn = document.getElementById('copyBtn');
  const saveBtn = document.getElementById('saveBtn');
  const feedback = document.getElementById('feedback');
  const saveStatus = document.getElementById('saveStatus');

  tokenBox.addEventListener('click', () => tokenBox.select());

  copyBtn.addEventListener('click', () => {
    feedback.className = 'feedback';
    feedback.textContent = '正在复制...';
    if (window.chrome && window.chrome.webview) {
      window.chrome.webview.postMessage('copy');
    } else {
      feedback.className = 'feedback err';
      feedback.textContent = '复制失败，请手动全选文本框并按 Ctrl+C 复制';
    }
  });

  saveBtn.addEventListener('click', () => {
    saveStatus.className = 'save-status';
    saveStatus.textContent = '正在保存...';
    if (window.chrome && window.chrome.webview) {
      window.chrome.webview.postMessage('save');
    } else {
      saveStatus.className = 'save-status err';
      saveStatus.textContent = '保存失败：当前环境不支持文件保存，请手动复制上方令牌。';
    }
  });

  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener('message', (event) => {
      const data = typeof event.data === 'string' ? event.data : '';
      if (data === 'copy:ok') {
        feedback.className = 'feedback ok';
        feedback.textContent = '已复制到剪贴板';
      } else if (data === 'copy:fail') {
        feedback.className = 'feedback err';
        feedback.textContent = '复制失败，请手动全选文本框并按 Ctrl+C 复制';
        tokenBox.focus();
        tokenBox.select();
      } else if (data.startsWith('save:ok:')) {
        const savedPath = data.slice('save:ok:'.length);
        saveStatus.className = 'save-status ok';
        saveStatus.textContent = '已保存到：' + savedPath;
      } else if (data.startsWith('save:fail:')) {
        const failedPath = data.slice('save:fail:'.length);
        saveStatus.className = 'save-status err';
        saveStatus.textContent = failedPath
          ? ('保存失败，无法写入：' + failedPath)
          : '保存失败，请检查当前目录写入权限或直接复制上方令牌。';
      }
    });
  }
</script>
</body>
</html>)HTML";

    return html;
}

std::wstring ToLowerAscii(const std::wstring& s) {
    std::wstring out = s;
    for (wchar_t& ch : out) {
        if (ch >= L'A' && ch <= L'Z') {
            ch = static_cast<wchar_t>(ch - L'A' + L'a');
        }
    }
    return out;
}

std::wstring TrimWhitespace(const std::wstring& s) {
    size_t start = 0;
    while (start < s.size() && std::iswspace(s[start])) ++start;
    size_t end = s.size();
    while (end > start && std::iswspace(s[end - 1])) --end;
    return s.substr(start, end - start);
}

// Strip "WebView2/<version>" (and any preceding spaces) from User-Agent so Google does not reject the embedded browser.
std::wstring StripWebView2FromUserAgent(const std::wstring& ua) {
    std::wstring out = ua;
    const std::wstring token = L"WebView2/";
    for (;;) {
        size_t pos = out.find(token);
        if (pos == std::wstring::npos) break;
        size_t eraseStart = pos;
        while (eraseStart > 0 && std::iswspace(out[eraseStart - 1])) {
            --eraseStart;
        }
        size_t eraseEnd = pos + token.size();
        while (eraseEnd < out.size() && !std::iswspace(out[eraseEnd])) {
            ++eraseEnd;
        }
        out.erase(eraseStart, eraseEnd - eraseStart);
    }
    return TrimWhitespace(out);
}

int HexDigit(wchar_t ch) {
    if (ch >= L'0' && ch <= L'9') return ch - L'0';
    if (ch >= L'a' && ch <= L'f') return 10 + (ch - L'a');
    if (ch >= L'A' && ch <= L'F') return 10 + (ch - L'A');
    return -1;
}

std::wstring UrlDecode(const std::wstring& encoded) {
    std::string bytes;
    bytes.reserve(encoded.size());
    for (size_t i = 0; i < encoded.size(); ++i) {
        wchar_t ch = encoded[i];
        if (ch == L'%' && i + 2 < encoded.size()) {
            int hi = HexDigit(encoded[i + 1]);
            int lo = HexDigit(encoded[i + 2]);
            if (hi >= 0 && lo >= 0) {
                bytes.push_back(static_cast<char>((hi << 4) | lo));
                i += 2;
                continue;
            }
        }
        if (ch == L'+') {
            bytes.push_back(' ');
        } else if (ch < 0x80) {
            bytes.push_back(static_cast<char>(ch));
        } else {
            std::string u8 = WideToUtf8(std::wstring(1, ch));
            bytes.append(u8);
        }
    }
    int wlen = MultiByteToWideChar(CP_UTF8, 0, bytes.data(), static_cast<int>(bytes.size()), nullptr, 0);
    if (wlen <= 0) return encoded;
    std::wstring out(static_cast<size_t>(wlen), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, bytes.data(), static_cast<int>(bytes.size()), out.data(), wlen);
    return out;
}

bool IsGoogleBlockedUrl(const std::wstring& uri) {
    std::wstring lower = ToLowerAscii(uri);
    return lower.find(L"deniedsigninrejected") != std::wstring::npos
        || lower.find(L"/signin/rejected") != std::wstring::npos;
}

std::wstring ExtractTokenFromUri(const std::wstring& uri) {
    std::wstring lower = ToLowerAscii(uri);
    const std::wstring needle = L"oauth_token=";
    size_t pos = 0;
    while ((pos = lower.find(needle, pos)) != std::wstring::npos) {
        if (pos > 0) {
            wchar_t prev = lower[pos - 1];
            if (prev == L'?' || prev == L'&' || prev == L'#') {
                size_t valStart = pos + needle.size();
                size_t valEnd = uri.find_first_of(L"&#", valStart);
                std::wstring raw = (valEnd == std::wstring::npos)
                    ? uri.substr(valStart)
                    : uri.substr(valStart, valEnd - valStart);
                std::wstring decoded = TrimWhitespace(UrlDecode(raw));
                if (!decoded.empty()) {
                    return decoded;
                }
            }
        }
        pos += needle.size();
    }
    return {};
}

std::wstring CreateTempUserDataDir() {
    wchar_t tempBase[MAX_PATH] = {};
    DWORD len = GetTempPathW(MAX_PATH, tempBase);
    if (len == 0 || len >= MAX_PATH) {
        return {};
    }
    std::wstring dir = std::wstring(tempBase)
        + L"PicHarbor-LoginHelper-"
        + std::to_wstring(GetCurrentProcessId())
        + L"-"
        + std::to_wstring(GetTickCount64());
    CreateDirectoryW(dir.c_str(), nullptr);
    return dir;
}

void DeleteDirectoryRecursive(const std::wstring& dir) {
    if (dir.empty()) return;

    std::wstring pattern = dir + L"\\*";
    WIN32_FIND_DATAW fd = {};
    HANDLE hFind = FindFirstFileW(pattern.c_str(), &fd);
    if (hFind != INVALID_HANDLE_VALUE) {
        do {
            if (wcscmp(fd.cFileName, L".") == 0 || wcscmp(fd.cFileName, L"..") == 0) {
                continue;
            }
            std::wstring child = dir + L"\\" + fd.cFileName;
            if (fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) {
                if (!(fd.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT)) {
                    DeleteDirectoryRecursive(child);
                } else {
                    RemoveDirectoryW(child.c_str());
                }
            } else {
                SetFileAttributesW(child.c_str(), FILE_ATTRIBUTE_NORMAL);
                DeleteFileW(child.c_str());
            }
        } while (FindNextFileW(hFind, &fd));
        FindClose(hFind);
    }

    SetFileAttributesW(dir.c_str(), FILE_ATTRIBUTE_NORMAL);
    RemoveDirectoryW(dir.c_str());
}

void CleanupTempDirWithRetries(const std::wstring& dir) {
    if (dir.empty()) return;
    for (int attempt = 0; attempt < 8; ++attempt) {
        DeleteDirectoryRecursive(dir);
        if (GetFileAttributesW(dir.c_str()) == INVALID_FILE_ATTRIBUTES) {
            return;
        }
        Sleep(150);
    }
}

struct AppState {
    HWND hwnd = nullptr;
    std::wstring userDataDir;
    std::wstring proxyArg;
    int minWidth = 560;
    int minHeight = 660;

    ComPtr<ICoreWebView2Environment> environment;
    ComPtr<ICoreWebView2Controller> controller;
    ComPtr<ICoreWebView2> webView;
    ComPtr<ICoreWebView2CookieManager> cookieManager;

    bool isCompleted = false;
    bool isCheckingCookies = false;
    bool isClosing = false;
    ExitStatus exitStatus = ExitStatus::Cancelled;
    std::wstring extractedToken;

    void ResizeWebView() {
        if (!controller || !hwnd) return;
        RECT rc = {};
        GetClientRect(hwnd, &rc);
        controller->put_Bounds(rc);
    }

    void CloseWebView() {
        if (hwnd) {
            KillTimer(hwnd, kPollTimerId);
        }
        cookieManager.Reset();
        webView.Reset();
        if (controller) {
            controller->Close();
            controller.Reset();
        }
        environment.Reset();
    }

    void CompleteWithToken(const std::wstring& token) {
        if (isCompleted) return;
        isCompleted = true;
        if (hwnd) {
            KillTimer(hwnd, kPollTimerId);
        }

        extractedToken = TrimWhitespace(token);
        exitStatus = ExitStatus::Success;

        if (webView) {
            std::wstring html = BuildResultPageHtml(extractedToken);
            webView->NavigateToString(html.c_str());
        } else if (hwnd) {
            DestroyWindow(hwnd);
        }
    }

    void FailAndClose(ExitStatus status, const std::wstring& message) {
        if (isCompleted) return;
        isCompleted = true;
        exitStatus = status;
        CloseWebView();
        MessageBoxW(hwnd, message.c_str(), kWindowTitle, MB_OK | MB_ICONWARNING);
        if (hwnd) {
            DestroyWindow(hwnd);
        }
    }

    void CheckCookiesAndComplete(bool queryAllFallback = true) {
        if (isCompleted || isCheckingCookies || !cookieManager) return;
        isCheckingCookies = true;

        auto handler = MakeCallback<ICoreWebView2GetCookiesCompletedHandler, HRESULT, ICoreWebView2CookieList*>(
            [this, queryAllFallback](HRESULT hr, ICoreWebView2CookieList* list) -> HRESULT {
                if (isCompleted) {
                    isCheckingCookies = false;
                    return S_OK;
                }
                if (SUCCEEDED(hr) && list) {
                    UINT count = 0;
                    if (SUCCEEDED(list->get_Count(&count))) {
                        for (UINT i = 0; i < count; ++i) {
                            ComPtr<ICoreWebView2Cookie> cookie;
                            if (FAILED(list->GetValueAtIndex(i, cookie.Put())) || !cookie) continue;

                            LPWSTR rawName = nullptr;
                            LPWSTR rawValue = nullptr;
                            cookie->get_Name(&rawName);
                            cookie->get_Value(&rawValue);
                            std::wstring name = rawName ? rawName : L"";
                            std::wstring value = rawValue ? rawValue : L"";
                            if (rawName) CoTaskMemFree(rawName);
                            if (rawValue) CoTaskMemFree(rawValue);

                            if (_wcsicmp(name.c_str(), L"oauth_token") == 0) {
                                std::wstring trimmed = TrimWhitespace(value);
                                if (!trimmed.empty()) {
                                    isCheckingCookies = false;
                                    CompleteWithToken(trimmed);
                                    return S_OK;
                                }
                            }
                        }
                    }
                }

                isCheckingCookies = false;
                if (queryAllFallback && !isCompleted && cookieManager) {
                    QueryAllCookiesFallback();
                }
                return S_OK;
            });

        if (FAILED(cookieManager->GetCookies(L"https://accounts.google.com", handler.Get()))) {
            isCheckingCookies = false;
        }
    }

    void QueryAllCookiesFallback() {
        if (isCompleted || isCheckingCookies || !cookieManager) return;
        isCheckingCookies = true;

        auto handler = MakeCallback<ICoreWebView2GetCookiesCompletedHandler, HRESULT, ICoreWebView2CookieList*>(
            [this](HRESULT hr, ICoreWebView2CookieList* list) -> HRESULT {
                isCheckingCookies = false;
                if (isCompleted || FAILED(hr) || !list) return S_OK;

                UINT count = 0;
                if (SUCCEEDED(list->get_Count(&count))) {
                    for (UINT i = 0; i < count; ++i) {
                        ComPtr<ICoreWebView2Cookie> cookie;
                        if (FAILED(list->GetValueAtIndex(i, cookie.Put())) || !cookie) continue;

                        LPWSTR rawName = nullptr;
                        LPWSTR rawValue = nullptr;
                        cookie->get_Name(&rawName);
                        cookie->get_Value(&rawValue);
                        std::wstring name = rawName ? rawName : L"";
                        std::wstring value = rawValue ? rawValue : L"";
                        if (rawName) CoTaskMemFree(rawName);
                        if (rawValue) CoTaskMemFree(rawValue);

                        if (_wcsicmp(name.c_str(), L"oauth_token") == 0) {
                            std::wstring trimmed = TrimWhitespace(value);
                            if (!trimmed.empty()) {
                                CompleteWithToken(trimmed);
                                return S_OK;
                            }
                        }
                    }
                }
                return S_OK;
            });

        if (FAILED(cookieManager->GetCookies(L"", handler.Get()))) {
            isCheckingCookies = false;
        }
    }

    void StartWebView2() {
        Microsoft::WRL::ComPtr<CoreWebView2EnvironmentOptions> options;
        if (!proxyArg.empty()) {
            options = Microsoft::WRL::Make<CoreWebView2EnvironmentOptions>();
            if (options) {
                options->put_AdditionalBrowserArguments(proxyArg.c_str());
            }
        }

        auto envHandler = MakeCallback<ICoreWebView2CreateCoreWebView2EnvironmentCompletedHandler, HRESULT, ICoreWebView2Environment*>(
            [this](HRESULT hr, ICoreWebView2Environment* env) -> HRESULT {
                if (isClosing) return S_OK;
                if (FAILED(hr) || !env) {
                    FailAndClose(
                        ExitStatus::WebView2Error,
                        L"未检测到 Microsoft Edge WebView2 运行时。\n"
                        L"请先安装 Microsoft Edge WebView2 Evergreen 运行时后重试。");
                    return S_OK;
                }

                environment.Reset();
                env->AddRef();
                *environment.Put() = env;

                auto ctrlHandler = MakeCallback<ICoreWebView2CreateCoreWebView2ControllerCompletedHandler, HRESULT, ICoreWebView2Controller*>(
                    [this](HRESULT ctrlHr, ICoreWebView2Controller* ctrl) -> HRESULT {
                        if (isClosing) return S_OK;
                        if (FAILED(ctrlHr) || !ctrl) {
                            FailAndClose(
                                ExitStatus::WebView2Error,
                                L"无法初始化内置 WebView2 登录窗口。");
                            return S_OK;
                        }

                        controller.Reset();
                        ctrl->AddRef();
                        *controller.Put() = ctrl;

                        if (FAILED(controller->get_CoreWebView2(webView.Put())) || !webView) {
                            FailAndClose(
                                ExitStatus::WebView2Error,
                                L"无法获取 WebView2 核心实例。");
                            return S_OK;
                        }

                        ComPtr<ICoreWebView2_2> webView2;
                        if (SUCCEEDED(webView.As(webView2)) && webView2) {
                            webView2->get_CookieManager(cookieManager.Put());
                        }

                        // Configure settings: enable WebMessage bridge and strip "WebView2/..." from User-Agent.
                        ComPtr<ICoreWebView2Settings> settings;
                        if (SUCCEEDED(webView->get_Settings(settings.Put())) && settings) {
                            settings->put_IsWebMessageEnabled(TRUE);
                            ComPtr<ICoreWebView2Settings2> settings2;
                            if (SUCCEEDED(settings.As(settings2)) && settings2) {
                                LPWSTR rawUa = nullptr;
                                if (SUCCEEDED(settings2->get_UserAgent(&rawUa)) && rawUa) {
                                    std::wstring cleaned = StripWebView2FromUserAgent(rawUa);
                                    CoTaskMemFree(rawUa);
                                    if (!cleaned.empty()) {
                                        settings2->put_UserAgent(cleaned.c_str());
                                    }
                                }
                            }
                        }

                        ResizeWebView();
                        controller->put_IsVisible(TRUE);

                        EventRegistrationToken tok = {};

                        // Result page bridge: handle manual copy and optional save-to-file clicks.
                        auto webMsgHandler = MakeCallback<ICoreWebView2WebMessageReceivedEventHandler, ICoreWebView2*, ICoreWebView2WebMessageReceivedEventArgs*>(
                            [this](ICoreWebView2*, ICoreWebView2WebMessageReceivedEventArgs* args) -> HRESULT {
                                if (!isCompleted || !args) return S_OK;
                                LPWSTR rawMsg = nullptr;
                                if (SUCCEEDED(args->TryGetWebMessageAsString(&rawMsg)) && rawMsg) {
                                    std::wstring msg(rawMsg);
                                    CoTaskMemFree(rawMsg);
                                    if (msg == L"copy") {
                                        bool copied = CopyTextToClipboardWithRetry(hwnd, extractedToken);
                                        if (webView) {
                                            webView->PostWebMessageAsString(copied ? L"copy:ok" : L"copy:fail");
                                        }
                                    } else if (msg == L"save") {
                                        std::wstring savedPath;
                                        bool saved = WriteTokenBackupFile(extractedToken, savedPath);
                                        if (webView) {
                                            std::wstring reply = saved
                                                ? (L"save:ok:" + savedPath)
                                                : (L"save:fail:" + savedPath);
                                            webView->PostWebMessageAsString(reply.c_str());
                                        }
                                    }
                                }
                                return S_OK;
                            });
                        webView->add_WebMessageReceived(webMsgHandler.Get(), &tok);

                        // NavigationStarting: catch oauth_token in URL or Google rejection page.
                        auto navStartingHandler = MakeCallback<ICoreWebView2NavigationStartingEventHandler, ICoreWebView2*, ICoreWebView2NavigationStartingEventArgs*>(
                            [this](ICoreWebView2*, ICoreWebView2NavigationStartingEventArgs* args) -> HRESULT {
                                if (isCompleted || !args) return S_OK;
                                LPWSTR rawUri = nullptr;
                                if (SUCCEEDED(args->get_Uri(&rawUri)) && rawUri) {
                                    std::wstring uri(rawUri);
                                    CoTaskMemFree(rawUri);
                                    if (IsGoogleBlockedUrl(uri)) {
                                        FailAndClose(ExitStatus::BlockedByGoogle, L"Google 拒绝了当前内置窗口的登录请求。");
                                        return S_OK;
                                    }
                                    std::wstring token = ExtractTokenFromUri(uri);
                                    if (!token.empty()) {
                                        args->put_Cancel(TRUE);
                                        CompleteWithToken(token);
                                        return S_OK;
                                    }
                                }
                                return S_OK;
                            });
                        webView->add_NavigationStarting(navStartingHandler.Get(), &tok);

                        // WebResourceResponseReceived: react immediately to Set-Cookie containing oauth_token.
                        if (webView2) {
                            auto respHandler = MakeCallback<ICoreWebView2WebResourceResponseReceivedEventHandler, ICoreWebView2*, ICoreWebView2WebResourceResponseReceivedEventArgs*>(
                                [this](ICoreWebView2*, ICoreWebView2WebResourceResponseReceivedEventArgs* args) -> HRESULT {
                                    if (isCompleted || !args) return S_OK;
                                    ComPtr<ICoreWebView2WebResourceResponseView> resp;
                                    if (FAILED(args->get_Response(resp.Put())) || !resp) return S_OK;
                                    ComPtr<ICoreWebView2HttpResponseHeaders> headers;
                                    if (FAILED(resp->get_Headers(headers.Put())) || !headers) return S_OK;

                                    BOOL hasSetCookie = FALSE;
                                    if (SUCCEEDED(headers->Contains(L"Set-Cookie", &hasSetCookie)) && hasSetCookie) {
                                        LPWSTR val = nullptr;
                                        if (SUCCEEDED(headers->GetHeader(L"Set-Cookie", &val)) && val) {
                                            std::wstring lower = ToLowerAscii(val);
                                            CoTaskMemFree(val);
                                            if (lower.find(L"oauth_token") != std::wstring::npos) {
                                                CheckCookiesAndComplete();
                                            }
                                        }
                                    }
                                    return S_OK;
                                });
                            webView2->add_WebResourceResponseReceived(respHandler.Get(), &tok);
                        }

                        // NavigationCompleted & SourceChanged: check URL and cookies.
                        auto navCompletedHandler = MakeCallback<ICoreWebView2NavigationCompletedEventHandler, ICoreWebView2*, ICoreWebView2NavigationCompletedEventArgs*>(
                            [this](ICoreWebView2*, ICoreWebView2NavigationCompletedEventArgs*) -> HRESULT {
                                if (!isCompleted) {
                                    CheckCookiesAndComplete();
                                }
                                return S_OK;
                            });
                        webView->add_NavigationCompleted(navCompletedHandler.Get(), &tok);

                        auto sourceChangedHandler = MakeCallback<ICoreWebView2SourceChangedEventHandler, ICoreWebView2*, ICoreWebView2SourceChangedEventArgs*>(
                            [this](ICoreWebView2* sender, ICoreWebView2SourceChangedEventArgs*) -> HRESULT {
                                if (isCompleted || !sender) return S_OK;
                                LPWSTR rawUri = nullptr;
                                if (SUCCEEDED(sender->get_Source(&rawUri)) && rawUri) {
                                    std::wstring uri(rawUri);
                                    CoTaskMemFree(rawUri);
                                    if (IsGoogleBlockedUrl(uri)) {
                                        FailAndClose(ExitStatus::BlockedByGoogle, L"Google 拒绝了当前内置窗口的登录请求。");
                                        return S_OK;
                                    }
                                    std::wstring token = ExtractTokenFromUri(uri);
                                    if (!token.empty()) {
                                        CompleteWithToken(token);
                                        return S_OK;
                                    }
                                }
                                CheckCookiesAndComplete();
                                return S_OK;
                            });
                        webView->add_SourceChanged(sourceChangedHandler.Get(), &tok);

                        SetTimer(hwnd, kPollTimerId, 1000, nullptr);
                        webView->Navigate(kEmbeddedSetupUrl);
                        return S_OK;
                    });

                HRESULT hrCtrl = environment->CreateCoreWebView2Controller(hwnd, ctrlHandler.Get());
                if (FAILED(hrCtrl)) {
                    FailAndClose(
                        ExitStatus::WebView2Error,
                        L"无法创建 WebView2 控制器。");
                }
                return S_OK;
            });

        HRESULT hrEnv = CreateCoreWebView2EnvironmentWithOptions(
            nullptr,
            userDataDir.c_str(),
            options.Get(),
            envHandler.Get());
        if (FAILED(hrEnv)) {
            FailAndClose(
                ExitStatus::WebView2Error,
                L"未检测到 Microsoft Edge WebView2 运行时。\n"
                L"请先安装 Microsoft Edge WebView2 Evergreen 运行时后重试。");
        }
    }
};

LRESULT CALLBACK WindowProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam) {
    auto* state = reinterpret_cast<AppState*>(GetWindowLongPtrW(hwnd, GWLP_USERDATA));
    switch (msg) {
        case WM_NCCREATE: {
            auto* cs = reinterpret_cast<CREATESTRUCTW*>(lParam);
            SetWindowLongPtrW(hwnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(cs->lpCreateParams));
            return TRUE;
        }
        case WM_GETMINMAXINFO: {
            if (state) {
                auto* mmi = reinterpret_cast<MINMAXINFO*>(lParam);
                mmi->ptMinTrackSize.x = state->minWidth;
                mmi->ptMinTrackSize.y = state->minHeight;
            }
            return 0;
        }
        case WM_SIZE: {
            if (state) {
                state->ResizeWebView();
            }
            return 0;
        }
        case WM_TIMER: {
            if (state && wParam == kPollTimerId) {
                state->CheckCookiesAndComplete();
            }
            return 0;
        }
        case WM_CLOSE: {
            if (state) {
                state->isClosing = true;
                state->CloseWebView();
            }
            DestroyWindow(hwnd);
            return 0;
        }
        case WM_DESTROY: {
            PostQuitMessage(0);
            return 0;
        }
        default:
            return DefWindowProcW(hwnd, msg, wParam, lParam);
    }
}

void ComputeProportionalWindowRect(RECT& outRect, int& outMinWidth, int& outMinHeight) {
    POINT cursor = {};
    GetCursorPos(&cursor);
    HMONITOR mon = MonitorFromPoint(cursor, MONITOR_DEFAULTTONEAREST);

    MONITORINFO mi = {};
    mi.cbSize = sizeof(mi);
    RECT workArea = {0, 0, 1280, 900};
    if (mon && GetMonitorInfoW(mon, &mi)) {
        workArea = mi.rcWork;
    }

    HDC hdc = GetDC(nullptr);
    int dpi = hdc ? GetDeviceCaps(hdc, LOGPIXELSX) : 96;
    if (hdc) ReleaseDC(nullptr, hdc);
    float dpiScale = std::max(1.0f, static_cast<float>(dpi) / 96.0f);

    int workW = workArea.right - workArea.left;
    int workH = workArea.bottom - workArea.top;
    int margin = static_cast<int>(std::lround(32.0f * dpiScale));

    int maxWorkW = std::max(400, workW - margin);
    int maxWorkH = std::max(480, workH - margin);

    int minW = std::min(static_cast<int>(std::lround(560.0f * dpiScale)), maxWorkW);
    int maxW = std::min(static_cast<int>(std::lround(1100.0f * dpiScale)), maxWorkW);
    int minH = std::min(static_cast<int>(std::lround(660.0f * dpiScale)), maxWorkH);
    int maxH = std::min(static_cast<int>(std::lround(1050.0f * dpiScale)), maxWorkH);

    int targetW = static_cast<int>(std::lround(workW * 0.48));
    int targetH = static_cast<int>(std::lround(workH * 0.84));

    int width = std::clamp(targetW, minW, std::max(minW, maxW));
    int height = std::clamp(targetH, minH, std::max(minH, maxH));

    outMinWidth = std::min(minW, width);
    outMinHeight = std::min(minH, height);

    int left = workArea.left + std::max(0, (workW - width) / 2);
    int top = workArea.top + std::max(0, (workH - height) / 2);
    outRect = {left, top, left + width, top + height};
}

std::wstring ParseProxyArg() {
    int argc = 0;
    LPWSTR* argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    if (!argv) return {};

    std::wstring proxy;
    for (int i = 1; i + 1 < argc; ++i) {
        if (_wcsicmp(argv[i], L"--proxy") == 0 && argv[i + 1][0] != L'\0') {
            proxy = argv[i + 1];
            break;
        }
    }
    LocalFree(argv);

    if (proxy.empty()) return {};
    return L"--proxy-server=" + proxy;
}

}  // namespace

int WINAPI wWinMain(HINSTANCE hInstance, HINSTANCE, PWSTR, int) {
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);

    if (FAILED(CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED))) {
        MessageBoxW(nullptr, L"无法初始化 COM 环境。", kWindowTitle, MB_OK | MB_ICONERROR);
        return static_cast<int>(ExitStatus::WebView2Error);
    }

    AppState state;
    state.userDataDir = CreateTempUserDataDir();
    state.proxyArg = ParseProxyArg();

    WNDCLASSEXW wc = {};
    wc.cbSize = sizeof(wc);
    wc.lpfnWndProc = WindowProc;
    wc.hInstance = hInstance;
    wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    wc.hbrBackground = reinterpret_cast<HBRUSH>(COLOR_WINDOW + 1);
    wc.lpszClassName = kWindowClassName;
    if (!RegisterClassExW(&wc)) {
        CoUninitialize();
        CleanupTempDirWithRetries(state.userDataDir);
        return static_cast<int>(ExitStatus::WebView2Error);
    }

    RECT rect = {};
    ComputeProportionalWindowRect(rect, state.minWidth, state.minHeight);

    state.hwnd = CreateWindowExW(
        0,
        kWindowClassName,
        kWindowTitle,
        WS_OVERLAPPEDWINDOW,
        rect.left,
        rect.top,
        rect.right - rect.left,
        rect.bottom - rect.top,
        nullptr,
        nullptr,
        hInstance,
        &state);

    if (!state.hwnd) {
        CoUninitialize();
        CleanupTempDirWithRetries(state.userDataDir);
        return static_cast<int>(ExitStatus::WebView2Error);
    }

    ShowWindow(state.hwnd, SW_SHOWNORMAL);
    UpdateWindow(state.hwnd);

    state.StartWebView2();

    MSG msg = {};
    while (GetMessageW(&msg, nullptr, 0, 0) > 0) {
        TranslateMessage(&msg);
        DispatchMessageW(&msg);
    }

    state.CloseWebView();
    CoUninitialize();
    CleanupTempDirWithRetries(state.userDataDir);

    return static_cast<int>(state.exitStatus);
}
