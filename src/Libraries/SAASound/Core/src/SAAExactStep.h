// ZXMAK2-Redux research: exact skipping ONLY before the next low-counter event.
// Original scalar Tick remains authoritative at every event boundary.
#ifndef SAA_EXACT_STEP_H
#define SAA_EXACT_STEP_H
#include <limits.h>
inline unsigned int SaaQuietLimit(unsigned long counter, unsigned long low,
    unsigned long limit, unsigned long add, unsigned long threshold,
    unsigned int maximum)
{
    // Outside the ordinary non-overflow domain preserve scalar semantics.
    if (!threshold || counter >= threshold || low >= limit || add > ULONG_MAX - threshold)
        return 0;
    if (!add) return maximum;
    unsigned long long distance = (unsigned long long)(limit - low) * threshold - counter;
    unsigned long long quiet = (distance - 1) / add;
    return quiet < maximum ? (unsigned int)quiet : maximum;
}
inline void SaaAdvanceQuiet(unsigned long& counter, unsigned long& low,
    unsigned long add, unsigned long threshold, unsigned int ticks)
{
    unsigned long long sum = counter + (unsigned long long)add * ticks;
    low += (unsigned long)(sum / threshold);
    counter = (unsigned long)(sum % threshold);
}
#endif
