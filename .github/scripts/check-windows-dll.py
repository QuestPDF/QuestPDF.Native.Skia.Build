"""Fail when a Windows DLL misses a required security feature or imports an unexpected DLL.

Reads the PE file directly (Python standard library only), so the check does not depend on
the toolchain that built the DLL. Exits with status 1 and lists every problem found.

Always checked: machine type, ASLR (and high-entropy ASLR on 64-bit), DEP, Control Flow Guard
(the GUARD_CF flag and a non-empty guard function table), the imported DLLs, no debug information
in the DLL (no .debug* sections, no COFF symbol table) and no build path in the PDB reference.

usage: check-windows-dll.py DLL --machine x64|x86|arm64 --allowed-imports a.dll,b-*.dll
                            [--require-exports FILE.cs...] [--safeseh] [--cetcompat]
"""
import argparse
import fnmatch
import re
import struct
import sys

MACHINES = {"x86": 0x14C, "x64": 0x8664, "arm64": 0xAA64}

DLLCHAR_HIGH_ENTROPY_VA = 0x0020
DLLCHAR_DYNAMIC_BASE = 0x0040
DLLCHAR_NX_COMPAT = 0x0100
DLLCHAR_NO_SEH = 0x0400
DLLCHAR_GUARD_CF = 0x4000

GUARD_CF_INSTRUMENTED = 0x00000100
GUARD_CF_FUNCTION_TABLE_PRESENT = 0x00000400

DEBUG_TYPE_CODEVIEW = 2
DEBUG_TYPE_EX_DLLCHARACTERISTICS = 20
EX_DLLCHAR_CET_COMPAT = 0x01

DIR_EXPORT, DIR_IMPORT, DIR_DEBUG, DIR_LOAD_CONFIG = 0, 1, 6, 10


