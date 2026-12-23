"use strict";
const assert = require("node:assert/strict");

module.exports = async ({ browser, context, baseURL, reportUrl }) => {
    const state = await context.storageState();
    for (const timezoneId of ["Asia/Tokyo", "America/Los_Angeles"]) {
        const isolated = await browser.newContext({ storageState: state, timezoneId, baseURL, ignoreHTTPSErrors: true });
        try {
            const page = await isolated.newPage();
            const ready = () => page.locator("#subscription-save:enabled").waitFor();
            const field = name => page.locator("#subscription-" + name);
            const schedule = name => page.locator("#schedule-" + name);
            const reportReady = () => page.locator("#subscribe:enabled").waitFor();
            let runs = 0, previews = 0;
            page.on("request", request => {
                if (request.url().endsWith("/run")) { runs++; }
                if (request.url().endsWith("/subscriptions/schedule")) { previews++; }
            });
            await page.goto(reportUrl("Holds Ratio Report") + "?ratio=1.5&portal%3AnoExecute=true");
            await reportReady();
            await page.locator("#subscribe").click();
            await ready();
            assert.match(page.url(), /\/subscriptions\/new\/[a-f0-9-]+$/);
            await page.reload();
            await ready();
            assert.equal(await field("name").inputValue(), "Holds Ratio Report");
            assert.equal(await field("to").inputValue(), "staff@example.invalid");
            assert.equal(await page.locator("#fields .parameter-field").count(), 7);
            assert.equal(await page.getByLabel("Use report default for Ratio limit").isChecked(), false);
            assert.equal(await page.getByLabel("Use report default for Minimum holds").isChecked(), true);
            await page.getByText("All 52 selected", { exact: true }).waitFor();
            assert.deepEqual(await schedule("kind").locator("option").allTextContents(),
                ["Once", "Minutes or hours", "Daily", "Weekly", "Monthly by date", "Monthly by weekday", "Advanced (cron)"]);
            assert.equal(await schedule("limit").isVisible(), false);
            await schedule("start").fill("2032-07-05");
            await schedule("start-time").fill("08:00");
            await schedule("summary").filter({ hasText: /Jul 5, 2032.*8:00 AM ET/ }).waitFor();
            if (timezoneId === "Asia/Tokyo") { continue; }
            const started = page.waitForRequest("**/api/subscriptions/schedule");
            const release = Promise.withResolvers(), finished = Promise.withResolvers();
            await page.route("**/api/subscriptions/schedule", async route => {
                await release.promise;
                try { await route.fulfill({ status: 400, json: { message: "Obsolete interval" } }); }
                catch { /* Superseded request was cancelled. */ }
                finally { finished.resolve(); }
            }, { times: 1 });
            await schedule("kind").selectOption("interval");
            assert.equal(await schedule("every").inputValue(), "60");
            await schedule("every").fill("10080");
            await started;
            await schedule("kind").selectOption("daily");
            assert.equal(await schedule("every").inputValue(), "1");
            await schedule("every").fill("3");
            await schedule("limit").check();
            await schedule("end").fill("2033-05-01");
            await schedule("end-time").fill("09:15");
            await schedule("limit").uncheck();
            assert.equal(await schedule("end").isDisabled(), true);
            await schedule("limit").check();
            assert.equal(await schedule("end-time").inputValue(), "09:15");
            await schedule("summary").filter({ hasText: /Next delivery/ }).waitFor();
            release.resolve();
            await finished.promise;
            assert.match(await schedule("summary").innerText(), /Next delivery/);
            const before = previews;
            await field("add-cc").press("Enter");
            assert.equal(await field("cc").evaluate(node => node === document.activeElement), true);
            await field("cc").fill("staff@example.invalid; copy@example.invalid");
            await field("add-bcc").click();
            await field("bcc").fill("blind@example.invalid");
            await field("delivery").selectOption("link");
            assert.equal(await field("format").isVisible(), false);
            await field("delivery").selectOption("both");
            for (const format of ["xlsx", "docx", "csv", "pdf"]) {
                await field("format").selectOption(format);
                assert.match(await page.locator("#delivery-summary").innerText(), new RegExp(format.toUpperCase() + " attachment and link · 3 recipients"));
            }
            await page.getByLabel("Use report default for Library").uncheck();
            await ready();
            const { selectSingle } = require("./single-choice-helpers.cjs")(page, ready);
            const defaults = label => page.getByLabel("Use report default for " + label);
            await defaults("Collections").uncheck();
            await ready();
            await selectSingle("Library", "Synthetic library 2");
            await page.getByText(/A previous choice is no longer valid/).waitFor();
            assert.equal(await defaults("Collections").isChecked(), false);
            await defaults("Collections").check();
            await ready();
            assert.equal(await page.getByText(/A previous choice is no longer valid/).count(), 0);
            await page.getByLabel("Use report default for Exclusion record set").uncheck();
            await ready();
            await page.getByLabel("Exclusion record set: No value").uncheck();
            await ready();
            const exclusion = page.getByLabel("Exclusion record set", { exact: true });
            await exclusion.fill("temporary");
            await exclusion.fill("");
            await exclusion.press("Tab");
            await ready();
            assert.equal(previews, before, "Delivery and parameter edits leave preview alone");
            for (const width of [1366, 1024, 768, 390, 320]) {
                await page.setViewportSize({ width, height: width === 320 ? 460 : 800 });
                await page.screenshot({ path: "artifacts/browser/holds-subscription-" + width + ".png", fullPage: true });
                assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true);
                const eastern = schedule("heading").getByText("All times Eastern", { exact: true });
                const rightGap = await eastern.evaluate(label =>
                    label.parentElement.getBoundingClientRect().right - label.getBoundingClientRect().right);
                assert.ok(Math.abs(rightGap) < 1, `Eastern label aligns with the heading's right edge at ${width}px`);
                if (width >= 768) {
                    const offsets = await page.locator("#subscription-name,#subscription-to,#schedule-kind,#param-0,#param-1").evaluateAll(
                        nodes => nodes.map(node => Math.round(node.getBoundingClientRect().left)));
                    assert.equal(new Set(offsets).size, 1);
                }
            }
            await page.setViewportSize({ width: 1024, height: 768 });
            await field("remove-bcc").click();
            assert.equal(await field("bcc").isVisible(), false);
            assert.equal(await field("add-bcc").evaluate(node => node === document.activeElement), true);
            await schedule("kind").selectOption("monthDays");
            await schedule("month-days").fill("1, 31");
            await schedule("summary").filter({ hasText: /Next delivery/ }).waitFor();
            await page.screenshot({ path: "artifacts/browser/month-days.png", fullPage: true });
            await schedule("kind").selectOption("cron");
            await schedule("cron").fill("invalid");
            await schedule("summary").filter({ hasText: /five-field/ }).waitFor();
            await schedule("kind").selectOption("daily");
            assert.equal(await schedule("every").inputValue(), "3");
            await schedule("summary").filter({ hasText: /Next delivery/ }).waitFor();
            assert.equal(runs, 0);
            const saved = page.waitForResponse(response => response.request().method() === "POST" && response.url().endsWith("/api/subscriptions"));
            await field("save").evaluate(button => { button.click(); button.form.requestSubmit(); });
            assert.equal((await saved).status(), 200);
            await page.waitForURL("**/subscriptions");
            const matches = (await (await isolated.request.get("/api/subscriptions")).json())
                .filter(item => item.definition.name === "Holds Ratio Report");
            assert.equal(matches.length, 1, "Duplicate submission creates only one subscription");
            const [item] = matches;
            assert.equal(item.definition.schedule.endLocal, "2033-05-01T09:15:00");
            assert.equal(item.definition.schedule.timeZone, "America/New_York");
            assert.equal(item.definition.schedule.cron, null);
            assert.deepEqual(item.definition.parameters.exclude.values, [""]);
            assert.deepEqual(item.definition.parameters.library.values, ["2"]);
            assert.equal(item.definition.parameters.collections.useDefault, true);
            assert.deepEqual(item.definition.recipients.bcc, []);
            await page.getByRole("link", { name: "Edit Holds Ratio Report" }).click();
            await ready();
            assert.equal(await schedule("limit").isChecked(), true);
            assert.equal(await field("cc").isVisible(), true);
            assert.equal(await field("bcc").isVisible(), false);
            await page.screenshot({ path: "artifacts/browser/holds-edit.png", fullPage: true });
            const csrf = (await (await isolated.request.get("/api/csrf")).json()).token;
            const pause = await isolated.request.post("/api/subscriptions/" + item.id + "/state", {
                headers: { RequestVerificationToken: csrf }, data: { revision: item.revision, enabled: false }
            });
            assert.equal(pause.status(), 200);
            await field("name").fill("Edited draft");
            await field("save").click();
            await field("status").filter({ hasText: "Reload before saving" }).waitFor();
            page.once("dialog", prompt => prompt.dismiss());
            await field("cancel").click();
            assert.equal(await field("name").inputValue(), "Edited draft");
            page.once("dialog", prompt => prompt.accept());
            await field("cancel").click();
            await page.waitForURL("**/subscriptions");
            await page.goto(reportUrl("Additional Report"));
            await reportReady();
            await page.locator("#subscribe").click();
            await ready();
            assert.equal(await field("parameter-host").isVisible(), false);
            await field("cancel").click();
            await reportReady();
            await page.goForward();
            await ready();
            assert.equal(runs, 0);
            await page.route("**/api/subscriptions", route => route.abort(), { times: 1 });
            await field("name").fill("Unconfirmed draft");
            await field("save").click();
            await field("status").filter({ hasText: "Saving could not be confirmed" }).waitFor();
            assert.equal(await field("name").inputValue(), "Unconfirmed draft");
        } finally { await isolated.close(); }
    }
};
