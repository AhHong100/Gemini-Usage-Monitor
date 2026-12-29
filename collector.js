// Zero-dependency Node.js 22+ collector for Gemini Usage Monitor (English Edition)
// Uses an isolated Chrome profile under %LOCALAPPDATA%\GeminiUsageMonitorEN\chrome-profile
// Never touches your normal Chrome profile or exports cookies/tokens.

const fs = require("fs");
const path = require("path");
const http = require("http");
const net = require("net");
const { spawn } = require("child_process");

const USAGE_URL = "https://gemini.google.com/usage";
const DATA_DIR = path.join(
  process.env.LOCALAPPDATA || path.join(process.env.USERPROFILE || ".", "AppData", "Local"),
  "GeminiUsageMonitorEN"
);
const PROFILE_DIR = path.join(DATA_DIR, "chrome-profile");
const USAGE_FILE = path.join(DATA_DIR, "usage.json");

fs.mkdirSync(PROFILE_DIR, { recursive: true });

function findChrome() {
  const candidates = [
    path.join(process.env.ProgramFiles || "C:\\Program Files", "Google", "Chrome", "Application", "chrome.exe"),
    path.join(process.env["ProgramFiles(x86)"] || "C:\\Program Files (x86)", "Google", "Chrome", "Application", "chrome.exe"),
    path.join(process.env.LOCALAPPDATA || "", "Google", "Chrome", "Application", "chrome.exe"),
  ];
  for (const p of candidates) {
    if (p && fs.existsSync(p)) return p;
  }
  return null;
}

function getFreePort() {
  return new Promise((resolve, reject) => {
    const server = net.createServer();
    server.listen(0, "127.0.0.1", () => {
      const port = server.address().port;
      server.close(() => resolve(port));
    });
    server.on("error", reject);
  });
}

function fetchLocalPages(port) {
  return new Promise((resolve, reject) => {
    const req = http.get(
      { hostname: "127.0.0.1", port, path: "/json/list", timeout: 4000 },
      (res) => {
        let body = "";
        res.on("data", (chunk) => (body += chunk));
        res.on("end", () => {
          try {
            resolve(JSON.parse(body));
          } catch (e) {
            reject(e);
          }
        });
      }
    );
    req.on("error", reject);
    req.on("timeout", () => {
      req.destroy();
      reject(new Error("timeout"));
    });
  });
}

function sleep(ms) {
  return new Promise((r) => setTimeout(r, ms));
}

function readPrevious() {
  try {
    return JSON.parse(fs.readFileSync(USAGE_FILE, "utf8"));
  } catch {
    return {};
  }
}

function writeUsage(data) {
  const tmp = USAGE_FILE + ".tmp";
  fs.writeFileSync(tmp, JSON.stringify(data, null, 2), "utf8");
  fs.renameSync(tmp, USAGE_FILE);
}

function extractWindowMetrics(textBlock) {
  let used = null;
  let remaining = null;
  const pctMatch = textBlock.match(/(\d+(?:\.\d+)?)\s*%/);
  if (pctMatch) {
    const val = parseFloat(pctMatch[1]);
    if (val >= 0 && val <= 100) {
      if (/remaining|left|残り/i.test(textBlock)) {
        remaining = +val.toFixed(1);
        used = Math.max(0, Math.min(100, +(100 - val).toFixed(1)));
      } else {
        used = +val.toFixed(1);
        remaining = Math.max(0, Math.min(100, +(100 - val).toFixed(1)));
      }
    }
  }
  const resetMatch = textBlock.match(
    /Resets?\s+([^\r\n]+?)(?:\s+(?:Weekly|Current|Get\s+\d|Upgrade)|$)/i
  );
  return {
    used,
    remaining,
    reset: resetMatch ? resetMatch[1].trim() : "",
  };
}

function parseUsageText(text) {
  const clean = (text || "").replace(/\r/g, "\n");
  const lower = clean.toLowerCase();

  if (
    (lower.includes("sign in") && !lower.includes("%")) ||
    (lower.includes("accounts.google.com") && !lower.includes("%"))
  ) {
    return { status: "login_required" };
  }

  let fiveHourUsed = null;
  let fiveHourRemaining = null;
  let fiveHourReset = "";
  let weeklyUsed = null;
  let weeklyRemaining = null;
  let weeklyReset = "";

  const lines = clean
    .split(/\n+/)
    .map((s) => s.trim())
    .filter(Boolean);

  for (let i = 0; i < lines.length; i++) {
    const l = lines[i];

    // Match "Current usage" (Gemini's rolling 5-hour window) or legacy 5-hour labels
    if (
      fiveHourRemaining === null &&
      /(^current\s+usage\b|5[\s-]*hour|5h\b|five[\s-]*hour|5時間)/i.test(l)
    ) {
      // Stop slice before hitting Weekly limit section
      const slice = [];
      for (let j = i; j < Math.min(i + 5, lines.length); j++) {
        if (j > i && /(^weekly\s+limit\b|7[\s-]*day)/i.test(lines[j])) break;
        slice.push(lines[j]);
      }
      const res = extractWindowMetrics(slice.join(" "));
      if (res.remaining !== null) {
        fiveHourUsed = res.used;
        fiveHourRemaining = res.remaining;
        fiveHourReset = res.reset;
      }
    }

    // Match "Weekly limit" or weekly/7-day labels
    if (
      weeklyRemaining === null &&
      /(^weekly\s+limit\b|\bweekly\b|7[\s-]*day|7d\b|週)/i.test(l)
    ) {
      const slice = [];
      for (let j = i; j < Math.min(i + 5, lines.length); j++) {
        if (j > i && /(^current\s+usage\b|^get\s+\d|^upgrade\b)/i.test(lines[j])) break;
        slice.push(lines[j]);
      }
      const res = extractWindowMetrics(slice.join(" "));
      if (res.remaining !== null) {
        weeklyUsed = res.used;
        weeklyRemaining = res.remaining;
        weeklyReset = res.reset;
      }
    }
  }

  // Fallback: if neither labeled section matched, take first two percentages in order
  if (fiveHourRemaining === null && weeklyRemaining === null) {
    const allPct = [...clean.matchAll(/(\d+(?:\.\d+)?)\s*%/g)].map((m) => parseFloat(m[1]));
    if (allPct.length >= 1 && allPct[0] >= 0 && allPct[0] <= 100) {
      fiveHourUsed = allPct[0];
      fiveHourRemaining = +(100 - allPct[0]).toFixed(1);
    }
    if (allPct.length >= 2 && allPct[1] >= 0 && allPct[1] <= 100) {
      weeklyUsed = allPct[1];
      weeklyRemaining = +(100 - allPct[1]).toFixed(1);
    }
  }

  if (fiveHourRemaining === null && weeklyRemaining === null) {
    return { status: "unparsed" };
  }

  return {
    status: "ok",
    fiveHourUsed,
    fiveHourRemaining,
    fiveHourReset,
    weeklyUsed,
    weeklyRemaining,
    weeklyReset,
  };
}

