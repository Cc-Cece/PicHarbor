import Cocoa
import Network
import WebKit

private let embeddedSetupUrl = URL(string: "https://accounts.google.com/EmbeddedSetup")!
private let windowTitle = "PicHarbor - Google Sign-in"
private let backupFileName = "picharbor-token.txt"
private let desktopSafariUserAgent =
    "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.6 Safari/605.1.15"

private func parseProxyArg() -> String? {
    let args = CommandLine.arguments
    guard args.count >= 3 else { return nil }
    for i in 1..<(args.count - 1) {
        if args[i].caseInsensitiveCompare("--proxy") == .orderedSame {
            let val = args[i + 1].trimmingCharacters(in: .whitespacesAndNewlines)
            if !val.isEmpty {
                return val
            }
        }
    }
    return nil
}

private func isGoogleBlockedUrl(_ urlString: String) -> Bool {
    let lower = urlString.lowercased()
    return lower.contains("deniedsigninrejected") || lower.contains("/signin/rejected")
}

private func extractTokenFromUrl(_ urlString: String) -> String? {
    let lower = urlString.lowercased()
    let needle = "oauth_token="
    var searchStart = lower.startIndex
    while let range = lower.range(of: needle, range: searchStart..<lower.endIndex) {
        if range.lowerBound > lower.startIndex {
            let prev = lower[lower.index(before: range.lowerBound)]
            if prev == "?" || prev == "&" || prev == "#" {
                let valStart = range.upperBound
                let rest = urlString[valStart...]
                let valEnd = rest.firstIndex(where: { $0 == "&" || $0 == "#" }) ?? rest.endIndex
                let raw = String(rest[..<valEnd])
                let decoded = (raw.removingPercentEncoding ?? raw)
                    .trimmingCharacters(in: .whitespacesAndNewlines)
                if !decoded.isEmpty {
                    return decoded
                }
            }
        }
        searchStart = range.upperBound
    }
    return nil
}

private func htmlEscape(_ s: String) -> String {
    var out = ""
    out.reserveCapacity(s.count + 16)
    for ch in s {
        switch ch {
        case "&": out += "&amp;"
        case "<": out += "&lt;"
        case ">": out += "&gt;"
        case "\"": out += "&quot;"
        case "'": out += "&#39;"
        default: out.append(ch)
        }
    }
    return out
}

private func jsStringLiteral(_ s: String) -> String {
    var out = "\""
    for ch in s {
        switch ch {
        case "\\": out += "\\\\"
        case "\"": out += "\\\""
        case "\n": out += "\\n"
        case "\r": out += "\\r"
        case "\u{2028}": out += "\\u2028"
        case "\u{2029}": out += "\\u2029"
        default: out.append(ch)
        }
    }
    out += "\""
    return out
}

private func buildResultPageHtml(token: String) -> String {
    let escToken = htmlEscape(token)
    return """
    <!doctype html>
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
        font-family: -apple-system, BlinkMacSystemFont, "PingFang SC", "Helvetica Neue", sans-serif;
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
        font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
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
        font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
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
        <textarea id="tokenBox" readonly spellcheck="false">\(escToken)</textarea>
        <div class="actions">
          <button type="button" id="copyBtn" class="btn-primary">复制令牌</button>
          <button type="button" id="saveBtn" class="btn-secondary">保存到文件</button>
          <span id="feedback" class="feedback" role="status" aria-live="polite"></span>
        </div>
        <div id="saveStatus" class="save-status" role="status" aria-live="polite"></div>
        <div class="notice">
          <p>此令牌为一次性凭证且有时效限制，请尽快粘贴到 PicHarbor 服务器的 Google 同步页完成绑定。</p>
          <p>默认不会将令牌写入磁盘；如需本地备份，可点击上方「保存到文件」保存为 <code>picharbor-token.txt</code>（优先保存在应用同目录，不可写时回退至用户主目录）。使用完毕后请点击窗口关闭按钮退出。</p>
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
        if (window.webkit && window.webkit.messageHandlers && window.webkit.messageHandlers.picharbor) {
          window.webkit.messageHandlers.picharbor.postMessage('copy');
        } else {
          feedback.className = 'feedback err';
          feedback.textContent = '复制失败，请手动全选文本框并按 ⌘C 复制';
        }
      });

      saveBtn.addEventListener('click', () => {
        saveStatus.className = 'save-status';
        saveStatus.textContent = '正在保存...';
        if (window.webkit && window.webkit.messageHandlers && window.webkit.messageHandlers.picharbor) {
          window.webkit.messageHandlers.picharbor.postMessage('save');
        } else {
          saveStatus.className = 'save-status err';
          saveStatus.textContent = '保存失败：当前环境不支持文件保存，请手动复制上方令牌。';
        }
      });

      window.__picharborOnResult = function(data) {
        if (typeof data !== 'string') return;
        if (data === 'copy:ok') {
          feedback.className = 'feedback ok';
          feedback.textContent = '已复制到剪贴板';
        } else if (data === 'copy:fail') {
          feedback.className = 'feedback err';
          feedback.textContent = '复制失败，请手动全选文本框并按 ⌘C 复制';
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
            : '保存失败，请检查目录写入权限或直接复制上方令牌。';
        }
      };
    </script>
    </body>
    </html>
    """
}

