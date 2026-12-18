"use strict";

const $ = id => document.getElementById(id);
const view = window.chrome?.webview;
const charts = Object.fromEntries([...document.querySelectorAll("[data-chart]")]
    .map(card => [card.dataset.chart, card]));
const palette = getComputedStyle(document.documentElement);
const themeColor = name => palette.getPropertyValue(name).trim();
const colors = {
    background: themeColor("--panel"), grid: themeColor("--line"), text: themeColor("--strong"),
    soft: themeColor("--soft"), mint: themeColor("--accent"), blue: themeColor("--blue"),
    raised: themeColor("--raised"), violet: "#bca4ef", amber: themeColor("--warning")
};
const config = { displayModeBar: false, displaylogo: false, responsive: true, scrollZoom: false };
const number = new Intl.NumberFormat("ru-RU");
const currency = new Intl.NumberFormat("ru-RU", { style: "currency", currency: "RUB" });
const month = new Intl.DateTimeFormat("ru-RU", { month: "short", year: "2-digit", timeZone: "UTC" });
const date = new Intl.DateTimeFormat("ru-RU", { dateStyle: "short", timeZone: "UTC" });
const clock = new Intl.DateTimeFormat("ru-RU", { dateStyle: "short", timeStyle: "medium" });

const rendered = new Set();
let rendering = false;
let exporting = false;
let pending = null;
let dirty = false;
let denied = false;
let dataError = false;
let refreshStatus = "poll";
let lastUpdate = null;

function send(action, extras = {}) {
    view?.postMessage({ action, ...extras });
}

function setStatus(text, error = false) {
    $("status").textContent = text;
    $("status").dataset.error = String(error);
}

function showConnection(mode) {
    $("connection").dataset.state = mode;
    $("connection").textContent = mode === "live" ? "Автообновление включено"
        : mode === "off" ? "Данные недоступны" : "Обновление каждые 30 с";
}

function asDate(iso) { return date.format(new Date(iso + "T00:00:00Z")); }

function escapeLabel(text) {
    return text.replaceAll("&", "&amp;").replaceAll("<", "&lt;").replaceAll(">", "&gt;");
}

function shortLabel(text) {
    const letters = [...text];
    return escapeLabel(letters.length > 23 ? letters.slice(0, 22).join("") + "…" : text);
}

function layout(revision, additions = {}) {
    return {
        paper_bgcolor: colors.background, plot_bgcolor: colors.background, autosize: true,
        margin: { t: 10, r: 12, b: 42, l: 47 }, separators: ", ",
        font: { family: "Segoe UI, Arial, sans-serif", size: 12, color: colors.text },
        hoverlabel: { bgcolor: colors.raised, bordercolor: colors.grid, font: { color: colors.text } },
        showlegend: false, uirevision: revision, ...additions
    };
}

function axis(additions = {}) {
    return { gridcolor: colors.grid, linecolor: colors.grid, zerolinecolor: colors.grid,
        tickfont: { color: colors.soft }, automargin: true, ...additions };
}

function transfersChart(rows, filter) {
    const labels = rows.map(row => month.format(new Date(row.month + "T00:00:00Z")));
    const isLarge = labels.length > 12;
    const steps = isLarge ? Math.ceil(labels.length / 9) : 1;
    const shownMonths = labels.filter((_, n) => n % steps === 0);
    return {
        traces: [{
            type: "scatter", mode: "lines+markers", x: labels, y: rows.map(row => row.count),
            line: { color: colors.mint, width: 3 }, marker: { size: 6 },
            fill: "tozeroy", fillcolor: "rgba(116,215,194,0.12)",
            hovertemplate: "%{x}<br>Переводы: %{y}<extra></extra>"
        }],
        layout: layout("transfers/" + filter.from + "/" + filter.to, {
            xaxis: axis({ tickmode: "array", tickvals: shownMonths, tickangle: labels.length > 8 ? -25 : 0 }),
            yaxis: axis({ rangemode: "tozero", tickformat: "d", dtick: Math.max(1,
                Math.floor(Math.max(...rows.map(row => row.count)) / 5)) })
        })
    };
}

