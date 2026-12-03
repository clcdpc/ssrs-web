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

function setting(block, indent, key) {
    // shortcut: accept only the single-line keys used in verify.yml. Use a YAML parser for other key forms.
    const prefix = " ".repeat(indent);
    const field = /^("(?:[^"\\]|\\.)*"|'[^']*'|[\w-]+)[ \t]*:[ \t]*(.*)$/;
    let result;
    for (const line of block.split("\n")) {
        if (!line.startsWith(prefix)) { continue; }
        const entry = line.slice(indent);
        if (!entry || /^[\s#]/.test(entry)) { continue; }
        const match = entry.match(field);
        assert.ok(match, `Unsupported workflow key: ${entry}`);
        const [, spelling, value] = match;
        let name = spelling.replace(/^(['"])(.*)\1$/, "$2");
        if (spelling.startsWith('"')) {
            name = name.replace(/\\(?:x([\da-fA-F]{2})|u([\da-fA-F]{4})|U([\da-fA-F]{8})|.)/g, (escape, byte, unit, point) => {
                const hex = byte ?? unit ?? point;
                return hex ? String.fromCodePoint(Number.parseInt(hex, 16)) : escape;
            });
        }
        if (name === key) { result = value.trim(); }
    }
    return result;
}

const full = "Complete synthetic browser and accessibility suite";
const reportLinks = "Clipboard links at the combined URL byte limit";
const subscriptions = "Subscription UI, delivery doubles and accessibility";
const coldStart = "Cold-start branding and catalog root breadcrumbs through real HTTPS and Razor";
const later = [reportLinks, subscriptions, coldStart];

test("independent browser suites can run after an earlier failure", () => {
    const setup = browserStep("Install locked Playwright Chromium and native dependencies");
    assert.equal(setting(setup, 8, "id"), "chromium");
    assert.equal(setting(setup, 8, "run"), "npx --no-install playwright install --with-deps chromium");
    const orderedSteps = [setup, browserStep(full), ...later.map(browserStep)].map(step => steps.indexOf(step));
    assert.deepEqual(orderedSteps, [...orderedSteps].sort((a, b) => a - b));
    for (const name of later) {
        assert.equal(setting(browserStep(name), 8, "if"),
            "${{ !cancelled() && steps.chromium.outcome == 'success' }}", name);
    }
});

test("a required browser failure still fails the job", () => {
    assert.equal(setting(jobSettings, 4, "continue-on-error") ?? "false", "false", "mock job");
    for (const name of [full, ...later]) {
        assert.equal(setting(browserStep(name), 8, "continue-on-error") ?? "false", "false", name);
    }
});

test("workflow keys decode YAML hexadecimal escapes", () => {
    for (const escape of ["\\x63", "\\u0063", "\\U00000063"]) {
        const block = `        "${escape}ontinue-on-error": true\n`;
        assert.equal(setting(block, 8, "continue-on-error"), "true");
    }
});

test("unsupported YAML key forms fail the workflow check", () => {
    const explicit = '        if: true\n        ? "\\u0063ontinue-on-error"\n        : true\n';
    const tagged = '        !!str continue-on-error: true\n';
    for (const block of [explicit, tagged]) {
        assert.throws(() => setting(block, 8, "if"), /Unsupported workflow key/);
    }
});

test("browser steps invoke the expected runner and suites", () => {
    for (const [name, expected] of [[full, ""], [reportLinks, "report-links"], [subscriptions, "subscriptions"]]) {
        const step = browserStep(name);
        assert.equal(setting(step, 8, "shell"), "pwsh", name);
        assert.equal(setting(step, 8, "run"), "./scripts/Test-Portal.ps1", name);
        const selector = setting(step, 10, "PORTAL_BROWSER_SUITE");
        assert.equal(selector?.replace(/^(['"])(.*)\1$/, "$2"), expected, name);
    }
});

test("cold-start runs the browser project and preserves its exit code", t => {
    const step = browserStep(coldStart);
    assert.equal(setting(step, 8, "shell"), "bash", coldStart);
    const commands = step.match(/^        run: \|\n((?:          [^\n]*\n)+)/m)?.[1];
    assert.ok(commands, "The cold-start step must have a run block");
    assert.ok(commands.split("\n").some(line => line.trim() ===
        "dotnet run --project tests/SsrsPortal.BrowserChecks -c Release --no-build -- . 2>&1 | tee artifacts/browser-runner/branding-breadcrumbs.log"),
        "The cold-start step must run the browser check project");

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
