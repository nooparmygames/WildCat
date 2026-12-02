"""Compile the C++ and C# wire vectors and compare both to the checked-in bytes."""

import argparse
import difflib
import hashlib
import os
from pathlib import Path
import subprocess
import tempfile


def run(*args):
    result = subprocess.run(args, text=True, stdout=subprocess.PIPE)
    if result.returncode:
        print(result.stdout, end="")
        result.check_returncode()
    return result.stdout


def check(label, actual, expected):
    # Keep the entire frame for short vectors and a digest for the maximum-size
    # collection vector, which would otherwise add tens of thousands of hex digits.
    lines = []
    for line in actual.splitlines():
        name, hex_bytes = line.split()
        if name == "inventory-max":
            frame = bytes.fromhex(hex_bytes)
            hex_bytes = f"sha256:{hashlib.sha256(frame).hexdigest()}"
        lines.append(f"{name} {hex_bytes}\n")
    actual = "".join(lines)
    if actual == expected:
        return True
    diff = difflib.unified_diff(
        expected.splitlines(), actual.splitlines(), "expected", label, lineterm=""
    )
    print("\n".join(diff))
    return False


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--cxx", default=os.environ.get("CXX", "c++"), help="C++17 compiler command"
    )
    args = parser.parse_args()
    directory = Path(__file__).resolve().parent
    root = directory.parent.parent

    with tempfile.TemporaryDirectory(prefix="wildcat-interop-") as scratch:
        executable = Path(scratch) / ("vectors.exe" if os.name == "nt" else "vectors")
        generated = root / "unreal-sdk/Source/WildCat/Public/Generated"
        crafting = root / "samples/Crafting/Generated/Unreal"
        run(
            args.cxx, "-std=c++17", "-O2", "-DNDEBUG", f"-I{generated}", f"-I{crafting}",
            str(directory / "Vectors.cpp"), "-o", str(executable),
        )
        cpp = run(str(executable))
    project = directory / "WildCat.Interop.csproj"
    run("dotnet", "build", str(project), "-c", "Release", "--nologo")
    csharp = run("dotnet", str(directory / "bin/Release/net10.0/WildCat.Interop.dll"))
    expected = (directory / "golden.txt").read_text(encoding="ascii")
    cpp_ok = check("C++", cpp, expected)
    csharp_ok = check("C#", csharp, expected)
    if not (cpp_ok and csharp_ok):
        return 1
    print(f"C++ and C# verified {len(expected.splitlines())} wire vectors.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
