#include "ka_equaliser.h"

#include <math.h>
#include <stddef.h>
#include <string.h>

#define FRESH 4u /* in `latest`: the callback has not taken this curve */
#define BLOCK 256u
#define PI 3.14159265358979323846
#define LN2 0.69314718055994530942

/* The centres of the bands in Hz, and their width in octaves. EqualiserCurve.cs has the same centres. */
static const double CENTRES[KA_EQUALISER_BANKS][KA_EQUALISER_BANDS] = {
    { 31.25, 62.5, 125, 250, 500, 1000, 2000, 4000, 8000, 16000 },
    { 31.25, 49.2, 77.5, 122, 192.3, 302.9, 477, 751.3, 1183.3, 1863.7, 2935.3, 4623.1, 7281.4, 11468.3, 18062.5 },
};
static const uint32_t BANDS[KA_EQUALISER_BANKS] = { 10, 15 };
static const double WIDTHS[KA_EQUALISER_BANKS] = { 1.0, 0.79 };

/* The highest centre that gets a filter, as a part of half the sample rate. There is nothing to filter from
 * half the rate up, and close below it the width in octaves loses its meaning: the filter would spread
 * over everything under it. */
#define HIGHEST_CENTRE 0.9
static const ka_section FLAT = { 1, 0, 0, 0, 0 };

/* ---------------------------------------------------------------- the control side */

static int has_filter(double centre, uint32_t sampleRate)
{
    return centre < HIGHEST_CENTRE * sampleRate / 2;
}

/* The peaking filter of the Audio EQ Cookbook (https://www.w3.org/TR/audio-eq-cookbook/), with the
 * width in octaves between the points of half the gain, and a0 divided out. */
static ka_section peaking(double centre, double width, double gain, uint32_t sampleRate)
{
    if (!has_filter(centre, sampleRate)) return FLAT;
    double w0 = 2 * PI * centre / sampleRate;
    double a = pow(10, gain / 40);
    double alpha = sin(w0) * sinh(LN2 / 2 * width * w0 / sin(w0));
    double a0 = 1 + alpha / a;
    ka_section s;
    s.b0 = (1 + alpha * a) / a0;
    s.b1 = s.a1 = -2 * cos(w0) / a0;
    s.b2 = (1 - alpha * a) / a0;
    s.a2 = (1 - alpha / a) / a0;
    return s;
}

/* Whether a band of this bank does anything at this rate. */
static int is_used(const ka_equaliser* eq, int bank)
{
    if (eq->bands != BANDS[bank]) return 0;
    for (uint32_t i = 0; i < eq->bands; i++) if (eq->gains[i] != 0 && has_filter(CENTRES[bank][i], eq->sampleRate)) return 1;
    return 0;
}

static void compute(const ka_equaliser* eq, ka_curve* curve)
{
    curve->gain = eq->bands ? pow(10, eq->preAmp / 20) : 1;
    for (int bank = 0; bank < KA_EQUALISER_BANKS; bank++) {
        int used = is_used(eq, bank);
        curve->wet[bank] = used;
        for (uint32_t i = 0; i < KA_EQUALISER_BANDS; i++)
            curve->sections[bank][i] = i < BANDS[bank] ? peaking(CENTRES[bank][i], WIDTHS[bank], used ? eq->gains[i] : 0, eq->sampleRate) : FLAT;
    }
}

void ka_equaliser_init(ka_equaliser* eq)
{
    memset(eq, 0, sizeof *eq);
    atomic_init(&eq->latest, 0);
}

void ka_equaliser_open(ka_equaliser* eq, uint32_t sampleRate, uint32_t rampFrames)
{
    eq->sampleRate = sampleRate;
    eq->rampFrames = rampFrames ? rampFrames : 1;
    eq->goal = 0;
    eq->spare = 1;
    atomic_store(&eq->latest, 2);
    compute(eq, &eq->curves[eq->goal]);
    ka_equaliser_restart(eq);
}

void ka_equaliser_close(ka_equaliser* eq)
{
    eq->sampleRate = 0;
}

