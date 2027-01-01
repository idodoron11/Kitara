/* A stand-in for ALSA's library: sound cards made up by the test, down to the bytes they are given. So nothing
 * that is tested with it reaches a real card. */
#ifndef FAKE_ALSA_H
#define FAKE_ALSA_H

#include <stdatomic.h>
#include <stdint.h>

/* ALSA's numbers for its formats. */
enum { FAKE_S16 = 2, FAKE_S24 = 6, FAKE_S32 = 10, FAKE_FLOAT = 14, FAKE_S24_3 = 32 };

typedef struct fake_alsa_device { int device; const char* name; int plays; } fake_alsa_device;
typedef struct fake_alsa_card { int number; const char* id; const char* name; fake_alsa_device devices[4]; int deviceCount; } fake_alsa_card;

typedef struct fake_alsa_state {
    fake_alsa_card cards[4];
    int cardCount;

    /* What each hw: device can do. The plug-ins that share a card (default, dmix) take 48000 Hz in stereo and any format. */
    uint64_t formats;                    /* a bit for each number */
    uint32_t channels;                   /* bit n for n channels */
    unsigned int rates[4];
    unsigned int rateOnlyIn16;           /* it has this rate with 16 bits only; 0 for none */
    const unsigned int* map;             /* the positions of the channels, as many as are open; NULL when it doesn't say */
    int opens;                           /* the error of opening it, as errno has it; 0 for none */
    int setsUp;                          /* likewise of taking the format */
    unsigned int periods;                /* the parts of its buffer; 0 for as many as asked for */
    int hasNoMixer;                      /* it can't be shared: there is no dmix for it, and the default device is the card itself */
    int isLost;                          /* it takes nothing, and reports no more than an error for each write */
    uint32_t wantedFrames;               /* it takes so many frames, or a few more, and then none */
    _Atomic uint32_t playsUpTo;          /* it plays no more than so many frames until the test lets it; UINT32_MAX for as fast as it is given them */

    /* What was done with it. */
    int opened, open, waited;            /* waited: it was busy, and the caller would now wait for as long as that lasts */
    int asked;                           /* cards asked through the control interface */
    char name[64];                       /* what was opened last */
    int format;
    unsigned int openChannels, rate;
    uint32_t bufferFrames, startsAt, leastRoom, openPeriods;
    int isWrittenWithoutWaiting;         /* it was written to while its writes don't wait */
    int startedEmpty;                    /* it was started with nothing to play */
    int drops;                           /* it was stopped, and lost what it had not played */
    _Atomic uint32_t writtenFrames, heardFrames;
    uint8_t written[32 * 48000];
} fake_alsa_state;

fake_alsa_state* fake_alsa(void);
/* One card with one device, which takes everything but float, at 44100 and 48000 Hz. */
void fake_alsa_reset(void);

#endif
