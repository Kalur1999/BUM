"""Print compact, de-duplicated compiler errors/warnings from a dotnet build log. Exit 1 if the build failed."""
import re
import sys

seen = set()
failed = False
for line in open(sys.argv[1], encoding="utf-8", errors="replace"):
    if " error " in line or "warning CS" in line:
        if " error " in line:
            failed = True
        line = re.sub(r"^.*?[\\/]src[\\/]BetterUnturnedMaps[\\/]", "", line.strip())
        line = re.sub(r" \[[A-Z]:.*$", "", line)
        if line not in seen:
            seen.add(line)
            print(line)
    if "Build FAILED" in line:
        failed = True
sys.exit(1 if failed else 0)
