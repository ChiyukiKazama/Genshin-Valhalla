// Adapted from HotkeySupplement, AGPL-3.0. Only commission and forge actions.
#pragma once
#include <cstdint>

namespace GameShortcuts
{
    void Init();
    void Configure(int claim, int forge);
    bool Update(bool focused, bool pageBusy);

    // A key must be released while focused before it can trigger an action.
    struct KeyEdge
    {
        bool armed{};
        bool sample(bool down, bool active) noexcept
        {
            if (!active) { armed = false; return false; }
            if (!down) { armed = true; return false; }
            const bool pressed = armed;
            armed = false;
            return pressed;
        }
    };

    enum class ClaimStep { none, first, second, canceled };
    struct ClaimSchedule
    {
        static constexpr std::uint32_t delay = 600;
        static constexpr std::uint32_t expiry = 3000;
        std::uintptr_t client{};
        std::uint32_t started{};
        bool pending{};

        void reset() noexcept { client = 0; started = 0; pending = false; }
        void begin(std::uintptr_t current, std::uint32_t now) noexcept
        { client = current; started = now; pending = true; }

        ClaimStep next(std::uintptr_t current, bool active, std::uint32_t now,
                       bool pressed) noexcept
        {
            if (pending)
            {
                // Unsigned subtraction handles GetTickCount's 49-day wraparound.
                const auto elapsed = now - started;
                if (!active || !current || current != client || elapsed > expiry)
                { reset(); return ClaimStep::canceled; }
                if (elapsed >= delay) { reset(); return ClaimStep::second; }
                return ClaimStep::none;
            }
            return active && current && pressed ? ClaimStep::first : ClaimStep::none;
        }
    };

    constexpr unsigned PackBindings(int claim, int forge)
    {
        if (claim < 1 || claim > 254) claim = 0;
        if (forge < 1 || forge > 254 || forge == claim) forge = 0;
        return static_cast<unsigned>(claim | (forge << 8));
    }
}
