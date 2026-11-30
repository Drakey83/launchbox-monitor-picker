/*
 * LaunchBox Monitor Picker - hook host.
 *
 * Installs the window-creation hook (lbmp_hook.dll, same bitness as this exe) for all GUI processes
 * of its bitness, then keeps it installed until told to stop. Windows only loads the DLL into 32-bit
 * processes from a 32-bit host and 64-bit processes from a 64-bit host, so the app runs one of each.
 *
 * Usage: lbmp_hookhost.exe <dll path> <parent pid> <ready event name> <stop event name>
 * Exits (and removes the hook) when the stop event is set or the parent (the app) exits.
 */
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shellapi.h>
#include <stdlib.h>

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE previous, LPWSTR commandLine, int show)
{
    int argc = 0;
    LPWSTR *argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    HMODULE dll;
    HOOKPROC proc;
    HHOOK hook;
    HANDLE ready, stop, parent, waits[2];
    DWORD parentId;

    (void)instance; (void)previous; (void)commandLine; (void)show;
    if (argv == NULL || argc < 5) return 2;

    parentId = (DWORD)wcstoul(argv[2], NULL, 10);
    parent = OpenProcess(SYNCHRONIZE, FALSE, parentId);
    stop = CreateEventW(NULL, TRUE, FALSE, argv[4]);
    ready = CreateEventW(NULL, TRUE, FALSE, argv[3]);
    if (parent == NULL || stop == NULL || ready == NULL) return 3;

    dll = LoadLibraryW(argv[1]);
    if (dll == NULL) return 4;
    proc = (HOOKPROC)GetProcAddress(dll, "LbmpCbtProc");
    if (proc == NULL) return 5;
    hook = SetWindowsHookExW(WH_CBT, proc, dll, 0);
    if (hook == NULL) return 6;

    SetEvent(ready);

    waits[0] = stop;
    waits[1] = parent;
    for (;;)
    {
        MSG msg;
        DWORD result = MsgWaitForMultipleObjects(2, waits, FALSE, INFINITE, QS_ALLINPUT);
        if (result == WAIT_OBJECT_0 || result == WAIT_OBJECT_0 + 1 || result == WAIT_FAILED) break;
        while (PeekMessageW(&msg, NULL, 0, 0, PM_REMOVE))
        {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
    }

    UnhookWindowsHookEx(hook);
    LocalFree(argv);
    return 0;
}
