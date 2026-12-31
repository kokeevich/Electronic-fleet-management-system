"use strict";
const mobileChat = () => window.innerWidth <= 940 || window.self !== window.top;
function chatLink(path, text) {
  return `<a class="btn primary" data-window href="#${path}">${text}</a>`;
}
document.addEventListener("click", (e) => {
  const a = e.target.closest("a[data-window]");
  if (!a || mobileChat() || e.ctrlKey || e.metaKey) return;
  const win = window.open(
    a.href,
    "fleetMessages",
    "popup,width=1080,height=800,resizable=yes,scrollbars=yes",
  );
  if (win) {
    e.preventDefault();
    win.focus();
  }
});
async function conversations() {
  const [people, first] = await Promise.all([
    api("/direct"),
    api(root + "?size=100"),
  ]);
  const requests = first.items;
  for (let n = 2; n <= Math.ceil(first.total / 100); n++)
    requests.push(...(await api(root + "?size=100&page=" + n)).items);
  return { people, requests };
}
function threads(data, tab, filter = "") {
  const personal = tab === "direct";
  const rows = personal ? data.people : data.requests;
  return (
    rows
      .map((x) => {
        const title = personal ? x.name : "№ " + x.requestId + " · " + x.title;
        const label = personal ? x.role : states[x.status];
        if (!(title + " " + label).toLowerCase().includes(filter.toLowerCase()))
          return "";
        const hash = "#chat/" + tab + "/" + (personal ? x.userId : x.requestId);
        return `<a class="thread" href="${hash}" ${location.hash === hash ? 'aria-current="page"' : ""}><span class="avatar">${esc(personal ? title.slice(0, 1) : "№")}</span><span>${esc(title)}<small>${esc(label)}</small></span>${x.unread ? `<span class="counter">${x.unread}</span>` : ""}</a>`;
      })
      .join("") ||
    empty(
      filter
        ? "Ничего не найдено"
        : personal
          ? "Нет доступных сотрудников"
          : "Нет доступных заявок",
    )
  );
}
function threadList(data, tab) {
  const count = (items) => items.reduce((n, x) => n + x.unread, 0);
  const tabs = [
    ["direct", "Сотрудники", data.people],
    ["request", "Заявки", data.requests],
  ]
    .map(
      ([key, title, items]) =>
        `<a href="#chat/${key}" class="${key === tab ? "active" : ""}">${title} ${count(items) || ""}</a>`,
    )
    .join("");
  return `<div class="threadTabs">${tabs}</div><input id="findThread" type="search" aria-label="Поиск диалогов" placeholder="Поиск по списку"><div id="threadRows">${threads(data, tab)}</div>`;
}
async function inbox(mode, id) {
  const tab = mode === "request" ? "request" : "direct";
  const data = await conversations();
  const selected =
    tab === "direct"
      ? data.people.find((x) => x.userId === Number(id))
      : data.requests.find((x) => x.requestId === Number(id));
  const title = selected
    ? tab === "direct"
      ? selected.name
      : "№ " + selected.requestId + " · " + selected.title
    : "";
  return `<div class="inboxTitle"><a href="#home">← Автопарк</a><h1>Сообщения</h1><small>${esc(user.fullName)}</small></div>
 <div id="inbox" class="${selected ? "opened" : ""}" data-tab="${tab}">
 <aside id="threads">${threadList(data, tab)}</aside>
 ${selected ? `<div id="dialog" data-id="${Number(id)}" data-kind="${tab}"><div class="dialogHead"><a href="#chat/${tab}" aria-label="К диалогам">←</a><div><b>${esc(title)}</b><small>${esc(tab === "direct" ? selected.role : states[selected.status])}</small></div>${tab === "request" ? `<a href="#request/${Number(id)}">К заявке</a>` : ""}</div>${chatMarkup(selected)}</div>` : `<div class="choose"><h2>${id ? "Диалог недоступен" : "Выберите диалог"}</h2><p>Напишите сотруднику или откройте обсуждение заявки.</p></div>`}
 </div>`;
}
document.addEventListener("input", (e) => {
  if (e.target.id !== "findThread") return;
  for (const a of document.querySelectorAll(".thread"))
    a.hidden = !a.textContent
      .toLowerCase()
      .includes(e.target.value.trim().toLowerCase());
});
async function updateInbox() {
  const target = $("#threads");
  if (!target) return;
  try {
    const data = await conversations();
    if (target !== $("#threads")) return;
    const tab = $("#inbox").dataset.tab;
    if (
      room &&
      !(room.direct
        ? data.people.some((p) => p.userId === room.id)
        : data.requests.some((r) => r.requestId === room.id))
    ) {
      go("chat/" + tab);
      return;
    }
    const search = $("#findThread");
    const temp = document.createElement("div");
    temp.innerHTML = threadList(data, tab);
    $(".threadTabs").innerHTML = temp.querySelector(".threadTabs").innerHTML;
    $("#threadRows").innerHTML = threads(data, tab, search.value.trim());
    if (room && !room.direct)
      $("#dialog .dialogHead small").textContent =
        states[data.requests.find((r) => r.requestId === room.id).status];
  } catch {
    /* Retry on next live update. */
  }
}
