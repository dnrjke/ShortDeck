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

const openCommand = Buffer.from(`
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class ShortDeckShell {
  [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
  public static extern IntPtr ShellExecute(IntPtr hwnd, string operation, string file, string parameters, string directory, int show);
}
"@
[ShortDeckShell]::ShellExecute([IntPtr]::Zero, "open", $env:SHORTDECK_TARGET, $null, $null, 1) | Out-Null
`, "utf16le").toString("base64");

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

function openTarget(filePath, kind) {
  const resolved = path.resolve(String(filePath || ""));
  if (!path.isAbsolute(resolved) || resolved.includes('"') || !fs.existsSync(resolved)) {
    return { ok: false, error: "missing" };
  }
  const stat = fs.statSync(resolved);
  if (kind === "folder") {
    if (!stat.isDirectory()) return { ok: false, error: "not-folder" };
    spawn("explorer.exe", [resolved], { detached: true, stdio: "ignore" }).unref();
    return { ok: true };
  }
  if (!stat.isFile()) return { ok: false, error: "not-file" };
  // ShellExecute "open" is the same action as a double-click in File Explorer.
  spawn("powershell.exe", [
    "-NoProfile",
    "-NonInteractive",
    "-WindowStyle", "Hidden",
    "-EncodedCommand", openCommand
  ], {
    detached: true,
    stdio: "ignore",
    windowsHide: true,
    env: { ...process.env, SHORTDECK_TARGET: resolved }
  }).unref();
  return { ok: true };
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
    send(res, 200, openTarget(body.path, body.kind));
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
