#define _GNU_SOURCE

#include <ctype.h>
#include <errno.h>
#include <fcntl.h>
#include <math.h>
#include <stdbool.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <unistd.h>

#include <glib/gstdio.h>
#include <gtk/gtk.h>
#include <libsoup/soup.h>
#include <webkit2/webkit2.h>

static const char *kWindowTitle = "PicHarbor - Google Sign-in";
static const char *kEmbeddedSetupUrl = "https://accounts.google.com/EmbeddedSetup";
static const char *kBackupFileName = "picharbor-token.txt";
static const char *kDesktopUserAgent =
    "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.6 Safari/605.1.15";

typedef struct {
    GtkWidget *window;
    WebKitWebView *web_view;
    WebKitWebContext *web_context;
    WebKitCookieManager *cookie_manager;
    guint poll_timer_id;
    char *temp_dir;
    char *extracted_token;
    bool is_completed;
    bool is_checking_cookies;
} AppState;

static char *str_to_lower_dup(const char *s) {
    if (!s) return g_strdup("");
    size_t len = strlen(s);
    char *out = g_malloc(len + 1);
    for (size_t i = 0; i < len; ++i) {
        out[i] = (char)g_ascii_tolower(s[i]);
    }
    out[len] = '\0';
    return out;
}

static bool is_google_blocked_url(const char *uri) {
    if (!uri) return false;
    char *lower = str_to_lower_dup(uri);
    bool blocked = (strstr(lower, "deniedsigninrejected") != NULL)
        || (strstr(lower, "/signin/rejected") != NULL);
    g_free(lower);
    return blocked;
}

static char *extract_token_from_uri(const char *uri) {
    if (!uri) return NULL;
    char *lower = str_to_lower_dup(uri);
    const char *needle = "oauth_token=";
    size_t needle_len = strlen(needle);
    const char *p = lower;
    char *result = NULL;

    while ((p = strstr(p, needle)) != NULL) {
        if (p > lower) {
            char prev = *(p - 1);
            if (prev == '?' || prev == '&' || prev == '#') {
                size_t offset = (size_t)(p - lower) + needle_len;
                const char *val_start = uri + offset;
                const char *val_end = val_start;
                while (*val_end && *val_end != '&' && *val_end != '#') {
                    ++val_end;
                }
                char *raw = g_strndup(val_start, (gsize)(val_end - val_start));
                char *decoded = g_uri_unescape_string(raw, NULL);
                g_free(raw);
                if (decoded) {
                    g_strstrip(decoded);
                    if (decoded[0] != '\0') {
                        result = decoded;
                        break;
                    }
                    g_free(decoded);
                }
            }
        }
        p += needle_len;
    }

    g_free(lower);
    return result;
}

static char *html_escape(const char *s) {
    if (!s) return g_strdup("");
    GString *out = g_string_sized_new(strlen(s) + 16);
    for (const char *p = s; *p; ++p) {
        switch (*p) {
            case '&': g_string_append(out, "&amp;"); break;
            case '<': g_string_append(out, "&lt;"); break;
            case '>': g_string_append(out, "&gt;"); break;
            case '"': g_string_append(out, "&quot;"); break;
            case '\'': g_string_append(out, "&#39;"); break;
            default: g_string_append_c(out, *p); break;
        }
    }
    return g_string_free(out, FALSE);
}

static char *js_string_literal(const char *s) {
    GString *out = g_string_new("\"");
    if (s) {
        for (const char *p = s; *p; ++p) {
            unsigned char ch = (unsigned char)*p;
            switch (ch) {
                case '\\': g_string_append(out, "\\\\"); break;
                case '"': g_string_append(out, "\\\""); break;
                case '\n': g_string_append(out, "\\n"); break;
                case '\r': g_string_append(out, "\\r"); break;
                default: g_string_append_c(out, (char)ch); break;
            }
        }
    }
    g_string_append_c(out, '"');
    return g_string_free(out, FALSE);
}

