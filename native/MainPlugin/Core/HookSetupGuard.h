#pragma once
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <Windows.h>
#include <cwchar>

// Match the process-local setup mutex shared across detached plugins.
// Each DLL has its own MinHook state; only worker threads may wait for this lock.
class HookSetupGuard final
{
    HANDLE mutex_ = nullptr;
    bool acquired_ = false;
    DWORD waitResult_ = WAIT_FAILED;
    DWORD lastError_ = ERROR_SUCCESS;

public:
    explicit HookSetupGuard(DWORD timeoutMs = 30000) noexcept
    {
        wchar_t name[80]{};
        if (swprintf_s(name, L"Local\\FufuDetachedHookSetup-%lu", GetCurrentProcessId()) <= 0)
        {
            lastError_ = ERROR_INVALID_PARAMETER;
            SetLastError(lastError_);
            return;
        }

        mutex_ = CreateMutexW(nullptr, FALSE, name);
        if (!mutex_)
        {
            lastError_ = GetLastError();
            return;
        }

        waitResult_ = WaitForSingleObject(mutex_, timeoutMs);
        if (waitResult_ == WAIT_OBJECT_0 || waitResult_ == WAIT_ABANDONED)
        {
            acquired_ = true;
            lastError_ = ERROR_SUCCESS;
        }
        else if (waitResult_ == WAIT_TIMEOUT)
        {
            lastError_ = ERROR_TIMEOUT;
            SetLastError(ERROR_TIMEOUT);
        }
        else
        {
            lastError_ = GetLastError();
        }
    }

    ~HookSetupGuard() noexcept
    {
        if (acquired_) ReleaseMutex(mutex_);
        if (mutex_) CloseHandle(mutex_);
    }

    explicit operator bool() const noexcept { return acquired_; }
    DWORD WaitResult() const noexcept { return waitResult_; }
    DWORD LastError() const noexcept { return lastError_; }

    HookSetupGuard(const HookSetupGuard&) = delete;
    HookSetupGuard& operator=(const HookSetupGuard&) = delete;
    HookSetupGuard(HookSetupGuard&&) = delete;
    HookSetupGuard& operator=(HookSetupGuard&&) = delete;
};
