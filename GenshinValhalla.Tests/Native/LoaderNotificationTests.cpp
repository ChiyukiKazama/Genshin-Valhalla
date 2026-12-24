// Adapted from HotkeySupplement (AGPL-3.0).
#define WIN32_LEAN_AND_MEAN
#include <Windows.h>
#include <cstdio>

namespace
{
    volatile LONG completed{};
    DWORD WINAPI smallStackThread(void*) noexcept
    {
        // The loader delivers DLL_THREAD_ATTACH before reaching this callback.
        InterlockedIncrement(&completed);
        return 0;
    }
}

int wmain(int argc, wchar_t** argv)
{
    SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX);
    if (argc != 2) { std::fprintf(stderr, "Usage: LoaderNotificationTests <dll>\n"); return 2; }
    const auto dll = LoadLibraryW(argv[1]);
    if (!dll) { std::fprintf(stderr, "LoadLibrary failed: %lu\n", GetLastError()); return 3; }
    for (unsigned i = 0; i < 64; ++i)
    {
        const auto thread = CreateThread(nullptr, 32 * 1024, smallStackThread, nullptr,
                                         STACK_SIZE_PARAM_IS_A_RESERVATION, nullptr);
        if (!thread) { std::fprintf(stderr, "CreateThread failed: %lu\n", GetLastError()); return 5; }
        const auto wait = WaitForSingleObject(thread, 5000);
        DWORD exit{};
        const bool ok = wait == WAIT_OBJECT_0 && GetExitCodeThread(thread, &exit) && exit == 0;
        CloseHandle(thread);
        if (!ok) { std::fprintf(stderr, "Small-stack thread did not finish.\n"); return 6; }
    }
    if (completed != 64 || !FreeLibrary(dll)) return 7;
    std::puts("PASS: 64 small-stack thread attach/detach cycles and DLL unload.");
    return 0;
}
