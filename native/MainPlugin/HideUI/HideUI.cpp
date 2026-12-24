/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the AGPL-3.0 License.
*/
#include "HideUI.h"
#include "UIDLabel.h"
#include "../Patterns/Patterns.h"
#include "../Config/Config.h"
#include "../Core/Utils.h"
#include <iostream>
#include <ctime>
#include "../Patterns/Game73.h"
#include <optional>

static HWND g_hGameWindow = NULL;
static const char* g_profile_birthday_resolved_target = nullptr;

static void* g_profile_uid_cached = nullptr;
static bool g_profile_uid_hidden_by_plugin = false;
static void* g_profile_bday_cached = nullptr;
static bool g_profile_bday_hidden_by_plugin = false;


bool CheckWindowFocused(HWND window)
{
    if (!window) return false;
    DWORD foregroundProcessId = 0;
    GetWindowThreadProcessId(window, &foregroundProcessId);
    return foregroundProcessId == GetCurrentProcessId();
}

namespace
{
    std::mutex uidMutex;
    std::optional<std::string> uidReplacement;
    std::atomic<bool> uidEnabled{false};
    std::atomic<bool> uidPending{false};
    UIDLabel::State uidState;
    std::atomic<uintptr_t> knownLabel{0};
    using WriteLabel = void (*)(void*, Il2CppString*, const void*);

    void* FindUIDLabel(tFindString create)
    {
        using Component = void* (*)(void*, Il2CppString*, const void*);
        static auto component = reinterpret_cast<Component>(Game73::ComponentByName.Resolve());
        auto find = reinterpret_cast<tFindGameObject>(p_FindGameObject.load());
        if (!component || !find || !create) return nullptr;
        auto path = create(GameStrings::UIDPathWatermark);
        auto obj = path ? find(path) : nullptr;
        auto type = obj ? create("Text") : nullptr;
        return type ? component(obj, type, nullptr) : nullptr;
    }

    std::string ToUtf8(const Il2CppString* label)
    {
        if (!label || !label->length) return {};
        const int len = WideCharToMultiByte(CP_UTF8, 0, label->chars, label->length, nullptr, 0, nullptr, nullptr);
        std::string text(len, '\0');
        WideCharToMultiByte(CP_UTF8, 0, label->chars, label->length, text.data(), len, nullptr, nullptr);
        return text;
    }
}

void SetUIDOptions(bool hidden, const char* custom)
{
    std::lock_guard<std::mutex> lock(uidMutex);
    std::optional<std::string> next;
    if (hidden) next = "";
    else if (custom && *custom && MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, custom, -1, nullptr, 0))
        next = custom;
    if (next == uidReplacement) return;
    uidReplacement = std::move(next);
    uidEnabled.store(uidReplacement.has_value());
    uidPending.store(true);
}

std::atomic<void*> o_LabelText{nullptr};

static Il2CppString* DisplayText(void* label, Il2CppString* value, tFindString create, bool gameWrite)
{
    if (value && (value->length < 0 || value->length > 512)) return value;
    auto text = ToUtf8(value);
    std::string display;
    {
        std::lock_guard<std::mutex> lock(uidMutex);
        display = uidState.Display(reinterpret_cast<uintptr_t>(label), text, uidReplacement, gameWrite);
        knownLabel.store(uidState.owner);
    }
    if (text == display) return value;
    auto replacement = create(display.c_str());
    return replacement ? replacement : value;
}

void OnLabelText(void* label, Il2CppString* value, const void* method)
{
    auto write = reinterpret_cast<WriteLabel>(o_LabelText.load());
    if (!write) return;
    if (uidEnabled.load(std::memory_order_relaxed) && label &&
        (reinterpret_cast<uintptr_t>(label) == knownLabel.load(std::memory_order_relaxed) ||
         (value && value->length > 0 && value->length <= 128 &&
          UIDLabel::Candidate({value->chars, static_cast<size_t>(value->length)}))))
    {
        SafeInvoke([&]
        {
            auto create = reinterpret_cast<tFindString>(p_FindString.load());
            auto current = FindUIDLabel(create);
            if (current == label)
                value = DisplayText(label, value, create, true);
            else if (!current)
                uidPending.store(true); // The new canvas may still be inactive during its first write.
        });
    }
    write(label, value, method);
}

