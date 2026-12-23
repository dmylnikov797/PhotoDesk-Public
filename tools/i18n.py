"""Interface translation helper. The Russian text is the key; English lives in src/PhotoDesk.Core/Strings.en.json.

  python tools/i18n.py scan <file or folder>...   Russian literals not yet passed through T()/F()
  python tools/i18n.py wrap <file>...             wraps them: "…" -> T("…"), $"…{x}…" -> F("…{0}…", x)
  python tools/i18n.py check                      keys used in the code (and x:Uid-free XAML) without English, and unused ones
  python tools/i18n.py missing                    the untranslated keys as a JSON skeleton, to fill in

Lines that must stay as they are (parsing Russian input, constants, case labels) are left alone and listed by `scan`;
mark one with the comment `// i18n: keep` to silence it.
"""
import io
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent / "src"
CATALOG = ROOT / "PhotoDesk.Core" / "Strings.en.json"
CYR = re.compile("[А-Яа-яЁё]")
SKIP_DIRS = {"bin", "obj"}


def files(args):
    for a in args:
        p = Path(a)
        if p.is_dir():
            for f in sorted(p.rglob("*.cs")):
                if not SKIP_DIRS & set(f.parts):
                    yield f
        else:
            yield p


def literals(line):
    """(start, end, text, interpolated) for each regular or interpolated string literal on a line."""
    i, n = 0, len(line)
    while i < n:
        c = line[i]
        if line.startswith("//", i):
            return
        if c == "'":
            j = i + 1
            while j < n and line[j] != "'":
                j += 2 if line[j] == "\\" else 1
            i = j + 1
            continue
        interp = line.startswith('$"', i)
        verbatim = line.startswith('@"', i) or line.startswith('$@"', i) or line.startswith('@$"', i)
        if c == '"' or interp or verbatim:
            start = i
            j = line.index('"', i) + 1
            if verbatim:
                while j < n:
                    if line[j] == '"' and j + 1 < n and line[j + 1] == '"':
                        j += 2
                    elif line[j] == '"':
                        break
                    else:
                        j += 1
                yield start, j + 1, line[start:j + 1], None
                i = j + 1
                continue
            depth = 0
            while j < n:
                ch = line[j]
                if ch == "\\":
                    j += 2
                    continue
                if interp and ch == "{":
                    if line.startswith("{{", j) and depth == 0:
                        j += 2
                        continue
                    depth += 1
                elif interp and ch == "}":
                    if line.startswith("}}", j) and depth == 0:
                        j += 2
                        continue
                    depth -= 1
                elif ch == '"' and depth == 0:
                    break
                elif ch == '"' and depth > 0:
                    # a string inside a hole
                    k = j + 1
                    while k < n and line[k] != '"':
                        k += 2 if line[k] == "\\" else 1
                    j = k
                j += 1
            yield start, j + 1, line[start:j + 1], interp
            i = j + 1
            continue
        i += 1


WRAPPED_BEFORE = re.compile(r"(\bT|\bF|\bPick|nameof)\(\s*$")
KEEP = re.compile(r"i18n:\s*keep|^\s*case\s|\bconst\s|^\s*\[|^\s*///|^\s*//")


def candidates(path):
    out = []
    for no, line in enumerate(path.read_text(encoding="utf-8").splitlines(), 1):
        if KEEP.search(line):
            continue
        for s, e, text, interp in literals(line):
            if not CYR.search(text) or interp is None:
                continue
            if WRAPPED_BEFORE.search(line[:s]):
                continue
            if re.search(r"\bis\s*$|\bor\s*$|\band\s*$|=>\s*$", line[:s]) and re.search(r"\bswitch\b|\bis\b", line):
                # pattern constants can't be calls
                continue
            out.append((no, s, e, text, interp))
    return out


def split_holes(body):
    """Interpolated body -> (format, [expressions]) or None when a hole is too complex to move safely."""
    fmt, args, i, n = [], [], 0, len(body)
    while i < n:
        if body.startswith("{{", i) or body.startswith("}}", i):
            fmt.append(body[i:i + 2]); i += 2; continue
        if body[i] == "{":
            depth, j, quote = 1, i + 1, False
            while j < n and depth:
                ch = body[j]
                if ch == '"':
                    return None
                if ch in "({[":
                    depth += 1
                elif ch in ")}]":
                    depth -= 1
                j += 1
            hole = body[i + 1:j - 1]
            # format/alignment at nesting depth 0
            d, cut = 0, len(hole)
            for k, ch in enumerate(hole):
                if ch in "([":
                    d += 1
                elif ch in ")]":
                    d -= 1
                elif ch in ":," and d == 0 and "?" not in hole[:k]:
                    cut = k
                    break
            expr, spec = hole[:cut].strip(), hole[cut:]
            fmt.append("{%d%s}" % (len(args), spec))
            args.append(expr)
            i = j
            continue
        fmt.append(body[i]); i += 1
    return "".join(fmt), args


