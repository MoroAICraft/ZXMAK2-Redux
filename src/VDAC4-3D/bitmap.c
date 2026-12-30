// FT slot display path for bilinear ARGB1555 with BORDER, white modulation
// and standard source alpha blend. See ft_render_model.py, draw_bitmap.
// In particular, truncate each product BEFORE summing. The four weights
// sum to 256, so the byte lanes of the packed sum never carry.
#include <stdint.h>
#include <string.h>

static const uint8_t expand[32] = {
    0,8,16,24,32,41,49,57,65,73,82,90,98,106,115,123,
    131,139,147,156,164,172,180,189,197,205,213,221,230,238,246,254
};

static inline uint32_t weighted(uint16_t c, unsigned w) {
    if (!c || !w) return 0;
    uint32_t rb = (expand[(c>>10)&31]<<16) | expand[c&31];
    uint32_t ag = ((c&32768) ? 0xff0000u : 0) | expand[(c>>5)&31];
    return (((rb*w)>>8)&0xff00ffu) | ((ag*w)&0xff00ff00u);
}

static inline uint32_t mix(uint32_t src, uint32_t dst, unsigned a) {
    return ((src&255)*a)/255 + ((dst&255)*(255-a))/255;
}

static inline unsigned pixel(const uint8_t *ram, int pitch, int rows, int x, int y) {
    if ((unsigned)x >= (unsigned)pitch/2 || (unsigned)y >= (unsigned)rows) return 0;
    uint16_t w;
    memcpy(&w, ram + y*pitch + 2*x, sizeof w);
    return w;
}

__declspec(dllexport) int zx3d_bitmap_v1(const uint8_t *mem, int bytes, int addr, int pitch,
    int rows, uint32_t *target, int pixels, int stride, int x0, int x1, int y0, int y1,
    int u0, int v0, int du, int dv) {
    if (!mem || !target || addr < 0 || addr >= bytes || pitch < 2 || rows <= 0 ||
        rows > (bytes-addr)/pitch || stride <= 0 || x0 < 0 || x1 <= x0 || x1 > stride ||
        y0 < 0 || y1 <= y0 || y1 > pixels/stride) return 0;
    const uint8_t *ram = mem + addr;
    int v = v0;
    for (int y=y0; y<y1; ++y, v+=dv) {
        int sy = v>>8, fy = v&255;
        int u = u0;
        uint32_t *dst = target + y*stride;
        for (int x=x0; x<x1; ++x, u+=du) {
            int sx = u>>8, fx = u&255;
            unsigned w = (fx*fy)>>8;
            unsigned p = pixel(ram,pitch,rows,sx,sy);
            unsigned q = pixel(ram,pitch,rows,sx+1,sy);
            unsigned r = pixel(ram,pitch,rows,sx,sy+1);
            unsigned s = pixel(ram,pitch,rows,sx+1,sy+1);
            if (!((p|q|r|s)&32768)) continue;
            uint32_t c = weighted(p,256-fx-fy+w) + weighted(q,fx-w) +
                         weighted(r,fy-w) + weighted(s,w);
            unsigned a = c>>24;
            if (a == 255) dst[x] = c;
            else if (a != 0) {
                uint32_t d = dst[x];
                dst[x] = mix(c,d,a) | (mix(c>>8,d>>8,a)<<8) |
                         (mix(c>>16,d>>16,a)<<16) | (mix(a,d>>24,a)<<24);
            }
        }
    }
    return 1;
}
