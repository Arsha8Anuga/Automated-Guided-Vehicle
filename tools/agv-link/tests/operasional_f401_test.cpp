#include <cassert>
#include <iostream>
#include "../firmware/AGV_STM32F401/AGV_STM32F401.ino"

void command(const char *text) {
  input += text;
  while (!input.empty()) loop();
}

int main() {
  setup();
  levels[PA15] = HIGH;
  levels[PB4] = HIGH;
  levels[PC11] = HIGH;
  levels[PC9] = HIGH;
  analogLevels.fill(300);
  fakeMillis = 500;
  loop();

  // Uji kombinasi DIP yang mengizinkan gerak pada bench biasa.
  levels[PA15] = LOW;
  command("JOG P\nJOG 500 W\nGO 12345678\n");
  assert(!motion.active() && !manualDrive.direction());
  assert(!motionInputsSafe());

  levels[PB4] = LOW;
  command("CAL WHITE\n");
  analogLevels.fill(3900);
  analogLevels[PC1] = 430;
  analogLevels[PC3] = 290;
  command("CAL BLACK\n");
  leftEdges = rightEdges = UINT32_MAX;
  fakeMillis = UINT32_MAX - 1000;
  loop();

  // Jalur output langsung dan permit juga harus menolak nilai gerak.
  setWheels({77, 77});
  setWheelOutputs(-77, 77);
  sendMotionHeartbeat(true);
  command("STOP\n");
  for (const auto pin : kWheelPins) assert(levels[pin] == LOW);
  assert(pwmWrites == 0 && motorHighWrites == 0);
  std::cout << serialOut.str();
}