private func writeTokenToFile(_ token: String) -> (Bool, String) {
    let fm = FileManager.default
    let bundleUrl = Bundle.main.bundleURL
    let preferredDir: URL
    if bundleUrl.pathExtension.lowercased() == "app" {
        preferredDir = bundleUrl.deletingLastPathComponent()
    } else if let exeUrl = Bundle.main.executableURL {
        preferredDir = exeUrl.deletingLastPathComponent()
    } else {
        preferredDir = fm.homeDirectoryForCurrentUser
    }

    let candidates = [
        preferredDir.appendingPathComponent(backupFileName),
        fm.homeDirectoryForCurrentUser.appendingPathComponent(backupFileName),
    ]

    guard let data = token.data(using: .utf8) else {
        return (false, candidates[0].path)
    }

    var lastPath = candidates[0].path
    for url in candidates {
        lastPath = url.path
        do {
            try data.write(to: url, options: .atomic)
            try? fm.setAttributes([.posixPermissions: 0o600], ofItemAtPath: url.path)
            return (true, url.path)
        } catch {
            continue
        }
    }
    return (false, lastPath)
}

private func computeProportionalWindowFrame() -> (NSRect, NSSize) {
    let mouse = NSEvent.mouseLocation
    let activeScreen = NSScreen.screens.first(where: { NSMouseInRect(mouse, $0.frame, false) })
        ?? NSScreen.main
        ?? NSScreen.screens.first
    let work = activeScreen?.visibleFrame ?? NSRect(x: 0, y: 0, width: 1280, height: 900)

    let margin: CGFloat = 32
    let maxWorkW = max(400, work.width - margin)
    let maxWorkH = max(480, work.height - margin)

    let minW = min(560, maxWorkW)
    let maxW = min(1100, maxWorkW)
    let minH = min(660, maxWorkH)
    let maxH = min(1050, maxWorkH)

    let targetW = round(work.width * 0.48)
    let targetH = round(work.height * 0.84)

    let width = min(max(targetW, minW), max(minW, maxW))
    let height = min(max(targetH, minH), max(minH, maxH))

    let x = work.origin.x + max(0, (work.width - width) / 2)
    let y = work.origin.y + max(0, (work.height - height) / 2)
    return (NSRect(x: x, y: y, width: width, height: height), NSSize(width: min(minW, width), height: min(minH, height)))
}

final class AppDelegate: NSObject, NSApplicationDelegate, NSWindowDelegate, WKNavigationDelegate, WKScriptMessageHandler {
    private var window: NSWindow!
    private var webView: WKWebView!
    private var pollTimer: Timer?
    private var isCompleted = false
    private var isCheckingCookies = false
    private var extractedToken = ""
    private var tempDataDir: URL?

