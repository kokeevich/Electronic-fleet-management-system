"use strict";
let socket, room, retryTimer;
const chatMarkup = (r) => `<section class="box chat" aria-label="Переписка">
<div class="head"><h2>Чат заявки</h2><small id="liveState"></small></div>
<button id="earlier" hidden>Показать предыдущие</button>
<div id="messages" role="log" tabindex="0" aria-label="Сообщения"></div>
<button id="unread" hidden></button>
<form id="sendChat"><textarea aria-label="Сообщение" rows="2" placeholder="Напишите сообщение…" maxlength="2000" required></textarea><button class="primary">Отправить</button></form>
<small id="chatInfo" role="status"></small></section>`;
function stopLive() {
  clearTimeout(retryTimer);
  room = null;
  const old = socket;
  socket = null;
  if (old) old.stop().catch(() => {});
}
function liveState() {
  if (!room) return;
  $("#liveState").textContent =
    socket?.state === "Connected" ? "● На связи" : "Переподключение…";
}
function startLive() {
  stopLive();
  if (observer) return;
  const client = new signalR.HubConnectionBuilder()
    .withUrl("/hubs/requests", {
      transport: signalR.HttpTransportType.WebSockets,
      skipNegotiation: true,
    })
    .configureLogging(signalR.LogLevel.None)
    .withAutomaticReconnect([0, 1500, 4000, 8000])
    .build();
  socket = client;
  async function connect() {
    if (socket !== client) return;
    try {
      await client.start();
      if (socket === client) refreshLive();
    } catch {
      if (socket === client) retryTimer = setTimeout(connect, 5000);
    }
  }
  client.on("DirectChanged", (id) => {
    if (socket !== client) return;
    if (room?.direct && room.id === id) syncRoom(room);
    updateInbox();
  });
  client.on("RequestChanged", (id, kind) => {
    if (socket !== client) return;
    if (room && !room.direct && room.id === id && kind === "message")
      syncRoom(room);
    refreshLive();
  });
  client.onreconnecting(liveState);
  client.onreconnected(refreshLive);
  client.onclose(() => {
    if (socket === client) {
      liveState();
      retryTimer = setTimeout(connect, 3000);
    }
  });
  connect();
}
async function refreshList() {
  const links = [...document.querySelectorAll('a.row[href^="#request/"]')];
  if (
    !$("#view h1") ||
    !["", "#home", "#requests"].includes(location.hash.split("?")[0])
  )
    return;
  const turn = seq;
  try {
    const q = new URLSearchParams(location.hash.split("?")[1]);
    q.set("size", location.hash.startsWith("#requests") ? 10 : 5);
    const list = await api(root + "?" + q);
    if (turn !== seq) return;
    if (
      links.length !== list.items.length ||
      links.some((l, i) => l.hash !== "#request/" + list.items[i].requestId)
    ) {
      if (!busy && !document.activeElement?.closest(".filters")) render();
      return;
    }
    links.forEach((link, i) => {
      const item = list.items[i];
      link.querySelector(".requestState").innerHTML = badgeContent(item);
    });
  } catch {
    /* Retry on reconnect or the next refresh. */
  }
}
const badgeContent = (r) =>
  tag(r.status) +
  (r.unread
    ? `<span class="counter" aria-label="Непрочитанных: ${r.unread}">${r.unread}</span>`
    : "");
