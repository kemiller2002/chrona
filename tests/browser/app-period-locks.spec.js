// Time submitted stays held after the period length changes, and the
// submission that holds it is reopened from the new period's page.
import { test, expect, signedIn, references, record, stored, headline } from "./github-app.js";

const announced = "p[role=status][aria-live=polite]";

test("a submitted week stays held once periods are monthly, until that week is reopened", async ({ context, github }) => {
  const page = await signedIn(context);
  await references(page);
  await record(page, "08:10", "09:00", "Submitted work");
  await page.goto("/web/index.html#/periods");
  await page.click("#submit-period");
  await expect(page.locator(announced)).toHaveText(/^Submitted /);
  await expect(page.locator("#period-submissions")).toHaveCount(0);
  await expect(page.locator("#reopen-period")).toBeVisible();

  await page.goto("/web/index.html#/more/periods");
  await page.selectOption("#period-cadence", { label: "Monthly" });
  await page.click("#save-period-settings");
  await expect(headline(page)).toHaveText("All changes saved");

  // Nothing is added to that week.
  await page.click(".chrona-nav__link:has-text('Track')");
  await page.selectOption("#manual-activity-type", { label: "Research" });
  await page.selectOption("#manual-project", { label: "HelixNote" });
  await page.fill("#manual-start-date", await page.evaluate(() => new Date().toLocaleDateString("en-CA")));
  await page.fill("#manual-start-time", "10:00");
  await page.fill("#manual-end-time", "10:30");
  await page.fill("#manual-description", "Late work");
  await page.fill("#manual-purpose", "Delivery");
  await page.click("#save-manual");
  await expect(page.locator("#manual-problems")).toContainText("This time is already submitted, in the period that starts");
  expect(stored(github, "Late work")).toHaveLength(0);

  // The month's page lists that week, and reopens it by name.
  await page.goto("/web/index.html#/periods");
  const week = page.getByRole("list", { name: "Submitted in parts" }).getByRole("listitem");
  await expect(week).toHaveCount(1);
  const span = await week.locator("strong").innerText();
  await expect(page.locator("#submit-period")).toHaveCount(0);
  await expect(page.locator("#reopen-period")).toHaveCount(0);
  const reopen = week.getByRole("button", { name: `Reopen ${span}`, exact: true });
  await reopen.click();
  await expect(page.locator("#review-problems li")).toHaveCount(1);
  await page.fill("#reopen-reason", "Late work to add");
  await reopen.focus();
  await page.keyboard.press("Enter");
  await expect(page.locator(announced)).toHaveText(/^Reopened .* Its time can be changed again\.$/);
  await expect(page.locator("#period-review-title")).toBeFocused();
  await expect(page.locator("#period-submissions")).toHaveCount(0);
  await expect(page.locator("#submit-period")).toHaveText("Submit this period");

  await page.click(".chrona-nav__link:has-text('Track')");
  await page.click("#save-manual");
  await expect(page.locator(announced)).toHaveText(/^Saved /);
  await expect(headline(page)).toHaveText("All changes saved");
  expect(stored(github, "Late work")).toHaveLength(1);
});

test("a week submitted without an entry another tab stored is not submitted, and says to look again", async ({ context, github }) => {
  const page = await signedIn(context);
  await references(page);
  await record(page, "08:10", "09:00", "First");
  await page.goto("/web/index.html#/periods");
  await expect(page.locator("#submit-period")).toBeVisible();

  const other = await signedIn(context);
  await record(other, "10:00", "10:30", "From the other tab");
  await expect.poll(() => stored(github, "From the other tab").length).toBe(1);
  await other.close();

  await page.click("#submit-period");
  await page.goto("/web/index.html#/more");
  const refused = page.locator("#conflicts li, .chrona-conflicts__item").filter({ hasText: "was not submitted" }).first();
  await expect(refused).toContainText("From the other tab");
  await expect(refused).toContainText("submit it again");
  await refused.getByRole("button", { name: "Set it aside" }).click();

  await page.goto("/web/index.html#/periods");
  await expect(page.locator("#period-page-exact")).toHaveText("1h 20m");
  await page.click("#submit-period");
  await expect(page.locator("#period-review-state")).toContainText("Closed: reopen it to change its time.");
  await expect(headline(page)).toHaveText("All changes saved");
  await expect(page.locator("#uncovered-time")).toHaveCount(0);
});
