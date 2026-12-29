// A person overrules "Duplicate": the page says what the observation was
// taken for, and one deliberate choice makes it theirs to accept.
import { test, expect, signedIn, references, stored, headline } from "./github-app.js";
import { headFiles } from "./github-fake.js";

const dataset = "deployments/test/chrona/datasets/org_acme";
const announced = "p[role=status][aria-live=polite]";

const observation = (id, projectId, description) =>
  JSON.stringify({
    contract: "chrona.time-observation",
    version: 1,
    observationId: id,
    sourceSystem: "github",
    organizationId: "org_acme",
    projectId,
    actorId: "github:583231",
    workItemId: null,
    externalUrl: null,
    timing: { kind: "duration", minutes: 30 },
    description,
    evidence: [],
    observedAt: new Date(Date.now() - 60 * 60 * 1000).toISOString()
  });

test("work taken for a duplicate is said to be separate, accepted, and not asked about again", async ({ context, github }) => {
  const page = await signedIn(context);
  await references(page);
  await expect(headline(page)).toHaveText("All changes saved");
  const project = Object.keys(headFiles(github.current())).find((path) => /\/records\/[^/]+\/project\/[^/]+\.json$/.test(path));
  const projectId = project.split("/").pop().replace(/\.json$/, "");
  github.commit({
    [`${dataset}/inbox/github/a.json`]: observation("a", projectId, "Reviewed pull request 7"),
    [`${dataset}/inbox/github/b.json`]: observation("b", projectId, "Fixed the login fault")
  });
  await page.goto("/web/index.html#/more/inbox");
  await page.click("#read-inboxes");
  await expect(page.locator("#inbox-status")).toContainText("2 observations were received");

  // The one still waiting says that another was taken for it.
  await page.goto("/web/index.html#/candidates");
  await expect(page.locator("#candidate-list li")).toHaveCount(1);
  await expect(page.locator("#candidate-list li")).toContainText("1 taken for the same work, under Decided");
  await page.goto("/web/index.html#/candidates?status=decided");
  await page.click("#candidate-list a:has-text('Fixed the login fault')");
  const question = page.getByRole("region", { name: "Is this separate work?" });
  await expect(question).toContainText("Reviewed pull request 7");
  await expect(question.getByRole("link")).toHaveAttribute("href", /#\/candidates\/CAND-github-a/);
  await expect(page.locator("#accept-candidate")).toHaveCount(0);

  const separate = question.getByRole("button", { name: "This is separate work", exact: true });
  await expect(separate).toHaveAccessibleDescription(/will not ask about these two again/);
  await separate.focus();
  await page.keyboard.press("Enter");
  await expect(page.locator(announced)).toHaveText("Kept as separate work. Nothing is recorded yet: accept it to save its time.");
  await expect(page.locator("#candidate-decide-title")).toBeFocused();
  await expect(page.locator("#candidate-same")).toHaveCount(0);
  await expect(headline(page)).toHaveText("All changes saved");
  expect(stored(github, "Fixed the login fault")).toHaveLength(0);

  // Another tab reads the choice, and does not ask.
  const other = await context.newPage();
  await other.goto("/web/index.html#/candidates/CAND-github-b");
  await other.click("#sign-in-button");
  await expect(other.locator("#accept-candidate")).toBeVisible({ timeout: 20_000 });
  await expect(other.locator("#candidate-same")).toHaveCount(0);
  await other.close();

  await page.selectOption("#candidate-activity-type", { label: "Research" });
  await page.fill("#candidate-purpose", "Support");
  await page.click("#accept-candidate");
  await expect(page.locator("#candidate-state")).toHaveText("Accepted");
  await expect(page.getByText(/^Separate work, not the same as/)).toBeVisible();
  await expect(headline(page)).toHaveText("All changes saved");
  expect(stored(github, "Fixed the login fault")).toHaveLength(1);
});