function warehouseChart(warehouse) {
    const values = [warehouse.available, warehouse.empty, warehouse.unknown];
    const labels = ["В наличии", "Нет в наличии", "Остаток неизвестен"];
    return {
        traces: [{
            type: "pie", values, labels, sort: false, hole: .62, textinfo: "percent", textposition: "inside",
            textfont: { color: "#091824", size: 13, weight: 650 },
            marker: { colors: [colors.blue, colors.amber, colors.violet], line: { color: colors.background, width: 2 } },
            hovertemplate: "%{label}<br>%{value} поз. · %{percent}<extra></extra>"
        }],
        layout: layout("warehouse", {
            margin: { t: 9, b: 15, l: 12, r: 12 }, showlegend: true,
            legend: { orientation: "h", x: .5, xanchor: "center", y: -.05, font: { size: 11 } }
        })
    };
}

function suppliersChart(suppliers, product) {
    const offers = [...suppliers.samples].reverse();
    const keys = offers.map((_, n) => String(n));
    const prices = offers.map(offer => offer.price);
    return {
        traces: [{
            type: "bar", orientation: "h", x: prices, y: keys,
            customdata: offers.map(offer => [escapeLabel(offer.name), currency.format(offer.price)]),
            marker: { color: offers.map((_, i) => i === offers.length - 1 ? colors.mint : colors.blue) },
            hovertemplate: "%{customdata[0]}<br>%{customdata[1]}<extra></extra>"
        }],
        layout: layout("suppliers/" + product + "/" + offers.map(o => o.name).join("|"), {
            margin: { t: 12, r: 18, b: 49, l: 135 }, bargap: .39,
            xaxis: axis({ title: { text: "₽ за " + escapeLabel(suppliers.unit ?? "ед.") }, rangemode: "tozero", tickformat: ",~f" }),
            yaxis: axis({ tickmode: "array", tickvals: keys, ticktext: offers.map(o => shortLabel(o.name)) })
        })
    };
}

function pricesChart(prices) {
    const drinks = [...prices.samples].reverse();
    const keys = drinks.map((_, n) => String(n));
    const series = (label, field, color) => ({
        type: "bar", orientation: "h", x: drinks.map(drink => drink[field]), y: keys,
        customdata: drinks.map(drink => [escapeLabel(drink.name), currency.format(drink[field])]),
        name: label, marker: { color },
        hovertemplate: "%{customdata[0]}<br>" + label + ": %{customdata[1]}<extra></extra>"
    });
    return {
        traces: [series("Себестоимость", "cost", colors.blue), series("Цена", "price", colors.mint)],
        layout: layout("prices/" + drinks.map(drink => drink.name).join("|"), {
            showlegend: true, barmode: "group", bargap: .29,
            legend: { orientation: "h", x: .03, y: 1.18, font: { size: 11 } },
            margin: { t: 40, r: 16, b: 50, l: 136 },
            xaxis: axis({ title: { text: "₽ за порцию" }, rangemode: "tozero", tickformat: ",~f" }),
            yaxis: axis({ tickmode: "array", tickvals: keys, ticktext: drinks.map(d => shortLabel(d.name)) })
        })
    };
}

function metric(title, value, note) {
    const card = document.createElement("article");
    card.className = "metric";
    for (const [className, text] of [["metric-title", title], ["metric-value", value], ["metric-note", note]]) {
        const node = document.createElement("p");
        node.className = className;
        node.textContent = text;
        card.append(node);
    }
    return card;
}

function renderMetrics({ warehouse, prices, suppliers, transfers }) {
    const cards = [];
    if (warehouse) cards.push(metric("Товары в наличии", number.format(warehouse.available),
        "Из " + number.format(warehouse.available + warehouse.empty + warehouse.unknown) + " позиций на складе"));
    if (prices) cards.push(metric("Средняя цена напитка", prices.average === null ? "—" : currency.format(prices.average),
        "Рассчитано позиций: " + number.format(prices.count)));
    if (suppliers) cards.push(metric("Поставщики товара", number.format(suppliers.count), "По выбранному товару"));
    if (transfers) cards.push(metric("Кадровые переводы",
        number.format(transfers.reduce((sum, item) => sum + item.count, 0)), "За выбранный период"));
    $("metrics").replaceChildren(...cards);
    $("metrics").hidden = cards.length === 0;
}

