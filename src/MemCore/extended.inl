// Every worker owns a disjoint range, even when readers rotate after a barrier.
constexpr unsigned modulo = 11, fade = 12, sequence = 13, shuffled = 14,
                   cross = 15, variable = 16, alternating = 17;
unsigned planMask = (1u << kinds) - 1, fadeSeconds = 10, seed = 1, teamSize;
bool customPlan;

Word mix(Word value) {
    value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9ull;
    value = (value ^ (value >> 27)) * 0x94D049BB133111EBull;
    return value ^ (value >> 31);
}

// Bijection modulo a power of two. Cycle walking restricts it to the actual
// partition, including uneven divisions between workers, without an index array.
Word shuffleIndex(Word x, Word size, Word mask, Word key) {
    do {
        x = (x + key) & mask;
        x = ((x ^ (x >> 7)) * 0x9E3779B97F4A7C15ull) & mask;
        x = ((x ^ (x >> 5)) * 0xD1342543DE82EF95ull) & mask;
        x ^= x >> 9;
    } while (x >= size);
    return x;
}

Word blockSize(Word i, unsigned pass) {
    return Word(1) << ((i / pairWords + pass - 1) % 10); // 8 B through 4 KiB
}

Word extendedValue(Word i, unsigned pass, unsigned kind, unsigned phase) {
    if (kind == fade) return phase < 2 ? 0 : ~Word(0);
    if (kind == modulo) return (pass & 1) ? 0x5555555555555555ull : 0xAAAAAAAAAAAAAAAAull;
    if (kind == variable && phase == 2) i ^= blockSize(i, pass);
    Word value = mix((i + (Word(seed) << 32)) ^ (Word(pass) * 0x9E3779B97F4A7C15ull));
    if (kind == sequence && phase >= 2) return ~value;
    if (kind == alternating) return value ^ mix(phase / 2);
    return value;
}

void extendedBlock(Job& j, const Job& range, Word begin, Word end) {
    volatile Word* data = j.data;
    const unsigned k = j.kind, p = j.phase;
    if (k == modulo) {
        const Word control = extendedValue(0, j.pass, k, p);
        const unsigned residue = p / 2;
        if (!(p & 1)) {
            for (Word i = begin; i < end; ++i) if (i % 20 == residue) data[i] = control;
            for (unsigned repeat = 0; repeat < 2; ++repeat)
                for (Word i = begin; i < end; ++i) if (i % 20 != residue) data[i] = ~control;
        } else {
            for (Word i = begin + (residue + 20 - begin % 20) % 20; i < end; i += 20) {
                Word actual = data[i];
                if (actual != control && mismatch(j, i, actual, control)) return;
            }
        }
        return;
    }
    if (k == variable && p == 1) {
        for (Word i = begin; i < end;) {
            Word size = blockSize(i, j.pass);
            for (Word n = 0; n < size; ++n) j.scratch[n] = data[i + n];
            for (Word n = 0; n < size; ++n) data[i + n] = data[i + size + n];
            for (Word n = 0; n < size; ++n) data[i + size + n] = j.scratch[n];
            i += 2 * size;
        }
        return;
    }
    Word size = range.end - range.begin;
    Word mask = 1;
    while (mask < size) mask <<= 1;
    Word key = mix((Word(seed) << 32) ^ (Word(j.pass) << 1) ^ p);
    for (Word n = begin; n < end; ++n) {
        Word i = k == shuffled ? range.begin + shuffleIndex(n - range.begin, size, mask - 1, key) : n;
        Word expected = extendedValue(i, j.pass, k, p);
        if (k == variable ? !p : !(p & 1)) data[i] = expected;
        else {
            Word actual = data[i];
            if (actual != expected && mismatch(j, i, actual, expected)) return;
        }
    }
}
