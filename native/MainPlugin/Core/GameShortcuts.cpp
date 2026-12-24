// Adapted from HotkeySupplement, AGPL-3.0. Uses the existing game-thread shortcut callback.
#include "GameShortcuts.h"
#include "../Patterns/Game73.h"
#include "SharedState.h"
#include <array>
#include <atomic>
#include <cstring>

namespace GameShortcuts
{
    using Address = std::uintptr_t;
    using Allocate = Address (__fastcall*)(Address, const void*);
    using Send = void (__fastcall*)(Address, Address, bool, const void*);
    using CanEnter = bool (__fastcall*)(const void*);
    using OpenPage = bool (__fastcall*)(Il2CppString*, Address, Address, Address, Address, const void*);
    struct Layout
    {
        unsigned checksum, rootSlot, clientOffset, connectionOffset, readyOffset, firstType, secondType;
        std::array<unsigned,5> entryManagers;
    };
    constexpr Layout cn{0x15c5773e, 0x56ed890, 0x6560, 0xa8, 0x102, 0x5730c38, 0x571e9b0, {0x5ad0, 0x62c0, 0x8700, 0x7c60, 0x7f00}};
    constexpr Layout os{0x15c6cbcd, 0x56e6850, 0x5de0, 0xa0, 0xdc, 0x572ad08, 0x5717350, {0x5330, 0x5f20, 0x8d90, 0x5e00, 0x7530}};
    static const Layout* game{};
    static Address base{};
    static Allocate allocate{};
    static Send sendRequest{};
    static std::atomic<unsigned> bindings{};

    void Configure(int claim, int forge)
    {
        bindings.store(PackBindings(claim, forge));
    }

    void Init()
    {
        if (!Game73::SelectedImage().Matches()) return;
        base = reinterpret_cast<Address>(GetModuleHandleW(nullptr));
        auto dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(base);
        auto nt = reinterpret_cast<const IMAGE_NT_HEADERS64*>(base + dos->e_lfanew);
        const auto& layout = Offsets::IsOS ? os : cn;
        if (layout.checksum != nt->OptionalHeader.CheckSum) return;
        allocate = reinterpret_cast<Allocate>(Game73::AllocateRequest.Resolve());
        sendRequest = reinterpret_cast<Send>(Game73::SendRequest.Resolve());
        game = &layout;
    }

    bool pointer(Address address) noexcept { return address >= 0x10000 && address <= 0x00007FFFFFFFFFFF; }
    bool read(Address address, void* output, std::size_t size) noexcept
    {
        if (!output || !size || !pointer(address) || size - 1 > 0x00007FFFFFFFFFFF - address) return false;
        auto cursor = address;
        const auto end = address + size;
        while (cursor < end)
        {
            MEMORY_BASIC_INFORMATION info{};
            if (!VirtualQuery(reinterpret_cast<void*>(cursor), &info, sizeof(info)) ||
                info.State != MEM_COMMIT || (info.Protect & (PAGE_GUARD | PAGE_NOACCESS))) return false;
            const auto access = info.Protect & 0xff;
            if (access != PAGE_READONLY && access != PAGE_READWRITE && access != PAGE_WRITECOPY &&
                access != PAGE_EXECUTE_READ && access != PAGE_EXECUTE_READWRITE && access != PAGE_EXECUTE_WRITECOPY)
                return false;
            const auto next = reinterpret_cast<Address>(info.BaseAddress) + info.RegionSize;
            if (next <= cursor) return false;
            cursor = next;
        }
        __try { memcpy(output, reinterpret_cast<const void*>(address), size); return true; }
        __except (EXCEPTION_EXECUTE_HANDLER) { return false; }
    }
    template<class T> bool field(Address object, Address offset, T& value) noexcept
    { return pointer(object) && offset <= 0x00007FFFFFFFFFFF - object && read(object + offset, &value, sizeof(value)); }

    Address root() noexcept
    {
        Address value{};
        return field(base, game->rootSlot, value) && pointer(value) ? value : 0;
    }
    Address client() noexcept
    {
        Address result{}, connection{};
        std::uint8_t ready{};
        return field(root(), game->clientOffset, result) && pointer(result) &&
            field(result, game->connectionOffset, connection) && pointer(connection) &&
            field(result, game->readyOffset, ready) && ready == 1 ? result : 0;
    }

    static bool submit(Address current, unsigned slot)
    {
        Address klass{};
        if (!current || client() != current || !field(base, slot, klass) || !pointer(klass)) return false;
        const auto request = allocate(klass, nullptr);
        if (!pointer(request) || client() != current) return false;
        sendRequest(current, request, false, nullptr);
        return true;
    }

    static void forge()
    {
        auto check = reinterpret_cast<CanEnter>(p_CheckCanEnter.load());
        auto open = reinterpret_cast<OpenPage>(p_CraftPartner.load());
        auto create = reinterpret_cast<tFindString>(p_FindString.load());
        if (!check || !open || !create || !client()) return;
        const auto current = root();
        for (auto offset : game->entryManagers)
        {
            Address manager{};
            if (!field(current, offset, manager) || !pointer(manager)) return;
        }
        if (!check(nullptr)) return;
        if (auto page = create("ForgingPage")) open(page, 0, 0, 0, 0, nullptr);
    }

    bool Update(bool focused, bool pageBusy)
    {
        static ClaimSchedule pending;
        static KeyEdge claimKey, forgeKey;
        static unsigned previous{};
        static bool faulted{};
        const auto keys = bindings.load();
        if (!game || faulted || (!keys && !previous)) return false;
        if (keys != previous)
        {
            pending.reset();
            claimKey = {};
            forgeKey = {};
            previous = keys;
        }
        const int claim = keys & 255, forgeBinding = keys >> 8;
        const bool pressed = claimKey.sample(claim && (GetAsyncKeyState(claim) & 0x8000),
            focused && claim && allocate && sendRequest);
        const bool open = forgeKey.sample(forgeBinding && (GetAsyncKeyState(forgeBinding) & 0x8000),
            focused && forgeBinding);
        if (!pressed && !open && !pending.pending) return false;
        __try
        {
            if (pressed || pending.pending)
            {
                const auto network = focused && !pageBusy ? client() : 0;
                auto step = pending.next(network, focused && !pageBusy, GetTickCount(), pressed);
                if (step == ClaimStep::first && submit(network, game->firstType))
                    pending.begin(network, GetTickCount());
                else if (step == ClaimStep::second)
                    submit(network, game->secondType);
                return !pageBusy;
            }
            if (pageBusy) return false;
            forge();
            return true;
        }
        __except (EXCEPTION_EXECUTE_HANDLER)
        {
            pending.reset();
            faulted = true;
            OutputDebugStringW(L"MainPlugin: game shortcuts unavailable for this session.");
            return false;
        }
    }
}
