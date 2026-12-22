#!/usr/bin/env python3
"""Ten fixed requests for an AI client, and how many it gets right the first time (8 are needed).

The program hands out the starting effects and judges what comes back; the AI is yours: give the command that runs your client once with
one message. No key and no paid service is part of this script. Every run of your client costs what your client costs.

    python tests/ai-eval.py --vfx path/to/vfx.exe --client 'claude -p {prompt} --mcp-config {mcp} --strict-mcp-config --allowedTools mcp__vfx'

{prompt} is the message, {mcp} the path of an MCP configuration with the editor's server in it, {folder} the folder of the request.
Without the game, starting effects are made from the editor's own files (add --stand-in). Results: report.md and report.json in the folder.
"""
import argparse
import concurrent.futures
import json
import pathlib
import shlex
import subprocess
import sys
import tempfile
import time


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--vfx", required=True, help="vfx.exe")
    parser.add_argument("--client", required=True, help="command that runs the AI client once, with {prompt} and {mcp}")
    parser.add_argument("--folder", help="empty folder for the results (default: a new one in the temporary folder)")
    parser.add_argument("--jobs", type=int, default=2, help="requests at the same time")
    parser.add_argument("--timeout", type=int, default=900, help="seconds for one request")
    parser.add_argument("--only", help="ids of requests, separated by commas; the rest counts as not done")
    parser.add_argument("--stand-in", action="store_true", help="for the server too: build on the editor's own files where there is no game")
    args = parser.parse_args()

    folder = pathlib.Path(args.folder or tempfile.mkdtemp(prefix="vfx-ai-eval-")).resolve()
    vfx = str(pathlib.Path(args.vfx).resolve())
    subprocess.run([vfx, "ai-eval", "start", str(folder)], check=True)
    mcp = folder / "mcp.json"
    mcp.write_text(json.dumps({"mcpServers": {"vfx": {"command": vfx, "args": ["mcp", "--headless"] + (["--stand-in"] if args.stand_in else [])}}}, indent=2), "utf-8")
    requests = json.loads((folder / "requests.json").read_text("utf-8"))["requests"]
    chosen = set(args.only.split(",")) if args.only else {r["id"] for r in requests}

    def run(request):
        own = folder / request["id"]
        fill = {"prompt": (own / "prompt.txt").read_text("utf-8"), "mcp": str(mcp), "folder": str(own)}
        # Taken apart before it is filled in, so that nothing in the message is read as part of the command
        command = [part.format(**fill) if "{" in part else part for part in shlex.split(args.client, posix=True)]
        began = time.time()
        try:
            done = subprocess.run(command, cwd=own, stdin=subprocess.DEVNULL, capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=args.timeout)
            said, code = done.stdout + ("\n--- stderr ---\n" + done.stderr if done.stderr.strip() else ""), done.returncode
        except subprocess.TimeoutExpired:
            said, code = "timed out", -1
        (own / "answer.txt").write_text(said, "utf-8")
        print(f"{request['id']}: {time.time() - began:.0f} s" + (f", exit code {code}" if code else ""), flush=True)

    with concurrent.futures.ThreadPoolExecutor(max(1, args.jobs)) as pool:
        list(pool.map(run, [r for r in requests if r["id"] in chosen]))
    code = subprocess.run([vfx, "ai-eval", "score", str(folder)]).returncode
    print(folder / "report.md")
    return code


if __name__ == "__main__":
    sys.exit(main())