static void eval_result_callback(AppState *state, const char *payload) {
    if (!state || !state->web_view || !payload) return;
    char *quoted = js_string_literal(payload);
    char *script = g_strdup_printf("window.__picharborOnResult(%s);", quoted);
#if WEBKIT_CHECK_VERSION(2, 40, 0)
    webkit_web_view_evaluate_javascript(state->web_view, script, -1, NULL, NULL, NULL, NULL, NULL);
#else
    webkit_web_view_run_javascript(state->web_view, script, NULL, NULL, NULL);
#endif
    g_free(script);
    g_free(quoted);
}

static char *build_result_page_html(const char *token) {
    char *esc_token = html_escape(token);
    GString *html = g_string_sized_new(4096);

    g_string_append(html,
        "<!doctype html>\n"
        "<html lang=\"zh-CN\">\n"
        "<head>\n"
        "<meta charset=\"utf-8\">\n"
        "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n"
        "<title>PicHarbor - 登录成功</title>\n"
        "<style>\n"
        "  :root { color-scheme: light dark; }\n"
        "  * { box-sizing: border-box; }\n"
        "  body {\n"
        "    margin: 0;\n"
        "    min-height: 100vh;\n"
        "    display: flex;\n"
        "    align-items: center;\n"
        "    justify-content: center;\n"
        "    padding: 24px;\n"
        "    font-family: \"Noto Sans CJK SC\", \"WenQuanYi Micro Hei\", system-ui, sans-serif;\n"
        "    background: #f4f6f9;\n"
        "    color: #1e293b;\n"
        "  }\n"
        "  .card {\n"
        "    width: 100%;\n"
        "    max-width: 560px;\n"
        "    background: #ffffff;\n"
        "    border: 1px solid #e2e8f0;\n"
        "    border-radius: 14px;\n"
        "    padding: 28px;\n"
        "    box-shadow: 0 8px 28px rgba(15, 23, 42, 0.08);\n"
        "  }\n"
        "  h1 { margin: 0 0 8px; font-size: 20px; font-weight: 600; color: #0f172a; }\n"
        "  .lead { margin: 0 0 18px; font-size: 14px; line-height: 1.6; color: #475569; }\n"
        "  label { display: block; font-size: 13px; font-weight: 600; margin-bottom: 6px; color: #334155; }\n"
        "  textarea {\n"
        "    width: 100%; height: 112px; padding: 10px 12px;\n"
        "    font-family: ui-monospace, \"Liberation Mono\", Consolas, monospace;\n"
        "    font-size: 13px; line-height: 1.5; color: #0f172a; background: #f8fafc;\n"
        "    border: 1px solid #cbd5e1; border-radius: 8px; resize: none; word-break: break-all;\n"
        "  }\n"
        "  textarea:focus { outline: 2px solid #2563eb; outline-offset: 1px; }\n"
        "  .actions { display: flex; align-items: center; gap: 10px; margin-top: 14px; flex-wrap: wrap; }\n"
        "  button {\n"
        "    appearance: none; border: 1px solid transparent; border-radius: 8px;\n"
        "    padding: 9px 18px; font-size: 14px; font-weight: 500; cursor: pointer; font-family: inherit;\n"
        "  }\n"
        "  .btn-primary { background: #2563eb; color: #ffffff; }\n"
        "  .btn-primary:hover { background: #1d4ed8; }\n"
        "  .btn-secondary { background: #ffffff; color: #1e293b; border-color: #cbd5e1; }\n"
        "  .btn-secondary:hover { background: #f1f5f9; }\n"
        "  .feedback { font-size: 13px; min-height: 20px; margin-left: 4px; }\n"
        "  .feedback.ok { color: #15803d; font-weight: 500; }\n"
        "  .feedback.err { color: #b91c1c; font-weight: 500; }\n"
        "  .save-status { margin-top: 10px; font-size: 13px; line-height: 1.55; min-height: 20px; word-break: break-all; }\n"
        "  .save-status:empty { display: none; }\n"
        "  .save-status.ok { color: #15803d; }\n"
        "  .save-status.err { color: #b91c1c; }\n"
        "  .notice {\n"
        "    margin-top: 18px; padding: 12px 14px; background: #f8fafc;\n"
        "    border: 1px solid #e2e8f0; border-radius: 8px; font-size: 13px; line-height: 1.65; color: #475569;\n"
        "  }\n"
        "  .notice p { margin: 0 0 6px; }\n"
        "  .notice p:last-child { margin-bottom: 0; }\n"
        "  code {\n"
        "    font-family: ui-monospace, \"Liberation Mono\", Consolas, monospace;\n"
        "    font-size: 12px; background: #e2e8f0; padding: 1px 5px; border-radius: 4px;\n"
        "    word-break: break-all; color: #0f172a;\n"
        "  }\n"
        "  @media (prefers-color-scheme: dark) {\n"
        "    body { background: #0f172a; color: #e2e8f0; }\n"
        "    .card { background: #1e293b; border-color: #334155; box-shadow: 0 8px 28px rgba(0, 0, 0, 0.35); }\n"
        "    h1 { color: #f8fafc; }\n"
        "    .lead, .notice { color: #cbd5e1; }\n"
        "    label { color: #e2e8f0; }\n"
        "    textarea { background: #0f172a; color: #f8fafc; border-color: #475569; }\n"
        "    .btn-secondary { background: #334155; color: #f8fafc; border-color: #475569; }\n"
        "    .btn-secondary:hover { background: #475569; }\n"
        "    .notice { background: #0f172a; border-color: #334155; }\n"
        "    code { background: #334155; color: #f8fafc; }\n"
        "    .feedback.ok, .save-status.ok { color: #4ade80; }\n"
        "    .feedback.err, .save-status.err { color: #f87171; }\n"
        "  }\n"
        "</style>\n"
        "</head>\n"
        "<body>\n"
        "  <div class=\"card\">\n"
        "    <h1>Google 登录成功</h1>\n"
        "    <p class=\"lead\">请复制下方 oauth_token 并粘贴回 PicHarbor 服务器的 Google 同步设置页。</p>\n"
        "    <label for=\"tokenBox\">oauth_token</label>\n"
        "    <textarea id=\"tokenBox\" readonly spellcheck=\"false\">");

    g_string_append(html, esc_token);

    g_string_append(html,
        "</textarea>\n"
        "    <div class=\"actions\">\n"
        "      <button type=\"button\" id=\"copyBtn\" class=\"btn-primary\">复制令牌</button>\n"
        "      <button type=\"button\" id=\"saveBtn\" class=\"btn-secondary\">保存到文件</button>\n"
        "      <span id=\"feedback\" class=\"feedback\" role=\"status\" aria-live=\"polite\"></span>\n"
        "    </div>\n"
        "    <div id=\"saveStatus\" class=\"save-status\" role=\"status\" aria-live=\"polite\"></div>\n"
        "    <div class=\"notice\">\n"
        "      <p>此令牌为一次性凭证且有时效限制，请尽快粘贴到 PicHarbor 服务器的 Google 同步页完成绑定。</p>\n"
        "      <p>默认不会将令牌写入磁盘；如需本地备份，可点击上方「保存到文件」保存为 <code>picharbor-token.txt</code>（优先保存在工具同目录，不可写时回退至用户主目录）。使用完毕后请点击窗口关闭按钮退出。</p>\n"
        "    </div>\n"
        "  </div>\n"
        "<script>\n"
        "  const tokenBox = document.getElementById('tokenBox');\n"
        "  const copyBtn = document.getElementById('copyBtn');\n"
        "  const saveBtn = document.getElementById('saveBtn');\n"
        "  const feedback = document.getElementById('feedback');\n"
        "  const saveStatus = document.getElementById('saveStatus');\n"
        "\n"
        "  tokenBox.addEventListener('click', () => tokenBox.select());\n"
        "\n"
        "  copyBtn.addEventListener('click', () => {\n"
        "    feedback.className = 'feedback';\n"
        "    feedback.textContent = '正在复制...';\n"
        "    if (window.webkit && window.webkit.messageHandlers && window.webkit.messageHandlers.picharbor) {\n"
        "      window.webkit.messageHandlers.picharbor.postMessage('copy');\n"
        "    } else {\n"
        "      feedback.className = 'feedback err';\n"
        "      feedback.textContent = '复制失败，请手动全选文本框并按 Ctrl+C 复制';\n"
        "    }\n"
        "  });\n"
        "\n"
        "  saveBtn.addEventListener('click', () => {\n"
        "    saveStatus.className = 'save-status';\n"
        "    saveStatus.textContent = '正在保存...';\n"
        "    if (window.webkit && window.webkit.messageHandlers && window.webkit.messageHandlers.picharbor) {\n"
        "      window.webkit.messageHandlers.picharbor.postMessage('save');\n"
        "    } else {\n"
        "      saveStatus.className = 'save-status err';\n"
        "      saveStatus.textContent = '保存失败：当前环境不支持文件保存，请手动复制上方令牌。';\n"
        "    }\n"
        "  });\n"
        "\n"
        "  window.__picharborOnResult = function(data) {\n"
        "    if (typeof data !== 'string') return;\n"
        "    if (data === 'copy:ok') {\n"
        "      feedback.className = 'feedback ok';\n"
        "      feedback.textContent = '已复制到剪贴板';\n"
        "    } else if (data === 'copy:fail') {\n"
        "      feedback.className = 'feedback err';\n"
        "      feedback.textContent = '复制失败，请手动全选文本框并按 Ctrl+C 复制';\n"
        "      tokenBox.focus();\n"
        "      tokenBox.select();\n"
        "    } else if (data.startsWith('save:ok:')) {\n"
        "      const savedPath = data.slice('save:ok:'.length);\n"
        "      saveStatus.className = 'save-status ok';\n"
        "      saveStatus.textContent = '已保存到：' + savedPath;\n"
        "    } else if (data.startsWith('save:fail:')) {\n"
        "      const failedPath = data.slice('save:fail:'.length);\n"
        "      saveStatus.className = 'save-status err';\n"
        "      saveStatus.textContent = failedPath\n"
        "        ? ('保存失败，无法写入：' + failedPath)\n"
        "        : '保存失败，请检查目录写入权限或直接复制上方令牌。';\n"
        "    }\n"
        "  };\n"
        "</script>\n"
        "</body>\n"
        "</html>\n");

    g_free(esc_token);
    return g_string_free(html, FALSE);
}

