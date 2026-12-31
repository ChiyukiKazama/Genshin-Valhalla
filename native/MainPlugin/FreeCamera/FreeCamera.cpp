/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the AGPL-3.0 License.
*/
#include "FreeCamera.h"

#include "../Camera/Camera.h"
#include "../Config/Config.h"

#include <array>
#include <atomic>
#include <iostream>
#include <Windows.h>

namespace FreeCamera
{
    namespace
    {
        std::atomic<bool> g_Ready{false};
        std::atomic<bool> g_Active{false};
        std::atomic<bool> g_Locked{false};
        volatile float g_Yaw = 0.0f, g_Pitch = 0.0f;
        Vector3 g_FreeCamPos = {0, 0, 0};
        Vector3 g_LastRealPos = {0, 0, 0};
        std::atomic<bool> g_NeedsInitialPosition{false};

        volatile LONG g_MouseDX = 0;
        volatile LONG g_MouseDY = 0;
        HWND g_GameWindow = nullptr;
        WNDPROC g_OldWndProc = nullptr;
        enum class KeyState { Up, Forwarded, Suppressed };
        using KeyStateTable = std::array<KeyState, 256>;
        // Every input layer pairs a release with the decision made for its keydown.
        KeyStateTable g_HookKeys{};    // WH_KEYBOARD_LL; owned by InputThread.
        KeyStateTable g_MessageKeys{}; // WM_KEY*; owned by the game window thread.
        KeyStateTable g_RawKeys{};     // WM_INPUT keyboard; owned by the game window thread.
        // Bumped by InputThread so the window thread drops suppressions that may have lost their release.
        std::atomic<unsigned> g_KeyResetGeneration{0};
        unsigned g_WindowKeyGeneration = 0; // Owned by the game window thread.

        // Only the keys InputThread flies with; everything else (PrtSc, F-keys, plugin
        // hotkeys, ...) keeps working. Covers the generic and left/right virtual keys
        // because window messages and the low-level hook report them differently.
        bool IsMovementKey(DWORD key)
        {
            switch (key)
            {
            case 'W': case 'A': case 'S': case 'D': case VK_SPACE:
            case VK_SHIFT: case VK_LSHIFT: case VK_RSHIFT:
            case VK_CONTROL: case VK_LCONTROL: case VK_RCONTROL:
                return true;
            default:
                return false;
            }
        }

