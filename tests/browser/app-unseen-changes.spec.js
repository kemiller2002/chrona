// Unsent changes this browser holds that a page cannot open, in Chromium: its
// storage is full when the page asks for them. The page says so, never that
// all is saved, clearing the device names them first, and with room again
// they are opened and sent. The shared fixtures are in ./github-app.js.
import { test, expect, signedIn, references, record, stored, kept, inIndexedDb, headline, online } from "./github-app.js";

test.use({ timezoneId: "America/New_York" });

test("changes a full browser cannot open are said, named before clearing, and sent once there is room", async ({ context, github }) => {
  // The queue's storage is full while localStorage says so: a write is
  // taken, and its transaction then given up, as browsers do.
  await context.addInitScript(() => {
    const put = IDBObjectStore.prototype.put;
    IDBObjectStore.prototype.put = function (...given) {
      const request = put.apply(this, given);
      if (this.transaction.db.name.endsWith("arca-queue") && localStorage.getItem("test-storage-full") === "yes") {
        const { transaction } = this;
        Object.defineProperty(transaction, "error", { value: new DOMException("full", "QuotaExceededError") });
        request.addEventListener("success", () => transaction.abort());
      }
      return request;
    };
  });
  const full = (page, flag) => page.evaluate((text) => localStorage.setItem("test-storage-full", text), flag ? "yes" : "no");

  const first = await signedIn(context);
  await references(first);
  await expect(headline(first)).toHaveText("All changes saved");
  await expect(first.locator("#changes-unseen")).toHaveCount(0);
  await online(context, github, false);
  await record(first, "09:00", "10:00", "Pairing");
  await record(first, "10:00", "11:00", "Review");
  await expect(headline(first)).toHaveText("Offline: 2 changes wait to be sent");
  await full(first, true);
  await first.close();
  await online(context, github, true);

  const page = await signedIn(context);
  await expect(page.locator("#changes-unseen")).toContainText("This browser holds 2 unsent changes that Chrona cannot open now");
  await expect(page.locator("#changes-unseen")).toContainText("then reload this page");
  await record(page, "11:00", "12:00", "Planning");
  await expect.poll(() => stored(github, "Planning").length).toBe(1);
  await expect(headline(page)).toHaveText("Some changes may not be saved");

  await page.locator(".chrona-nav__link", { hasText: "More" }).first().click();
  // Asked, both answers are in view, whatever the window, and the safe one
  // has the focus; the warning is part of what the dialog is described by.
  const inView = (button) =>
    expect
      .poll(() =>
        button.evaluate((element) => {
          const { left, top, width, height } = element.getBoundingClientRect();
          return [top + 1, top + height - 1].every((y) => element.contains(document.elementFromPoint(left + width / 2, y)));
        })
      )
      .toBe(true);
  for (const [width, height] of [[1280, 800], [390, 844], [320, 568]]) {
    await page.setViewportSize({ width, height });
    await page.click("#clear-device");
    await expect(page.locator("#clear-device-keep")).toBeFocused();
    await inView(page.locator("#clear-device-confirmed"));
    await inView(page.locator("#clear-device-keep"));
    await page.click("#clear-device-keep");
    await expect(page.locator("#clear-device")).toBeFocused();
  }
  await page.setViewportSize({ width: 1280, height: 800 });
  await page.click("#clear-device");
  await expect(page.locator("#clear-device-confirm")).toHaveAccessibleDescription(/2 unsent changes.*deletes them for good/);
  await expect(page.locator("#clear-device-warning")).toContainText("This browser holds 2 unsent changes");
  await expect(page.locator("#clear-device-confirmed")).toHaveText("Delete, clear and sign out");
  await page.locator("#clear-device-confirm .chrona-link").click();
  await page.click("#sign-out");
  await expect(page.locator("#sign-out-unseen")).toContainText("neither sent nor deleted");
  await page.locator("#sign-out-unseen .chrona-link").click();
  expect(await inIndexedDb(page)).toHaveLength(2);

  // Room again, and the page reloaded, as it asked.
  await full(page, false);
  await page.close();
  const back = await signedIn(context);
  await expect(headline(back)).toHaveText("All changes saved", { timeout: 20_000 });
  await expect(back.locator("#changes-unseen")).toHaveCount(0);
  for (const name of ["Pairing", "Review", "Planning"]) expect(stored(github, name)).toHaveLength(1);
  expect(await kept(back)).toHaveLength(0);
});
