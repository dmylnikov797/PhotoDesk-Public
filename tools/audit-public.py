"""Offline publication checks. Only report file names and rule names."""
from pathlib import Path
import re
import subprocess
import sys

root = Path(__file__).resolve().parents[1]
files = subprocess.check_output(
    ["git", "ls-files", "-co", "--exclude-standard", "-z"], cwd=root
).decode().split("\0")[:-1]
rules = {
    "home path": r"(?:[a-z]:[\\/]+(?:users|home)[\\/]|/(?:home|Users)/)[\w.-]+",
    "key": r"-----BEGIN (?:[A-Z ]+ )?PRIVATE KEY-----|\b(?:gh[pousr]_|github_pat_|AKIA|AIza|sk-)[\w-]{16,}",
    "credential": r"""(?:password|passwd|secret|api[_-]?key|access[_-]?token|connectionstring)["']?\s*[:=]\s*["'][^"'\r\n]{5,}["']|bearer\s+[\w.=-]{15,}""",
    "IP address": r"(?<![\w.])(?:\d{1,3}\.){3}\d{1,3}(?![\w.])",
    "email": r"[\w.+-]+@[\w.-]+\.[a-z]{2,}",
    "URL": r"https?://[\w.:-]+",
}
hosts = set("""server.example photos.example.com schemas.android.com schemas.microsoft.com www.w3.org bugs.chromium.org
bugzilla.mozilla.org evanw.github.io github.com leafletjs.com mobile.invalid
openfontlicense.org thumbs.invalid tile.openstreetmap.org fsf.org www.gnu.org
www.apache.org www.naturalearthdata.com localhost 127.0.0.1""".split())
failed = 0
for name in files:
    path = root / name
    if path.is_symlink() or not path.resolve().is_relative_to(root) or not path.is_file():
        sys.exit("Unexpected file: " + name)
    if path.suffix.lower() in {".png", ".ico", ".ttf"}:
        continue
    data = path.read_text(encoding="utf-8-sig")
    for label, pattern in rules.items():
        for match in re.finditer(pattern, data, re.I):
            value = match.group()
            if label == "URL":
                host = value.split("//")[1].split(":")[0]
                if host in hosts or (name.startswith("tests/") and host in
                                     {"photos.example","photos.example.com","server.example","server.local","user"}):
                    continue
            if label == "IP address" and (value == "127.0.0.1" or "version" in data[max(0,match.start()-35):match.start()].lower()):
                continue
            if label == "email" and (value.endswith("@example.invalid") or (name.startswith("tests/") and value == "user" + "@photos.example")):
                continue
            print(name, data.count("\n", 0, match.start())+1, label)
            failed += 1
            break
print(len(files), "files reviewed,", failed, "findings")
sys.exit(bool(failed))
