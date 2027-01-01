/* ka_ring.c once more, under other names, with a place to step in just before a flush counts: after
 * the frames it brings can be read, before the ones it drops can't any more. */
#include <stdatomic.h>
#include <stddef.h>
#include <stdlib.h>

#define ka_ring_init stepped_init
#define ka_ring_uninit stepped_uninit
#define ka_ring_write stepped_write
#define ka_ring_writable stepped_writable
#define ka_ring_flush stepped_flush
#define ka_ring_resize stepped_resize
#define ka_ring_discard stepped_discard
#define ka_ring_read stepped_read
#define ka_ring_next_position stepped_next_position
#define ka_ring_readable stepped_readable
#define ka_ring_read_position stepped_read_position

#include "ring_with_steps.h"

static const volatile void* g_target;
static void (*g_step)(void*);
static void* g_stepArg;

static void before_store(const volatile void* target)
{
    void (*step)(void*) = g_step;
    if (!step || target != g_target) return;
    g_step = NULL; /* once */
    step(g_stepArg);
}

#undef atomic_store
#define atomic_store(target, value) \
    (before_store((const volatile void*)(target)), atomic_store_explicit(target, value, memory_order_seq_cst))

/* In a resize: a read that began just before the new memory counts, and ends once it has been waited for twice. */
static ka_ring* g_resized;
static int g_waits, g_freedInRead;

static void before_load(const volatile void* target)
{
    if (!g_resized || target != (const volatile void*)&g_resized->reading) return;
    if (++g_waits == 3) atomic_store_explicit(&g_resized->reading, 0, memory_order_seq_cst);
}

static void begin_read(void* ring)
{
    atomic_store_explicit(&((ka_ring*)ring)->reading, 1, memory_order_seq_cst);
}

static void checked_free(void* memory)
{
    if (g_resized && atomic_load_explicit(&g_resized->reading, memory_order_seq_cst)) g_freedInRead = 1;
    free(memory);
}

#undef atomic_load
#define atomic_load(target) (before_load((const volatile void*)(target)), atomic_load_explicit(target, memory_order_seq_cst))
#define free checked_free

#include "../src/ka_ring.c"

#undef free

uint32_t stepped_flush_with(ka_ring* ring, const float* frames, uint32_t frameCount, void (*step)(void*), void* arg)
{
    g_target = &ring->flushPos;
    g_stepArg = arg;
    g_step = step;
    return stepped_flush(ring, frames, frameCount);
}

int stepped_resize_during_read(ka_ring* ring, uint32_t capacityFrames, int* freedInRead)
{
    g_target = &ring->memory;
    g_stepArg = ring;
    g_step = begin_read;
    g_resized = ring;
    g_waits = g_freedInRead = 0;
    int resized = stepped_resize(ring, capacityFrames);
    *freedInRead = g_freedInRead;
    g_resized = NULL;
    atomic_store_explicit(&ring->reading, 0, memory_order_seq_cst);
    return resized;
}
