"use strict";
const assert = require("node:assert/strict");

module.exports = async ({ page, context, lines }) => {
    const inputsReady = () => page.waitForFunction(() => document.querySelector("#parameters")?.getAttribute("aria-busy") === "false");
    const { selectSingle } = require("./single-choice-helpers.cjs")(page, inputsReady);
    await page.goto("/report/Training/Reports/Expandable%20Groups");
    await inputsReady();
    await selectSingle("Behavior", "Chart gallery");
    const responses = new Map();
    const record = response => {
        if (response.url().includes("/streams/")) { responses.set(response.url(), response); }
    };
    page.on("response", record);
    try {
        await page.getByRole("button", { name: "View report", exact: true }).click();
        console.log("WAIT_FOR_CHARTS");
        assert.equal((await lines.next()).value, "CHARTS_QUEUED");
        const catalog = await context.request.get("/api/catalog");
        assert.equal(catalog.status(), 200);
        assert.ok((await catalog.json()).some(entry => entry.name === "Expandable Groups"));
        console.log("RELEASE_CHARTS");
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
        await page.getByRole("button", { name: "Close", exact: true }).click();
        await page.waitForURL(/\/\?folder=/);
    } finally {
        page.off("response", record);
    }
};
