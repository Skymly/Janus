import os
import sys

pid_path = sys.argv[1]
with open(pid_path, "w", encoding="utf-8") as handle:
    handle.write(str(os.getpid()))
sys.stdout.flush()
sys.stdin.read()
