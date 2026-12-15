#include "board.h"

#ifndef DEMO_VERSION
#error "Tetapkan versi aplikasi demo."
#endif

void firmware_main(void) {
    board_init();
    const char want[] = "RAM1 VERSION";
    for (;;) {
        const char *line = wire_poll();
        if (line == NULL) continue;
        size_t i = 0;
        while (want[i] && line[i] == want[i]) ++i;
        if (want[i] == '\0' && line[i] == '\0') wire_send("RAM1 APP " DEMO_VERSION);
        else wire_send("RAM1 ERR COMMAND");
    }
}
