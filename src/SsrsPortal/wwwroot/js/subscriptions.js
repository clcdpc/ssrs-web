"use strict";
(() => {
    const node = (tag, text, className) => { const element = document.createElement(tag); if (text != null) { element.textContent = text; } if (className) { element.className = className; } return element; };
    let csrf;
    const api = async (url, method = "GET", body, signal) => {
        if (method !== "GET" && !csrf) { csrf = (await api("/api/csrf", "GET", undefined, signal)).token; }
        const response = await fetch(url, { method, credentials: "same-origin", cache: "no-store", signal,
            headers: method === "GET" ? {} : { "Content-Type": "application/json", RequestVerificationToken: csrf }, body: body === undefined ? undefined : JSON.stringify(body) });
        if (!response.ok) {
            let message = response.status === 401 || response.status === 403 ? "Your staff sign-in is unavailable. Sign in again." : "The request failed. Try again.";
            try { const problem = await response.json(); if (problem.message) { message = problem.message; } } catch { /* Retain a safe message. */ }
            const error = new Error(message); error.status = response.status; throw error;
        }
        return response.status === 204 ? null : response.json();
    };
    const eastern = new Intl.DateTimeFormat("en-US", { timeZone: "America/New_York",
        weekday: "short", month: "short", day: "numeric", year: "numeric", hour: "numeric", minute: "2-digit" });
    const date = value => value ? eastern.format(new Date(value)) + " ET" : "—";
    const calendarDate = new Intl.DateTimeFormat("en-US", { timeZone: "America/New_York", dateStyle: "medium" });
    const days = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];
    const recurrence = schedule => {
        const every = schedule.every || 1;
        return schedule.kind === "once" ? "Once on " + calendarDate.format(new Date(schedule.startLocal.slice(0, 10) + "T12:00:00Z"))
            : schedule.kind === "interval" ? "Every " + every + " minutes (elapsed time)"
            : schedule.kind === "daily" ? (every === 1 ? "Daily" : "Every " + every + " days")
            : schedule.kind === "weekly" ? "Every " + every + " week" + (every === 1 ? "" : "s") + " on " + (schedule.weekdays || []).map(d => days[d]).join(", ")
            : schedule.kind === "monthDays" ? "Every " + every + " month" + (every === 1 ? "" : "s") + (schedule.monthDays?.length > 1 ? " on days " : " on day ") + (schedule.monthDays || []).join(", ")
            : schedule.kind === "monthWeekday" ? "Every " + every + " month" + (every === 1 ? "" : "s") + ": " + ({ 1: "first", 2: "second", 3: "third", 4: "fourth", "-1": "last" })[schedule.week] + " " + days[schedule.weekday]
            : "Cron " + schedule.cron;
    };
    const scheduleText = schedule => {
        const hour = Number(schedule.startLocal.slice(11, 13));
        const time = (hour % 12 || 12) + schedule.startLocal.slice(13, 16) + (hour < 12 ? " AM" : " PM");
        return recurrence(schedule) + (schedule.kind === "cron" || schedule.kind === "interval" ? "" : " at " + time) + " ET";
    };
    const reportUrl = path => "/report/" + path.slice(1).split("/").map(encodeURIComponent).join("/");
    const statusText = status => ({ Delivered: "Accepted by Postmark", Failed: "Failed before delivery", Unknown: "Delivery outcome unknown", Skipped: "Cancelled / skipped" })[status] || status || "Not run yet";
    const message = (target, text, error = false) => { target.textContent = text; target.classList.toggle("error", error); target.setAttribute("role", error ? "alert" : "status"); };
    window.portalSubscriptions = { api, date, recurrence, message };

    const management = document.getElementById("my-subscriptions");
    if (management) {
        let saved;
        try {
            saved = sessionStorage.getItem("subscriptionSaved");
            sessionStorage.removeItem("subscriptionSaved");
        } catch { /* Storage may be disabled. */ }
        if (saved) {
            const success = document.getElementById("subscription-success");
            success.textContent = "Subscription saved.";
            success.focus();
        }
        const rows = document.getElementById("subscriptions-rows"), status = document.getElementById("subscriptions-status");
        const filter = document.getElementById("subscriptions-filter"), state = document.getElementById("subscriptions-state"), sort = document.getElementById("subscriptions-sort");
        const history = document.getElementById("subscription-history"); let subscriptions = [], loadPromise, historyController;
        const historyFor = async subscription => {
            historyController?.abort(); const controller = new AbortController(); historyController = controller;
            history.showModal(); const target = document.getElementById("history-rows"), notice = document.getElementById("history-status");
            target.replaceChildren(); message(notice, "Loading history for " + subscription.definition.name + "…");
            try {
                const items = await api("/api/subscriptions/" + subscription.id + "/history", "GET", undefined, controller.signal);
                if (historyController !== controller || !history.open) { return; }
                for (const item of items) {
                    const diagnostic = item.diagnostic === "recipient-limit-exceeded"
                        ? "Too many recipients. Edit the subscription and reduce the number of unique addresses across To, Cc and Bcc."
                        : item.diagnostic || "—";
                    const row = node("tr"); row.append(node("td", date(item.occurrenceUtc)), node("td", statusText(item.status)), node("td", item.attempts),
                        node("td", diagnostic + (item.providerMessageId ? " · Message ID: " + item.providerMessageId : ""))); target.append(row);
                    row.setAttribute("role", "row");
                    [...row.children].forEach((cell, index) => { cell.setAttribute("role", "cell"); cell.dataset.label = ["Scheduled", "Outcome", "Attempts", "Details"][index]; });
                }
                message(notice, items.some(item => item.status === "Unknown") ? "Unknown delivery is never automatically resent. Ask an administrator to inspect provider activity." : items.length ? "Most recent " + items.length + " occurrences. All times Eastern." : "No executions yet.");
            } catch (error) { if (historyController === controller && history.open && error.name !== "AbortError") { message(notice, error.message, true); } }
        };
        const render = () => {
            const query = filter.value.toLowerCase();
            const filtered = subscriptions.filter(item => (state.value === "all" || item.enabled === (state.value === "enabled")) &&
                [item.definition.name, item.definition.reportPath, ...Object.values(item.definition.recipients).flat()].some(value => value.toLowerCase().includes(query)));
            filtered.sort((a, b) => sort.value === "next" ? (a.nextDueUtc ? Date.parse(a.nextDueUtc) : Infinity) - (b.nextDueUtc ? Date.parse(b.nextDueUtc) : Infinity)
                : sort.value === "name" ? a.definition.name.localeCompare(b.definition.name) : sort.value === "report" ? a.definition.reportPath.localeCompare(b.definition.reportPath) : (a.lastStatus || "").localeCompare(b.lastStatus || ""));
            rows.replaceChildren();
            for (const item of filtered) {
                const definition = item.definition, row = node("tr"); row.dataset.id = item.id;
                const title = node("td"), report = node("a", definition.reportPath.split("/").pop()); report.href = reportUrl(definition.reportPath);
                title.append(node("strong", definition.name), report);
                const recurrence = node("td"); recurrence.append(node("span", scheduleText(definition.schedule)), node("small", "Next: " + date(item.nextDueUtc)));
                const delivery = node("td"); delivery.append(node("span", ({ link: "Report link", attachment: "Attachment", both: "Attachment and link" })[definition.delivery] + (definition.delivery === "link" ? "" : " · " + definition.format.toUpperCase())));
                for (const name of ["to", "cc", "bcc"]) { if (definition.recipients[name].length) { delivery.append(node("small", name.toUpperCase() + ": " + definition.recipients[name].join(", "))); } }
                const outcome = node("td"); outcome.append(node("span", item.enabled ? "Enabled" : "Paused", item.enabled ? "subscription-enabled" : "subscription-paused"), node("small", statusText(item.lastStatus)));
                const historyButton = node("button", "History", "quiet"); historyButton.type = "button"; historyButton.setAttribute("aria-label", "History for " + definition.name);
                historyButton.addEventListener("click", () => historyFor(item)); outcome.append(historyButton);
                const actions = node("td"), group = node("div", null, "subscription-row-actions"), edit = node("a", "Edit");
                edit.href = "/subscriptions/edit/" + item.id; edit.setAttribute("aria-label", "Edit " + definition.name);
                const pause = node("button", item.enabled ? "Pause" : "Resume", "quiet"), remove = node("button", "Delete", "quiet"); pause.type = remove.type = "button";
                for (const [button, label] of [[pause, item.enabled ? "Pause" : "Resume"], [remove, "Delete"]]) { button.setAttribute("aria-label", label + " " + definition.name); }
                const act = async deleting => {
                    if (deleting && !window.confirm('Delete subscription "' + definition.name + '"? Pending deliveries will be cancelled.')) { return; }
                    pause.disabled = remove.disabled = true;
                    try {
                        if (deleting) { await api("/api/subscriptions/" + item.id + "?revision=" + item.revision, "DELETE"); }
                        else { await api("/api/subscriptions/" + item.id + "/state", "POST", { enabled: !item.enabled, revision: item.revision }); }
                        await load(true); message(status, deleting ? "Subscription deleted." : item.enabled ? "Subscription paused." : "Subscription resumed.");
                        (rows.querySelector('tr[data-id="' + item.id + '"] .subscription-row-actions button') || filter).focus();
                    } catch (error) { message(status, error.message, true); status.focus(); }
                    finally { pause.disabled = remove.disabled = false; }
                };
                pause.addEventListener("click", () => act(false)); remove.addEventListener("click", () => act(true)); group.append(edit, pause, remove); actions.append(group);
                const cells = [title, recurrence, delivery, outcome, actions]; row.setAttribute("role", "row");
                cells.forEach((cell, index) => { cell.setAttribute("role", "cell"); cell.dataset.label = ["Subscription / report", "Schedule", "Delivery / recipients", "Status", "Actions"][index]; });
                row.append(...cells); rows.append(row);
            }
            message(status, filtered.length ? filtered.length + " subscription" + (filtered.length === 1 ? "" : "s") + ". All times Eastern." : subscriptions.length ? "No subscriptions match this filter." : "No subscriptions yet. Open a report and select Subscribe.");
        };
        const load = (afterMutation = false) => {
            if (loadPromise) { return afterMutation ? loadPromise.catch(() => {}).then(() => load()) : loadPromise; }
            loadPromise = (async () => {
                management.setAttribute("aria-busy", "true");
                try { subscriptions = await api("/api/subscriptions"); render(); }
                catch (error) { message(status, error.message, true); throw error; }
                finally { loadPromise = null; management.setAttribute("aria-busy", "false"); }
            })();
            return loadPromise;
        };
        filter.addEventListener("input", render); state.addEventListener("change", render); sort.addEventListener("change", render);
        document.getElementById("subscriptions-reload").addEventListener("click", () => load().catch(() => {}));
        document.getElementById("history-close").addEventListener("click", () => { historyController?.abort(); history.close(); });
        history.addEventListener("cancel", () => historyController?.abort());
        load().catch(() => {});
    }
})();
