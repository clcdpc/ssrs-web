"use strict";
window.subscriptionSchedule = (editing, describeDelivery) => {
    const { api, date, recurrence, message } = window.portalSubscriptions;
    const field = name => document.getElementById("schedule-" + name);
    const section = document.querySelector(".subscription-schedule");
    const weekdays = [...section.querySelectorAll("[name=schedule-weekdays]")];
    const kind = field("kind"), every = field("every"), limit = field("limit");
    const summary = field("summary"), details = document.getElementById("delivery-summary");
    const intervals = {
        interval: [5, 10080, "minute", "60"], daily: [1, 366, "day", "1"], weekly: [1, 52, "week", "1"],
        monthDays: [1, 12, "month", "1"], monthWeekday: [1, 12, "month", "1"]
    };
    const saved = editing?.definition.schedule;
    const setDate = (name, value) => {
        field(name).value = value.slice(0, 10);
        field(name + "-time").value = value.slice(11, 16);
    };
    if (saved) {
        kind.value = saved.kind;
        setDate("start", saved.startLocal);
        if (saved.endLocal) { limit.checked = true; setDate("end", saved.endLocal); }
        if (intervals[saved.kind]) { intervals[saved.kind][3] = String(saved.every); }
        if (saved.kind === "weekly") {
            for (const day of weekdays) { day.checked = saved.weekdays.includes(Number(day.value)); }
        }
        if (saved.kind === "monthDays") { field("month-days").value = saved.monthDays.join(", "); }
        if (saved.kind === "monthWeekday") { field("week").value = saved.week; field("weekday").value = saved.weekday; }
        if (saved.kind === "cron") { field("cron").value = saved.cron; }
    }

    const show = (name, visible) => {
        const row = field(name + "-field");
        row.hidden = !visible;
        for (const control of row.querySelectorAll("input,select")) { control.disabled = !visible; }
    };
    const render = () => {
        const frequency = kind.value, recurring = frequency !== "once";
        const interval = intervals[frequency];
        show("every", Boolean(interval));
        if (interval) {
            const [min, max, unit, value] = interval;
            every.min = min;
            every.max = max;
            if (every.value !== value) { every.value = value; }
            field("unit").textContent = unit + (Number(value) === 1 ? "" : "s");
        }
        show("weekdays", frequency === "weekly");
        show("month-days", frequency === "monthDays");
        show("week", frequency === "monthWeekday");
        show("cron", frequency === "cron");
        field("start-label").textContent = recurring ? "Starts" : "Deliver on";
        field("start-time").setAttribute("aria-label", recurring ? "Start time" : "Delivery time");
        show("limit", recurring);
        show("end", recurring && limit.checked);
    };
    const local = name => field(name).value + "T" + field(name + "-time").value + ":00";
    const read = () => {
        const value = { kind: kind.value, timeZone: "America/New_York", startLocal: local("start"),
            endLocal: kind.value !== "once" && limit.checked ? local("end") : null };
        if (intervals[value.kind]) { value.every = Number(every.value); }
        switch (value.kind) {
            case "weekly": value.weekdays = weekdays.filter(day => day.checked).map(day => Number(day.value)); break;
            case "monthDays": value.monthDays = field("month-days").value.split(",").map(day => Number(day.trim())); break;
            case "monthWeekday": value.week = Number(field("week").value); value.weekday = Number(field("weekday").value); break;
            case "cron": value.cron = field("cron").value.trim(); break;
        }
        return value;
    };
    render();
    // Compare only effective settings, as SubscriptionSchedule.SameRecurrence does.
    // Weekdays already come from the fixed Sunday-to-Saturday control order.
    const signature = value => JSON.stringify({ ...value,
        monthDays: value.monthDays && [...new Set(value.monthDays)].sort((a, b) => a - b),
        cron: value.cron?.replace(/ +/g, " ")
    });
    const original = signature(read());
    const schedule = () => {
        const value = read();
        return saved && signature(value) === original ? saved : value;
    };

    let timer, controller, description;
    const delivery = () => { details.textContent = [description, describeDelivery()].filter(Boolean).join(" · "); };
    const cancel = () => { clearTimeout(timer); controller?.abort(); };
    const preview = async () => {
        const value = schedule();
        const current = new AbortController();
        controller = current;
        try {
            const due = value === saved ? editing.nextDueUtc :
                (await api("/api/subscriptions/schedule", "POST", value, current.signal)).nextDueUtc;
            if (current.signal.aborted) { return; }
            const paused = editing && !editing.enabled;
            const prefix = paused ? "Paused. If resumed now · " : "Next delivery · ";
            message(summary, paused && value === saved ? "Paused. No delivery scheduled." : !due ? "No remaining occurrences."
                : prefix + (Date.parse(due) < Date.now() ? "Catch-up for " : "") + date(due));
            description = value.kind === "once" ? "" : recurrence(value);
            delivery();
        } catch (error) {
            if (!current.signal.aborted) { message(summary, error.message, true); }
        }
    };
    section.addEventListener("input", event => {
        cancel();
        if (event.target === every) { intervals[kind.value][3] = every.value; }
        render();
        description = "";
        delivery();
        if (section.querySelector(":invalid")) { message(summary, "Review the schedule fields.", true); return; }
        message(summary, "Calculating next delivery…");
        timer = setTimeout(preview, 150);
    });
    window.addEventListener("pagehide", cancel);
    delivery();
    preview();
    return { schedule, delivery };
};