def wrap(path):
    lines = io.open(path, encoding="utf-8", newline="").read().split("\n")
    changed, manual = 0, []
    for no, s, e, text, interp in reversed(candidates(path)):
        line = lines[no - 1]
        if not interp:
            new = f"T({text})"
        else:
            parts = split_holes(text[2:-1])
            if parts is None:
                manual.append((no, text)); continue
            fmt, args = parts
            new = f'F("{fmt}", {", ".join(args)})' if args else f'T("{fmt}")'
        lines[no - 1] = line[:s] + new + line[e:]
        changed += 1
    text = "\n".join(lines)
    if changed and "using static PhotoDesk.Core.Lang;" not in text:
        usings = list(re.finditer(r"^using [^\n]*;\r?$", text, re.M))
        at = usings[-1].end() if usings else 0
        text = text[:at] + ("\nusing static PhotoDesk.Core.Lang;" if usings else "using static PhotoDesk.Core.Lang;\n") + text[at:]
    io.open(path, "w", encoding="utf-8", newline="").write(text)
    return changed, manual


def unescape(s):
    return json.loads('"' + s.replace('\\"', '\u0001').replace('"', '\\"').replace('\u0001', '\\"') + '"')


KEY = re.compile(r'\b(?:T|F)\(\s*"((?:[^"\\]|\\.)*)"')


def used_keys():
    keys = {}
    for f in files([ROOT]):
        for no, line in enumerate(f.read_text(encoding="utf-8").splitlines(), 1):
            if line.lstrip().startswith(("//", "*")):
                continue
            for m in KEY.finditer(line):
                if CYR.search(m.group(1)):
                    keys.setdefault(unescape(m.group(1)), f"{f.relative_to(ROOT)}:{no}")
    return keys


def load():
    return json.loads(CATALOG.read_text(encoding="utf-8")) if CATALOG.exists() else {}


def main():
    cmd, args = sys.argv[1], sys.argv[2:]
    if cmd == "scan":
        total = 0
        for f in files(args):
            for no, s, e, text, interp in candidates(f):
                print(f"{f}:{no}: {text}")
                total += 1
        print("total", total)
    elif cmd == "wrap":
        for f in files(args):
            changed, manual = wrap(f)
            print(f"{f}: wrapped {changed}")
            for no, text in manual:
                print(f"  manual {no}: {text}")
    elif cmd == "check":
        keys, cat = used_keys(), load()
        missing = [k for k in keys if k not in cat]
        unused = [k for k in cat if k not in keys]
        def placeholders(text):
            return sorted(re.findall(r"\{\d+[^}]*\}", text))
        bad = [k for k, v in cat.items() if k in keys and placeholders(k) != placeholders(v)]
        untranslated = [k for k in keys if k in cat and (not cat[k].strip() or CYR.search(cat[k]))]
        for k in untranslated:
            print("  untranslated:", k)
        app = ROOT / "PhotoDesk.App"
        resources = (app / "InterfaceStrings.cs").read_text(encoding="utf-8")
        for path in app.rglob("*.xaml"):
            if not path.is_file() or SKIP_DIRS & set(path.parts):
                continue
            xml = path.read_text(encoding="utf-8").replace('Content="Русский"', '')
            if CYR.search(xml):
                untranslated.append(str(path))
                print("  untranslated XAML:", path)
            for key in re.findall(r"\{StaticResource (UiText\d+)\}", xml):
                if f'resources["{key}"]' not in resources:
                    missing.append(key)
                    keys[key] = path
        print(f"keys {len(keys)}, translated {len(keys) - len(missing)}, missing {len(missing)}, unused {len(unused)}, placeholder mismatch {len(bad)}")
        for k in missing[:40]:
            print("  missing:", keys[k], k)
        for k in bad:
            print("  placeholders:", k, "->", cat[k])
        sys.exit(1 if missing or bad or untranslated else 0)
    elif cmd == "missing":
        keys, cat = used_keys(), load()
        print(json.dumps({k: "" for k in keys if k not in cat}, ensure_ascii=False, indent=1))


if __name__ == "__main__":
    main()
