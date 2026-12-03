ZXMAK2-Redux v106 TEST: SAASound exact-interval prototype

Upstream: https://github.com/stripwax/SAASound
Commit: 3d92322030d1e5627cbf8295bed1efc872bad6eb
Authors and BSD-3-Clause terms: Core/LICENCE (retain in binary distributions).
minIni license headers are retained in Core/src/minIni. Linked toolchain notices
are under Licenses. This library is for ZXMAK2's C ABI, not a general replacement
for applications using the original compiler-specific C++ factory/vtable ABI.
All C exports used by ZXMAK2 are retained; C++ factory exports are not shipped.

Build.ps1 -Zig <absolute Zig 0.15.2 exe> -Output <new absolute directory>
Target x86-windows.win7-gnu; Unicode configuration/log paths, 64x oversampling
still selected by the emulator. No fast-math, host-specific CPU target,
filter/level/clock changes. Win7-target import audit is NOT a Win7 runtime test.
Universal CRT was already required by the old library; no installer is run.
ScalarReference retains the original synthesis algorithm plus the same small
portable C++ includes/stream-open adaptations. -Scalar builds this control.
Core changes: exact counter advancement only before the next tone/noise edge,
inside one output sample; scalar event order remains authoritative. See v106
test evidence for byte-exact PCM, explicit chip state and boundary comparisons.

Earlier v105 binary SHA256:
F9FE0360BF103447E055ECAA4CADC49D13C94588770C142E80AAE85C20FB9135
Its original build recipe is unavailable. It reports 3.5.0.1. The unchanged
upstream synthesis and this prototype matched that DLL on the recorded finite
tests; this does not establish bit-for-bit provenance or universal equivalence.
Keep the complete v105 kit for rollback; do not mix arbitrary release DLLs.
