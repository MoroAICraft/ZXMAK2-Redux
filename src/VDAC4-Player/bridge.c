/* Fixed, local decoder entry points. No ELF code is executed. All entry calls
   (including SafeHandle cleanup) are serialized by the managed client because
   the firmware uses a single host table without an opaque parameter. */
#include <stdint.h>
#include <stdio.h>
#include <stdarg.h>

/* Memory loads only, including for packaged modules. */
FILE *make_temp_file(char **name) { *name=NULL; return NULL; }
void unlink_temp_file(char *name) {}
FILE *zx_no_files(const char *name,const char *mode) { return NULL; }
int libxmp_vsnprintf(char *p,size_t n,const char *fmt,va_list args) {
    return vsnprintf(p,n,fmt,args);
}
int libxmp_snprintf(char *p,size_t n,const char *fmt,...) {
    va_list args;
    va_start(args,fmt);
    int rc=vsnprintf(p,n,fmt,args);
    va_end(args);
    return rc;
}
#include <stdlib.h>
#include <string.h>
#include <math.h>
#include "zm_source.h"
#include "zm_app.h"
#define DR_MP3_NO_STDIO
#define DR_MP3_IMPLEMENTATION
#include "dr_mp3.h"

#define API __declspec(dllexport)
typedef int (*entry_fn)(int,char **);
extern int source_tracker(int,char **), source_midi(int,char **),
           source_ogg(int,char **), source_flac(int,char **);

extern int source_opl(int,char **), source_sid(int,char **), source_saa(int,char **), source_tsfm(int,char **);

typedef struct {
    const zm_source_t *api;
    void *state;
    uint8_t *data, *bank;
    size_t bytes, at, bank_size;
    char ext[4];
    drmp3 mp3;
    int mpeg, kind, wants_rom;
    uint32_t dither;
    uint64_t played;
    float samples[2*ZM_RENDER_MAX_FRAMES];
} decoder;

int libxmp_esp_reduce_flags;
void xmp_esp_reduce(int flags) { libxmp_esp_reduce_flags=flags; }
static decoder *current;
static void *allocate(size_t n, uint32_t caps) {
    return n && n <= 32*1024*1024 ? calloc(1,n) : NULL;
}
static void quiet(const char *format, ...) {}
static size_t available(void) { return current->bytes-current->at; }
static size_t take(void *dst, size_t n) {
    if (n>available()) n=available();
    if (n) memcpy(dst,current->data+current->at,n);
    current->at+=n;
    return n;
}
static int ended(void) { return 1; } /* complete file already received */
static void no_cover(const uint8_t *p,size_t n) {}
static int resource(const char *name,const uint8_t **data,size_t *size) {
    if (!current->bank && current->kind==7 && !strcmp(name,"YRW801.ROM")) current->wants_rom=1;
    if (!current->bank || strcmp(name,current->kind == 7 ? "YRW801.ROM" : "MIDI.SF2")) return ZM_ERROR;
    *data=current->bank;
    *size=current->bank_size;
    return ZM_OK;
}
static int room(size_t n) { return n <= 24*1024*1024; }
static zm_host_t host = {
    .size=sizeof(zm_host_t), .abi_major=ZM_SOURCE_ABI_MAJOR, .abi_minor=ZM_SOURCE_ABI_MINOR,
    .alloc=allocate, .free=free, .log=quiet, .input_read=take,
    .input_available=available, .input_ended=ended, .resource=resource, .cover=no_cover,
    .make_room=room
};
static void select_source(decoder *d) { current=d; host.file_type=d->ext; }
API void zx_close_v1(decoder *d) {
    if (!d) return;
    select_source(d);
    if (d->state) d->api->close(d->state);
    if (d->mpeg) drmp3_uninit(&d->mp3);
    free(d->data);
    free(d->bank);
    free(d);
    current=NULL;
    host.file_type=NULL;
}
API decoder *zx_open_v1(int kind,const char *ext,const uint8_t *src,int size,const uint8_t *bank,int bytes) {
    if (!src || size<4 || size>32*1024*1024 || bytes<0 || bytes>8*1024*1024 ||
        !ext || strlen(ext)>3 || (bytes && !bank)) return NULL;
    entry_fn init=NULL;
    switch (kind) {
        case 13: /* radio */
        case 1:break; /* MP3 */
        case 2:case 3:case 4:case 5:init=source_tracker;break;
        case 6:init=source_midi;break;
        case 7:init=source_opl;break;
        case 8:init=source_saa;break;
        case 9:init=source_tsfm;break;
        case 10:init=source_sid;break;
        case 11:init=source_ogg;break;
        case 12:init=source_flac;break;
        default:return NULL;
    }
    decoder *d=calloc(1,sizeof *d);
    if (!d) return NULL;
    d->kind=kind;
    d->dither=0x6d2b79f5u;
    strcpy(d->ext,ext);
    select_source(d);
    if (kind==13) { drmp3dec_init(&d->mp3.decoder); return d; }
    d->data=calloc(1,size+ZM_WHOLE_SLACK);
    if (!d->data) goto fail;
    memcpy(d->data,src,size);
    d->bytes=size;
    if (bytes) {
        d->bank=malloc(bytes);
        if (!d->bank) goto fail;
        d->bank_size=bytes;
        memcpy(d->bank,bank,bytes);
    }
    if (!init) {
        if (!drmp3_init_memory(&d->mp3,d->data,size,NULL)) goto fail;
        d->mpeg=1;
    } else {
        char *args[]={d->ext,(char*)&host,(char*)&d->api,NULL};
        if (init(3,args)!=ZM_SOURCE_ABI_MAJOR || !d->api) goto fail;
        d->state=d->api->open(size,d->api->input==ZM_INPUT_WHOLE ? d->data : NULL);
        if (!d->state) goto fail;
    }
    return d;
fail:
    zx_close_v1(d);
    return NULL;
}
API int zx_flags_v1(decoder *d) { return d && d->wants_rom ? 16 : 0; }
API int zx_seek_v1(decoder *d,int delta) {
    if (!d || d->mpeg || !d->api->seek || delta < -128 || delta > 127) return 0;
    select_source(d);
    uint32_t offset=UINT32_MAX;
    if (d->api->seek_unit==ZM_SEEK_MS) delta*=10000;
    return d->api->seek(d->state,delta,&offset)==ZM_OK;
}
/* ESP AudioPlayer::write: clamp, TPDF at quantization, exact mute.
   Seed once per decoder to make independent file starts reproducible. */
