#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shellapi.h>
#include <tlhelp32.h>

namespace {
using Word = unsigned long long;
constexpr Word MiB = 1ull << 20;
enum Status { Passed, Mismatch, Stopped, Fault, Invalid };
LONG interrupted;
BOOL WINAPI interrupt(DWORD signal) {
    if (signal != CTRL_C_EVENT && signal != CTRL_BREAK_EVENT) return FALSE;
    InterlockedExchange(&interrupted, 1);
    return TRUE;
}

bool cancelled(bool pipe) {
    if (InterlockedCompareExchange(&interrupted, 0, 0)) return true;
    DWORD bytes = 0;
    return pipe && (!PeekNamedPipe(GetStdHandle(STD_INPUT_HANDLE), nullptr, 0,
                                  nullptr, &bytes, nullptr) || bytes != 0);
}

// Bounded ASCII messages, one per line. No locale or runtime DLL required.
struct Line {
    char data[160];
    unsigned used = 0;
    void put(char c) { if (used < sizeof data) data[used++] = c; }
    Line& add(const char* s) {
        while (*s) put(*s++);
        return *this;
    }
    Line& number(Word value, unsigned base = 10) {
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
        put('\n');
        DWORD written;
        return WriteFile(GetStdHandle(STD_OUTPUT_HANDLE), data, used, &written, nullptr)
            && written == used;
    }
};

Word pattern(Word index, unsigned pass, unsigned kind) {
    if (kind < 2)
        return ((index ^ kind) & 1) ? 0xAAAAAAAAAAAAAAAAull : 0x5555555555555555ull;
    Word x = (index + (Word(pass) << 32)) * 0x9E3779B97F4A7C15ull;
    return x ^ (x >> 29);
}

struct Result {
    unsigned pass = 0, kind = 0;
    Word offset = 0, expected = 0, actual = 0;
};

Status scan(volatile Word* data, Word words, unsigned passes, bool pipe,
            Result& result, bool synthetic = false, bool inject = false) {
    constexpr Word chunk = 8192; // poll every 64 KiB
    unsigned previous = 101;
    for (unsigned pass = 1; pass <= passes; ++pass)
    for (unsigned kind = 0; kind < 3; ++kind)
    for (unsigned phase = 0; phase < 2; ++phase) {
        if (phase && inject && kind == 2) data[17] = data[17] ^ 1;
        for (Word start = 0; start < words; start += chunk) {
            if (cancelled(pipe)) return Stopped;
            const Word end = start + chunk < words ? start + chunk : words;
            for (Word i = start; i < end; ++i) {
                Word expected = pattern(i, pass, kind);
                if (!phase) data[i] = expected;
                else {
                    Word actual = data[i];
                    if (actual != expected) {
                        result = {pass, kind, i * sizeof(Word), expected, actual};
                        return Mismatch;
                    }
                }
            }
            unsigned step = (pass - 1) * 6 + kind * 2 + phase;
            unsigned percent = ((step * words + end) * 100) / (passes * 6 * words);
            if (!synthetic && (previous != percent || !start)) {
                if (!Line().add("progress").number(percent).number(pass)
                    .number(kind).number(phase).send()) return Stopped;
                previous = percent;
            }
        }
    }
    return cancelled(pipe) ? Stopped : Passed;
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
        n = n * 10 + (*s++ - L'0');
        if (n > limit) return 0;
    }
    return n;
}

int run(int argc, wchar_t** args) {
    bool demo = argc == 2 && !lstrcmpW(args[1], L"--self-test");
    bool pipe = argc == 6 && !lstrcmpW(args[5], L"--pipe");
    unsigned mib = 0, passes = 0;
    if ((argc == 5 || pipe) && !lstrcmpW(args[1], L"--mib") && !lstrcmpW(args[3], L"--passes")) {
        mib = parse(args[2], 512);
        passes = parse(args[4], 20);
    }
    if (!demo && (!mib || !passes)) {
        Line().add("MemCore --mib 1..512 --passes 1..20 | --self-test | --help").send();
        return argc == 2 && !lstrcmpW(args[1], L"--help") ? Passed : Invalid;
    }
    SetConsoleCtrlHandler(interrupt, TRUE);
    Word size = demo ? 65536 : mib * MiB;
    if (!demo) {
        if (cancelled(pipe)) { Line().add("stopped").send(); return Stopped; }
        // Keep the Studio session lock until ExitProcess releases all handles.
        HANDLE lock = CreateMutexW(nullptr, TRUE, L"Local\\TM5Studio.Engine");
        if (!lock || GetLastError() == ERROR_ALREADY_EXISTS || tm5Busy()) {
            Line().add("busy").send();
            return Fault;
        }
        MEMORYSTATUSEX stats;
        stats.dwLength = sizeof stats;
        Word reserve = size + 512 * MiB;
        if (!GlobalMemoryStatusEx(&stats) || stats.ullAvailPhys < reserve ||
            stats.ullAvailPageFile < reserve) {
            Line().add("memory").send();
            return Fault;
        }
    }
    auto data = static_cast<Word*>(VirtualAlloc(nullptr, size, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE));
    if (!data) { Line().add("allocation").send(); return Fault; }
    Result r;
    Word words = size / sizeof(Word);
    Status status = scan(data, words, demo ? 2 : passes, pipe, r, demo);
    if (demo) {
        bool ok = status == Passed && scan(data, words, 1, false, r, true, true) == Mismatch
            && r.offset == 136 && r.expected == pattern(17, 1, 2) && (r.actual ^ r.expected) == 1;
        interrupt(CTRL_C_EVENT);
        status = ok && scan(data, words, 1, false, r, true) == Stopped ? Passed : Fault;
    }
    if (!VirtualFree(data, 0, MEM_RELEASE)) status = Fault;
    if (demo) Line().add(status == Passed ? "self-test ok" : "self-test failed").send();
    else if (status == Mismatch)
        Line().add("mismatch").number(r.pass).number(r.kind).number(r.offset)
            .number(r.expected, 16).number(r.actual, 16).send();
    else Line().add(status == Passed ? "passed" : status == Stopped ? "stopped" : "fault").send();
    return status;
}
}

extern "C" void mainCRTStartup() {
    int argc;
    auto args = CommandLineToArgvW(GetCommandLineW(), &argc);
    int status = args ? run(argc, args) : Fault;
    if (args) LocalFree(args);
    ExitProcess(status);
}
