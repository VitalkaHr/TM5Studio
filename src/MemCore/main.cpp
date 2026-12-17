#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shellapi.h>
#include <tlhelp32.h>
#include <cpuid.h>
#include <immintrin.h>

namespace {
using Word = unsigned long long;
constexpr Word MiB = 1ull << 20;
enum Status { Passed, Mismatch, Stopped, Fault, Invalid, Pressure, Plateau };
// Events publish job state. These independent stop flags only need atomic
// reads; polling must not write to a cache line shared by all workers.
LONG interrupted;
BOOL WINAPI interrupt(DWORD signal) {
    if (signal != CTRL_C_EVENT && signal != CTRL_BREAK_EVENT) return FALSE;
    __atomic_store_n(&interrupted, 1, __ATOMIC_RELAXED);
    return TRUE;
}

bool cancelled(bool pipe) {
    if (__atomic_load_n(&interrupted, __ATOMIC_RELAXED)) return true;
    DWORD bytes = 0;
    return pipe && (!PeekNamedPipe(GetStdHandle(STD_INPUT_HANDLE), nullptr, 0,
                                  nullptr, &bytes, nullptr) || bytes != 0);
}

// Bounded ASCII messages, one per line. No locale or runtime DLL required.
template<unsigned capacity>
struct Message {
    char data[capacity];
    unsigned used = 0;
    void put(char c) { if (used < sizeof data) data[used++] = c; }
    Message& add(const char* s) {
        while (*s) put(*s++);
        return *this;
    }
    Message& number(Word value, unsigned base = 10) {
        char digits[20];
        unsigned count = 0;
        do {
            digits[count++] = "0123456789ABCDEF"[value % base];
            value /= base;
        } while (value);
        put(' ');
        while (count) put(digits[--count]);
        return *this;
    }
    bool send() {
        if (used == capacity) return false;
        put('\n');
        DWORD written;
        return WriteFile(GetStdHandle(STD_OUTPUT_HANDLE), data, used, &written, nullptr)
            && written == used;
    }
};
using Line = Message<192>;

Word pattern(Word index, unsigned pass, unsigned kind) {
    if (kind < 2)
        return ((index ^ kind) & 1) ? 0xAAAAAAAAAAAAAAAAull : 0x5555555555555555ull;
    if (kind == 5) {
        // Counter-based sequence, reproducible regardless of thread partitioning.
        Word x = index ^ (Word(pass) * 0xD1342543DE82EF95ull);
        x ^= x >> 12;
        x ^= x << 25;
        x ^= x >> 27;
        return x * 0x2545F4914F6CDD1Dull;
    }
    if (kind >= 3) {
        Word bit = 1ull << ((index + pass - 1) & 63);
        return kind == 3 ? bit : ~bit;
    }
    Word x = (index + (Word(pass) << 32)) * 0x9E3779B97F4A7C15ull;
    return x ^ (x >> 29);
}

struct Result {
    unsigned pass = 0, kind = 0;
    Word offset = 0, expected = 0, actual = 0;
    unsigned thread = 0, phase = 0;
};

constexpr unsigned march = 6, moving = 7, blockMove = 8, stripes = 9, pageStride = 10, maxThreads = 16;
constexpr unsigned phases[] = {2, 2, 2, 2, 2, 2, 6, 4, 3, 4, 2, 40, 4, 4, 2, 2, 3, 6};
constexpr unsigned kinds = 11, allKinds = sizeof phases / sizeof phases[0];
constexpr Word blockWords = 4096 / sizeof(Word), pairWords = 2 * blockWords;
struct Job {
    HANDLE start, done, thread;
    Word *data, begin, end;
    unsigned pass, kind, phase;
    Word scratch[blockWords];
    bool read, quit, avx;
    Result failure;
};
Job jobs[maxThreads];
HANDLE ready[maxThreads];
LONG failed;

bool avxAvailable() {
    unsigned a, b, c, d;
    __cpuid(0, a, b, c, d);
    if (a < 7) return false;
    __cpuid(1, a, b, c, d);
    if ((c & (bit_OSXSAVE | bit_AVX)) != (bit_OSXSAVE | bit_AVX)) return false;
    asm volatile("xgetbv" : "=a"(a), "=d"(d) : "c"(0));
    if ((a & 6) != 6) return false;
    __cpuid_count(7, 0, a, b, c, d);
    return (b & bit_AVX2) != 0;
}

// Workers reserve distinct slots. Only the controller reads them after the phase barrier.
constexpr unsigned maxErrors = 1000;
Result issues[maxErrors];
unsigned errorLimit, errorCount, emitted;
bool trace, recheck;
struct Observation { Word tick; unsigned trials, hits; };
Observation observations[maxErrors];

// Only the owning worker touches this word. Restore it before the algorithm
// resumes (including the write half of a March read-modify-write phase).
void verifyWord(volatile Word* address, Word expected, Observation& observation) {
    const Word saved = *address;
    for (unsigned n = 0; n < 100 && !cancelled(false); ++n) {
        *address = expected;
        _mm_mfence();
        if (*address != expected) ++observation.hits;
        ++observation.trials;
    }
    *address = saved;
}

bool mismatch(Job& j, Word i, Word actual, Word expected) {
    Result event{j.pass, j.kind, i * sizeof(Word), expected, actual, unsigned(&j - jobs) + 1, j.phase};
    if (errorLimit) {
        unsigned slot = __atomic_load_n(&errorCount, __ATOMIC_RELAXED);
        do {
            if (slot >= errorLimit) return true;
        } while (!__atomic_compare_exchange_n(&errorCount, &slot, slot + 1, false,
                                               __ATOMIC_RELAXED, __ATOMIC_RELAXED));
        if (trace) {
            observations[slot] = {GetTickCount64(), 0, 0};
            if (recheck) verifyWord(j.data + i, expected, observations[slot]);
        }
        issues[slot] = event;
        if (slot + 1 < errorLimit) return false;
    } else j.failure = event;
    __atomic_store_n(&failed, 1, __ATOMIC_RELAXED);
    return true;
}

// Aligned blocks. Only the two alternating patterns repeat every two words.
// Preserve the original vector on a mismatch, since a second load could differ.
void sseBlock(Job& j, Word i, Word end) {
    auto expected = _mm_set_epi64x(pattern(1, j.pass, j.kind), pattern(0, j.pass, j.kind));
    for (; i < end; i += 2) {
        auto p = reinterpret_cast<__m128i*>(j.data + i);
        if (!j.read) _mm_store_si128(p, expected);
        else {
            auto value = _mm_load_si128(p);
            int mask = _mm_movemask_epi8(_mm_cmpeq_epi8(value, expected));
            if (mask != 65535) {
                Word lane[2];
                _mm_storeu_si128(reinterpret_cast<__m128i*>(lane), value);
                for (unsigned k = 0; k < sizeof lane / sizeof *lane; ++k) {
                    Word want = pattern(i + k, j.pass, j.kind);
                    if (lane[k] != want && mismatch(j, i + k, lane[k], want)) return;
                }
            }
        }
    }
}

__attribute__((target("avx2"), noinline))
void avxBlock(Job& j, Word i, Word end) {
    auto expected = _mm256_broadcastsi128_si256(
        _mm_set_epi64x(pattern(1, j.pass, j.kind), pattern(0, j.pass, j.kind)));
    for (; i < end; i += 4) {
        auto p = reinterpret_cast<__m256i*>(j.data + i);
        if (!j.read) _mm256_store_si256(p, expected);
        else {
            auto value = _mm256_load_si256(p);
            int mask = _mm256_movemask_epi8(_mm256_cmpeq_epi64(value, expected));
            if (mask != -1) {
                Word lane[4];
                _mm256_storeu_si256(reinterpret_cast<__m256i*>(lane), value);
                for (unsigned k = 0; k < sizeof lane / sizeof *lane; ++k) {
                    Word want = pattern(i + k, j.pass, j.kind);
                    if (lane[k] != want && mismatch(j, i + k, lane[k], want)) return;
                }
            }
        }
    }
}

// Every phase starts after the preceding phase has completed on all workers.
// Direction is monotonic within each partition, including across chunk boundaries.
bool descending(unsigned kind, unsigned phase) {
    return (kind == march && (phase == 3 || phase == 4)) ||
           ((kind == moving || kind == stripes) && phase == 2);
}

Word expectedAt(Word index, unsigned pass, unsigned kind, unsigned phase) {
    if (kind == stripes) {
        bool high = ((index / 8 + pass) & 1) != 0;
        return high != (phase == 2) ? ~Word(0) : 0;
    }
    if (kind == pageStride) return (index * sizeof(Word)) ^ (Word(pass) << 48);
    if (kind == march) return phase == 2 || phase == 4 ? ~Word(0) : 0;
    if (kind == moving) {
        Word base = pattern(index, pass, 5);
        return phase == 2 ? ~base : base;
    }
    // A block's contents travel with its original index.
    return pattern(phase == 2 ? (index ^ blockWords) : index, pass, 2);
}

// Resolve the algorithm once per chunk, outside the per-word loops.
template<unsigned kind>
void scalarBlock(Job& j, Word begin, Word end) {
    if (!j.read) {
        for (Word i = begin; i < end; ++i) j.data[i] = pattern(i, j.pass, kind);
        return;
    }
    for (Word i = begin; i < end; ++i) {
        Word expected = pattern(i, j.pass, kind);
        Word actual = j.data[i];
        if (actual != expected && mismatch(j, i, actual, expected)) return;
    }
}

template<unsigned kind>
void specialBlock(Job& j, Word begin, Word end, bool reverse) {
    volatile Word* data = j.data;
    if (kind == blockMove && j.phase == 1) {
        for (Word i = begin; i < end; i += pairWords) {
            for (Word k = 0; k < blockWords; ++k) j.scratch[k] = data[i + k];
            for (Word k = 0; k < blockWords; ++k) data[i + k] = data[i + blockWords + k];
            for (Word k = 0; k < blockWords; ++k) data[i + blockWords + k] = j.scratch[k];
        }
        return;
    }
    const bool invert = j.phase > 0 && j.phase + 1 < phases[kind];
    for (Word n = 0; n < end - begin; ++n) {
        Word i = reverse ? end - 1 - n : begin + n;
        Word expected = expectedAt(i, j.pass, kind, j.phase);
        if (!j.phase) { data[i] = expected; continue; }
        Word actual = data[i];
        if (actual != expected && mismatch(j, i, actual, expected)) return;
        if (invert) data[i] = ~expected;
    }
}

// Traverse equal word offsets across all 4 KiB pages of the chunk first.
void pageBlock(Job& j, Word begin, Word end) {
    volatile Word* data = j.data;
    for (Word lane = 0; lane < blockWords; ++lane)
        for (Word i = begin + lane; i < end; i += blockWords) {
            Word expected = expectedAt(i, j.pass, pageStride, j.phase);
            if (!j.read) data[i] = expected;
            else {
                Word actual = data[i];
                if (actual != expected && mismatch(j, i, actual, expected)) return;
            }
        }
}

#include "extended.inl"

DWORD WINAPI work(void* context) {
    auto& j = *static_cast<Job*>(context);
    constexpr Word chunk = 8192;
    while (WaitForSingleObject(j.start, INFINITE) == WAIT_OBJECT_0 && !j.quit) {
        static_assert(chunk % pairWords == 0);
        const Job& range = j.kind == cross && j.phase ? jobs[(unsigned(&j - jobs) + 1) % teamSize] : j;
        const bool reverse = descending(j.kind, j.phase);
        for (Word offset = 0; offset < range.end - range.begin; offset += chunk) {
            if (__atomic_load_n(&failed, __ATOMIC_RELAXED) || cancelled(false)) break;
            Word remaining = range.end - range.begin - offset;
            Word length = remaining < chunk ? remaining : chunk;
            Word i = reverse ? range.end - offset - length : range.begin + offset;
            Word end = i + length;
            switch (j.kind) {
                case 0: case 1:
                    if (j.avx) avxBlock(j, i, end);
                    else sseBlock(j, i, end);
                    break;
                case 2: scalarBlock<2>(j, i, end); break;
                case 3: scalarBlock<3>(j, i, end); break;
                case 4: scalarBlock<4>(j, i, end); break;
                case 5: scalarBlock<5>(j, i, end); break;
                case march: specialBlock<march>(j, i, end, reverse); break;
                case moving: specialBlock<moving>(j, i, end, reverse); break;
                case blockMove: specialBlock<blockMove>(j, i, end, reverse); break;
                case stripes: specialBlock<stripes>(j, i, end, reverse); break;
                case pageStride: pageBlock(j, i, end); break;
                default: extendedBlock(j, range, i, end); break;
            }
        }
        SetEvent(j.done);
    }
    return 0;
}

// Keep both halves of each block pair on the same thread.
bool partition(Word* data, Word words, unsigned count) {
    if (!count || count > maxThreads || words % pairWords || words / pairWords < count) return false;
    for (unsigned n = 0; n < count; ++n) {
        auto& j = jobs[n];
        j.data = data;
        j.begin = words / pairWords * n / count * pairWords;
        j.end = words / pairWords * (n + 1) / count * pairWords;
    }
    return true;
}

bool openTeam(Word* data, Word words, unsigned count, LPTHREAD_START_ROUTINE entry = work) {
    if (!partition(data, words, count)) return false;
    for (unsigned n = 0; n < count; ++n) {
        auto& j = jobs[n];
        j.start = CreateEventW(nullptr, FALSE, FALSE, nullptr);
        ready[n] = j.done = CreateEventW(nullptr, FALSE, FALSE, nullptr);
        if (!j.start || !j.done) return false;
        j.thread = CreateThread(nullptr, 0, entry, &j, 0, nullptr);
        if (!j.thread) return false;
    }
    return true;
}

void closeTeam(unsigned count) {
    for (unsigned n = 0; n < count; ++n) {
        auto& j = jobs[n];
        if (j.thread) {
            j.quit = true;
            SetEvent(j.start);
            WaitForSingleObject(j.thread, INFINITE);
            CloseHandle(j.thread);
        }
        if (j.done) CloseHandle(j.done);
        if (j.start) CloseHandle(j.start);
    }
}

unsigned pressureFloorMiB = 256;

bool lowMemory() {
    MEMORYSTATUSEX stats;
    stats.dwLength = sizeof stats;
    return !GlobalMemoryStatusEx(&stats) || stats.ullAvailPhys < pressureFloorMiB * MiB ||
           stats.ullAvailPageFile < pressureFloorMiB * MiB;
}

// Independent postconditions for the synthetic run only. In particular, verify
// the whole buffer after a move, even if the implementation's own check passes.
bool checkState(const Word* data, Word words, unsigned pass, unsigned kind, unsigned phase) {
    for (Word i = 0; i < words; ++i) {
        Word value;
        if (kind == march) value = phase == 1 || phase == 3 ? ~Word(0) : 0;
        else if (kind == stripes) {
            value = ((i & 8) != 0) != ((pass & 1) != 0) ? ~Word(0) : 0;
            if (phase == 1) value = ~value;
        } else if (kind == pageStride) value = (Word(pass) << 48) | (i * 8);
        else if (kind == moving) {
            value = pattern(i, pass, 5);
            if (phase == 1) value = ~value;
        } else {
            Word source = i;
            if (phase) source = (i / blockWords) % 2 ? i - blockWords : i + blockWords;
            value = pattern(source, pass, 2);
        }
        if (data[i] != value) return false;
    }
    return true;
}

struct Probe { Word index, mask; };

Status scan(unsigned count, unsigned passes, bool avx, bool pipe, Result& result,
            bool demo = false, unsigned inject = allKinds, unsigned injectPhase = 1,
            const Probe* probe = nullptr, unsigned singlePass = 0, bool continuous = false) {
    LARGE_INTEGER freq;
    QueryPerformanceFrequency(&freq);
    Word ticks[2] = {}, volume[2] = {};
    ULONGLONG checkAt = GetTickCount64() + 250;
    bool pressure = false;
    unsigned stepsPerPass = 0;
    for (unsigned k = 0; k < allKinds; ++k)
        if (planMask & (1u << k)) stepsPerPass += phases[k];
    unsigned step = singlePass && !continuous ? (singlePass - 1) * stepsPerPass : 0;
    Word totalTicks = 0, writeTicks = 0, moduloReads = 0;
    __atomic_store_n(&failed, 0, __ATOMIC_RELAXED);
    for (unsigned pass = singlePass ? singlePass : 1; pass <= (singlePass ? singlePass : passes); ++pass)
    for (unsigned kind = probe ? inject : 0; kind < (probe ? inject + 1 : allKinds); ++kind)
    if (probe || (planMask & (1u << kind)))
    for (unsigned phase = 0; phase < phases[kind]; ++phase) {
        if (cancelled(pipe)) return Stopped;
        if (!demo && lowMemory()) return Pressure;
        if (demo && probe && phase == injectPhase) {
            if (probe->index >= jobs[count-1].end) return Fault;
            if (errorLimit) {
                for (unsigned n = 0; n < count; ++n)
                    for (unsigned i = 0; i < 4; ++i) jobs[n].data[jobs[n].begin + i] ^= probe->mask;
            } else jobs[0].data[probe->index] ^= probe->mask;
        } else if (demo && phase == injectPhase && inject == kind) {
            auto& target = jobs[count-1];
            target.data[target.end - 1] ^= 1;
            // Corrupt both ends of a single worker's partition to test direction.
            if (kind == march || kind == moving) target.data[target.begin] ^= 1;
        }
        LARGE_INTEGER start, finish;
        QueryPerformanceCounter(&start);
        unsigned delay = kind == fade && (phase & 1) ? fadeSeconds :
                         kind == alternating && phase && !(phase & 1) ? 1 : 0;
        if (!demo && delay) {
            ULONGLONG until = GetTickCount64() + delay * 1000;
            unsigned previous = 0;
            while (true) {
                ULONGLONG now = GetTickCount64();
                if (now >= until) break;
                unsigned remaining = unsigned((until - now + 999) / 1000);
                bool stop = cancelled(pipe);
                if (stop || (remaining != previous && lowMemory())) {
                    QueryPerformanceCounter(&finish);
                    Line().add("timing").number(kind).number(phase)
                        .number(finish.QuadPart - start.QuadPart).number(freq.QuadPart).send();
                    return stop ? Stopped : Pressure;
                }
                if (remaining != previous) {
                    if (!Line().add("wait").number(kind).number(remaining).send()) return Stopped;
                    previous = remaining;
                }
                Sleep(40);
            }
        }
        LARGE_INTEGER active;
        QueryPerformanceCounter(&active);
        for (unsigned n = 0; n < count; ++n) {
            auto& j = jobs[n];
            j.pass = pass;
            j.kind = kind;
            j.phase = phase;
            j.read = phase != 0;
            j.avx = avx;
            j.failure = {};
            SetEvent(j.start);
        }
        DWORD wait;
        while ((wait = WaitForMultipleObjects(count, ready, TRUE, 15)) == WAIT_TIMEOUT) {
            if (!demo && GetTickCount64() >= checkAt) {
                pressure |= lowMemory();
                checkAt = GetTickCount64() + 250;
            }
            if (pressure || cancelled(pipe)) __atomic_store_n(&interrupted, 1, __ATOMIC_RELAXED);
        }
        QueryPerformanceCounter(&finish);
        if (wait != WAIT_OBJECT_0) return Fault;
        for (unsigned n = 0; n < count; ++n)
            if (jobs[n].failure.pass) { result = jobs[n].failure; result.thread = n + 1; return Mismatch; }
        while (!demo && emitted < errorCount) {
            const auto& e = issues[emitted++];
            Line line;
            line.add("issue").number(e.pass).number(e.kind).number(e.offset)
                .number(e.expected, 16).number(e.actual, 16).number(e.thread).number(e.phase);
            if (trace) {
                const auto& obs = observations[emitted - 1];
                line.number(obs.tick).number(obs.trials).number(obs.hits);
            }
            if (!line.send()) return Stopped;
        }
        if (customPlan && !Line().add("timing").number(kind).number(phase)
            .number(finish.QuadPart - start.QuadPart).number(freq.QuadPart).send()) return Stopped;
        if (errorLimit && errorCount == errorLimit) return Mismatch;
        if (pressure) return Pressure;
        if (cancelled(pipe)) return Stopped;
        if (demo && inject == allKinds && kind >= march && kind < kinds &&
            !checkState(jobs[0].data, jobs[count-1].end, pass, kind, phase)) return Fault;
        // Mixed read-modify-write phases cannot be attributed to either rate.
        const bool finalRead = phase + 1 == phases[kind];
        Word elapsed = finish.QuadPart - active.QuadPart;
        if (!phase) { writeTicks = elapsed; totalTicks = moduloReads = 0; }
        totalTicks += finish.QuadPart - start.QuadPart;
        if (kind == modulo && (phase & 1)) moduloReads += elapsed;
        if (kind == modulo && finalRead) elapsed = moduloReads;
        if (!phase || finalRead) {
            unsigned channel = finalRead ? 1 : 0;
            ticks[channel] += elapsed;
            volume[channel] += jobs[count-1].end * sizeof(Word) / MiB;
        }
        if (!demo) {
            ++step;
            if (!Line().add("progress").number(step * 100 / (passes * stepsPerPass))
                .number(pass).number(kind).number(phase).send()) return Stopped;
            if (finalRead && !Line().add("metric").number(pass).number(kind)
                .number(totalTicks).number(writeTicks).number(elapsed).number(freq.QuadPart).send())
                return Stopped;
            if (finalRead && ticks[0] && ticks[1])
                Line().add("speed").number(volume[0] * freq.QuadPart / ticks[0])
                    .number(volume[1] * freq.QuadPart / ticks[1]).send();
        }
    }
    return Passed;
}

bool selfTest(unsigned count, bool avx, Result& r) {
    if (scan(count, 2, avx, false, r, true) != Passed) return false;
    Word last = jobs[count-1].end - 1;
    for (unsigned k = 0; k < kinds; ++k)
    for (unsigned p = 1; p < phases[k]; ++p) {
        bool moved = k == blockMove && p == 1;
        Word index = moved ? last - blockWords : last;
        if ((k == march && p != 3 && p != 4) || (k == moving && p != 2))
            index = jobs[count-1].begin;
        unsigned detection = moved ? 2 : p;
        Word expected = k < march ? pattern(last, 1, k) : expectedAt(index, 1, k, detection);
        if (scan(count, 1, avx, false, r, true, k, p) != Mismatch ||
            r.thread != count || r.offset != index * 8 || r.expected != expected ||
            r.kind != k || r.phase != detection || (r.actual ^ r.expected) != 1) return false;
    }
    // Check permutation coverage separately from the reader and writer.
    // 3072 words is not a power of two and exercises cycle walking.
    Word* scratch = jobs[0].data;
    for (Word i = 0; i < 3072; ++i) scratch[i] = 0;
    for (Word i = 0; i < 3072; ++i) {
        Word index = shuffleIndex(i, 3072, 4095, mix(17));
        if (index >= 3072 || scratch[index]) return false;
        scratch[index] = 1;
    }
    Probe burst{0, (1ull << 63) | 1};
    trace = recheck = true;
    errorLimit = count * 4 + 1;
    for (unsigned k = 0; k < kinds; ++k) {
        errorCount = 0;
        if (scan(count, 1, avx, false, r, true, k, 1, &burst) != Passed ||
            errorCount != count * 4) return false;
        for (unsigned n = 0; n < errorCount; ++n)
            if (observations[n].trials != 100 || observations[n].hits ||
                (issues[n].actual ^ issues[n].expected) != burst.mask) return false;
        if (scan(count, 1, avx, false, r, true, k, 1, &burst, 2) != Mismatch ||
            errorCount != errorLimit || issues[errorLimit-1].pass != 2) return false;
    }
    trace = recheck = false;
    errorLimit = errorCount = 0;
    return true;
}

// Only called with the private 64 KiB diagnostic allocation and three workers.
Status diagnose(unsigned count, bool avx) {
    Result r;
    if (scan(count, 1, avx, false, r, true) != Passed) return Fault;
    if (!Line().add(avx ? "clean AVX2" : "clean SSE2").send()) return Stopped;
    const Probe probes[] = {{0, 1}, {jobs[1].begin + 3, 0xFF00}, {jobs[count-1].end - 1, 1ull << 63}};
    bool complete = true;
    for (unsigned k = 0; k < allKinds; ++k) {
        if (!(planMask & (1u << k))) continue;
        unsigned hits = 0, trials = 0;
        for (unsigned p = 1; p < phases[k]; ++p)
        for (auto probe : probes) {
            if (k >= kinds && (k == variable ? p != 2 : !(p & 1))) continue;
            if (k == modulo) probe.index = (probe.index / 20) * 20 + p / 2;
            if (probe.index >= jobs[count-1].end) probe.index -= 20;
            bool moved = k == blockMove && p == 1;
            Word index = moved ? probe.index ^ blockWords : probe.index;
            unsigned phase = moved ? 2 : p;
            unsigned owner = 0;
            while (index >= jobs[owner].end) ++owner;
            if (k == cross) owner = (owner + count - 1) % count;
            Word expected = k >= kinds ? extendedValue(index, 1, k, phase) :
                k < march ? pattern(index, 1, k) : expectedAt(index, 1, k, phase);
            Status status = scan(count, 1, avx, false, r, true, k, p, &probe);
            if (status != Passed && status != Mismatch) return status;
            ++trials;
            if (status == Mismatch && r.pass == 1 && r.kind == k && r.phase == phase &&
                r.thread == owner + 1 && r.offset == index * sizeof(Word) &&
                r.expected == expected && r.actual == (expected ^ probe.mask)) ++hits;
        }
        complete &= hits == trials;
        if (!Line().add("detected").number(k).number(hits).number(trials).send()) return Stopped;
    }
    return complete ? Passed : Mismatch;
}

unsigned budget(Word physical, Word commit, unsigned* reserved = nullptr) {
    Word free = (physical < commit ? physical : commit) / MiB;
    if (free <= 512) return 0;
    Word reserve = free / 4 > 512 ? free / 4 : 512;
    if (reserved) *reserved = unsigned(reserve);
    return unsigned(free - reserve);
}

unsigned availableMiB(unsigned& reserved) {
    MEMORYSTATUSEX stats;
    stats.dwLength = sizeof stats;
    return GlobalMemoryStatusEx(&stats) ? budget(stats.ullAvailPhys, stats.ullAvailPageFile, &reserved) : 0;
}

bool tm5Busy() {
    HANDLE snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (snapshot == INVALID_HANDLE_VALUE) return true;
    PROCESSENTRY32W entry;
    entry.dwSize = sizeof entry;
    BOOL found = Process32FirstW(snapshot, &entry);
    while (found && lstrcmpiW(entry.szExeFile, L"TM5.exe") != 0)
        found = Process32NextW(snapshot, &entry);
    bool busy = found || GetLastError() != ERROR_NO_MORE_FILES;
    CloseHandle(snapshot);
    return busy;
}

unsigned parse(const wchar_t* s, unsigned limit) {
    unsigned n = 0;
    while (*s) {
        if (*s < L'0' || *s > L'9') return 0;
        if (n > limit / 10) return 0;
        n = n * 10 + (*s++ - L'0');
        if (n > limit) return 0;
    }
    return n;
}

#include "sweep.inl"
#include "coverage.inl"

int run(int argc, wchar_t** args) {
    bool extendedDiagnostic = argc == 2 && !lstrcmpW(args[1], L"--diagnose-all");
    bool diagnosticRun = extendedDiagnostic || (argc == 2 && !lstrcmpW(args[1], L"--diagnose"));
    bool demo = diagnosticRun || (argc == 2 && !lstrcmpW(args[1], L"--self-test"));
    bool pipe = argc > 1 && !lstrcmpW(args[argc-1], L"--pipe");
    int length = argc - int(pipe);
    if (length >= 12 && !lstrcmpW(args[length-4], L"--plan")) {
        customPlan = true;
        planMask = parse(args[length-3], (1u << allKinds) - 1);
        fadeSeconds = parse(args[length-2], 300);
        seed = parse(args[length-1], 2147483647);
        length -= 4;
    }
    recheck = length >= 11 && !lstrcmpW(args[length-1], L"--recheck");
    trace = recheck || (length >= 11 && !lstrcmpW(args[length-1], L"--trace"));
    if (trace) --length;
    if (length >= 10 && !lstrcmpW(args[length-2], L"--max-errors")) {
        errorLimit = parse(args[length-1], maxErrors);
        if (!errorLimit) { Line().add("MemCore --max-errors 1..1000").send(); return Invalid; }
        length -= 2;
    }
    if (trace && !errorLimit) { Line().add("MemCore trace requires --max-errors").send(); return Invalid; }
    bool map = (length == 9 || length == 11) && !lstrcmpW(args[length-1], L"--map") &&
        (!lstrcmpW(args[7], L"--awe") || !lstrcmpW(args[7], L"--awe-renew"));
    if (map) --length;
    unsigned threshold = 0;
    if (length == 10 && !lstrcmpW(args[8], L"--stop-after") &&
        (!lstrcmpW(args[7], L"--awe") || !lstrcmpW(args[7], L"--awe-renew"))) {
        threshold = parse(args[9], 5);
        if (threshold) length -= 2;
    }
    SYSTEM_INFO system;
    GetSystemInfo(&system);
    unsigned count = system.dwNumberOfProcessors > 4 ? 4 : system.dwNumberOfProcessors;
    unsigned mib = 0, passes = 0;
    bool automatic = false;
    bool awe = length == 8 && (!lstrcmpW(args[7], L"--awe") || !lstrcmpW(args[7], L"--awe-renew"));
    bool renew = length == 8 && (!lstrcmpW(args[7], L"--renew") || !lstrcmpW(args[7], L"--awe-renew"));
    bool report = awe || renew || (length == 8 && !lstrcmpW(args[7], L"--report"));
    bool continuous = report && !awe && !renew && !lstrcmpW(args[4], L"continuous");
    if ((length == 5 || length == 7 || report) && !lstrcmpW(args[1], L"--mib") && !lstrcmpW(args[3], L"--passes")) {
        automatic = !lstrcmpW(args[2], L"auto");
        mib = parse(args[2], 2147483647);
        passes = continuous ? 1 : parse(args[4], 20);
        if (length >= 7) count = !lstrcmpW(args[5], L"--threads") ? parse(args[6], maxThreads) : 0;
        if ((renew && passes < 2) || (awe && (automatic || mib > coverage::maxMiB))) passes = 0;
        if (threshold && passes < threshold + 2) passes = 0;
    }
    bool adaptive = length == 6 && !lstrcmpW(args[5], L"--adaptive");
    bool diagnostic = adaptive || (length == 6 && !lstrcmpW(args[5], L"--fixed"));
    unsigned limit = (length == 3 || length == 5 || diagnostic) && !lstrcmpW(args[1], L"--sweep") ? parse(args[2], 256) : 0;
    bool measuring = limit == 1 || limit == 8 || limit == 64 || limit == 256;
    if (measuring) {
        count = length == 3 ? 1 : !lstrcmpW(args[3], L"--threads") ? parse(args[4], maxThreads) : 0;
        measuring = count && count <= system.dwNumberOfProcessors;
        if (measuring) mib = limit * 2;
    }
    if (customPlan && (!report || !planMask || !seed || ((planMask & (1u << cross)) && count < 2) ||
        (fadeSeconds != 10 && fadeSeconds != 60 && fadeSeconds != 300))) passes = 0;
    if (!demo && !measuring && ((!mib && !automatic) || !passes || !count)) {
        Line().add("MemCore --mib auto|MiB --passes 1..20 [--threads 1..16 [--report|--renew|--awe|--awe-renew]] [--stop-after 1..5] [--map] [--max-errors 1..1000 [--trace|--recheck]]").send();
        Line().add("MemCore --mib MiB --passes continuous --threads N --report [--max-errors 1..1000 [--trace|--recheck]]").send();
        Line().add("MemCore optional suffix: --plan mask(1..262143) fade(10|60|300) seed(1..2147483647) before --pipe").send();
        Line().add("MemCore --sweep 1|8|64|256 [--threads 1..16 [--adaptive|--fixed]] | --self-test | --diagnose | --diagnose-all | --help").send();
        return argc == 2 && !lstrcmpW(args[1], L"--help") ? Passed : Invalid;
    }
    SetConsoleCtrlHandler(interrupt, TRUE);
    unsigned reserved = 0;
    if (demo) count = 3;
    teamSize = count;
    if (extendedDiagnostic) planMask = (1u << allKinds) - 1;
    if (!demo || diagnosticRun) {
        if (cancelled(pipe)) { Line().add("stopped").send(); return Stopped; }
        // Keep the Studio session lock until ExitProcess releases all handles.
        HANDLE lock = CreateMutexW(nullptr, TRUE, L"Local\\TM5Studio.Engine");
        if (!lock || GetLastError() == ERROR_ALREADY_EXISTS || tm5Busy()) {
            Line().add("busy").send();
            return Fault;
        }
        unsigned available = availableMiB(reserved);
        if (automatic) mib = available;
        if (!diagnosticRun && (!mib || mib > available)) {
            Line().add("memory").send();
            return Fault;
        }
    }
    bool avx = avxAvailable();
    if (!demo && !measuring && !Line().add(avx ? "config AVX2" : "config SSE2").number(mib).number(count).send())
        return Stopped;
    Word size = demo ? 65536 : mib * MiB;
    coverage::Session physical{};
    coverage::Growth growth;
    unsigned stoppedAfter = 0;
    if (awe) {
        auto page = system.dwPageSize;
        MEMORYSTATUSEX stats;
        stats.dwLength = sizeof stats;
        if (page < 4096 || MiB % page || !GlobalMemoryStatusEx(&stats) ||
            !coverage::fits(unsigned((stats.ullAvailPhys < stats.ullAvailPageFile
                ? stats.ullAvailPhys : stats.ullAvailPageFile) / MiB),
                size / page, page, renew ? passes : 1, reserved)) {
            Line().add("awe-budget").send();
            return Fault;
        }
        if (mib > coverage::extendedAbove) pressureFloorMiB = 512;
        if (!coverage::enableLock()) { Line().add("privilege").send(); return Fault; }
        Status initial = physical.prepare(size, passes, renew, page) ? physical.acquire(pipe, reserved) : Fault;
        if (initial != Passed) {
            if (!physical.close()) initial = Fault;
            Line().add(initial == Stopped ? "stopped" : initial == Pressure ? "awe-budget" : "awe-allocation").send();
            return initial == Stopped ? Stopped : Fault;
        }
    }
    auto data = awe ? physical.window : static_cast<Word*>(VirtualAlloc(nullptr, size, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE));
    if (!data) { Line().add("allocation").send(); return Fault; }
    Result r;
    Word words = size / sizeof(Word);
    Status status = Fault;
    bool renewalFailed = false;
    if (measuring) status = sweep::run(data, size / 2, pipe, count, length, adaptive);
    else if (openTeam(data, words, count)) {
        if (diagnosticRun) status = diagnose(count, avx);
        else if (demo) {
            bool ok = budget(512 * MiB, 2048 * MiB) == 0 && budget(4096 * MiB, 513 * MiB) == 1
                && budget(4096 * MiB, 2048 * MiB) == 1536 && budget(16384 * MiB, 32768 * MiB) == 12288
                && pattern(0, 1, 5) != pattern(0, 2, 5) && coverage::selfTest() && sweep::selfTest(data) && selfTest(count, false, r)
                && (!avx || selfTest(count, true, r));
            interrupt(CTRL_C_EVENT);
            status = ok && scan(count, 1, false, false, r, true) == Stopped ? Passed : Fault;
        } else {
            for (unsigned pass = 1; continuous || pass <= passes; ++pass) {
                if (renew && pass > 1) {
                    // scan returns Passed only after all done events. Workers are
                    // idle until the next partition has been published.
                    if (!(awe ? physical.release() : VirtualFree(data, 0, MEM_RELEASE))) { status = Fault; break; }
                    data = nullptr;
                    if (!Line().add("released").number(pass-1).send() || cancelled(pipe)) {
                        status = Stopped; break;
                    }
                    unsigned available = availableMiB(reserved);
                    if (automatic) mib = available;
                    if (!mib || mib > available) { renewalFailed = true; status = Fault; break; }
                    if (cancelled(pipe)) { status = Stopped; break; }
                    size = mib * MiB;
                    if (awe) {
                        if (reserved < coverage::reserveFloor(size)) reserved = coverage::reserveFloor(size);
                        status = physical.acquire(pipe, reserved);
                        if (status != Passed) { renewalFailed = status == Fault; break; }
                        data = physical.window;
                    } else data = static_cast<Word*>(VirtualAlloc(nullptr, size, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE));
                    if (!data) { renewalFailed = true; status = Fault; break; }
                    if (!partition(data, size / sizeof(Word), count)) { status = Fault; break; }
                }
                if (report && (pass == 1 || renew) && !Line().add("buffer").number(pass).number(mib).number(reserved).send()) {
                    status = Stopped; break;
                }
                status = scan(count, passes, avx, pipe, r, false, allKinds, 1, nullptr, (continuous || renew || awe) ? pass : 0, continuous);
                if (status != Passed) break;
                if (awe) status = physical.record(pass, map, pipe);
                if (status != Passed) break;
                if (awe && growth.stop(physical.seen.unique, threshold) && pass < passes) {
                    stoppedAfter = pass;
                    status = cancelled(pipe) ? Stopped : Plateau;
                    break;
                }
                if (!renew && !awe && !continuous) break;
            }
        }
    }
    closeTeam(count);
    if (awe) {
        if (!physical.close()) status = Fault;
    } else if (data && !VirtualFree(data, 0, MEM_RELEASE)) status = Fault;
    if (diagnosticRun) Line().add(status == Passed ? "complete" : status == Mismatch ? "missed" : "fault").send();
    else if (demo) Line().add(status == Passed ? "self-test ok" : "self-test failed").send();
    else if (measuring && status == Passed) Line().add("done").send();
    else if (errorLimit && status == Mismatch) Line().add("limit").number(errorCount).send();
    else if (errorCount && (status == Passed || status == Plateau)) {
        Line().add(status == Plateau ? "plateau-errors" : "errors").number(errorCount).send();
        status = Mismatch;
    }
    else if (status == Mismatch)
        Line().add("mismatch").number(r.pass).number(r.kind).number(r.offset)
            .number(r.expected, 16).number(r.actual, 16).number(r.thread).number(r.phase).send();
    else if (status == Plateau) Line().add("plateau").number(stoppedAfter).number(threshold).send();
    else if (renewalFailed) Line().add("renewal").send();
    else if (status == Pressure) Line().add(awe ? "awe-budget" : "pressure").send();
    else Line().add(status == Passed ? "passed" : status == Stopped ? "stopped" : "fault").send();
    return status == Pressure ? Fault : status;
}
}

extern "C" void mainCRTStartup() {
    int argc;
    auto args = CommandLineToArgvW(GetCommandLineW(), &argc);
    int status = args ? run(argc, args) : Fault;
    if (args) LocalFree(args);
    ExitProcess(status);
}
