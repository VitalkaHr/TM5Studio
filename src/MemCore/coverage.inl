// Optional AWE mode. Keep the system's PFN array intact and process-local.
// Count identities only after a complete, successful pass.
namespace coverage {
constexpr unsigned maxMiB = 1024;
constexpr unsigned extendedAbove = 256;
constexpr unsigned maxBatchMiB = 16;
constexpr unsigned cells = 128;

Word slotCount(Word pages, unsigned allocations) {
    Word capacity = 1;
    while (capacity < 2 * pages * allocations) capacity *= 2;
    return capacity;
}

// The table is committed before the AWE window. Budget its entire size,
// including slots that have not yet been touched. Round up to whole MiB.
unsigned overhead(Word pages, unsigned allocations) {
    return unsigned((slotCount(pages, allocations) * sizeof(Word) +
        pages * sizeof(ULONG_PTR) + MiB - 1) / MiB);
}

unsigned reserveFloor(Word bytes) {
    return bytes > extendedAbove * MiB ? 1024 : 512;
}

bool fits(unsigned freeMiB, Word pages, Word pageSize, unsigned allocations, unsigned& reserve) {
    reserve = freeMiB / 4;
    unsigned floor = reserveFloor(pages * pageSize);
    if (reserve < floor) reserve = floor;
    return pages * pageSize / MiB + overhead(pages, allocations) + reserve <= freeMiB;
}

bool enableLock() {
    HANDLE token;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES, &token)) return false;
    TOKEN_PRIVILEGES change{};
    change.PrivilegeCount = 1;
    change.Privileges[0].Attributes = SE_PRIVILEGE_ENABLED;
    bool ok = LookupPrivilegeValueW(nullptr, L"SeLockMemoryPrivilege", &change.Privileges[0].Luid) &&
        AdjustTokenPrivileges(token, FALSE, &change, 0, nullptr, nullptr) && GetLastError() == ERROR_SUCCESS;
    CloseHandle(token);
    return ok;
}

struct FrameSet {
    Word* slots;
    Word capacity, unique;

    bool insert(Word frame) {
        // Zero marks an empty slot. Bound probing even if metadata is damaged.
        if (frame == ~Word(0)) return false;
        Word slot = ((frame ^ (frame >> 17)) * 0x9E3779B97F4A7C15ull) & (capacity - 1);
        for (Word n = 0; n < capacity; ++n) {
            if (!slots[slot]) {
                slots[slot] = frame + 1;
                ++unique;
                return true;
            }
            if (slots[slot] == frame + 1) return true;
            slot = (slot + 1) & (capacity - 1);
        }
        return false;
    }
};

struct Growth {
    Word previous = 0;
    unsigned unchanged = 0;

    bool stop(Word unique, unsigned threshold) {
        unchanged = unique == previous ? unchanged + 1 : 0;
        previous = unique;
        return threshold && unchanged >= threshold;
    }
};

bool selfTest() {
    if (slotCount(512 * MiB / 4096, 20) * sizeof(Word) != 64 * MiB ||
        slotCount(1024 * MiB / 4096, 20) * sizeof(Word) != 128 * MiB) return false;
    unsigned reserve = 0;
    if (overhead(262144, 20) != 130 || overhead(262144, 1) != 6 ||
        fits(2177, 262144, 4096, 20, reserve) || !fits(2178, 262144, 4096, 20, reserve) ||
        reserve != 1024 || !fits(8192, 131072, 4096, 20, reserve) || reserve != 2048) return false;
    Growth growth;
    if (growth.stop(8, 2) || growth.stop(8, 2) || growth.stop(9, 2) ||
        growth.stop(9, 2) || !growth.stop(9, 2) || growth.stop(9, 0)) return false;
    Word slots[8] = {};
    FrameSet set{slots, 8, 0};
    return set.insert(0) && set.insert(8) && set.insert(0) && set.insert(16) &&
        set.insert(8) && set.unique == 3 && !set.insert(~Word(0));
}

struct Session {
    FrameSet seen;
    ULONG_PTR* frames;
    ULONG_PTR pages, held;
    Word pageSize, totalBytes;
    unsigned allocations;
    Word* window;

