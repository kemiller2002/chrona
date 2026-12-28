// Stopped timers held side by side, in a real browser: each is listed with
// its duration and saved or discarded on its own, a reload keeps them and the
// running one, and a second tab never takes their place.
import { test as github, expect, signedIn, references, stored, returnTo, headline } from "./github-app.js";
import { test as local, setUp, afternoon } from "./support.js";

const announcement = (page) => page.locator("p[role=status][aria-live=polite]");
const track = (page) => page.click(".chrona-nav__link:has-text('Track')");
const at = (minutes) => new Date(afternoon().getTime() + minutes * 60_000);
const rows = (page) => page.getByRole("list", { name: "Timers waiting for you" }).getByRole("listitem");

async function start(page, description) {
  await page.selectOption("#timer-activity-type", { label: "Research" });
  await page.selectOption("#timer-project", { label: "HelixNote" });
  await page.fill("#timer-description", description);
  await page.click("#start-timer");
  await expect(page.locator("#timer-state")).toHaveText("Timing now");
}

async function run(page, from, to, description) {
  await page.clock.setFixedTime(at(from));
  await start(page, description);
  await page.clock.setFixedTime(at(to));
  await page.click("#stop-timer");
  await expect(page.locator("#timer-state")).toHaveText("Not running");
}

local.describe("in one page", () => {
  local.use({ timezoneId: "America/New_York" });

  local("one stopped timer is discarded only after the question, and focus moves on", async ({ app: page }) => {
    await setUp(page);
    await track(page);
    await run(page, 0, 20, "Wrong project");
    // One timer: its form, and no list.
    await expect(page.locator("#held-timers")).toHaveCount(0);
    const discard = page.locator("#completion").getByRole("button", { name: "Discard this time" });
    await discard.click();
    await expect(page.locator("#confirm-discard")).toBeFocused();
    await expect(page.locator("#confirm-discard")).toHaveText("Discard 20m of Research · HelixNote · Wrong project? It will not be saved anywhere, and this cannot be undone.");
    await page.click("#discard-cancel");
    await expect(discard).toBeFocused();
    await expect(page.locator(".chrona-completion-total")).toHaveText("20m");

    await discard.click();
    await page.click("#discard-confirmed");
    await expect(page.locator("#completion")).toHaveCount(0);
    await expect(page.locator("#start-timer")).toBeFocused();
    await expect(announcement(page)).toHaveText("Discarded 20m. It was not saved.");
  });

  local("held timers fit a phone's width, with large enough controls", async ({ app: page }) => {
    await setUp(page);
    await track(page);
    await run(page, 0, 60, "Analysis of a rather long subject that has to wrap onto further lines");
    await run(page, 70, 80, "Call");
    await page.setViewportSize({ width: 320, height: 800 });
    await expect(rows(page)).toHaveCount(2);
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(320);
    for (const box of await page.locator("#held-timers button").all()) expect((await box.boundingBox()).height).toBeGreaterThanOrEqual(44);
  });
});

// Leaves this browser's localStorage without room for one more character.
const fill = (page) =>
  page.evaluate(() => {
    let text = "";
    for (let size = 8 * 1024 * 1024; size >= 1; size = Math.floor(size / 2)) {
      try {
        localStorage.setItem("filler", text + "x".repeat(size));
        text += "x".repeat(size);
      } catch {
        // Too much: half as much is tried next.
      }
    }
  });

