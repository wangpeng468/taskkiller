#pragma once

#include <windows.h>
#include <string>

namespace taskbar {
using Report = void (*)(const std::wstring&, bool closed);

void start(HINSTANCE instance, Report report);
void refresh();
void pause();
void stop();
bool self_test();
bool probe();
}