void OnUIDVisible()
{
    if (!uidEnabled.load() && !knownLabel.load()) return;
    uidPending.store(true);
    UpdateHideUID();
}

// Only consume configuration/activation events. No timer, UI tree scan or cached pointer access.
void UpdateHideUID()
{
    if (!uidPending.load(std::memory_order_relaxed) || !uidPending.exchange(false)) return;
    using ReadLabel = Il2CppString* (*)(void*, const void*);
    static auto get = reinterpret_cast<ReadLabel>(Game73::GetLabelText.Resolve());
    auto write = reinterpret_cast<WriteLabel>(o_LabelText.load());
    if (!write) write = reinterpret_cast<WriteLabel>(Game73::SetLabelText.Resolve());
    auto create = reinterpret_cast<tFindString>(p_FindString.load());
    if (!get || !write || !create) return;
    SafeInvoke([&]
    {
        auto label = FindUIDLabel(create);
        if (!label) return;
        auto value = get(label, nullptr);
        auto replacement = DisplayText(label, value, create, false);
        if (replacement != value) write(label, replacement, nullptr);
    });
}

void UpdateHideMainUI()
{
    auto& config = Config::Get();
    if (!config.hide_main_ui) return;

    static float last_check_time = 0.0f;

    auto SetActive = (tSetActive)o_SetActive.load();
    if (!SetActive) return;

    float current_time = (float)clock() / CLOCKS_PER_SEC;
    if (current_time - last_check_time > 2.0f)
    {
        last_check_time = current_time;

        auto FindString = (tFindString)p_FindString.load();
        auto FindGameObject = (tFindGameObject)p_FindGameObject.load();

        if (FindString && FindGameObject)
        {
            auto str_obj = FindString(GameStrings::UIDPathMain);
            if (str_obj)
            {
                void* foundObj = FindGameObject(str_obj);
                if (foundObj)
                {
                    SetActive(foundObj, false);
                }
            }
        }
    }
}

static bool SetProfileUIDActive(bool active)
{
    auto SetActive = (tSetActive)o_SetActive.load();
    if (!SetActive) return false;

    auto FindString = (tFindString)p_FindString.load();
    auto FindGameObject = (tFindGameObject)p_FindGameObject.load();
    if (!FindString || !FindGameObject) return false;

    bool updated = false;
    SafeInvoke([&]
    {
        void* go = nullptr;
        auto str_obj = FindString(GameStrings::ProfileUIDPath);
        if (str_obj) go = FindGameObject(str_obj);
        if (!go) go = g_profile_uid_cached; // inactive objects are invisible to Find
        if (go)
        {
            SetActive(go, active);
            g_profile_uid_cached = go;
            updated = true;
        }
    });
    return updated;
}

