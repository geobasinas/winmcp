"""Ad-hoc MCP stdio client for debugging: mcpcall.py <exe> '<tool>' '<json args>' [...]"""
import json, subprocess, sys, time
exe, calls = sys.argv[1], sys.argv[2:]
p = subprocess.Popen([exe, "--no-highlight"], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, encoding="utf-8")
def rpc(i, method, params):
    p.stdin.write(json.dumps({"jsonrpc": "2.0", "id": i, "method": method, "params": params}) + "\n"); p.stdin.flush()
    while True:
        m = json.loads(p.stdout.readline())
        if m.get("id") == i: return m
rpc(0, "initialize", {"protocolVersion": "2025-06-18", "capabilities": {}, "clientInfo": {"name": "mcpcall", "version": "1"}})
p.stdin.write(json.dumps({"jsonrpc": "2.0", "method": "notifications/initialized"}) + "\n"); p.stdin.flush()
for n in range(0, len(calls), 2):
    t0 = time.time()
    r = rpc(n + 1, "tools/call", {"name": calls[n], "arguments": json.loads(calls[n + 1])})
    res = r.get("result", r)
    print(f"--- {calls[n]} ({(time.time()-t0)*1000:.0f} ms) error={res.get('isError')}")
    for c in res.get("content", []): print(c.get("text", f"<{c.get('type')} {c.get('mimeType')}>"))
p.stdin.close(); p.wait(5)
