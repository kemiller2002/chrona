// Publishing time to Summa, end to end in Chromium (WI-0090; requirements 17,
// 34, 39 and 45; DF-CHRONA-2026-0008): the Summa screen against the fake
// GitHub. Approved time is published, the batch is copied and handed over by
// keyboard alone, and Summa's feedback is pasted back, each with the page's
// own words for a person using a screen reader. Summa itself is not
// involved: its transport today is a batch the person carries, and the real
// check waits on its deployment (Summa WI-0036).
import { test, expect, signedIn, references, record, headline } from "./github-app.js";
import { headFiles, history } from "./github-fake.js";

test.use({ timezoneId: "America/New_York", permissions: ["clipboard-read", "clipboard-write"] });

const announcement = (page) => page.locator("p[role=status][aria-live=polite]");

// Presses Tab until the element is focused: reachable from the keyboard
// alone, in the page's own order.
async function tabTo(page, selector, limit = 150) {
  const target = page.locator(selector).first();
  for (let presses = 0; presses < limit; presses++) {
    if (await target.evaluate((element) => element === document.activeElement)) return;
    await page.keyboard.press("Tab");
  }
  throw new Error(`${selector} was not reached with Tab`);
}

const publications = (github) => Object.entries(headFiles(github.current())).filter(([path]) => path.includes("/records/chrona.publication/"));
const receipts = (github) => Object.entries(headFiles(github.current())).filter(([path]) => path.includes("/records/chrona.summa-feedback/"));

async function withTime(context) {
  const page = await signedIn(context);
  await references(page);
  await record(page, "08:10", "09:02", "Summa work");
  await expect(headline(page)).toHaveText("All changes saved");
  return page;
}