static char *get_exe_dir(void) {
    char buf[4096];
    ssize_t len = readlink("/proc/self/exe", buf, sizeof(buf) - 1);
    if (len > 0) {
        buf[len] = '\0';
        return g_path_get_dirname(buf);
    }
    return g_strdup(g_get_home_dir());
}

static bool write_file_secure(const char *path, const char *content) {
    int fd = open(path, O_WRONLY | O_CREAT | O_TRUNC, 0600);
    if (fd < 0) return false;
    size_t len = strlen(content);
    size_t written = 0;
    while (written < len) {
        ssize_t n = write(fd, content + written, len - written);
        if (n < 0) {
            if (errno == EINTR) continue;
            close(fd);
            return false;
        }
        written += (size_t)n;
    }
    close(fd);
    return true;
}

static bool write_token_to_file(const char *token, char **out_path) {
    char *exe_dir = get_exe_dir();
    char *primary = g_build_filename(exe_dir, kBackupFileName, NULL);
    g_free(exe_dir);

    if (write_file_secure(primary, token)) {
        *out_path = primary;
        return true;
    }

    char *fallback = g_build_filename(g_get_home_dir(), kBackupFileName, NULL);
    if (g_strcmp0(primary, fallback) != 0 && write_file_secure(fallback, token)) {
        g_free(primary);
        *out_path = fallback;
        return true;
    }

    g_free(fallback);
    *out_path = primary;
    return false;
}