function refreshLive() {
  liveState();
  updateInbox();
  if (room) syncRoom(room);
  else if ($("#card")) checkCard();
  else refreshList();
}
async function checkCard() {
  const card = $("#card");
  try {
    const r = await api(root + "/" + card.dataset.id);
    if (card !== $("#card") || busy) return;
    if (r.version !== card.dataset.version) render();
    else
      card.querySelector("[data-window]").textContent =
        "Чат заявки" + (r.unread ? " · " + r.unread : "");
  } catch (e) {
    if (card === $("#card") && e.status === 404) render();
  }
}
function attachChat() {
  const card = $("#dialog");
  if (!card) return;
  const direct = card.dataset.kind === "direct";
  const current = (room = {
    direct,
    id: Number(card.dataset.id),
    path: (direct ? "/direct" : root) + "/" + card.dataset.id + "/messages",
    first: 0,
    last: 0,
    seen: new Set(),
    read: 0,
  });
  liveState();
  $("#earlier").onclick = () => syncRoom(current, true);
  $("#messages").onscroll = () => markVisible(current);
  $("#unread").onclick = () => {
    const log = $("#messages");
    log.scrollTop = log.scrollHeight;
    markVisible(current);
  };
  const form = $("#sendChat"),
    input = form.querySelector("textarea"),
    button = form.querySelector("button");
  input.onkeydown = (e) => {
    if (e.key === "Enter" && !e.shiftKey && !e.isComposing) {
      e.preventDefault();
      form.requestSubmit();
    }
  };
  form.onsubmit = async (e) => {
    e.preventDefault();
    e.stopPropagation();
    const text = input.value.trim();
    if (!text || button.disabled) return;
    if (current.pending?.text !== text)
      current.pending = { text, clientMessageId: crypto.randomUUID() };
    button.disabled = true;
    $("#chatInfo").textContent = "Отправка…";
    try {
      await api(current.path, "POST", current.pending);
      if (room !== current) return;
      current.pending = null;
      if (input.value.trim() === text) input.value = "";
      $("#chatInfo").textContent = "";
      button.textContent = "Отправить";
      current.jump = true;
      await syncRoom(current);
    } catch (err) {
      if (room === current) {
        $("#chatInfo").textContent = err.message;
        button.textContent = "Повторить";
      }
    } finally {
      button.disabled = false;
    }
  };
  syncRoom(current);
}
function displayUnread(count) {
  const b = $("#unread");
  b.hidden = !count;
  b.textContent = "Непрочитанных: " + count + " ↓";
}
async function markVisible(c) {
  if (
    room !== c ||
    document.hidden ||
    !c.last ||
    c.read >= c.last ||
    c.marking ||
    c.syncing
  )
    return;
  const log = $("#messages"),
    rect = log.getBoundingClientRect();
  if (
    rect.bottom > innerHeight + 2 ||
    rect.bottom < 80 ||
    log.scrollHeight - log.scrollTop - log.clientHeight > 16
  )
    return;
  const messageId = c.last;
  c.marking = true;
  try {
    await api(c.path + "/read", "PUT", { messageId });
    c.read = messageId;
    updateInbox();
    if (room === c && messageId === c.last) displayUnread(0);
  } catch (e) {
    if (room === c) $("#chatInfo").textContent = e.message;
  } finally {
    c.marking = false;
  }
}
async function syncRoom(c, older = false) {
  if (room !== c) return;
  if (c.syncing) {
    c.again = true;
    c.olderQueued ||= older;
    return;
  }
  c.syncing = true;
  const log = $("#messages");
  try {
    do {
      const firstLoad = !c.last;
      const page = await api(
        c.path +
          (older ? "?before=" + c.first : c.last ? "?after=" + c.last : ""),
      );
      if (c !== room) return;
      const height = log.scrollHeight;
      const pinned =
        firstLoad || c.jump || height - log.clientHeight - log.scrollTop < 35;
      const html = page.items
        .filter((m) => !c.seen.has(m.messageId))
        .map((m) => {
          c.seen.add(m.messageId);
          c.first = Math.min(c.first || m.messageId, m.messageId);
          c.last = Math.max(c.last, m.messageId);
          const mine = m.senderUserId === user.userId;
          return `<article class="bubble ${mine ? "mine" : ""}"><small>${mine ? "Вы" : esc(m.sender)} · ${date(m.createdAtUtc)}</small><div>${esc(m.text)}</div></article>`;
        })
        .join("");
      if (html) {
        log.querySelector(".empty")?.remove();
        log.insertAdjacentHTML(older ? "afterbegin" : "beforeend", html);
        if (older) log.scrollTop += log.scrollHeight - height;
        else if (pinned) log.scrollTop = log.scrollHeight;
      }
      if (!c.last) log.innerHTML = empty("Начните переписку");
      if (firstLoad || older) $("#earlier").hidden = !page.more;
      c.read = Math.max(c.read, page.lastRead);
      displayUnread(page.unread);
      if (firstLoad || older || !page.more) break;
    } while (room === c);
    if (c.jump) {
      log.scrollTop = log.scrollHeight;
      c.jump = false;
    }
  } catch (err) {
    if (room === c) {
      if (err.status === 404) {
        render();
        return;
      }
      $("#chatInfo").textContent = err.message;
    }
  } finally {
    c.syncing = false;
    if (c.again) {
      c.again = false;
      const earlier = c.olderQueued;
      c.olderQueued = false;
      syncRoom(c, earlier);
    } else markVisible(c);
  }
}
window.addEventListener(
  "scroll",
  () => {
    if (room) markVisible(room);
  },
  { passive: true },
);
document.addEventListener("visibilitychange", () => {
  if (!document.hidden && user && !observer) refreshLive();
});
setInterval(() => {
  if (user && !observer && !document.hidden) refreshLive();
}, 20000);