test("time is published, copied, handed over and answered by keyboard alone", async ({ context, github }) => {
  const page = await withTime(context);

  // The screen is reached from More, and has its own address.
  await page.click(".chrona-nav__link:has-text('More')");
  await page.click("#open-summa");
  await expect(page).toHaveURL(/#\/summa$/);
  await expect(page.getByRole("heading", { level: 1, name: "Publish time to Summa" })).toBeVisible();
  await expect(page.locator(".chrona-nav__link[aria-current=page]")).toHaveText(/More/);
  await expect(page.locator("#summa-ready-list .chrona-link")).toHaveText(["Summa work"]);
  await expect(page.locator("#summa-ready-title")).toHaveText("1 approved activity to publish");

  // Publishing is a button reached with Tab and pressed with Enter.
  const before = history(github.current()).length;
  await tabTo(page, "#publish-approved");
  await page.keyboard.press("Enter");
  await expect(page.locator("#summa-answer")).toHaveText("1 activity published, recorded for Summa. Hand the batch over next.");
  await expect(announcement(page)).toHaveText("1 activity published, recorded for Summa. Hand the batch over next.");
  expect(history(github.current()).length).toBe(before + 1);
  expect(publications(github)).toHaveLength(1);
  await expect(page.locator("#summa-ready-empty")).toBeVisible();

  // The batch is a labelled, read-only text field that can be selected.
  const batch = page.getByRole("textbox", { name: "The batch, one message per line" });
  await expect(batch).toHaveJSProperty("readOnly", true);
  await expect(batch).toHaveValue(/Summa work/);
  await expect(page.locator("#summa-batch-count")).toHaveText("1 message to hand over");
  await tabTo(page, "#hand-off-batch");
  await expect(batch).toBeFocused();

  // Copying puts exactly the batch on the clipboard, and says so.
  await tabTo(page, "#hand-off-copy");
  await page.keyboard.press("Enter");
  await expect(page.locator("#summa-answer")).toHaveText(/^Copied\./);
  expect(await page.evaluate(() => navigator.clipboard.readText())).toBe(await batch.inputValue());

  // Handing it over asks first, moves focus to the answer and can be declined.
  await tabTo(page, "#hand-off-done");
  await page.keyboard.press("Enter");
  await expect(page.getByRole("alertdialog", { name: "Did Summa's import accept this batch?" })).toBeVisible();
  await expect(page.locator("#hand-off-confirmed")).toBeFocused();
  await page.getByRole("button", { name: "Not yet" }).click();
  await expect(page.locator("#hand-off-confirm")).toHaveCount(0);
  await expect(page.locator("#hand-off-copy")).toBeFocused();
  expect(publications(github).every(([, content]) => !content.includes('"kind":"delivered"') && !content.toLowerCase().includes("delivered"))).toBe(true);

  const handed = history(github.current()).length;
  await page.keyboard.press("Tab");
  await expect(page.locator("#hand-off-done")).toBeFocused();
  await page.keyboard.press("Enter");
  await expect(page.locator("#hand-off-confirmed")).toBeFocused();
  await page.keyboard.press("Enter");
  await expect(page.locator("#summa-answer")).toHaveText("1 marked as handed over to Summa.");
  expect(history(github.current()).length).toBe(handed + 1);
  await expect(page.locator("#hand-off-batch")).toHaveCount(0);
  await expect(page.locator("#summa-delivered")).toHaveText("1 message was accepted by Summa.");
});

test("feedback that is malformed, for another organization or unknown is kept and applied to nothing", async ({ context, github }) => {
  const page = await withTime(context);
  await page.goto("/web/index.html#/summa");
  await expect(page.getByRole("heading", { level: 1, name: "Publish time to Summa" })).toBeVisible();

  const field = page.getByRole("textbox", { name: "Feedback from Summa, one message per line" });
  await expect(field).toHaveAccessibleDescription(/Each message is applied once/);

  // Nothing pasted asks nothing, and says so as an alert.
  await page.click("#apply-feedback");
  await expect(page.getByRole("alert")).toContainText("Paste Summa's feedback first: one message per line.");

  // Summa's own wire form of an invoice report (summa-contracts 0.1.0).
  const invoiced = (organization, publication) =>
    JSON.stringify({
      contract: "summa.chrona-billing", kind: "invoiced", version: "1.0",
      message: { activityId: "ACT-x", at: "2026-10-08T12:00:00.0000000+00:00", invoiceReference: "INV-1", organizationId: organization, publicationId: publication, revision: 1 }
    });
  const before = history(github.current()).length;
  await field.fill(["this is not a message of the contract", invoiced("org_acme", "pub-org_acme-ACT-x-r1"), invoiced("org_other", "pub-org_other-ACT-x-r1")].join("\n"));
  await tabTo(page, "#apply-feedback");
  await page.keyboard.press("Enter");

  await expect(page.locator("#summa-answer")).toHaveText("0 applied, 3 kept without being applied, with why.");
  await expect(page.locator("#summa-not-applied-list .chrona-conflicts__item")).toHaveCount(3);
  await expect(page.locator("#summa-not-applied-list")).toContainText("CHRONA.INTEGRATION.INVALID_MESSAGE");
  await expect(page.locator("#summa-not-applied-list")).toContainText("CHRONA.PUBLICATION.UNKNOWN");
  await expect(page.locator("#summa-not-applied-list")).toContainText("CHRONA.AUTH.ORGANIZATION_MISMATCH");
  await expect(field).toHaveValue("");
  expect(history(github.current()).length).toBe(before + 1);
  expect(receipts(github)).toHaveLength(3);

  // Nothing about the person's time changed.
  await page.click(".chrona-nav__link:has-text('Today')");
  await expect(page.locator("#day-records .chrona-record__title")).toHaveText(["Summa work"]);
});

test("the screen reflows at 320 CSS pixels and every control keeps a name", async ({ context, github }) => {
  const page = await withTime(context);
  await page.setViewportSize({ width: 320, height: 800 });
  await page.goto("/web/index.html#/summa");
  await expect(page.locator("#publish-approved")).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBe(0);

  for (const control of await page.locator("#screen-summa button, #screen-summa textarea, #screen-summa a").all()) {
    const name = await control.evaluate((element) => element.getAttribute("aria-label") || element.textContent.trim() || document.querySelector(`label[for="${element.id}"]`)?.textContent.trim() || "");
    expect(name, await control.evaluate((element) => element.outerHTML.slice(0, 80))).not.toBe("");
  }
  await expect(page.locator("#screen-summa .chrona-action")).not.toHaveCount(0);
});
