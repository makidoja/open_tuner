// sdrwh support: the few helpers of SDR-Tiouner's source.cpp that its radio drivers need (source.cpp itself
// brings in HackRF, files and test signals, which sdrwh does not use). GPL-3.0-or-later.
// Based on OnAir by Kristijonas Adomaitis - https://on-air.dev
#include "dect2/source.h"
#include "dect2/mode_tuning.h"
#include "dect2/gpu_ldpc.h"
#include <string>
#include <vector>
namespace dect2 {
RadioSetting ppmSetting(double step) {
    RadioSetting r;
    r.type = RadioSetting::Number;
    r.key = "ppm";
    r.label = "Frequency correction";
    r.help = "The radio's clock error in ppm (parts per million): positive when its clock runs fast, so that every signal shows up a little below\n"
             "its real frequency. A dongle without a TCXO is often 20-100 ppm off, a HackRF One up to 20 ppm, a radio with a TCXO about 1 ppm.\n"
             "Find it with a signal of known frequency (a broadcast carrier, a time signal, a GSM/LTE base station). 0 = no correction.";
    r.minV = -200; r.maxV = 200; r.step = step > 0 ? step : 0.1; r.unit = "ppm";
    r.def = "0";
    return r;
}

RadioSetting boolSetting(const std::string& key, const std::string& label, const std::string& help, bool def, bool restart) {
    RadioSetting r;
    r.type = RadioSetting::Bool;
    r.key = key; r.label = label; r.help = help;
    r.def = def ? "1" : "0";
    r.restart = restart;
    return r;
}

RadioSetting choiceSetting(const std::string& key, const std::string& label, const std::string& help, std::vector<std::string> values,
                           std::vector<std::string> names, const std::string& def, bool restart) {
    RadioSetting r;
    r.type = RadioSetting::Choice;
    r.key = key; r.label = label; r.help = help;
    r.values = std::move(values); r.names = std::move(names);
    if (r.names.size() != r.values.size()) r.names = r.values;
    r.def = def;
    r.restart = restart;
    return r;
}

std::string usbLinkNote(double, double, bool, bool) { return std::string(); }
const ModeTuning* modeTuning(int) { return nullptr; }
std::unique_ptr<IqSource> makeSource(const DeviceInfo& d) { return makeNativeSource(d); }
#ifdef _WIN32
// The CPU decoder only (gpu_ldpc_stub.cpp): Windows' code asks how much video memory there is.
size_t GpuLdpc::dedicatedMemoryMb() const { return 0; }
#endif
} // namespace dect2
