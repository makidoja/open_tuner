// DATV-OT: the receiver never needs OnAir's built-in test programme (it needs FFmpeg): null packets instead.
#include "dect2/demo_ts.h"
#include <cstring>
namespace dect2 {
std::function<void(uint8_t*)> demoTsSource(double) {
    return [](uint8_t* p) { std::memset(p, 0xff, 188); p[0] = 0x47; p[1] = 0x1f; p[2] = 0xff; p[3] = 0x10; };
}
}
