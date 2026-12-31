// Runs only against a fresh SQL fixture created by Test-Fleet.ps1.
const { chromium } = require("playwright-core");
const { spawn } = require("node:child_process");
const { once } = require("node:events");
const { setTimeout: delay } = require("node:timers/promises");
const fs = require("node:fs");
const path = require("node:path");
const assert = require("node:assert/strict");

const db = process.env.FLEET_CI_DATABASE;
assert.match(db, /^FleetCi_[0-9a-f]{32}$/);
const base = "https://127.0.0.1:17864/";
const fixture = fs.readFileSync("README.md", "utf8").split("\n");
let host, browser;

async function start() {
  host = spawn(
    "dotnet",
    ["bin/Release/net10.0/FleetManagement.Api.dll", "--urls", base],
    {
      cwd: path.resolve("src/FleetManagement.Api"),
      windowsHide: true,
      env: {
        ...process.env,
        ASPNETCORE_ENVIRONMENT: "Production",
        ConnectionStrings__Fleet:
          "Server=(localdb)\\FleetChecks;Database=" +
          db +
          ";Integrated Security=True;TrustServerCertificate=True",
        Kestrel__Certificates__Default__Path: process.env.FLEET_TEST_PFX,
        Kestrel__Certificates__Default__Password: process.env.FLEET_TEST_KEY,
      },
    },
  );
  host.stderr.pipe(process.stderr);
  await new Promise((resolve, reject) => {
    const timeout = setTimeout(
      () => reject(Error("API startup timed out")),
      30000,
    );
    host.once("exit", () => {
      clearTimeout(timeout);
      reject(Error("API exited during startup"));
    });
    host.stdout.on("data", (chunk) => {
      if (chunk.toString().includes("Now listening")) {
        clearTimeout(timeout);
        resolve();
      }
    });
  });
}
async function stop() {
  if (host && host.exitCode === null && host.signalCode === null) {
    const done = once(host, "exit");
    host.kill();
    await done;
  }
}
async function login(account, width) {
  const page = await browser.newPage({
    viewport: { width, height: 820 },
    ignoreHTTPSErrors: true,
  });
  page.setDefaultTimeout(12000);
  page.events = [];
  page.on("websocket", (ws) =>
    ws.on("framereceived", ({ payload }) => {
      for (const frame of String(payload).split("\x1e").filter(Boolean)) {
        const message = JSON.parse(frame);
        if (message.target === "RequestChanged")
          page.events.push(message.arguments);
      }
    }),
  );
  await page.goto(base);
  const fields = fixture
    .map((line) => line.split("|").map((s) => s.trim()))
    .find((parts) => parts[2] === account);
  assert(fields, "Expected a published demo fixture");
  await page.fill("[name=login]", account);
  await page.fill("[name=password]", fields[3]);
  await page.keyboard.press("Enter");
  await page.waitForSelector(".stats");
  await page.waitForFunction(() => socket?.state === "Connected");
  return page;
}
async function openChat(page, id) {
  await page.goto(base + "#chat/request/" + id);
  await page.waitForSelector("#messages");
  await page.waitForFunction(() => socket?.state === "Connected");
}
async function send(page, text) {
  await page.fill("#sendChat textarea", text);
  await page.click("#sendChat button");
  await page.getByText(text, { exact: true }).waitFor();
}
async function verify() {
  await start();
  browser = await chromium.launch(
    process.env.FLEET_CHROMIUM
      ? { executablePath: process.env.FLEET_CHROMIUM }
      : { channel: "chrome" },
  );
  const preview = await browser.newPage({ ignoreHTTPSErrors: true });
  const response = await preview.goto(base + "phone.html");
  assert.match(response.headers()["content-security-policy"], /frame-ancestors 'self'/);
  await preview.frameLocator("iframe").locator("[name=login]").waitFor();
  await preview.selectOption("select", "360");
  assert.equal(await preview.locator("iframe").evaluate(el => el.clientWidth), 360);
  await preview.close();
  const d = await login("fleet_dispatcher", 1280);
  const a = await login("fleet_mechanic", 360);
  const b = await login("fleet_mechanic2", 768);
  await d.click('a[href="#new"]');
  await d.selectOption("[name=vehicleId]", "1");
  await d.fill("[name=title]", "Проверка связи");
  await d.fill("textarea", "SignalR");
  await d.selectOption("[name=assignedMechanicUserId]", "3");
  await d.click("#create button");
  await d.waitForSelector("#card");
  const id = Number(await d.getAttribute("#card", "data-id"));
  const popup = d.waitForEvent("popup", { timeout: 12000 });
  await d.click("#card [data-window]");
  const chat = await popup;
  chat.setDefaultTimeout(12000);
  await chat.waitForSelector("#messages");
  await openChat(a, id);
  await send(chat, "<b>hello</b>");
  await a.getByText("<b>hello</b>", { exact: true }).waitFor();
  assert.equal(await a.locator(".bubble b").count(), 0);
  assert(a.events.some(([key, kind]) => key === id && kind === "message"));
  assert.equal(b.events.length, 0);
  await a.evaluate(() => socket.stop());
  await send(chat, "Missed message");
  await a.getByText("Missed message", { exact: true }).waitFor();
  assert.equal(await a.locator(".bubble").count(), 2);
  const oldEvents = a.events.length;
  await d.selectOption("#assign select", "7");
  const change = d.waitForResponse(
    (r) => r.request().method() === "PATCH" && r.url().endsWith("/assignment"),
  );
  await d.click("#assign button");
  assert.equal((await change).status(), 200);
  await openChat(b, id);
  await send(chat, "New assignee");
  await b.getByText("New assignee", { exact: true }).waitFor();
  await delay(350);
  assert.equal(a.events.length, oldEvents);
  assert.equal(await a.getByText("New assignee", { exact: true }).count(), 0);
  assert(b.events.some(([key, kind]) => key === id && kind === "message"));
  const denied = await a.request.get(
    base + "api/repair-requests/" + id + "/messages",
  );
  assert.equal(denied.status(), 404);
  for (const p of [d, a, b])
    assert(
      await p.evaluate(
        () => document.documentElement.scrollWidth <= innerWidth,
      ),
    );
  for (const context of browser.contexts()) await context.close();
  await stop();
  await start();
  const again = await login("fleet_mechanic2", 390);
  await openChat(again, id);
  await again.getByText("New assignee", { exact: true }).waitFor();
  assert.equal(await again.locator(".bubble").count(), 3);
  console.log(
    "Passed: live delivery, reconnect, reassignment, privacy, restart and history",
  );
}
verify()
  .catch((err) => {
    console.error(err);
    process.exitCode = 1;
  })
  .finally(async () => {
    try {
      await browser?.close();
    } finally {
      await stop();
    }
  });
