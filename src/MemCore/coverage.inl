// Optional AWE mode. Keep the system's PFN array intact and process-local.
// Count identities only after a complete, successful pass.
namespace coverage {
constexpr unsigned maxMiB = 256;
constexpr unsigned cells = 128;

Word slotCount(Word pages, unsigned allocations) {
    Word capacity = 1;
    while (capacity < 2 * pages * allocations) capacity *= 2;
    return capacity;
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
    Word* window;

    bool prepare(Word bytes, unsigned passes, bool renew, DWORD page) {
        MEMORYSTATUSEX stats;
        stats.dwLength = sizeof stats;
        if (!GlobalMemoryStatusEx(&stats) || !stats.ullTotalPhys || page < 4096 ||
            MiB % page || !bytes || bytes > maxMiB * MiB) return false;
        totalBytes = stats.ullTotalPhys;
        pageSize = page;
        pages = bytes / page;
        seen.capacity = slotCount(pages, renew ? passes : 1);
        seen.slots = static_cast<Word*>(VirtualAlloc(nullptr, seen.capacity * sizeof(Word),
            MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE));
        frames = static_cast<ULONG_PTR*>(VirtualAlloc(nullptr, pages * sizeof(ULONG_PTR),
            MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE));
        window = static_cast<Word*>(VirtualAlloc(nullptr, bytes, MEM_RESERVE | MEM_PHYSICAL, PAGE_READWRITE));
        return seen.slots && frames && window;
    }

    bool acquire() {
        ULONG_PTR count = pages;
        if (held || !AllocateUserPhysicalPages(GetCurrentProcess(), &count, frames)) return false;
        held = count;
        return held == pages && MapUserPhysicalPages(window, held, frames);
    }

    bool release() {
        if (!held) return true;
        ULONG_PTR count = held;
        bool ok = FreeUserPhysicalPages(GetCurrentProcess(), &count, frames) && count == held;
        // Never retry with an array that may have been partly freed.
        held = 0;
        return ok;
    }

    bool record(unsigned pass, bool map) {
        if (!held || held != pages) return false;
        // Only report counts grouped by buffer offset, never frame numbers.
        unsigned fresh[cells];
        ULONG_PTR i = 0;
        for (unsigned cell = 0; cell < cells; ++cell) {
            Word before = seen.unique;
            ULONG_PTR end = held * (cell + 1) / cells;
            for (; i < end; ++i)
                if (!seen.insert(frames[i])) return false;
            fresh[cell] = unsigned(seen.unique - before);
        }
        Message<192 + cells * 5> line;
        line.add("coverage").number(pass).number(pageSize).number(pages)
            .number(seen.unique).number(totalBytes);
        if (map) for (auto value : fresh) line.number(value);
        return line.send();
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