class PE:
    def __init__(self, path):
        with open(path, "rb") as f:
            self.data = f.read()
        if self.data[:2] != b"MZ":
            raise ValueError("not a PE file (no MZ header)")
        pe_offset = self.u32(0x3C)
        if self.data[pe_offset:pe_offset + 4] != b"PE\0\0":
            raise ValueError("not a PE file (no PE signature)")
        coff = pe_offset + 4
        self.machine = self.u16(coff)
        section_count = self.u16(coff + 2)
        self.symbol_table = self.u32(coff + 8)
        optional_size = self.u16(coff + 16)
        opt = coff + 20
        magic = self.u16(opt)
        if magic == 0x20B:
            self.is64 = True
            self.dll_characteristics = self.u16(opt + 70)
            dir_offset = opt + 112
        elif magic == 0x10B:
            self.is64 = False
            self.dll_characteristics = self.u16(opt + 70)
            dir_offset = opt + 96
        else:
            raise ValueError(f"unknown optional header magic {magic:#x}")
        dir_count = self.u32(dir_offset - 4)
        self.dirs = [(self.u32(dir_offset + 8 * i), self.u32(dir_offset + 8 * i + 4)) for i in range(dir_count)]
        self.sections = []
        self.section_names = []
        sec = opt + optional_size
        for i in range(section_count):
            s = sec + 40 * i
            vsize, va, raw_size, raw_ptr = struct.unpack_from("<IIII", self.data, s + 8)
            self.sections.append((va, max(vsize, raw_size), raw_ptr))
            self.section_names.append(self.data[s:s + 8].rstrip(b"\0").decode("ascii", "replace"))

    def u16(self, offset):
        return struct.unpack_from("<H", self.data, offset)[0]

    def u32(self, offset):
        return struct.unpack_from("<I", self.data, offset)[0]

    def u64(self, offset):
        return struct.unpack_from("<Q", self.data, offset)[0]

    def ptr(self, offset):
        return self.u64(offset) if self.is64 else self.u32(offset)

    def rva_to_offset(self, rva):
        for va, size, raw_ptr in self.sections:
            if va <= rva < va + size:
                return raw_ptr + (rva - va)
        raise ValueError(f"RVA {rva:#x} is outside all sections")

    def cstring(self, rva):
        offset = self.rva_to_offset(rva)
        end = self.data.index(b"\0", offset)
        return self.data[offset:end].decode("ascii")

    def directory(self, index):
        return self.dirs[index] if index < len(self.dirs) else (0, 0)

    def imports(self):
        rva, size = self.directory(DIR_IMPORT)
        names = []
        if rva == 0:
            return names
        offset = self.rva_to_offset(rva)
        while True:
            name_rva = self.u32(offset + 12)
            if name_rva == 0:
                break
            names.append(self.cstring(name_rva).lower())
            offset += 20
        return names

    def exports(self):
        rva, size = self.directory(DIR_EXPORT)
        if rva == 0:
            return []
        offset = self.rva_to_offset(rva)
        count = self.u32(offset + 24)
        names_offset = self.rva_to_offset(self.u32(offset + 32))
        return [self.cstring(self.u32(names_offset + 4 * i)) for i in range(count)]

    def load_config(self):
        """Returns the load config fields that matter here, or None if the DLL has none."""
        rva, size = self.directory(DIR_LOAD_CONFIG)
        if rva == 0:
            return None
        offset = self.rva_to_offset(rva)
        struct_size = self.u32(offset)
        p = 8 if self.is64 else 4
        # field offsets of IMAGE_LOAD_CONFIG_DIRECTORY32 / IMAGE_LOAD_CONFIG_DIRECTORY64
        if self.is64:
            fields = {"SecurityCookie": 88, "SEHandlerTable": 96, "SEHandlerCount": 104,
                      "GuardCFCheckFunctionPointer": 112, "GuardCFFunctionTable": 128,
                      "GuardCFFunctionCount": 136, "GuardFlags": 144}
        else:
            fields = {"SecurityCookie": 60, "SEHandlerTable": 64, "SEHandlerCount": 68,
                      "GuardCFCheckFunctionPointer": 72, "GuardCFFunctionTable": 80,
                      "GuardCFFunctionCount": 84, "GuardFlags": 88}
        result = {}
        for name, field_offset in fields.items():
            width = 4 if name == "GuardFlags" else p
            if field_offset + width > struct_size:
                result[name] = 0  # the field is not present in this (older, shorter) layout
            elif width == 4:
                result[name] = self.u32(offset + field_offset)
            else:
                result[name] = self.ptr(offset + field_offset)
        return result

    def debug_entries(self):
        """Yields (type, size, file pointer) for each debug directory entry."""
        rva, size = self.directory(DIR_DEBUG)
        if rva == 0:
            return
        offset = self.rva_to_offset(rva)
        for i in range(size // 28):
            entry = offset + 28 * i
            yield self.u32(entry + 12), self.u32(entry + 16), self.u32(entry + 24)

    def ex_dll_characteristics(self):
        for debug_type, data_size, data_pointer in self.debug_entries():
            if debug_type == DEBUG_TYPE_EX_DLLCHARACTERISTICS and data_size >= 4:
                return self.u32(data_pointer)
        return 0

    def pdb_path(self):
        """The PDB file name stored in the CodeView (RSDS) debug record, or None."""
        for debug_type, data_size, data_pointer in self.debug_entries():
            if debug_type == DEBUG_TYPE_CODEVIEW and self.data[data_pointer:data_pointer + 4] == b"RSDS":
                start = data_pointer + 24
                return self.data[start:self.data.index(b"\0", start)].decode("utf-8", "replace")
        return None


def managed_imports(cs_files):
    """Names of the native functions that the managed code imports with [DllImport]."""
    names = set()
    for cs_file in cs_files:
        with open(cs_file, encoding="utf-8") as f:
            source = f.read()
        names.update(re.findall(r"static\s+extern\s+(?:unsafe\s+)?[\w\[\]*]+\s+(\w+)\s*\(", source))
    return sorted(names)


def check(args):
    pe = PE(args.dll)
    problems = []
    lines = []

    machine = next((k for k, v in MACHINES.items() if v == pe.machine), hex(pe.machine))
    lines.append(f"machine: {machine}")
    if pe.machine != MACHINES[args.machine]:
        problems.append(f"machine is {machine}, expected {args.machine}")

    dc = pe.dll_characteristics
    lines.append(f"DllCharacteristics: {dc:#06x}")
    if not dc & DLLCHAR_DYNAMIC_BASE:
        problems.append("ASLR is off (DYNAMIC_BASE not set)")
    if pe.is64 and not dc & DLLCHAR_HIGH_ENTROPY_VA:
        problems.append("high-entropy ASLR is off (HIGH_ENTROPY_VA not set)")
    if not dc & DLLCHAR_NX_COMPAT:
        problems.append("DEP is off (NX_COMPAT not set)")
    if not dc & DLLCHAR_GUARD_CF:
        problems.append("Control Flow Guard is off (GUARD_CF not set)")

    lc = pe.load_config()
    if lc is None:
        problems.append("no load config directory (required for Control Flow Guard)")
    else:
        lines.append("load config: " + ", ".join(
            f"{k}={v:#x}" if k != "GuardCFFunctionCount" and k != "SEHandlerCount" else f"{k}={v}"
            for k, v in lc.items()))
        if not lc["GuardFlags"] & GUARD_CF_INSTRUMENTED:
            problems.append("load config: CF_INSTRUMENTED flag not set")
        if not lc["GuardFlags"] & GUARD_CF_FUNCTION_TABLE_PRESENT:
            problems.append("load config: CF_FUNCTION_TABLE_PRESENT flag not set")
        if lc["GuardCFFunctionCount"] == 0 or lc["GuardCFFunctionTable"] == 0:
            problems.append("load config: the guard CF function table is empty")
        if lc["GuardCFCheckFunctionPointer"] == 0:
            problems.append("load config: no guard CF check function pointer")
        if args.safeseh and not dc & DLLCHAR_NO_SEH:
            if lc["SEHandlerTable"] == 0 or lc["SEHandlerCount"] == 0:
                problems.append("SafeSEH: no safe exception handler table and NO_SEH not set")
    if args.safeseh and lc is None and not dc & DLLCHAR_NO_SEH:
        problems.append("SafeSEH: no load config and NO_SEH not set")

    if not pe.is64:
        lines.append("SEH: " + ("NO_SEH (the DLL has no SEH handlers)" if dc & DLLCHAR_NO_SEH else
                                f"SafeSEH table with {lc['SEHandlerCount'] if lc else 0} handlers"))

    lines.append("sections: " + " ".join(pe.section_names))
    debug_sections = [name for name in pe.section_names if name.startswith((".debug", "/"))]
    if debug_sections:
        problems.append(f"debug information is shipped in the DLL: sections {' '.join(debug_sections)}")
    if pe.symbol_table:
        problems.append("the DLL has a COFF symbol table (not stripped)")
    pdb = pe.pdb_path()
    lines.append(f"PDB reference: {pdb or 'none'}")
    if pdb and ("/" in pdb or "\\" in pdb):
        problems.append(f"the PDB reference contains a build path: {pdb}")

    ex = pe.ex_dll_characteristics()
    lines.append(f"CET compatible: {'yes' if ex & EX_DLLCHAR_CET_COMPAT else 'no'}")
    if args.cetcompat and not ex & EX_DLLCHAR_CET_COMPAT:
        problems.append("not marked CET compatible (/CETCOMPAT)")

    imports = pe.imports()
    allowed = {name.strip().lower() for name in args.allowed_imports.split(",") if name.strip()}
    lines.append("imports: " + ", ".join(imports))
    for name in imports:
        if not any(fnmatch.fnmatchcase(name, pattern) for pattern in allowed):
            problems.append(f"unexpected imported DLL: {name}")

    if args.require_exports:
        exports = set(pe.exports())
        required = managed_imports(args.require_exports)
        lines.append(f"exports: {len(exports)} names; {len(required)} required by the managed code")
        if not required:
            problems.append(f"no [DllImport] functions found in {', '.join(args.require_exports)}")
        for name in required:
            if name not in exports:
                problems.append(f"missing undecorated export: {name}")

    print(f"== {args.dll}")
    for line in lines:
        print("   " + line)
    for problem in problems:
        print(f"   FAIL: {problem}")
    print("   result: " + ("FAILED" if problems else "OK"))
    return not problems


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("dll")
    parser.add_argument("--machine", required=True, choices=sorted(MACHINES))
    parser.add_argument("--allowed-imports", required=True,
                        help="comma-separated DLL names that the DLL may import; * and ? are wildcards")
    parser.add_argument("--require-exports", nargs="+", help="C# files whose [DllImport] functions must be exported")
    parser.add_argument("--safeseh", action="store_true", help="x86: require a SafeSEH table, or NO_SEH")
    parser.add_argument("--cetcompat", action="store_true", help="require the CET compatible flag")
    args = parser.parse_args()
    try:
        ok = check(args)
    except (OSError, ValueError, struct.error) as error:
        print(f"== {args.dll}\n   FAIL: cannot read the file: {error}")
        ok = False
    sys.exit(0 if ok else 1)


if __name__ == "__main__":
    main()
