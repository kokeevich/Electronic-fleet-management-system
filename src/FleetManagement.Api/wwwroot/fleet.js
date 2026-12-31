"use strict";
const $ = (s) => document.querySelector(s),
  main = $("#content"),
  root = "/repair-requests";
const esc = (v) =>
  String(v ?? "")
    .replaceAll("&", "&amp;")
    .replaceAll("<", "&lt;")
    .replaceAll(">", "&gt;")
    .replaceAll('"', "&quot;");
const states = {
  New: "Новая",
  InProgress: "В работе",
  Completed: "Выполнена",
  Cancelled: "Отменена",
};
const priorities = {
  Low: "Низкий",
  Normal: "Обычный",
  High: "Высокий",
  Urgent: "Срочный",
};
const tag = (s) => `<span class="tag ${s}">${states[s]}</span>`;
const date = (s) =>
  new Date(s).toLocaleString("ru-RU", {
    dateStyle: "short",
    timeStyle: "short",
  });
const empty = (t) => `<p class="empty">${t}</p>`;
const head = (title, extra = "") =>
  `<div class="head"><h1>${title}</h1>${extra}</div>`;
const box = (title, body, more = "") =>
  `<section class="box"><div class="head"><h2>${title}</h2>${more}</div>${body}</section>`;
const row = (title, sub = "", right = "", url = "") =>
  `<${url ? 'a href="#' + url + '"' : "div"} class="row"><div><b>${esc(title)}</b><small>${esc(sub)}</small></div>${right}</${url ? "a" : "div"}>`;
const select = (name, label, values, current = "", placeholder = "Все") =>
  `<label>${label}<select name="${name}">${placeholder ? `<option value="">${placeholder}</option>` : ""}${Object.entries(
    values,
  )
    .map(
      ([v, t]) =>
        `<option value="${esc(v)}" ${String(current) === v ? "selected" : ""}>${esc(t)}</option>`,
    )
    .join("")}</select></label>`;
let user,
  manager,
  admin,
  observer,
  seq = 0,
  busy = false;
const create = () =>
  manager ? '<a class="btn primary" href="#new">＋ Создать заявку</a>' : "";
async function api(path, method = "GET", body) {
  const headers = {};
  if (method !== "GET") {
    headers["X-CSRF-Token"] = (await api("/auth/csrf")).token;
    headers["Content-Type"] = "application/json";
  }
  let res;
  try {
    res = await fetch("/api" + path, {
      method,
      headers,
      body: JSON.stringify(body),
      cache: "no-store",
      signal: AbortSignal.timeout(15000),
    });
  } catch {
    throw Error(
      "Сервер не отвечает. Проверьте соединение и повторите попытку.",
    );
  }
  if (!res.ok) {
    if (res.status === 401 && path !== "/auth/login") signOut();
    if (res.status === 404)
      throw Object.assign(Error("Запись не найдена или больше недоступна."), {
        status: 404,
      });
    const detail = await res.json().catch(() => null);
    if (detail?.message) throw Error(detail.message);
    const msg = {
      400: "Проверьте поля и обновите страницу.",
      401: "Неверный логин или пароль.",
      403: "Недостаточно прав.",
      404: "Запись не найдена или больше недоступна.",
      409: "Данные изменились или действие недоступно. Обновите страницу.",
      429: "Слишком много попыток. Подождите минуту.",
    };
    throw Error(
      msg[res.status] || "Сервис временно недоступен. Повторите попытку.",
    );
  }
  return res.status === 204 ? null : res.json();
}
function signOut() {
  document.body.classList.remove("messaging");
  stopLive();
  seq++;
  user = null;
  main.replaceChildren();
  $("#person").replaceChildren();
  $("#workspace").hidden = true;
  $("#entry").hidden = false;
  $("#login").reset();
  $("#loginError").textContent = "";
  $("#wait").hidden = true;
  $("#login input").focus();
}
function start(u) {
  user = u;
  admin = u.role === "Администратор";
  manager = admin || u.role === "Диспетчер";
  observer = u.role === "Наблюдатель";
  $("#entry").hidden = true;
  $("#workspace").hidden = false;
  $("#login").reset();
  $("#person").innerHTML =
    esc(u.fullName) + "<small>" + esc(u.role) + "</small>";
  startLive();
  $("nav").innerHTML = menu();
  toggleMenu(false);
  render();
}
function go(hash) {
  if (location.hash === "#" + hash) render();
  else location.hash = hash;
}
function problem(error) {
  if (!user) {
    $("#loginError").textContent = error.message;
    return;
  }
  const alert = $("#error");
  alert.innerHTML =
    esc(error.message) + " <button data-reload>Обновить</button>";
  alert.scrollIntoView({ block: "nearest" });
}
async function action(fn) {
  if (busy) return;
  busy = true;
  $("#wait").hidden = false;
  try {
    await fn();
  } catch (err) {
    problem(err);
  } finally {
    busy = false;
    $("#wait").hidden = true;
  }
}
$("#login").onsubmit = (e) => {
  e.preventDefault();
  $("#loginError").textContent = "";
  const data = Object.fromEntries(new FormData(e.target));
  action(async () => {
    const u = await api("/auth/login", "POST", data);
    if (!location.hash.startsWith("#chat"))
      history.replaceState(null, "", "#home");
    start(u);
  });
};
$("#reveal").onclick = (e) => {
  const input = $(".password input");
  input.type = input.type === "password" ? "text" : "password";
  e.target.textContent = input.type === "password" ? "Показать" : "Скрыть";
};
$("#logout").onclick = () =>
  action(async () => {
    await api("/auth/logout", "POST");
    signOut();
  });