static int s16(decoder *d, float f) {
    if (!isfinite(f) || f==0) return 0;
    uint32_t x=d->dither;
    x^=x<<13; x^=x>>17; x^=x<<5;
    d->dither=x;
    float q=(f>=1 ? 1 : f<=-1 ? -1 : f)*32767.0f;
    q+=((float)(x&65535)-(float)(x>>16))/65536.0f;
    if (q>=32767) return 32767;
    if (q<=-32768) return -32768;
    return (int)(q+32768.5f)-32768;
}
/* 1024 packed stereo frames, 10 int metadata fields. */
API int zx_pull_v1(decoder *d,uint32_t *pcm,int *meta) {
    if (!d || !pcm || !meta) return -1;
    select_source(d);
    uint32_t n=0;
    zm_info_t info={0};
    if (d->mpeg) {
        n=(uint32_t)drmp3_read_pcm_frames_f32(&d->mp3,ZM_RENDER_MAX_FRAMES,d->samples);
        if (!n) return 0;
        info.rate=d->mp3.sampleRate;
        info.channels=d->mp3.channels;
        if (info.channels==1) for (int i=(int)n-1;i>=0;i--)
            d->samples[2*i]=d->samples[2*i+1]=d->samples[i];
        d->played+=n;
        if (info.rate) info.position_ms=(uint32_t)(1000*d->played/info.rate);
    } else {
        for (int i=0;i<128 && !n;i++) {
            int rc=d->api->render(d->state,d->samples,ZM_RENDER_MAX_FRAMES,&n);
            if (rc==ZM_RENDER_ERROR || n>ZM_RENDER_MAX_FRAMES) return -1;
            if (rc==ZM_RENDER_END && !n) return 0;
        }
        if (!n) return -1;
        d->api->info(d->state,&info);
    }
    if (info.rate<8000 || info.rate>96000) return -1;
    meta[0]=info.rate; meta[1]=info.channels;
    meta[2]=info.position_ms; meta[3]=info.duration_ms;
    meta[4]=info.bitrate; meta[5]=info.order; meta[6]=info.order_length;
    meta[7]=info.row; meta[8]=info.voices; meta[9]=info.errors;
    for (unsigned i=0;i<n;i++) {
        uint16_t left=(uint16_t)s16(d,d->samples[2*i]);
        uint16_t right=(uint16_t)s16(d,d->samples[2*i+1]);
        pcm[i]=left | ((uint32_t)right<<16);
    }
    return (int)n;
}

/* One MPEG Layer III frame. The caller retains the unconsumed suffix across
   TCP reads. Keep the bit reservoir for dependent frames, never pass a partial
   frame (or the next frame) to the decoder. meta[2] is bytes consumed here. */
API int zx_radio_v1(decoder *d,const uint8_t *src,int size,uint32_t *pcm,int *meta) {
#ifdef DR_MP3_FLOAT_OUTPUT
#error Radio frame output requires signed 16-bit dr_mp3 samples
#endif
    if (!d || d->kind!=13 || !src || !pcm || !meta || size<0 || size>8192) return -1;
    int pos=0;
    while (size-pos>=4) {
        const uint8_t *h=src+pos;
        if (!drmp3_hdr_valid(h) || DRMP3_HDR_GET_LAYER(h)!=1 || !DRMP3_HDR_GET_BITRATE(h)) {
            ++pos;
            continue;
        }
        int bytes=drmp3_hdr_frame_bytes(h,0)+drmp3_hdr_padding(h);
        if (bytes>size-pos) break;
        drmp3dec_frame_info f={0};
        drmp3_int16 samples[DRMP3_MAX_SAMPLES_PER_FRAME];
        int n=drmp3dec_decode_frame(&d->mp3.decoder,h,bytes,samples,&f);
        pos+=bytes;
        if (!n) continue; /* e.g. joined mid-reservoir */
        if (n<0 || n>1152 || f.layer!=3 || f.channels<1 || f.channels>2 ||
            f.sample_rate<8000 || f.sample_rate>48000) return -1;
        meta[0]=f.sample_rate; meta[1]=f.channels; meta[2]=pos; meta[4]=f.bitrate_kbps;
        for (int i=0;i<n;++i) {
            uint16_t left=samples[i*f.channels], right=samples[(i+1)*f.channels-1];
            pcm[i]=left | ((uint32_t)right<<16);
        }
        return n;
    }
    meta[2]=pos;
    return 0;
}
