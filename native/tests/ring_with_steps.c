/* ka_ring.c once more, under other names, with a place to step in just before a flush counts: after
 * the frames it brings can be read, before the ones it drops can't any more. */
#include <stdatomic.h>
#include <stddef.h>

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

static const volatile void* g_flushPos;
static void (*g_step)(void*);
static void* g_stepArg;

static void before_store(const volatile void* target)
{
    void (*step)(void*) = g_step;
    if (!step || target != g_flushPos) return;
    g_step = NULL; /* once */
    step(g_stepArg);
}

#undef atomic_store
#define atomic_store(target, value) \
    (before_store((const volatile void*)(target)), atomic_store_explicit(target, value, memory_order_seq_cst))

#include "../src/ka_ring.c"

#include "ring_with_steps.h"

uint32_t stepped_flush_with(ka_ring* ring, const float* frames, uint32_t frameCount, void (*step)(void*), void* arg)
{
    g_flushPos = &ring->flushPos;
    g_stepArg = arg;
    g_step = step;
    return stepped_flush(ring, frames, frameCount);
}