int ka_equaliser_set(ka_equaliser* eq, double preAmp, const double* gains, uint32_t bands)
{
    if (bands != 0 && bands != BANDS[0] && bands != BANDS[1]) return 1;
    if (bands != 0 && (!gains || !isfinite(preAmp))) return 1;
    for (uint32_t i = 0; i < bands; i++) if (!isfinite(gains[i])) return 1;
    eq->bands = bands;
    eq->preAmp = bands ? preAmp : 0;
    if (bands) memcpy(eq->gains, gains, bands * sizeof *gains);
    if (eq->sampleRate == 0) return 0; /* ka_equaliser_open computes it */
    compute(eq, &eq->curves[eq->spare]);
    eq->spare = atomic_exchange(&eq->latest, eq->spare | FRESH) & ~FRESH;
    return 0;
}

/* ---------------------------------------------------------------- the callback */

static double between(double from, double goal, double t)
{
    return goal + (from - goal) * t;
}

/* t: how much of the glide is left, from 1 to 0. What lies between two such filters for one centre is always a
 * stable one, for that centre. */
static ka_section section_between(const ka_section* from, const ka_section* goal, double t)
{
    ka_section s;
    s.b0 = between(from->b0, goal->b0, t);
    s.b1 = between(from->b1, goal->b1, t);
    s.b2 = between(from->b2, goal->b2, t);
    s.a1 = between(from->a1, goal->a1, t);
    s.a2 = between(from->a2, goal->a2, t);
    return s;
}

/* The curve that was heard last, which is on the way to the goal while a glide runs. */
static void heard(const ka_equaliser* eq, ka_curve* curve)
{
    const ka_curve* goal = &eq->curves[eq->goal];
    double t = (double)eq->rampLeft / eq->rampFrames;
    if (eq->rampLeft == 0) { *curve = *goal; return; }
    curve->gain = between(eq->from.gain, goal->gain, t);
    for (int bank = 0; bank < KA_EQUALISER_BANKS; bank++) {
        curve->wet[bank] = between(eq->from.wet[bank], goal->wet[bank], t);
        for (int i = 0; i < KA_EQUALISER_BANDS; i++)
            curve->sections[bank][i] = section_between(&eq->from.sections[bank][i], &goal->sections[bank][i], t);
    }
}

static int has_new_curve(ka_equaliser* eq)
{
    return (atomic_load(&eq->latest) & FRESH) != 0;
}

static void take_curve(ka_equaliser* eq)
{
    if (has_new_curve(eq)) eq->goal = atomic_exchange(&eq->latest, eq->goal) & ~FRESH;
}

/* Starts the glide from eq->from to the curve set last. */
static void glide(ka_equaliser* eq)
{
    take_curve(eq);
    const ka_curve* goal = &eq->curves[eq->goal];
    for (int bank = 0; bank < KA_EQUALISER_BANKS; bank++) {
        if (eq->from.wet[bank] != 0 || goal->wet[bank] == 0) continue;
        /* It was passed by. Its filters are flat, so with the frames that went by in their memory it is as
         * if it had been in use all along, and nothing jumps. */
        eq->from.wet[bank] = 1;
        for (int c = 0; c < KA_EQUALISER_CHANNELS; c++)
            for (int i = 1; i <= KA_EQUALISER_BANDS; i++) memcpy(eq->history[c][bank][i], eq->history[c][bank][0], sizeof eq->history[c][bank][i]);
    }
    eq->rampLeft = memcmp(&eq->from, goal, sizeof *goal) == 0 ? 0 : eq->rampFrames;
}

void ka_equaliser_settle(ka_equaliser* eq)
{
    heard(eq, &eq->from);
    glide(eq);
    eq->rampLeft = 0;
}

void ka_equaliser_restart(ka_equaliser* eq)
{
    take_curve(eq);
    eq->rampLeft = 0;
    ka_equaliser_silence(eq);
}

void ka_equaliser_follow(ka_equaliser* eq, const ka_equaliser* old)
{
    heard(old, &eq->from);
    memcpy(eq->history, old->history, sizeof eq->history);
    glide(eq);
}

void ka_equaliser_silence(ka_equaliser* eq)
{
    memset(eq->history, 0, sizeof eq->history);
}

/* The last two samples of a point move on. */
static void remember(double* history, const double* samples, uint32_t count)
{
    history[1] = count > 1 ? samples[count - 2] : history[0];
    history[0] = samples[count - 1];
}

