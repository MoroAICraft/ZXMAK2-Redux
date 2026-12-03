CardCostProbe / CardCostRun - private v102 synthetic profiling, 2026-11-23

Scope: all eight accepted sound cards + ordinary AY + MultiSound/OPL3 pair.
Only private runtime copies under tmp/audio-v102-20261123/probes/card-cost.
No installed emulator, user VMZ or external medium is loaded or modified.
The runner rejects arbitrary roots and refuses to overwrite a previous result.
It copies an exact baseline/candidate release, builds x86 with .NET Framework
4 compiler and the candidate's PortableBootstrap. Root coordinates serial runs.

Modes:
 perf    untraced complete synthetic CPU/bus/video/chip/mixer frames; minimal sink.
 profile same workload, per BeginFrame/EndFrame delegate elapsed/allocation counters.
         Costs are inclusive, can overlap, must not be added as exclusive CPU.
 hash    per-source and final PCM FNV64, peak/RMS, final CPU and all-RAM SHA256.
         Its wall time includes hashing/statistics and is not a performance result.
All modes report whole-process CPU, elapsed distribution, managed domain allocations,
GC counts, actual clock, child renderer list, requested/effective hardware switches.
Counter values can be quantized; domain allocations are not native allocated bytes.
No GC.Collect is forced. Affinity is optional, priority stays Normal.

Workloads:
 idle = reset/no sound register writes; enabled GS/NeoGS run actual idle firmware.
 psg = 3 tones+noise in each PSG; fm = six YM2203 channels; saa = six SAA tones;
 midi = 12 sustained MIDI notes through actual serial parser with bundled bank;
 opl = 18 OPL3 channels; pcm = 12 ROM wavetable channels; all = available paths.
Setup uses renderer APIs for certain child blocks and is explicitly not a guest
program, port-decoder acceptance, real song, live output or hardware-listening test.
GS/NeoGS active MOD/MP3 playback is NOT simulated or claimed by the idle CPU loop.
Use real NedoOS and other regression probes separately for those boundaries.
Evo defaults to 14MHz, 44100Hz output. Spectrum48 comparison is available only
for supported cards; standalone OPL3 correctly requires Evo. No sound quality,
clock/sampling rate or chip feature is reduced by these fixtures.

Example (run serially only after coordination with root):
 .\CardCostRun.ps1 -Variant baseline -Mode profile -Name first -Frames 150 -Warmup 100
 .\CardCostRun.ps1 -Variant candidate -Mode perf -Name round01 -Matrix full -Frames 1000 -Warmup 300
 .\CardCostRun.ps1 -Variant baseline -Mode hash -Name exact01 -Matrix full -Frames 30 -Warmup 5
 -CaseFilter '^(multi|pair),' selects rows. -PrepareOnly compiles/copies without runs.
Same case/order/frames/warmup/clock/runtime inputs are required for comparisons.
Use alternating repeated baseline/candidate timings. Small exploratory 80-frame
profiles are not acceptance/performance claims; p99 needs much longer series.

Initial exploratory profile (baseline v101, 80 frames +30warm, Evo14MHz):
 no card 3.959ms/frame; AYidle4.029/active4.118; TSFMidle4.424/all5.655;
 MultiGSoff idle4.468/GSon5.059/all6.604; pairGSon idle5.269/all6.679;
 Omni idle5.359/all6.859. Different cases are different workloads, not speedups.
 Pair all: SAAclockon1.161ms/frame; GS0.846; OPN0.219; OPL3 0.175;
 two PSG0.187; MIDI0.060. Omni NeoGS idle firmware0.877 +~15KB/frame allocation.
 Two PSG allocate about175KB/frame; single AY about89KB/frame in this control.
 These are short callback/profile observations, not timing guarantees on any PC.
 Exact evidence: probes/card-cost/baseline-initial01-profile-evo/*.txt.
