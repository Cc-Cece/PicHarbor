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

// MARK: - App Window Mode (--app-mode)

private func parseCliOption(_ name: String) -> String? {
    let args = CommandLine.arguments
    guard args.count >= 3 else { return nil }
    for i in 1..<(args.count - 1) {
        if args[i].caseInsensitiveCompare(name) == .orderedSame {
            return args[i + 1]
        }
    }
    return nil
}

private func isAppModeRequested() -> Bool {
    CommandLine.arguments.contains { $0.caseInsensitiveCompare("--app-mode") == .orderedSame }
}

private struct AppWindowState: Codable {
    var x: Double?
    var y: Double?
    var width: Double?
    var height: Double?
    var suppressClosePrompt: Bool = false
}

private struct AppUiStrings {
    let closeTitle: String
    let closeBody: String
    let closeStopServerCheck: String
    let closeStopConfirmTitle: String
    let closeStopConfirmBody: String
    let closeDontAskAgain: String
    let closeConfirmBtn: String
    let cancelBtn: String
    let stoppedTitle: String
    let stoppedBody: String
    let stoppedRestartBtn: String
    let stoppedRestarting: String

    static func resolve(_ rawLang: String?) -> AppUiStrings {
        let lower = (rawLang ?? Locale.preferredLanguages.first ?? "zh-CN").lowercased()
        if lower.hasPrefix("en") {
            return AppUiStrings(
                closeTitle: "Close PicHarbor Window",
                closeBody: "PicHarbor Server will continue running in the background so backups and sync are not interrupted.",
                closeStopServerCheck: "Also stop background server",
                closeStopConfirmTitle: "Confirm Stopping Background Server",
                closeStopConfirmBody: "Stopping the background server will immediately interrupt active backups, sync tasks, and LAN access. Are you sure you want to enable this option?",
                closeDontAskAgain: "Don't ask again (close window only)",
                closeConfirmBtn: "Close Window",
                cancelBtn: "Cancel",
                stoppedTitle: "PicHarbor Server Stopped",
                stoppedBody: "The local PicHarbor background service is not running. Click below to start it again.",
                stoppedRestartBtn: "Restart Server",
                stoppedRestarting: "Starting PicHarbor Server, waiting to reconnect...")
        }
        if lower.contains("hk") || lower.contains("tw") || lower.contains("hant") {
            return AppUiStrings(
                closeTitle: "關閉 PicHarbor 視窗",
                closeBody: "關閉視窗後，PicHarbor 背景服務會繼續執行，備份與同步唔會受影響。",
                closeStopServerCheck: "同時關閉背景服務",
                closeStopConfirmTitle: "確認關閉背景服務",
                closeStopConfirmBody: "關閉背景服務會即時中斷進行中嘅備份、同步及區域網絡存取，確定要勾選「同時關閉背景服務」嗎？",
                closeDontAskAgain: "唔再提示（下次直接關閉視窗）",
                closeConfirmBtn: "關閉視窗",
                cancelBtn: "取消",
                stoppedTitle: "PicHarbor 服務已停止",
                stoppedBody: "本機 PicHarbor 背景服務目前已停止，點按下方按鈕即可重新啟動。",
                stoppedRestartBtn: "重新啟動服務",
                stoppedRestarting: "正在啟動服務，請稍候...")
        }
        return AppUiStrings(
            closeTitle: "关闭 PicHarbor 窗口",
            closeBody: "关闭窗口后，PicHarbor 后台服务将继续运行，备份与同步不受影响。",
            closeStopServerCheck: "同时关闭后台服务",
            closeStopConfirmTitle: "确认关闭后台服务",
            closeStopConfirmBody: "关闭后台服务会立即中断正在进行的备份、同步和局域网访问，确定要勾选「同时关闭后台服务」吗？",
            closeDontAskAgain: "不再提示（下次直接关闭窗口）",
            closeConfirmBtn: "关闭窗口",
            cancelBtn: "取消",
            stoppedTitle: "PicHarbor 服务已停止",
            stoppedBody: "本机 PicHarbor 后台服务当前未运行，点击下方按钮可重新启动。",
            stoppedRestartBtn: "重新启动服务",
            stoppedRestarting: "正在启动服务，请稍候...")
    }
}

final class AppWindowDelegate: NSObject, NSApplicationDelegate, NSWindowDelegate, WKNavigationDelegate, WKUIDelegate, WKScriptMessageHandler {
    private let targetUrl: URL
    private let dataDir: String
    private let stateFilePath: String
    private let serverExe: String?
    private let serverArgs: [String]
    private let strings: AppUiStrings
    private var state: AppWindowState = AppWindowState()
    private var window: NSWindow!
    private var webView: WKWebView!
    private var lockFileDescriptor: Int32 = -1
    private var showingStoppedPage = false
    private var reconnectTimer: Timer?
    private var stopCheckbox: NSButton?
    private var confirmingStop = false