static void remove_dir_recursive(const char *path) {
    if (!path || !*path) return;
    GDir *dir = g_dir_open(path, 0, NULL);
    if (dir) {
        const char *name;
        while ((name = g_dir_read_name(dir)) != NULL) {
            char *child = g_build_filename(path, name, NULL);
            if (g_file_test(child, G_FILE_TEST_IS_DIR) && !g_file_test(child, G_FILE_TEST_IS_SYMLINK)) {
                remove_dir_recursive(child);
            } else {
                g_unlink(child);
            }
            g_free(child);
        }
        g_dir_close(dir);
    }
    g_rmdir(path);
}

static void stop_poll_timer(AppState *state) {
    if (state->poll_timer_id != 0) {
        g_source_remove(state->poll_timer_id);
        state->poll_timer_id = 0;
    }
}

static void complete_with_token(AppState *state, const char *token) {
    if (state->is_completed || !token || !*token) return;
    state->is_completed = true;
    stop_poll_timer(state);

    g_free(state->extracted_token);
    state->extracted_token = g_strdup(token);
    g_strstrip(state->extracted_token);

    char *html = build_result_page_html(state->extracted_token);
    webkit_web_view_load_html(state->web_view, html, NULL);
    g_free(html);
}

static void fail_and_close(AppState *state, const char *message) {
    if (state->is_completed) return;
    state->is_completed = true;
    stop_poll_timer(state);

    GtkWidget *dialog = gtk_message_dialog_new(
        GTK_WINDOW(state->window),
        GTK_DIALOG_MODAL | GTK_DIALOG_DESTROY_WITH_PARENT,
        GTK_MESSAGE_WARNING,
        GTK_BUTTONS_OK,
        "%s",
        message);
    gtk_window_set_title(GTK_WINDOW(dialog), kWindowTitle);
    gtk_dialog_run(GTK_DIALOG(dialog));
    gtk_widget_destroy(dialog);
    gtk_widget_destroy(state->window);
}

