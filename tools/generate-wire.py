"""Regenerate pinned schema bindings and the in-process compatibility adapter."""
import argparse
import hashlib
import pathlib
import re
import subprocess
import tempfile

ROOT = pathlib.Path(__file__).resolve().parents[1]
SOURCE = ROOT / "contracts/wire"
PROTOCOL = ROOT / "backend/WildCat.Protocol"
UNITY = PROTOCOL / "Schema/Generated"
SERVER = PROTOCOL / "ServerOnly/Generated"
CPP = ROOT / "unreal-sdk/Source/WildCat/Public/Generated"
VERSION = "v3.0.18"
VENDORED = {
    PROTOCOL / "Schema/Serialize/Serialize.cs": "5f1b342b35f5028580633e1f43e6c2d9431e912fa2251e93da960f67b24f64d2",
    PROTOCOL / "Schema/Serialize/Int128Pair.cs": "2860bd1eb59402b10b708738b799261a0ef0019a2f3a94723ab37dd98564dfb3",
    PROTOCOL / "Schema/Serialize/LICENSE": "8ab5e15bd075633a6ba162e42f84c197f3b732a7b547a2cdcdf5509c00ba6246",
    CPP / "serialize.h": "5d0c9c5e57542814d3b64a02fb431d648d6798d255c90ac5a86c9ace95e82945",
    CPP / "LICENSE.serialize.txt": "8ab5e15bd075633a6ba162e42f84c197f3b732a7b547a2cdcdf5509c00ba6246",
}
PRIMITIVES = {
    "bool": "Bool", "uint8": "Byte", "int16": "Int16", "int32": "Int32",
    "uint32": "UInt32", "int64": "Int64", "float32": "Single", "float64": "Double",
}
# These existing representations need semantic translation.
SPECIAL = {"GetLeaderboard", "GuidValue"}


def unity_bindings(source, magic, fingerprint):
    # Upstream places every collection inline. A friend's 64 possible public
    # values multiplied by 512 possible friends exceeds the CLR type size
    # limit. Keep the generated serializers and put their storage on the heap.
    template = """    [Serializable]
    public struct Buffer{n}<T>
    {{
        public const int Capacity = {n};
        private T[] items;

        public Span<T> AsSpan(int count = Capacity)
        {{
            if ((uint)count > Capacity)
                throw new ArgumentOutOfRangeException(nameof(count));
            if (count == 0)
                return Span<T>.Empty;
            if (items == null || items.Length < count)
                Array.Resize(ref items, count);
            return items.AsSpan(0, count);
        }}

        public T this[int index]
        {{
            get
            {{
                if ((uint)index >= Capacity)
                    throw new ArgumentOutOfRangeException(nameof(index));
                return items != null && index < items.Length ? items[index] : default;
            }}
            set {{ AsSpan(index + 1)[index] = value; }}
        }}
    }}

"""
    buffers = re.findall(r"public struct Buffer(\d+)<T>", source)
    start = source.index("    // Inline fixed-capacity buffers:")
    end = source.index("    // type ", start)
    if not buffers:
        raise ValueError("Missing fixed-capacity buffer definitions in the compiler output")
    source = (
        source[:start]
        + "    // Bounded buffers allocated as fields are used.\n"
        + "".join(template.format(n=n) for n in buffers)
        + source[end:]
    )
    source = re.sub(r"\.AsSpan\(\)\.Slice\(0, (value\.\w+Length)\)", r".AsSpan(\1)", source)
    source = re.sub(
        r"( +)Span<byte> bytes = value\.(\w+)\.AsSpan\(value\.\2Length\);",
        lambda m: (
            f"{m[1]}if (value.{m[2]}Length > stream.BitsRemaining / 8) return false;\n"
            + m[0]
        ),
        source,
    )
    source = re.sub(
        r"(\bvalue\.(\w+))\.AsSpan\(\)(;\n\s+for \(int i = 0; i < value\.\2Count)",
        r"\1.AsSpan(value.\2Count)\3",
        source,
    )
    source = source.replace(
        "// Unity C# (--lang unity, docs/UNITY.md): C# 9 over netstandard2.1, no `unsafe`\n"
        "// code, no reflection, no runtime code generation \u2014 IL2CPP and Burst safe.\n"
        "// Every type is an unmanaged [Serializable] struct; default(T) is the zero",
        "// Unity C# uses C# 9 and netstandard2.1 for IL2CPP. Buffers use managed arrays\n"
        "// allocated on demand. Struct copies share existing buffer arrays until a\n"
        "// copy grows or replaces its storage. default(T) is the zero",
    )
    source = re.sub(
        r"public const int (\w+Max(?:Bits|Bytes)) = (\d+);",
        lambda m: f"public const long {m[1]} = {m[2]}L;" if int(m[2]) > 2147483647 else m[0],
        source,
    )
    source = source.replace(
        "    public static partial class Schema\n    {",
        "    public static partial class Schema\n    {\n"
        f"        internal const uint FrameMagic = {magic};\n"
        f"        public const ulong FrameFingerprint = 0x{fingerprint}UL;",
    )
    return source.replace(
        "private static bool ReadFrameHeaderBody", "internal static bool ReadFrameHeaderBody"
    )


