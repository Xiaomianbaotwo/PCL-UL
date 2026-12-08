// PCL UL Bootstrapper —— 在 .NET 10 桌面运行时缺失时自动下载安装，并拉起内嵌的启动器
// 编译：见 build_bootstrapper.sh（Zig / mingw-w64）
#define WIN32_LEAN_AND_MEAN
#define UNICODE
#define _UNICODE
#include <windows.h>
#include <winhttp.h>
#include <shellapi.h>
#include <shlobj.h>
#include <stdint.h>
#include <stdlib.h>
#include <stdio.h>
#include <string.h>
#include <wchar.h>

#pragma pack(push, 1)
typedef struct {
    char     magic[8];   // "PCLULPKG"
    uint64_t offset;     // 内嵌启动器在文件中的偏移
    uint64_t size;       // 内嵌启动器大小
    uint32_t fnv;        // FNV-1a 32 位校验
    uint32_t reserved;
} PackageFooter;
#pragma pack(pop)

static HWND  g_wnd;
static HWND  g_status;
static HWND  g_detail;
static LONG  g_abort;
static BOOL  g_installing;
static HINSTANCE g_inst;
static uint64_t g_downloaded;
static uint64_t g_total;

static void pump_messages(void) {
    MSG msg;
    while (PeekMessageW(&msg, NULL, 0, 0, PM_REMOVE)) {
        TranslateMessage(&msg);
        DispatchMessageW(&msg);
    }
}

static LRESULT CALLBACK WndProc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp) {
    switch (msg) {
    case WM_CLOSE:
        if (g_installing) return 0;           // 安装阶段不允许关闭
        InterlockedExchange(&g_abort, 1);
        DestroyWindow(hwnd);
        g_wnd = NULL;
        return 0;
    case WM_DESTROY:
        PostQuitMessage(0);
        return 0;
    }
    return DefWindowProcW(hwnd, msg, wp, lp);
}

static void close_status_window(void) {
    if (g_wnd && IsWindow(g_wnd)) {
        DestroyWindow(g_wnd);
        pump_messages();
    }
    g_wnd = NULL;
}

static void open_status_window(const wchar_t* text, const wchar_t* detail) {
    static BOOL registered = FALSE;
    if (!registered) {
        WNDCLASSW wc = {0};
        wc.lpfnWndProc = WndProc;
        wc.hInstance = g_inst;
        wc.hCursor = LoadCursorW(NULL, (LPCWSTR)IDC_ARROW);
        wc.hbrBackground = (HBRUSH)(COLOR_BTNFACE + 1);
        wc.lpszClassName = L"PCLULBootWindow";
        RegisterClassW(&wc);
        registered = TRUE;
    }

    int w = 560, h = 170;
    int x = (GetSystemMetrics(SM_CXSCREEN) - w) / 2;
    int y = (GetSystemMetrics(SM_CYSCREEN) - h) / 2;
    g_wnd = CreateWindowExW(WS_EX_TOPMOST | WS_EX_APPWINDOW, L"PCLULBootWindow", L"PCL UL",
                            WS_POPUP | WS_CAPTION | WS_SYSMENU,
                            x, y, w, h, NULL, NULL, g_inst, NULL);
    if (!g_wnd) return;

    HFONT font = (HFONT)GetStockObject(DEFAULT_GUI_FONT);
    g_status = CreateWindowW(L"STATIC", text, WS_CHILD | WS_VISIBLE,
                             20, 22, w - 40, 24, g_wnd, NULL, g_inst, NULL);
    g_detail = CreateWindowW(L"STATIC", detail, WS_CHILD | WS_VISIBLE,
                             20, 54, w - 40, 60, g_wnd, NULL, g_inst, NULL);
    SendMessageW(g_status, WM_SETFONT, (WPARAM)font, TRUE);
    SendMessageW(g_detail, WM_SETFONT, (WPARAM)font, TRUE);

    ShowWindow(g_wnd, SW_SHOWNORMAL);
    UpdateWindow(g_wnd);
    pump_messages();
}

static void set_detail(const wchar_t* text) {
    if (g_wnd && IsWindow(g_detail)) {
        SetWindowTextW(g_detail, text);
        UpdateWindow(g_detail);
    }
}

static BOOL file_exists_w(const wchar_t* path) {
    DWORD attr = GetFileAttributesW(path);
    return attr != INVALID_FILE_ATTRIBUTES && !(attr & FILE_ATTRIBUTE_DIRECTORY);
}