    bool prepare(Word bytes, unsigned passes, bool renew, DWORD page) {
        MEMORYSTATUSEX stats;
        stats.dwLength = sizeof stats;
        if (!GlobalMemoryStatusEx(&stats) || !stats.ullTotalPhys || page < 4096 ||
            MiB % page || !bytes || bytes > maxMiB * MiB) return false;
        totalBytes = stats.ullTotalPhys;
        pageSize = page;
        pages = bytes / page;
        allocations = renew ? passes : 1;
        seen.capacity = slotCount(pages, allocations);
        seen.slots = static_cast<Word*>(VirtualAlloc(nullptr, seen.capacity * sizeof(Word),
            MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE));
        frames = static_cast<ULONG_PTR*>(VirtualAlloc(nullptr, pages * sizeof(ULONG_PTR),
            MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE));
        window = static_cast<Word*>(VirtualAlloc(nullptr, bytes, MEM_RESERVE | MEM_PHYSICAL, PAGE_READWRITE));
        return seen.slots && frames && window;
    }

    // Poll between batches, retaining the exact count even after a short
    // allocation. No worker sees a partially populated or unmapped window.
    Status acquire(bool pipe, unsigned reserve) {
        if (held || !pages) return Fault;
        const Word batch = ((pages * pageSize <= 4 * MiB) ? 1 : maxBatchMiB) * MiB / pageSize;
        const Word physicalReserve = (reserve + overhead(pages, allocations)) * MiB;
        while (held < pages) {
            if (cancelled(pipe)) return Stopped;
            MEMORYSTATUSEX stats;
            stats.dwLength = sizeof stats;
            if (!GlobalMemoryStatusEx(&stats)) return Pressure;
            Word remaining = (pages - held) * pageSize;
            // System commit already reflects the table. Reserve physical
            // headroom as well for its potentially untouched slots.
            if (stats.ullAvailPhys < remaining + physicalReserve ||
                stats.ullAvailPageFile < remaining + reserve * MiB) return Pressure;
            ULONG_PTR requested = pages - held < batch ? pages - held : batch;
            ULONG_PTR count = requested;
            if (!AllocateUserPhysicalPages(GetCurrentProcess(), &count, frames + held)) return Fault;
            held += count;
            if (count != requested) return Fault;
        }
        if (cancelled(pipe)) return Stopped;
        if (lowMemory()) return Pressure;
        return MapUserPhysicalPages(window, held, frames) ? Passed : Fault;
    }

    bool release() {
        if (!held) return true;
        ULONG_PTR count = held;
        bool ok = FreeUserPhysicalPages(GetCurrentProcess(), &count, frames) && count == held;
        // Never retry with an array that may have been partly freed.
        held = 0;
        return ok;
    }

    Status record(unsigned pass, bool map, bool pipe) {
        if (!held || held != pages) return Fault;
        // Only report counts grouped by buffer offset, never frame numbers.
        unsigned fresh[cells];
        ULONG_PTR i = 0;
        for (unsigned cell = 0; cell < cells; ++cell) {
            if (cancelled(pipe)) return Stopped;
            if (!(cell % 16) && lowMemory()) return Pressure;
            Word before = seen.unique;
            ULONG_PTR end = held * (cell + 1) / cells;
            for (; i < end; ++i)
                if (!seen.insert(frames[i])) return Fault;
            fresh[cell] = unsigned(seen.unique - before);
        }
        Message<192 + cells * 5> line;
        line.add("coverage").number(pass).number(pageSize).number(pages)
            .number(seen.unique).number(totalBytes);
        if (map) for (auto value : fresh) line.number(value);
        return line.send() ? Passed : Stopped;
    }

    bool close() {
        bool ok = release();
        if (window && !VirtualFree(window, 0, MEM_RELEASE)) ok = false;
        if (frames && !VirtualFree(frames, 0, MEM_RELEASE)) ok = false;
        if (seen.slots && !VirtualFree(seen.slots, 0, MEM_RELEASE)) ok = false;
        return ok;
    }
};
}