def cpp_bindings(types, wire):
    """Keep the emitted wire operations and replace nested inline storage."""
    types = types.replace("#include <stdint.h>", "#include <stdint.h>\n#include <vector>", 1)
    counts = {}
    blobs = {}

    def storage(match):
        name, fields = match.groups()

        def counted(field):
            element, member = field.groups()
            counts.setdefault(name, set()).add(member)
            return f"std::vector<{element}> {member}; // bounded by the wire count"

        def blob(field):
            element, member, maximum, terminator = field.groups()
            if int(maximum) <= 4096 or name in {"RelayPayload", "ModuleOperationRequest", "ModuleOperationResponse"}:
                return field[0]
            blobs.setdefault(name, {})[member] = bool(terminator)
            return f"std::vector<{element}> {member}; // up to {maximum} bytes"

        fields = re.sub(
            r"(\w+) (\w+)\[\d+\] = \{\}; // used count[^\n]*", counted, fields
        )
        fields = re.sub(
            r"(char|uint8_t) (\w+)\[(\d+)( \+ 1)?\] = \{\}; // (?:string|bytes)[^\n]*", blob, fields
        )
        return f"struct {name}\n{{\n{fields}\n}};"

    types = re.sub(r"struct (\w+)\n\{\n(.*?)\n\};", storage, types, flags=re.S)
    # Script arms now hold small normal objects, some with vector storage.
    # Keep the generated arm names and selectors with normal object lifetimes.
    types = re.sub(
        r"// union ScriptValue[^\n]*\n(?://[^\n]*\n)*",
        "// ScriptValue stores one active wire arm, selected by its tag.\n",
        types,
    )
    types = re.sub(
        r"    union\n    \{\n(.*?)\n    \};",
        lambda match: "\n".join("    " + field.strip() for field in match[1].splitlines()),
        types,
        flags=re.S,
    )

    def assign_arms(text):
        return re.sub(r"::new \( static_cast<void \*>\( &(.*?) \) \) (\w+)\{\};", r"\1 = \2{};", text)

    def body(match):
        signature, name, fields = match.groups()
        for member in sorted(counts.get(name, ())):
            count = f"value.{member}_count"
            value = f"value.{member}"
            pattern = rf"( +)read_int\( stream, {re.escape(count)}, 0, (\d+) \);\n"
            fields = re.sub(
                pattern + rf"\1for \( int32_t i = 0; i < {re.escape(count)}; i\+\+ \)\n\1\{{",
                lambda m: m[0].replace(
                    f"{m[1]}for", f"{m[1]}{value}.clear();\n{m[1]}for"
                ) + f"\n{m[1]}    {value}.emplace_back();",
                fields,
            )
            fields = re.sub(
                rf"( +)serialize_assert\( int32_t\( {re.escape(count)} \).*?<= int32_t\( (\d+) \) \);",
                lambda m: (
                    f"{m[1]}if ( {count} < 0 || {count} > {m[2]} || "
                    f"size_t( {count} ) > {value}.size() ) return false;"
                ),
                fields,
            )
            fields = re.sub(
                rf"( +)for \( int32_t i = 0; i < \d+; i\+\+ \)\n\1\{{\n"
                rf"(?:(?!\n\1\}}).)*\n\1\}}\n\1{re.escape(count)} = 0;",
                lambda m: f"{m[1]}{value}.clear();\n{m[1]}{count} = 0;"
                if f"{value}[i]" in m[0] else m[0],
                fields,
                flags=re.S,
            )
        for member, terminator in sorted(blobs.get(name, {}).items()):
            value = f"value.{member}"
            length = f"{value}_length"
            size = f"size_t( {length} )"
            fields = fields.replace(f"memset( {value}, 0, sizeof( {value} ) );", f"{value}.clear();")
            fields = fields.replace(f"reinterpret_cast<const uint8_t *>( {value} )",
                                    f"reinterpret_cast<const uint8_t *>( {value}.data() )")
            fields = re.sub(
                rf"( +)read_bytes\( stream, {re.escape(value)}, {re.escape(length)} \);",
                lambda m: (
                    f"{m[1]}if ( {length} > stream.GetBitsRemaining() / 8 ) return false;\n"
                    f"{m[1]}{value}.resize( {size}{' + 1' if terminator else ''} );\n"
                    f"{m[1]}read_bytes( stream, {value}.data(), {length} );"
                ),
                fields,
            )
            fields = re.sub(
                rf"( +)serialize_assert\( int32_t\( {re.escape(length)} \).*?<= int32_t\( (\d+) \) \);",
                lambda m: (
                    f"{m[1]}if ( {length} < 0 || {length} > {m[2]} || "
                    f"{size} > {value}.size() ) return false;"
                ),
                fields,
            )
            fields = fields.replace(f"write_bytes( stream, {value},", f"write_bytes( stream, {value}.data(),")
        return f"{signature}\n{{\n{fields}\n}}"

    wire = re.sub(
        r"((?:SCHEMA_READ_INLINE|SCHEMA_WRITE_INLINE) bool \w+\( [^\n]*?, (?:const )?(\w+) & value \))\n"
        r"\{\n(.*?)\n\}",
        body,
        wire,
        flags=re.S,
    )
    return assign_arms(types), assign_arms(wire)