static void on_cookies_ready(GObject *source, GAsyncResult *res, gpointer user_data) {
    AppState *state = (AppState *)user_data;
    state->is_checking_cookies = false;

    GError *err = NULL;
    GList *cookies = webkit_cookie_manager_get_cookies_finish(WEBKIT_COOKIE_MANAGER(source), res, &err);
    if (err) {
        g_error_free(err);
    }
    if (!cookies) return;

    if (!state->is_completed) {
        for (GList *l = cookies; l != NULL; l = l->next) {
            SoupCookie *cookie = (SoupCookie *)l->data;
            const char *name = soup_cookie_get_name(cookie);
            const char *value = soup_cookie_get_value(cookie);
            if (name && g_ascii_strcasecmp(name, "oauth_token") == 0 && value && *value) {
                char *trimmed = g_strdup(value);
                g_strstrip(trimmed);
                if (trimmed[0] != '\0') {
                    complete_with_token(state, trimmed);
                    g_free(trimmed);
                    break;
                }
                g_free(trimmed);
            }
        }
    }

    g_list_free_full(cookies, (GDestroyNotify)soup_cookie_free);
}

static void check_cookies_and_complete(AppState *state) {
    if (state->is_completed || state->is_checking_cookies || !state->cookie_manager) return;
    state->is_checking_cookies = true;
    webkit_cookie_manager_get_cookies(
        state->cookie_manager,
        "https://accounts.google.com",
        NULL,
        on_cookies_ready,
        state);
}

static gboolean on_poll_timer(gpointer user_data) {
    AppState *state = (AppState *)user_data;
    if (state->is_completed) {
        state->poll_timer_id = 0;
        return G_SOURCE_REMOVE;
    }
    check_cookies_and_complete(state);
    return G_SOURCE_CONTINUE;
}

static gboolean on_decide_policy(
    WebKitWebView *web_view,
    WebKitPolicyDecision *decision,
    WebKitPolicyDecisionType type,
    gpointer user_data) {
    (void)web_view;
    AppState *state = (AppState *)user_data;
    if (state->is_completed) return FALSE;

    if (type == WEBKIT_POLICY_DECISION_TYPE_NAVIGATION_ACTION) {
        WebKitNavigationPolicyDecision *nav_dec = WEBKIT_NAVIGATION_POLICY_DECISION(decision);
        WebKitNavigationAction *action = webkit_navigation_policy_decision_get_navigation_action(nav_dec);
        WebKitURIRequest *req = webkit_navigation_action_get_request(action);
        const char *uri = webkit_uri_request_get_uri(req);
        if (uri) {
            if (is_google_blocked_url(uri)) {
                webkit_policy_decision_ignore(decision);
                fail_and_close(state, "Google 拒绝了当前内置窗口的登录请求。");
                return TRUE;
            }
            char *token = extract_token_from_uri(uri);
            if (token) {
                webkit_policy_decision_ignore(decision);
                complete_with_token(state, token);
                g_free(token);
                return TRUE;
            }
        }
    } else if (type == WEBKIT_POLICY_DECISION_TYPE_RESPONSE) {
        WebKitResponsePolicyDecision *resp_dec = WEBKIT_RESPONSE_POLICY_DECISION(decision);
        WebKitURIResponse *resp = webkit_response_policy_decision_get_response(resp_dec);
        SoupMessageHeaders *headers = resp ? webkit_uri_response_get_http_headers(resp) : NULL;
        if (headers) {
            const char *set_cookie = soup_message_headers_get_list(headers, "Set-Cookie");
            if (set_cookie) {
                char *lower = str_to_lower_dup(set_cookie);
                if (strstr(lower, "oauth_token") != NULL) {
                    check_cookies_and_complete(state);
                }
                g_free(lower);
            }
        }
    }
    return FALSE;
}

