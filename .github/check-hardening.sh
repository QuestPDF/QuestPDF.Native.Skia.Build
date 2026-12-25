# Fails when the built library lacks a security protection that can be seen in the binary.
# The library can pass even if only Skia or only the wrapper was compiled with the protections,
# so the stack protector (and control flow guard on Windows) is also looked for in the objects of each.
# Limits: _FORTIFY_SOURCE is not checked. The Windows stack protector (/GS) is checked only in the objects,
# not in the DLL: the static C runtime has a security cookie even without /GS. The macOS and Alpine
# compilers harden by default, so there the checks only catch a protection that was switched off.
# usage: check-hardening.sh <platform> <library>, from the folder that holds the skia and native builds
set -eo pipefail
has() { grep -qa "$1" info.txt || { echo "MISSING: $1"; exit 1; }; }
# part <name> <folder> <files> <marker>...: each marker must be in at least one of the files
part() {
  local name="$1 ($3 in $2)" folder=$2 files=$3 marker; shift 3
  [ -n "$(find "$folder" -type f -name "$files")" ] || { echo "NO FILES: $name"; exit 1; }
  for marker; do
    [ -n "$(find "$folder" -type f -name "$files" -exec grep -la "$marker" {} +)" ] || { echo "MISSING: $marker in $name"; exit 1; }
  done
}
case "$1" in
  linux-*) readelf -W --dynamic --program-headers --dyn-syms "$2" > info.txt
           has GNU_RELRO; has BIND_NOW; has __stack_chk_fail
           has 'GNU_STACK.* RW '                        # non-executable stack (otherwise RWE)
           part Skia skia/out/release '*.a' __stack_chk_fail
           part wrapper native/build '*.o' __stack_chk_fail ;;
  win-x64|win-x86|win-arm64)
           llvm-readobj --file-headers --coff-load-config --coff-debug-directory "$2" > info.txt
           has NX_COMPAT; has DYNAMIC_BASE
           has GUARD_CF; has CF_FUNCTION_TABLE_PRESENT  # control flow guard: header flag and its table
           part Skia skia/out/release '*.lib' __security_check_cookie '__guard_[a-z]*_icall_fptr'
           part wrapper native/build '*.obj' __security_check_cookie '__guard_[a-z]*_icall_fptr'
           if [ "$1" != win-x86 ]; then has HIGH_ENTROPY_VA; fi  # 64-bit ASLR
           if [ "$1" = win-x64 ]; then has CET_COMPAT; fi
           if [ "$1" = win-x86 ]; then has 'SEHandlerCount: [1-9]'; fi ;;  # SafeSEH table
  osx-*)   nm -u "$2" > info.txt
           has ___stack_chk_fail
           part Skia skia/out/release '*.a' __stack_chk_fail
           part wrapper native/build '*.o' __stack_chk_fail ;;
  *)       echo "Unknown platform: $1"; exit 1 ;;
esac
echo "$1 is hardened"
