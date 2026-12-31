"use strict";
const catalogs = {
  Drivers: "Водители",
  Assignments: "Закрепления",
  Documents: "Документы",
  Maintenance: "ТО и ремонты",
  Parts: "Запчасти",
  WorkParts: "Состав работ",
  Users: "Пользователи",
  Roles: "Роли",
  AuditLog: "Журнал аудита",
};
const adminSections = ["Users", "Roles"];
const catalogPath = "/catalog/";
const statuses = ["В эксплуатации", "В ремонте", "Не используется"];
function menu() {
  const groups = [
    [
      "Рабочее место",
      {
        home: "Обзор",
        ...(!observer
          ? { requests: "Заявки", chat: "Сообщения", notices: "Уведомления" }
          : {}),
      },
    ],
    [
      "Автопарк",
      {
        cars: "Транспорт",
        Drivers: catalogs.Drivers,
        Assignments: catalogs.Assignments,
        Documents: catalogs.Documents,
      },
    ],
    [
      "Обслуживание",
      {
        Maintenance: catalogs.Maintenance,
        Parts: catalogs.Parts,
        WorkParts: catalogs.WorkParts,
      },
    ],
    [
      "Контроль",
      {
        ...(!observer ? { reports: "Отчёты" } : {}),
        AuditLog: catalogs.AuditLog,
        ...(admin ? { Users: catalogs.Users, Roles: catalogs.Roles } : {}),
      },
    ],
  ];
  return groups
    .map(
      ([title, items]) =>
        `<div><small>${title}</small>${Object.entries(items)
          .map(
            ([k, t]) =>
              `<a ${k === "chat" ? "data-window" : ""} href="#${k}">${t}</a>`,
          )
          .join("")}</div>`,
    )
    .join("");
}
function toggleMenu(show) {
  $("nav").classList.toggle("open", show);
  $("#toggle").setAttribute("aria-expanded", String(show));
}
$("#toggle").onclick = () => toggleMenu(!$("nav").classList.contains("open"));
$("nav").onclick = (e) => {
  if (e.target.closest("a")) toggleMenu(false);
};
document.addEventListener("keydown", (e) => {
  if (e.key === "Escape" && $("nav").classList.contains("open")) {
    toggleMenu(false);
    $("#toggle").focus();
  }
});
const editLink = (section, id = 0) =>
  `<a class="btn ${id ? "" : "primary"}" href="#edit/${section}/${id}">${id ? "Изменить" : "＋ Добавить"}</a>`;