static BOOL runtime_dir_rooted(const wchar_t* root) {
    if (!root || !root[0]) return FALSE;
    wchar_t dir[MAX_PATH];
    _snwprintf(dir, MAX_PATH, L"%s\\dotnet\\shared\\Microsoft.WindowsDesktop.App", root);
    DWORD attr = GetFileAttributesW(dir);
    if (attr == INVALID_FILE_ATTRIBUTES || !(attr & FILE_ATTRIBUTE_DIRECTORY)) {
        _snwprintf(dir, MAX_PATH, L"%s\\shared\\Microsoft.WindowsDesktop.App", root);
        attr = GetFileAttributesW(dir);
        if (attr == INVALID_FILE_ATTRIBUTES || !(attr & FILE_ATTRIBUTE_DIRECTORY)) return FALSE;
    }
    wchar_t pattern[MAX_PATH];
    _snwprintf(pattern, MAX_PATH, L"%s\\10.*", dir);
    WIN32_FIND_DATAW fd;
    HANDLE h = FindFirstFileW(pattern, &fd);
    BOOL found = FALSE;
    if (h != INVALID_HANDLE_VALUE) {
        do {
            if (fd.cFileName[0] == L'1' && fd.cFileName[1] == L'0' &&
                (fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY)) {
                found = TRUE;
                break;
            }
        } while (FindNextFileW(h, &fd));
        FindClose(h);
    }
    return found;
}

// 检测 .NET 10 桌面运行时（WindowsDesktop.App 10.x）
static BOOL has_dotnet10_desktop(void) {
    wchar_t buf[MAX_PATH];
    const wchar_t* roots[4] = {0};
    int n = 0;
    if (GetEnvironmentVariableW(L"ProgramFiles", buf, MAX_PATH) && buf[0]) roots[n++] = _wcsdup(buf);
    if (GetEnvironmentVariableW(L"DOTNET_ROOT", buf, MAX_PATH) && buf[0]) roots[n++] = _wcsdup(buf);
    if (GetEnvironmentVariableW(L"ProgramW6432", buf, MAX_PATH) && buf[0]) roots[n++] = _wcsdup(buf);
    roots[n++] = _wcsdup(L"C:\\Program Files");

    BOOL found = FALSE;
    for (int i = 0; i < n; i++) {
        if (runtime_dir_rooted(roots[i])) { found = TRUE; break; }
    }
    for (int i = 0; i < n; i++) free((void*)roots[i]);
    return found;
}

static BOOL split_url(const wchar_t* url, wchar_t* host, size_t host_cch,
                      wchar_t* path, size_t path_cch, BOOL* tls) {
    const wchar_t* sep = wcsstr(url, L"://");
    if (!sep) return FALSE;
    *tls = (sep - url == 5 && _wcsnicmp(url, L"https", 5) == 0);
    const wchar_t* p = sep + 3;
    const wchar_t* slash = wcschr(p, L'/');
    size_t host_len = slash ? (size_t)(slash - p) : wcslen(p);
    if (host_len == 0 || host_len >= host_cch) return FALSE;
    wcsncpy(host, p, host_len);
    host[host_len] = 0;
    if (slash) {
        if (wcslen(slash) >= path_cch) return FALSE;
        wcscpy(path, slash);
    } else {
        wcscpy(path, L"/");
    }
    return TRUE;
}