    func applicationDidFinishLaunching(_ notification: Notification) {
        setupMainMenu()

        // Create a dedicated temporary directory (cleaned up on exit) in addition to nonPersistent store.
        let tmp = FileManager.default.temporaryDirectory
            .appendingPathComponent("PicHarbor-LoginHelper-\(ProcessInfo.processInfo.processIdentifier)", isDirectory: true)
        try? FileManager.default.createDirectory(at: tmp, withIntermediateDirectories: true)
        tempDataDir = tmp

        let config = WKWebViewConfiguration()
        let dataStore = WKWebsiteDataStore.nonPersistent()
        configureProxyIfNeeded(on: dataStore)
        config.websiteDataStore = dataStore

        let userContentController = WKUserContentController()
        userContentController.add(self, name: "picharbor")
        config.userContentController = userContentController

        let (frame, minSize) = computeProportionalWindowFrame()
        window = NSWindow(
            contentRect: frame,
            styleMask: [.titled, .closable, .miniaturizable, .resizable],
            backing: .buffered,
            defer: false
        )
        window.title = windowTitle
        window.minSize = minSize
        window.delegate = self

        webView = WKWebView(frame: window.contentView!.bounds, configuration: config)
        webView.autoresizingMask = [.width, .height]
        webView.navigationDelegate = self
        webView.customUserAgent = desktopSafariUserAgent

        window.contentView?.addSubview(webView)
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)

        pollTimer = Timer.scheduledTimer(withTimeInterval: 1.0, repeats: true) { [weak self] _ in
            self?.checkCookiesAndComplete()
        }

