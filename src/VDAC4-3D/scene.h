/* DEMO3D, Andrew Lazarev (MIT). Redux changes: instance-owned state and bounded output. */
/* Сцена DEMO3D без ESP: ресурсы RAM_G и слова кольца сопроцессора на каждый кадр. Её же
 * гоняет проверка на ПК (test/run.sh) — через ядро сопроцессора BL616 и модель растеризатора. */
#ifndef DEMO3D_SCENE_H
#define DEMO3D_SCENE_H

#include <stdint.h>
#define TOR_U  28
#define TOR_V  14
#define TOR_NV (TOR_U * TOR_V)        /* 392 вершины */
#define TOR_NF (2 * TOR_NV)           /* 784 грани */
#define CUBES  6

#define RAM_TOR_V  0x000000u
#define RAM_TOR_F  0x001000u          /* 784 · 8 = 6272 байта */
#define RAM_CUBE_V 0x003000u
#define RAM_CUBE_F 0x003100u          /* + 0x100 на куб */

#define STARS 160
typedef struct {
    uint32_t tor_v[2 * TOR_NV], tor_f[2 * TOR_NF];
    uint32_t cube_v[16], cube_f[CUBES][24];
    int16_t pts[TOR_NV][3];
    struct {
        float x, y, z;
    } star[STARS];
    uint32_t rng, last_ms;
    int stars_ready;
    int sc_ssaa;
} sc_state_t;

/* Кусок RAM_G, который надо записать один раз до первого кадра. */
typedef struct sc_blob {
    uint32_t addr;
    const uint32_t *words;
    uint32_t n;
} sc_blob_t;

#define SC_W        256           /* 3D-цель: ARGB1555, ×4 на экране 1024×768 */
#define SC_H        192
#define SC_TARGET_A 0x010000u
#define SC_TARGET_B 0x028000u     /* A + 256·192·2 */
#define SC_TARGET_C 0x040000u     /* три цели по кругу: BL616 пишет ту, которой нет на экране */
#define SC_MAX_WORDS 1024         /* слов кольца в кадре — с запасом (кольцо — 1023 слова) */

/* Ресурсы (сетки тора и кубов): заполняет out, возвращает число кусков. */
int sc_assets(sc_state_t *sc, sc_blob_t *out, int max);

/* Слова кольца кадра frame в момент t_ms (анимация — по времени, не по кадрам).
 * Возвращает число слов (≤ SC_MAX_WORDS). */
uint32_t sc_frame(sc_state_t *sc, uint32_t *w, uint32_t frame, uint32_t t_ms);

/* 1 — 3D-цель со сглаживанием SSAA 2×2 (BL616 3D версии 2, формат CMD_3D_TARGET | 0x100) */


#endif
