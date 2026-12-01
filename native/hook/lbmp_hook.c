/*
 * LaunchBox Monitor Picker - window creation hook.
 *
 * Loaded by Windows into GUI processes through a global WH_CBT hook (installed by lbmp_hookhost while
 * a game is starting/running). It does nothing at all unless the process carries the
 * LBMP_GAME_RECT environment variable, which only the processes LaunchBox starts for a routed game
 * inherit (the LaunchBox plugin sets it just before the launch). In those processes:
 *
 *   1. HCBT_CREATEWND: every top-level window is created on the game monitor (its CREATESTRUCT
 *      position is rewritten before the window exists), so it is never shown anywhere else.
 *   2. The window is subclassed: WM_WINDOWPOSCHANGING keeps it on the game monitor if the program
 *      later tries to move it elsewhere (for example SDL re-centring on the primary display).
 *   3. Display-mode calls are redirected to the game monitor: ChangeDisplaySettings(A/W/ExA/ExW) with
 *      no device name (= primary display) go to the game monitor instead, and EnumDisplaySettings for
 *      the primary display report the game monitor's modes. So an emulator's own fullscreen
 *      (SDL 1.2 DOSBox uses the primary display) happens on the game monitor, and the main
 *      screen's resolution is never changed. GetSystemMetrics(SM_CX/CYSCREEN), which programs use
 *      for "the desktop size" (primary display), reports the game monitor's size too.
 *
 * Console windows: eXo games start from .bat files, so Windows opens a console for them. On current
 * Windows that window belongs to Windows Terminal (or conhost/OpenConsole), a separate process that
 * does not inherit the game's environment. While a game is launching, the app publishes the game
 * monitor in a named shared-memory block (Local\LBMP_LaunchTarget) with an expiry time; in console
 * host processes this DLL places windows created before that expiry on the game monitor as well.
 *
 * Environment (set by the plugin from the helper app's reply):
 *   LBMP_GAME_RECT    "x,y,width,height"  game monitor bounds in virtual-screen pixels
 *   LBMP_GAME_DEVICE  "\\.\DISPLAYn"      game monitor GDI device name (for mode redirection)
 */
#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#define MAX_TRACKED 32

/* An import to redirect: function name and replacement. */
typedef struct { const char *name; void *hook; } Redirect;
static void PatchModuleImports(HMODULE module, const char *fromDll, const Redirect *redirects, int count);

static BOOL g_active;
static BOOL g_consoleHost;
/* Game timing measurements (game-timing.log): only when the user turned them on in Settings, which
   makes the app add LBMP_DIAGNOSTICS=1 to the game's environment. Off: none of the measuring
   redirects are installed and nothing is written. */
static BOOL g_diagnostics;

/* Layout of the shared block the app writes (keep in sync with LaunchTargetPublisher.cs). */
#pragma pack(push, 4)
typedef struct
{
    DWORD magic;          /* 'LBMP' */
    LONG x, y, width, height;
    ULONGLONG expiresTick; /* GetTickCount64() value after which the block is ignored */
} LaunchTarget;
#pragma pack(pop)
#define LAUNCH_TARGET_MAGIC 0x504D424C
static RECT g_target;
static WCHAR g_deviceW[32];
static CHAR g_deviceA[32];

static HWND g_hwnd[MAX_TRACKED];
static WNDPROC g_orig[MAX_TRACKED];
static BOOL g_unicode[MAX_TRACKED];
static CRITICAL_SECTION g_lock;

/* ---------------------------------------------------------------- helpers */

static int ParseInt(const WCHAR **p, int *out)
{
    int sign = 1, value = 0, digits = 0;
    while (**p == L' ') (*p)++;
    if (**p == L'-') { sign = -1; (*p)++; }
    while (**p >= L'0' && **p <= L'9') { value = value * 10 + (**p - L'0'); (*p)++; digits++; }
    *out = sign * value;
    return digits > 0;
}

static BOOL ReadConfiguration(void)
{
    WCHAR buffer[96];
    DWORD n = GetEnvironmentVariableW(L"LBMP_GAME_RECT", buffer, 96);
    const WCHAR *p = buffer;
    int x, y, w, h;
    if (n == 0 || n >= 96) return FALSE;
    if (!ParseInt(&p, &x) || *p++ != L',' || !ParseInt(&p, &y) || *p++ != L',' ||
        !ParseInt(&p, &w) || *p++ != L',' || !ParseInt(&p, &h) || w <= 0 || h <= 0)
        return FALSE;
    g_target.left = x; g_target.top = y; g_target.right = x + w; g_target.bottom = y + h;

    n = GetEnvironmentVariableW(L"LBMP_GAME_DEVICE", g_deviceW, 32);
    if (n == 0 || n >= 32) g_deviceW[0] = 0;
    WideCharToMultiByte(CP_ACP, 0, g_deviceW, -1, g_deviceA, 32, NULL, NULL);
    g_diagnostics = GetEnvironmentVariableW(L"LBMP_DIAGNOSTICS", buffer, 96) == 1 && buffer[0] == L'1';
    return TRUE;
}

static BOOL IsConsoleHost(void)
{
    WCHAR path[MAX_PATH];
    const WCHAR *name;
    DWORD n = GetModuleFileNameW(NULL, path, MAX_PATH);
    if (n == 0 || n >= MAX_PATH) return FALSE;
    name = path + n;
    while (name > path && name[-1] != L'\\') name--;
    return lstrcmpiW(name, L"WindowsTerminal.exe") == 0 || lstrcmpiW(name, L"OpenConsole.exe") == 0 ||
           lstrcmpiW(name, L"conhost.exe") == 0;
}

/* Is a game session still running (the app keeps the shared block open for the whole session)? */
static BOOL GameSessionActive(void)
{
    HANDLE mapping = OpenFileMappingW(FILE_MAP_READ, FALSE, L"Local\\LBMP_LaunchTarget");
    if (mapping == NULL) return FALSE;
    CloseHandle(mapping);
    return TRUE;
}

/* In a console host: is a game launching right now? If so, use its monitor as the target. */
static BOOL ReadLaunchTarget(void)
{
    BOOL found = FALSE;
    HANDLE mapping = OpenFileMappingW(FILE_MAP_READ, FALSE, L"Local\\LBMP_LaunchTarget");
    if (mapping == NULL) return FALSE;
    {
        const LaunchTarget *t = (const LaunchTarget *)MapViewOfFile(mapping, FILE_MAP_READ, 0, 0, sizeof(LaunchTarget));
        if (t != NULL)
        {
            if (t->magic == LAUNCH_TARGET_MAGIC && t->width > 0 && t->height > 0 && GetTickCount64() < t->expiresTick)
            {
                g_target.left = t->x; g_target.top = t->y;
                g_target.right = t->x + t->width; g_target.bottom = t->y + t->height;
                found = TRUE;
            }
            UnmapViewOfFile(t);
        }
    }
    CloseHandle(mapping);
    return found;
}

static int TargetWidth(void) { return g_target.right - g_target.left; }
static int TargetHeight(void) { return g_target.bottom - g_target.top; }

/* Position for a window of the given size: centred on the game monitor (top-left if it is larger). */
static void PlaceOnTarget(int cx, int cy, int *x, int *y)
{
    int dx = TargetWidth() - cx, dy = TargetHeight() - cy;
    *x = g_target.left + (dx > 0 ? dx / 2 : 0);
    *y = g_target.top + (dy > 0 ? dy / 2 : 0);
}

/* Entirely on the game monitor (a maximized window's invisible border may overhang slightly). */
static BOOL InsideTarget(int x, int y, int cx, int cy)
{
    const int slack = 16;
    return x >= g_target.left - slack && y >= g_target.top - slack &&
           x + cx <= g_target.right + slack && y + cy <= g_target.bottom + slack;
}

/* Shrinks a size to the game monitor, then centres it there if it is not already entirely on it. */
static BOOL FitToTarget(int *x, int *y, int *cx, int *cy)
{
    BOOL resized = FALSE;
    if (*cx > TargetWidth()) { *cx = TargetWidth(); resized = TRUE; }
    if (*cy > TargetHeight()) { *cy = TargetHeight(); resized = TRUE; }
    if (resized || !InsideTarget(*x, *y, *cx, *cy)) PlaceOnTarget(*cx, *cy, x, y);
    return resized;
}

/* ---------------------------------------------------------------- subclass */

static int FindTracked(HWND hwnd)
{
    int i;
    for (i = 0; i < MAX_TRACKED; i++) if (g_hwnd[i] == hwnd) return i;
    return -1;
}

