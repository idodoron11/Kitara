/* The sound cards of a Linux computer, as ALSA has them: what is opened there in exclusive mode, while shared mode
 * plays through a sound server that has other names for them. Elsewhere there are none. */
#ifndef KA_CARDS_H
#define KA_CARDS_H

#include "miniaudio.h"

/* A device of a card that can play. */
typedef struct ka_card_device {
    int card, device;  /* ALSA's numbers for them now: a card can have another one after a restart */
    char id[256];      /* hw:CARD=...,DEV=..., with the card's own name for itself */
    char name[256];    /* what the user is shown: the card, and which of its outputs */
} ka_card_device;

/* Reads them into an array for the caller to free, and returns how many there are. It asks the cards for their names only,
 * and opens no device. */
int ka_cards_read(ma_context* alsa, ka_card_device** devices);

/* Whether an open device takes 24 bits at the low end of 32: miniaudio believes that they are 32 bits. */
int ka_cards_wants_low_24(const ma_device* device);

/* Calls found for each output of PulseAudio, or PipeWire in its place, that is a device of a card. Returns nonzero when the server doesn't answer. */
typedef void (*ka_sink_found)(void* user, const char* sink, int card, int device);
int ka_cards_read_sinks(ma_context* pulse, ka_sink_found found, void* user);

#endif