function connection() {
  $("#connection").hidden = navigator.onLine;
}
window.addEventListener("offline", connection);
window.addEventListener("online", connection);
connection();
async function vehicles() {
  const first = await api("/vehicles?size=100");
  const cars = first.items;
  for (let i = 2; i <= Math.ceil(first.total / 100); i++)
    cars.push(...(await api("/vehicles?size=100&page=" + i)).items);
  return Object.fromEntries(cars.map((c) => [c.vehicleId, c]));
}
const carName = (c) =>
  c ? c.brand + " " + c.model + " · " + c.licensePlate : "Нет данных";
const mechanicNames = async () =>
  Object.fromEntries(
    (await api(root + "/mechanics")).map((x) => [
      x.userId,
      x.lastName + " " + x.firstName,
    ]),
  );
const carNames = (cars) =>
  Object.fromEntries(Object.values(cars).map((c) => [c.vehicleId, carName(c)]));
const requests = (items, cars) =>
  items
    .map((r) =>
      row(
        "№ " + r.requestId + " · " + r.title,
        carName(cars[r.vehicleId]) + " · " + date(r.updatedAtUtc),
        `<span class="requestState">${badgeContent(r)}</span>`,
        "request/" + r.requestId,
      ),
    )
    .join("") || empty("Заявок пока нет");
const notices = (items) =>
  items
    .map((n) =>
      row(
        n.title,
        n.message,
        `<span class="tag ${n.overdue ? "danger" : ""}">${esc(n.badge)}</span>`,
        n.vehicleId ? "car/" + n.vehicleId : "",
      ),
    )
    .join("") || empty("Нет ближайших событий");
