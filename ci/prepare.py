#!/usr/bin/env python3
"""Prepare a WIZnet-PICO-C 1.0.0 tree to build PicoTuneWH.

usage: prepare.py <wiznet-pico-c dir> <BOARD_NAME> [PTWH_ENHANCED 0|1]

- copies src/ into examples/picotunewh and builds only that example
- selects the board (W5500_EVB_PICO or W5100S_EVB_PICO)
- SPI 31.5 MHz + SPI DMA in the WIZnet port, as in G4EWJ's build
- adds wizchip_initialize_ewj(): G4EWJ's variant of wizchip_initialize()
  that does not block waiting for an Ethernet link (the firmware handles
  link-up itself). It was a local change to the WIZnet port library and is
  not included in the published PicoTuneWH source.
"""
import os, re, shutil, sys

root, board = sys.argv[1], sys.argv[2]
here = os.path.dirname(os.path.abspath(__file__))

dest = os.path.join(root, 'examples', 'picotunewh')
shutil.rmtree(dest, ignore_errors=True)
shutil.copytree(os.path.join(here, '..', 'src'), dest)
enhanced = sys.argv[3] if len(sys.argv) > 3 else '1'
with open(os.path.join(dest, 'CMakeLists.txt'), 'a') as f:
    f.write('\ntarget_compile_definitions(${TARGET_NAME} PRIVATE PTWH_ENHANCED=%s)\n' % enhanced)
with open(os.path.join(root, 'examples', 'CMakeLists.txt'), 'w') as f:
    f.write('add_subdirectory(picotunewh)\n')

top = os.path.join(root, 'CMakeLists.txt')
s = open(top).read()
s, n = re.subn(r'(?m)^\s*#?\s*set\(BOARD_NAME W55RP20_EVB_PICO\)', 'set(BOARD_NAME %s)' % board, s, count=1)
s = re.sub(r'(?m)^(\s*)set\(BOARD_NAME (?!%s\))' % board, r'\1#set(BOARD_NAME ', s)
assert 'set(BOARD_NAME %s)' % board in s, 'board selection failed'
open(top, 'w').write(s)

c = os.path.join(root, 'port', 'ioLibrary_Driver', 'src', 'w5x00_spi.c')
s = open(c).read()
start = s.index('void wizchip_initialize(void)')
end = s.index('/* Check PHY link status */', start)
close = s.index('} while (temp == PHY_LINK_OFF);', end) + len('} while (temp == PHY_LINK_OFF);')
body = s[start:end].replace('void wizchip_initialize(void)', 'void wizchip_initialize_ewj(void)', 1)
func = '\n\n/* PicoTuneWH: initialise without waiting for the PHY link */\n' + body.rstrip() + '\n    (void)temp;\n}\n'
s = s + func
open(c, 'w').write(s)

# G4EWJ's library settings, recovered from the released 0v3e UF2s:
# SPI to the WIZnet chip at 31.5 MHz (stock: 5 MHz) with SPI DMA enabled
# (globals.h defines USE_SPI_DMA; the stock library header has it off).
# At 5 MHz without DMA a second transport stream overruns the Pico.
assert 'spi_init(SPI_PORT, 5000 * 1000);' in open(c).read()
s = open(c).read().replace('spi_init(SPI_PORT, 5000 * 1000);', 'spi_init(SPI_PORT, 31500000);', 1)
open(c, 'w').write(s)

h = os.path.join(root, 'port', 'ioLibrary_Driver', 'inc', 'w5x00_spi.h')
s = open(h).read()
s = s.replace('void wizchip_initialize(void);', 'void wizchip_initialize(void);\nvoid wizchip_initialize_ewj(void);', 1)
assert '//#define USE_SPI_DMA' in s
s = s.replace('//#define USE_SPI_DMA', '#define USE_SPI_DMA', 1)
open(h, 'w').write(s)
print('prepared', root, 'for', board)
