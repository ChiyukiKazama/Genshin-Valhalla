// Compile on Windows with cl /std:c++17 /EHsc GameShortcutsTests.cpp
#include "../../native/MainPlugin/Core/GameShortcuts.h"
#include <cassert>
#include <cstdio>

int main()
{
    using namespace GameShortcuts;
    static_assert(PackBindings(118,119)==0x7776);
    static_assert(PackBindings(118,118)==118);
    static_assert(PackBindings(-1,255)==0);
    KeyEdge key;
    assert(!key.sample(true,true));
    assert(!key.sample(false,true));
    assert(key.sample(true,true));
    assert(!key.sample(true,true));
    assert(!key.sample(false,false));
    assert(!key.sample(true,true));
    assert(!key.sample(false,true));
    assert(key.sample(true,true));
    ClaimSchedule s;
    assert(s.next(1,false,0,true)==ClaimStep::none);
    assert(s.next(0,true,0,true)==ClaimStep::none);
    assert(s.next(1,true,0,true)==ClaimStep::first);
    s.begin(1,50);
    assert(s.next(1,true,649,true)==ClaimStep::none);
    assert(s.next(1,true,650,true)==ClaimStep::second);
    assert(s.next(1,true,651,false)==ClaimStep::none);
    s.begin(1,50);
    assert(s.next(1,false,650,false)==ClaimStep::canceled);
    s.begin(1,50);
    assert(s.next(2,true,650,false)==ClaimStep::canceled);
    s.begin(1,50);
    assert(s.next(1,true,3051,false)==ClaimStep::canceled);
    s.begin(1,0xFFFFFFF0);
    assert(s.next(1,true,584,false)==ClaimStep::second);
    std::puts("Native shortcut assertions passed");
}
