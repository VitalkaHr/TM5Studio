// Buffers and workers are prepared outside the timed samples.
namespace sweep {
constexpr Word lineBytes = 64;
constexpr Word stride = lineBytes / sizeof(Word);

constexpr unsigned repeats = 5;
Word summarize(Word (&ticks)[repeats], unsigned bit, unsigned& noise) {
    for (unsigned i = 1; i < repeats; ++i) {
        for (unsigned j = i; j && ticks[j] < ticks[j-1]; --j) {
            Word t = ticks[j];
            ticks[j] = ticks[j-1];
            ticks[j-1] = t;
        }
    }
    Word middle = ticks[repeats / 2];
    if (ticks[repeats-1] - ticks[0] > middle / 5) noise |= bit;
    return middle;
}

// Insert each new cache-line offset after a randomly chosen existing one.
// This produces one cycle with no auxiliary permutation array.
void link(Word* data, Word lines) {
    Word seed = 0xD1342543DE82EF95ull;
    data[0] = 0;
    for (Word i = 1; i < lines; ++i) {
        seed ^= seed << 13;
        seed ^= seed >> 7;
        seed ^= seed << 17;
        Word slot = (seed % i) * stride;
        data[i * stride] = data[slot];
        data[slot] = i * stride;
    }
}

bool checkCycle(Word* data, Word lines) {
    link(data, lines);
    Word index = 0;
    for (Word i = 1; i <= lines; ++i) {
        index = data[index];
        if (index >= lines * stride || index % stride || (!index && i != lines)) return false;
    }
    return index == 0;
}

// Bound calibration even if the pilot is abnormally fast.
Word factor(Word targetTicks, Word elapsed) {
    if (!elapsed || elapsed >= targetTicks) return 1;
    Word n = 1 + (targetTicks - 1) / elapsed;
    return n > 32 ? 32 : n;
}

Word fileTicks(FILETIME t) {
    return (Word(t.dwHighDateTime) << 32) | t.dwLowDateTime;
}

struct Cpu {
    Word total, idle, process;
    bool sample() {
        FILETIME i, k, u, created, exited;
        if (!GetSystemTimes(&i, &k, &u)) return false;
        total = fileTicks(k) + fileTicks(u);
        idle = fileTicks(i);
        if (!GetProcessTimes(GetCurrentProcess(), &created, &exited, &k, &u)) return false;
        process = fileTicks(k) + fileTicks(u);
        return true;
    }