function accessButton(a) {
  if (a.userId === user.userId) return "";
  return `<button type="button" data-access="${a.userId}" data-block="${!a.blocked}" data-version="${esc(a.version)}">${a.blocked ? "Разблокировать" : "Заблокировать"}</button>`;
}
async function catalog(section, q) {
  q.set("size", 10);
  const [data, accounts] = await Promise.all([
    api(catalogPath + section + "?" + q),
    section === "Users" ? api("/catalog/Users/access") : [],
  ]);
  const filters = `<form class="filters" data-list="${section}"><label>Поиск<input type="search" name="search" maxlength="150" value="${esc(q.get("search"))}" placeholder="По всем полям"></label>${data.badges.length > 1 ? select("badge", section === "Users" ? "Роль" : section === "AuditLog" ? "Действие" : "Фильтр", Object.fromEntries(data.badges.map((b) => [b, b])), q.get("badge")) : ""}<button class="primary">Найти</button><a class="btn" href="#${section}">Сбросить</a></form>`;
  const items = data.items
    .map((r) => {
      const account = accounts.find((a) => a.userId === r.id);
      return `<article class="row record"><div><b>${esc(r.title)}</b><small>${esc(r.subtitle)}</small>${section === "AuditLog" ? `<details><summary>Посмотреть изменения</summary><p class="details">${esc(r.details)}</p></details>` : `<p>${esc(r.details)}</p>`}</div><span class="tag">${esc(r.badge)}</span>${data.canEdit ? editLink(section, r.id) : ""}${account ? accessButton(account) : ""}</article>`;
    })
    .join("");
  const blocked = accounts.filter((a) => a.blocked);
  return (
    head(
      esc(data.title),
      data.canEdit && section !== "Roles" ? editLink(section) : "",
    ) +
    `<div class="box">${filters}${items || empty("Нет подходящих записей")}${pager(section, q, data)}</div>` +
    (blocked.length
      ? box(
          "Заблокированные аккаунты",
          blocked
            .map((a) => row(a.login, "Вход отключён", accessButton(a)))
            .join(""),
        )
      : "")
  );
}
function inputField(f) {
  const value = f.value ?? "",
    required = f.required ? "required" : "",
    label = esc(f.label);
  const attrs = `name="${esc(f.key)}" ${required}`;
  if (f.isChoice)
    return `<label>${label}<select ${attrs}>${f.required ? '<option value="">Выберите значение</option>' : ""}${f.options.map((o) => `<option value="${esc(o.value)}" ${value === o.value ? "selected" : ""}>${esc(o.label)}</option>`).join("")}</select></label>`;
  const type = f.isDate ? "date" : f.isPassword ? "password" : "text";
  const shown = f.isDate ? value.split(".").reverse().join("-") : value;
  const limit = `maxlength="${f.maxLength || 100}"`;
  if (f.isMultiline)
    return `<label class="full">${label}<textarea ${attrs} ${limit} rows="4">${esc(value)}</textarea></label>`;
  return `<label>${label}<input type="${type}" ${attrs} ${limit} value="${esc(shown)}" ${f.isPassword ? 'autocomplete="new-password"' : ""}>${f.showPasswordHint ? `<small>${esc(f.passwordHint)}</small>` : ""}</label>`;
}
function carFields(data) {
  const fields = {
    licensePlate: "Госномер",
    brand: "Марка",
    model: "Модель",
    yearOfManufacture: "Год выпуска",
    mileage: "Пробег, км",
    status: "Статус",
    vinNumber: "VIN",
  };
  return Object.entries(fields).map(([key, label]) => ({
    key,
    label: label + (key === "vinNumber" ? "" : " *"),
    required: key !== "vinNumber",
    value: data[key],
    isChoice: key === "status",
    options: [...new Set([...statuses, data.status])]
      .filter(Boolean)
      .map((value) => ({ value, label: value })),
  }));
}
async function editor(section, id) {
  if (
    !/^\d+$/.test(id) ||
    !(Object.hasOwn(catalogs, section) || section === "Vehicles")
  )
    throw Error("Некорректная запись.");
  const cars = section === "Vehicles",
    back = cars ? "cars" : section;
  const form = await api(catalogPath + section + "/" + id);
  const fields = cars ? carFields(form.data) : form.fields;
  const title = cars
    ? +id
      ? "Изменение автомобиля"
      : "Новый автомобиль"
    : esc(form.title);
  const canDelete =
    +id && section !== "Roles" && !(section === "Users" && +id === user.userId);
  return (
    `<a href="#${back}">← ${cars ? "Транспорт" : catalogs[section]}</a>${head(title)}
 <form id="edit" class="box formgrid" data-section="${section}" data-id="${id}" data-version="${esc(form.version)}">
 ${fields.map(inputField).join("")}
 <div class="full actions"><button class="primary">Сохранить</button><a href="#${back}" class="btn">Отмена</a>${canDelete ? '<button class="danger" type="button" data-remove>Удалить</button>' : ""}</div></form>` +
    (section === "Users" && +id
      ? box(
          "Сброс пароля",
          `<form id="resetPassword" class="formgrid" data-id="${id}"><label>Новый пароль<input type="password" name="password" required minlength="8" maxlength="128" autocomplete="new-password"></label><label>Подтверждение<input type="password" name="confirmation" required autocomplete="new-password"></label><button>Сменить пароль</button></form>`,
        )
      : "")
  );
}
function saveRecord(f, remove) {
  const { section, id, version } = f.dataset;
  if (
    remove &&
    !confirm("Удалить запись? Восстановить её через кабинет будет нельзя.")
  )
    return;
  const values = Object.fromEntries(new FormData(f));
  f.querySelectorAll("input[type=date]").forEach(
    (x) => (values[x.name] = x.value.split("-").reverse().join(".")),
  );
  action(async () => {
    await api(catalogPath + section + "/" + id, remove ? "DELETE" : "POST", {
      version,
      values: remove ? null : values,
    });
    go(section === "Vehicles" ? "cars" : section);
  });
}
main.addEventListener("click", (e) => {
  const b = e.target;
  if (b.hasAttribute("data-remove")) saveRecord($("#edit"), true);
  if (b.dataset.access && confirm(b.textContent + " пользователя?"))
    action(async () => {
      await api("/catalog/Users/" + b.dataset.access + "/access", "PATCH", {
        version: b.dataset.version,
        blocked: b.dataset.block === "true",
      });
      await render();
    });
});

async function reports(q) {
  const costs = !manager || q.get("kind") === "costs";
  const kind = costs ? "costs" : "fleet";
  const params = new URLSearchParams();
  let filters = "";
  if (costs) {
    const now = new Date();
    const from = q.get("from") || now.getFullYear() + "-01-01",
      to = q.get("to") || now.getFullYear() + "-12-31";
    params.set("from", from);
    params.set("to", to);
    if (q.get("vehicleId")) params.set("vehicleId", q.get("vehicleId"));
    filters =
      `<label>С<input type="date" name="from" required value="${esc(from)}"></label><label>По<input type="date" name="to" required value="${esc(to)}"></label>` +
      select(
        "vehicleId",
        "Автомобиль",
        carNames(await vehicles()),
        q.get("vehicleId"),
      );
  } else {
    if (q.get("status")) params.set("status", q.get("status"));
    filters = select(
      "status",
      "Состояние",
      Object.fromEntries(statuses.map((x) => [x, x])),
      q.get("status"),
    );
  }
  const path = "/catalog/reports/" + kind + "?" + params;
  const data = await api(path);
  const list = data.rows
    .map((r) =>
      costs
        ? row(
            r.vehicle + " · " + r.work,
            [r.date, r.mileage + " км", r.parts, r.description]
              .filter(Boolean)
              .join(" · "),
            esc(r.cost.toLocaleString("ru-RU")) + " ₽",
          )
        : row(
            r.vehicle,
            r.year + " г. · " + r.mileage + " км · " + r.drivers,
            esc(r.status),
          ),
    )
    .join("");
  return (
    head(
      "Отчёты",
      `<a class="btn primary" href="/api${esc(path)}&amp;csv=true" download>Скачать CSV ↓</a>`,
    ) +
    `<div class="box">${manager ? `<div class="head"><a class="btn ${!costs ? "primary" : ""}" href="#reports">Автопарк</a><a class="btn ${costs ? "primary" : ""}" href="#reports?kind=costs">Расходы на ТО</a></div>` : ""}<form data-list="reports" class="filters"><input type="hidden" name="kind" value="${kind}">${filters}<button class="primary">Сформировать</button></form><p class="details">${esc(data.summary)}</p>${list || empty("Нет данных")}</div>`
  );
}