        webView.load(URLRequest(url: embeddedSetupUrl))
    }

    func applicationWillTerminate(_ notification: Notification) {
        pollTimer?.invalidate()
        pollTimer = nil
        webView?.configuration.userContentController.removeScriptMessageHandler(forName: "picharbor")
        if let dir = tempDataDir {
            try? FileManager.default.removeItem(at: dir)
        }
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool {
        return true
    }

    func windowWillClose(_ notification: Notification) {
        pollTimer?.invalidate()
        pollTimer = nil
    }

    private func configureProxyIfNeeded(on dataStore: WKWebsiteDataStore) {
        guard let proxyStr = parseProxyArg(),
              let url = URL(string: proxyStr.contains("://") ? proxyStr : "http://\(proxyStr)"),
              let host = url.host,
              let portNum = url.port,
              let port = NWEndpoint.Port(rawValue: UInt16(portNum)) else {
            return
        }
        if #available(macOS 14.0, *) {
            let endpoint = NWEndpoint.hostPort(host: NWEndpoint.Host(host), port: port)
            let scheme = (url.scheme ?? "http").lowercased()
            let proxyConfig: ProxyConfiguration
            if scheme.hasPrefix("socks") {
                proxyConfig = ProxyConfiguration(socksv5Proxy: endpoint)
            } else {
                proxyConfig = ProxyConfiguration(httpCONNECTProxy: endpoint)
            }
            dataStore.proxyConfigurations = [proxyConfig]
        }
    }

    private func setupMainMenu() {
        let mainMenu = NSMenu()

        let appMenuItem = NSMenuItem()
        mainMenu.addItem(appMenuItem)
        let appMenu = NSMenu()
        appMenu.addItem(withTitle: "退出 PicHarbor Login Helper", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
        appMenuItem.submenu = appMenu

        let editMenuItem = NSMenuItem()
        mainMenu.addItem(editMenuItem)
        let editMenu = NSMenu(title: "编辑")
        editMenu.addItem(withTitle: "撤销", action: Selector(("undo:")), keyEquivalent: "z")
        editMenu.addItem(withTitle: "重做", action: Selector(("redo:")), keyEquivalent: "Z")
        editMenu.addItem(NSMenuItem.separator())
        editMenu.addItem(withTitle: "剪切", action: #selector(NSText.cut(_:)), keyEquivalent: "x")
        editMenu.addItem(withTitle: "复制", action: #selector(NSText.copy(_:)), keyEquivalent: "c")
        editMenu.addItem(withTitle: "粘贴", action: #selector(NSText.paste(_:)), keyEquivalent: "v")
        editMenu.addItem(withTitle: "全选", action: #selector(NSText.selectAll(_:)), keyEquivalent: "a")
        editMenuItem.submenu = editMenu

        NSApp.mainMenu = mainMenu
    }

    private func completeWithToken(_ token: String) {
        guard !isCompleted else { return }
        isCompleted = true
        pollTimer?.invalidate()
        pollTimer = nil
        extractedToken = token.trimmingCharacters(in: .whitespacesAndNewlines)

        let html = buildResultPageHtml(token: extractedToken)
        webView.loadHTMLString(html, baseURL: nil)
    }

    private func failAndClose(_ message: String) {
        guard !isCompleted else { return }
        isCompleted = true
        pollTimer?.invalidate()
        pollTimer = nil

        let alert = NSAlert()
        alert.messageText = windowTitle
        alert.informativeText = message
        alert.alertStyle = .warning
        alert.addButton(withTitle: "确定")
        alert.runModal()
        window.close()
    }

    private func checkCookiesAndComplete() {
        guard !isCompleted, !isCheckingCookies, let webView = webView else { return }
        isCheckingCookies = true
        webView.configuration.websiteDataStore.httpCookieStore.getAllCookies { [weak self] cookies in
            DispatchQueue.main.async {
                guard let self = self else { return }
                self.isCheckingCookies = false
                guard !self.isCompleted else { return }
                for cookie in cookies {
                    if cookie.name.caseInsensitiveCompare("oauth_token") == .orderedSame {
                        let value = cookie.value.trimmingCharacters(in: .whitespacesAndNewlines)
                        if !value.isEmpty {
                            self.completeWithToken(value)
                            return
                        }
                    }
                }
            }
        }
    }

    // MARK: - WKNavigationDelegate

    func webView(_ webView: WKWebView, decidePolicyFor navigationAction: WKNavigationAction, decisionHandler: @escaping (WKNavigationActionPolicy) -> Void) {
        if !isCompleted, let urlStr = navigationAction.request.url?.absoluteString {
            if isGoogleBlockedUrl(urlStr) {
                decisionHandler(.cancel)
                failAndClose("Google 拒绝了当前内置窗口的登录请求。")
                return
            }
            if let token = extractTokenFromUrl(urlStr) {
                decisionHandler(.cancel)
                completeWithToken(token)
                return
            }
        }
        decisionHandler(.allow)
    }

    func webView(_ webView: WKWebView, decidePolicyFor navigationResponse: WKNavigationResponse, decisionHandler: @escaping (WKNavigationResponsePolicy) -> Void) {
        if !isCompleted, let httpResp = navigationResponse.response as? HTTPURLResponse {
            for (k, v) in httpResp.allHeaderFields {
                if "\(k)".caseInsensitiveCompare("Set-Cookie") == .orderedSame,
                   "\(v)".lowercased().contains("oauth_token") {
                    checkCookiesAndComplete()
                    break
                }
            }
        }
        decisionHandler(.allow)
    }

    func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) {
        if !isCompleted {
            checkCookiesAndComplete()
        }
    }

    // MARK: - WKScriptMessageHandler

    func userContentController(_ userContentController: WKUserContentController, didReceive message: WKScriptMessage) {
        guard isCompleted, let cmd = message.body as? String else { return }
        if cmd == "copy" {
            let pb = NSPasteboard.general
            pb.clearContents()
            let ok = pb.setString(extractedToken, forType: .string)
            let reply = ok ? "copy:ok" : "copy:fail"
            webView.evaluateJavaScript("window.__picharborOnResult(\(jsStringLiteral(reply)))", completionHandler: nil)
        } else if cmd == "save" {
            let (ok, path) = writeTokenToFile(extractedToken)
            let reply = ok ? "save:ok:\(path)" : "save:fail:\(path)"
            webView.evaluateJavaScript("window.__picharborOnResult(\(jsStringLiteral(reply)))", completionHandler: nil)
        }
    }
}

let app = NSApplication.shared
app.setActivationPolicy(.regular)
let delegate = AppDelegate()
app.delegate = delegate
app.run()
