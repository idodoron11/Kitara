/* A stand-in for PulseAudio's library, with a server that the test makes up. It can be asked for its outputs, and opens streams that play nothing. */
#ifndef FAKE_PULSE_H
#define FAKE_PULSE_H

typedef struct fake_pulse_sink { const char* name; const char* description; const char* card; const char* device; } fake_pulse_sink; /* NULL: it doesn't say */

typedef struct fake_pulse_state {
    int isRunning;                /* else it can't be reached */
    fake_pulse_sink sinks[4];     
    int sinkCount;
    int defaultSink;              /* which of them */
    char opened[64];              /* what the last stream was opened on; "(default)" when no output was named */
    int streams;
} fake_pulse_state;

fake_pulse_state* fake_pulse(void);

#endif
