#include "../../native/MainPlugin/HideUI/UIDLabel.h"
#include <cassert>
#include <cstdio>

int main()
{
    using namespace UIDLabel;
    assert(Candidate(L"UID: 123456789"));
    assert(Candidate(L"<color=#ffccaa>UID：123456789</color>"));
    assert(Candidate(L"1234567890"));
    assert(!Candidate(L""));
    assert(!Candidate(L"开始挑战"));
    assert(!Candidate(L"12345"));
    State state;
    const std::optional<std::string> custom = "旅行者";
    assert(state.Display(1, "UID: 1", custom, false) == *custom);
    for (int n=0; n<100; ++n)
    {
        assert(state.Display(1, "UID: 1", custom, true) == *custom);
        assert(state.Display(1, *custom, custom, false) == *custom);
    }
    assert(state.Display(1, "UID: 2", custom, true) == *custom);
    assert(state.Display(1, "", custom, true) == *custom);
    assert(state.original == "UID: 2");
    assert(state.Display(1, *custom, "", false).empty());
    assert(state.Display(1, "", "替换", false) == "替换");
    assert(state.Display(1, "替换", std::nullopt, false) == "UID: 2");
    assert(state.owner == 0);
    assert(state.Display(2, "UID: 3", custom, true) == *custom);
    assert(state.Display(3, "UID: 4", custom, true) == *custom);
    assert(state.Display(3, *custom, std::nullopt, false) == "UID: 4");
    assert(state.Display(4, "UID: 5", custom, true) == *custom);
    assert(state.Display(5, "UID: 6", std::nullopt, false) == "UID: 6");
    assert(state.Display(6, "UID: 7", custom, true) == *custom);
    assert(state.Display(6, "UID: 8", std::nullopt, true) == "UID: 8");
    puts("UID label state checks passed");
}