static void on_load_changed(WebKitWebView *web_view, WebKitLoadEvent event, gpointer user_data) {
    AppState *state = (AppState *)user_data;
    if (state->is_completed) return;

    if (event == WEBKIT_LOAD_COMMITTED || event == WEBKIT_LOAD_FINISHED) {
        const char *uri = webkit_web_view_get_uri(web_view);
        if (uri) {
            if (is_google_blocked_url(uri)) {
                fail_and_close(state, "Google 拒绝了当前内置窗口的登录请求。");
                return;
            }
            char *token = extract_token_from_uri(uri);
            if (token) {
                complete_with_token(state, token);
                g_free(token);
                return;
            }
        }
        check_cookies_and_complete(state);
    }
}

static void on_script_message(
    WebKitUserContentManager *manager,
    WebKitJavascriptResult *js_result,
    gpointer user_data) {
    (void)manager;
    AppState *state = (AppState *)user_data;
    if (!state->is_completed || !js_result) return;

    JSCValue *val = webkit_javascript_result_get_js_value(js_result);
    if (!val || !jsc_value_is_string(val)) return;

    char *msg = jsc_value_to_string(val);
    if (!msg) return;

    if (strcmp(msg, "copy") == 0) {
        GtkClipboard *cb = gtk_clipboard_get(GDK_SELECTION_CLIPBOARD);
        if (cb && state->extracted_token) {
            gtk_clipboard_set_text(cb, state->extracted_token, -1);
            gtk_clipboard_store(cb);
            eval_result_callback(state, "copy:ok");
        } else {
            eval_result_callback(state, "copy:fail");
        }
    } else if (strcmp(msg, "save") == 0) {
        char *saved_path = NULL;
        bool saved = state->extracted_token && write_token_to_file(state->extracted_token, &saved_path);
        char *reply = g_strdup_printf("%s%s", saved ? "save:ok:" : "save:fail:", saved_path ? saved_path : "");
        eval_result_callback(state, reply);
        g_free(reply);
        g_free(saved_path);
    }

    g_free(msg);
}

static void on_window_destroy(GtkWidget *widget, gpointer user_data) {
    (void)widget;
    AppState *state = (AppState *)user_data;
    stop_poll_timer(state);
    gtk_main_quit();
}

static void compute_proportional_window_size(int *out_w, int *out_h, int *out_min_w, int *out_min_h) {
    GdkRectangle work = {0, 0, 1280, 900};
    GdkDisplay *display = gdk_display_get_default();
    if (display) {
        GdkMonitor *monitor = gdk_display_get_primary_monitor(display);
        if (!monitor && gdk_display_get_n_monitors(display) > 0) {
            monitor = gdk_display_get_monitor(display, 0);
        }
        if (monitor) {
            gdk_monitor_get_workarea(monitor, &work);
        }
    }

    int max_work_w = work.width > 432 ? work.width - 32 : 400;
    int max_work_h = work.height > 512 ? work.height - 32 : 480;

    int min_w = 560 < max_work_w ? 560 : max_work_w;
    int max_w = 1100 < max_work_w ? 1100 : max_work_w;
    int min_h = 660 < max_work_h ? 660 : max_work_h;
    int max_h = 1050 < max_work_h ? 1050 : max_work_h;

    int target_w = (int)lround(work.width * 0.48);
    int target_h = (int)lround(work.height * 0.84);

    if (max_w < min_w) max_w = min_w;
    if (max_h < min_h) max_h = min_h;

    int width = target_w < min_w ? min_w : (target_w > max_w ? max_w : target_w);
    int height = target_h < min_h ? min_h : (target_h > max_h ? max_h : target_h);

    *out_w = width;
    *out_h = height;
    *out_min_w = min_w < width ? min_w : width;
    *out_min_h = min_h < height ? min_h : height;
}