async function runLogin() {
  const chrome = findChrome();
  if (!chrome) {
    writeUsage({ status: "error", message: "Google Chrome not found", updatedAt: new Date().toISOString() });
    process.exit(1);
  }
  const child = spawn(
    chrome,
    [
      `--user-data-dir=${PROFILE_DIR}`,
      "--no-first-run",
      "--no-default-browser-check",
      USAGE_URL,
    ],
    { stdio: "ignore" }
  );
  await new Promise((resolve) => child.on("exit", resolve));
}

async function cdpEval(wsUrl, expression) {
  return new Promise((resolve, reject) => {
    const ws = new WebSocket(wsUrl);
    const id = 1;
    const timer = setTimeout(() => {
      try { ws.close(); } catch {}
      reject(new Error("CDP timeout"));
    }, 10000);

    ws.addEventListener("open", () => {
      ws.send(
        JSON.stringify({
          id,
          method: "Runtime.evaluate",
          params: { expression, returnByValue: true },
        })
      );
    });
    ws.addEventListener("message", (event) => {
      try {
        const msg = JSON.parse(event.data);
        if (msg.id === id) {
          clearTimeout(timer);
          ws.close();
          resolve(msg.result && msg.result.result ? msg.result.result.value : "");
        }
      } catch (e) {
        clearTimeout(timer);
        ws.close();
        reject(e);
      }
    });
    ws.addEventListener("error", (err) => {
      clearTimeout(timer);
      reject(err);
    });
  });
}

async function runPoll() {
  const chrome = findChrome();
  const prev = readPrevious();
  if (!chrome) {
    writeUsage({ ...prev, status: "error", message: "Google Chrome not found", updatedAt: new Date().toISOString() });
    return;
  }

  const port = await getFreePort();
  const child = spawn(
    chrome,
    [
      "--headless=new",
      `--remote-debugging-port=${port}`,
      `--user-data-dir=${PROFILE_DIR}`,
      "--disable-gpu",
      "--no-first-run",
      "--no-default-browser-check",
      USAGE_URL,
    ],
    { stdio: "ignore" }
  );

  try {
    let target = null;
    for (let i = 0; i < 20; i++) {
      await sleep(500);
      try {
        const pages = await fetchLocalPages(port);
        target = pages.find((p) => p.type === "page" && p.webSocketDebuggerUrl);
        if (target) break;
      } catch {}
    }

    if (!target) {
      throw new Error("Could not connect to Chrome debugger");
    }

    await sleep(6000);
    const currentUrl = await cdpEval(target.webSocketDebuggerUrl, "location.href");
    if (String(currentUrl).includes("accounts.google.com")) {
      writeUsage({
        status: "login_required",
        message: "Sign in via tray menu",
        updatedAt: new Date().toISOString(),
      });
      return;
    }

    const bodyText = await cdpEval(target.webSocketDebuggerUrl, "document.body ? document.body.innerText : ''");
    const parsed = parseUsageText(String(bodyText));

    if (parsed.status === "ok") {
      writeUsage({
        ...parsed,
        message: "OK",
        updatedAt: new Date().toISOString(),
      });
    } else if (parsed.status === "login_required") {
      writeUsage({
        status: "login_required",
        message: "Sign in via tray menu",
        updatedAt: new Date().toISOString(),
      });
    } else {
      writeUsage({
        ...prev,
        status: prev.fiveHourRemaining != null || prev.weeklyRemaining != null ? "stale" : "waiting",
        message: "Usage layout not recognized yet",
        updatedAt: new Date().toISOString(),
      });
    }
  } catch (err) {
    writeUsage({
      ...prev,
      status: prev.fiveHourRemaining != null || prev.weeklyRemaining != null ? "stale" : "error",
      message: String(err.message || err),
      updatedAt: new Date().toISOString(),
    });
  } finally {
    try { child.kill(); } catch {}
  }
}

module.exports = { parseUsageText };

if (require.main === module) {
  if (process.argv.includes("--login")) {
    runLogin();
  } else {
    runPoll();
  }
}