function renderFilters(snapshot) {
    const hasPeriod = snapshot.transfers !== null;
    const hasSuppliers = snapshot.suppliers !== null;
    $("period-filter").hidden = !hasPeriod;
    $("product-filter").hidden = !hasSuppliers;
    $("apply").hidden = $("reset").hidden = !hasPeriod && !hasSuppliers;
    if (hasPeriod && !dirty) {
        $("from-date").value = snapshot.filters.from ?? "";
        $("to-date").value = snapshot.filters.to ?? "";
    }
    if (hasSuppliers) {
        const select = $("product");
        const selected = dirty ? select.value : snapshot.filters.product;
        const names = snapshot.suppliers.products;
        if (names.length !== select.options.length || names.some((name, i) => select.options[i].value !== name)) {
            select.replaceChildren(...names.map(name => new Option(name, name)));
        }
        select.value = names.includes(selected) ? selected : (names[0] ?? "");
        select.disabled = names.length === 0;
    }
}

async function renderChart(key, data, emptyMessage) {
    const card = charts[key];
    const chart = card.querySelector(".chart");
    const empty = card.querySelector(".empty");
    chart.hidden = data === null;
    empty.hidden = data !== null;
    empty.textContent = emptyMessage;
    if (data === null) {
        if (rendered.delete(key))
            Plotly.purge(chart);
        return;
    }
    await Plotly.react(chart, data.traces, data.layout, config);
    rendered.add(key);
}

function updateExportButtons() {
    $("dashboard-pdf").disabled = denied || exporting || rendering || rendered.size === 0;
    for (const [key, card] of Object.entries(charts))
        for (const button of card.querySelectorAll("[data-export]"))
            button.disabled = denied || exporting || rendering || !rendered.has(key);
}

async function applySnapshot(message) {
    pending = message;
    if (rendering || exporting)
        return;

    rendering = true;
    updateExportButtons();
    try {
        while (pending && !exporting) {
            const current = pending;
            pending = null;
            denied = false;
            const snapshot = current.data;
            const { warehouse, prices, suppliers, transfers, filters } = snapshot;
            const groups = { transfers, warehouse, suppliers, prices };
            let shown = 0;
            for (const [key, group] of Object.entries(groups)) {
                charts[key].hidden = group === null;
                if (group !== null) shown++;
            }
            $("charts").dataset.count = String(shown);
            $("unavailable").hidden = shown > 0;
            $("unavailable").textContent = "Для этой роли нет доступных показателей.";
            renderFilters(snapshot);
            renderMetrics(snapshot);
            if (transfers) charts.transfers.querySelector("[data-description]").textContent =
                "Переводы по месяцам · " + asDate(filters.from) + " — " + asDate(filters.to);
            if (suppliers) charts.suppliers.querySelector("[data-description]").textContent =
                suppliers.count ? filters.product + " · до 12 лучших предложений" : "Сравнение оптовых предложений";

            await Promise.all([
                renderChart("transfers", transfers ? transfersChart(transfers, filters) : null, "За период нет данных."),
                renderChart("warehouse", warehouse && warehouse.available + warehouse.empty + warehouse.unknown
                    ? warehouseChart(warehouse) : null, "В справочнике ещё нет товаров."),
                renderChart("suppliers", suppliers?.samples.length ? suppliersChart(suppliers, filters.product) : null,
                    "Поставщики пока не добавили оптовые предложения."),
                renderChart("prices", prices?.samples.length ? pricesChart(prices) : null,
                    "Пока нет напитков с рассчитанной ценой.")
            ]);

            if (denied)
                break;
            lastUpdate = new Date(current.updatedAt);
            $("updated-at").textContent = "Данные обновлены " + clock.format(lastUpdate);
            if (dataError) {
                dataError = false;
                setStatus("");
            }
            showConnection(refreshStatus);
        }
    } catch (error) {
        console.error(error);
        setStatus("Не удалось построить график. Попробуй обновить данные.", true);
    } finally {
        rendering = false;
        updateExportButtons();
    }
}