static const char *parse_proxy_arg(int argc, char **argv) {
    for (int i = 1; i + 1 < argc; ++i) {
        if (g_ascii_strcasecmp(argv[i], "--proxy") == 0 && argv[i + 1][0] != '\0') {
            return argv[i + 1];
        }
    }
    return NULL;
}

int main(int argc, char **argv) {
    const char *proxy_url = parse_proxy_arg(argc, argv);

    gtk_init(&argc, &argv);

    AppState state;
    memset(&state, 0, sizeof(state));

    state.temp_dir = g_dir_make_tmp("picharbor-login-helper-XXXXXX", NULL);
    char *data_dir = state.temp_dir ? g_build_filename(state.temp_dir, "data", NULL) : NULL;
    char *cache_dir = state.temp_dir ? g_build_filename(state.temp_dir, "cache", NULL) : NULL;

    WebKitWebsiteDataManager *dm = NULL;
    if (data_dir && cache_dir) {
        dm = webkit_website_data_manager_new(
            "base-data-directory", data_dir,
            "base-cache-directory", cache_dir,
            NULL);
    } else {
        dm = webkit_website_data_manager_new_ephemeral();
    }
    g_free(data_dir);
    g_free(cache_dir);

    if (proxy_url) {
        WebKitNetworkProxySettings *proxy_settings = webkit_network_proxy_settings_new(proxy_url, NULL);
        webkit_website_data_manager_set_network_proxy_settings(
            dm, WEBKIT_NETWORK_PROXY_MODE_CUSTOM, proxy_settings);
        webkit_network_proxy_settings_free(proxy_settings);
    }

    state.web_context = webkit_web_context_new_with_website_data_manager(dm);
    g_object_unref(dm);
    state.cookie_manager = webkit_web_context_get_cookie_manager(state.web_context);

    WebKitUserContentManager *ucm = webkit_user_content_manager_new();
    webkit_user_content_manager_register_script_message_handler(ucm, "picharbor");
    g_signal_connect(ucm, "script-message-received::picharbor", G_CALLBACK(on_script_message), &state);

    state.web_view = WEBKIT_WEB_VIEW(g_object_new(
        WEBKIT_TYPE_WEB_VIEW,
        "web-context", state.web_context,
        "user-content-manager", ucm,
        NULL));
    g_object_unref(ucm);

    WebKitSettings *settings = webkit_web_view_get_settings(state.web_view);
    webkit_settings_set_user_agent(settings, kDesktopUserAgent);

    g_signal_connect(state.web_view, "decide-policy", G_CALLBACK(on_decide_policy), &state);
    g_signal_connect(state.web_view, "load-changed", G_CALLBACK(on_load_changed), &state);

    int width = 800, height = 800, min_w = 560, min_h = 660;
    compute_proportional_window_size(&width, &height, &min_w, &min_h);

    state.window = gtk_window_new(GTK_WINDOW_TOPLEVEL);
    gtk_window_set_title(GTK_WINDOW(state.window), kWindowTitle);
    gtk_window_set_default_size(GTK_WINDOW(state.window), width, height);
    gtk_widget_set_size_request(state.window, min_w, min_h);
    gtk_window_set_position(GTK_WINDOW(state.window), GTK_WIN_POS_CENTER);
    g_signal_connect(state.window, "destroy", G_CALLBACK(on_window_destroy), &state);

    gtk_container_add(GTK_CONTAINER(state.window), GTK_WIDGET(state.web_view));
    gtk_widget_show_all(state.window);

    state.poll_timer_id = g_timeout_add_seconds(1, on_poll_timer, &state);
    webkit_web_view_load_uri(state.web_view, kEmbeddedSetupUrl);

    gtk_main();

    stop_poll_timer(&state);
    g_clear_object(&state.web_context);
    g_free(state.extracted_token);

    if (state.temp_dir) {
        remove_dir_recursive(state.temp_dir);
        g_free(state.temp_dir);
    }

    return state.is_completed ? 0 : 2;
}
