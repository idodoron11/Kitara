/* The ring of ka_ring.c, compiled for the tests with a place to step in during a flush or a resize. */
#ifndef RING_WITH_STEPS_H
#define RING_WITH_STEPS_H

#include "ka_ring.h"

int stepped_init(ka_ring* ring, uint32_t channels, uint32_t capacityFrames, uint32_t spareFrames);
void stepped_uninit(ka_ring* ring);
uint32_t stepped_write(ka_ring* ring, const float* frames, uint32_t frameCount);
uint32_t stepped_read(ka_ring* ring, float* dst, uint32_t frameCount);
/* A flush in which `step` runs once the frames it brings can be read, but before it drops the old ones. */
uint32_t stepped_flush_with(ka_ring* ring, const float* frames, uint32_t frameCount, void (*step)(void*), void* arg);

/* A resize while a read that began with the old memory goes on for a while. freedInRead: that memory was freed before the read had ended. */
int stepped_resize_during_read(ka_ring* ring, uint32_t capacityFrames, int* freedInRead);

#endif