static LRESULT CALLBACK GuardProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam)
{
    WNDPROC orig;
    BOOL unicode;
    int i;

    EnterCriticalSection(&g_lock);
    i = FindTracked(hwnd);
    orig = i >= 0 ? g_orig[i] : NULL;
    unicode = i >= 0 ? g_unicode[i] : TRUE;
    if (msg == WM_NCDESTROY && i >= 0) g_hwnd[i] = NULL;
    LeaveCriticalSection(&g_lock);

    /* Console hosts (Windows Terminal) outlive the game: only guard while the game session runs. */
    if (msg == WM_WINDOWPOSCHANGING && lParam != 0 && (!g_consoleHost || GameSessionActive()))
    {
        WINDOWPOS *pos = (WINDOWPOS *)lParam;
        /* Minimized windows are normally parked off-screen at -32000, but some (tool windows such as
           ConPTY's console placeholder) are parked at the primary display's bottom-left corner.
           Keep every minimized window of the game off all screens. */
        if (IsIconic(hwnd) && !(pos->flags & SWP_NOMOVE) && (pos->x > -30000 || pos->y > -30000))
        {
            pos->x = -32000;
            pos->y = -32000;
        }
        else if (!IsIconic(hwnd) && !IsZoomed(hwnd) && pos->x > -30000 && pos->y > -30000 &&
            (pos->flags & (SWP_NOMOVE | SWP_NOSIZE)) != (SWP_NOMOVE | SWP_NOSIZE))
        {
            RECT r;
            int x = pos->x, y = pos->y, cx = pos->cx, cy = pos->cy;
            GetWindowRect(hwnd, &r);
            if (pos->flags & SWP_NOMOVE) { x = r.left; y = r.top; }
            if (pos->flags & SWP_NOSIZE) { cx = r.right - r.left; cy = r.bottom - r.top; }

            if (!InsideTarget(x, y, cx, cy) || cx > TargetWidth() || cy > TargetHeight())
            {
                if (FitToTarget(&x, &y, &cx, &cy)) { pos->cx = cx; pos->cy = cy; pos->flags &= ~SWP_NOSIZE; }
                pos->x = x;
                pos->y = y;
                pos->flags &= ~SWP_NOMOVE;
            }
        }
    }

    if (orig == NULL) return unicode ? DefWindowProcW(hwnd, msg, wParam, lParam) : DefWindowProcA(hwnd, msg, wParam, lParam);
    return unicode ? CallWindowProcW(orig, hwnd, msg, wParam, lParam) : CallWindowProcA(orig, hwnd, msg, wParam, lParam);
}

static void Track(HWND hwnd)
{
    int i;
    static LONG pinned = 0;
    BOOL unicode = IsWindowUnicode(hwnd);

    /* The subclass procedure lives in this DLL. Windows unloads hook DLLs when the hook is removed,
       which would leave the window calling freed code, so pin the DLL in this process for its lifetime. */
    if (InterlockedExchange(&pinned, 1) == 0)
    {
        HMODULE self;
        GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN, (LPCWSTR)(void *)GuardProc, &self);
    }

    EnterCriticalSection(&g_lock);
    if (FindTracked(hwnd) < 0)
    {
        for (i = 0; i < MAX_TRACKED; i++)
        {
            if (g_hwnd[i] == NULL)
            {
                g_hwnd[i] = hwnd;
                g_unicode[i] = unicode;
                g_orig[i] = unicode
                    ? (WNDPROC)SetWindowLongPtrW(hwnd, GWLP_WNDPROC, (LONG_PTR)GuardProc)
                    : (WNDPROC)SetWindowLongPtrA(hwnd, GWLP_WNDPROC, (LONG_PTR)GuardProc);
                break;
            }
        }
    }
    LeaveCriticalSection(&g_lock);
}

/* ---------------------------------------------------------------- display-mode redirection (IAT) */

typedef LONG (WINAPI *ChangeDisplaySettingsA_t)(DEVMODEA *, DWORD);
typedef LONG (WINAPI *ChangeDisplaySettingsW_t)(DEVMODEW *, DWORD);
typedef LONG (WINAPI *ChangeDisplaySettingsExA_t)(LPCSTR, DEVMODEA *, HWND, DWORD, LPVOID);
typedef LONG (WINAPI *ChangeDisplaySettingsExW_t)(LPCWSTR, DEVMODEW *, HWND, DWORD, LPVOID);
typedef BOOL (WINAPI *EnumDisplaySettingsA_t)(LPCSTR, DWORD, DEVMODEA *);
typedef BOOL (WINAPI *EnumDisplaySettingsW_t)(LPCWSTR, DWORD, DEVMODEW *);

static ChangeDisplaySettingsExA_t RealChangeExA;
static ChangeDisplaySettingsExW_t RealChangeExW;
static EnumDisplaySettingsA_t RealEnumA;
static EnumDisplaySettingsW_t RealEnumW;

static LPCSTR RedirectA(LPCSTR device) { return (device == NULL || device[0] == 0) && g_deviceA[0] ? g_deviceA : device; }
/* (Without LBMP_GAME_DEVICE these leave the call unchanged.) */
static LPCWSTR RedirectW(LPCWSTR device) { return (device == NULL || device[0] == 0) && g_deviceW[0] ? g_deviceW : device; }

static void InvalidateScreenSize(void);
static LONG WINAPI HookChangeA(DEVMODEA *mode, DWORD flags) { InvalidateScreenSize(); return RealChangeExA(RedirectA(NULL), mode, NULL, flags, NULL); }
static LONG WINAPI HookChangeW(DEVMODEW *mode, DWORD flags) { InvalidateScreenSize(); return RealChangeExW(RedirectW(NULL), mode, NULL, flags, NULL); }
static LONG WINAPI HookChangeExA(LPCSTR d, DEVMODEA *m, HWND h, DWORD f, LPVOID p) { InvalidateScreenSize(); return RealChangeExA(RedirectA(d), m, h, f, p); }
static LONG WINAPI HookChangeExW(LPCWSTR d, DEVMODEW *m, HWND h, DWORD f, LPVOID p) { InvalidateScreenSize(); return RealChangeExW(RedirectW(d), m, h, f, p); }
static volatile LONG g_modeLookups;
static BOOL WINAPI HookEnumA(LPCSTR d, DWORD i, DEVMODEA *m) { InterlockedIncrement(&g_modeLookups); return RealEnumA(RedirectA(d), i, m); }
static BOOL WINAPI HookEnumW(LPCWSTR d, DWORD i, DEVMODEW *m) { InterlockedIncrement(&g_modeLookups); return RealEnumW(RedirectW(d), i, m); }

/* "How big is the screen?" means the primary display to Windows; answer with the game monitor's
   current size. DOSBox 0.74 uses this for fullresolution=desktop (0x0), which eXo configures.

   The answer is cached. Reading a monitor's current mode goes to the graphics driver and can take
   milliseconds with several monitors connected, while programs ask for the screen size often (SDL
   and DOSBox do, during play): asking the driver every time stalled DOSBox, heard as stuttering
   music and seen as uneven game speed. The cache is refreshed after a mode change made through this
   hook, and at most every 2 seconds otherwise. */
static volatile LONG g_screenQueries, g_driverLookups, g_slowLookups, g_worstLookupUs;
static int g_cachedScreenW, g_cachedScreenH;
static volatile LONGLONG g_screenCachedAt; /* GetTickCount64() value; 0 = not cached */

static void InvalidateScreenSize(void) { InterlockedExchange64(&g_screenCachedAt, 0); }

static int WINAPI HookGetSystemMetrics(int index)
{
    if (index == SM_CXSCREEN || index == SM_CYSCREEN)
    {
        ULONGLONG now = GetTickCount64();
        LONGLONG cachedAt = InterlockedCompareExchange64(&g_screenCachedAt, 0, 0); /* atomic read, also on x86 */
        InterlockedIncrement(&g_screenQueries);
        if (cachedAt == 0 || now - (ULONGLONG)cachedAt > 2000)
        {
            DEVMODEW mode;
            LARGE_INTEGER before, after, freq;
            LONG micros;
            ZeroMemory(&mode, sizeof(mode));
            mode.dmSize = sizeof(mode);
            QueryPerformanceCounter(&before);
            if (RealEnumW(g_deviceW, ENUM_CURRENT_SETTINGS, &mode))
            {
                g_cachedScreenW = (int)mode.dmPelsWidth;
                g_cachedScreenH = (int)mode.dmPelsHeight;
            }
            else
            {
                g_cachedScreenW = TargetWidth();
                g_cachedScreenH = TargetHeight();
            }
            QueryPerformanceCounter(&after);
            QueryPerformanceFrequency(&freq);
            micros = (LONG)((after.QuadPart - before.QuadPart) * 1000000 / freq.QuadPart);
            InterlockedIncrement(&g_driverLookups);
            if (micros > 2000) InterlockedIncrement(&g_slowLookups);
            if (micros > g_worstLookupUs) InterlockedExchange(&g_worstLookupUs, micros);
            InterlockedExchange64(&g_screenCachedAt, (LONGLONG)(now == 0 ? 1 : now));
        }
        return index == SM_CXSCREEN ? g_cachedScreenW : g_cachedScreenH;
    }

    return GetSystemMetrics(index);
}