static BOOL http_download(const wchar_t* url, const wchar_t* out_path) {
    HANDLE file = INVALID_HANDLE_VALUE;
    HINTERNET session = NULL, connect = NULL, request = NULL;
    BOOL ok = FALSE;
    wchar_t host[256], path[1024];
    BOOL tls = FALSE;
    if (!split_url(url, host, 256, path, 1024, &tls)) return FALSE;

    session = WinHttpOpen(L"PCLUL-Bootstrapper/1.0", WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY,
                          WINHTTP_NO_PROXY_NAME, WINHTTP_NO_PROXY_BYPASS, 0);
    if (!session) goto cleanup;
    WinHttpSetTimeouts(session, 20000, 20000, 30000, 60000);

    for (int redirect = 0; redirect < 5; redirect++) {
        connect = WinHttpConnect(session, host, tls ? INTERNET_DEFAULT_HTTPS_PORT
                                                    : INTERNET_DEFAULT_HTTP_PORT, 0);
        if (!connect) goto cleanup;
        request = WinHttpOpenRequest(connect, L"GET", path, NULL, WINHTTP_NO_REFERER,
                                     WINHTTP_DEFAULT_ACCEPT_TYPES,
                                     tls ? WINHTTP_FLAG_SECURE : 0);
        if (!request) goto cleanup;
        if (!WinHttpSendRequest(request, WINHTTP_NO_ADDITIONAL_HEADERS, 0,
                                WINHTTP_NO_REQUEST_DATA, 0, 0, 0)) goto cleanup;
        if (!WinHttpReceiveResponse(request, NULL)) goto cleanup;

        DWORD status = 0, len = sizeof(status);
        WinHttpQueryHeaders(request, WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER,
                            WINHTTP_HEADER_NAME_BY_INDEX, &status, &len, WINHTTP_NO_HEADER_INDEX);
        if (status >= 300 && status < 400) {
            wchar_t location[1024];
            DWORD loc_len = sizeof(location);
            if (WinHttpQueryHeaders(request, WINHTTP_QUERY_LOCATION, WINHTTP_HEADER_NAME_BY_INDEX,
                                    location, &loc_len, WINHTTP_NO_HEADER_INDEX)) {
                wchar_t next_url[1024];
                // 相对跳转补全主机
                if (wcsncmp(location, L"http", 4) == 0) {
                    wcsncpy(next_url, location, 1024);
                } else {
                    _snwprintf(next_url, 1024, L"%s://%s%s", tls ? L"https" : L"http", host, location);
                }
                next_url[1023] = 0;
                WinHttpCloseHandle(request); request = NULL;
                WinHttpCloseHandle(connect); connect = NULL;
                if (!split_url(next_url, host, 256, path, 1024, &tls)) goto cleanup;
                continue;
            }
        }
        if (status != 200) goto cleanup;

        DWORD content_len = 0, cl_size = sizeof(content_len);
        WinHttpQueryHeaders(request, WINHTTP_QUERY_CONTENT_LENGTH | WINHTTP_QUERY_FLAG_NUMBER,
                            WINHTTP_HEADER_NAME_BY_INDEX, &content_len, &cl_size, WINHTTP_NO_HEADER_INDEX);
        g_total = content_len;

        file = CreateFileW(out_path, GENERIC_WRITE, 0, NULL, CREATE_ALWAYS,
                           FILE_ATTRIBUTE_NORMAL, NULL);
        if (file == INVALID_HANDLE_VALUE) goto cleanup;

        BYTE buffer[65536];
        DWORD got = 0;
        uint64_t last_report = 0;
        while (WinHttpReadData(request, buffer, sizeof(buffer), &got) && got > 0) {
            DWORD written = 0;
            if (!WriteFile(file, buffer, got, &written, NULL) || written != got) goto cleanup;
            g_downloaded += got;
            if (g_downloaded - last_report >= (1u << 20) || last_report == 0) {
                wchar_t text[256];
                if (g_total) {
                    _snwprintf(text, 256, L"正在下载… %llu.%llu MB / %llu.%llu MB",
                               (unsigned long long)(g_downloaded / 1048576),
                               (unsigned long long)((g_downloaded % 1048576) * 10 / 1048576),
                               (unsigned long long)(g_total / 1048576),
                               (unsigned long long)((g_total % 1048576) * 10 / 1048576));
                } else {
                    _snwprintf(text, 256, L"正在下载… %llu MB",
                               (unsigned long long)(g_downloaded / 1048576));
                }
                set_detail(text);
                last_report = g_downloaded;
            }
            pump_messages();
            if (InterlockedCompareExchange(&g_abort, 0, 0) != 0) goto cleanup;
        }
        ok = (g_downloaded >= (1u << 20));
        break;
    }

cleanup:
    if (file != INVALID_HANDLE_VALUE) CloseHandle(file);
    if (request) WinHttpCloseHandle(request);
    if (connect) WinHttpCloseHandle(connect);
    if (session) WinHttpCloseHandle(session);
    if (!ok && file_exists_w(out_path)) DeleteFileW(out_path);
    return ok;
}

static BOOL run_installer(const wchar_t* installer, DWORD* exit_code) {
    SHELLEXECUTEINFOW sei = {0};
    sei.cbSize = sizeof(sei);
    sei.fMask = SEE_MASK_NOCLOSEPROCESS | SEE_MASK_FLAG_NO_UI;
    sei.lpVerb = L"runas";
    sei.lpFile = installer;
    sei.lpParameters = L"/install /quiet /norestart";
    sei.nShow = SW_SHOWNORMAL;
    if (!ShellExecuteExW(&sei)) {
        *exit_code = GetLastError();
        return FALSE;
    }
    g_installing = TRUE;
    for (;;) {
        DWORD wait = MsgWaitForMultipleObjects(1, &sei.hProcess, FALSE, 100, QS_ALLINPUT);
        if (wait == WAIT_OBJECT_0) break;
        pump_messages();
    }
    g_installing = FALSE;
    GetExitCodeProcess(sei.hProcess, exit_code);
    CloseHandle(sei.hProcess);
    return TRUE;
}

