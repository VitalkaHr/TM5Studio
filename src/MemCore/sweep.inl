// Single-worker working-set sweep. Timing includes only the kernels and
// their loop overhead. The buffers are faulted in before the first sample.
namespace sweep {
constexpr Word lineBytes = 64;
constexpr Word stride = lineBytes / sizeof(Word);

Word median(Word a, Word b, Word c) {
    if (a > b) { Word t = a; a = b; b = t; }
    if (b > c) b = c;
    return a > b ? a : b;
}

Word summarize(const Word (&ticks)[3], unsigned bit, unsigned& noise) {
    Word lo = ticks[0], hi = ticks[0];
    for (Word value : ticks) {
        if (value > hi) hi = value;
        if (value < lo) lo = value;
    }
    Word middle = median(ticks[0], ticks[1], ticks[2]);
    if (hi - lo > middle / 5) noise |= bit;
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

bool selfTest(Word* buffer) {
    unsigned noise = 0;
    return summarize({100, 110, 90}, 1, noise) == 100 && !noise &&
        summarize({111, 90, 100}, 2, noise) == 100 && noise == 2 &&
        median(2, 1, 3) == 2 && median(3, 2, 1) == 2 && median(1, 1, 2) == 1
        && checkCycle(buffer, 64) && checkCycle(buffer, 1024);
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

template<Kernel op>
Word measure(Word* src, Word* dst, Word bytes, Word iterations, bool pipe, unsigned& noise) {
    stream<op>(src, dst, bytes, 1);
    Word ticks[3];
    for (auto& sample : ticks) {
        if (cancelled(pipe)) return 0;
        Word start = now();
        stream<op>(src, dst, bytes, iterations);
        sample = now() - start;
    }
    return summarize(ticks, 2u << op, noise);
}

Status point(Word* src, Word* dst, Word bytes, bool pipe) {
    Word lines = bytes / lineBytes;
    Word hops = lines < 262144 ? 262144 : lines;
    link(src, lines);
    Word latency[3];
    // Warm up once, then time three full multiples of the cycle length.
    for (unsigned run = 0; run < 4; ++run) {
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
    }
    Word iterations = bytes < 32 * MiB ? 32 * MiB / bytes : 1;
    unsigned noise = 0;
    Word delay = summarize(latency, 1, noise);
    Word read = measure<Read>(src, dst, bytes, iterations, pipe, noise);
    if (cancelled(pipe)) return Stopped;
    if (lowMemory()) return Pressure;
    Word write = measure<Write>(src, dst, bytes, iterations, pipe, noise);
    if (cancelled(pipe)) return Stopped;
    if (lowMemory()) return Pressure;
    for (Word i = 0; i < bytes / sizeof(Word); ++i)
        if (dst[i] != 0x5a5a5a5a5a5a5a5aull) return Fault;
    Word copy = measure<Copy>(src, dst, bytes, iterations, pipe, noise);
    if (cancelled(pipe)) return Stopped;
    if (!read || !write || !copy) return Fault;
    for (Word i = 0; i < bytes / sizeof(Word); ++i)
        if (src[i] != dst[i]) return Fault;
    return Line().add("point").number(bytes / 1024).number(hops)
        .number(delay).number(bytes * iterations)
        .number(read).number(write).number(copy).number(noise).send() ? Passed : Stopped;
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

Status run(Word* data, Word bytes, bool pipe) {
    DWORD_PTR allowed, system;
    DWORD caches[3] = {};
    DWORD_PTR cpu = 0;
    if (GetProcessAffinityMask(GetCurrentProcess(), &allowed, &system) && allowed) {
        DWORD_PTR bit = DWORD_PTR(1) << GetCurrentProcessorNumber();
        if (!(allowed & bit)) bit = allowed & (~allowed + 1);
        if (SetThreadAffinityMask(GetCurrentThread(), bit)) cpu = bit;
    }
    if (cpu) cacheSizes(cpu, caches);
    LARGE_INTEGER freq;
    if (!QueryPerformanceFrequency(&freq) || freq.QuadPart <= 0) return Fault;
    if (!Line().add("sweep").number(freq.QuadPart).number(cpu != 0)
        .number(caches[0]).number(caches[1]).number(caches[2]).send()) return Stopped;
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
