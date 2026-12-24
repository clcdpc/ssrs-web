"use strict";
const assert = require("node:assert/strict");

module.exports = async ({ page, context, reportUrl, scan, inputsReady }) => {
    const save = page.locator("#subscription-save");
    const ready = () => page.locator("#subscription-save:enabled").waitFor();
    const subscribe = async () => { await page.locator("#subscribe").click(); await ready(); };
    const cancel = async () => { await page.locator("#subscription-cancel").click(); await inputsReady(); };
    const open = async (report, query = "") => { await page.goto(reportUrl(report) + query); await inputsReady(); };
    const errors = page.locator("#fields > .field-error");
    const number = page.getByLabel("OrganizationID", { exact: true });
    const change = async (input, value) => { await input.fill(value); await input.press("Tab"); await inputsReady(); };
    const token = () => page.evaluate(() => history.state?.ssrsReport?.token);
    let runs = 0, saves = 0;
    const count = request => {
        if (request.url().endsWith("/run")) { runs++; }
        if (request.method() === "POST" && request.url().endsWith("/api/subscriptions")) { saves++; }
    };
    page.on("request", count);
    try {
        // A report history entry can outlive several visits to the same creation page.
        await page.goto("/");
        await open("One Input");
        assert.equal(await number.inputValue(), "21");
        assert.equal(await token(), undefined);
        await change(number, "49");
        await subscribe();
        const createUrl = page.url();
        const revisit = async expected => {
            await cancel();
            assert.equal(await number.inputValue(), expected);
            await page.goForward(); await ready();
            assert.equal(await number.inputValue(), "49", "The creation snapshot is immutable");
        };
        await revisit("49");
        await cancel();
        assert.equal(await number.inputValue(), "49", "Second Cancel retains the unexecuted draft");
        await change(number, "55");
        await page.goForward(); await ready(); await page.reload(); await ready();
        assert.equal(await number.inputValue(), "49");
        await revisit("55");
        await page.goBack(); await inputsReady();
        assert.equal(await number.inputValue(), "55");
        await number.fill("57");
        await page.goForward(); await ready(); await cancel();
        assert.equal(await number.inputValue(), "57", "Forward can precede blur");
        await page.route("**/api/subscriptions/drafts/**/report/*", route => route.abort(), { times: 1 });
        await change(number, "58");
        assert.equal(await number.inputValue(), "58", "A history write failure cannot reset live controls");
        await page.goForward(); await ready(); await cancel();
        await page.locator("#status[role=alert]").filter({ hasText: "Previous report inputs are unavailable" }).waitFor();
        assert.equal(await number.inputValue(), "21", "Never restore a previous edit as the current draft");
        await page.goto("/");
        await page.goto(createUrl); await ready();
        assert.equal(await number.inputValue(), "49");
        await cancel();
        assert.equal(await number.inputValue(), "21", "Direct navigation has no originating report draft");
        assert.equal(runs, 0);

        // A valid subset must not become a valid explicit selection on refresh or return.
        await open("Default Showcase", "?workstations=3500&workstations=9999");
        const multi = page.locator(".multi-trigger");
        const checkInvalid = async (control, label) => {
            assert.equal(await control.getAttribute("aria-invalid"), "true", label);
            assert.match(await errors.innerText(), new RegExp("^" + label + ": "));
            assert.ok((await control.getAttribute("aria-describedby")).split(" ").includes(await errors.getAttribute("id")));
        };
        await checkInvalid(multi, "Default workstations");
        await subscribe(); await checkInvalid(multi, "Default workstations");
        await save.click();
        await page.locator("#subscription-status[role=alert]").filter({ hasText: "Review the highlighted" }).waitFor();
        assert.equal(await page.locator("#subscription-status:focus").count(), 1);
        await scan("Invalid linked selection in subscription editor");
        for (const width of [1280, 390, 320]) {
            await page.setViewportSize({ width, height: 480 });
            assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true);
            await checkInvalid(multi, "Default workstations");
            await page.screenshot({ path: "artifacts/browser/subscription-linked-error-" + width + ".png", fullPage: true });
        }
        await page.setViewportSize({ width: 1280, height: 800 });
        assert.equal(saves, 0);

        // Neither toggle edits the linked selection. Its valid subset still needs correction.
        const definitions = async () => (await context.request.get("/api/subscriptions")).json();
        const before = await definitions();
        const workstationDefault = page.getByLabel("Use report default for Default workstations");
        await workstationDefault.check(); await ready();
        assert.equal(await multi.getAttribute("aria-invalid"), "false");
        assert.equal(await multi.isDisabled(), true);
        await workstationDefault.press("Space"); await ready();
        assert.equal(await workstationDefault.evaluate(input => input === document.activeElement), true);
        await checkInvalid(multi, "Default workstations");
        await save.click();
        await page.locator("#subscription-status[role=alert]:focus").filter({ hasText: "Review the highlighted" }).waitFor();
        assert.equal(saves, 0);
        assert.deepEqual(await definitions(), before);
        await cancel();
        await checkInvalid(multi, "Default workstations");
        await change(page.getByLabel("Multiple entries", { exact: true }), "Unrelated");
        await checkInvalid(multi, "Default workstations");
        await page.locator("#run").click();
        await page.locator("#status[role=alert]").waitFor();
        assert.equal(runs, 0);
        await subscribe();
        await page.getByLabel("Use report default for Multiple entries").check(); await ready();
        await checkInvalid(multi, "Default workstations");
        // Restore the explicit draft before the default preview completes, then retry a failed refresh.
        const preview = "**/api/subscriptions/parameters";
        const started = Promise.withResolvers(), release = Promise.withResolvers(), finished = Promise.withResolvers();
        await page.route(preview, async route => {
            const response = await route.fetch();
            started.resolve();
            await release.promise;
            try { await route.fulfill({ response }); }
            catch { /* Superseded request was cancelled. */ }
            finally { finished.resolve(); }
        }, { times: 1 });
        await workstationDefault.check(); await started.promise;
        const failPreview = () => page.route(preview, route => route.fulfill({
            status: 502, json: { message: "Preview unavailable" }
        }), { times: 1 });
        const retry = page.getByRole("button", { name: "Retry report inputs" });
        await failPreview();
        await workstationDefault.uncheck();
        await retry.click(); await ready();
        release.resolve(); await finished.promise;
        await checkInvalid(multi, "Default workstations");
        await multi.click();
        await page.locator(".multi-select").getByRole("searchbox").fill("4192");
        await page.getByRole("checkbox", { name: "Synthetic workstation 4192", exact: true }).check();
        await page.keyboard.press("Escape"); await ready();
        assert.equal(await multi.getAttribute("aria-invalid"), "false");
        assert.equal(await multi.evaluate(input => input === document.activeElement), true);
        await workstationDefault.check(); await ready();
        await workstationDefault.uncheck(); await ready();
        assert.equal(await multi.getAttribute("aria-invalid"), "false");
        await page.locator("#subscription-name").fill("Corrected workstation selection");
        await save.click(); await page.waitForURL("**/subscriptions");
        const saved = (await definitions()).find(item => item.definition.name === "Corrected workstation selection");
        assert.deepEqual(saved.definition.parameters.workstations, { useDefault: false, values: ["3500", "4192"] });
        assert.equal(saved.definition.parameters.lines.useDefault, true);
        assert.equal(saves, 1);
        await page.goBack(); await inputsReady();
        await checkInvalid(multi, "Default workstations");
        assert.equal(await page.getByLabel("Multiple entries", { exact: true }).inputValue(), "Unrelated");
        await page.goForward(); await page.waitForURL("**/subscriptions"); await page.goBack(); await inputsReady();
        await checkInvalid(multi, "Default workstations");
        assert.equal(runs, 0);

        const { single, selectSingle } = require("./single-choice-helpers.cjs")(page, inputsReady);
        const department = single("Department").locator(".single-trigger");
        await open("Default Showcase", "?branch=2&child=1-false");
        await subscribe(); await checkInvalid(department, "Department");
        assert.match(await errors.innerText(), /no longer valid/);
        const departmentDefault = page.getByLabel("Use report default for Department");
        await departmentDefault.check(); await ready();
        assert.equal(await department.getAttribute("aria-invalid"), "false");
        await departmentDefault.uncheck(); await ready();
        await checkInvalid(department, "Department");
        assert.match(await errors.innerText(), /no longer valid/);
        assert.match(await department.innerText(), /Select Department/);
        await cancel(); await checkInvalid(department, "Department");
        assert.match(await errors.innerText(), /no longer valid/);
        await scan("Invalid linked department on return to report");
        await page.getByLabel("Include inactive", { exact: true }).selectOption("true");
        await inputsReady();
        await checkInvalid(department, "Department");
        assert.match(await department.innerText(), /Select Department/, "A parent change cannot supply an unchosen department");
        await selectSingle("Department", "Department for branch 2");
        await page.goForward(); await ready(); await checkInvalid(department, "Department");
        // A real correction still needs validation if its preview failed before a mode switch.
        await failPreview();
        const editorChoices = require("./single-choice-helpers.cjs")(page, () => retry.waitFor());
        await editorChoices.selectSingle("Department", "Department for branch 2");
        assert.equal(await save.isDisabled(), true);
        await departmentDefault.check(); await ready();
        await departmentDefault.uncheck(); await ready();
        assert.equal(await department.getAttribute("aria-invalid"), "false");
        assert.match(await department.innerText(), /Department for branch 2/);
        page.once("dialog", prompt => prompt.accept());
        await cancel();
        assert.equal(await department.getAttribute("aria-invalid"), "false");
        await subscribe();
        assert.equal(await page.getByLabel("Use report default for Department").isChecked(), false);
        await cancel();

        await open("Single Choice Showcase", "?branch=2");
        await subscribe(); await cancel();
        assert.equal(await errors.count(), 0, "Unrelated missing values stay quiet");
        await page.locator("#run").click();
        await page.goForward(); await ready(); await cancel();
        assert.match(await errors.innerText(), /Required choice/);
        await open("One Input", "?unknown=8");
        await change(number, "46");
        await subscribe(); await cancel();
        assert.doesNotMatch(await page.locator("#status").innerText(), /unknown/i);
        assert.equal(runs, 0);

        // A restored draft and the inputs behind active output have different lifetimes.
        await open("One Input", "?OrganizationID=31");
        await page.locator("#viewer:not([hidden])").waitFor(); await inputsReady();
        const active = await token();
        assert.ok(active);
        await change(number, "48");
        await subscribe(); await cancel();
        await change(number, "54");
        await page.goForward(); await ready(); await cancel();
        assert.equal(await number.inputValue(), "54");
        assert.equal(await token(), active);
        assert.equal(await page.locator("#dirty").isVisible(), true);
        assert.equal(await page.locator("#viewer").isVisible(), true);
        await page.goForward(); await ready();
        // A one-shot route would disable interception as the fallback parameter request starts.
        const missingDraft = "**/api/subscriptions/drafts/*/report/*";
        let draftReads = 0;
        await page.route(missingDraft, route => {
            draftReads++;
            return route.fulfill({ status: 404 });
        });
        await cancel();
        await page.unroute(missingDraft);
        assert.equal(draftReads, 1);
        await page.locator("#status[role=alert]").filter({ hasText: "Previous report inputs are unavailable" }).waitFor();
        assert.equal(await number.inputValue(), "31");
        assert.equal(await token(), active);
        assert.equal(await page.locator("#dirty").isVisible(), false);
        assert.equal(runs, 1);
        await open("One Input", "?unknown=8");
        await subscribe(); await cancel();
        assert.match(await page.locator("#status").innerText(), /unknown/i);
        await page.locator("#run").click();
        await page.locator("#viewer:not([hidden])").waitFor(); await inputsReady();
        await page.goForward(); await ready(); await cancel();
        assert.doesNotMatch(await page.locator("#status").innerText(), /unknown/i);
        assert.equal(runs, 2, "Acknowledging a link warning executes only once");
        assert.equal(saves, 1);

        await open("Default Showcase", "?workstations=3500&workstations=9999");
        await subscribe(); await checkInvalid(multi, "Default workstations");
        await workstationDefault.check(); await ready();
        await page.locator("#subscription-name").fill("Dynamic workstation selection");
        await save.click(); await page.waitForURL("**/subscriptions");
        const dynamic = (await definitions()).find(item => item.definition.name === "Dynamic workstation selection");
        assert.deepEqual(dynamic.definition.parameters.workstations, { useDefault: true, values: [] });
        assert.equal(saves, 2);
        assert.equal(runs, 2);
    } finally { page.off("request", count); }
};