    override init() {
        let rawUrl = parseCliOption("--url") ?? "http://127.0.0.1:5080/"
        self.targetUrl = URL(string: rawUrl) ?? URL(string: "http://127.0.0.1:5080/")!
        let defaultDir = (NSHomeDirectory() as NSString).appendingPathComponent("Library/Application Support/PicHarbor/server")
        self.dataDir = parseCliOption("--data-dir") ?? defaultDir
        self.stateFilePath = (self.dataDir as NSString).appendingPathComponent("app-window-state.json")
        self.serverExe = parseCliOption("--server-exe")
        if let rawArgs = parseCliOption("--server-args"),
           let data = rawArgs.data(using: .utf8),
           let parsed = try? JSONDecoder().decode([String].self, from: data) {
            self.serverArgs = parsed
        } else {
            self.serverArgs = []
        }
        self.strings = AppUiStrings.resolve(parseCliOption("--lang"))
        super.init()
        self.state = loadState()
    }

    private func acquireSingleInstanceLock() -> Bool {
        try? FileManager.default.createDirectory(atPath: dataDir, withIntermediateDirectories: true)
        let lockPath = (dataDir as NSString).appendingPathComponent("app-window.lock")
        let fd = open(lockPath, O_CREAT | O_RDWR, 0o644)
        if fd < 0 { return true }
        if flock(fd, LOCK_EX | LOCK_NB) != 0 {
            close(fd)
            return false
        }
        lockFileDescriptor = fd
        return true
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        if !acquireSingleInstanceLock() {
            if let bid = Bundle.main.bundleIdentifier {
                for running in NSRunningApplication.runningApplications(withBundleIdentifier: bid)
                where running.processIdentifier != ProcessInfo.processInfo.processIdentifier {
                    running.activate(options: [.activateAllWindows, .activateIgnoringOtherApps])
                }
            }
            NSApp.terminate(nil)
            return
        }

        setupMainMenu()

        let config = WKWebViewConfiguration()
        config.websiteDataStore = .default()
        config.userContentController.add(self, name: "picharborApp")

        let frame = initialWindowFrame()
        window = NSWindow(
            contentRect: frame,
            styleMask: [.titled, .closable, .miniaturizable, .resizable],
            backing: .buffered,
            defer: false
        )
        window.title = "PicHarbor"
        window.minSize = NSSize(width: 800, height: 560)
        window.delegate = self

        webView = WKWebView(frame: window.contentView!.bounds, configuration: config)
        webView.autoresizingMask = [.width, .height]
        webView.navigationDelegate = self
        webView.uiDelegate = self
        webView.customUserAgent = "\(desktopSafariUserAgent) PicHarborApp/1.0"

        window.contentView?.addSubview(webView)
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)

        webView.load(URLRequest(url: targetUrl))
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { true }

    private func initialWindowFrame() -> NSRect {
        if let x = state.x, let y = state.y, let w = state.width, let h = state.height, w >= 800, h >= 560 {
            return NSRect(x: x, y: y, width: w, height: h)
        }
        let visible = NSScreen.main?.visibleFrame ?? NSRect(x: 120, y: 120, width: 1200, height: 800)
        let w = min(max(visible.width * 0.80, 960), 1440)
        let h = min(max(visible.height * 0.84, 640), 960)
        let x = visible.origin.x + (visible.width - w) / 2
        let y = visible.origin.y + (visible.height - h) / 2
        return NSRect(x: x, y: y, width: w, height: h)
    }

