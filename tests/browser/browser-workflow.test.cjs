"use strict";

const assert = require("node:assert/strict");
const { spawnSync } = require("node:child_process");
const { existsSync, mkdtempSync, readFileSync, realpathSync, rmSync } = require("node:fs");
const os = require("node:os");
const path = require("node:path");
const test = require("node:test");

const workflow = readFileSync(path.join(__dirname, "../../.github/workflows/verify.yml"), "utf8").replace(/\r\n/g, "\n");
const job = workflow.split(/^  (?=\S)/m).find(section => section.startsWith("mock:\n"));
assert.ok(job, "The synthetic verification job must exist");
const [jobSettings, ...steps] = job.split(/^      - /m);

function browserStep(name) {
    const step = steps.find(block => block.startsWith(`name: ${name}\n`));
    assert.ok(step, `Missing workflow step: ${name}`);
    return step;
}

const full = "Complete synthetic browser and accessibility suite";
const coldStart = "Cold-start branding and catalog root breadcrumbs through real HTTPS and Razor";
const later = [
    "Clipboard links at the combined URL byte limit",
    "Subscription UI, delivery doubles and accessibility",
    coldStart
];

test("independent browser suites can run after an earlier failure", () => {
    const setup = browserStep("Install locked Playwright Chromium and native dependencies");
    assert.match(setup, /^        id: chromium$/m);
    const orderedSteps = [setup, browserStep(full), ...later.map(browserStep)].map(step => steps.indexOf(step));
    assert.deepEqual(orderedSteps, [...orderedSteps].sort((a, b) => a - b));
    for (const name of later) {
        assert.equal(browserStep(name).match(/^        if: (.+)$/m)?.[1],
            "${{ !cancelled() && steps.chromium.outcome == 'success' }}", name);
    }
});

test("a required browser failure still fails the job", () => {
    assert.equal(jobSettings.match(/^    continue-on-error: (.+)$/m)?.[1] ?? "false", "false", "mock job");
    for (const name of [full, ...later]) {
        assert.equal(browserStep(name).match(/^        continue-on-error: (.+)$/m)?.[1] ?? "false", "false", name);
    }
});

test("cold-start logging preserves the dotnet exit code", t => {
    const commands = browserStep(coldStart).match(/^        run: \|\n((?:          [^\n]*\n)+)/m)?.[1];
    assert.ok(commands, "The cold-start step must have a run block");

    const temporaryRoot = realpathSync(os.tmpdir());
    const directory = mkdtempSync(path.join(temporaryRoot, "ssrs-cold-start-"));
    t.after(() => {
        assert.equal(path.dirname(directory), temporaryRoot);
        rmSync(directory, { recursive: true, force: true });
    });

    const gitBash = path.join(process.env.ProgramFiles || "C:\\Program Files", "Git", "bin", "bash.exe");
    const bash = process.platform === "win32" && existsSync(gitBash) ? gitBash : "bash";
    const result = spawnSync(bash, ["--noprofile", "--norc", "-e", "-c",
        "set +o pipefail\ndotnet() { echo 'cold-start failed'; return 23; }\n" + commands
    ], { cwd: directory, encoding: "utf8" });
    assert.ifError(result.error);
    assert.equal(result.status, 23, result.stdout + result.stderr);
    assert.equal(readFileSync(path.join(directory, "artifacts/browser-runner/branding-breadcrumbs.log"), "utf8").trim(),
        "cold-start failed");
});