async function exportChart(key, format) {
    if (denied || exporting || rendering)
        return;
    const targets = key === "dashboard" ? Object.keys(charts).filter(id => rendered.has(id)) : [key];
    if (!targets.length || targets.some(id => !rendered.has(id)))
        return;

    exporting = true;
    updateExportButtons();
    setStatus("Подготовка " + format.toUpperCase() + "…");
    try {
        if (format === "png") {
            const data = await chartImage(key);
            send("exportPng", { chart: key, data });
            return;
        }

        const sheet = $("print-sheet");
        sheet.replaceChildren();
        for (const id of targets) {
            const card = charts[id];
            const figure = document.createElement("section");
            figure.className = "print-chart";
            const title = document.createElement("h1");
            title.textContent = card.querySelector("h2").textContent;
            const description = document.createElement("p");
            description.textContent = card.querySelector("[data-description]").textContent;
            const image = new Image();
            image.src = await chartImage(id);
            image.alt = title.textContent;
            await image.decode();
            const footer = document.createElement("footer");
            footer.textContent = "ИС «Бар» · Аналитика · " + clock.format(lastUpdate);
            figure.append(title, description, image, footer);
            sheet.append(figure);
        }
        send("exportPdf", { chart: key });
    } catch (error) {
        console.error(error);
        finishExport("Не удалось подготовить график к сохранению.", true);
    }
}

function chartImage(id) {
    return Plotly.toImage(charts[id].querySelector(".chart"), {
        format: "png", width: 1080, height: 560, scale: 1.5
    });
}

function finishExport(text, error) {
    $("print-sheet").replaceChildren();
    exporting = false;
    setStatus(text, error);
    updateExportButtons();
    if (pending)
        void applySnapshot(pending);
}

$("filters").addEventListener("input", () => { dirty = true; });
$("filters").addEventListener("submit", event => {
    event.preventDefault();
    dirty = false;
    const from = $("from-date").value;
    const to = $("to-date").value;
    if (!$("period-filter").hidden && (!from || !to || from > to)) {
        dirty = true;
        setStatus("Укажи обе даты. Начало периода должно быть не позже конца.", true);
        return;
    }
    setStatus("");
    send("filter", { from: $("period-filter").hidden ? null : from, to: $("period-filter").hidden ? null : to,
        product: $("product-filter").hidden ? null : $("product").value });
});
$("refresh").addEventListener("click", () => { setStatus(""); send("refresh"); });
$("reset").addEventListener("click", () => { dirty = false; setStatus(""); send("reset"); });
$("dashboard-pdf").addEventListener("click", () => void exportChart("dashboard", "pdf"));
for (const [id, card] of Object.entries(charts)) {
    const title = card.querySelector("h2").textContent;
    for (const button of card.querySelectorAll("[data-export]")) {
        button.setAttribute("aria-label", title + " — " + button.textContent);
        button.addEventListener("click", () => void exportChart(id, button.dataset.export));
    }
}

view?.addEventListener("message", event => {
    const message = event.data;
    switch (message.kind) {
        case "appearance":
            if (typeof message.textColor === "string" && /^#[0-9a-f]{6}$/i.test(message.textColor)) {
                document.documentElement.style.setProperty("--strong", message.textColor);
                colors.text = message.textColor;
            }
            break;
        case "snapshot":
            void applySnapshot(message);
            break;
        case "connection":
            refreshStatus = message.status;
            if (!denied)
                showConnection(refreshStatus);
            break;
        case "loading":
            if (!lastUpdate) $("updated-at").textContent = "Загрузка данных…";
            break;
        case "error":
            dataError = true;
            setStatus(message.message, true);
            if (!lastUpdate) $("updated-at").textContent = "Данные ещё не загружены";
            break;
        case "denied":
            denied = true;
            dataError = true;
            pending = null;
            for (const card of Object.values(charts))
                card.hidden = true;
            for (const id of ["metrics", "period-filter", "product-filter", "apply", "reset", "unavailable"])
                $(id).hidden = true;
            updateExportButtons();
            showConnection("off");
            setStatus(message.message, true);
            $("updated-at").textContent = "Данные недоступны";
            break;
        case "exportResult":
            finishExport(message.message, message.error === true);
            break;
    }
});

if (view && typeof Plotly !== "undefined")
    send("ready");