    private func setupMainMenu() {
        let mainMenu = NSMenu()
        let appItem = NSMenuItem()
        let appMenu = NSMenu()
        appMenu.addItem(withTitle: "Quit PicHarbor", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
        appItem.submenu = appMenu
        mainMenu.addItem(appItem)

        let viewItem = NSMenuItem()
        let viewMenu = NSMenu(title: "View")
        viewMenu.addItem(withTitle: "Reload", action: #selector(reloadPage), keyEquivalent: "r")
        viewMenu.addItem(withTitle: "Zoom In", action: #selector(zoomIn), keyEquivalent: "+")
        viewMenu.addItem(withTitle: "Zoom Out", action: #selector(zoomOut), keyEquivalent: "-")
        viewMenu.addItem(withTitle: "Actual Size", action: #selector(zoomReset), keyEquivalent: "0")
        viewItem.submenu = viewMenu
        mainMenu.addItem(viewItem)
        NSApp.mainMenu = mainMenu
    }

    @objc private func reloadPage() {
        if showingStoppedPage { checkServerRecovery() } else { webView.reload() }
    }
    @objc private func zoomIn() { webView.pageZoom = min(3.0, webView.pageZoom + 0.1) }
    @objc private func zoomOut() { webView.pageZoom = max(0.5, webView.pageZoom - 0.1) }
    @objc private func zoomReset() { webView.pageZoom = 1.0 }

    private func isLocalManagementUrl(_ url: URL) -> Bool {
        if url.scheme == "about" || url.scheme == "data" || url.scheme == "blob" { return true }
        return url.host?.lowercased() == targetUrl.host?.lowercased() && (url.port ?? 80) == (targetUrl.port ?? 80)
    }

    func webView(_ webView: WKWebView, decidePolicyFor navigationAction: WKNavigationAction, decisionHandler: @escaping (WKNavigationActionPolicy) -> Void) {
        if let url = navigationAction.request.url, !isLocalManagementUrl(url) {
            NSWorkspace.shared.open(url)
            decisionHandler(.cancel)
            return
        }
        decisionHandler(.allow)
    }

    func webView(_ webView: WKWebView, createWebViewWith configuration: WKWebViewConfiguration, for navigationAction: WKNavigationAction, windowFeatures: WKWindowFeatures) -> WKWebView? {
        if let url = navigationAction.request.url {
            if isLocalManagementUrl(url) {
                webView.load(URLRequest(url: url))
            } else {
                NSWorkspace.shared.open(url)
            }
        }
        return nil
    }

    func webView(_ webView: WKWebView, decidePolicyFor navigationResponse: WKNavigationResponse, decisionHandler: @escaping (WKNavigationResponsePolicy) -> Void) {
        if !navigationResponse.canShowMIMEType {
            if #available(macOS 11.3, *) {
                decisionHandler(.download)
                return
            }
        }
        decisionHandler(.allow)
    }

    @available(macOS 11.3, *)
    func webView(_ webView: WKWebView, navigationResponse: WKNavigationResponse, didBecome download: WKDownload) {
        download.delegate = self
    }

    @available(macOS 11.3, *)
    func webView(_ webView: WKWebView, navigationAction: WKNavigationAction, didBecome download: WKDownload) {
        download.delegate = self
    }

    func webView(_ webView: WKWebView, didFailProvisionalNavigation navigation: WKNavigation!, withError error: Error) {
        showServerStoppedPage()
    }

    func webView(_ webView: WKWebView, didFail navigation: WKNavigation!, withError error: Error) {
        showServerStoppedPage()
    }

    func userContentController(_ userContentController: WKUserContentController, didReceive message: WKScriptMessage) {
        if let cmd = message.body as? String, cmd == "restart-server" {
            startServerProcess()
            startReconnectTimer()
        }
    }

    private func showServerStoppedPage() {
        showingStoppedPage = true
        startReconnectTimer()
        let html = """
        <!doctype html><html><head><meta charset="utf-8"><title>PicHarbor</title>
        <style>
        body{margin:0;font-family:-apple-system,BlinkMacSystemFont,sans-serif;background:#0f172a;color:#f1f5f9;display:flex;align-items:center;justify-content:center;height:100vh}
        .card{background:#1e293b;border:1px solid #334155;border-radius:12px;padding:32px;max-width:420px;text-align:center}
        h2{margin:0 0 12px;font-size:20px}p{margin:0 0 24px;color:#94a3b8;font-size:14px;line-height:1.6}
        button{background:#2563eb;color:#fff;border:none;border-radius:8px;padding:10px 22px;font-size:14px;font-weight:600;cursor:pointer}
        button:disabled{opacity:.6}
        </style></head><body><div class="card">
        <h2>\(strings.stoppedTitle)</h2>
        <p id="msg">\(strings.stoppedBody)</p>
        <button id="btn">\(strings.stoppedRestartBtn)</button></div>
        <script>
        document.getElementById('btn').onclick=function(){this.disabled=true;document.getElementById('msg').textContent=\(jsStringLiteral(strings.stoppedRestarting));window.webkit.messageHandlers.picharborApp.postMessage('restart-server');};
        </script></body></html>
        """
        webView.loadHTMLString(html, baseURL: nil)
    }

    private func startReconnectTimer() {
        reconnectTimer?.invalidate()
        reconnectTimer = Timer.scheduledTimer(withTimeInterval: 1.5, repeats: true) { [weak self] _ in
            self?.checkServerRecovery()
        }
    }

    private func checkServerRecovery() {
        guard showingStoppedPage else { return }
        var comps = URLComponents(url: targetUrl, resolvingAgainstBaseURL: false)
        comps?.path = "/api/auth/status"
        guard let healthUrl = comps?.url else { return }
        URLSession.shared.dataTask(with: healthUrl) { [weak self] _, resp, _ in
            if let http = resp as? HTTPURLResponse, (200..<500).contains(http.statusCode) {
                DispatchQueue.main.async {
                    guard let self = self else { return }
                    self.showingStoppedPage = false
                    self.reconnectTimer?.invalidate()
                    self.webView.load(URLRequest(url: self.targetUrl))
                }
            }
        }.resume()
    }

    private func startServerProcess() {
        guard let exe = serverExe, !exe.isEmpty else { return }
        let task = Process()
        task.executableURL = URL(fileURLWithPath: exe)
        var args = serverArgs
        if !args.contains("--no-browser") { args.append("--no-browser") }
        task.arguments = args
        try? task.run()
    }

    private func stopServerProcess() {
        guard let exe = serverExe, !exe.isEmpty else { return }
        let task = Process()
        task.executableURL = URL(fileURLWithPath: exe)
        task.arguments = ["--stop", "--data-dir", dataDir]
        try? task.run()
        task.waitUntilExit()
    }

    @objc private func onStopCheckboxToggled(_ sender: NSButton) {
        if confirmingStop || sender.state != .on { return }
        confirmingStop = true
        defer { confirmingStop = false }
        let confirm = NSAlert()
        confirm.alertStyle = .warning
        confirm.messageText = strings.closeStopConfirmTitle
        confirm.informativeText = strings.closeStopConfirmBody
        confirm.addButton(withTitle: strings.closeConfirmBtn)
        confirm.addButton(withTitle: strings.cancelBtn)
        if confirm.runModal() != .alertFirstButtonReturn {
            sender.state = .off
        }
    }

    func windowShouldClose(_ sender: NSWindow) -> Bool {
        saveState()
        if state.suppressClosePrompt { return true }

        let alert = NSAlert()
        alert.alertStyle = .informational
        alert.messageText = strings.closeTitle
        alert.informativeText = strings.closeBody
        alert.addButton(withTitle: strings.closeConfirmBtn)
        alert.addButton(withTitle: strings.cancelBtn)

        let accessory = NSView(frame: NSRect(x: 0, y: 0, width: 340, height: 52))
        let chkStop = NSButton(checkboxWithTitle: strings.closeStopServerCheck, target: self, action: #selector(onStopCheckboxToggled(_:)))
        chkStop.frame = NSRect(x: 0, y: 28, width: 340, height: 20)
        stopCheckbox = chkStop
        let chkDont = NSButton(checkboxWithTitle: strings.closeDontAskAgain, target: nil, action: nil)
        chkDont.frame = NSRect(x: 0, y: 4, width: 340, height: 20)
        accessory.addSubview(chkStop)
        accessory.addSubview(chkDont)
        alert.accessoryView = accessory

        let res = alert.runModal()
        if res != .alertFirstButtonReturn { return false }

        let stopServer = chkStop.state == .on
        if chkDont.state == .on && !stopServer {
            state.suppressClosePrompt = true
            saveState()
        }
        if stopServer {
            stopServerProcess()
        }
        return true
    }

    private func loadState() -> AppWindowState {
        guard let data = FileManager.default.contents(atPath: stateFilePath),
              let decoded = try? JSONDecoder().decode(AppWindowState.self, from: data) else {
            return AppWindowState()
        }
        return decoded
    }

    private func saveState() {
        if let frame = window?.frame {
            state.x = Double(frame.origin.x)
            state.y = Double(frame.origin.y)
            state.width = Double(frame.size.width)
            state.height = Double(frame.size.height)
        }
        try? FileManager.default.createDirectory(atPath: dataDir, withIntermediateDirectories: true)
        if let data = try? JSONEncoder().encode(state) {
            try? data.write(to: URL(fileURLWithPath: stateFilePath))
        }
    }
}

@available(macOS 11.3, *)
extension AppWindowDelegate: WKDownloadDelegate {
    func download(_ download: WKDownload, decideDestinationUsing response: URLResponse, suggestedFilename: String, completionHandler: @escaping (URL?) -> Void) {
        let panel = NSSavePanel()
        panel.nameFieldStringValue = suggestedFilename
        panel.canCreateDirectories = true
        panel.beginSheetModal(for: window) { resp in
            completionHandler(resp == .OK ? panel.url : nil)
        }
    }
}

let app = NSApplication.shared
app.setActivationPolicy(.regular)
if isAppModeRequested() {
    let appDelegate = AppWindowDelegate()
    app.delegate = appDelegate
    app.run()
} else {
    let delegate = AppDelegate()
    app.delegate = delegate
    app.run()
}
