// White-box companion to the public-C-ABI differential test. The production
// DLL API is unchanged. Expose only the bridge's protected override callbacks
// in this private executable, then compare them to the unmodified ssg_engine.
#include <algorithm>
#include <cstdint>
#include <new>
#include <cstdio>
#include "ymfm_opn.h"
#define protected public
#include "ymfm_opn_bridge.cpp"
#undef protected

int main()
{
    ymfm::ymfm_interface original_interface;
    ymfm::ssg_engine original(original_interface);
    opn_bridge candidate;
    original.reset();
    candidate.reset();
    uint32_t random = 0x2203;
    unsigned checks = 0;
    for (unsigned step = 0; step < 100000; ++step)
    {
        random = random * 1664525U + 1013904223U;
        if ((random & 255) == 0)
        {
            original.reset();
            candidate.reset();
        }
        else
        {
            uint32_t reg = (random >> 8) & 15;
            uint8_t value = uint8_t(random >> 16);
            original.write(reg, value);
            candidate.address(uint8_t(reg));
            candidate.data(value);
        }
        for (uint32_t reg = 0; reg < 16; ++reg)
        {
            ++checks;
            if (original.read(reg) != candidate.ssg_read(reg))
            {
                std::printf("FAIL step=%u reg=%u original=%u candidate=%u\n",
                    step, reg, original.read(reg), candidate.ssg_read(reg));
                return 1;
            }
        }
    }
    std::printf("SSG REGISTER SHADOW PASS checks=%u (including I/O directions/reset)\n", checks);
    return 0;
}