static bool SetProfileBirthdayActive(bool active)
{
    auto& config = Config::Get();

    auto SetActive = (tSetActive)o_SetActive.load();
    if (!SetActive) return false;

    auto FindString = (tFindString)p_FindString.load();
    auto FindGameObject = (tFindGameObject)p_FindGameObject.load();
    if (!FindString || !FindGameObject) return false;

    bool updated = false;
    SafeInvoke([&]
    {
        void* go = nullptr;
        if (g_profile_birthday_resolved_target)
        {
            auto str_obj = FindString(g_profile_birthday_resolved_target);
            if (str_obj) go = FindGameObject(str_obj);
            if (!go) go = g_profile_bday_cached;
            if (go)
            {
                SetActive(go, active);
                g_profile_bday_cached = go;
                updated = true;
            }
            return;
        }

        for (const char* target : GameStrings::ProfileBirthdayTargets)
        {
            auto str_obj = FindString(target);
            if (!str_obj) continue;

            void* foundObj = FindGameObject(str_obj);
            if (foundObj)
            {
                SetActive(foundObj, active);
                g_profile_bday_cached = foundObj;
                g_profile_birthday_resolved_target = target;
                updated = true;
                if (!active && config.debug_console)
                {
                    std::cout << "[HideUI] Profile birthday hidden via: "
                        << target << std::endl;
                }
                break;
            }
        }

        if (!updated && g_profile_bday_cached)
        {
            SetActive(g_profile_bday_cached, active);
            updated = true;
        }
    });
    return updated;
}

void ApplyProfilePrivacyState()
{
    const auto& config = Config::Get();
    const bool hideUid = config.hide_profile_uid;
    const bool hideBirthday = config.hide_profile_birthday;

    if (hideUid)
    {
        if (SetProfileUIDActive(false)) g_profile_uid_hidden_by_plugin = true;
    }
    else if (g_profile_uid_hidden_by_plugin)
    {
        if (SetProfileUIDActive(true)) g_profile_uid_hidden_by_plugin = false;
    }

    if (hideBirthday)
    {
        if (SetProfileBirthdayActive(false)) g_profile_bday_hidden_by_plugin = true;
    }
    else if (g_profile_bday_hidden_by_plugin)
    {
        if (SetProfileBirthdayActive(true)) g_profile_bday_hidden_by_plugin = false;
    }
}

void UpdateTitleWatermark()
{
    if (!Config::Get().enable_custom_title) return;

    if (!g_hGameWindow || !IsWindow(g_hGameWindow))
    {
        HWND hForeground = GetForegroundWindow();
        if (hForeground && CheckWindowFocused(hForeground))
        {
            g_hGameWindow = hForeground;
        }
    }

    if (!g_hGameWindow) return;

    static ULONGLONG lastTick = 0;
    ULONGLONG currentTick = GetTickCount64();
    if (currentTick - lastTick < 500) return;
    lastTick = currentTick;

    SetWindowTextA(g_hGameWindow, Config::Get().custom_title_text.c_str());
}

void WINAPI hk_SetupQuestBanner(void* __this)
{
    auto& cfg = Config::Get();
    auto findStr = (tFindString)p_FindString.load();
    auto findGO = (tFindGameObject)p_FindGameObject.load();
    auto setActive = (tSetActive)o_SetActive.load();

    if (IsValid(findStr) && IsValid(findGO) && IsValid(setActive))
    {
        static bool s_is_hidden = false;

        if (cfg.hide_quest_banner)
        {
            static ULONGLONG last_check_time = 0;
            ULONGLONG current_time = GetTickCount64();

            if (current_time - last_check_time >= 500)
            {
                last_check_time = current_time;
                bool found = false;

                SafeInvoke([&]
                {
                    auto s = findStr(GameStrings::QuestBannerPath);
                    if (s)
                    {
                        auto go = findGO(s);
                        if (go)
                        {
                            setActive(go, false);
                            found = true;
                        }
                    }
                });

                s_is_hidden = found;
            }

            if (s_is_hidden) return;
        }
        else
        {
            s_is_hidden = false;
        }
    }

    auto orig = (tSetupQuestBanner)o_SetupQuestBanner.load();
    if (orig) orig(__this);
}

void WINAPI hk_ShowDamage(void* a, int b, int c, int d, float e, Il2CppString* f, void* g, void* h, int i, bool j,
                          float k, bool l, bool m, float n, void* method)
{
    if (Config::Get().disable_show_damage_text) return;
    auto orig = (tShowDamage)o_ShowDamage.load();
    if (orig) orig(a, b, c, d, e, f, g, h, i, j, k, l, m, n, method);
}
