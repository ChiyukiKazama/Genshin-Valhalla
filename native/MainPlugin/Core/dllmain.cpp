/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the AGPL-3.0 License.
*/
#include <Windows.h>
#include <thread>
#include <iostream>
#include <cstdio>

#include <string>

#include "../Config/Config.h"
#include "Hooks.h"


#pragma comment(lib, "Gdi32.lib")
#pragma comment(lib, "User32.lib")

inline FILETIME GetFileLastWriteTime(const std::string& path)
{
    FILETIME lastWriteTime = {0, 0};
    WIN32_FILE_ATTRIBUTE_DATA fileInfo;
    if (GetFileAttributesExA(path.c_str(), GetFileExInfoStandard, &fileInfo))
    {
        lastWriteTime = fileInfo.ftLastWriteTime;
    }
    return lastWriteTime;
}

void OpenConsole(const char* title)
{
    if (AllocConsole())
    {
        FILE* f;
        freopen_s(&f, "CONOUT$", "w", stdout);
        freopen_s(&f, "CONOUT$", "w", stderr);
        freopen_s(&f, "CONIN$", "r", stdin);
        SetConsoleTitleA(title);

        std::cout << "[+] Console Allocated" << '\n';
    }
}

void MainWorker(HMODULE hMod)
{

    Config::Load();

    if (Config::Get().debug_console)
    {
        OpenConsole("MainPlugin");
    }


    std::cout << "[*] Initializing Hooks..." << '\n';
    if (!Hooks::Init())
    {
        std::cout << "[!] Hooks::Init Failed!" << '\n';
        return;
    }

    std::cout << "[*] Waiting for GameUpdate..." << '\n';
    while (!Hooks::IsGameUpdateInit())
    {
        Sleep(1000);
    }

    std::string configPath = Config::GetConfigPath();
    FILETIME lastConfigWriteTime = GetFileLastWriteTime(configPath);

    while (true)
    {
        auto& cfg = Config::Get();

        HWND hForeground = GetForegroundWindow();
        DWORD foregroundProcessId = 0;
        if (hForeground)
        {
            GetWindowThreadProcessId(hForeground, &foregroundProcessId);
        }
        bool isFocused = (foregroundProcessId == GetCurrentProcessId());

        if (isFocused && (GetAsyncKeyState(cfg.toggle_key) & 0x8000))
        {
            Config::Load();
            Hooks::TriggerReloadPopup();
            Sleep(500);
        }

        FILETIME currentWriteTime = GetFileLastWriteTime(configPath);

        if (CompareFileTime(&lastConfigWriteTime, &currentWriteTime) != 0)
        {
            Sleep(100);

            Config::Load();
            Hooks::TriggerReloadPopup();

            if (Config::Get().debug_console)
            {
                std::cout << "[*] Automatic reload" << '\n';
            }

            lastConfigWriteTime = GetFileLastWriteTime(configPath);
        }

        Sleep(100);
    }
}

BOOL APIENTRY DllMain(HMODULE hModule, DWORD ul_reason_for_call)
{
    if (ul_reason_for_call == DLL_PROCESS_ATTACH)
    {
        const auto host = GetModuleHandleW(nullptr);
        if (host != GetModuleHandleW(L"YuanShen.exe") && host != GetModuleHandleW(L"GenshinImpact.exe"))
            return TRUE;
        DisableThreadLibraryCalls(hModule);
        std::thread(MainWorker, hModule).detach();
    }
    return TRUE;
}

/*
* 感谢项目https://github.com/SnapHutaoRemasteringProject/Snap.Hutao.Remastered.UnlockerIsland和其开发者对本项目的帮助
 */