/* ---------------------------------------------------------------- window-move redirection (IAT) */

typedef BOOL (WINAPI *SetWindowPos_t)(HWND, HWND, int, int, int, int, UINT);
typedef BOOL (WINAPI *MoveWindow_t)(HWND, int, int, int, int, BOOL);
static SetWindowPos_t RealSetWindowPos;
static MoveWindow_t RealMoveWindow;

/* Set while the program believes it is fullscreen (its SDL 1.2 fullscreen request became a borderless
   window, see below). Real fullscreen windows are topmost and cover the taskbar; SDL 1.2 instead makes
   a windowed window HWND_NOTOPMOST on every video mode change, which lets the taskbar back on top. */
static volatile LONG g_believesFullscreen;

/* Top-level, not minimized or maximized: the windows the game monitor rule applies to. */
static BOOL IsGuardedWindow(HWND hwnd)
{
    LONG_PTR style;
    if (hwnd == NULL || GetAncestor(hwnd, GA_ROOT) != hwnd) return FALSE;
    style = GetWindowLongPtrW(hwnd, GWL_STYLE);
    return !(style & WS_CHILD) && !IsIconic(hwnd) && !IsZoomed(hwnd);
}

/* Every SetWindowPos the game makes on its own top-level windows is checked first: a window that
   would end up (partly) outside the game monitor is moved, and if necessary shrunk, onto it. Unlike
   subclassing, this works with SDL 2, which replaces window procedures after creation. */
static BOOL WINAPI HookSetWindowPos(HWND hwnd, HWND after, int x, int y, int cx, int cy, UINT flags)
{
    if ((flags & (SWP_NOMOVE | SWP_NOSIZE)) != (SWP_NOMOVE | SWP_NOSIZE) && IsGuardedWindow(hwnd))
    {
        RECT r;
        int fx = x, fy = y, fcx = cx, fcy = cy;
        GetWindowRect(hwnd, &r);
        if (flags & SWP_NOMOVE) { fx = r.left; fy = r.top; }
        if (flags & SWP_NOSIZE) { fcx = r.right - r.left; fcy = r.bottom - r.top; }
        if (!InsideTarget(fx, fy, fcx, fcy) || fcx > TargetWidth() || fcy > TargetHeight())
        {
            if (FitToTarget(&fx, &fy, &fcx, &fcy)) flags &= ~SWP_NOSIZE;
            flags &= ~SWP_NOMOVE;
            x = fx; y = fy; cx = fcx; cy = fcy;
        }
    }

    if (g_believesFullscreen && after == HWND_NOTOPMOST && !(flags & SWP_NOZORDER) && IsGuardedWindow(hwnd))
        after = HWND_TOPMOST;

    return RealSetWindowPos(hwnd, after, x, y, cx, cy, flags);
}

static BOOL WINAPI HookMoveWindow(HWND hwnd, int x, int y, int cx, int cy, BOOL repaint)
{
    if (IsGuardedWindow(hwnd) && (!InsideTarget(x, y, cx, cy) || cx > TargetWidth() || cy > TargetHeight()))
        FitToTarget(&x, &y, &cx, &cy);
    return RealMoveWindow(hwnd, x, y, cx, cy, repaint);
}

/* ---------------------------------------------------------------- window creation (IAT) */

/* Where a new top-level window of the game is created: on the game monitor, shrunk to fit. Used by
   the CBT hook and by the CreateWindowEx redirection below. */
static void PlaceNewWindow(DWORD style, HWND parent, int *x, int *y, int *cx, int *cy)
{
    int px, py, pcx, pcy;
    if ((style & WS_CHILD) || parent == HWND_MESSAGE) return;
    px = *x == CW_USEDEFAULT ? g_target.left : *x;
    py = *y == CW_USEDEFAULT ? g_target.top : *y;
    pcx = *cx == CW_USEDEFAULT ? TargetWidth() * 3 / 4 : *cx;
    pcy = *cy == CW_USEDEFAULT ? TargetHeight() * 3 / 4 : *cy;
    /* Windows created at 0x0 and sized later (SDL does this) are placed at the monitor's corner. */
    if (pcx <= 0 || pcy <= 0) { px = g_target.left; py = g_target.top; }
    else FitToTarget(&px, &py, &pcx, &pcy);
    *x = px; *y = py;
    if (*cx == CW_USEDEFAULT || *cx > pcx) *cx = pcx;
    if (*cy == CW_USEDEFAULT || *cy > pcy) *cy = pcy;
}

/* Once the game's process has this DLL, it places its own new windows: the app removes the global
   hook as soon as the game is on the game monitor (a global hook makes Windows route every input
   event of programs of the other bitness through the hook host, which stalls them, for example
   32-bit DOSBox's audio), and windows the game creates later still open on the game monitor. */
typedef HWND (WINAPI *CreateWindowExA_t)(DWORD, LPCSTR, LPCSTR, DWORD, int, int, int, int, HWND, HMENU, HINSTANCE, LPVOID);
typedef HWND (WINAPI *CreateWindowExW_t)(DWORD, LPCWSTR, LPCWSTR, DWORD, int, int, int, int, HWND, HMENU, HINSTANCE, LPVOID);
static CreateWindowExA_t RealCreateWindowExA;
static CreateWindowExW_t RealCreateWindowExW;

static HWND WINAPI HookCreateWindowExA(DWORD ex, LPCSTR cls, LPCSTR name, DWORD style, int x, int y, int cx, int cy, HWND parent, HMENU menu, HINSTANCE inst, LPVOID param)
{
    PlaceNewWindow(style, parent, &x, &y, &cx, &cy);
    return RealCreateWindowExA(ex, cls, name, style, x, y, cx, cy, parent, menu, inst, param);
}

static HWND WINAPI HookCreateWindowExW(DWORD ex, LPCWSTR cls, LPCWSTR name, DWORD style, int x, int y, int cx, int cy, HWND parent, HMENU menu, HINSTANCE inst, LPVOID param)
{
    PlaceNewWindow(style, parent, &x, &y, &cx, &cy);
    return RealCreateWindowExW(ex, cls, name, style, x, y, cx, cy, parent, menu, inst, param);
}

/* ---------------------------------------------------------------- SDL 1.2 OpenGL: vsync and frame timing */

/* DOSBox emulates, mixes its sound and draws on one thread. With vsync on, every SDL_GL_SwapBuffers
   waits for the monitor's next refresh (up to ~12 ms at 85 Hz), which holds up emulation and sound:
   with eXo's small sound buffers that is heard as stutter and seen as hitching. The window is always
   composed by Windows (see the one-pixel rule below), so turning vsync off cannot tear.

   The frame timing of the game is also written to game-timing.log in the app's log folder every
   10 seconds (frames, worst gap between frames, gaps over 25 ms, time spent waiting in SwapBuffers),
   so hitches can be measured instead of guessed. */
typedef void (__cdecl *SDL_GL_SwapBuffers_t)(void);
typedef BOOL (WINAPI *wglSwapIntervalEXT_t)(int);
typedef PROC (WINAPI *wglGetProcAddress_t)(LPCSTR);
static SDL_GL_SwapBuffers_t RealSdlGlSwapBuffers;
static LONG g_vsyncOffResult = -1; /* -1 not tried, 0 failed, 1 done */

static LARGE_INTEGER g_freq, g_lastFrame, g_windowStart;
static LONG g_frames, g_hitches;
static double g_worstGapMs, g_waitMs, g_worstWaitMs;

static void TurnVsyncOff(void)
{
    HMODULE gl = GetModuleHandleW(L"opengl32.dll");
    wglGetProcAddress_t getProc;
    wglSwapIntervalEXT_t swapInterval;
    if (gl == NULL) return;
    getProc = (wglGetProcAddress_t)GetProcAddress(gl, "wglGetProcAddress");
    swapInterval = getProc != NULL ? (wglSwapIntervalEXT_t)getProc("wglSwapIntervalEXT") : NULL;
    InterlockedExchange(&g_vsyncOffResult, swapInterval != NULL && swapInterval(0) ? 1 : 0);
}

