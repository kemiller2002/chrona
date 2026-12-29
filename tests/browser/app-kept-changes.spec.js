// Nothing recorded is lost, in Chromium: every change made offline is stored
// in IndexedDB as soon as it is made; the page counts only what is stored, so
// killing the browser at any moment loses nothing it had counted; the browser
// asks before leaving only while something is not stored; and an entry
// corrected on a device whose clock is behind keeps its hours. The shared
// fixtures are in ./github-app.js.
import { execFileSync } from "node:child_process";
import { mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { chromium } from "@playwright/test";
import { test, expect, configuration, signedIn, references, record, stored, inIndexedDb, headline, online } from "./github-app.js";
import { afternoon, fakeDeployment } from "./support.js";
import { serveGitHub, repository, history } from "./github-fake.js";

test.use({ timezoneId: "America/New_York" });

const hour = (index) => `${String(1 + index).padStart(2, "0")}:00`;
const names = ["First", "Second", "Third", "Fourth", "Fifth", "Sixth"];
// Which of them each stored change records, in the order they are sent.
const orderOf = (queue) => queue.map((entry) => names.findIndex((name) => JSON.stringify(entry).includes(name)));

test("six changes made offline are all stored when the page says so, seconds before GitHub is given up on", async ({ context, github }) => {
  const page = await signedIn(context);
  await references(page);
  await expect(headline(page)).toHaveText("All changes saved");
  const before = history(github.current()).length;
  await online(context, github, false);
  for (const [index, name] of names.entries()) {
    await record(page, hour(index), hour(index + 1), name);
    await expect.poll(async () => (await inIndexedDb(page)).length, { timeout: 1_000 }).toBe(index + 1);
  }
  await expect(headline(page)).toHaveText("Offline: 6 changes wait to be sent");
  expect(orderOf(await inIndexedDb(page))).toEqual([0, 1, 2, 3, 4, 5]);

  await online(context, github, true);
  await expect(headline(page)).toHaveText("All changes saved", { timeout: 30_000 });
  for (const name of names) expect(stored(github, name)).toHaveLength(1);
  expect(history(github.current()).length).toBe(before + names.length);
  expect(await inIndexedDb(page)).toEqual([]);
});

// ---- the browser killed at a random moment -----------------------------------

// Every process of the browser that runs on this profile, killed at once.
function kill(profile) {
  const running = execFileSync("ps", ["-eo", "pid=,args="], { encoding: "utf8" })
    .split("\n")
    .filter((line) => line.includes(`--user-data-dir=${profile}`))
    .map((line) => Number(line.trim().split(/\s+/)[0]));
  for (const pid of running) {
    try {
      process.kill(pid, "SIGKILL");
    } catch {
      // Gone with its parent already.
    }
  }
  return running.length;
}

async function browserOn(profile, launchOptions) {
  const context = await chromium.launchPersistentContext(profile, { ...launchOptions, timezoneId: "America/New_York", baseURL: "http://127.0.0.1:4321" });
  await context.clock.setFixedTime(afternoon());
  await fakeDeployment(context, configuration);
  return context;
}

const claimed = (text) => Number(/^Offline: (\d+) changes? waits? to be sent$/.exec(text)?.[1] ?? 0);

const rounds = Number(process.env.CHRONA_KILL_ROUNDS ?? 3);

test("a browser killed at a random moment has every change the page had counted, in order", async ({ launchOptions }) => {
  test.setTimeout(60_000 * rounds);
  const seen = [];

  for (let round = 0; round < rounds; round += 1) {
    const profile = mkdtempSync(join(tmpdir(), "chrona-kill-"));
    try {
      let context = await browserOn(profile, launchOptions);
      let github = await serveGitHub(context, repository({ owner: "acme", name: "chrona-data" }));
      const page = await signedIn(context);
      await references(page);
      await expect(headline(page)).toHaveText("All changes saved");
      await online(context, github, false);

      // What the page last said, read until the moment it dies.
      let said = "";
      const watching = (async () => {
        for (;;) said = await headline(page).textContent({ timeout: 1_000 });
      })().catch(() => {});
      const working = (async () => {
        for (const [index, name] of names.entries()) await record(page, hour(index), hour(index + 1), name);
      })().catch(() => {});
      const wait = 300 + Math.floor(Math.random() * 3_500);
      await new Promise((resolve) => setTimeout(resolve, wait));
      expect(kill(profile)).toBeGreaterThan(0);
      await Promise.all([watching, working]);
      await context.close().catch(() => {});

      // The same profile, opened again: what is there now.
      context = await browserOn(profile, launchOptions);
      const reopened = await context.newPage();
      await reopened.goto("/web/index.html");
      const queue = await inIndexedDb(reopened);
      seen.push({ wait, claimed: claimed(said), kept: queue.length, order: orderOf(queue) });
      await context.close();
    } finally {
      rmSync(profile, { recursive: true, force: true, maxRetries: 5 });
    }
  }

  for (const { claimed: counted, kept, order } of seen) {
    expect(kept, JSON.stringify(seen)).toBeGreaterThanOrEqual(counted);
    expect(order).toEqual(order.map((_, index) => index));
  }
});

// ---- leaving the page ----------------------------------------------------------

test("the browser asks before leaving only while a change is not stored, and the page says which are not", async ({ context, github }) => {
  // A browser whose storage is full while the test says so: the write is
  // taken, and its transaction then given up, as browsers do.
  await context.addInitScript(() => {
    const put = IDBObjectStore.prototype.put;
    IDBObjectStore.prototype.put = function (...given) {
      const request = put.apply(this, given);
      if (window.storageIsFull) {
        const { transaction } = this;
        Object.defineProperty(transaction, "error", { value: new DOMException("full", "QuotaExceededError") });
        request.addEventListener("success", () => transaction.abort());
      }
      return request;
    };
  });
  const page = await signedIn(context);
  await references(page);
  await expect(headline(page)).toHaveText("All changes saved");
  await online(context, github, false);
  await record(page, "09:00", "10:00", "Pairing");
  await expect(headline(page)).toHaveText("Offline: 1 change waits to be sent");
  await expect(page.locator("#leave-warns")).toHaveCount(0);

  await page.evaluate(() => (window.storageIsFull = true));
  await record(page, "10:00", "11:00", "Review");
  await expect(page.locator("#leave-warns")).toHaveCount(1);
  await expect(headline(page)).toHaveText("Offline: 1 change waits to be sent");
  await expect(page.locator(".chrona-sidebar__status")).toContainText("1 more change is in this page only");
  expect(await inIndexedDb(page)).toHaveLength(1);

  const asked = page.waitForEvent("dialog");
  await page.close({ runBeforeUnload: true });
  const dialog = await asked;
  expect(dialog.type()).toBe("beforeunload");
  await dialog.dismiss();

  // Room again: the next change takes the one before it along.
  await page.evaluate(() => (window.storageIsFull = false));
  await record(page, "11:00", "12:00", "Planning");
  await expect(headline(page)).toHaveText("Offline: 3 changes wait to be sent");
  expect(await inIndexedDb(page)).toHaveLength(3);
  let again = false;
  page.on("dialog", async (shown) => {
    again = true;
    await shown.dismiss();
  });
  const closed = page.waitForEvent("close");
  await page.close({ runBeforeUnload: true });
  await closed;
  expect(again).toBe(false);
});

// ---- a clock that is behind ------------------------------------------------------

test("an entry corrected on a device five minutes behind keeps its hours", async ({ context, github }) => {
  const page = await signedIn(context);
  await references(page);
  await record(page, "09:00", "10:00", "Pairing");
  await expect(headline(page)).toHaveText("All changes saved");

  await context.clock.setFixedTime(new Date(new Date(afternoon()).getTime() - 5 * 60_000));
  const behind = await signedIn(context);
  await behind.locator("#day-records a.chrona-link", { hasText: "Pairing" }).click();
  await behind.fill("#amend-description", "Pairing, corrected");
  await behind.fill("#amend-reason", "Typo");
  await behind.click("#save-amend");
  await expect(behind.locator("#activity-title")).toHaveText("Pairing, corrected");
  await expect.poll(() => stored(github, "Pairing, corrected").length).toBe(1);

  const reader = await signedIn(context);
  await expect(reader.locator("#day-total")).toHaveText("1h");
  await expect(reader.locator("#day-records .chrona-record__title")).toHaveText(["Pairing, corrected"]);
  await expect(reader.locator("#time-missing")).toHaveCount(0);
});

test("where a stored record cannot be read, the pages that total time say that some is missing", async ({ context, github }) => {
  const page = await signedIn(context);
  await references(page);
  await record(page, "09:00", "10:00", "Pairing");
  await expect(headline(page)).toHaveText("All changes saved");
  const [[path, content]] = stored(github, "Pairing");
  // Changed before it was made at its first revision: damaged.
  github.commit({ [path]: content.replace(/("lastChangedAt":\s*")\d{4}/, (_, start) => `${start}2001`) });

  const reader = await signedIn(context);
  await expect(reader.locator("#time-missing")).toContainText("1 stored record in");
  await expect(reader.locator("#time-missing")).toContainText("cannot be read");
  await reader.evaluate(() => (location.hash = "#/reports"));
  await expect(reader.locator("#report-incomplete")).toContainText("cannot be read");
  await expect(reader.locator("#export-text")).toHaveValue(/# incomplete: 1 stored record/);
});
