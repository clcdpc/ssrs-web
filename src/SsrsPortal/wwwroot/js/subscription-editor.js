"use strict";
(() => {
    const { api, message } = window.portalSubscriptions;
    const inputs = window.portalSubscriptionInputs;
    const field = name => document.getElementById("subscription-" + name);
    const editor = field("editor"), form = field("form"), settings = field("settings");
    const status = field("status"), retry = field("retry-inputs"), host = field("parameter-host");
    const save = field("save"), cancel = field("cancel");
    const { key, reportName, reportPath, reportUrl } = editor.dataset;
    const edit = editor.dataset.editing === "true";
    try {
        if (!edit && sessionStorage.getItem("subscribeFromReport") === key) {
            history.replaceState({ fromReport: true }, "");
            sessionStorage.removeItem("subscribeFromReport");
        }
    } catch { /* Direct navigation and blocked storage use the canonical report. */ }
    const lifetime = new AbortController();
    const addresses = name => field(name).value.split(/[,;\r\n]+/).map(value => value.trim()).filter(Boolean);
    const recipients = () => ({ to: addresses("to"), cc: addresses("cc"), bcc: addresses("bcc") });
    const method = field("delivery"), format = field("format");
    const describeDelivery = () => {
        const count = new Set(Object.values(recipients()).flat().map(address => address.toLowerCase())).size;
        const label = method.value === "link" ? "Report link" : format.value.toUpperCase() + " attachment" + (method.value === "both" ? " and link" : "");
        return label + " · " + count + (count === 1 ? " recipient" : " recipients");
    };
    const deliveryState = () => {
        format.hidden = format.disabled = method.value === "link";
        document.getElementById("delivery-help").textContent = [
            method.value !== "link" && "Attachments can be opened without signing in.",
            method.value !== "attachment" && "Report links require authorized portal access and run fresh data."
        ].filter(Boolean).join(" ");
    };
    const optional = (name, visible) => {
        field("add-" + name).hidden = visible;
        document.getElementById(name + "-row").hidden = field(name).disabled = !visible;
        if (!visible) { field(name).value = ""; }
    };
    for (const name of ["cc", "bcc"]) {
        field("add-" + name).addEventListener("click", () => { optional(name, true); field(name).focus(); });
        field("remove-" + name).addEventListener("click", () => {
            optional(name, false);
            field("add-" + name).focus();
            schedule.delivery();
        });
    }
    method.addEventListener("change", deliveryState);
    for (const control of [method, format, field("to"), field("cc"), field("bcc")]) {
        control.addEventListener("input", () => schedule.delivery());
    }

    let editing, schedule, baseline, saving = false, saved = false, loading = false;
    let inputState = { busy: true };
    const configuration = () => ({ name: field("name").value.trim(), reportPath, recipients: recipients(),
        delivery: method.value, format: format.value, schedule: schedule.schedule() });
    const signature = () => JSON.stringify([configuration(), inputs.signature()]);
    window.addEventListener("beforeunload", event => {
        if (!saved && baseline && (saving || signature() !== baseline)) {
            event.preventDefault();
            event.returnValue = true;
        }
    });
    window.addEventListener("pagehide", () => { lifetime.abort(); baseline = null; });
    cancel.addEventListener("click", () => {
        if (saving) { return; }
        if (!edit && history.state?.fromReport) { history.back(); }
        else { location.replace(edit ? "/subscriptions" : reportUrl); }
    });

    const controls = () => {
        host.setAttribute("aria-busy", String(inputState.busy));
        cancel.disabled = saving;
        retry.disabled = saving || loading || inputState.busy;
        save.disabled = saving || loading || !inputState.loaded || Boolean(inputState.error) || (inputState.busy && !inputState.pending);
    };
    editor.addEventListener("portal:inputs-state", event => {
        inputState = event.detail;
        host.hidden = !host.querySelector(".parameter-field");
        if (inputState.error) {
            retry.hidden = false;
            message(status, inputState.error, true);
        } else if (!inputState.busy && !retry.hidden) {
            retry.hidden = true;
            message(status, "Report inputs updated.");
        }
        controls();
    });
    const load = async () => {
        if (loading) { return; }
        const retrying = !retry.hidden;
        loading = true;
        controls();
        try {
            if (!schedule) {
                const url = edit ? "/api/subscriptions/" + key + "?" + new URLSearchParams({ reportPath }) : "/api/subscriptions/drafts/" + key;
                const data = await api(url, "GET", undefined, lifetime.signal);
                lifetime.signal.throwIfAborted();
                let parameters;
                if (edit) {
                    editing = data;
                    const definition = editing.definition;
                    field("name").value = definition.name;
                    for (const name of ["to", "cc", "bcc"]) { field(name).value = definition.recipients[name].join("; "); }
                    method.value = definition.delivery;
                    format.value = definition.format;
                    parameters = definition.parameters;
                } else {
                    field("name").value = reportName.slice(0, 150);
                    parameters = Object.fromEntries(Object.entries(data.values).map(([name, values]) =>
                        [name, { useDefault: data.defaulted.includes(name), values }]));
                }
                for (const name of ["cc", "bcc"]) { optional(name, Boolean(field(name).value)); }
                deliveryState();
                await inputs.begin(parameters, lifetime.signal, data.fieldErrors);
                lifetime.signal.throwIfAborted();
                schedule = window.subscriptionSchedule(editing, describeDelivery);
            } else { await inputs.retry(); }
            if (inputState.error) { throw new Error(inputState.error); }
            settings.disabled = false;
            baseline ??= signature();
            retry.hidden = true;
            retry.textContent = "Retry report inputs";
            message(status, retrying ? "Report inputs updated." : "");
            if (retrying) { (host.querySelector("[aria-invalid=true]:enabled") || field("name")).focus(); }
        } catch (error) {
            if (lifetime.signal.aborted) { return; }
            inputState = { ...inputState, busy: false, error: error.message };
            retry.hidden = false;
            retry.textContent = schedule ? "Retry report inputs" : "Retry loading subscription";
            message(status, error.message, true);
            status.focus();
        } finally {
            loading = false;
            controls();
        }
    };
    retry.addEventListener("click", load);
    form.addEventListener("submit", async event => {
        event.preventDefault();
        if (save.disabled || !form.reportValidity()) { return; }
        saving = true;
        controls();
        settings.inert = true;
        message(status, "Saving subscription…");
        try {
            const parameters = await inputs.selection();
            const definition = { ...configuration(), parameters };
            await api("/api/subscriptions" + (edit ? "/" + key : ""), edit ? "PUT" : "POST",
                { definition, revision: editing?.revision }, lifetime.signal);
            saved = true;
            try { sessionStorage.setItem("subscriptionSaved", "1"); } catch { /* Storage may be disabled. */ }
            message(status, "Subscription saved.");
            location.replace("/subscriptions");
        } catch (error) {
            if (lifetime.signal.aborted || saved) { return; }
            message(status, error.status || error.message.startsWith("Review ") ? error.message :
                "Saving could not be confirmed. Check My subscriptions before trying again.", true);
            settings.inert = false;
            saving = false;
            controls();
            status.focus();
        }
    });
    load();
})();