/* Runs one filter over the samples in place, gliding if left is given. */
static void run_section(const ka_section* from, const ka_section* goal, const double* left, double* samples, uint32_t count, double* before, const double* after)
{
    ka_section s = *goal;
    double x1 = before[0], x2 = before[1], y1 = after[0], y2 = after[1];
    for (uint32_t i = 0; i < count; i++) {
        if (left) s = section_between(from, goal, left[i]);
        double x = samples[i];
        double y = s.b0 * x + s.b1 * x1 + s.b2 * x2 - s.a1 * y1 - s.a2 * y2;
        x2 = x1;
        x1 = x;
        y2 = y1;
        y1 = y;
        samples[i] = y;
    }
    before[0] = x1;
    before[1] = x2;
}

/* Runs a bank over the samples of one channel in place. */
static void run_bank(const ka_equaliser* eq, int bank, const double* left, double* samples, uint32_t count, double (*history)[2])
{
    const ka_curve* goal = &eq->curves[eq->goal];
    if (goal->wet[bank] == 0 && (!left || eq->from.wet[bank] == 0)) {
        remember(history[0], samples, count);
        return;
    }
    double dry[BLOCK];
    if (left) memcpy(dry, samples, count * sizeof *samples);
    for (uint32_t i = 0; i < BANDS[bank]; i++)
        run_section(&eq->from.sections[bank][i], &goal->sections[bank][i], left, samples, count, history[i], history[i + 1]);
    remember(history[BANDS[bank]], samples, count);
    if (!left) return;
    for (uint32_t i = 0; i < count; i++) samples[i] = dry[i] + between(eq->from.wet[bank], goal->wet[bank], left[i]) * (samples[i] - dry[i]);
}

/* What has decayed to nothing is nothing, before it gets so small that the processor turns slow on it; and
 * a damaged file must not leave the filters with infinities. */
static void clean(double* history)
{
    for (int i = 0; i < 2; i++) {
        double size = fabs(history[i]);
        if (!(size > 1e-30 && size < 1e30)) history[i] = 0;
    }
}

int ka_equaliser_apply(ka_equaliser* eq, float* frames, uint32_t frameCount, uint32_t channels)
{
    int changed = 0;
    if (has_new_curve(eq)) {
        heard(eq, &eq->from);
        glide(eq);
    }
    while (frameCount > 0) {
        const ka_curve* goal = &eq->curves[eq->goal];
        if (eq->rampLeft == 0 && goal->gain == 1 && goal->wet[0] == 0 && goal->wet[1] == 0) {
            uint32_t count = frameCount < 2 ? frameCount : 2;
            const float* last = frames + (size_t)(frameCount - count) * channels;
            for (uint32_t c = 0; c < channels; c++) {
                double samples[2];
                for (uint32_t i = 0; i < count; i++) samples[i] = last[(size_t)i * channels + c];
                for (int bank = 0; bank < KA_EQUALISER_BANKS; bank++) remember(eq->history[c][bank][0], samples, count);
            }
            break;
        }
        changed = 1;
        uint32_t count = frameCount < BLOCK ? frameCount : BLOCK;
        double left[BLOCK];
        const double* glides = NULL;
        if (eq->rampLeft > 0) {
            if (count > eq->rampLeft) count = eq->rampLeft;
            for (uint32_t i = 0; i < count; i++) left[i] = (double)(eq->rampLeft - 1 - i) / eq->rampFrames;
            glides = left;
        }
        for (uint32_t c = 0; c < channels; c++) {
            double samples[BLOCK];
            for (uint32_t i = 0; i < count; i++)
                samples[i] = frames[(size_t)i * channels + c] * (glides ? between(eq->from.gain, goal->gain, left[i]) : goal->gain);
            for (int bank = 0; bank < KA_EQUALISER_BANKS; bank++) {
                run_bank(eq, bank, glides, samples, count, eq->history[c][bank]);
                for (int i = 0; i <= KA_EQUALISER_BANDS; i++) clean(eq->history[c][bank][i]);
            }
            for (uint32_t i = 0; i < count; i++) frames[(size_t)i * channels + c] = (float)samples[i];
        }
        if (glides) eq->rampLeft -= count;
        frames += (size_t)count * channels;
        frameCount -= count;
    }
    return changed;
}