def split_server_bindings(names, unity, cpp_types, cpp_wire):
    server_types = []
    server_methods = []
    for name in names:
        # Generated types and their serializers reside in separate sections of
        # the C# emitter's output. Preserve the types in the server assembly
        # without copying their public surfaces into SDKs.
        declarations = rf"(?ms)^    // type {name}\n.*?(?=^    // type )"
        methods = rf"(?ms)^        // {name}MaxBits .*?(?=^        // \w+MaxBits )"
        server_types.append(re.search(declarations, unity)[0])
        server_methods.append(re.search(methods, unity)[0])
        unity = re.sub(declarations, "", unity)
        unity = re.sub(methods, "", unity)
        cpp_types = re.sub(rf"(?ms)^// type {name}\n.*?(?=^// type )", "", cpp_types)
        cpp_wire = re.sub(
            rf"(?ms)^SCHEMA_\w+_INLINE bool (?:Write|Read){name}(?:Body)?\(.*?^\}}\n\n",
            "",
            cpp_wire,
        )
    server = (
        "// Generated by tools/generate-wire.py from WildCatWire.schema. DO NOT EDIT.\n"
        "using System;\nusing System.Diagnostics;\nusing Serialize;\n\n"
        "namespace Wildcat_v2\n{\n"
        + "".join(server_types)
        + "    public static partial class Schema\n    {\n"
        + "".join(server_methods)
        + "    }\n}\n"
    )
    return unity, cpp_types, cpp_wire, server