github.describe("kept in the browser", () => {
  github.use({ timezoneId: "America/New_York" });

  github("two stopped timers are listed, survive a reload, and are saved and discarded each on its own", async ({ context, github: hub }) => {
    let page = await signedIn(context);
    await references(page);
    await track(page);
    await run(page, 0, 60, "Analysis");
    await run(page, 70, 80, "Call");
    await page.clock.setFixedTime(at(90));
    await start(page, "Review");
    // Held beside a running timer, and nothing recorded.
    await expect(rows(page)).toHaveCount(2);
    await expect(rows(page).locator(".chrona-held__duration")).toHaveText(["10m", "1h"]);
    expect(stored(hub, "Analysis")).toHaveLength(0);

    // The page starts again: the running one and both held ones are here.
    await page.close();
    page = await signedIn(context);
    await page.clock.setFixedTime(at(95));
    await track(page);
    await expect(page.locator("#timer-display")).toHaveText("00:05:00");
    await expect(rows(page).locator(".chrona-held__duration")).toHaveText(["10m", "1h"]);

    // Every control names its timer; choosing one puts it in the form.
    await page.getByRole("button", { name: /^Complete: Research · HelixNote · Analysis, 1h, stopped / }).click();
    await expect(page.locator("#completion-title")).toBeFocused();
    await expect(page.locator("#completion-title")).toHaveText("Complete Research · HelixNote · Analysis, 1h.");
    await page.fill("#complete-purpose", "Delivery");
    await page.click("#save-completion");
    await expect(announcement(page)).toHaveText("Saved 1h of Analysis. 1 stopped timer is still held.");
    await expect(page.locator("#completion-title")).toBeFocused();
    await expect(page.locator(".chrona-completion-total")).toHaveText("10m");
    await expect.poll(() => stored(hub, "Analysis").length).toBe(1);

    // The other is discarded; the running one goes on, and takes focus.
    await page.locator("#completion").getByRole("button", { name: "Discard this time" }).click();
    await page.click("#discard-confirmed");
    await expect(page.locator("#completion")).toHaveCount(0);
    await expect(page.locator("#pause-timer")).toBeFocused();
    expect(stored(hub, "Call")).toHaveLength(0);

    // Neither comes back.
    await page.close();
    page = await signedIn(context);
    await page.clock.setFixedTime(at(100));
    await track(page);
    await expect(page.locator("#timer-display")).toHaveText("00:10:00");
    await expect(page.locator("#completion")).toHaveCount(0);
    await expect(page.locator("#held-timers")).toHaveCount(0);
  });

  github("a timer in each of two tabs: both are kept when the tabs close", async ({ context, github: _ }) => {
    const first = await signedIn(context);
    await references(first);
    const second = await signedIn(context);
    await track(first);
    await track(second);
    // Side by side: neither tab has been left and come back to.
    await start(first, "Analysis");
    await first.clock.setFixedTime(at(10));
    await second.clock.setFixedTime(at(10));
    await start(second, "Call");
    await first.close();
    await second.close();

    const page = await signedIn(context);
    await page.clock.setFixedTime(at(30));
    await track(page);
    await returnTo(page);
    await expect(page.locator("#timer-display")).toHaveText("00:20:00");
    await expect(rows(page)).toHaveCount(1);
    await expect(rows(page)).toContainText("still active in another Chrona tab");
    await page.getByRole("button", { name: /^Stop and hold: Research · HelixNote · Analysis/ }).click();
    await expect(page.locator(".chrona-completion-total")).toHaveText("30m");
    await expect(page.locator("#timer-display")).toHaveText("00:20:00");
  });

  github("with the browser's storage really full, a second timer does not cost the held one, and the page says what is not kept", async ({ context, github: hub }) => {
    let page = await signedIn(context);
    await references(page);
    await track(page);
    await run(page, 0, 30, "Analysis");
    const safe = page.getByText("Your time is safe");
    const notice = page.locator("#timers-not-kept");
    await expect(safe).toBeVisible();

    await fill(page);
    await page.clock.setFixedTime(at(40));
    // Longer than what is stored now, so it cannot take its room.
    await start(page, "Call about the delivery dates of every open project, with the whole team");
    await expect(notice).toBeVisible();
    await expect(notice).toContainText("Keep this page open");
    await expect(notice).toContainText("Call");
    await expect(notice).not.toContainText("Analysis");

    // Stopped as well, it is not said to be safe.
    await page.clock.setFixedTime(at(50));
    await page.click("#stop-timer");
    await expect(page.locator(".chrona-completion-total")).toHaveText("10m");
    await expect(safe).toHaveCount(0);
    await expect(page.getByText("This time is only in this page.")).toBeVisible();

    // Another tab, opened with storage still full: the held one is there.
    const other = await signedIn(context);
    await track(other);
    await expect(other.locator(".chrona-completion-total")).toHaveText("30m");
    await other.close();

    // Room again: the next thing the person does has it kept.
    await page.evaluate(() => localStorage.removeItem("filler"));
    await page.fill("#complete-purpose", "Delivery");
    await expect(notice).toHaveCount(0);
    await expect(safe).toBeVisible();
    await page.close();
    page = await signedIn(context);
    await track(page);
    await expect(rows(page).locator(".chrona-held__duration")).toHaveText(["10m", "30m"]);
    expect(stored(hub, "Analysis")).toHaveLength(0);
  });

  github("a save GitHub refuses is kept across a reload, stored once when tried again, and gone once set aside", async ({ context, github: hub }) => {
    let page = await signedIn(context);
    await references(page);
    await track(page);
    await run(page, 0, 20, "Analysis");
    hub.writable(false);
    await page.fill("#complete-purpose", "Delivery");
    await page.click("#save-completion");
    await expect(announcement(page)).toHaveText("20m of Analysis was not saved. It is kept under More: try it again, or set it aside.");
    await expect(headline(page)).toHaveText("Not saved");

    await page.close();
    page = await signedIn(context);
    hub.writable(true);
    await track(page);
    await expect(page.locator("#completion")).toHaveCount(0);
    await page.click(".chrona-nav__link:has-text('More')");
    await expect(page.getByRole("button", { name: "Set it aside" })).toBeVisible();
    await page.getByRole("button", { name: "Try again" }).click();
    await expect.poll(() => stored(hub, "Analysis").length).toBe(1);
    await expect(page.getByRole("button", { name: "Set it aside" })).toHaveCount(0);

    // Another is refused, and set aside: gone for good, and not held again.
    await track(page);
    await run(page, 30, 40, "Call");
    hub.writable(false);
    await page.fill("#complete-purpose", "Delivery");
    await page.click("#save-completion");
    await expect(headline(page)).toHaveText("Not saved");
    await page.click(".chrona-nav__link:has-text('More')");
    await page.getByRole("button", { name: "Set it aside" }).click();
    await expect(page.getByRole("button", { name: "Set it aside" })).toHaveCount(0);
    hub.writable(true);
    await page.close();
    page = await signedIn(context);
    await track(page);
    await expect(page.locator("#start-timer")).toBeVisible();
    await expect(page.locator("#completion")).toHaveCount(0);
    expect(stored(hub, "Call")).toHaveLength(0);
  });

  github("a double click on Save saves one timer, and leaves the next one held", async ({ context, github: hub }) => {
    const page = await signedIn(context);
    await references(page);
    await track(page);
    await run(page, 0, 60, "Analysis");
    await run(page, 70, 80, "Call");
    // The other one is ready to be saved too.
    await page.getByRole("button", { name: /^Complete: .*Analysis/ }).click();
    await page.fill("#complete-purpose", "Delivery");
    await page.getByRole("button", { name: /^Complete: .*Call/ }).click();
    await page.fill("#complete-purpose", "Delivery");
    // Both presses reach the page before it has answered the first.
    await page.evaluate(() => {
      const save = document.getElementById("save-completion");
      save.click();
      save.click();
    });
    await expect(page.locator(".chrona-completion-total")).toHaveText("1h");
    await expect.poll(() => stored(hub, "Call").length).toBe(1);
    expect(stored(hub, "Analysis")).toHaveLength(0);
  });
});