        // Win/Alt chords such as Win+Shift+S or Alt+F1 belong to the system and overlays.
        bool IsShortcutChordHeld()
        {
            return (GetAsyncKeyState(VK_LWIN) & 0x8000) != 0 ||
                (GetAsyncKeyState(VK_RWIN) & 0x8000) != 0 ||
                (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
        }

        bool IsGameForeground()
        {
            const HWND foreground = GetForegroundWindow();
            if (!foreground) return false;
            DWORD processId = 0;
            GetWindowThreadProcessId(foreground, &processId);
            return processId == GetCurrentProcessId();
        }

        bool IsFlightKey(DWORD key)
        {
            if (!g_Active.load(std::memory_order_relaxed) ||
                g_Locked.load(std::memory_order_relaxed) ||
                !IsMovementKey(key) ||
                !IsGameForeground())
                return false;

            auto& config = Config::Get();
            return key != static_cast<DWORD>(config.free_cam_key) &&
                key != static_cast<DWORD>(config.free_cam_lock_key) &&
                !IsShortcutChordHeld();
        }

        // Decides once per press; repeats and the release reuse that decision.
        bool ShouldSuppressKey(KeyStateTable& table, UINT key, bool pressed, bool freshPress)
        {
            if (key >= table.size()) return false;
            auto& state = table[key];
            if (state == KeyState::Suppressed && !IsGameForeground())
            {
                state = pressed ? KeyState::Forwarded : KeyState::Up;
                return false;
            }
            if (pressed && (freshPress || state == KeyState::Up))
                state = IsFlightKey(key) ? KeyState::Suppressed : KeyState::Forwarded;
            const bool suppress = state == KeyState::Suppressed;
            if (!pressed) state = KeyState::Up;
            return suppress;
        }

        void ReleaseSuppressedKeys(KeyStateTable& table)
        {
            for (auto& state : table)
            {
                if (state == KeyState::Suppressed) state = KeyState::Up;
            }
        }

        // InputThread only. A release can be lost if Windows silently drops the hook or the
        // input desktop switches; without this a stale entry keeps the camera moving.
        void ResetSuppressedKeys()
        {
            ReleaseSuppressedKeys(g_HookKeys);
            g_KeyResetGeneration.fetch_add(1, std::memory_order_relaxed);
        }

        void SyncWindowKeyTables()
        {
            const unsigned generation = g_KeyResetGeneration.load(std::memory_order_relaxed);
            if (generation == g_WindowKeyGeneration) return;
            g_WindowKeyGeneration = generation;
            ReleaseSuppressedKeys(g_MessageKeys);
            ReleaseSuppressedKeys(g_RawKeys);
        }

        LRESULT CALLBACK KbProc(int nCode, WPARAM wParam, LPARAM lParam)
        {
            if (nCode == HC_ACTION && lParam)
            {
                const auto& keyboard = *reinterpret_cast<const KBDLLHOOKSTRUCT*>(lParam);
                const bool pressed = (keyboard.flags & LLKHF_UP) == 0;
                if (ShouldSuppressKey(g_HookKeys, keyboard.vkCode, pressed, false)) return 1;
            }
            return CallNextHookEx(nullptr, nCode, wParam, lParam);
        }

        bool IsMovementKeyDown(int key)
        {
            // A swallowed keydown does not update Windows' asynchronous key state.
            return g_HookKeys[key] == KeyState::Suppressed ||
                (GetAsyncKeyState(key) & 0x8000) != 0;
        }

        LRESULT CALLBACK WndProcHook(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam)
        {
            SyncWindowKeyTables();

            if (msg == WM_KILLFOCUS ||
                (msg == WM_ACTIVATE && LOWORD(wParam) == WA_INACTIVE) ||
                (msg == WM_ACTIVATEAPP && !wParam))
            {
                ReleaseSuppressedKeys(g_MessageKeys);
                ReleaseSuppressedKeys(g_RawKeys);
                InterlockedExchange(&g_MouseDX, 0);
                InterlockedExchange(&g_MouseDY, 0);
            }

            // Track keys even while inactive so a release always matches its keydown.
            if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
            {
                // Bit 30 is clear on a new press, which also recovers if focus loss ate a release.
                const bool freshPress = (lParam & (1LL << 30)) == 0;
                if (ShouldSuppressKey(g_MessageKeys, static_cast<UINT>(wParam), true, freshPress))
                    return 0;
            }
            else if (msg == WM_KEYUP || msg == WM_SYSKEYUP)
            {
                if (ShouldSuppressKey(g_MessageKeys, static_cast<UINT>(wParam), false, false))
                    return 0;
            }

            if (msg == WM_INPUT)
            {
                const bool capturing = g_Active.load(std::memory_order_relaxed) &&
                    !g_Locked.load(std::memory_order_relaxed) &&
                    IsGameForeground();
                UINT size = 0;
                GetRawInputData(reinterpret_cast<HRAWINPUT>(lParam),
                                RID_INPUT, nullptr, &size, sizeof(RAWINPUTHEADER));
                if (size > 0 && size <= 64)
                {
                    BYTE buffer[64];
                    if (GetRawInputData(reinterpret_cast<HRAWINPUT>(lParam),
                                        RID_INPUT, buffer, &size, sizeof(RAWINPUTHEADER)) == size)
                    {
                        RAWINPUT* raw = reinterpret_cast<RAWINPUT*>(buffer);
                        if (capturing && raw->header.dwType == RIM_TYPEMOUSE &&
                            !(raw->data.mouse.usFlags & MOUSE_MOVE_ABSOLUTE))
                        {
                            InterlockedExchangeAdd(&g_MouseDX,
                                                   raw->data.mouse.lLastX);
                            InterlockedExchangeAdd(&g_MouseDY,
                                                   raw->data.mouse.lLastY);
                            return 0;
                        }
                        if (raw->header.dwType == RIM_TYPEKEYBOARD)
                        {
                            const bool pressed = (raw->data.keyboard.Flags & RI_KEY_BREAK) == 0;
                            if (ShouldSuppressKey(g_RawKeys, raw->data.keyboard.VKey, pressed, false))
                                return 0;
                        }
                    }
                }
            }
            return g_OldWndProc
                       ? CallWindowProcW(g_OldWndProc, hwnd, msg, wParam, lParam)
                       : DefWindowProcW(hwnd, msg, wParam, lParam);
        }

        void InitRawMouseInput(HWND hwnd)
        {
            g_GameWindow = hwnd;
            g_OldWndProc = reinterpret_cast<WNDPROC>(SetWindowLongPtrW(
                hwnd, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(WndProcHook)));

            RAWINPUTDEVICE devices[2] = {};
            devices[0].usUsagePage = 0x01;
            devices[0].usUsage = 0x02;
            devices[0].dwFlags = RIDEV_INPUTSINK;
            devices[0].hwndTarget = hwnd;
            devices[1].usUsagePage = 0x01;
            devices[1].usUsage = 0x06;
            devices[1].dwFlags = RIDEV_INPUTSINK;
            devices[1].hwndTarget = hwnd;
            RegisterRawInputDevices(devices, 2, sizeof(RAWINPUTDEVICE));
        }

        void ApplyNow()
        {
            if (!g_Active.load(std::memory_order_relaxed) ||
                !Camera::GetTransform())
                return;

            if (g_NeedsInitialPosition.load(std::memory_order_relaxed))
            {
                Vector3 currentPosition{};
                if (!Camera::GetPosition(currentPosition)) return;
                g_FreeCamPos = currentPosition;
                g_LastRealPos = currentPosition;
                g_NeedsInitialPosition.store(false, std::memory_order_relaxed);
            }

            Camera::Quaternion rotation = Camera::FromYawPitch(g_Yaw, g_Pitch);
            Camera::SetPosition(g_FreeCamPos);
            Camera::SetRotation(rotation);
        }

        void ToggleActive()
        {
            bool active = !g_Active.load(std::memory_order_relaxed);
            g_Active.store(active, std::memory_order_relaxed);
            if (active)
            {
                g_Locked.store(false, std::memory_order_relaxed);
                g_NeedsInitialPosition.store(true, std::memory_order_relaxed);
                InterlockedExchange(&g_MouseDX, 0);
                InterlockedExchange(&g_MouseDY, 0);
                ShowCursor(FALSE);
            }
            else
            {
                g_Locked.store(false, std::memory_order_relaxed);
                g_NeedsInitialPosition.store(false, std::memory_order_relaxed);
                ShowCursor(TRUE);
            }
            ResetSuppressedKeys();
        }

        void ToggleLock()
        {
            bool locked = !g_Locked.load(std::memory_order_relaxed);
            g_Locked.store(locked, std::memory_order_relaxed);
            InterlockedExchange(&g_MouseDX, 0);
            InterlockedExchange(&g_MouseDY, 0);
            ShowCursor(locked ? TRUE : FALSE);
            ResetSuppressedKeys();
        }

        DWORD WINAPI InputThread(LPVOID)
        {
            bool previousToggle = false;
            bool previousLock = false;
            LARGE_INTEGER frequency, previousTime, currentTime;
            QueryPerformanceFrequency(&frequency);
            HWND hwnd = nullptr;
            while (!(hwnd = FindWindowA("UnityWndClass", nullptr))) Sleep(500);
            Sleep(15000);
            InitRawMouseInput(hwnd);

            const UINT_PTR timer = SetTimer(nullptr, 0, 10, nullptr);
            if (!timer)
            {
                std::cout << "   -> [ERR] FreeCamera input timer failed (" << GetLastError() << ").\n";
                return 0;
            }

            for (int key = 0; key < static_cast<int>(g_HookKeys.size()); ++key)
            {
                if (GetAsyncKeyState(key) & 0x8000) g_HookKeys[key] = KeyState::Forwarded;
            }
            bool previousForeground = IsGameForeground();

            // Windows delivers low-level keyboard callbacks to the installing thread.
            const HHOOK keyboardHook = SetWindowsHookExA(
                WH_KEYBOARD_LL, KbProc, GetModuleHandleA(nullptr), 0);
            if (!keyboardHook)
                std::cout << "   -> [WARN] FreeCamera keyboard hook failed (" << GetLastError() << ").\n";
            g_Ready.store(true, std::memory_order_relaxed);
            QueryPerformanceCounter(&previousTime);

            MSG msg;
            while (GetMessageW(&msg, nullptr, 0, 0) > 0)
            {
                if (msg.hwnd || msg.message != WM_TIMER || msg.wParam != timer)
                {
                    TranslateMessage(&msg);
                    DispatchMessageW(&msg);
                    continue;
                }
                // Drop stale suppressions and mouse deltas on focus transitions.
                const bool foreground = IsGameForeground();
                if (foreground != previousForeground)
                {
                    ResetSuppressedKeys();
                    InterlockedExchange(&g_MouseDX, 0);
                    InterlockedExchange(&g_MouseDY, 0);
                }
                previousForeground = foreground;

                auto& config = Config::Get();

                if (!config.enable_free_cam)
                {
                    if (g_Active.load(std::memory_order_relaxed)) ToggleActive();
                    previousToggle = false;
                    previousLock = false;
                    QueryPerformanceCounter(&previousTime);
                    continue;
                }

                if (!foreground)
                {
                    InterlockedExchange(&g_MouseDX, 0);
                    InterlockedExchange(&g_MouseDY, 0);
                    previousToggle = (GetAsyncKeyState(config.free_cam_key) & 0x8000) != 0;
                    previousLock = (GetAsyncKeyState(config.free_cam_lock_key) & 0x8000) != 0;
                    QueryPerformanceCounter(&previousTime);
                    continue;
                }

                bool toggle =
                    (GetAsyncKeyState(config.free_cam_key) & 0x8000) != 0;
                if (toggle && !previousToggle) ToggleActive();
                previousToggle = toggle;

                bool lockKey =
                    (GetAsyncKeyState(config.free_cam_lock_key) & 0x8000) != 0;
                if (lockKey && !previousLock &&
                    g_Active.load(std::memory_order_relaxed))
                    ToggleLock();
                previousLock = lockKey;

                QueryPerformanceCounter(&currentTime);
                float deltaSeconds = static_cast<float>(
                        currentTime.QuadPart - previousTime.QuadPart) /
                    static_cast<float>(frequency.QuadPart);
                previousTime = currentTime;
                if (deltaSeconds > 0.1f) deltaSeconds = 0.1f;

                if (!g_Active.load(std::memory_order_relaxed) ||
                    g_Locked.load(std::memory_order_relaxed))
                    continue;

                LONG deltaX = InterlockedExchange(&g_MouseDX, 0);
                LONG deltaY = InterlockedExchange(&g_MouseDY, 0);
                g_Yaw += static_cast<float>(deltaX) *
                    config.free_cam_mouse_sensitivity;
                g_Pitch += static_cast<float>(deltaY) *
                    config.free_cam_mouse_sensitivity;
                if (g_Pitch > 89.0f) g_Pitch = 89.0f;
                if (g_Pitch < -89.0f) g_Pitch = -89.0f;

                Camera::Quaternion rotation =
                    Camera::FromYawPitch(g_Yaw, g_Pitch);
                Vector3 forward =
                    Camera::RotateVector(rotation, {0, 0, 1});
                Vector3 right =
                    Camera::RotateVector(rotation, {1, 0, 0});

                float speed = config.free_cam_move_speed;
                if (IsMovementKeyDown(VK_LSHIFT) || IsMovementKeyDown(VK_RSHIFT))
                {
                    speed *= config.free_cam_sprint_mult;
                }
                float step = speed * deltaSeconds;

                Vector3 position = g_FreeCamPos;
                if (IsMovementKeyDown('W'))
                {
                    position.x += forward.x * step;
                    position.y += forward.y * step;
                    position.z += forward.z * step;
                }
                if (IsMovementKeyDown('S'))
                {
                    position.x -= forward.x * step;
                    position.y -= forward.y * step;
                    position.z -= forward.z * step;
                }
                if (IsMovementKeyDown('D'))
                {
                    position.x += right.x * step;
                    position.y += right.y * step;
                    position.z += right.z * step;
                }
                if (IsMovementKeyDown('A'))
                {
                    position.x -= right.x * step;
                    position.y -= right.y * step;
                    position.z -= right.z * step;
                }
                if (IsMovementKeyDown(VK_SPACE)) position.y += step;
                if (IsMovementKeyDown(VK_LCONTROL) || IsMovementKeyDown(VK_RCONTROL)) position.y -= step;
                g_FreeCamPos = position;
            }

            if (keyboardHook) UnhookWindowsHookEx(keyboardHook);
            KillTimer(nullptr, timer);
            if (g_Active.load(std::memory_order_relaxed)) ToggleActive();
            g_Ready.store(false, std::memory_order_relaxed);
            return 0;
        }
    }

    void Init()
    {
        std::cout << "[SCAN] Initializing FreeCamera..." << std::endl;
        if (!Camera::IsReady())
        {
            std::cout << "   -> [ERR] FreeCamera disabled: shared camera access is unavailable."
                << std::endl;
            return;
        }

        const HANDLE inputThread = CreateThread(nullptr, 0, InputThread, nullptr, 0, nullptr);
        if (!inputThread)
        {
            std::cout << "   -> [ERR] FreeCamera input thread failed (" << GetLastError() << ").\n";
            return;
        }
        CloseHandle(inputThread);
        std::cout << "   -> Free-camera input window hook scheduled." << std::endl;
    }

    bool IsActive()
    {
        return g_Active.load(std::memory_order_relaxed);
    }

    void Tick()
    {
        if (!g_Ready.load(std::memory_order_relaxed) ||
            !g_Active.load(std::memory_order_relaxed))
            return;
        ApplyNow();
    }
}