static void AppendTimingLog(const WCHAR *line)
{
    WCHAR path[MAX_PATH];
    char utf8[3300];
    HANDLE file;
    DWORD length, written;
    if (!GetEnvironmentVariableW(L"APPDATA", path, MAX_PATH - 80)) return;
    lstrcatW(path, L"\\LaunchBoxMonitorPicker\\logs\\game-timing.log");
    length = (DWORD)WideCharToMultiByte(CP_UTF8, 0, line, -1, utf8, sizeof(utf8), NULL, NULL);
    if (length == 0) return;
    file = CreateFileW(path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
    if (file == INVALID_HANDLE_VALUE) return;
    WriteFile(file, utf8, length - 1, &written, NULL);
    CloseHandle(file);
}

static void WriteTimingLine(double seconds)
{
    WCHAR path[MAX_PATH], line[400];
    char utf8[800];
    HANDLE file;
    DWORD length, written;
    SYSTEMTIME now;
    if (!GetEnvironmentVariableW(L"APPDATA", path, MAX_PATH - 80)) return;
    lstrcatW(path, L"\\LaunchBoxMonitorPicker\\logs\\game-timing.log");
    GetLocalTime(&now);
    /* wsprintf has no %f: whole milliseconds and tenths are enough. */
    wsprintfW(line, L"%04d-%02d-%02d %02d:%02d:%02d pid %lu: %ld frames in %d s (%d fps), worst gap %d ms, gaps over 25 ms: %ld, waiting for the screen: avg %d.%d ms, worst %d ms, vsync %s\r\n",
        now.wYear, now.wMonth, now.wDay, now.wHour, now.wMinute, now.wSecond, GetCurrentProcessId(),
        g_frames, (int)seconds, (int)(g_frames / seconds + 0.5), (int)(g_worstGapMs + 0.5), g_hitches,
        g_frames ? (int)(g_waitMs / g_frames) : 0, g_frames ? (int)(g_waitMs * 10 / g_frames) % 10 : 0, (int)(g_worstWaitMs + 0.5),
        g_vsyncOffResult == 1 ? L"off" : g_vsyncOffResult == 0 ? L"could not be changed" : L"unchanged");
    length = (DWORD)WideCharToMultiByte(CP_UTF8, 0, line, -1, utf8, sizeof(utf8), NULL, NULL);
    if (length == 0) return;
    file = CreateFileW(path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
    if (file == INVALID_HANDLE_VALUE) return;
    WriteFile(file, utf8, length - 1, &written, NULL);
    CloseHandle(file);
}

static void __cdecl HookSdlGlSwapBuffers(void)
{
    LARGE_INTEGER before, after;
    double gapMs, waitMs, windowSeconds;
    QueryPerformanceCounter(&before);
    RealSdlGlSwapBuffers();
    QueryPerformanceCounter(&after);

    if (g_freq.QuadPart == 0) QueryPerformanceFrequency(&g_freq);
    if (g_lastFrame.QuadPart == 0) { g_windowStart = before; g_lastFrame = before; return; }
    gapMs = (before.QuadPart - g_lastFrame.QuadPart) * 1000.0 / g_freq.QuadPart;
    waitMs = (after.QuadPart - before.QuadPart) * 1000.0 / g_freq.QuadPart;
    g_lastFrame = before;
    g_frames++;
    g_waitMs += waitMs;
    if (waitMs > g_worstWaitMs) g_worstWaitMs = waitMs;
    if (gapMs > g_worstGapMs) g_worstGapMs = gapMs;
    if (gapMs > 25.0) g_hitches++;

    windowSeconds = (after.QuadPart - g_windowStart.QuadPart) / (double)g_freq.QuadPart;
    if (windowSeconds >= 10.0)
    {
        WriteTimingLine(windowSeconds);
        g_windowStart = after; g_frames = 0; g_hitches = 0; g_worstGapMs = 0; g_waitMs = 0; g_worstWaitMs = 0;
    }
}

/* ---------------------------------------------------------------- DirectInput mouse: behave like fullscreen */

/* SDL 1.2's DirectX driver reads the mouse through DirectInput. In fullscreen it takes the mouse
   exclusively; as a window (which is what a game on the game monitor is) it shares it. Shared,
   DirectInput's low-level mouse hook runs on the game's main thread for every mouse event (hundreds
   per second) and hands each one on to every other program's mouse hook (docks, overlays, utilities),
   waiting for each to answer. Measured with the stall sampler: up to ~120 ms freezes of DOSBox, heard
   as stuttering music and seen as uneven game speed.

   While the game has focus, mouse events are no longer handed on from DirectInput's hook, exactly
   as in exclusive fullscreen; Windows still moves the cursor and the game still gets every event.
   Keyboard events and everything while the game is in the background are passed on as usual. */
typedef LRESULT (WINAPI *CallNextHookEx_t)(HHOOK, int, WPARAM, LPARAM);
static CallNextHookEx_t RealCallNextHookEx;
static volatile LONG g_mouseEventsKept, g_mouseEventsPassed;
static LONG g_directInputPatched;

static BOOL GameHasFocus(void)
{
    DWORD pid = 0;
    HWND foreground = GetForegroundWindow();
    if (foreground == NULL) return FALSE;
    GetWindowThreadProcessId(foreground, &pid);
    return pid == GetCurrentProcessId();
}

static LRESULT WINAPI HookDirectInputCallNextHookEx(HHOOK hook, int code, WPARAM wParam, LPARAM lParam)
{
    if (code == HC_ACTION && wParam >= WM_MOUSEFIRST && wParam <= WM_MOUSELAST && GameHasFocus())
    {
        InterlockedIncrement(&g_mouseEventsKept);
        return 0;
    }
    if (code == HC_ACTION && wParam >= WM_MOUSEFIRST && wParam <= WM_MOUSELAST) InterlockedIncrement(&g_mouseEventsPassed);
    return RealCallNextHookEx(hook, code, wParam, lParam);
}

/* DirectInput may load before or after this DLL arrives: called once at arrival and then from the
   game's input checks until it is found. */
static void PatchDirectInput(void)
{
    static const Redirect redirect[] = { { "CallNextHookEx", (void *)HookDirectInputCallNextHookEx } };
    HMODULE dinput = GetModuleHandleW(L"dinput.dll"), dinput8 = GetModuleHandleW(L"dinput8.dll");
    if (dinput == NULL && dinput8 == NULL) return;
    if (InterlockedExchange(&g_directInputPatched, 1) != 0) return;
    if (RealCallNextHookEx == NULL)
        RealCallNextHookEx = (CallNextHookEx_t)GetProcAddress(GetModuleHandleW(L"user32.dll"), "CallNextHookEx");
    if (RealCallNextHookEx == NULL) return;
    if (dinput != NULL) PatchModuleImports(dinput, "user32.dll", redirect, 1);
    if (dinput8 != NULL) PatchModuleImports(dinput8, "user32.dll", redirect, 1);
}

/* ---------------------------------------------------------------- window message timing (diagnostics) */

/* SDL 1.2 pumps window messages with PeekMessage/GetMessage + DispatchMessage. Messages sent by other
   threads are handled inside Peek/GetMessage; posted ones inside DispatchMessage. Any call over 5 ms
   is recorded with the message it returned or handled, so the slow message can be identified. */
typedef BOOL (WINAPI *PeekMessage_t)(LPMSG, HWND, UINT, UINT, UINT);
typedef BOOL (WINAPI *GetMessage_t)(LPMSG, HWND, UINT, UINT);
typedef LRESULT (WINAPI *DispatchMessage_t)(const MSG *);
static PeekMessage_t RealPeekMessageA, RealPeekMessageW;
static GetMessage_t RealGetMessageA, RealGetMessageW;
static DispatchMessage_t RealDispatchMessageA, RealDispatchMessageW;

#define MSG_SLOTS 24
/* kind: 'P' = inside PeekMessage, 'G' = inside GetMessage, 'D' = DispatchMessage. Every call is
   counted (not only slow ones): many quick messages can add up to a long stall too. */
static char g_msgKind[MSG_SLOTS];
static UINT g_msgId[MSG_SLOTS];
static LONG g_msgCount[MSG_SLOTS];
static LONGLONG g_msgTotalUs[MSG_SLOTS], g_msgWorstUs[MSG_SLOTS];
static LONG g_peekCalls, g_getCalls, g_dispatchCalls;
static LARGE_INTEGER g_msgFreq;

static LONGLONG MicrosSince(LARGE_INTEGER before)
{
    LARGE_INTEGER after;
    QueryPerformanceCounter(&after);
    if (g_msgFreq.QuadPart == 0) QueryPerformanceFrequency(&g_msgFreq);
    return (after.QuadPart - before.QuadPart) * 1000000 / g_msgFreq.QuadPart;
}

static void RecordMessage(char kind, UINT message, LONGLONG us)
{
    int i;
    for (i = 0; i < MSG_SLOTS; i++)
    {
        if (g_msgCount[i] == 0) { g_msgKind[i] = kind; g_msgId[i] = message; }
        if (g_msgKind[i] == kind && g_msgId[i] == message)
        {
            g_msgCount[i]++;
            g_msgTotalUs[i] += us;
            if (us > g_msgWorstUs[i]) g_msgWorstUs[i] = us;
            return;
        }
    }
}

static BOOL WINAPI HookPeekMessageA(LPMSG m, HWND h, UINT a, UINT b, UINT r)
{
    LARGE_INTEGER t; BOOL got;
    QueryPerformanceCounter(&t);
    got = RealPeekMessageA(m, h, a, b, r);
    g_peekCalls++;
    RecordMessage('P', got ? m->message : 0xFFFF, MicrosSince(t));
    return got;
}

static BOOL WINAPI HookPeekMessageW(LPMSG m, HWND h, UINT a, UINT b, UINT r)
{
    LARGE_INTEGER t; BOOL got;
    QueryPerformanceCounter(&t);
    got = RealPeekMessageW(m, h, a, b, r);
    g_peekCalls++;
    RecordMessage('P', got ? m->message : 0xFFFF, MicrosSince(t));
    return got;
}

static BOOL WINAPI HookGetMessageA(LPMSG m, HWND h, UINT a, UINT b)
{
    LARGE_INTEGER t; BOOL got;
    QueryPerformanceCounter(&t);
    got = RealGetMessageA(m, h, a, b);
    g_getCalls++;
    RecordMessage('G', got > 0 ? m->message : 0xFFFF, MicrosSince(t));
    return got;
}

static BOOL WINAPI HookGetMessageW(LPMSG m, HWND h, UINT a, UINT b)
{
    LARGE_INTEGER t; BOOL got;
    QueryPerformanceCounter(&t);
    got = RealGetMessageW(m, h, a, b);
    g_getCalls++;
    RecordMessage('G', got > 0 ? m->message : 0xFFFF, MicrosSince(t));
    return got;
}

static LRESULT WINAPI HookDispatchMessageA(const MSG *m)
{
    LARGE_INTEGER t; LRESULT r;
    QueryPerformanceCounter(&t);
    r = RealDispatchMessageA(m);
    g_dispatchCalls++;
    RecordMessage('D', m->message, MicrosSince(t));
    return r;
}

static LRESULT WINAPI HookDispatchMessageW(const MSG *m)
{
    LARGE_INTEGER t; LRESULT r;
    QueryPerformanceCounter(&t);
    r = RealDispatchMessageW(m);
    g_dispatchCalls++;
    RecordMessage('D', m->message, MicrosSince(t));
    return r;
}

/* Appends the five messages that took the most time in total, then clears the table. */
static void AppendSlowMessages(WCHAR *line, int capacity)
{
    int shown, i, best;
    WCHAR item[128];
    wsprintfW(item, L" | messages: %ld peeks, %ld gets, %ld dispatches; most time:", g_peekCalls, g_getCalls, g_dispatchCalls);
    lstrcatW(line, item);
    for (shown = 0; shown < 5; shown++)
    {
        best = -1;
        for (i = 0; i < MSG_SLOTS; i++)
            if (g_msgCount[i] > 0 && (best < 0 || g_msgTotalUs[i] > g_msgTotalUs[best])) best = i;
        if (best < 0) break;
        wsprintfW(item, L" %c:0x%04X x%ld total %ld ms worst %ld ms;", (WCHAR)g_msgKind[best], g_msgId[best], g_msgCount[best],
            (LONG)(g_msgTotalUs[best] / 1000), (LONG)(g_msgWorstUs[best] / 1000));
        if (lstrlenW(line) + lstrlenW(item) + 3 < capacity) lstrcatW(line, item);
        g_msgCount[best] = -g_msgCount[best]; /* shown: skip it in the next round */
    }
    if (shown == 0) lstrcatW(line, L" none");
    for (i = 0; i < MSG_SLOTS; i++) { g_msgCount[i] = 0; g_msgTotalUs[i] = 0; g_msgWorstUs[i] = 0; }
    g_peekCalls = 0; g_getCalls = 0; g_dispatchCalls = 0;
}

/* ---------------------------------------------------------------- stall sampler (diagnostics) */

/* While DOSBox's main thread has been inside SDL_PollEvent for more than 4 ms, a helper thread pauses
   it for a moment every ~2 ms and records where it is: the module and nearest exported function of
   the instruction it is on, plus the first few code addresses found on its stack (the callers).
   Nothing is looked up while the thread is paused (it may hold the loader lock); the raw addresses
   are copied first, the thread is resumed, and only then are they described. */
#define SAMPLE_SLOTS 24
#define SAMPLE_TEXT 160
static HANDLE g_mainThread;
static volatile LONG g_inPoll;
static volatile LONGLONG g_pollStartQpc;
static CRITICAL_SECTION g_sampleLock;
static char g_sampleWhere[SAMPLE_SLOTS][SAMPLE_TEXT];
static LONG g_sampleCount[SAMPLE_SLOTS];
static LONG g_samplesTaken;

static BOOL IsSystemPlumbing(const char *module)
{
    return lstrcmpiA(module, "ntdll.dll") == 0 || lstrcmpiA(module, "win32u.dll") == 0 ||
           lstrcmpiA(module, "kernelbase.dll") == 0 || lstrcmpiA(module, "kernel32.dll") == 0 ||
           lstrcmpiA(module, "wow64cpu.dll") == 0;
}

/* "module!export+0xOFF" for an address, or empty if it is not in a loaded module. */
static BOOL DescribeAddress(ULONG_PTR address, char *out, int capacity, char *moduleOut, int moduleCapacity)
{
    HMODULE module;
    char path[MAX_PATH], *name;
    BYTE *base;
    IMAGE_DOS_HEADER *dos;
    IMAGE_NT_HEADERS *nt;
    IMAGE_DATA_DIRECTORY dir;
    const char *bestName = NULL;
    ULONG_PTR bestRva = 0, rva;
    out[0] = 0;
    if (!GetModuleHandleExA(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, (LPCSTR)address, &module))
        return FALSE;
    if (!GetModuleFileNameA(module, path, MAX_PATH)) return FALSE;
    name = path + lstrlenA(path);
    while (name > path && name[-1] != '\\') name--;
    lstrcpynA(moduleOut, name, moduleCapacity);

    base = (BYTE *)module;
    rva = address - (ULONG_PTR)base;
    dos = (IMAGE_DOS_HEADER *)base;
    nt = (IMAGE_NT_HEADERS *)(base + dos->e_lfanew);
    dir = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_EXPORT];
    if (dir.VirtualAddress != 0)
    {
        IMAGE_EXPORT_DIRECTORY *exports = (IMAGE_EXPORT_DIRECTORY *)(base + dir.VirtualAddress);
        DWORD *functions = (DWORD *)(base + exports->AddressOfFunctions);
        DWORD *names = (DWORD *)(base + exports->AddressOfNames);
        WORD *ordinals = (WORD *)(base + exports->AddressOfNameOrdinals);
        DWORD i;
        for (i = 0; i < exports->NumberOfNames; i++)
        {
            ULONG_PTR f = functions[ordinals[i]];
            if (f <= rva && f > bestRva) { bestRva = f; bestName = (const char *)(base + names[i]); }
        }
    }
    if (bestName != NULL) wsprintfA(out, "%s!%s+0x%lx", moduleOut, bestName, (unsigned long)(rva - bestRva));
    else wsprintfA(out, "%s+0x%lx", moduleOut, (unsigned long)rva);
    if (lstrlenA(out) >= capacity) out[capacity - 1] = 0;
    return TRUE;
}

static void RecordSample(const char *where)
{
    int i;
    EnterCriticalSection(&g_sampleLock);
    g_samplesTaken++;
    for (i = 0; i < SAMPLE_SLOTS; i++)
    {
        if (g_sampleCount[i] == 0) lstrcpynA(g_sampleWhere[i], where, SAMPLE_TEXT);
        if (lstrcmpA(g_sampleWhere[i], where) == 0) { g_sampleCount[i]++; break; }
    }
    LeaveCriticalSection(&g_sampleLock);
}

static DWORD WINAPI SamplerThread(LPVOID unused)
{
    LARGE_INTEGER freq;
    (void)unused;
    QueryPerformanceFrequency(&freq);
    for (;;)
    {
        LARGE_INTEGER now;
        CONTEXT context;
        ULONG_PTR pc, sp, stack[96];
        SIZE_T copied = 0;
        char where[SAMPLE_TEXT], text[96], module[64], lastModule[64];
        int i, callers;

        Sleep(2);
        if (!g_inPoll) continue;
        QueryPerformanceCounter(&now);
        if ((now.QuadPart - g_pollStartQpc) * 1000 / freq.QuadPart < 4) continue;

        if (SuspendThread(g_mainThread) == (DWORD)-1) continue;
        ZeroMemory(&context, sizeof(context));
        context.ContextFlags = CONTEXT_CONTROL;
        if (!GetThreadContext(g_mainThread, &context)) { ResumeThread(g_mainThread); continue; }
#ifdef _WIN64
        pc = (ULONG_PTR)context.Rip; sp = (ULONG_PTR)context.Rsp;
#else
        pc = (ULONG_PTR)context.Eip; sp = (ULONG_PTR)context.Esp;
#endif
        ReadProcessMemory(GetCurrentProcess(), (LPCVOID)sp, stack, sizeof(stack), &copied);
        ResumeThread(g_mainThread);

        if (!DescribeAddress(pc, where, SAMPLE_TEXT, module, sizeof(module))) lstrcpyA(where, "?");
        lstrcpynA(lastModule, module, sizeof(lastModule));
        /* Up to three callers from other, non-plumbing modules: enough to see who called what. */
        for (i = 0, callers = 0; i < (int)(copied / sizeof(ULONG_PTR)) && callers < 3; i++)
        {
            if (!DescribeAddress(stack[i], text, sizeof(text), module, sizeof(module))) continue;
            if (IsSystemPlumbing(module) || lstrcmpiA(module, lastModule) == 0) continue;
            if (lstrlenA(where) + lstrlenA(text) + 5 >= SAMPLE_TEXT) break;
            lstrcatA(where, " <- ");
            lstrcatA(where, text);
            lstrcpynA(lastModule, module, sizeof(lastModule));
            callers++;
        }
        RecordSample(where);
    }
}

static void StartSampler(void)
{
    InitializeCriticalSection(&g_sampleLock);
    g_mainThread = OpenThread(THREAD_SUSPEND_RESUME | THREAD_GET_CONTEXT | THREAD_QUERY_INFORMATION, FALSE, GetCurrentThreadId());
    if (g_mainThread != NULL) CloseHandle(CreateThread(NULL, 0, SamplerThread, NULL, 0, NULL));
}

/* One line per place, most samples first; then the table is cleared. */
static void WriteSamples(void)
{
    WCHAR line[400];
    char text[SAMPLE_TEXT];
    int shown, i, best;
    LONG total;
    if (g_mainThread == NULL) return;
    EnterCriticalSection(&g_sampleLock);
    total = g_samplesTaken;
    for (shown = 0; shown < 6 && total > 0; shown++)
    {
        best = -1;
        for (i = 0; i < SAMPLE_SLOTS; i++)
            if (g_sampleCount[i] > 0 && (best < 0 || g_sampleCount[i] > g_sampleCount[best])) best = i;
        if (best < 0) break;
        lstrcpynA(text, g_sampleWhere[best], SAMPLE_TEXT);
        wsprintfW(line, L"    stuck in: %ld of %ld samples at %S\r\n", g_sampleCount[best], total, text);
        g_sampleCount[best] = -g_sampleCount[best];
        AppendTimingLog(line);
    }
    for (i = 0; i < SAMPLE_SLOTS; i++) g_sampleCount[i] = 0;
    g_samplesTaken = 0;
    LeaveCriticalSection(&g_sampleLock);
}

/* ---------------------------------------------------------------- DOSBox emulation timing (diagnostics) */

/* Where does DOSBox lose time? Its emulation thread checks for input (SDL_PollEvent) about once per
   emulated millisecond, sleeps with SDL_Delay when it is ahead, and takes the sound lock
   (SDL_LockAudio) to hand samples to the sound thread. The sound thread asks for a buffer every few
   milliseconds; a silent buffer right after sound means the emulator did not keep up (a dropout).
   Every 10 seconds one line goes to game-timing.log. Measurements only: nothing is changed. */
typedef int (__cdecl *SDL_PollEvent_t)(void *);
typedef void (__cdecl *SDL_Delay_t)(unsigned int);
typedef void (__cdecl *SDL_LockAudio_t)(void);
typedef void (__cdecl *SDL_AudioCallback_t)(void *, unsigned char *, int);
typedef int (__cdecl *SDL_OpenAudio_t)(void *, void *);
typedef struct
{
    int freq;
    unsigned short format;
    unsigned char channels, silence;
    unsigned short samples, padding;
    unsigned int size;
    SDL_AudioCallback_t callback;
    void *userdata;
} SdlAudioSpec;

static SDL_PollEvent_t RealSdlPollEvent;
static SDL_Delay_t RealSdlDelay;
static SDL_LockAudio_t RealSdlLockAudio;
static SDL_OpenAudio_t RealSdlOpenAudio;
static SDL_AudioCallback_t g_gameAudioCallback;
static int g_audioFreq, g_audioSamples;

/* Emulation thread. */
static LARGE_INTEGER g_lastPoll, g_emuWindowStart;
static LONG g_polls, g_stalls, g_lateSleeps, g_lockWaits, g_slowPolls;
static double g_worstStallMs, g_worstSleepOverMs, g_worstLockMs, g_worstPollMs;

/* Sound thread. */
static LARGE_INTEGER g_lastCallback;
static volatile LONG g_callbacks, g_dropouts, g_lateCallbacks, g_worstCallbackGapMs, g_worstCallbackMs;
static BOOL g_lastBufferHadSound;

static double ElapsedMs(LONGLONG ticks) { return ticks * 1000.0 / g_freq.QuadPart; }

static void WriteEmulationLine(double seconds)
{
    WCHAR line[1600];
    SYSTEMTIME now;
    GetLocalTime(&now);
    wsprintfW(line, L"%04d-%02d-%02d %02d:%02d:%02d pid %lu: emulation: input checks %d/s, stalls over 20 ms: %ld (worst %d ms), window messages over 5 ms: %ld (worst %d ms), sleeps late by over 5 ms: %ld (worst %d ms), sound-lock waits over 2 ms: %ld (worst %d ms) | sound: %ld buffers (%d samples @ %d Hz), dropouts: %ld, late buffers: %ld, worst gap %ld ms, worst fill %ld ms | screen-size asks: %ld (driver lookups %ld, slow %ld, worst %ld us), mode lookups by the game: %ld | mouse events kept from other programs' hooks: %ld, passed on: %ld",
        now.wYear, now.wMonth, now.wDay, now.wHour, now.wMinute, now.wSecond, GetCurrentProcessId(),
        (int)(g_polls / seconds + 0.5), g_stalls, (int)(g_worstStallMs + 0.5), g_slowPolls, (int)(g_worstPollMs + 0.5), g_lateSleeps, (int)(g_worstSleepOverMs + 0.5),
        g_lockWaits, (int)(g_worstLockMs + 0.5),
        g_callbacks, g_audioSamples, g_audioFreq, g_dropouts, g_lateCallbacks, g_worstCallbackGapMs, g_worstCallbackMs,
        g_screenQueries, g_driverLookups, g_slowLookups, g_worstLookupUs, g_modeLookups,
        g_mouseEventsKept, g_mouseEventsPassed);
    AppendSlowMessages(line, (int)(sizeof(line) / sizeof(line[0])) - 4);
    lstrcatW(line, L"\r\n");
    AppendTimingLog(line);
    g_polls = 0; g_stalls = 0; g_lateSleeps = 0; g_lockWaits = 0; g_slowPolls = 0;
    g_worstStallMs = 0; g_worstSleepOverMs = 0; g_worstLockMs = 0; g_worstPollMs = 0;
    InterlockedExchange(&g_callbacks, 0); InterlockedExchange(&g_dropouts, 0); InterlockedExchange(&g_lateCallbacks, 0);
    InterlockedExchange(&g_worstCallbackGapMs, 0); InterlockedExchange(&g_worstCallbackMs, 0);
    InterlockedExchange(&g_screenQueries, 0); InterlockedExchange(&g_driverLookups, 0); InterlockedExchange(&g_slowLookups, 0);
    InterlockedExchange(&g_worstLookupUs, 0); InterlockedExchange(&g_modeLookups, 0);
    InterlockedExchange(&g_mouseEventsKept, 0); InterlockedExchange(&g_mouseEventsPassed, 0);
}

static int __cdecl HookSdlPollEvent(void *event)
{
    LARGE_INTEGER now;
    QueryPerformanceCounter(&now);
    if (g_freq.QuadPart == 0) QueryPerformanceFrequency(&g_freq);
    if (!g_directInputPatched && (g_polls & 255) == 0) PatchDirectInput();
    if (g_lastPoll.QuadPart == 0) g_emuWindowStart = now;
    else
    {
        double gap = ElapsedMs(now.QuadPart - g_lastPoll.QuadPart);
        g_polls++;
        if (gap > 20.0) g_stalls++;
        if (gap > g_worstStallMs) g_worstStallMs = gap;
    }
    g_lastPoll = now;
    if (ElapsedMs(now.QuadPart - g_emuWindowStart.QuadPart) >= 10000.0)
    {
        if (g_diagnostics)
        {
            WriteEmulationLine(ElapsedMs(now.QuadPart - g_emuWindowStart.QuadPart) / 1000.0);
            WriteSamples();
        }
        g_emuWindowStart = now;
    }
    {
        /* SDL_PollEvent also runs the window's message loop: time spent here is window messages. */
        LARGE_INTEGER after;
        int result;
        g_pollStartQpc = now.QuadPart;
        InterlockedExchange(&g_inPoll, 1);
        result = RealSdlPollEvent(event);
        InterlockedExchange(&g_inPoll, 0);
        double inside;
        QueryPerformanceCounter(&after);
        inside = ElapsedMs(after.QuadPart - now.QuadPart);
        if (inside > 5.0) g_slowPolls++;
        if (inside > g_worstPollMs) g_worstPollMs = inside;
        g_lastPoll = after;
        return result;
    }
}

static void __cdecl HookSdlDelay(unsigned int ms)
{
    LARGE_INTEGER before, after;
    double over;
    QueryPerformanceCounter(&before);
    RealSdlDelay(ms);
    QueryPerformanceCounter(&after);
    if (g_freq.QuadPart == 0) return;
    over = ElapsedMs(after.QuadPart - before.QuadPart) - ms;
    if (over > 5.0) g_lateSleeps++;
    if (over > g_worstSleepOverMs) g_worstSleepOverMs = over;
}

static void __cdecl HookSdlLockAudio(void)
{
    LARGE_INTEGER before, after;
    double waited;
    QueryPerformanceCounter(&before);
    RealSdlLockAudio();
    QueryPerformanceCounter(&after);
    if (g_freq.QuadPart == 0) return;
    waited = ElapsedMs(after.QuadPart - before.QuadPart);
    if (waited > 2.0) g_lockWaits++;
    if (waited > g_worstLockMs) g_worstLockMs = waited;
}

static void __cdecl AudioCallbackProbe(void *userdata, unsigned char *stream, int length)
{
    LARGE_INTEGER before, after, freq;
    int i;
    BOOL sound = FALSE;
    QueryPerformanceFrequency(&freq);
    QueryPerformanceCounter(&before);
    g_gameAudioCallback(userdata, stream, length);
    QueryPerformanceCounter(&after);

    for (i = 0; i < length; i++) if (stream[i] != 0) { sound = TRUE; break; }
    if (!sound && g_lastBufferHadSound) InterlockedIncrement(&g_dropouts);
    g_lastBufferHadSound = sound;
    InterlockedIncrement(&g_callbacks);
    {
        LONG fillMs = (LONG)((after.QuadPart - before.QuadPart) * 1000 / freq.QuadPart);
        if (fillMs > g_worstCallbackMs) InterlockedExchange(&g_worstCallbackMs, fillMs);
        if (g_lastCallback.QuadPart != 0 && g_audioFreq > 0)
        {
            LONG gapMs = (LONG)((before.QuadPart - g_lastCallback.QuadPart) * 1000 / freq.QuadPart);
            LONG expectedMs = g_audioSamples * 1000 / g_audioFreq;
            if (gapMs > 2 * expectedMs + 5) InterlockedIncrement(&g_lateCallbacks);
            if (gapMs > g_worstCallbackGapMs) InterlockedExchange(&g_worstCallbackGapMs, gapMs);
        }
    }
    g_lastCallback = before;
}

static int __cdecl HookSdlOpenAudio(void *desired, void *obtained)
{
    SdlAudioSpec *spec = (SdlAudioSpec *)desired;
    int result;
    if (spec != NULL && spec->callback != NULL && spec->callback != AudioCallbackProbe)
    {
        g_gameAudioCallback = spec->callback;
        spec->callback = AudioCallbackProbe;
    }
    result = RealSdlOpenAudio(desired, obtained);
    spec = obtained != NULL ? (SdlAudioSpec *)obtained : (SdlAudioSpec *)desired;
    if (spec != NULL) { g_audioFreq = spec->freq; g_audioSamples = spec->samples; }
    return result;
}

/* ---------------------------------------------------------------- SDL 1.2 fullscreen -> borderless window */

/* SDL 1.2's fullscreen is built for the primary display only: redirected to another monitor, OpenGL
   output stays black and other outputs fail ("could not set fullscreen video mode"). Windowed output
   works everywhere, so a fullscreen request becomes a borderless window covering the game monitor at
   the size the program asked for (DOSBox asks for the desktop size, which reads as the game monitor's).
   The program still believes it is fullscreen. SDL calls are __cdecl. */
#define SDL_FULLSCREEN_FLAG 0x80000000u
#define SDL_NOFRAME_FLAG 0x00000020u
#define SDL_OPENGL_FLAG 0x00000002u
typedef void *(__cdecl *SDL_SetVideoMode_t)(int, int, int, unsigned int);
static SDL_SetVideoMode_t RealSdlSetVideoMode;

static BOOL CALLBACK MakeTopmost(HWND hwnd, LPARAM unused)
{
    (void)unused;
    if (IsWindowVisible(hwnd) && IsGuardedWindow(hwnd))
        RealSetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    return TRUE;
}

static void *__cdecl HookSdlSetVideoMode(int width, int height, int bpp, unsigned int flags)
{
    BOOL fullscreen = (flags & SDL_FULLSCREEN_FLAG) != 0;
    void *surface;

    if (fullscreen)
    {
        WCHAR position[32];
        int x, y;
        flags = (flags & ~SDL_FULLSCREEN_FLAG) | SDL_NOFRAME_FLAG;

        /* An OpenGL window that covers a monitor exactly is switched by Windows/the driver to a direct
           fullscreen presentation path, where SDL 1.2's OpenGL output stays black on a non-primary
           monitor (verified on the development machine). One pixel less keeps it composed normally. */
        if ((flags & SDL_OPENGL_FLAG) && width >= TargetWidth() && height >= TargetHeight())
            height = TargetHeight() - 1;

        PlaceOnTarget(width, height, &x, &y);
        wsprintfW(position, L"%d,%d", x, y);
        SetEnvironmentVariableW(L"SDL_VIDEO_CENTERED", NULL);
        SetEnvironmentVariableW(L"SDL_VIDEO_WINDOW_POS", position);
    }

    InterlockedExchange(&g_believesFullscreen, fullscreen);
    surface = RealSdlSetVideoMode(width, height, bpp, flags);

    /* SDL creates its window on this thread; like real fullscreen, keep it above the taskbar. */
    if (fullscreen && surface != NULL)
        EnumThreadWindows(GetCurrentThreadId(), MakeTopmost, 0);

    /* SDL made the new OpenGL context current on this thread. */
    if (surface != NULL && (flags & SDL_OPENGL_FLAG))
        TurnVsyncOff();
    return surface;
}


static void PatchModuleImports(HMODULE module, const char *fromDll, const Redirect *redirects, int count)
{
    BYTE *base = (BYTE *)module;
    IMAGE_DOS_HEADER *dos = (IMAGE_DOS_HEADER *)base;
    IMAGE_NT_HEADERS *nt;
    IMAGE_DATA_DIRECTORY dir;
    IMAGE_IMPORT_DESCRIPTOR *imp;

    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return;
    nt = (IMAGE_NT_HEADERS *)(base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE) return;
    dir = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (dir.VirtualAddress == 0) return;

    for (imp = (IMAGE_IMPORT_DESCRIPTOR *)(base + dir.VirtualAddress); imp->Name != 0; imp++)
    {
        const char *dll = (const char *)(base + imp->Name);
        IMAGE_THUNK_DATA *names, *thunks;
        if (lstrcmpiA(dll, fromDll) != 0 || imp->OriginalFirstThunk == 0) continue;
        names = (IMAGE_THUNK_DATA *)(base + imp->OriginalFirstThunk);
        thunks = (IMAGE_THUNK_DATA *)(base + imp->FirstThunk);
        for (; names->u1.AddressOfData != 0; names++, thunks++)
        {
            int i;
            IMAGE_IMPORT_BY_NAME *byName;
            if (IMAGE_SNAP_BY_ORDINAL(names->u1.Ordinal)) continue;
            byName = (IMAGE_IMPORT_BY_NAME *)(base + names->u1.AddressOfData);
            for (i = 0; i < count; i++)
            {
                if (lstrcmpA((const char *)byName->Name, redirects[i].name) == 0)
                {
                    DWORD old;
                    if (VirtualProtect(&thunks->u1.Function, sizeof(ULONG_PTR), PAGE_READWRITE, &old))
                    {
                        thunks->u1.Function = (ULONG_PTR)redirects[i].hook;
                        VirtualProtect(&thunks->u1.Function, sizeof(ULONG_PTR), old, &old);
                    }
                }
            }
        }
    }
}

static void PatchModule(HMODULE module, const Redirect *redirects, int count)
{
    Redirect sdl[6];
    int n = 0;
    PatchModuleImports(module, "user32.dll", redirects, count);
    if (RealSdlSetVideoMode == NULL) return;
    sdl[n].name = "SDL_SetVideoMode"; sdl[n++].hook = (void *)HookSdlSetVideoMode;
    if (RealSdlPollEvent != NULL) { sdl[n].name = "SDL_PollEvent"; sdl[n++].hook = (void *)HookSdlPollEvent; }
    if (g_diagnostics)
    {
        if (RealSdlGlSwapBuffers != NULL) { sdl[n].name = "SDL_GL_SwapBuffers"; sdl[n++].hook = (void *)HookSdlGlSwapBuffers; }
        if (RealSdlDelay != NULL) { sdl[n].name = "SDL_Delay"; sdl[n++].hook = (void *)HookSdlDelay; }
        if (RealSdlLockAudio != NULL) { sdl[n].name = "SDL_LockAudio"; sdl[n++].hook = (void *)HookSdlLockAudio; }
        if (RealSdlOpenAudio != NULL) { sdl[n].name = "SDL_OpenAudio"; sdl[n++].hook = (void *)HookSdlOpenAudio; }
    }
    PatchModuleImports(module, "SDL.dll", sdl, n);
}

/* Patches every module already loaded in the process (the emulator and SDL.dll are loaded before
   their first window is created, which is when this DLL arrives). */
static void RedirectDisplayModes(void)
{
    static const Redirect redirects[] =
    {
        { "ChangeDisplaySettingsA", (void *)HookChangeA },
        { "ChangeDisplaySettingsW", (void *)HookChangeW },
        { "ChangeDisplaySettingsExA", (void *)HookChangeExA },
        { "ChangeDisplaySettingsExW", (void *)HookChangeExW },
        { "EnumDisplaySettingsA", (void *)HookEnumA },
        { "EnumDisplaySettingsW", (void *)HookEnumW },
        { "GetSystemMetrics", (void *)HookGetSystemMetrics },
        { "SetWindowPos", (void *)HookSetWindowPos },
        { "MoveWindow", (void *)HookMoveWindow },
        { "CreateWindowExA", (void *)HookCreateWindowExA },
        { "CreateWindowExW", (void *)HookCreateWindowExW },
    };
    static const Redirect messageTiming[] =
    {
        { "PeekMessageA", (void *)HookPeekMessageA },
        { "PeekMessageW", (void *)HookPeekMessageW },
        { "GetMessageA", (void *)HookGetMessageA },
        { "GetMessageW", (void *)HookGetMessageW },
        { "DispatchMessageA", (void *)HookDispatchMessageA },
        { "DispatchMessageW", (void *)HookDispatchMessageW },
    };
    HMODULE user32 = GetModuleHandleW(L"user32.dll");
    HMODULE self = NULL;
    HMODULE modules[512];
    DWORD needed = 0, i;
    typedef BOOL (WINAPI *EnumModules_t)(HANDLE, HMODULE *, DWORD, LPDWORD);
    EnumModules_t enumModules;
    HMODULE kernel = GetModuleHandleW(L"kernel32.dll");

    if (user32 == NULL || kernel == NULL) return;
    RealChangeExA = (ChangeDisplaySettingsExA_t)GetProcAddress(user32, "ChangeDisplaySettingsExA");
    RealChangeExW = (ChangeDisplaySettingsExW_t)GetProcAddress(user32, "ChangeDisplaySettingsExW");
    RealEnumA = (EnumDisplaySettingsA_t)GetProcAddress(user32, "EnumDisplaySettingsA");
    RealEnumW = (EnumDisplaySettingsW_t)GetProcAddress(user32, "EnumDisplaySettingsW");
    {
        HMODULE sdl = GetModuleHandleW(L"SDL.dll");
        if (sdl != NULL) RealSdlSetVideoMode = (SDL_SetVideoMode_t)GetProcAddress(sdl, "SDL_SetVideoMode");
        if (sdl != NULL)
        {
            RealSdlGlSwapBuffers = (SDL_GL_SwapBuffers_t)GetProcAddress(sdl, "SDL_GL_SwapBuffers");
            RealSdlPollEvent = (SDL_PollEvent_t)GetProcAddress(sdl, "SDL_PollEvent");
            RealSdlDelay = (SDL_Delay_t)GetProcAddress(sdl, "SDL_Delay");
            RealSdlLockAudio = (SDL_LockAudio_t)GetProcAddress(sdl, "SDL_LockAudio");
            RealSdlOpenAudio = (SDL_OpenAudio_t)GetProcAddress(sdl, "SDL_OpenAudio");
        }
    }
    RealSetWindowPos = (SetWindowPos_t)GetProcAddress(user32, "SetWindowPos");
    RealMoveWindow = (MoveWindow_t)GetProcAddress(user32, "MoveWindow");
    RealCreateWindowExA = (CreateWindowExA_t)GetProcAddress(user32, "CreateWindowExA");
    RealCreateWindowExW = (CreateWindowExW_t)GetProcAddress(user32, "CreateWindowExW");
    RealPeekMessageA = (PeekMessage_t)GetProcAddress(user32, "PeekMessageA");
    RealPeekMessageW = (PeekMessage_t)GetProcAddress(user32, "PeekMessageW");
    RealGetMessageA = (GetMessage_t)GetProcAddress(user32, "GetMessageA");
    RealGetMessageW = (GetMessage_t)GetProcAddress(user32, "GetMessageW");
    RealDispatchMessageA = (DispatchMessage_t)GetProcAddress(user32, "DispatchMessageA");
    RealDispatchMessageW = (DispatchMessage_t)GetProcAddress(user32, "DispatchMessageW");
    if (!RealChangeExA || !RealChangeExW || !RealEnumA || !RealEnumW || !RealSetWindowPos || !RealMoveWindow
        || !RealCreateWindowExA || !RealCreateWindowExW || !RealPeekMessageA || !RealPeekMessageW
        || !RealGetMessageA || !RealGetMessageW || !RealDispatchMessageA || !RealDispatchMessageW) return;

    enumModules = (EnumModules_t)GetProcAddress(kernel, "K32EnumProcessModules");
    if (enumModules == NULL || !enumModules(GetCurrentProcess(), modules, sizeof(modules), &needed)) return;
    /* Patched imports point into this DLL: pin it so removing the hook can never unload it under the game. */
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
                       (LPCWSTR)(void *)RedirectDisplayModes, &self);
    for (i = 0; i < needed / sizeof(HMODULE) && i < 512; i++)
    {
        if (modules[i] == user32 || modules[i] == self) continue;
        PatchModule(modules[i], redirects, (int)(sizeof(redirects) / sizeof(redirects[0])));
        if (g_diagnostics) PatchModuleImports(modules[i], "user32.dll", messageTiming, (int)(sizeof(messageTiming) / sizeof(messageTiming[0])));
    }
    PatchDirectInput();
}