async function home() {
  const [cars, repairs, events] = await Promise.all([
    vehicles(),
    observer ? null : api(root + "?size=5"),
    observer ? [] : api("/notifications"),
  ]);
  const fleet = Object.values(cars);
  const stats = [
    "Всего машин",
    "В эксплуатации",
    "В ремонте",
    "Не используется",
  ]
    .map(
      (t, i) =>
        `<div class="box"><p>${t}</p><strong>${i ? fleet.filter((c) => c.status === t).length : fleet.length}</strong></div>`,
    )
    .join("");
  return (
    head("Обзор автопарка", create()) +
    `<div class="stats">${stats}</div>` +
    (observer
      ? box(
          "Транспорт",
          fleet.slice(0, 6).map(carRow).join(""),
          '<a href="#cars">Весь реестр →</a>',
        )
      : `<div class="grid">${box(admin ? "Последние заявки" : manager ? "Созданные заявки" : "Назначенные мне", requests(repairs.items, cars), '<a href="#requests">Все заявки →</a>')}${box("Уведомления", notices(events.slice(0, 4)), '<a href="#notices">Все →</a>')}</div>`)
  );
}
function carRow(c) {
  return row(
    carName(c),
    c.yearOfManufacture + " г. · " + c.mileage.toLocaleString("ru-RU") + " км",
    `<span class="tag">${esc(c.status)}</span>`,
    "car/" + c.vehicleId,
  );
}
function pager(route, q, data) {
  const link = (page, t) => {
    const copy = new URLSearchParams(q);
    copy.set("page", page);
    return `<a class="btn" href="#${route}?${esc(copy)}">${t}</a>`;
  };
  return `<div class="pager">${data.page > 1 ? link(data.page - 1, "← Назад") : ""}<p>Всего: ${data.total} · Стр. ${data.page}</p>${data.page * data.size < data.total ? link(data.page + 1, "Далее →") : ""}</div>`;
}
async function list(route, q) {
  const carsMode = route === "cars";
  q.set("size", 10);
  const [data, cars, people] = await Promise.all([
    api((carsMode ? "/vehicles" : root) + "?" + q),
    carsMode ? null : vehicles(),
    !carsMode && manager ? mechanicNames() : {},
  ]);
  const filters = carsMode
    ? `<label>Поиск транспорта<input name="search" maxlength="100" placeholder="Марка, модель, номер или VIN" value="${esc(q.get("search"))}"></label>` +
      select(
        "status",
        "Состояние",
        Object.fromEntries(
          ["В эксплуатации", "В ремонте", "Не используется"].map((x) => [x, x]),
        ),
        q.get("status"),
      )
    : select("status", "Статус", states, q.get("status")) +
      select("vehicleId", "Автомобиль", carNames(cars), q.get("vehicleId")) +
      (manager
        ? select(
            "assignedMechanicUserId",
            "Механик",
            people,
            q.get("assignedMechanicUserId"),
          )
        : "");
  return (
    head(
      carsMode ? "Транспорт" : "Заявки на ремонт",
      carsMode ? (manager ? editLink("Vehicles") : "") : create(),
    ) +
    `<section class="box"><form class="filters" data-list="${route}">${filters}<button class="primary">Найти</button><a class="btn" href="#${route}">Сбросить</a></form>${!data.items.length ? empty("По этим условиям ничего не найдено") : carsMode ? data.items.map(carRow).join("") : requests(data.items, cars)}${pager(route, q, data)}</section>`
  );
}
async function vehicle(id) {
  const path = "/vehicles/" + id;
  const [c, h] = await Promise.all([api(path), api(path + "/history")]);
  return (
    '<a href="#cars">← Транспорт</a>' +
    head(
      esc(carName(c)),
      manager
        ? `<a href="#new?vehicleId=${id}" class="btn primary">＋ Создать заявку</a>`
        : "",
    ) +
    (manager ? editLink("Vehicles", id) : "") +
    box(
      "Карточка автомобиля",
      row(
        c.status,
        c.yearOfManufacture +
          " г. · " +
          c.mileage +
          " км · VIN " +
          (c.vinNumber || "не указан"),
      ),
    ) +
    box(
      "ТО и ремонт",
      h.maintenance
        .map((w) =>
          row(
            w.workType + " · " + w.workDate,
            (w.description || "") + " · " + w.mileage + " км",
            w.cost + " ₽",
          ),
        )
        .join("") || empty("Нет работ"),
    ) +
    box(
      "Закрепления",
      h.assignments
        .map((a) =>
          row(
            a.lastName + " " + a.firstName,
            a.startDate + " — " + (a.endDate || "по настоящее время"),
          ),
        )
        .join("") || empty("Нет закреплений"),
    ) +
    box(
      "Документы",
      h.documents
        .map((d) =>
          row(
            d.documentType + " · " + d.documentNumber,
            "Выдан " +
              d.issueDate +
              " · " +
              (d.expiryDate ? "до " + d.expiryDate : "бессрочно"),
          ),
        )
        .join("") || empty("Нет документов"),
    )
  );
}
async function compose(q) {
  const [cars, people] = await Promise.all([vehicles(), mechanicNames()]);
  return (
    '<a href="#requests">← Заявки</a>' +
    head("Новая заявка") +
    `<form id="create" class="box formgrid">
    ${select("vehicleId", "Автомобиль", carNames(cars), q.get("vehicleId"), "Выберите автомобиль").replace("<select", "<select required")}
    ${select("priority", "Приоритет", priorities, "Normal", "")}
    <label class="full">Заголовок<input name="title" maxlength="160" required placeholder="Например, проверить тормоза"></label>
    <label class="full">Описание<textarea name="description" rows="4" maxlength="4000" required placeholder="Что произошло и когда?"></textarea></label>
    ${select("assignedMechanicUserId", "Механик", people, "", "Назначить позже")}
    <div class="full"><button class="primary">Создать заявку</button></div></form>`
  );
}
async function request(id) {
  const url = root + "/" + id;
  const [r, h, people] = await Promise.all([
    api(url),
    api(url + "/history"),
    manager ? mechanicNames() : {},
  ]);
  const c = await api("/vehicles/" + r.vehicleId);
  const open = !r.closedAtUtc,
    fresh = r.status === "New";
  let actions = "";
  if (open && r.assignedMechanicUserId && (admin || !manager))
    actions = `<button class="primary" data-status="${fresh ? "InProgress" : "Completed"}">${fresh ? "Взять в работу" : "Завершить работу"}</button>`;
  if (open && (admin || (manager && fresh)))
    actions +=
      '<button class="danger" data-status="Cancelled">Отменить заявку</button>';
  const mechanic = r.assignedMechanicUserId
    ? manager
      ? people[r.assignedMechanicUserId] || "Исполнитель недоступен"
      : "Вы"
    : "Не назначен";
  const assign =
    manager && open
      ? `<form id="assign">${select("assignedMechanicUserId", "Исполнитель", people, r.assignedMechanicUserId, fresh ? "Не назначен" : "Выберите механика")}<div class="actions"><button>Сохранить назначение</button></div></form>`
      : row("Исполнитель", mechanic);
  return `<a href="#requests">← Заявки</a>${head("Заявка № " + id, tag(r.status))}
    <div class="grid" id="card" data-id="${id}" data-version="${esc(r.version)}">
    <div>${box(
      esc(r.title),
      `<p class="details">${esc(r.description)}</p>` +
        row(carName(c), "Автомобиль", "→", "car/" + r.vehicleId) +
        row("Приоритет", priorities[r.priority]) +
        row("Создана", date(r.createdAtUtc)) +
        (r.closedAtUtc ? row("Закрыта", date(r.closedAtUtc)) : "") +
        `<div class="actions">${actions}${chatLink("chat/request/" + id, "Чат заявки" + (r.unread ? " · " + r.unread : ""))}</div>`,
    )} </div>
    <div>${box("Назначение", assign)}${box("История статусов", h.map((x) => row(states[x.newStatus], date(x.changedAtUtc) + " · Сотрудник № " + x.changedByUserId)).join(""))}</div></div>`;
}
async function render() {
  if (!user) return;
  room = null;
  const turn = ++seq;
  const [part, params] = location.hash.slice(1).split("?"),
    [route, id] = part.split("/"),
    q = new URLSearchParams(params);
  const section =
    route === "edit"
      ? id === "Vehicles"
        ? "cars"
        : id
      : route === "car"
        ? "cars"
        : ["new", "request"].includes(route)
          ? "requests"
          : route || "home";
  document
    .querySelectorAll("nav a")
    .forEach((a) =>
      a.hash === "#" + section
        ? a.setAttribute("aria-current", "page")
        : a.removeAttribute("aria-current"),
    );
  main.innerHTML =
    '<div role="alert" id="error"></div><div id="view">Загрузка…</div>';
  main.focus();
  window.scrollTo(0, 0);
  try {
    let html;
    document.body.classList.toggle("messaging", route === "chat" && !observer);
    if (route === "chat" && !observer)
      html = await inbox(id, part.split("/")[2]);
    else if (Object.hasOwn(catalogs, route)) html = await catalog(route, q);
    else if (route === "reports" && !observer) html = await reports(q);
    else if (route === "edit") html = await editor(id, part.split("/")[2]);
    else if (route === "cars" || (route === "requests" && !observer))
      html = await list(route, q);
    else if (route === "car" && /^\d+$/.test(id)) html = await vehicle(id);
    else if (route === "request" && !observer && /^\d+$/.test(id))
      html = await request(id);
    else if (route === "new" && manager) html = await compose(q);
    else if (route === "notices" && !observer)
      html =
        head("Уведомления") +
        box("Сроки и обслуживание", notices(await api("/notifications")));
    else html = await home();
    if (turn === seq) {
      $("#view").innerHTML = html;
      attachChat();
    }
  } catch (error) {
    if (turn === seq) {
      $("#view").replaceChildren();
      document.body.classList.remove("messaging");
      problem(error);
    }
  }
}
main.onsubmit = (e) => {
  e.preventDefault();
  const f = e.target,
    data = Object.fromEntries(new FormData(f));
  if (f.id === "edit") return saveRecord(f, false);
  if (f.id === "resetPassword")
    return action(async () => {
      await api("/catalog/Users/" + f.dataset.id + "/password", "POST", data);
      go("Users");
    });
  if (f.dataset.list) {
    const q = new URLSearchParams(
      Object.entries(data).filter(([, v]) => v.trim()),
    );
    go(f.dataset.list + (q.size ? "?" + q : ""));
    return;
  }
  data.assignedMechanicUserId = Number(data.assignedMechanicUserId) || null;
  if (f.id === "create") {
    data.vehicleId = Number(data.vehicleId);
    action(async () => {
      const r = await api(root, "POST", data);
      go("request/" + r.requestId);
    });
  } else if (f.id === "assign") update("assignment", data);
};
function update(path, data) {
  const { id, version } = $("#card").dataset;
  action(async () => {
    await api(root + "/" + id + "/" + path, "PATCH", { ...data, version });
    await render();
  });
}
main.onclick = (e) => {
  if (e.target.hasAttribute("data-reload")) render();
  const status = e.target.dataset.status;
  if (status && (status !== "Cancelled" || confirm("Отменить эту заявку?")))
    update("status", { status });
};
window.addEventListener("hashchange", render);
window.addEventListener("DOMContentLoaded", () =>
  api("/auth/me")
    .then(start)
    .catch((err) => {
      signOut();
      if (err.message !== "Неверный логин или пароль.") problem(err);
    }),
);
