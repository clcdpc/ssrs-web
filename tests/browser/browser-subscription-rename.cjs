"use strict";
const assert = require("node:assert/strict");

module.exports = async ({ page, context, lines }) => {
    const definition = {
        name: "Weekly organization", reportPath: "/Training/Reports/One Input",
        recipients: { to: ["one@example.invalid"], cc: ["copy@example.invalid"], bcc: ["blind@example.invalid"] },
        delivery: "both", format: "xlsx", parameters: { OrganizationID: { useDefault: false, values: ["33"] } },
        schedule: { kind: "weekly", every: 2, weekdays: [3], startLocal: "2026-10-14T09:30:00", timeZone: "America/New_York" }
    };
    const csrf = await (await context.request.get("/api/csrf")).json();
    const create = await context.request.post("/api/subscriptions", { headers: { RequestVerificationToken: csrf.token }, data: { definition } });
    assert.equal(create.status(), 200, await create.text());
    const original = await create.json();
    assert.equal(original.definition.reportPath, definition.reportPath);

    console.log("RENAME_SUBSCRIPTION_REPORT");
    assert.equal((await lines.next()).value, "REPORT_RENAMED");
    await page.goto("/subscriptions");
    const edit = page.getByRole("link", { name: "Edit " + definition.name, exact: true });
    const oldUrl = new URL(await edit.getAttribute("href"), page.url());
    assert.equal(oldUrl.pathname, "/subscriptions/edit/" + original.id);
    assert.equal(oldUrl.hash, "");
    await edit.click();
    await page.getByLabel("Report location").getByText("ONE INPUT").waitFor();
    const editor = page.locator("#subscription-editor");
    const save = editor.locator("#subscription-save:not([disabled])");
    await save.waitFor();
    assert.equal(await editor.getByLabel("Subscription name").inputValue(), definition.name);
    for (const [field, values] of Object.entries(definition.recipients)) {
        assert.equal(await editor.locator("#subscription-" + field).inputValue(), values.join("; "));
    }
    assert.equal(await editor.getByLabel("Delivery method", { exact: true }).inputValue(), definition.delivery);
    assert.equal(await editor.getByLabel("Attachment format").inputValue(), definition.format);
    assert.equal(await editor.getByLabel("OrganizationID", { exact: true }).inputValue(), "33");
    assert.equal(await editor.getByLabel("Use report default for OrganizationID").isChecked(), false);
    assert.equal(await editor.locator("#schedule-kind").inputValue(), "weekly");
    assert.equal(await editor.locator("#schedule-every").inputValue(), "2");
    assert.equal(await editor.getByLabel("Wed", { exact: true }).isChecked(), true);
    assert.equal(await editor.locator("#schedule-start").inputValue(), "2026-10-14");
    assert.equal(await editor.locator("#schedule-start-time").inputValue(), "09:30");
    assert.equal(await editor.locator("#schedule-zone").count(), 0);

    await Promise.all([page.waitForURL("**/subscriptions"), save.click()]);
    const [saved] = await (await context.request.get("/api/subscriptions")).json();
    assert.equal(saved.id, original.id);
    assert.equal(saved.revision, original.revision + 1);
    assert.equal(saved.definition.reportPath, "/Training/Reports/ONE INPUT");
    assert.deepEqual(saved.definition.parameters, definition.parameters);
    assert.deepEqual(saved.definition.recipients, definition.recipients);
    assert.deepEqual(saved.definition.schedule.weekdays, definition.schedule.weekdays);
    assert.equal(saved.nextDueUtc, original.nextDueUtc);

    // Hold the details request until the catalog has changed beneath the already loaded workspace.
    const details = url => url.pathname === "/api/subscriptions/" + original.id;
    await page.route(details, async route => {
        assert.equal(new URL(page.url()).pathname, oldUrl.pathname);
        console.log("RENAME_SUBSCRIPTION_REPORT_AGAIN");
        assert.equal((await lines.next()).value, "REPORT_RENAMED");
        await route.continue();
    }, { times: 1 });
    await edit.click();
    await save.waitFor();
    assert.equal(await editor.getByLabel("OrganizationID", { exact: true }).inputValue(), "33");
    await Promise.all([page.waitForURL("**/subscriptions"), save.click()]);
    const [savedAfterRename] = await (await context.request.get("/api/subscriptions")).json();
    assert.equal(savedAfterRename.revision, saved.revision + 1);
    assert.equal(savedAfterRename.definition.reportPath, "/Training/Reports/one input");

    const mismatch = await context.request.get("/api/subscriptions/" + original.id + "?reportPath=/Training/Daily");
    assert.equal(mismatch.status(), 400);
    assert.equal((await mismatch.json()).message, "This subscription belongs to a different report.");
    console.log("Direct edit saved after two case changes. A different report was rejected.");
};