def wire_adapter(source):
    blocks = {}
    current = None
    scope = [0]
    for line in source.splitlines():
        code = line.split("//", 1)[0].strip()
        if code.startswith("type "):
            current = code.removeprefix("type ")
            blocks[current] = []
            continue
        if code == "{" and current is not None:
            scope.append(scope[-1] + 1)
        elif code == "}" and current is not None:
            scope.pop()
            if scope[-1] == 0:
                current = None
        elif code and current is not None:
            blocks[current].append((scope[-1], code))

    frames = re.findall(r"^// frame (\d+) (\w+) (\w+)( response)?$", source, re.M)
    reserved = re.findall(r"^// reserved (\d+) (\w+)$", source, re.M)
    relay_boundary, = re.findall(r"^// relay-boundary (\d+)$", source, re.M)
    ids = [(int(n), name) for n, name, _, _ in frames]
    ids.extend((int(n), name) for n, name in reserved)
    if len({name for _, name in ids}) != len(ids) or len({n for n, _ in ids}) != len(ids):
        raise ValueError("Duplicate frame names or IDs")
    if any(not 0 < n < int(relay_boundary) for n, _ in ids):
        raise ValueError("Frame ID outside the internal range")
    ids.append((int(relay_boundary), "HighestInternal"))
    ids.sort()
    script_body = re.search(r"(?ms)^union ScriptValue\n\{\n(.*?)^\}", source)[1]
    script_arms = [line.split()[1] for line in script_body.strip().splitlines()]

    def limit(body, field):
        field_signature, = [
            text for _, text in blocks[body] if text.split()[0] == field
        ]
        return re.search(r"\((\d+)\)$", field_signature)[1]

    cs_ids = [
        "// Generated by tools/generate-wire.py from WildCatWire.schema. DO NOT EDIT.",
        "namespace WildCat.Protocol", "{",
        "    /// <summary>Message IDs are permanent. IDs above HighestInternal belong to games.</summary>",
        "    public enum WildCatMsgType : short", "    {",
    ]
    cs_ids.extend(f"        {name} = {n}," for n, name in ids)
    cs_ids.extend(["    }", "}", ""])
    cpp_ids = [
        "// Generated by tools/generate-wire.py. DO NOT EDIT.",
        "#pragma once", "", "#include <stdint.h>", "",
        "namespace wildcat_v2", "{", "enum class MessageType : int16_t", "{",
    ]
    cpp_ids.extend(f"    {name} = {n}," for n, name in ids)
    cpp_ids.extend(["};", "}", ""])

    lines = [
        "// Generated by tools/generate-wire.py from WildCatWire.schema. DO NOT EDIT.",
        "namespace WildCat.Protocol", "{", "    internal sealed partial class SchemaPayload",
        "    {",
        f"        internal const int RelayPayloadLimit = {limit('RelayPayload', 'payload')};",
        f"        private const int ErrorTextLimit = {limit('ResponseHeader', 'error_message')};",
        f"        private const int LeaderboardNameLimit = {limit('GetLeaderboard', 'name')};",
        "",
        "        public void Transfer(WildCatMsgType messageType)", "        {",
        "            switch (messageType)", "            {",
    ]
    needed = {}
    for _, name, body, response in frames:
        lines.append(f"                case WildCatMsgType.{name}:")
        if response:
            lines.append(f"                    if (TransferResponse()) Transfer{body}();")
        else:
            lines.append(f"                    Transfer{body}();")
        lines.append("                    return;")
        needed[body] = None
    lines.extend([
        "                default:",
        "                    throw new WireFormatException($\"Unsupported v2 message type {(short)messageType}.\");",
        "            }", "        }",
    ])

    def emit(fields, indent, target):
        known_conditions = set()
        for idx, (depth, field) in enumerate(fields):
            prefix = " " * indent
            if field.startswith("if "):
                cond = field.removeprefix("if ")
                if cond.lstrip("!") not in known_conditions:
                    raise ValueError(f"Unknown condition {cond}")
                end = idx + 1
                while end < len(fields) and fields[end][0] > depth:
                    end += 1
                target.append(f"{prefix}if ({cond})")
                target.append(f"{prefix}{{")
                emit(fields[idx + 1:end], indent + 4, target)
                target.append(f"{prefix}}}")
            elif depth == fields[0][0]:
                name, field_type = field.split()
                bounded = re.fullmatch(r"(string|bytes)\((\d+)\)", field_type)
                counted = re.fullmatch(r"\[\.\.(\d+)\](\w+)", field_type)
                if bounded:
                    kind, limit = bounded.groups()
                    target.append(f"{prefix}Transfer{kind.capitalize()}({limit});")
                elif counted:
                    limit, element = counted.groups()
                    needed[element] = None
                    target.append(f"{prefix}int {name}Count = TransferCount({limit});")
                    target.append(f"{prefix}for (int i = 0; i < {name}Count; i++)")
                    target.append(f"{prefix}    Transfer{element}();")
                elif field_type == "bool" and any(
                    item == f"if {name}" or item == f"if !{name}" for _, item in fields
                ):
                    known_conditions.add(name)
                    target.append(f"{prefix}bool {name} = TransferBool();")
                elif field_type in PRIMITIVES:
                    target.append(f"{prefix}Transfer{PRIMITIVES[field_type]}();")
                elif field_type in blocks or field_type in SPECIAL or field_type == "ScriptValue":
                    needed[field_type] = None
                    target.append(f"{prefix}Transfer{field_type}();")
                else:
                    raise ValueError(f"Unsupported field {field}")

    generated = set(SPECIAL) | {"Empty"}
    while remaining := [body for body in needed if body not in generated]:
        for body in remaining:
            generated.add(body)
            lines.extend(["", f"        private void Transfer{body}()", "        {"])
            if body == "ScriptValue":
                lines.extend([
                    f"            int tag = TransferScriptTag({len(script_arms)});",
                    "            switch (tag)",
                    "            {",
                ])
                for tag, arm in enumerate(script_arms, 1):
                    needed[arm] = None
                    lines.append(f"                case {tag}: Transfer{arm}(); break;")
                lines.append("            }")
            else:
                emit(blocks[body], 12, lines)
            lines.append("        }")
    lines.extend(["    }", "}", ""])
    registry = f"relay-boundary {relay_boundary}\n" + "\n".join(
        f"{n} {name} {body}{response}" for n, name, body, response in sorted(frames, key=lambda f: int(f[0]))
    )
    return "\n".join(lines), "\n".join(cpp_ids), "\n".join(cs_ids), registry


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--schema", default="schema", help="path to the pinned schema executable")
    parser.add_argument("--check", action="store_true", help="compare without changing files")
    args = parser.parse_args()
    version = subprocess.check_output([args.schema, "version"], text=True)
    if version.split()[:2] != ["schema", VERSION]:
        parser.error(f"expected schema {VERSION}, got {version.strip()}")

    source = (SOURCE / "WildCatWire.schema").read_text()
    adapter, message_ids, legacy_ids, registry = wire_adapter(source)
    projection = subprocess.check_output([args.schema, "projection", SOURCE], text=True)
    fingerprint = hashlib.sha256((projection + registry).encode("utf-8")).hexdigest()[:16]
    # The schema compiler hashes its own wire layout, including constants. Hash
    # the projection with a zero placeholder so this field is not self-referential.
    marker = "const(0, 64) // generator-supplied wire fingerprint"
    if source.count(marker) != 1:
        parser.error("expected one wire fingerprint placeholder")
    stale = []
    with tempfile.TemporaryDirectory() as tmpdir:
        tmp = pathlib.Path(tmpdir)
        contract = tmp / "contract"
        contract.mkdir()
        (contract / "WildCatWire.schema").write_text(
            source.replace(marker, f"const(0x{fingerprint}, 64)"), encoding="utf-8", newline="\n"
        )
        for lang in ("unity", "cpp"):
            subprocess.run([args.schema, "generate", "--lang", lang, "--out", tmp / lang, contract], check=True)
        magic = re.search(r"const\((0x[0-9a-f]+), 32\)", source)[1]
        unity = unity_bindings((tmp / "unity/WildCatWire.cs").read_text(encoding="utf-8"), magic, fingerprint)
        cpp_types, cpp_wire = cpp_bindings(
            (tmp / "cpp/WildCatWire.h").read_text(encoding="utf-8"),
            (tmp / "cpp/WildCatWireWire.h").read_text(encoding="utf-8"),
        )
        representation = (
            "// Counted collections and selected large byte and text fields use std::vector.\n"
            "// Resize vector fields before writing and set the matching count or length.\n"
            "// Readers size those fields from the validated wire data.\n"
        )
        cpp_types = cpp_types.replace("#pragma once\n", representation + "\n#pragma once\n", 1)
        server_only = re.findall(r"^// server-only (\w+)$", source, re.M)
        unity, cpp_types, cpp_wire, server = split_server_bindings(server_only, unity, cpp_types, cpp_wire)
        files = {
            UNITY / "WildCatWire.cs": unity,
            UNITY / "SchemaPayload.g.cs": adapter,
            PROTOCOL / "Envelope/WildCatMsgType.cs": legacy_ids,
            SERVER / "ServerWire.cs": server,
            CPP / "WildCatMessageTypes.h": message_ids,
            CPP / "WildCatWire.h": cpp_types,
            CPP / "WildCatWireWire.h": cpp_wire,
        }
        for target, source in files.items():
            # Upstream generated comments contain typographic punctuation.
            source = source.translate(str.maketrans({"\u2014": "-", "\u00a7": "section ", "\u2019": "\u0027"}))
            source = source.replace(
                "edit the .schema source and run `schema generate`.",
                "edit the .schema source and run `python tools/generate-wire.py`.",
            )
            source = source.replace(
                "// sides at the same id speak identical bits; there is no other versioning.",
                "// sides use the frame fingerprint for WildCat endpoint compatibility.",
            )
            if args.check:
                if not target.is_file() or target.read_text(encoding="utf-8") != source:
                    stale.append(str(target.relative_to(ROOT)))
            else:
                target.parent.mkdir(parents=True, exist_ok=True)
                target.write_text(source, encoding="utf-8", newline="\n")
    if stale:
        parser.error("regenerate stale files: " + ", ".join(stale))
    if args.check:
        for directory in (UNITY, CPP, SERVER):
            extras = sorted(
                str(file.relative_to(ROOT)) for file in directory.rglob("*")
                if file.is_file() and file not in files and file not in VENDORED
            )
            if extras:
                parser.error("unexpected generated directory entries: " + ", ".join(extras))
        for file, expected in VENDORED.items():
            if not file.is_file() or hashlib.sha256(file.read_bytes().replace(b"\r\n", b"\n")).hexdigest() != expected:
                parser.error("pinned serializer differs: " + str(file.relative_to(ROOT)))


if __name__ == "__main__":
    main()
