// Test-only adapter; not part of a shipping DLL. Hash explicit initialized fields,
// never padding, stream internals or absolute pointers. Output-filter code unchanged.
#include <iostream>
#include <fstream>
#include <string>
#include <vector>
#include <locale>
#include "defns.h"
#include "SAASound.h"
#include "types.h"
#include "SAAConfig.h"
#define private public
#include "SAADevice.h"
#include "SAAImpl.h"
#undef private
typedef unsigned long long U64;
static U64 values[2560];static const char* names[2560];static unsigned count;
static void add(U64& h,U64 x,const char* name){values[count]=x;names[count++]=name;for(int i=0;i<8;i++){h=(h^(x&255))*1099511628211ULL;x>>=8;}}
#define H(x) add(hash,(U64)(x),#x)
extern "C" __declspec(dllexport) U64 __stdcall ReduxSaaValue(int i){return i<0?count:values[i];}
extern "C" __declspec(dllexport) const char* __stdcall ReduxSaaLabel(int i){return names[i];}
extern "C" __declspec(dllexport) U64 __stdcall ReduxSaaState(SAASND object)
{
    CSAADevice& d=((CSAASoundInternal*)object)->m_chip;
    U64 hash=14695981039346656037ULL;
    count=0;
    H(d.m_nCurrentSaaReg);H(d.m_bOutputEnabled);H(d.m_bSync);H(d.m_nOversample);
    for(int i=0;i<6;i++){
        const CSAAFreq& f=*d.Osc[i];
        H(f.m_nCounter);H(f.m_nAdd);H(f.m_nCounter_low);H(f.m_nOversample);
        H(f.m_nCounterLimit_low);H(f.m_nLevel);H(f.m_nCurrentOffset);H(f.m_nCurrentOctave);
        H(f.m_nNextOffset);H(f.m_nNextOctave);H(f.m_bIgnoreOffsetData);H(f.m_bNewData);
        H(f.m_bSync);H(f.m_nSampleRate);H(f.m_nConnectedMode);
        const CSAAAmp& a=*d.Amp[i];
        H(a.leftlevel);H(a.leftlevel_div2);H(a.rightlevel);H(a.rightlevel_div2);
        H(a.m_nOutputIntermediate);H(a.m_nMixMode);H(a.m_bUseEnvelope);H(a.m_bMute);H(a.m_bSync);H(a.last_level_byte);
    }
    H(CSAAFreq::m_nClockRate);
    for(int i=0;i<2048;i++)H(CSAAFreq::m_FreqTable[i]);
    for(int i=0;i<2;i++){
        const CSAANoise& n=*d.Noise[i];
        H(n.m_nCounter);H(n.m_nAdd);H(n.m_nCounter_low);H(n.m_nOversample);
        H(n.m_nCounterLimit_low);H(n.m_bSync);H(n.m_nSampleRate);H(n.m_nSourceMode);H(n.m_nAddBase);H(n.m_nRand);
        const CSAAEnv& e=*d.Env[i];
        H(e.m_nLeftLevel);H(e.m_nRightLevel);H(e.m_pEnvData-CSAAEnv::cs_EnvData);
        H(e.m_bEnabled);H(e.m_bInvertRightChannel);H(e.m_nPhase);H(e.m_nPhasePosition);
        H(e.m_bEnvelopeEnded);H(e.m_bLooping);H(e.m_nNumberOfPhases);H(e.m_nResolution);
        H(e.m_bNewData);H(e.m_nNextData);H(e.m_bClockExternally);
    }
    return hash;
}
