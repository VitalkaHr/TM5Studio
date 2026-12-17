// Standalone model of the Windows allocation boundary. No privilege changes,
// physical allocations or RAM scans. Only the bookkeeping arrays are real.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <cassert>
#include <cstdio>
#include <cstdlib>

namespace model {
using Word = unsigned long long;
constexpr Word MiB = 1048576;
enum Status { Passed, Stopped, Fault, Pressure };
enum Scenario { Normal, Short, Refused, Cancel, PhysicalLow, CommitLow, NoMap, FreeFailed };
Scenario scenario;
unsigned batches, releases, mappings;
Word held, base, window;
bool cancelled(bool) { return scenario == Cancel && batches == 2; }
bool lowMemory() { return false; }

struct MEMORYSTATUSEX { DWORD dwLength; Word ullTotalPhys, ullAvailPhys, ullAvailPageFile; };
bool GlobalMemoryStatusEx(MEMORYSTATUSEX* s) {
    s->ullTotalPhys = 32768 * MiB;
    s->ullAvailPhys = scenario == PhysicalLow && batches == 2 ? 512 * MiB : 8192 * MiB;
    s->ullAvailPageFile = scenario == CommitLow && batches == 2 ? 512 * MiB : 8192 * MiB;
    return true;
}
void* VirtualAlloc(void*, Word bytes, DWORD flags, DWORD) {
    return flags & MEM_PHYSICAL ? &window : std::calloc(1, bytes);
}
bool VirtualFree(void* p, Word, DWORD) {
    if (p != &window) std::free(p);
    return true;
}
bool AllocateUserPhysicalPages(HANDLE, ULONG_PTR* count, ULONG_PTR* frames) {
    assert(*count && *count <= 4096);
    ++batches;
    if (batches == 3 && scenario == Refused) return false;
    if (batches == 3 && scenario == Short) *count /= 2;
    for (Word i = 0; i < *count; ++i) frames[i] = base + held++;
    return true;
}
bool MapUserPhysicalPages(void* p, ULONG_PTR count, ULONG_PTR* frames) {
    ++mappings;
    assert(p == &window && count == held && frames[count - 1] == base + held - 1);
    return scenario != NoMap;
}
bool FreeUserPhysicalPages(HANDLE, ULONG_PTR* count, ULONG_PTR* frames) {
    ++releases;
    assert(*count == held && held);
    for (Word i = 0; i < held; ++i) assert(frames[i] == base + i);
    held = 0;
    return scenario != FreeFailed;
}

template<unsigned capacity> struct Message {
    unsigned used = 0, fields = 0;
    Word fresh = 0;
    Message& add(const char*) { used += 8; return *this; }
    Message& number(Word n) {
        if (++fields > 5) fresh += n;
        ++used;
        do { ++used; n /= 10; } while (n);
        return *this;
    }
    bool send() {
        assert(used < capacity && fields == 133 && fresh == (base ? held / 2 : held));
        return true;
    }
};

#include "../src/MemCore/coverage.inl"

void test(Scenario mode, unsigned size, Status expected) {
    scenario = mode;
    batches = releases = mappings = 0;
    base = 0;
    coverage::Session session{};
    unsigned reserve = 1024;
    assert(session.prepare(size * MiB, 2, true, 4096));
    assert(session.acquire(true, reserve) == expected);
    if (mode == Normal) {
        assert(batches == size / 16 && session.record(1, true, true) == Passed);
        assert(session.seen.unique == session.pages && session.release());
        base = session.pages / 2;
        assert(session.acquire(true, reserve) == Passed && session.record(2, true, true) == Passed);
        assert(session.seen.unique == session.pages + base);
    } else if (mode != NoMap && mode != FreeFailed) assert(!mappings);
    assert(session.close() == (mode != FreeFailed));
    assert(!held && releases == (mode == Normal ? 2u : 1u));
}
}
int main() {
    using namespace model;
    test(Normal, 512, Passed);
    test(Normal, 1024, Passed);
    test(Short, 1024, Fault);
    test(Refused, 1024, Fault);
    test(Cancel, 1024, Stopped);
    test(PhysicalLow, 1024, Pressure);
    test(CommitLow, 1024, Pressure);
    test(NoMap, 1024, Fault);
    test(FreeFailed, 1024, Passed);
    std::puts("OK AWE model: 512/1024 MiB, overlap, partial/refused, cancel, pressure, map/free failures");
}
