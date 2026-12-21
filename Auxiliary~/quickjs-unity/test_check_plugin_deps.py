#!/usr/bin/env python3
"""Feeds check-plugin-deps.py's PE reader a DLL with and without a debug section.

    python3 Auxiliary~/quickjs-unity/test_check_plugin_deps.py
"""

import importlib.util
import struct
import sys
from pathlib import Path

sys.dont_write_bytecode = True
spec = importlib.util.spec_from_file_location("check", Path(__file__).with_name("check-plugin-deps.py"))
check = importlib.util.module_from_spec(spec)
spec.loader.exec_module(check)


def pe(section_names, symbol_table=True):
    """A minimal PE: headers, a section table, and a COFF string table for long names,
    or long names left pointing into a symbol table the header says is absent."""
    strings = b""
    table = b""
    for name, size in section_names:
        if len(name) > 8:
            field = f"/{4 + len(strings)}".encode()
            strings += name.encode() + b"\0"
        else:
            field = name.encode()
        table += field.ljust(8, b"\0") + struct.pack("<IIIIIIHHI", 0, 0, size, 0, 0, 0, 0, 0, 0)
    pe_at = 0x40
    header_end = pe_at + 24 + len(table)
    coff = struct.pack("<HHIIIHH", 0x8664, len(section_names), 0, header_end if symbol_table else 0, 0, 0, 0x2022)
    data = bytearray(b"MZ" + b"\0" * (pe_at - 2))
    struct.pack_into("<I", data, 0x3C, pe_at)
    data += b"PE\0\0" + coff + table + struct.pack("<I", 4 + len(strings)) + strings
    return bytes(data)


def main():
    failures = []
    debug = check.pe_debug_sections(pe([(".text", 100), (".debug_info", 4096), (".debug_line", 512)]))
    if debug != [(".debug_info", 4096), (".debug_line", 512)]:
        failures.append(f"a DLL with two debug sections read as {debug}")
    unresolved = check.pe_debug_sections(pe([(".text", 100), (".debug_info", 4096)], symbol_table=False))
    if unresolved != [("/4", 4096)]:
        failures.append(f"a DLL with a debug section and no symbol table read as {unresolved}")
    clean = check.pe_debug_sections(pe([(".text", 100), (".rdata", 50)]))
    if clean != []:
        failures.append(f"a stripped DLL read as carrying {clean}")
    for failure in failures:
        print(f"FAIL  {failure}")
    print("PASS" if not failures else f"{len(failures)} failure(s)")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
