// Measurement-only candidate: protected YMF278B FM engine, identical clocks,
// output scaling and rounding, but no inaccessible wavetable stages. Does NOT
// replace any shipped DLL or alter the MoonSound/OmniSound model.
#include <cstdio>
#include <chrono>
#include "ymfm_opl.h"
class max_fm_probe : public ymfm::ymf278b {
public:
    explicit max_fm_probe(ymfm::ymfm_interface &i):ymf278b(i){}
    void generate_fm(output_data *o) {
        static const int16_t scale[8]={0x7fa,0x5a4,0x3fd,0x2d2,0x1fe,0x169,0xff,0};
        // Constants copied from this exact core's private 192/171 clock ratio.
        m_fm_pos+=21;
        if(m_fm_pos>=171){m_fm.clock(fm_engine::ALL_CHANNELS);m_fm_pos-=171;}
        m_fm.clock(fm_engine::ALL_CHANNELS);
        fm_engine::output_data fm;
        m_fm.output(fm.clear(),0,32767,fm_engine::ALL_CHANNELS);
        o->data[0]=fm.data[2];o->data[1]=fm.data[3];o->data[2]=o->data[3]=0;
        o->data[4]=(fm.data[0]*scale[m_pcm.regs().mix_fm_l()])>>11;
        o->data[5]=(fm.data[1]*scale[m_pcm.regs().mix_fm_r()])>>11;
        o->clamp16();
    }
};
static void reg(ymfm::ymf278b &c,unsigned r,unsigned v){c.write(r>=256?2:0,r);c.write(r>=256?3:1,v);}
static void init(ymfm::ymf278b &c,bool active){
    c.reset();reg(c,0x105,2);c.write(4,0xf8);c.write(5,0);reg(c,0x105,0);c.read_status();
    if(active){
        reg(c,0x105,1);reg(c,0x20,1);reg(c,0x23,1);reg(c,0x40,0x10);reg(c,0x43,0);
        reg(c,0x60,0xf0);reg(c,0x63,0xf0);reg(c,0x80,0x07);reg(c,0x83,0x07);
        reg(c,0xc0,0x30);reg(c,0xa0,0x80);reg(c,0xb0,0x31);
    }
}
int main(){
    ymfm::ymfm_interface ia,ib;ymfm::ymf278b a(ia);max_fm_probe b(ib);
    ymfm::ymf278b::output_data oa,ob;unsigned rnd=104;uint64_t checksum=0;
    init(a,true);init(b,true);
    for(unsigned n=0;n<1000000;n++){
        if(n%97==0){rnd=rnd*1664525+1013904223;unsigned p=(rnd>>16)&3;unsigned v=rnd>>24;a.write(p,v);b.write(p,v);}
        if(n%251==0&&a.read_status()!=b.read_status()){std::puts("FAIL status");return 1;}
        a.generate(&oa);b.generate_fm(&ob);
        for(unsigned ch=0;ch<6;ch++)if(oa.data[ch]!=ob.data[ch]){std::printf("FAIL PCM sample=%u channel=%u\n",n,ch);return 1;}
        checksum+=uint16_t(oa.data[4]);
    }
    std::printf("PASS 1000000 samples/all 6 lanes, guest offsets 0..3 and status; checksum=%llu\n",(unsigned long long)checksum);
    for(int active=0;active<2;active++)for(int round=0;round<5;round++)for(int slot=0;slot<2;slot++){
        bool fast=(round%2)?slot==0:slot==1;init(a,active);init(b,active);
        auto start=std::chrono::steady_clock::now();
        for(unsigned n=0;n<4410000;n++){
            if(fast)b.generate_fm(&oa);else a.generate(&oa);
            checksum+=uint16_t(oa.data[4]);
        }
        double ms=std::chrono::duration<double,std::milli>(std::chrono::steady_clock::now()-start).count();
        std::printf("BENCH active=%d round=%d path=%s ms_per_audio_frame=%.6f\n",active,round,fast?"fm-only":"full",ms/5000);
    }
    std::printf("SUM %llu\n",(unsigned long long)checksum);
}
