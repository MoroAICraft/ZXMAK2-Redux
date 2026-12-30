// ZXMAK2-Redux binding. All guest addresses are offsets into the selected
// board's RAM_G. No guest code or guest pointers enter the host address space.
#include "ft_copro.h"
#include "scene.h"
#include <math.h>
#include <string.h>

#define API __declspec(dllexport)
typedef struct {
    ftc_t ft;
    sc_state_t scene;
} machine;

typedef struct {
    uint8_t *ram;
    uint32_t size;
    int bad;
} memory;

static int valid(memory *m, uint32_t addr, uint32_t count) {
    if ((addr & 3) || addr > m->size || count > (m->size - addr) / 4) {
        m->bad = 1;
        return 0;
    }
    return 1;
}

static void read_words(void *ptr, uint32_t addr, uint32_t *dst, uint32_t count) {
    memory *m = ptr;
    if (valid(m, addr, count)) memcpy(dst, m->ram + addr, count * 4);
    else memset(dst, 0, count * 4);
}

static void write_words(void *ptr, uint32_t addr, const uint32_t *src, uint32_t count) {
    memory *m = ptr;
    if (valid(m, addr, count)) memcpy(m->ram + addr, src, count * 4);
}

void ftc_result(ftc_t *c, uint32_t i, uint32_t v) {
    if (i < 2) c->p[i] = v;
}

// ftc3d_t contains a 32-byte-aligned pixel buffer. Win32 HGlobal
// guarantees less, so align inside the owning block, including ABI padding.
API int zx3d_size_v1(void) { return sizeof(machine) + _Alignof(machine) - 1; }

static machine *instance(void *block) {
    uintptr_t mask = _Alignof(machine) - 1;
    return (machine *)(((uintptr_t)block + mask) & ~mask);
}

// op 0 resets the copro. Positive results count complete words (including
// the opcode), zero means more input needed and negative means a fault.
API int zx3d_exec_v1(void *block, uint8_t *ram, uint32_t size, uint32_t op,
                     uint32_t *params, int available, int scratch_lost) {
    machine *dev = instance(block);
    if (!dev || !ram || !params || (size != (2u << 20) && size != (3u << 20))) return -1;
    ftc_t *c = &dev->ft;
    if (op == 0) {
        memset(c, 0, sizeof *c);
        ftc3d_reset(&c->g3d);
        return 1;
    }
    int count = ftc3d_params(op);
    if (count < 0 || count > 5) return -1;
    if (available < count) return 0;
    if (scratch_lost) ftc3d_scratch_lost(&c->g3d);
    memory mem = {ram, size, 0};
    // Check both arrays before the firmware's legacy 22-bit bus mask.
    if (op == 0xffffffaau || op == 0xffffffaeu) {
        uint32_t nv = params[2] & 65535, nf = params[2] >> 16;
        if (!valid(&mem, params[0], nv * (op == 0xffffffaau ? 2 : 4)) ||
            !valid(&mem, params[1], nf * 2)) return -1;
    }
    c->bus.ctx = &mem;
    c->bus.rd = read_words;
    c->bus.wr = write_words;
    c->cmd = op;
    memcpy(c->p, params, count * 4);
    int ok = ftc3d_exec(c);
    c->bus.ctx = NULL;
    if (!ok || mem.bad) return -1;

    // The portable Tang profile uses the default 2 MiB configuration.
    // Reject out-of-range targets before any strip can be committed.
    if (op == 0xffffffa0u) {
        ftc3d_t *g = &c->g3d;
        uint32_t bytes = g->w * g->h * ((g->fmt == 0 || g->fmt == 7) ? 2 : 1);
        if (!valid(&mem, g->addr, bytes / 4)) return -1;
    }
    if (op >= 0xffffffa3u && op <= 0xffffffa5u)
        for (int i = 0; i < 12; ++i)
            if (!isfinite(c->g3d.m[i]) || fabsf(c->g3d.m[i]) > 1e12f) return -1;
    if (op == 0xffffffacu) memcpy(params, c->p, 8);
    return count + 1;
}

// HLE of the identified module's FT host. The generated FIFO words pass
// through the same emulated consumer as commands written directly by Z80.
API int zx3d_scene_v1(void *block, uint8_t *ram, uint32_t size, uint32_t *words,
                      int capacity, uint32_t frame, uint32_t ms, int ssaa) {
    machine *dev = instance(block);
    if (!dev || !ram || (size != (2u << 20) && size != (3u << 20)) || !words || capacity < SC_MAX_WORDS) return 0;
    sc_state_t *sc = &dev->scene;
    if (!frame) {
        memset(sc, 0, sizeof *sc);
        sc->rng = 0x3D3D3D3Du;
        sc_blob_t list[16];
        int n = sc_assets(sc, list, 16);
        if (!n) return 0;
        memory mem = {ram, size, 0};
        for (int i = 0; i < n; ++i)
            write_words(&mem, list[i].addr, list[i].words, list[i].n);
        if (mem.bad) return 0;
    }
    sc->sc_ssaa = ssaa;
    return (int)sc_frame(sc, words, frame, ms);
}
