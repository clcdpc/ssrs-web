"use strict";
const assert = require("node:assert/strict");

module.exports = async ({ page, context, lines }) => {
    const inputsReady = () => page.waitForFunction(() => document.querySelector("#parameters")?.getAttribute("aria-busy") === "false");
    const { selectSingle } = require("./single-choice-helpers.cjs")(page, inputsReady);
    await page.goto("/report/Training/Reports/Expandable%20Groups");
    await inputsReady();
    await selectSingle("Behavior", "Chart gallery");
    const responses = new Map();
    const posts = [];
    const trackPost = request => { if (request.method() === "POST") { posts.push(new URL(request.url()).pathname); } };
    const runs = () => posts.filter(path => path.endsWith("/run")).length;
    const mutations = () => posts.filter(path => /\/(page|toggle)\/|\/synchronize$/.test(path));
    const run = page.getByRole("button", { name: "View report", exact: true });
    const reload = page.getByRole("button", { name: "Reload report output", exact: true });
    const displayed = () => page.locator("#report-frame").getAttribute("src");
    const status = message => page.waitForFunction(text => document.querySelector("#status").textContent === text, message);
    const streamPath = "**/executions/*/streams/*";
    const viewerPath = "**/executions/*/viewer?revision=*";
    const failViewerDocument = () => page.route(viewerPath, route => route.fulfill({
        status: 502, contentType: "text/html", body: "<h1>Temporary gateway failure</h1>"
    }), { times: 1 });
    const failViewerProblem = (status, code, message) => page.route(viewerPath, route => route.fulfill({
        status, json: { code, message }
    }), { times: 1 });
    const failViewerCapacity = () => failViewerProblem(429, "capacity", "The report service is busy. Cancel an open report or try again shortly.");
    const failViewerTimeout = () => failViewerProblem(504, "timeout", "The report request timed out. Try a smaller range or run it again.");
    const viewerResponse = statusCode => page.waitForResponse(response =>
        response.url().includes("/viewer?revision=") && response.status() === statusCode);
    let nextStream;
    const stageStream = async respond => {
        const active = await (await page.locator("#report-frame").elementHandle()).contentFrame();
        nextStream = { active, respond };
    };
    // Keep interception installed across revisions. Only the next staged frame
    // consumes a fault or gate, even if the displayed document requests an image.
    const interceptStream = route => {
        if (!nextStream || route.request().frame() === nextStream.active) { return route.continue(); }
        const { respond } = nextStream;
        nextStream = null;
        return respond(route);
    };
    const failImage = (status, body = "") => stageStream(route => route.fulfill({ status, contentType: "image/png", body }));
    const outputFailed = async message => {
        await page.waitForFunction(() => !document.querySelector(".frame-staging") &&
            document.querySelector("#parameters").getAttribute("aria-busy") === "false" &&
            document.querySelector("#viewer").getAttribute("aria-busy") === "false");
        const feedback = await page.locator("#status").textContent();
        assert.match(feedback, message);
        assert.equal(await page.getByRole("alert").getAttribute("aria-live"), "assertive");
        assert.equal(await reload.isEnabled(), true);
        assert.equal(await page.locator(".frame-staging").count(), 0);
    };
    const imageFailed = async () => {
        await outputFailed(/A report image could not be displayed\./);
        assert.equal(nextStream, null, "The staged frame must request the injected image response.");
    };
    const viewerDocumentFailed = () => outputFailed(/The report output could not be loaded\. Select Reload report output to try again\./);
    const viewerCapacityFailed = () => outputFailed(/The report service is busy\..*Select Reload report output to try again\./);
    const viewerTimeoutFailed = () => outputFailed(/^Loading report output timed out\. Select Reload report output to try again\.$/);
    const record = response => {
        if (response.url().includes("/streams/")) { responses.set(response.url(), response); }
    };
    page.on("response", record);
    page.on("request", trackPost);
    await page.route(streamPath, interceptStream);
    try {
        await failViewerTimeout();
        const [failedView] = await Promise.all([viewerResponse(504), run.click()]);
        await viewerTimeoutFailed();
        assert.equal(await displayed(), null);

        await failImage(502);
        await reload.click();
        console.log("WAIT_FOR_CHARTS");
        assert.equal((await lines.next()).value, "CHARTS_QUEUED");
        const catalog = await context.request.get("/api/catalog");
        assert.equal(catalog.status(), 200);
        assert.ok((await catalog.json()).some(entry => entry.name === "Expandable Groups"));
        assert.equal(await page.locator("#viewer").isHidden(), true);
        assert.equal(await page.locator(".frame-staging").getAttribute("aria-hidden"), "true");
        console.log("RELEASE_CHARTS");
        await imageFailed();
        for (const [code, body] of [[404, ""], [200, Buffer.from("89504e470d0a1a0a", "hex")]]) {
            await failImage(code, body);
            await reload.click();
            await imageFailed();
            assert.equal(await displayed(), null);
        }
        await reload.click();
        await status("Report loaded.");
        assert.equal(runs(), 1);
        assert.equal(new URL(await displayed(), page.url()).href, failedView.url());
        const charts = page.frameLocator("#report-frame").locator("img");
        await charts.nth(15).waitFor({ state: "attached" });
        const urls = await charts.evaluateAll(async images => {
            await Promise.all(images.map(image => image.decode()));
            return images.map(image => ({ url: image.src, width: image.naturalWidth, height: image.naturalHeight }));
        });
        assert.equal(urls.length, 16);
        assert.equal(new Set(urls.map(image => image.url)).size, 16);
        for (const { url, width, height } of urls) {
            assert.deepEqual([width, height], [1, 1]);
            assert.equal(responses.get(url)?.status(), 200);
            assert.equal(responses.get(url).headers()["content-type"], "image/png");
        }
        const previous = await displayed();
        await failImage(502);
        await run.click();
        await imageFailed();
        assert.equal(await displayed(), previous);
        assert.equal(await page.locator("#pdf").getAttribute("aria-disabled"), "false");
        await reload.click();
        await status("Report loaded.");
        const replacement = await displayed();
        assert.notEqual(replacement, previous);
        assert.equal(runs(), 2);
        assert.equal((await context.request.get(previous)).status(), 404);

        const group = page.frameLocator("#report-frame").getByRole("button", { name: /report group: Library$/ });
        const stale = async (oldView, failure = imageFailed) => {
            await failure();
            assert.equal(await displayed(), oldView);
            assert.equal(await page.locator("#report-frame").getAttribute("data-stale"), "true");
            assert.equal(await page.locator("#pdf").getAttribute("href"), null);
            assert.equal(await group.getAttribute("aria-disabled"), "true");
            assert.equal(await page.locator("#next").isDisabled(), true);
        };
        const retryPublishedPage = async () => {
            const before = mutations();
            await reload.click();
            await status("Report output synchronized.");
            assert.deepEqual(mutations(), before);
            assert.equal(await reload.isHidden(), true);
        };
        await failImage(404);
        await page.locator("#next").click();
        await stale(replacement);
        await retryPublishedPage();
        assert.match(await page.locator("#page-label").textContent(), /^Page 2/);
        const pageTwo = await displayed();
        await failViewerTimeout();
        const [toggleResponse, blockedView] = await Promise.all([
            page.waitForResponse(response => response.url().includes("/toggle/")),
            viewerResponse(504),
            group.press("Enter")
        ]);
        assert.equal(toggleResponse.status(), 200);
        const { viewerUrl } = await toggleResponse.json();
        assert.equal(blockedView.url(), new URL(viewerUrl, page.url()).href);
        await stale(pageTwo, viewerTimeoutFailed);
        const beforeReload = mutations();
        await failViewerCapacity();
        const [capacityView] = await Promise.all([viewerResponse(429), reload.click()]);
        assert.equal(capacityView.url(), blockedView.url());
        await stale(pageTwo, viewerCapacityFailed);
        await failImage(502);
        await reload.click();
        await stale(pageTwo);
        await retryPublishedPage();
        assert.equal(await displayed(), viewerUrl);
        assert.deepEqual(mutations(), beforeReload);
        assert.equal(await group.getAttribute("aria-expanded"), "true");
        assert.equal(mutations().filter(path => path.includes("/toggle/")).length, 1);

        // A lost mutation reply needs one synchronize. If its viewer fails, retry that published revision.
        await page.route("**/toggle/*", async route => { await route.fetch(); await route.abort(); }, { times: 1 });
        await group.press("Enter");
        await reload.waitFor();
        await failViewerDocument();
        await reload.click();
        await viewerDocumentFailed();
        await retryPublishedPage();
        assert.equal(await group.getAttribute("aria-expanded"), "false");
        assert.equal(mutations().filter(path => path.includes("/toggle/")).length, 2);
        assert.equal(mutations().filter(path => path.endsWith("/synchronize")).length, 1);

        const restored = await displayed();
        const commits = posts.filter(path => path.endsWith("/commit")).length;
        await failImage(404);
        await page.reload();
        await imageFailed();
        assert.equal(await page.locator("#viewer").isHidden(), true);
        await reload.click();
        await status("Report output synchronized.");
        assert.equal(await displayed(), restored);
        assert.equal(runs(), 2);
        assert.equal(posts.filter(path => path.endsWith("/commit")).length, commits);

        // Hold one real response while Cancel removes the staged frame and the pending session.
        const held = Promise.withResolvers();
        const requested = Promise.withResolvers();
        await stageStream(async route => {
            requested.resolve(); await held.promise; await route.continue().catch(() => {});
        });
        try {
            await run.click();
            await requested.promise;
            const pendingUrl = await page.locator(".frame-staging").getAttribute("src");
            await page.getByRole("button", { name: "Cancel request" }).click();
            await status("Request cancelled. Select View report to try again.");
            assert.equal(await displayed(), restored);
            assert.equal((await context.request.get(pendingUrl)).status(), 404);
            assert.equal(await page.locator(".frame-staging").count(), 0);
        } finally { held.resolve(); }

        // Let the old frame's decoder resolve only after a newer run has been displayed.
        const decoding = Promise.withResolvers();
        const releaseStream = Promise.withResolvers();
        await stageStream(async route => {
            decoding.resolve(); await releaseStream.promise; await route.continue();
        });
        await page.locator("#first").click();
        await decoding.promise;
        await page.locator(".frame-staging").evaluate(frame => {
            const gate = Promise.withResolvers();
            const prototype = frame.contentWindow.HTMLImageElement.prototype;
            const decode = prototype.decode;
            prototype.decode = async function () {
                await decode.call(this);
                window.oldChartDecoding = true;
                await gate.promise;
            };
            window.finishOldCharts = gate.resolve;
        });
        releaseStream.resolve();
        await page.waitForFunction(() => window.oldChartDecoding);
        await run.click();
        await status("Report loaded.");
        const newest = await displayed();
        assert.notEqual(newest, restored);
        await page.evaluate(() => { window.finishOldCharts(); });
        assert.equal(await displayed(), newest);
        assert.equal(await page.locator(".frame-staging").count(), 0);
        assert.equal(await page.locator("#status").getAttribute("aria-live"), "polite");
        await page.getByRole("button", { name: "Close", exact: true }).click();
        await page.waitForURL(/\/\?folder=/);
    } finally {
        page.off("response", record);
        page.off("request", trackPost);
        await page.unroute(streamPath, interceptStream);
    }
};
