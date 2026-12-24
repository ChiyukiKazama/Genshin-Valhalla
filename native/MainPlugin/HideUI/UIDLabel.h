#pragma once
#include <cstdint>
#include <optional>
#include <string>
#include <string_view>

namespace UIDLabel
{
    // Only a prefilter for discovering a replacement component. The full path and
    // component identity still have to match before any text can be changed.
    inline bool Candidate(std::wstring_view text)
    {
        if (text.size() < 3 || text.size() > 128) return false;
        if (text.find(L"UID") != std::wstring_view::npos) return true;
        return (text.size() == 9 || text.size() == 10) &&
            text.find_first_not_of(L"0123456789") == std::wstring_view::npos;
    }

    struct State
    {
        uintptr_t owner = 0; // Identity only. Never dereference a previous managed object.
        std::string original;
        std::string applied;

        // A game write supplies the newest real text. A visibility event may instead
        // read back our own display value and must not save it as the original.
        std::string Display(uintptr_t id, const std::string& text,
                            const std::optional<std::string>& replacement, bool gameWrite)
        {
            if (!replacement)
            {
                auto result = !gameWrite && owner == id && text == applied ? original : text;
                *this = {};
                return result;
            }
            // The loading screen can clear the label before writing the UID again.
            // Keep the last real value across an empty write on the same component.
            if (id != owner || (!text.empty() && (gameWrite || text != applied))) original = text;
            owner = id;
            applied = *replacement;
            return applied;
        }
    };
}