    // Per mille of total CPU capacity outside MemCore. 1001 = unavailable.
    unsigned background(Cpu end) const {
        if (end.total <= total || end.idle < idle || end.process < process) return 1001;
        Word span = end.total - total;
        Word used = end.idle - idle + end.process - process;
        if (used >= span) return 0; // Coarse OS accounting may round up.
        return unsigned(((span - used) * 1000 + span / 2) / span);
    }
};

bool selfTest(Word* buffer) {
    unsigned noise = 0;
    Word stable[] = {100, 110, 90, 101, 99}, noisy[] = {111, 90, 100, 100, 95};
    return factor(120, 0) == 1 && factor(120, 1) == 32 && factor(120, 31) == 4 &&
        Cpu{100, 50, 20}.background({300, 150, 80}) == 200 && summarize(stable, 1, noise) == 100 && !noise &&
        summarize(noisy, 2, noise) == 100 && noise == 2 && checkCycle(buffer, 64) && checkCycle(buffer, 1024);
}

Word now() {
    LARGE_INTEGER counter;
    QueryPerformanceCounter(&counter);
    return counter.QuadPart;
}

enum Kernel { Read, Write, Copy };

template<Kernel op>
__attribute__((noinline)) void stream(Word* data, Word* other, Word bytes, Word iterations) {
    auto src = reinterpret_cast<volatile __m128i*>(data);
    auto dst = reinterpret_cast<volatile __m128i*>(other);
    auto value = _mm_set1_epi32(0x5a5a5a5a);
    for (Word n = 0; n < iterations; ++n) {
        for (Word i = 0; i < bytes / sizeof(__m128i); i += 4) {
            for (unsigned j = 0; j < 4; ++j) {
                if constexpr (op == Read) { __m128i v = src[i+j]; (void)v; }
                if constexpr (op == Write) dst[i+j] = value;
                if constexpr (op == Copy) dst[i+j] = src[i+j];
            }
        }
    }
    _mm_mfence();
}

// Published via the start events and unchanged until all done events fire.
unsigned workers;
Word *target, rounds;
Kernel operation;
bool extended;
bool diagnostics;
Word targetTicks;

DWORD WINAPI bandwidth(void* context) {
    auto& j = *static_cast<Job*>(context);
    while (WaitForSingleObject(j.start, INFINITE) == WAIT_OBJECT_0 && !j.quit) {
        Word bytes = (j.end - j.begin) * sizeof(Word);
        auto src = j.data + j.begin;
        auto dst = target + j.begin;
        switch (operation) {
            case Read: stream<Read>(src, dst, bytes, rounds); break;
            case Write: stream<Write>(src, dst, bytes, rounds); break;
            case Copy: stream<Copy>(src, dst, bytes, rounds); break;
        }
        SetEvent(j.done);
    }
    return 0;
}

template<Kernel op>
bool dispatch(Word* src, Word* dst, Word bytes, Word iterations) {
    if (workers == 1) {
        stream<op>(src, dst, bytes, iterations);
        return true;
    }
    operation = op;
    rounds = iterations;
    for (unsigned i = 0; i < workers; ++i)
        if (!SetEvent(jobs[i].start)) return false;
    return WaitForMultipleObjects(workers, ready, TRUE, INFINITE) == WAIT_OBJECT_0;
}

template<Kernel op>
Word measure(Word* src, Word* dst, Word bytes, Word& iterations, bool pipe, unsigned& noise) {
    if (!dispatch<op>(src, dst, bytes, 1)) return 0;
    if (targetTicks) {
        if (cancelled(pipe)) return 0;
        Word start = now();
        if (!dispatch<op>(src, dst, bytes, iterations)) return 0;
        iterations *= factor(targetTicks, now() - start);
    }
    Word ticks[repeats];
    for (auto& sample : ticks) {
        if (cancelled(pipe)) return 0;
        Word start = now();
        if (!dispatch<op>(src, dst, bytes, iterations)) return 0;
        sample = now() - start;
    }
    return summarize(ticks, 2u << op, noise);
}

Status point(Word* src, Word* dst, Word bytes, bool pipe) {
    Word lines = bytes / lineBytes;
    Word minimum = extended ? 524288 : 262144;
    Word hops = lines < minimum ? minimum : lines;
    for (unsigned i = 0; i < workers; ++i) {
        jobs[i].begin = lines * i / workers * stride;
        jobs[i].end = lines * (i + 1) / workers * stride;
    }
    Cpu before{}, after{};
    bool cpuAvailable = diagnostics && before.sample();
    link(src, lines);
    Word latency[repeats];
    // Warm up once, then time full multiples of the cycle length.
    for (unsigned run = 0; run <= repeats; ++run) {
        if (cancelled(pipe)) return Stopped;
        if (lowMemory()) return Pressure;
        Word index = 0;
        const volatile Word* chain = src;
        const Word mask = (lines - 1) * stride;
        Word start = now();
        for (Word i = 0; i < hops; ++i) {
            // Keep a corrupted index in bounds, even during a diagnostic.
            index = chain[index] & mask;
        }
        Word elapsed = now() - start;
        if (index != 0 || !elapsed) return Fault;
        if (run) latency[run - 1] = elapsed;
        else hops *= factor(targetTicks, elapsed);
    }
    // Amortize event wake-up costs for short cache-resident streams.
    Word volume = (extended ? (!targetTicks && workers > 1 && bytes <= MiB ? 256 : 64) : 32) * MiB;
    Word iterations = bytes < volume ? volume / bytes : 1;
    Word writeIterations = iterations, copyIterations = iterations;
    unsigned noise = 0;
    Word delay = summarize(latency, 1, noise);
    Word read = measure<Read>(src, dst, bytes, iterations, pipe, noise);
    if (cancelled(pipe)) return Stopped;
    if (!read) return Fault;
    if (lowMemory()) return Pressure;
    Word write = measure<Write>(src, dst, bytes, writeIterations, pipe, noise);
    if (cancelled(pipe)) return Stopped;
    if (!write) return Fault;
    if (lowMemory()) return Pressure;
    for (Word i = 0; i < bytes / sizeof(Word); ++i)
        if (dst[i] != 0x5a5a5a5a5a5a5a5aull) return Fault;
    Word copy = measure<Copy>(src, dst, bytes, copyIterations, pipe, noise);
    if (cancelled(pipe)) return Stopped;
    if (!read || !write || !copy) return Fault;
    for (Word i = 0; i < bytes / sizeof(Word); ++i)
        if (src[i] != dst[i]) return Fault;
    Line row;
    row.add("point").number(bytes / 1024).number(hops)
        .number(delay).number(bytes * iterations)
        .number(read).number(write).number(copy).number(noise);
    if (diagnostics) {
        unsigned background = cpuAvailable && after.sample() ? before.background(after) : 1001;
        row.number(bytes * writeIterations).number(bytes * copyIterations).number(background);
    }
    return row.send() ? Passed : Stopped;
}

void cacheSizes(DWORD_PTR cpu, DWORD* sizes) {
    DWORD length = 0;
    GetLogicalProcessorInformation(nullptr, &length);
    if (!length) return;
    auto info = static_cast<SYSTEM_LOGICAL_PROCESSOR_INFORMATION*>(
        VirtualAlloc(nullptr, length, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE));
    if (!info) return;
    if (GetLogicalProcessorInformation(info, &length)) {
        for (DWORD i = 0; i < length / sizeof(*info); ++i) {
            if (info[i].Relationship != RelationCache || !(info[i].ProcessorMask & cpu)) continue;
            const auto& c = info[i].Cache;
            if (c.Level >= 1 && c.Level <= 3 && (c.Type == CacheData || c.Type == CacheUnified))
                sizes[c.Level - 1] = c.Size / 1024;
        }
    }
    VirtualFree(info, 0, MEM_RELEASE);
}

Status run(Word* data, Word bytes, bool pipe, unsigned count, int length, bool adaptive) {
    extended = length >= 5;
    diagnostics = length == 6;
    workers = count;
    target = data + bytes / sizeof(Word);
    if (count > 1 && !openTeam(data, bytes / sizeof(Word), count, bandwidth)) return Fault;
    DWORD_PTR allowed, system;
    DWORD caches[3] = {};
    DWORD_PTR cpu = 0;
    if (GetProcessAffinityMask(GetCurrentProcess(), &allowed, &system) && allowed) {
        DWORD_PTR bit = allowed & (~allowed + 1);
        DWORD_PTR remaining = allowed;
        for (unsigned i = 0; count > 1 && i < count; ++i) {
            DWORD_PTR next = remaining & (~remaining + 1);
            if (!next || !SetThreadAffinityMask(jobs[i].thread, next)) return Fault;
            remaining ^= next;
        }
        if (SetThreadAffinityMask(GetCurrentThread(), bit)) cpu = bit;
    }
    if (cpu) cacheSizes(cpu, caches);
    LARGE_INTEGER freq;
    if (!QueryPerformanceFrequency(&freq) || freq.QuadPart <= 0) return Fault;
    Line header;
    header.add("sweep").number(freq.QuadPart).number(cpu != 0)
        .number(caches[0]).number(caches[1]).number(caches[2]);
    if (extended) header.number(count).number(repeats);
    if (adaptive) {
        constexpr unsigned targetMs = 12;
        targetTicks = Word(freq.QuadPart) * targetMs / 1000;
        header.number(targetMs);
    } else if (diagnostics) header.number(0);
    if (!header.send()) return Stopped;
    Word* dst = data + bytes / sizeof(Word);
    for (Word i = 0; i < bytes / sizeof(Word); ++i) {
        if (!(i % 131072)) {
            if (cancelled(pipe)) return Stopped;
            if (lowMemory()) return Pressure;
        }
        data[i] = pattern(i, 1, 5);
        dst[i] = ~data[i];
    }
    for (Word size = 4096; size <= bytes; size *= 2) {
        if (cancelled(pipe)) return Stopped;
        if (lowMemory()) return Pressure;
        Status status = point(data, dst, size, pipe);
        if (status != Passed) return status;
    }
    return Passed;
}
}