/* ---------------------------------------------------------------- hook entry point */

LRESULT CALLBACK LbmpCbtProc(int code, WPARAM wParam, LPARAM lParam)
{
    if (g_consoleHost && code == HCBT_CREATEWND)
    {
        /* Console window of a launching game: place it on the game monitor. Only real, visible-sized
           top-level windows; only while the app says a game is launching. */
        CREATESTRUCTW *cs = ((CBT_CREATEWNDW *)lParam)->lpcs;
        if (!(cs->style & WS_CHILD) && cs->hwndParent == NULL && ReadLaunchTarget())
        {
            int x = cs->x == CW_USEDEFAULT ? g_target.left : cs->x;
            int y = cs->y == CW_USEDEFAULT ? g_target.top : cs->y;
            int cx = cs->cx == CW_USEDEFAULT ? TargetWidth() * 3 / 4 : cs->cx;
            int cy = cs->cy == CW_USEDEFAULT ? TargetHeight() * 3 / 4 : cs->cy;
            FitToTarget(&x, &y, &cx, &cy);
            cs->x = x; cs->y = y; cs->cx = cx; cs->cy = cy;
            Track((HWND)wParam);
        }
    }

    if (g_active && code == HCBT_CREATEWND)
    {
        static LONG patched = 0;
        HWND hwnd = (HWND)wParam;
        CREATESTRUCTW *cs = ((CBT_CREATEWNDW *)lParam)->lpcs;

        if (InterlockedExchange(&patched, 1) == 0)
        {
            RedirectDisplayModes();
            if (RealSdlPollEvent != NULL && g_diagnostics) StartSampler();
        }

        int x = cs->x, y = cs->y, cx = cs->cx, cy = cs->cy;
        PlaceNewWindow((DWORD)cs->style, cs->hwndParent, &x, &y, &cx, &cy);
        cs->x = x; cs->y = y; cs->cx = cx; cs->cy = cy;
        (void)hwnd;
    }

    return CallNextHookEx(NULL, code, wParam, lParam);
}

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID reserved)
{
    (void)reserved;
    if (reason == DLL_PROCESS_ATTACH)
    {
        DisableThreadLibraryCalls(instance);
        InitializeCriticalSection(&g_lock);
        g_active = ReadConfiguration();
        g_consoleHost = !g_active && IsConsoleHost();
    }

    return TRUE;
}
