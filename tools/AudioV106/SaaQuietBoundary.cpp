#include <stdio.h>
#include <stdint.h>
#include "SAAExactStep.h"
static uint32_t rng=106;
static uint32_t next(){rng^=rng<<13;rng^=rng>>17;rng^=rng<<5;return rng;}
int main(){
 if(sizeof(unsigned long)!=4){puts("Test requires Windows x86 unsigned long");return 2;}
 for(int i=0;i<1000000;i++){
  unsigned long threshold=(i%2)?(next()%800000000+1):(next()|1);
  unsigned long limit=1UL<<(next()%8),low=next()%(limit+1);
  unsigned long c=next(),add=next();
  if(i%3)c%=threshold;
  if(i%5)add%=threshold;
  unsigned int max=next()%128;
  unsigned int q=SaaQuietLimit(c,low,limit,add,threshold,max);
  if(q>max)return 3;
  if(q){
   unsigned long c2=c,l2=low;
   for(unsigned int j=0;j<q;j++){
    c2+=add;
    while(c2>=threshold){c2-=threshold;l2++;if(l2>=limit){puts("Skipped event");return 4;}}
   }
   SaaAdvanceQuiet(c,low,add,threshold,q);
   if(c!=c2||low!=l2){puts("Counter mismatch");return 5;}
  }
 }
 puts("PASS 1000000 exact quiet-interval/counter boundary cases (32-bit arithmetic)");return 0;
}
