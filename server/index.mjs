import http from "node:http";
import fs from "node:fs";
import path from "node:path";
import readline from "node:readline";
import { spawn } from "node:child_process";
import { fileURLToPath } from "node:url";
const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const dist = path.join(root, "dist");
const port = 4741;
const dev = process.argv.includes("--dev");
const types = {
  ".html": "text/html; charset=utf-8",
  ".js": "text/javascript; charset=utf-8",
  ".css": "text/css; charset=utf-8",
  ".svg": "image/svg+xml",
  ".json": "application/json"
};

const host = startHost();

function startHost() {
  const child = spawn("powershell.exe", [
    "-NoProfile",
    "-STA",
    "-ExecutionPolicy", "Bypass",
    "-File", path.join(root, "server", "host.ps1")
  ], { stdio: ["pipe", "pipe", "pipe"], windowsHide: true });
  const pending = new Map();
  let seq = 0;
  const lines = readline.createInterface({ input: child.stdout });
  lines.on("line", (line) => {
    let message;
    try { message = JSON.parse(line); } catch { return; }
    const resolve = pending.get(message.id);
    if (!resolve) return;
    pending.delete(message.id);
    resolve(message);
  });
  child.stderr.on("data", (chunk) => {
    const text = chunk.toString().trim();
    if (text) console.error(text);
  });
  child.on("exit", () => {
    for (const resolve of pending.values()) resolve({ ok: false, error: "host-exited" });
    pending.clear();
  });
  return {
    call(op, extra = {}, timeout = 8000) {
      const id = ++seq;
      return new Promise((resolve) => {
        const timer = setTimeout(() => {
          if (!pending.has(id)) return;
          pending.delete(id);
          resolve({ ok: false, error: "timeout" });
        }, timeout);
        pending.set(id, (message) => {
          clearTimeout(timer);
          resolve(message);
        });
        child.stdin.write(JSON.stringify({ id, op, ...extra }) + "\n");
      });
    }
  };
}

function send(res, status, body) {
  res.writeHead(status, { "Content-Type": "application/json; charset=utf-8" });
  res.end(JSON.stringify(body));
}

function readJson(req) {
  return new Promise((resolve, reject) => {
    const chunks = [];
    req.on("data", (chunk) => chunks.push(chunk));
    req.on("end", () => {
      if (!chunks.length) { resolve({}); return; }
      try { resolve(JSON.parse(Buffer.concat(chunks).toString("utf8"))); }
      catch (error) { reject(error); }
    });
    req.on("error", reject);
  });
}

async function openTarget(filePath) {
  const resolved = path.resolve(String(filePath || ""));
  if (!path.isAbsolute(resolved) || !fs.existsSync(resolved)) {
    return { ok: false, error: "missing" };
  }
  // UTF-16 base64 stays ASCII on the console, so the system code page never
  // touches the path. The helper calls ShellExecuteW, the same open as Explorer.
  const payload = Buffer.from(resolved, "utf16le").toString("base64");
  const result = await host.call("open", { path: payload }, 20000);
  return result && result.ok ? { ok: true } : { ok: false, error: (result && result.error) || "open-failed" };
}

async function handleApi(req, res, url) {
  let body = {};
  try { body = await readJson(req); }
  catch { send(res, 400, { ok: false, error: "bad-json" }); return; }

  if (url.pathname === "/api/pick") {
    const kind = body.kind === "folder" ? "folder" : "file";
    const result = await host.call("pick", { kind }, 120000);
    if (result && result.ok && result.path) result.name = path.basename(result.path);
    send(res, 200, result || { ok: false });
    return;
  }
  if (url.pathname === "/api/open") {
    send(res, 200, await openTarget(body.path));
    return;
  }
  send(res, 404, { ok: false });
}

function serveStatic(req, res, url) {
  const requested = decodeURIComponent(url.pathname === "/" ? "/index.html" : url.pathname);
  const file = path.normalize(path.join(dist, requested));
  if (!file.startsWith(dist) || !fs.existsSync(file) || !fs.statSync(file).isFile()) {
    res.writeHead(404);
    res.end();
    return;
  }
  res.writeHead(200, { "Content-Type": types[path.extname(file)] || "application/octet-stream" });
  fs.createReadStream(file).pipe(res);
}

const vite = dev ? await (await import("vite")).createServer({
  root: path.join(root, "src"),
  server: { middlewareMode: true },
  appType: "custom"
}) : null;

const server = http.createServer(async (req, res) => {
  const url = new URL(req.url || "/", "http://127.0.0.1");
  if (url.pathname.startsWith("/api/")) {
    if (req.method !== "POST") { send(res, 405, { ok: false }); return; }
    await handleApi(req, res, url);
    return;
  }
  if (!dev) { serveStatic(req, res, url); return; }
  if (url.pathname === "/" || url.pathname === "/index.html") {
    let html = fs.readFileSync(path.join(root, "src", "index.html"), "utf8");
    html = await vite.transformIndexHtml(url.pathname + url.search, html);
    res.writeHead(200, { "Content-Type": "text/html; charset=utf-8" });
    res.end(html);
    return;
  }
  vite.middlewares(req, res, () => {
    res.writeHead(404);
    res.end();
  });
});

server.listen(port, "127.0.0.1", () => {
  console.log("ShortDeck http://127.0.0.1:" + port + "/");
});