static uint32_t fnv1a_update(uint32_t hash, const BYTE* data, DWORD len) {
    for (DWORD i = 0; i < len; i++) {
        hash ^= data[i];
        hash *= 16777619u;
    }
    return hash;
}

static BOOL extract_and_launch(wchar_t* out_path, size_t out_cch) {
    wchar_t self[MAX_PATH];
    if (!GetModuleFileNameW(NULL, self, MAX_PATH)) return FALSE;

    HANDLE file = CreateFileW(self, GENERIC_READ, FILE_SHARE_READ, NULL, OPEN_EXISTING,
                              FILE_ATTRIBUTE_NORMAL, NULL);
    if (file == INVALID_HANDLE_VALUE) return FALSE;

    LARGE_INTEGER size;
    if (!GetFileSizeEx(file, &size) || size.QuadPart < (LONGLONG)sizeof(PackageFooter)) {
        CloseHandle(file);
        return FALSE;
    }
    PackageFooter footer;
    LARGE_INTEGER pos;
    pos.QuadPart = size.QuadPart - (LONGLONG)sizeof(PackageFooter);
    if (!SetFilePointerEx(file, pos, NULL, FILE_BEGIN) ||
        !ReadFile(file, &footer, sizeof(footer), &(DWORD){0}, NULL)) {
        CloseHandle(file);
        return FALSE;
    }
    if (memcmp(footer.magic, "PCLULPKG", 8) != 0 || footer.size == 0 ||
        footer.offset + footer.size > (uint64_t)size.QuadPart) {
        CloseHandle(file);
        return FALSE;
    }

    wchar_t local[MAX_PATH];
    if (!GetEnvironmentVariableW(L"LOCALAPPDATA", local, MAX_PATH)) {
        CloseHandle(file);
        return FALSE;
    }
    wchar_t dir[MAX_PATH], tmp[MAX_PATH];
    _snwprintf(dir, MAX_PATH, L"%s\\PCLUL\\app\\%08X", local, footer.fnv);
    _snwprintf(tmp, MAX_PATH, L"%s\\PCLUL.exe.tmp", dir);
    _snwprintf(out_path, out_cch, L"%s\\PCLUL.exe", dir);

    DWORD dirErr = SHCreateDirectoryExW(NULL, dir, NULL);
    if (dirErr != ERROR_SUCCESS && dirErr != ERROR_ALREADY_EXISTS) {
        CloseHandle(file);
        return FALSE;
    }

    WIN32_FILE_ATTRIBUTE_DATA fad;
    if (GetFileAttributesExW(out_path, GetFileExInfoStandard, &fad) &&
        ((uint64_t)fad.nFileSizeHigh << 32 | fad.nFileSizeLow) == footer.size) {
        CloseHandle(file);
        return TRUE; // 已解压过
    }

    pos.QuadPart = footer.offset;
    if (!SetFilePointerEx(file, pos, NULL, FILE_BEGIN)) { CloseHandle(file); return FALSE; }
    HANDLE out = CreateFileW(tmp, GENERIC_WRITE, 0, NULL, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
    if (out == INVALID_HANDLE_VALUE) { CloseHandle(file); return FALSE; }

    BYTE buffer[65536];
    uint64_t remain = footer.size;
    uint32_t hash = 2166136261u;
    BOOL ok = TRUE;
    while (remain > 0) {
        DWORD want = (DWORD)(remain > sizeof(buffer) ? sizeof(buffer) : remain);
        DWORD got = 0;
        if (!ReadFile(file, buffer, want, &got, NULL) || got == 0) { ok = FALSE; break; }
        hash = fnv1a_update(hash, buffer, got);
        DWORD written = 0;
        if (!WriteFile(out, buffer, got, &written, NULL) || written != got) { ok = FALSE; break; }
        remain -= got;
    }
    CloseHandle(file);
    FlushFileBuffers(out);
    CloseHandle(out);

    if (!ok || remain != 0 || hash != footer.fnv) {
        DeleteFileW(tmp);
        return FALSE;
    }
    if (!MoveFileExW(tmp, out_path, MOVEFILE_REPLACE_EXISTING)) {
        DeleteFileW(tmp);
        return FALSE;
    }
    return TRUE;
}

static void open_download_page(void) {
    ShellExecuteW(NULL, L"open", L"https://dotnet.microsoft.com/download/dotnet/10.0",
                  NULL, NULL, SW_SHOWNORMAL);
}

static int boot(void) {
    if (has_dotnet10_desktop()) {
        wchar_t app[MAX_PATH];
        if (!extract_and_launch(app, MAX_PATH)) {
            MessageBoxW(NULL, L"内置启动器解压失败，文件可能已损坏。", L"PCL UL", MB_ICONERROR);
            return 1;
        }
        ShellExecuteW(NULL, L"open", app, NULL, NULL, SW_SHOWNORMAL);
        return 0;
    }

    int answer = MessageBoxW(NULL,
        L"未检测到 .NET 10 桌面运行时（Windows Desktop Runtime）。\n\n"
        L"PCL UL 需要它才能启动。是否现在自动下载并安装？\n\n"
        L"下载约 70 MB，安装时会弹出 UAC 授权窗口，请点“是”。",
        L"PCL UL · 运行环境", MB_YESNO | MB_ICONQUESTION | MB_TOPMOST);
    if (answer != IDYES) {
        open_download_page();
        return 0;
    }

    wchar_t temp[MAX_PATH], installer[MAX_PATH];
    GetTempPathW(MAX_PATH, temp);
#if defined(__aarch64__)
    _snwprintf(installer, MAX_PATH, L"%sPCLUL-dotnet10-desktop-arm64.exe", temp);
    const wchar_t* url = L"https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-arm64.exe";
    const wchar_t* arch_name = L"ARM64";
#else
    _snwprintf(installer, MAX_PATH, L"%sPCLUL-dotnet10-desktop-x64.exe", temp);
    const wchar_t* url = L"https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe";
    const wchar_t* arch_name = L"x64";
#endif

    wchar_t detail[256];
    _snwprintf(detail, 256, L"版本：.NET 10 Desktop Runtime（%s）\n来源：微软官方 aka.ms 直链", arch_name);
    open_status_window(L"正在下载 .NET 10 桌面运行时…", detail);

    g_downloaded = 0;
    g_total = 0;
    if (!http_download(url, installer)) {
        close_status_window();
        if (InterlockedCompareExchange(&g_abort, 0, 0) == 0) {
            wchar_t msg[512];
            _snwprintf(msg, 512, L"下载失败。\n\n请检查网络后重试，或手动下载安装：\nhttps://dotnet.microsoft.com/download/dotnet/10.0");
            MessageBoxW(NULL, msg, L"PCL UL · 运行环境", MB_ICONERROR);
            open_download_page();
        }
        return 1;
    }
    close_status_window();

    wchar_t text[256];
    _snwprintf(text, 256, L"正在安装 .NET 10 桌面运行时…\n\n如果弹出 UAC 授权窗口，请点“是”。\n安装完成后会自动启动 PCL UL。");
    open_status_window(L"正在安装 .NET 10 桌面运行时…", text);

    DWORD exit_code = 0;
    if (!run_installer(installer, &exit_code)) {
        close_status_window();
        if (exit_code == ERROR_CANCELLED) {
            MessageBoxW(NULL, L"已取消安装。PCL UL 需要 .NET 10 桌面运行时才能启动。",
                        L"PCL UL · 运行环境", MB_ICONWARNING);
        } else {
            open_download_page();
        }
        return 1;
    }
    close_status_window();

    if (!has_dotnet10_desktop()) {
        wchar_t msg[512];
        _snwprintf(msg, 512, L"安装程序已结束（退出码 %lu），但仍未检测到 .NET 10 桌面运行时。\n\n"
                   L"如果刚安装完成，请重启电脑后重试；也可以手动安装：\n"
                   L"https://dotnet.microsoft.com/download/dotnet/10.0",
                   (unsigned long)exit_code);
        MessageBoxW(NULL, msg, L"PCL UL · 运行环境", MB_ICONERROR);
        open_download_page();
        return 1;
    }

    wchar_t app[MAX_PATH];
    if (!extract_and_launch(app, MAX_PATH)) {
        MessageBoxW(NULL, L"内置启动器解压失败，文件可能已损坏。", L"PCL UL", MB_ICONERROR);
        return 1;
    }
    ShellExecuteW(NULL, L"open", app, NULL, NULL, SW_SHOWNORMAL);
    return 0;
}

int WINAPI WinMain(HINSTANCE hInstance, HINSTANCE hPrev, LPSTR cmd, int show) {
    (void)hPrev; (void)cmd; (void)show;
    g_inst = hInstance;
    return boot();
}

