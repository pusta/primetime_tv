"use strict";

// Management UI: admin creation, sign-in, the one-time setup wizard, the Guide,
// and Settings (Library and Scheduled Tasks).

const $ = (selector, root = document) => root.querySelector(selector);

const views = [
  "setup-view", "login-view", "wizard-view", "guide-view", "add-channel-view", "channel-editor-view", "settings-view", "player-view", "link-view",
];
const SCAN_TASK = "library-scan";
const POLL_RUNNING_MS = 1500;
const POLL_IDLE_MS = 30000;

function show(viewId) {
  $("#loading").hidden = true;
  for (const id of views) $("#" + id).hidden = id !== viewId;
}

function isVisible(viewId) {
  return !$("#" + viewId).hidden;
}

async function api(method, path, body) {
  const response = await fetch(path, {
    method,
    headers: body ? { "Content-Type": "application/json" } : {},
    body: body ? JSON.stringify(body) : undefined,
    credentials: "same-origin",
  });
  let data = null;
  if (response.status !== 204) {
    try { data = await response.json(); } catch { data = null; }
  }
  const signedInOnly = ["/api/jellyfin", "/api/libraries", "/api/tasks", "/api/channels", "/api/catalog", "/api/guide", "/api/account", "/api/play", "/api/devices"].some((p) => path.startsWith(p));
  if (response.status === 401 && signedInOnly) {
    await route();
    throw new Error("Your session expired. Sign in again.");
  }
  if (response.status === 429) throw new Error(data?.error ?? "Too many attempts. Wait a minute and try again.");
  if (!response.ok) throw new Error(data?.error ?? `Request failed (HTTP ${response.status}).`);
  return data;
}

function setMessage(form, kind, text) {
  const error = $(".error", form);
  const success = $(".success", form);
  if (error) { error.hidden = kind !== "error"; error.textContent = kind === "error" ? text : ""; }
  if (success) { success.hidden = kind !== "success"; success.textContent = kind === "success" ? text : ""; }
}

async function busy(buttons, work) {
  buttons.forEach((b) => (b.disabled = true));
  try { return await work(); } finally { buttons.forEach((b) => (b.disabled = false)); }
}

function formatTime(value) {
  return value
    ? new Date(value).toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" })
    : "—";
}

function plural(count, noun) {
  return `${count.toLocaleString()} ${noun}${count === 1 ? "" : "s"}`;
}

function cell(text, className) {
  const td = document.createElement("td");
  td.textContent = text;
  if (className) td.className = className;
  return td;
}

// ---- Routing --------------------------------------------------------------

async function route() {
  clearTimeout(pollTimer);
  clearTimeout(guideTimer);
  if (!location.hash.startsWith("#/watch/")) leavePlayer();
  const session = await api("GET", "/api/session");
  const inApp = session.authenticated && session.setupComplete;
  $("#userbar").hidden = !session.authenticated;
  $("#mainnav").hidden = !inApp;
  $("#current-user").textContent = session.username ?? "";

  if (session.needsSetup) return show("setup-view");
  if (!session.authenticated) return show("login-view");
  if (!session.setupComplete) {
    show("wizard-view");
    return loadWizard();
  }

  if (location.hash.startsWith("#/link")) return openLink();

  const inSettings = location.hash.startsWith("#/settings");
  setActiveLinks("#mainnav a", "section", inSettings ? "settings" : "guide");
  if (!inSettings) return routeGuide();

  show("settings-view");
  $("#server-version").textContent = session.version ? `PrimeTime TV ${session.version}` : "";
  $("#server-version").hidden = !session.version;
  const sub = location.hash.startsWith("#/settings/scheduled-tasks") ? "tasks"
    : location.hash.startsWith("#/settings/account") ? "account"
    : location.hash.startsWith("#/settings/devices") ? "devices"
    : location.hash.startsWith("#/settings/streams") ? "streams"
    : location.hash.startsWith("#/settings/channels") ? "channels" : "library";
  setActiveLinks(".subnav a", "sub", sub);
  $("#settings-library").hidden = sub !== "library";
  $("#settings-tasks").hidden = sub !== "tasks";
  $("#settings-account").hidden = sub !== "account";
  $("#settings-devices").hidden = sub !== "devices";
  $("#settings-streams").hidden = sub !== "streams";
  $("#settings-channels").hidden = sub !== "channels";

  if (sub === "tasks") {
    taskCards.clear();
    $("#tasks-list").replaceChildren();
    await refreshTasks();
  } else if (sub === "library") {
    await loadLibraryPage();
  } else if (sub === "devices") {
    await loadDevices();
  } else if (sub === "streams") {
    await loadStreams();
  } else if (sub === "channels") {
    await loadNumbering();
  } else {
    $("#password-form").reset();
    setMessage($("#password-form"), null);
    await loadTwoFactor();
  }
}

function setActiveLinks(selector, attribute, current) {
  for (const link of document.querySelectorAll(selector)) {
    const active = link.dataset[attribute] === current;
    link.classList.toggle("active", active);
    if (active) link.setAttribute("aria-current", "page"); else link.removeAttribute("aria-current");
  }
}

function libraryPageVisible() {
  return isVisible("settings-view") && !$("#settings-library").hidden;
}

function tasksPageVisible() {
  return isVisible("settings-view") && !$("#settings-tasks").hidden;
}

// The connection and library cards are shared by the wizard and Settings → Library.
function mountLibraryPanels(target) {
  const panels = $("#library-panels");
  if (panels.parentElement !== target) target.append(panels);
}

window.addEventListener("hashchange", () => route().catch(() => {}));

// ---- Setup and sign-in ----------------------------------------------------

$("#setup-form").addEventListener("submit", async (event) => {
  event.preventDefault();
  const form = event.currentTarget;
  const { setupCode, username, password, confirm } = Object.fromEntries(new FormData(form));
  if (password !== confirm) return setMessage(form, "error", "The passwords don't match.");
  try {
    await busy([$("button", form)], () => api("POST", "/api/setup", { setupCode, username, password }));
    form.reset();
    await route();
  } catch (err) {
    setMessage(form, "error", err.message);
  }
});

// With two-factor sign-in on, the password comes first; then the same form asks for a code and sends both.
function showLoginCode(shown) {
  const label = $("#login-code");
  label.hidden = !shown;
  $("input", label).required = shown;
  $("button", $("#login-form")).textContent = shown ? "Verify" : "Sign in";
}

$("#login-form").addEventListener("submit", async (event) => {
  event.preventDefault();
  const form = event.currentTarget;
  const { username, password, code } = Object.fromEntries(new FormData(form));
  try {
    const result = await busy([$("button", form)], () =>
      api("POST", "/api/login", { username, password, code: $("#login-code").hidden ? null : code }));
    if (result?.twoFactorRequired) {
      setMessage(form, null);
      showLoginCode(true);
      $("input", $("#login-code")).focus();
      return;
    }
    form.reset();
    showLoginCode(false);
    setMessage(form, null);
    if (result?.recoveryCodesLeft != null) {
      // Signed in with a recovery code: show how many are left where new ones can be made.
      twoFactorNotice = result.recoveryCodesLeft;
      location.hash = "#/settings/account";
    }
    await route();
  } catch (err) {
    setMessage(form, "error", err.message);
  }
});

// ---- Two-factor sign-in ---------------------------------------------------------

// Recovery codes left, after signing in with one; shown once on the Account page.
let twoFactorNotice = null;
let twoFactorCodes = [];

function showTwoFactorStep(step) {
  for (const [id, name] of [["#twofa-start", "start"], ["#twofa-scan", "scan"], ["#twofa-codes", "codes"], ["#twofa-manage", "manage"]]) {
    $(id).hidden = step !== name;
    if (step !== name && $(id).tagName === "FORM") {
      $(id).reset();
      setMessage($(id), null);
    }
  }
}

async function loadTwoFactor() {
  const status = await api("GET", "/api/account/2fa");
  const badge = $("#twofa-badge");
  badge.textContent = status.enabled ? "On" : "Off";
  badge.classList.toggle("ok", status.enabled);
  const left = status.recoveryCodesLeft;
  let summary = status.enabled
    ? `Signing in on the website needs a code from your authenticator app as well as your password. ${left} recovery ${left === 1 ? "code" : "codes"} left.`
    : "Ask for a code from an authenticator app as well as your password when signing in on the website. Linked apps stay signed in.";
  if (twoFactorNotice != null) {
    summary = `You signed in with a recovery code, which can't be used again. ${twoFactorNotice} left. ` +
      (twoFactorNotice <= 3 ? "Make new ones below, and set up your authenticator app again if you lost it." : "");
    twoFactorNotice = null;
  } else if (status.enabled && left <= 3) {
    summary += " Make new ones soon.";
  }
  $("#twofa-summary").textContent = summary;
  showTwoFactorStep(status.enabled ? "manage" : "start");
}

function drawQr(container, qr) {
  // A quiet zone of four modules around the code, as scanners expect.
  const svgNs = "http://www.w3.org/2000/svg";
  const svg = document.createElementNS(svgNs, "svg");
  svg.setAttribute("viewBox", `-4 -4 ${qr.size + 8} ${qr.size + 8}`);
  svg.setAttribute("shape-rendering", "crispEdges");
  const background = document.createElementNS(svgNs, "rect");
  for (const [name, value] of [["x", -4], ["y", -4], ["width", qr.size + 8], ["height", qr.size + 8], ["fill", "#fff"]]) {
    background.setAttribute(name, value);
  }
  const modules = document.createElementNS(svgNs, "path");
  modules.setAttribute("d", qr.path);
  modules.setAttribute("fill", "#000");
  svg.append(background, modules);
  container.replaceChildren(svg);
}

function showRecoveryCodes(codes) {
  twoFactorCodes = codes;
  $("#twofa-code-list").replaceChildren(...codes.map((code) => {
    const item = document.createElement("li");
    item.textContent = code;
    return item;
  }));
  showTwoFactorStep("codes");
}

$("#twofa-start").addEventListener("submit", async (event) => {
  event.preventDefault();
  const form = event.currentTarget;
  const { currentPassword } = Object.fromEntries(new FormData(form));
  try {
    const setup = await busy([$("button", form)], () => api("POST", "/api/account/2fa/setup", { currentPassword }));
    drawQr($("#twofa-qr"), setup.qr);
    $("#twofa-key").textContent = setup.key;
    showTwoFactorStep("scan");
    $("input[name=code]", $("#twofa-scan")).focus();
  } catch (err) {
    setMessage(form, "error", err.message);
  }
});

$("#twofa-scan").addEventListener("submit", async (event) => {
  event.preventDefault();
  const form = event.currentTarget;
  const { code } = Object.fromEntries(new FormData(form));
  try {
    const result = await busy([$("button", form)], () => api("POST", "/api/account/2fa/enable", { code }));
    $("#twofa-qr").replaceChildren();
    $("#twofa-key").textContent = "";
    $("#twofa-badge").textContent = "On";
    $("#twofa-badge").classList.add("ok");
    $("#twofa-summary").textContent = "Two-factor sign-in is on. Other browsers have been signed out.";
    showRecoveryCodes(result.recoveryCodes);
  } catch (err) {
    setMessage(form, "error", err.message);
  }
});

$("#twofa-cancel").addEventListener("click", () => {
  $("#twofa-qr").replaceChildren();
  $("#twofa-key").textContent = "";
  showTwoFactorStep("start");
});

$("#twofa-copy").addEventListener("click", async () => {
  try {
    await navigator.clipboard.writeText(twoFactorCodes.join("\n"));
    $("#twofa-copy").textContent = "Copied";
  } catch {
    $("#twofa-copy").textContent = "Couldn't copy";
  }
  setTimeout(() => { $("#twofa-copy").textContent = "Copy"; }, 2000);
});

$("#twofa-download").addEventListener("click", () => {
  const text = `PrimeTime TV recovery codes (${location.host})\nEach code signs you in once.\n\n${twoFactorCodes.join("\n")}\n`;
  const link = document.createElement("a");
  link.href = URL.createObjectURL(new Blob([text], { type: "text/plain" }));
  link.download = "primetime-recovery-codes.txt";
  link.click();
  setTimeout(() => URL.revokeObjectURL(link.href), 1000);
});

$("#twofa-done").addEventListener("click", async () => {
  twoFactorCodes = [];
  $("#twofa-code-list").replaceChildren();
  await loadTwoFactor();
});

$("#twofa-manage").addEventListener("submit", async (event) => {
  event.preventDefault();
  const form = event.currentTarget;
  const action = event.submitter?.dataset.action ?? "recovery-codes";
  if (action === "disable" && !confirm("Turn off two-factor sign-in? Signing in will only need your password.")) return;
  const { currentPassword, code } = Object.fromEntries(new FormData(form));
  try {
    const result = await busy([...form.querySelectorAll("button")], () =>
      api("POST", `/api/account/2fa/${action}`, { currentPassword, code }));
    if (action === "disable") {
      await loadTwoFactor();
    } else {
      $("#twofa-summary").textContent = "New recovery codes are ready. The old ones no longer work.";
      showRecoveryCodes(result.recoveryCodes);
    }
  } catch (err) {
    setMessage(form, "error", err.message);
  }
});

$("#password-form").addEventListener("submit", async (event) => {
  event.preventDefault();
  const form = event.currentTarget;
  const { currentPassword, newPassword, confirm } = Object.fromEntries(new FormData(form));
  if (newPassword !== confirm) return setMessage(form, "error", "The new passwords don't match.");
  try {
    await busy([$("button", form)], () => api("POST", "/api/account/password", { currentPassword, newPassword }));
    form.reset();
    setMessage(form, "success", "Password changed. Your other devices have been signed out.");
  } catch (err) {
    setMessage(form, "error", err.message);
  }
});

// ---- Linking apps -------------------------------------------------------------

let linkCode = null;
// Whether linkCode is the whole code. The QR code's link only has the first half, and the rest has to be
// read off the device, so a link someone else sends can't be approved with a click.
let linkComplete = false;

function showLinkStep(step) {
  $("#link-form").hidden = step !== "form";
  $("#link-confirm").hidden = step !== "confirm";
  $("#link-done").hidden = step !== "done";
}

function showLinkDone(message) {
  $("#link-result").textContent = message;
  showLinkStep("done");
}

async function reviewLink(code) {
  const pending = await api("GET", `/api/devices/link?code=${encodeURIComponent(code)}`);
  linkCode = code;
  linkComplete = pending.complete;
  $("#link-device").textContent = pending.platform ? `${pending.name} (${pending.platform})` : pending.name;
  $("#link-code").textContent = code.toUpperCase();
  $("#link-code-start").textContent = code.toUpperCase();
  $("#link-code-line").hidden = !linkComplete;
  $("#link-rest").hidden = linkComplete;
  $("#link-code-rest").value = "";
  $("#link-error").hidden = true;
  showLinkStep("confirm");
  if (!linkComplete) $("#link-code-rest").focus();
}

async function openLink() {
  show("link-view");
  $("#link-form").reset();
  setMessage($("#link-form"), null);
  showLinkStep("form");
  const code = new URLSearchParams(location.hash.split("?")[1] ?? "").get("code");
  if (!code) return;
  $("#link-form").elements.code.value = code;
  try {
    await reviewLink(code);
  } catch (err) {
    setMessage($("#link-form"), "error", err.message);
  }
}

$("#link-form").addEventListener("submit", async (event) => {
  event.preventDefault();
  const form = event.currentTarget;
  setMessage(form, null);
  try {
    await busy([$("button", form)], () => reviewLink(form.elements.code.value.trim()));
  } catch (err) {
    setMessage(form, "error", err.message);
  }
});

async function decideLink(action, done) {
  const buttons = [$("#link-approve"), $("#link-deny")];
  let code = linkCode;
  if (action === "approve" && !linkComplete) {
    const rest = $("#link-code-rest").value.replace(/[^a-z0-9]/gi, "");
    if (rest.length !== 4) {
      $("#link-error").hidden = false;
      $("#link-error").textContent = "Enter the four letters after the dash, as shown on your device.";
      $("#link-code-rest").focus();
      return;
    }
    code = linkCode + rest;
  }
  try {
    await busy(buttons, () => api("POST", `/api/devices/link/${action}`, { code }));
    showLinkDone(done);
  } catch (err) {
    $("#link-error").hidden = false;
    $("#link-error").textContent = err.message;
  }
}

$("#link-confirm").addEventListener("submit", (event) => {
  event.preventDefault();
  decideLink("approve", "Device linked. You can go back to it now.");
});
$("#link-deny").addEventListener("click", () => decideLink("deny", "Cancelled. The device wasn't linked."));

// ---- Channel numbers -----------------------------------------------------------

const numberingForm = $("#numbering-form");

async function loadNumbering() {
  setMessage(numberingForm, null);
  let data;
  try {
    data = await api("GET", "/api/channels/numbering");
  } catch (err) {
    setMessage(numberingForm, "error", err.message);
    return;
  }

  numberingForm.elements.builtFrom.value = data.builtFrom;
  numberingForm.elements.suggestedFrom.value = data.suggestedFrom;
  $("#numbering-none").hidden = data.channels.length > 0;
  $("#numbering-guessed").hidden = !data.channels.some((c) => c.guessed);
  $("#numbering-save").disabled = data.channels.length === 0;
  $("#numbering-auto").disabled = data.channels.length === 0;
  $("#numbering-list").replaceChildren(...data.channels.map(numberingRow));
}

function numberingRow(channel) {
  const row = element("li", "numbering-row");
  row.dataset.id = channel.id;

  const number = document.createElement("input");
  number.type = "number";
  number.min = 1;
  number.max = 9999;
  number.required = true;
  number.value = channel.number;
  number.className = "numbering-number";
  number.setAttribute("aria-label", `Number for ${channel.name}`);

  const name = element("span", "numbering-name");
  const dot = element("span", "numbering-dot");
  if (channel.color) dot.style.background = channel.color;
  name.append(dot, channel.name);

  const kind = document.createElement("select");
  kind.className = "numbering-kind";
  kind.setAttribute("aria-label", `Where ${channel.name} came from`);
  kind.append(new Option("Built by you", "built"), new Option("Suggested", "suggested"));
  kind.value = channel.suggested ? "suggested" : "built";

  row.append(number, name, kind);
  if (channel.guessed) {
    const tag = element("span", "tag", "guessed");
    tag.title = "Made before PrimeTime TV kept track of suggestions";
    name.append(tag);
    kind.addEventListener("change", () => tag.remove(), { once: true });
  }
  return row;
}

function numberingRows() {
  return [...document.querySelectorAll("#numbering-list .numbering-row")].map((row) => ({
    row,
    id: Number(row.dataset.id),
    input: $(".numbering-number", row),
    suggested: $(".numbering-kind", row).value === "suggested",
  }));
}

// Numbers each group in its current order: yours from one start, suggested from the other.
$("#numbering-auto").addEventListener("click", () => {
  setMessage(numberingForm, null);
  const builtFrom = Number(numberingForm.elements.builtFrom.value);
  const suggestedFrom = Number(numberingForm.elements.suggestedFrom.value);
  if (![builtFrom, suggestedFrom].every((n) => Number.isInteger(n) && n >= 1 && n <= 9999)) {
    setMessage(numberingForm, "error", "Start numbers go from 1 to 9999.");
    return;
  }

  const rows = numberingRows();
  const byNumber = (a, b) => Number(a.input.value) - Number(b.input.value);
  const built = rows.filter((r) => !r.suggested).sort(byNumber);
  const suggested = rows.filter((r) => r.suggested).sort(byNumber);
  built.forEach((r, i) => (r.input.value = builtFrom + i));
  suggested.forEach((r, i) => (r.input.value = suggestedFrom + i));

  const list = $("#numbering-list");
  list.append(...rows.sort(byNumber).map((r) => r.row));
  setMessage(numberingForm, "success", "Numbered. Choose Save numbers to keep them.");
});

$("#numbering-reset").addEventListener("click", loadNumbering);

numberingForm.addEventListener("submit", async (event) => {
  event.preventDefault();
  setMessage(numberingForm, null);
  const rows = numberingRows();
  const bad = rows.find((r) => !Number.isInteger(Number(r.input.value)) || r.input.value === "" ||
    Number(r.input.value) < 1 || Number(r.input.value) > 9999);
  if (bad) {
    bad.input.focus();
    setMessage(numberingForm, "error", "Channel numbers go from 1 to 9999.");
    return;
  }

  await busy([$("#numbering-save"), $("#numbering-auto")], async () => {
    try {
      await api("PUT", "/api/channels/numbering", {
        channels: rows.map((r) => ({ id: r.id, number: Number(r.input.value), suggested: r.suggested })),
      });
      await loadNumbering();
      setMessage(numberingForm, "success", "Channel numbers saved.");
    } catch (err) {
      setMessage(numberingForm, "error", err.message);
    }
  });
});

// ---- Streams -------------------------------------------------------------------

const STREAMS_REFRESH_MS = 5000;
const DELIVERY_NAMES = {
  "transcode": "Transcoding",
  "direct-stream": "Direct stream",
  "direct-play": "Direct play",
};
const END_REASONS = {
  stopped: "Stopped",
  idle: "Timed out",
  admin: "Stopped from Settings",
  "signed-out": "Signed out",
  expired: "Time limit reached",
  interrupted: "Server restarted",
};

function formatBytes(bytes) {
  if (bytes < 1e6) return `${Math.round(bytes / 1e3)} KB`;
  if (bytes < 1e9) return `${(bytes / 1e6).toFixed(bytes < 1e8 ? 1 : 0)} MB`;
  return `${(bytes / 1e9).toFixed(2)} GB`;
}

function formatMinutes(seconds) {
  const minutes = Math.max(0, Math.round(seconds / 60));
  if (minutes < 60) return `${minutes} min`;
  const hours = Math.floor(minutes / 60);
  return minutes % 60 ? `${hours} h ${minutes % 60} min` : `${hours} h`;
}

function element(tag, className, text) {
  const node = document.createElement(tag);
  if (className) node.className = className;
  if (text != null) node.textContent = text;
  return node;
}

// The viewer's network address. Streams to the machine PrimeTime runs on come from the loopback address.
function describeAddress(address) {
  if (!address) return null;
  const plain = address.replace(/^::ffff:/, "");
  return plain === "::1" || plain === "127.0.0.1" ? "this computer" : plain;
}

function channelLabel(channel) {
  const label = element("span", "stream-channel");
  if (channel?.color) label.style.setProperty("--channel", channel.color);
  label.append(element("b", null, channel?.number ?? "?"), " ", channel?.name ?? "Deleted channel");
  return label;
}

function deliveryTag(stream) {
  const tag = element("span", `tag delivery ${stream.delivery}`, DELIVERY_NAMES[stream.delivery] ?? stream.delivery);
  if (stream.transcodeReasons) tag.title = `Why Jellyfin is converting it: ${stream.transcodeReasons}`;
  return tag;
}

async function loadStreams() {
  clearTimeout(pollTimer);
  try {
    const data = await api("GET", "/api/streams");
    $("#streams-error").hidden = true;
    renderActiveStreams(data);
    renderRecentStreams(data.recent);
  } catch (err) {
    $("#streams-error").hidden = false;
    $("#streams-error").textContent = err.message;
  }
  pollTimer = setTimeout(() => {
    if (location.hash.startsWith("#/settings/streams")) loadStreams();
  }, STREAMS_REFRESH_MS);
}

function renderActiveStreams({ now, active }) {
  $("#streams-count").textContent = active.length ? `${active.length} playing` : "";
  $("#streams-none").hidden = active.length > 0;
  const list = $("#streams-active");
  list.replaceChildren();
  for (const stream of active) {
    const item = element("li", "stream");
    if (stream.channel?.color) item.style.setProperty("--channel", stream.channel.color);

    const head = element("div", "stream-head");
    const state = element("span", `stream-state ${stream.state}`, stream.state === "playing" ? "Playing" : "Paused");
    head.append(channelLabel(stream.channel), state);

    const program = stream.program;
    const title = element("strong", "stream-title", program?.title ?? "Nothing on air");
    const subtitle = program?.type === "episode" && program.subtitle ? element("span", "stream-subtitle", program.subtitle) : null;

    const progress = element("div", "stream-progress");
    if (program) {
      const bar = element("div", "bar");
      const fill = element("span");
      fill.style.width = `${Math.min(100, Math.max(0, ((now - program.start) / (program.end - program.start)) * 100))}%`;
      bar.append(fill);
      progress.append(element("small", null, clockLabel(program.start)), bar, element("small", null, clockLabel(program.end)));
    }

    const who = element("p", "stream-who", [stream.viewer, stream.client, describeAddress(stream.address)].filter(Boolean).join(" · "));

    const watched = now - stream.started;
    const tags = element("div", "stream-tags");
    tags.append(deliveryTag(stream));
    if (stream.video) tags.append(element("span", "tag", stream.video));
    tags.append(element("span", "tag", watched < 60 ? "Started just now" : `Watching ${formatMinutes(watched)}`));
    if (stream.bytesSent > 0) {
      const rate = watched > 10 ? ` · ${((stream.bytesSent * 8) / watched / 1e6).toFixed(1)} Mbps average` : "";
      tags.append(element("span", "tag", `${formatBytes(stream.bytesSent)} sent${rate}`));
    }

    const stop = element("button", "danger link", "Stop");
    stop.type = "button";
    stop.setAttribute("aria-label", `Stop ${stream.viewer}'s stream of ${stream.channel?.name ?? "this channel"}`);
    stop.addEventListener("click", async () => {
      if (!confirm(`Stop ${stream.viewer}'s stream? Their player will stop.`)) return;
      try {
        await api("DELETE", `/api/streams/${stream.id}`);
      } catch (err) {
        $("#streams-error").hidden = false;
        $("#streams-error").textContent = err.message;
      }
      await loadStreams();
    });

    const body = element("div", "stream-body");
    body.append(title);
    if (subtitle) body.append(subtitle);
    body.append(progress, who, tags);
    const foot = element("div", "stream-actions");
    foot.append(stop);
    item.append(head, body, foot);
    list.append(item);
  }
}

function renderRecentStreams(recent) {
  $("#streams-recent-none").hidden = recent.length > 0;
  const list = $("#streams-recent");
  list.replaceChildren();
  for (const stream of recent) {
    const item = element("li");
    const main = element("div", "history-main");
    const line = element("div", "history-title");
    line.append(channelLabel(stream.channel), element("span", null, stream.title));
    main.append(line);
    const length = stream.ended ? formatMinutes(stream.ended - stream.started) : null;
    main.append(element("small", null, [
      formatTime(stream.started * 1000),
      length === "0 min" ? "under a minute" : length,
      [stream.viewer, stream.client].filter(Boolean).join(" · "),
      stream.bytesSent > 0 ? formatBytes(stream.bytesSent) : null,
    ].filter(Boolean).join(" · ")));
    const side = element("div", "history-side");
    side.append(deliveryTag(stream), element("small", "muted", END_REASONS[stream.endReason] ?? stream.endReason));
    item.append(main, side);
    list.append(item);
  }
}

async function loadDevices() {
  $("#devices-error").hidden = true;
  const devices = await api("GET", "/api/devices");
  const list = $("#device-list");
  list.replaceChildren();
  $("#devices-empty").hidden = devices.length > 0;
  for (const device of devices) {
    const item = document.createElement("li");
    const text = document.createElement("div");
    text.textContent = device.name;
    const detail = document.createElement("small");
    detail.textContent = [device.platform, `Last used ${formatTime(device.lastSeenAt * 1000)}`].filter(Boolean).join(" · ");
    detail.title = `Signed out automatically if it isn't used until ${formatTime(device.expiresAt * 1000)}`;
    text.append(detail);

    const remove = document.createElement("button");
    remove.type = "button";
    remove.className = "danger link";
    remove.textContent = "Remove";
    remove.setAttribute("aria-label", `Remove ${device.name}`);
    remove.addEventListener("click", async () => {
      if (!confirm(`Remove ${device.name}? It will have to be linked again.`)) return;
      try {
        await api("DELETE", `/api/devices/${device.id}`);
        await loadDevices();
      } catch (err) {
        $("#devices-error").hidden = false;
        $("#devices-error").textContent = err.message;
      }
    });

    item.append(text, remove);
    list.append(item);
  }
}

$("#logout").addEventListener("click", async () => {
  await api("POST", "/api/logout");
  await route();
});

// ---- Jellyfin connection --------------------------------------------------

const jfForm = $("#jellyfin-form");
let savedConnection = null;

function selectedAuthMethod() {
  return new FormData(jfForm).get("authMethod");
}

function syncAuthFields() {
  const method = selectedAuthMethod();
  for (const block of jfForm.querySelectorAll("[data-auth]")) {
    block.hidden = block.dataset.auth !== method;
  }
  $("#apikey-keep").hidden = !(savedConnection?.configured && savedConnection.authMethod === "apiKey");
}

jfForm.addEventListener("change", (event) => {
  if (event.target.name === "authMethod") syncAuthFields();
});

function formPayload() {
  const data = Object.fromEntries(new FormData(jfForm));
  return data.authMethod === "apiKey"
    ? { url: data.url, authMethod: "apiKey", apiKey: data.apiKey }
    : { url: data.url, authMethod: "password", username: data.username, password: data.password };
}

function renderStatus(status) {
  const badge = $("#conn-badge");
  const connected = status.connected;
  badge.textContent = !status.configured ? "Not connected" : connected ? "Connected" : "Unreachable";
  badge.classList.toggle("ok", connected);

  $("#conn-summary").hidden = !status.configured;
  $("#disconnect-btn").hidden = !status.configured;
  if (!status.configured) return;

  $("#conn-name").textContent = status.server?.name ?? savedConnection?.serverName ?? "—";
  $("#conn-version").textContent = status.server?.version ?? savedConnection?.serverVersion ?? "—";
  $("#conn-url").textContent = savedConnection?.url ?? "";
  $("#conn-auth").textContent = savedConnection?.authMethod === "password"
    ? `Jellyfin user “${savedConnection.username}”`
    : "API key";

  const error = $("#conn-error");
  error.hidden = connected;
  error.textContent = connected ? "" : status.error ?? "";
}

async function loadConnection() {
  savedConnection = await api("GET", "/api/jellyfin");
  if (savedConnection.configured) {
    jfForm.elements.url.value = savedConnection.url;
    jfForm.elements.authMethod.value = savedConnection.authMethod;
    if (savedConnection.authMethod === "password") jfForm.elements.username.value = savedConnection.username ?? "";
  }
  syncAuthFields();
  setMessage(jfForm, null);

  $("#conn-badge").textContent = savedConnection.configured ? "Checking…" : "Not connected";
  renderStatus(await api("GET", "/api/jellyfin/status"));
}

async function loadLibraryPage() {
  mountLibraryPanels($("#settings-library"));
  $("#jellyfin-card").hidden = false;
  $("#save-btn").textContent = "Save";
  $("#library-back").hidden = true;
  await loadConnection();
  await loadLibraries();
}

const jfButtons = () => [$("#test-btn"), $("#save-btn"), $("#disconnect-btn")];

$("#test-btn").addEventListener("click", async () => {
  if (!jfForm.reportValidity()) return;
  setMessage(jfForm, null);
  try {
    const result = await busy(jfButtons(), () => api("POST", "/api/jellyfin/test", formPayload()));
    const names = result.libraries.map((l) => l.name).join(", ");
    setMessage(jfForm, "success",
      `Connected to ${result.server.name} (Jellyfin ${result.server.version}). ` +
      `Found ${result.libraries.length} ${result.libraries.length === 1 ? "library" : "libraries"}` +
      `${names ? `: ${names}` : ""}. Not saved yet.`);
  } catch (err) {
    setMessage(jfForm, "error", err.message);
  }
});

jfForm.addEventListener("submit", async (event) => {
  event.preventDefault();
  setMessage(jfForm, null);
  try {
    const result = await busy(jfButtons(), () => api("PUT", "/api/jellyfin", formPayload()));
    jfForm.elements.apiKey.value = "";
    jfForm.elements.password.value = "";
    if (isVisible("wizard-view")) {
      wizardStep = 2;
      pickerOpen = true;
      return await loadWizard();
    }
    await loadLibraryPage();
    setMessage(jfForm, "success", `Saved. Connected to ${result.server.name}.`);
  } catch (err) {
    setMessage(jfForm, "error", err.message);
  }
});

$("#disconnect-btn").addEventListener("click", async () => {
  if (!confirm("Remove the saved Jellyfin connection? This also clears the library selection and the index.")) return;
  try {
    await busy(jfButtons(), () => api("DELETE", "/api/jellyfin"));
    jfForm.reset();
    pickerOpen = false;
    await loadLibraryPage();
  } catch (err) {
    setMessage(jfForm, "error", err.message);
  }
});

// ---- Library selection and index -------------------------------------------

const libraryForm = $("#library-form");
let libraries = null;
let pickerOpen = false;

const TYPE_LABELS = {
  movies: "Movies", tvshows: "Shows", mixed: "Mixed", music: "Music", musicvideos: "Music videos",
  homevideos: "Home videos", boxsets: "Collections", books: "Books", photos: "Photos",
  livetv: "Live TV", playlists: "Playlists",
};

const typeLabel = (type) => TYPE_LABELS[type] ?? type;

async function loadLibraries() {
  libraries = await api("GET", "/api/libraries");
  renderLibraries();
  await refreshTasks();
}

function renderLibraries() {
  const showCard = libraries.configured && (libraries.reachable || libraries.selectionConfirmed);
  $("#libraries-card").hidden = !showCard;
  if (!showCard) return;

  const picking = libraries.reachable && (!libraries.selectionConfirmed || pickerOpen);
  libraryForm.hidden = !picking;
  $("#library-index").hidden = picking;
  $("#library-cancel").hidden = !libraries.selectionConfirmed || isVisible("wizard-view");

  if (picking) {
    renderPicker();
  } else {
    renderIndex();
  }
}

function renderPicker() {
  setMessage(libraryForm, null);
  $("#libraries-note").textContent = "";
  const list = $("#library-options");
  list.replaceChildren();

  for (const library of libraries.libraries.filter((l) => l.available)) {
    const item = document.createElement("li");
    const label = document.createElement("label");
    if (!library.supported) label.className = "unsupported";

    const box = document.createElement("input");
    box.type = "checkbox";
    box.value = library.id;
    box.disabled = !library.supported;
    // First time through, start with everything that can be indexed ticked.
    box.checked = library.supported && (library.selected || !libraries.selectionConfirmed);

    const text = document.createElement("span");
    text.textContent = library.name;
    const detail = document.createElement("small");
    detail.textContent = library.collectionType === "boxsets"
      ? "Collections you manage in Jellyfin. They play movies and shows from the libraries you include."
      : library.supported
      ? [typeLabel(library.collectionType), ...library.locations].join(" · ")
      : `${typeLabel(library.collectionType)} · PrimeTime TV only indexes movies and shows`;
    text.append(detail);

    label.append(box, text);
    item.append(label);
    list.append(item);
  }
}

function renderIndex() {
  const selected = libraries.libraries.filter((l) => l.selected);
  const body = $("#libraries-body");
  body.replaceChildren();

  for (const library of selected) {
    const row = document.createElement("tr");
    let scanned = library.lastScannedAt ? formatTime(library.lastScannedAt) : "Not yet";
    let scannedClass = "";
    if (library.lastScanError) { scanned = library.lastScanError; scannedClass = "warn"; }
    if (!library.available) { scanned = "No longer on the Jellyfin server"; scannedClass = "warn"; }
    const isCollections = library.collectionType === "boxsets";
    const count = (value) => cell(isCollections ? "—" : value.toLocaleString(), "num");
    row.append(
      cell(library.name),
      cell(isCollections ? plural(library.collections, "collection") : typeLabel(library.collectionType)),
      count(library.movies),
      count(library.shows),
      count(library.episodes),
      cell(scanned, scannedClass),
    );
    body.append(row);
  }

  const sum = (key) => selected.reduce((total, l) => total + l[key], 0);
  const totals = [plural(sum("movies"), "movie"), plural(sum("shows"), "show"), plural(sum("episodes"), "episode")];
  if (selected.some((l) => l.collectionType === "boxsets")) totals.push(plural(sum("collections"), "collection"));
  $("#libraries-note").textContent = totals.join(" · ");

  const excluded = libraries.libraries.filter((l) => !l.selected && l.supported && l.available);
  $("#libraries-excluded").hidden = excluded.length === 0;
  $("#libraries-excluded").textContent = `Not included: ${excluded.map((l) => l.name).join(", ")}.`;
  $("#library-change").hidden = !libraries.reachable;
}

libraryForm.addEventListener("submit", async (event) => {
  event.preventDefault();
  const checked = [...$("#library-options").querySelectorAll("input:checked")].map((box) => box.value);
  if (checked.length === 0) return setMessage(libraryForm, "error", "Select at least one library.");

  const dropped = libraries.libraries.filter((l) => l.selected && !checked.includes(l.id));
  if (dropped.length > 0 &&
      !confirm(`Remove ${dropped.map((l) => l.name).join(", ")} from the index?`)) return;

  try {
    await busy([$('button[type="submit"]', libraryForm)],
      () => api("PUT", "/api/libraries/selection", { libraryIds: checked }));
    pickerOpen = false;
    wizardStep = null;
    await (isVisible("wizard-view") ? loadWizard() : loadLibraries());
  } catch (err) {
    setMessage(libraryForm, "error", err.message);
  }
});

$("#library-change").addEventListener("click", () => {
  pickerOpen = true;
  renderLibraries();
});

$("#library-cancel").addEventListener("click", () => {
  pickerOpen = false;
  renderLibraries();
});

// ---- Guide ------------------------------------------------------------------

const PIXELS_PER_MINUTE = 8;
const HALF_HOUR = 1800;
const GUIDE_WINDOW = 8 * 3600;
const GUIDE_STEP = 4 * 3600;
const GUIDE_REFRESH_MS = 60000;
// How far back the guide goes, to look over what was on.
const GUIDE_LOOKBACK = 2 * 3600;
const GUIDE_LOOKAHEAD = 7 * 24 * 3600;

let guideStart = null;
let guideTimer = null;
let guideData = null;
// The program shown in the panel above the grid, by channel and start time so it survives refreshes.
let guidePick = null;
// Set when the guide moves to a new time window, so the next render scrolls to the right place:
// "now" brings the current time into view, "start" shows the start of the window.
let guideNeedsScroll = "now";

function nowSeconds() {
  return Math.floor(Date.now() / 1000);
}

function currentGuideStart() {
  const now = nowSeconds();
  return now - (now % HALF_HOUR);
}

// The earliest the guide can start: the half hour two hours ago.
function earliestGuideStart() {
  return currentGuideStart() - GUIDE_LOOKBACK;
}

function routeGuide() {
  const watching = location.hash.match(/^#\/watch\/(\d+)$/);
  if (watching) {
    show("player-view");
    return tune(Number(watching[1]));
  }
  if (location.hash === "#/guide/add") {
    show("add-channel-view");
    return loadSuggestions();
  }
  const match = location.hash.match(/^#\/guide\/channels\/(new|\d+)$/);
  if (match) {
    show("channel-editor-view");
    return openEditor(match[1] === "new" ? null : Number(match[1]));
  }
  show("guide-view");
  return loadGuide();
}

async function loadGuide() {
  clearTimeout(guideTimer);
  // It opens on the current half hour, and goes back at most two hours from there.
  if (guideStart === null || guideStart < earliestGuideStart()) {
    guideStart = guideStart === null ? currentGuideStart() : earliestGuideStart();
    guideNeedsScroll = "now";
  }
  const guide = await api("GET", `/api/guide?from=${guideStart}&to=${guideStart + GUIDE_WINDOW}`);
  guideData = guide;

  const hasChannels = guide.channels.length > 0;
  $("#guide-empty").hidden = hasChannels;
  $("#guide-board").hidden = !hasChannels;
  $("#guide-tools").hidden = !hasChannels;
  $("#guide-hero").hidden = !hasChannels;
  if (hasChannels) renderGuide(guide);

  guideTimer = setTimeout(() => {
    if (isVisible("guide-view")) loadGuide().catch(() => {});
  }, GUIDE_REFRESH_MS);
}

function clockLabel(seconds) {
  return new Date(seconds * 1000).toLocaleTimeString(undefined, { hour: "numeric", minute: "2-digit" });
}

function durationLabel(seconds) {
  const minutes = Math.round(seconds / 60);
  const hours = Math.floor(minutes / 60);
  const rest = minutes % 60;
  if (hours === 0) return `${rest}m`;
  return rest === 0 ? `${hours}h` : `${hours}h ${rest}m`;
}

// What a guide box shows under its title, as in the apps: "1995 · G · 1h 21m" for a movie,
// "S2-E5 · Episode Name · TV-14 · 30m" for an episode.
function detailsLine(program) {
  const parts = [];
  // A movie's subtitle is its year.
  if (program.type !== "episode" && /^\d+$/.test(program.subtitle ?? "")) parts.push(program.subtitle);
  if (program.season != null && program.episode != null) parts.push(`S${program.season}-E${program.episode}`);
  else if (program.episode != null) parts.push(`E${program.episode}`);
  if (program.episodeTitle) parts.push(program.episodeTitle);
  parts.push(program.officialRating || "Not Rated");
  parts.push(durationLabel(program.end - program.start));
  return parts.join(" · ");
}

function guideOffset(seconds) {
  return ((seconds - guideStart) / 60) * PIXELS_PER_MINUTE;
}

function isOnAir(program, now) {
  return program.start <= now && now < program.end;
}

// Keeps the picked program if it's still in the guide, even once it has ended, so a look back at
// what was on survives the guide's refresh. Otherwise falls back to what's on now,
// on the same channel if there was one, or the first channel.
function resolvePick(guide) {
  const channelOf = (id) => guide.channels.find((c) => c.id === id);
  if (guidePick) {
    const channel = channelOf(guidePick.channelId);
    const program = channel?.programs.find((p) => p.start === guidePick.start);
    if (channel && program) return { channel, program };
  }
  const order = guidePick ? [channelOf(guidePick.channelId), ...guide.channels] : guide.channels;
  for (const channel of order.filter(Boolean)) {
    const program = channel.programs.find((p) => isOnAir(p, guide.now)) ?? channel.programs.find((p) => p.start > guide.now);
    if (program) return { channel, program };
  }
  return null;
}

// Synopses and posters come one program at a time, so browsing the guide stays quick.
// Keyed by channel and start.
const programDetails = new Map();
let overviewFor = null;

async function showOverview(channel, program) {
  const key = `${channel.id}:${program.start}`;
  overviewFor = key;
  const overview = $("#hero-overview");
  let details = programDetails.get(key);
  if (details === undefined) {
    // Keep the old text in place but faded until the new one arrives, so the panel doesn't jump.
    // The poster's placeholder stays the same size, so it doesn't either.
    overview.classList.add("loading");
    showPoster(null);
    details = { overview: null, imageUrl: null };
    try {
      const found = await api("GET", `/api/guide/channels/${channel.id}/programs/${program.start}`);
      details = { overview: found.overview?.trim() || null, imageUrl: found.imageUrl ?? null };
    } catch {
      // A program that has dropped out of the schedule just shows no synopsis.
    }
    programDetails.set(key, details);
    if (programDetails.size > 300) programDetails.delete(programDetails.keys().next().value);
    if (overviewFor !== key) return; // Another program was picked while this one loaded.
  }
  overview.classList.remove("loading");
  overview.textContent = details.overview ?? "";
  overview.hidden = !details.overview;
  showPoster(details.imageUrl);
}

// The poster shows once it has loaded; until then, or without one, the placeholder holds its place.
function showPoster(url) {
  const img = $("#hero-poster-img");
  if (!url) {
    img.hidden = true;
    img.removeAttribute("src");
    return;
  }
  if (img.getAttribute("src") === url && !img.hidden) return;
  img.hidden = true;
  img.onload = () => { if (img.getAttribute("src") === url) img.hidden = false; };
  img.onerror = () => { img.hidden = true; };
  img.src = url;
}

function renderHero(pick, now) {
  const hero = $("#guide-hero");
  hero.hidden = !pick;
  if (!pick) return;
  const { channel, program } = pick;
  if (channel.color) hero.style.setProperty("--channel", channel.color);
  else hero.style.removeProperty("--channel");

  const onAir = isOnAir(program, now);
  const when = onAir ? "On now"
    : program.end <= now ? "Earlier"
    : program.start - now < 3600 ? `Starts in ${Math.max(1, Math.round((program.start - now) / 60))} min`
    : "Later";
  $("#hero-eyebrow").textContent = `${channel.number} ${channel.name} · ${when}`;
  $("#hero-title").textContent = program.title;
  // Movies' subtitles are just their year, which the details line already covers.
  const subtitle = program.type === "episode" ? program.subtitle ?? "" : "";
  $("#hero-subtitle").textContent = subtitle;
  $("#hero-subtitle").hidden = !subtitle;
  $("#hero-meta").textContent = [
    `${clockLabel(program.start)} – ${clockLabel(program.end)}`,
    program.type === "movie" ? program.year : null,
    program.genres?.[0],
    durationLabel(program.end - program.start),
    program.officialRating || program.rating,
  ].filter(Boolean).join(" · ");

  showOverview(channel, program);

  $("#hero-watch").href = `#/watch/${channel.id}`;
  $("#hero-watch-label").textContent = onAir ? "Watch Live" : `Watch ${channel.name} live`;
}

function pickProgram(channel, program) {
  guidePick = { channelId: channel.id, start: program.start };
  renderHero({ channel, program }, guideData.now);
  for (const block of $("#guide-inner").querySelectorAll(".guide-program")) {
    const picked = Number(block.dataset.channel) === channel.id && Number(block.dataset.start) === program.start;
    block.classList.toggle("picked", picked);
    block.setAttribute("aria-pressed", String(picked));
  }
  markPickedRow();
}

// The picked program's channel gets the stronger wash, as the on-air program does.
function markPickedRow() {
  for (const row of $("#guide-inner").querySelectorAll(".guide-row[data-channel]")) {
    row.classList.toggle("picked", Number(row.dataset.channel) === guidePick?.channelId);
  }
}

function renderGuide(guide) {
  const inner = $("#guide-inner");
  const trackWidth = (GUIDE_WINDOW / 60) * PIXELS_PER_MINUTE;
  const windowEnd = guideStart + GUIDE_WINDOW;
  inner.replaceChildren();
  inner.style.width = `calc(var(--guide-label) + ${trackWidth}px)`;

  $("#guide-date").textContent = new Date(guideStart * 1000)
    .toLocaleDateString(undefined, { weekday: "long", month: "long", day: "numeric" });
  $("#guide-earlier").disabled = guideStart <= earliestGuideStart();
  $("#guide-later").disabled = guideStart + GUIDE_STEP > guide.now + GUIDE_LOOKAHEAD - GUIDE_WINDOW;

  const pick = resolvePick(guide);
  guidePick = pick ? { channelId: pick.channel.id, start: pick.program.start } : null;
  renderHero(pick, guide.now);

  const makeTrack = () => {
    const track = document.createElement("div");
    track.className = "guide-track";
    track.style.width = `${trackWidth}px`;
    return track;
  };

  const header = document.createElement("div");
  header.className = "guide-row guide-times";
  const corner = document.createElement("div");
  corner.className = "guide-channel";
  corner.textContent = "Channel";
  const times = makeTrack();
  for (let t = guideStart; t < windowEnd; t += HALF_HOUR) {
    const label = document.createElement("span");
    label.className = "guide-time";
    label.style.left = `${guideOffset(t)}px`;
    label.textContent = clockLabel(t);
    times.append(label);
  }
  header.append(corner, times);
  inner.append(header);

  for (const channel of guide.channels) {
    const row = document.createElement("div");
    row.className = "guide-row";
    row.dataset.channel = channel.id;
    row.classList.toggle("picked", guidePick?.channelId === channel.id);
    if (channel.color) row.style.setProperty("--channel", channel.color);

    const cell = document.createElement("div");
    cell.className = "guide-channel";
    const link = document.createElement("a");
    link.className = "guide-watch";
    link.href = `#/watch/${channel.id}`;
    link.title = `Watch ${channel.name}`;
    const edit = document.createElement("a");
    edit.className = "guide-edit";
    edit.href = `#/guide/channels/${channel.id}`;
    edit.title = `Edit ${channel.name}`;
    edit.setAttribute("aria-label", `Edit ${channel.name}`);
    edit.textContent = "✎";
    cell.append(link, edit);
    const number = document.createElement("b");
    number.textContent = channel.number;
    link.append(number);
    const name = document.createElement("span");
    name.textContent = channel.name;
    link.append(name);

    const track = makeTrack();
    for (const program of channel.programs) {
      const left = Math.max(0, guideOffset(program.start));
      const right = Math.min(trackWidth, guideOffset(program.end));
      const onAir = isOnAir(program, guide.now);
      const picked = guidePick?.channelId === channel.id && guidePick.start === program.start;
      const block = document.createElement("button");
      block.type = "button";
      block.className = "guide-program";
      block.classList.toggle("on-air", onAir);
      block.classList.toggle("past", program.end <= guide.now);
      block.classList.toggle("picked", picked);
      block.setAttribute("aria-pressed", String(picked));
      block.dataset.channel = channel.id;
      block.dataset.start = program.start;
      block.style.left = `${left}px`;
      block.style.width = `${Math.max(0, right - left - 6)}px`;
      block.title = [program.title, program.subtitle, `${clockLabel(program.start)} – ${clockLabel(program.end)}`]
        .filter(Boolean).join("\n");
      // The first click shows a program's details; clicking the one on now again tunes in.
      block.addEventListener("click", () => {
        if (block.classList.contains("picked") && isOnAir(program, nowSeconds())) {
          location.hash = `#/watch/${channel.id}`;
        } else {
          pickProgram(channel, program);
        }
      });

      const title = document.createElement("strong");
      title.textContent = program.title;
      block.append(title);
      const small = document.createElement("small");
      small.textContent = detailsLine(program);
      block.append(small);
      track.append(block);
    }
    if (channel.programs.length === 0) {
      const none = document.createElement("span");
      none.className = "guide-none";
      none.textContent = "Nothing scheduled";
      track.append(none);
    }

    row.append(cell, track);
    inner.append(row);
  }

  if (guide.now >= guideStart && guide.now < windowEnd) {
    const line = document.createElement("div");
    line.className = "guide-now-line";
    line.style.left = `calc(var(--guide-label) + ${guideOffset(guide.now)}px)`;
    inner.append(line);
  }

  // On narrow screens, bring the current time into view rather than the start of the half hour.
  if (guideNeedsScroll) {
    const toStart = guideNeedsScroll === "start";
    guideNeedsScroll = null;
    const scroll = $("#guide-scroll");
    const label = $(".guide-channel").offsetWidth;
    const visible = scroll.clientWidth - label;
    const nowAt = guideOffset(guide.now);
    const inWindow = guide.now >= guideStart && guide.now < windowEnd;
    scroll.scrollLeft = !toStart && inWindow && nowAt > visible / 3 ? nowAt - visible / 4 : 0;
  }
}

function moveGuide(start, scrollTo = "now") {
  guideStart = start;
  guideNeedsScroll = scrollTo;
  loadGuide().catch(() => {});
}

$("#guide-earlier").addEventListener("click", () => moveGuide(Math.max(earliestGuideStart(), guideStart - GUIDE_STEP), "start"));
$("#guide-later").addEventListener("click", () => moveGuide(guideStart + GUIDE_STEP));
$("#guide-now").addEventListener("click", () => {
  guidePick = null;
  moveGuide(currentGuideStart());
});

// The clock in the top bar.
function tickClock() {
  const now = new Date();
  $("#clock").dateTime = now.toISOString();
  $("#clock").textContent = now.toLocaleTimeString(undefined, { hour: "numeric", minute: "2-digit" });
  setTimeout(tickClock, (60 - now.getSeconds()) * 1000 + 50);
}
tickClock();

// ---- Player -------------------------------------------------------------------

const playerVideo = $("#player-video");
const MAX_LEADING_GAP = 10;
let stream = null; // What's playing now: its ID, player, program and whether it's following the live position.
let tuneRequest = 0;
let tuneRetries = 0;

const infoPanel = $("#player-info");
let infoRequest = 0;

function setInfoOpen(open) {
  infoPanel.hidden = !open;
  $("#player-info-toggle").setAttribute("aria-expanded", String(open));
  if (!open) infoRequest++; // Ignore any answer still on its way.
}

function infoElement(tag, text, className) {
  const element = document.createElement(tag);
  element.textContent = text;
  if (className) element.className = className;
  return element;
}

function runtimeLabel(minutes) {
  if (minutes < 60) return `${minutes}m`;
  return minutes % 60 ? `${Math.floor(minutes / 60)}h ${minutes % 60}m` : `${Math.floor(minutes / 60)}h`;
}

function renderInfo(info) {
  const episodeNumber = info.season != null && info.episode != null ? `S${info.season}E${info.episode}` : null;
  // Jellyfin keeps air dates as whole days, so reading them in UTC gives the right day everywhere.
  const aired = info.airDate
    ? new Date(info.airDate).toLocaleDateString(undefined, { dateStyle: "medium", timeZone: "UTC" })
    : null;
  const meta = [
    episodeNumber ? aired : info.year,
    info.officialRating,
    info.runtimeMinutes ? runtimeLabel(info.runtimeMinutes) : null,
    info.communityRating ? `★ ${info.communityRating.toFixed(1)}` : null,
  ].filter(Boolean);

  const parts = [infoElement("h2", info.show ? `${info.show}` : info.title)];
  if (info.show) parts.push(infoElement("p", [episodeNumber, info.title].filter(Boolean).join(" · "), "player-info-episode"));
  if (meta.length > 0) parts.push(infoElement("p", meta.join(" · "), "muted"));
  if (info.tagline) parts.push(infoElement("p", info.tagline, "player-info-tagline"));
  parts.push(infoElement("p", info.overview || "Jellyfin has no description for this program."));
  if (info.showOverview) {
    parts.push(infoElement("h3", "About the show"), infoElement("p", info.showOverview));
  }

  const facts = document.createElement("dl");
  facts.className = "facts";
  const addFact = (label, value) => { if (value) facts.append(infoElement("dt", label), infoElement("dd", value)); };
  addFact("Genres", info.genres.join(", "));
  addFact(info.show ? "Network" : "Studio", info.studios.join(", "));
  addFact(info.directors.length > 1 ? "Directors" : "Director", info.directors.join(", "));
  addFact("Cast", info.cast.map((c) => (c.role ? `${c.name} (${c.role})` : c.name)).join(", "));
  if (facts.children.length > 0) parts.push(facts);

  infoPanel.replaceChildren(...parts);
}

async function loadInfo() {
  if (!stream) return;
  const request = ++infoRequest;
  infoPanel.replaceChildren(infoElement("p", "Loading…", "muted"));
  try {
    const info = await api("GET", `/api/play/${stream.playId}/info`);
    if (request === infoRequest) renderInfo(info);
  } catch (err) {
    if (request === infoRequest) infoPanel.replaceChildren(infoElement("p", err.message, "error"));
  }
}

$("#player-info-toggle").addEventListener("click", () => {
  const open = infoPanel.hidden;
  setInfoOpen(open);
  if (open) loadInfo();
});

function showPlayerError(message) {
  $("#player-error").hidden = !message;
  $("#player-error").textContent = message ?? "";
}

function stopStream() {
  if (!stream) return;
  clearTimeout(stream.liveTimer);
  stream.hls?.destroy();
  playerVideo.removeAttribute("src");
  playerVideo.load();
  // Tells Jellyfin to stop encoding. keepalive lets it finish even if the tab is closing.
  fetch(`/api/play/${stream.playId}`, { method: "DELETE", keepalive: true, credentials: "same-origin" }).catch(() => {});
  stream = null;
}

function leavePlayer() {
  setInfoOpen(false);
  tuneRequest++;
  tuneRetries = 0;
  stopStream();
}

function serverNow() {
  return nowSeconds() + stream.clockOffset;
}

function setLive(live) {
  stream.live = live;
  clearTimeout(stream.liveTimer);
  $("#player-restart").hidden = !live;
  $("#player-live").hidden = live;
  if (live) {
    // On to whatever's next when this program's slot ends, as on real TV.
    const remaining = stream.program.end - serverNow();
    stream.liveTimer = setTimeout(() => tune(stream.channelId), (remaining + 1) * 1000);
  }
}

function renderNowPlaying(start) {
  $("#player-channel").textContent = `${start.channel.number} ${start.channel.name}`;
  $("#player-title").textContent = start.program.title;
  $("#player-detail").textContent = [start.program.subtitle, `${clockLabel(start.program.start)} – ${clockLabel(start.program.end)}`]
    .filter(Boolean).join(" · ");
}

function startVideo() {
  // Browsers can refuse to start with sound; the player's own controls still work then.
  playerVideo.play().catch(() => {});
}

// A stream's first frame can land a moment after zero, and a seek to zero would then wait forever.
function skipLeadingGap() {
  if (!playerVideo.seeking) return;
  for (let i = 0; i < playerVideo.buffered.length; i++) {
    const start = playerVideo.buffered.start(i);
    if (start > playerVideo.currentTime && start - playerVideo.currentTime < MAX_LEADING_GAP) {
      playerVideo.currentTime = start;
      return;
    }
  }
}

function attachStream(url, offset) {
  if (window.Hls?.isSupported()) {
    // The worker is off so the security policy doesn't need to allow scripts from blob: URLs.
    const hls = new Hls({ enableWorker: false, startPosition: offset });
    stream.hls = hls;
    hls.on(Hls.Events.MANIFEST_PARSED, startVideo);
    hls.on(Hls.Events.FRAG_BUFFERED, skipLeadingGap);
    hls.on(Hls.Events.ERROR, (_, data) => {
      if (data.response?.code === 410) return stoppedFromSettings();
      if (data.fatal) handleStreamFailure();
    });
    hls.loadSource(url);
    hls.attachMedia(playerVideo);
  } else if (playerVideo.canPlayType("application/vnd.apple.mpegurl")) {
    playerVideo.src = url; // Safari plays HLS itself.
    playerVideo.addEventListener("loadedmetadata", () => {
      playerVideo.currentTime = offset;
      startVideo();
    }, { once: true });
  } else {
    showPlayerError("This browser can't play the stream.");
  }
}

// An admin stopped this stream under Settings -> Streams. Don't quietly tune in again.
function stoppedFromSettings() {
  if (!stream) return;
  stopStream();
  showPlayerError("This stream was stopped from Settings. Choose the channel again to keep watching.");
}

function handleStreamFailure() {
  if (!stream) return;
  const { channelId } = stream;
  if (tuneRetries++ < 1) {
    tune(channelId); // Often just a stream that went idle during a long pause.
  } else {
    stopStream();
    showPlayerError("The stream stopped. Check that Jellyfin is running, then try again.");
  }
}

async function tune(channelId) {
  const request = ++tuneRequest;
  stopStream();
  showPlayerError(null);
  $("#player-restart").hidden = true;
  $("#player-live").hidden = true;

  let start;
  try {
    start = await api("POST", `/api/channels/${channelId}/play`);
  } catch (err) {
    if (request === tuneRequest) showPlayerError(err.message);
    return;
  }
  if (request !== tuneRequest) { // Changed channel or left while this was on its way.
    fetch(`/api/play/${start.playId}`, { method: "DELETE", credentials: "same-origin" }).catch(() => {});
    return;
  }

  stream = {
    channelId,
    playId: start.playId,
    program: start.program,
    clockOffset: start.now - nowSeconds(),
    hls: null,
    liveTimer: null,
    live: true,
  };
  renderNowPlaying(start);
  setLive(true);
  attachStream(start.url, start.offsetSeconds);
  if (!infoPanel.hidden) loadInfo(); // Still open from the last program, so show this one.
}

playerVideo.addEventListener("playing", () => { tuneRetries = 0; });
playerVideo.addEventListener("ended", () => { if (stream) tune(stream.channelId); });
playerVideo.addEventListener("error", () => { if (stream && !stream.hls && playerVideo.error) handleStreamFailure(); });

$("#player-restart").addEventListener("click", () => {
  if (!stream) return;
  setLive(false);
  playerVideo.currentTime = 0;
  startVideo();
});

$("#player-live").addEventListener("click", () => {
  if (!stream) return;
  if (serverNow() >= stream.program.end) return void tune(stream.channelId);
  playerVideo.currentTime = serverNow() - stream.program.start;
  setLive(true);
  startVideo();
});

window.addEventListener("pagehide", () => stopStream());

// ---- Suggested channels -------------------------------------------------------

function showSuggestionsError(message) {
  const error = $("#suggestions-error");
  error.hidden = !message;
  error.textContent = message ?? "";
}

async function loadSuggestions() {
  showSuggestionsError(null);
  const suggestions = await api("GET", "/api/channels/suggestions");
  const container = $("#suggestions");
  container.replaceChildren();

  if (suggestions.length === 0) {
    const none = document.createElement("p");
    none.className = "muted";
    none.textContent = "No more suggestions for this library. You can still build your own.";
    container.append(none);
    return;
  }

  const groups = Map.groupBy(suggestions, (s) => s.group);
  for (const [group, items] of groups) {
    const section = document.createElement("section");
    section.className = "card suggestion-group";
    const heading = document.createElement("h2");
    heading.textContent = group;
    section.append(heading);

    for (const suggestion of items) {
      const row = document.createElement("div");
      row.className = "suggestion";
      const text = document.createElement("div");
      text.textContent = suggestion.name;
      const detail = document.createElement("small");
      detail.textContent = suggestion.detail;
      text.append(detail);

      const add = document.createElement("button");
      add.type = "button";
      add.className = "secondary";
      add.textContent = "Add";
      add.setAttribute("aria-label", `Add ${suggestion.name}`);
      add.addEventListener("click", async () => {
        showSuggestionsError(null);
        add.disabled = true;
        try {
          await api("POST", "/api/channels", { name: suggestion.name, ...suggestion.definition, suggested: true });
          add.textContent = "Added";
        } catch (err) {
          add.disabled = false;
          showSuggestionsError(err.message);
        }
      });

      row.append(text, add);
      section.append(row);
    }
    container.append(section);
  }
}

// ---- Channel builder -----------------------------------------------------------

const TITLES_SHOWN = 200;
const KEYWORDS_SHOWN = 30;
const channelForm = $("#channel-form");
let airOrderChosen = false;
let automaticColor = null;
const catalogs = new Map();
let editingChannel = null;
let pickedTitles = new Set();
let previewTimer = null;
let previewRequest = 0;

async function loadCatalog(contentType) {
  if (!catalogs.has(contentType)) {
    catalogs.set(contentType, await api("GET", `/api/catalog?contentType=${contentType}`));
  }
  return catalogs.get(contentType);
}

function currentChannelBody() {
  const data = new FormData(channelForm);
  const optional = (name) => (data.get(name) ? Number(data.get(name)) : null);
  const checkedIn = (selector) => [...$(selector).querySelectorAll("input:checked")].map((box) => box.value);
  const mode = data.get("mode");
  return {
    name: data.get("name"),
    number: optional("number"),
    contentType: data.get("contentType"),
    mode,
    yearFrom: mode === "filter" ? optional("yearFrom") : null,
    yearBefore: mode === "filter" ? optional("yearBefore") : null,
    genres: mode === "filter" ? checkedIn("#genre-options") : [],
    studios: mode === "filter" ? checkedIn("#studio-options") : [],
    ratings: mode === "filter" ? checkedIn("#rating-options") : [],
    minScore: mode === "filter" ? optional("minScore") : null,
    minMinutes: mode === "filter" ? optional("minMinutes") : null,
    maxMinutes: mode === "filter" ? optional("maxMinutes") : null,
    addedWithinDays: mode === "filter" ? optional("addedWithinDays") : null,
    keywords: mode === "filter" ? mergeEntries(checkedIn("#keyword-options"), data.get("extraKeywords")) : [],
    people: mode === "filter" ? mergeEntries(checkedIn("#people-options"), data.get("extraPeople")) : [],
    similarCount: mode === "similar" ? optional("similarCount") : null,
    itemIds: mode === "pick" || mode === "similar" ? [...pickedTitles]
      : mode === "collection" ? checkedIn("#collection-options") : [],
    airOrder: data.get("airOrder"),
    color: data.get("colorMode") === "custom" ? data.get("color") : null,
  };
}

// Chips plus anything typed, comma-separated, without repeats.
function mergeEntries(checked, typed) {
  const entries = [...checked, ...(typed ?? "").split(",").map((entry) => entry.trim()).filter(Boolean)];
  return entries.filter((entry, i) => entries.findIndex((e) => e.toLowerCase() === entry.toLowerCase()) === i);
}

function renderChips(container, facets, selected) {
  container.replaceChildren();
  // Keep earlier choices visible even if they've dropped out of the most common values.
  const extra = selected.filter((value) => !facets.some((f) => f.name.toLowerCase() === value.toLowerCase()));
  for (const facet of [...extra.map((name) => ({ name, count: 0 })), ...facets]) {
    const label = document.createElement("label");
    const box = document.createElement("input");
    box.type = "checkbox";
    box.value = facet.name;
    box.checked = selected.some((value) => value.toLowerCase() === facet.name.toLowerCase());
    const text = document.createTextNode(` ${facet.name} `);
    const count = document.createElement("small");
    count.textContent = facet.count || "";
    label.append(box, text, count);
    container.append(label);
  }
}

function renderTitleList() {
  const contentType = new FormData(channelForm).get("contentType");
  const catalog = catalogs.get(contentType);
  if (!catalog) return;

  const query = $("#title-search").value.trim().toLowerCase();
  const matches = catalog.items.filter((item) => item.title.toLowerCase().includes(query));
  const shown = matches.slice(0, TITLES_SHOWN);
  const list = $("#title-options");
  list.replaceChildren();

  for (const item of shown) {
    const row = document.createElement("li");
    const label = document.createElement("label");
    const box = document.createElement("input");
    box.type = "checkbox";
    box.value = item.id;
    box.checked = pickedTitles.has(item.id);
    box.addEventListener("change", () => {
      if (box.checked) pickedTitles.add(item.id); else pickedTitles.delete(item.id);
      updateTitleCount(matches.length, shown.length);
      schedulePreview();
    });
    const text = document.createElement("span");
    text.textContent = item.title;
    const detail = document.createElement("small");
    detail.textContent = [item.year, item.episodeCount ? plural(item.episodeCount, "episode") : null]
      .filter(Boolean).join(" · ");
    text.append(detail);
    label.append(box, text);
    row.append(label);
    list.append(row);
  }
  updateTitleCount(matches.length, shown.length);
}

function updateTitleCount(matching, shown) {
  const limited = shown < matching ? ` Showing the first ${shown} of ${matching.toLocaleString()}; search to narrow it down.` : "";
  $("#title-count").textContent = `${pickedTitles.size.toLocaleString()} selected.${limited}`;
}

function renderCollectionList(catalog, contentType, selected) {
  const list = $("#collection-options");
  list.replaceChildren();
  for (const collection of catalog.collections) {
    const row = document.createElement("li");
    const label = document.createElement("label");
    const box = document.createElement("input");
    box.type = "checkbox";
    box.value = collection.id;
    box.checked = selected.includes(collection.id);
    const text = document.createElement("span");
    text.textContent = collection.name;
    const detail = document.createElement("small");
    detail.textContent = plural(collection.count, contentType === "shows" ? "show" : "movie");
    text.append(detail);
    label.append(box, text);
    row.append(label);
    list.append(row);
  }
  list.hidden = catalog.collections.length === 0;
  $("#collection-empty").hidden = catalog.collections.length > 0;
  $("#collection-empty").textContent =
    `No collections with ${contentType} yet. Create one in Jellyfin, include Collections under Settings → Library, then run a library scan.`;
}

async function renderContentOptions(selected = {}) {
  const contentType = new FormData(channelForm).get("contentType");
  const catalog = await loadCatalog(contentType);
  renderChips($("#genre-options"), catalog.genres, selected.genres ?? []);
  renderChips($("#studio-options"), catalog.studios, selected.studios ?? []);
  renderChips($("#rating-options"), catalog.ratings, selected.ratings ?? []);
  renderChips($("#keyword-options"), catalog.keywords.slice(0, KEYWORDS_SHOWN), selected.keywords ?? []);
  renderChips($("#people-options"), catalog.people, selected.people ?? []);
  renderCollectionList(catalog, contentType, selected.collections ?? []);
  $("#studio-label").textContent = contentType === "shows" ? "Networks" : "Studios";
  $("#length-hint").textContent = contentType === "shows"
    ? "Scores are Jellyfin's community ratings, out of 10. For shows, length means a typical episode."
    : "Scores are Jellyfin's community ratings, out of 10.";
  $("#year-hint").textContent = catalog.minYear
    ? `Your library runs from ${catalog.minYear} to ${catalog.maxYear}. "Before" isn't included: from 1980, before 1990 means the 1980s.`
    : "";
  renderTitleList();
}

function syncEditorMode() {
  const mode = new FormData(channelForm).get("mode");
  for (const section of channelForm.querySelectorAll("[data-mode]")) {
    section.hidden = !section.dataset.mode.split(" ").includes(mode);
  }
}

function schedulePreview() {
  clearTimeout(previewTimer);
  previewTimer = setTimeout(updatePreview, 250);
}

function syncColorMode() {
  const custom = new FormData(channelForm).get("colorMode") === "custom";
  channelForm.elements.color.hidden = !custom;
  $("#color-auto-swatch").hidden = custom;
}

function showAutomaticColor(color) {
  automaticColor = color;
  $("#color-auto-swatch").style.background = color;
}

async function updatePreview() {
  const body = currentChannelBody();
  const preview = $("#channel-preview");
  if (body.mode !== "filter" && body.itemIds.length === 0) {
    preview.textContent = body.mode === "pick" ? "Choose at least one title."
      : body.mode === "similar" ? "Choose at least one title to start from."
      : "Choose at least one collection.";
    return;
  }

  const request = ++previewRequest;
  try {
    const query = editingChannel ? `?channelId=${editingChannel.id}` : "";
    const result = await api("POST", `/api/channels/preview${query}`, body);
    if (request !== previewRequest) return; // A newer preview is on its way.
    showAutomaticColor(result.automaticColor);
    if (result.count === 0) {
      preview.textContent = "Nothing in your library matches this yet.";
      return;
    }
    const size = body.contentType === "shows"
      ? `${plural(result.count, "show")}, ${plural(result.episodes, "episode")}`
      : plural(result.count, "movie");
    preview.textContent = `${size}, about ${plural(result.hours, "hour")} of programming. Includes ${result.samples.join(", ")}.`;
  } catch (err) {
    if (request === previewRequest) preview.textContent = err.message;
  }
}

async function openEditor(channelId) {
  channelForm.reset();
  airOrderChosen = false;
  setMessage(channelForm, null);
  $("#title-search").value = "";
  catalogs.clear(); // The index may have changed since the last visit.
  pickedTitles = new Set();
  editingChannel = channelId === null ? null : await api("GET", `/api/channels/${channelId}`);

  $("#editor-title").textContent = editingChannel ? `Edit ${editingChannel.name}` : "Build a channel";
  $("#channel-delete").hidden = !editingChannel;
  channelForm.elements.number.placeholder = "Auto";

  if (editingChannel) {
    const fields = channelForm.elements;
    fields.name.value = editingChannel.name;
    fields.number.value = editingChannel.number;
    fields.contentType.value = editingChannel.contentType;
    fields.mode.value = editingChannel.mode;
    fields.airOrder.value = editingChannel.airOrder;
    fields.colorMode.value = editingChannel.colorCustom ? "custom" : "auto";
    fields.color.value = editingChannel.color ?? fields.color.value;
    showAutomaticColor(editingChannel.color);
    fields.yearFrom.value = editingChannel.yearFrom ?? "";
    fields.yearBefore.value = editingChannel.yearBefore ?? "";
    fields.minScore.value = editingChannel.minScore ?? "";
    fields.minMinutes.value = editingChannel.minMinutes ?? "";
    fields.maxMinutes.value = editingChannel.maxMinutes ?? "";
    fields.addedWithinDays.value = editingChannel.addedWithinDays ?? "";
    fields.similarCount.value = editingChannel.similarCount ?? 30;
    if (editingChannel.mode === "pick" || editingChannel.mode === "similar") pickedTitles = new Set(editingChannel.itemIds);
  }
  // Open the extra filters when the channel already uses one, so nothing set is out of sight.
  $("#more-filters").open = Boolean(editingChannel && (
    editingChannel.ratings.length || editingChannel.keywords.length || editingChannel.people.length ||
    editingChannel.minScore != null || editingChannel.minMinutes != null || editingChannel.maxMinutes != null ||
    editingChannel.addedWithinDays != null));

  syncEditorMode();
  syncColorMode();
  await renderContentOptions({
    genres: editingChannel?.genres,
    studios: editingChannel?.studios,
    ratings: editingChannel?.ratings,
    keywords: editingChannel?.keywords,
    people: editingChannel?.people,
    collections: editingChannel?.mode === "collection" ? editingChannel.itemIds : [],
  });
  await updatePreview();
}

channelForm.addEventListener("change", (event) => {
  const name = event.target.name;
  if (name === "contentType") {
    pickedTitles = new Set(); // Titles and categories belong to one content type.
    // A new channel starts on the usual order for its type until the admin picks one.
    if (!editingChannel && !airOrderChosen) {
      channelForm.elements.airOrder.value = event.target.value === "shows" ? "oldest" : "random";
    }
    renderContentOptions().then(schedulePreview).catch((err) => setMessage(channelForm, "error", err.message));
    return;
  }
  if (name === "airOrder") { airOrderChosen = true; return; }
  if (name === "color") return;
  if (name === "colorMode") {
    // Start from the color the channel would get anyway.
    if (event.target.value === "custom" && automaticColor && !editingChannel?.colorCustom) {
      channelForm.elements.color.value = automaticColor;
    }
    syncColorMode();
    return;
  }
  if (name === "mode") syncEditorMode();
  schedulePreview();
});

const PREVIEW_ON_TYPING = ["yearFrom", "yearBefore", "minScore", "minMinutes", "maxMinutes", "extraKeywords", "extraPeople", "similarCount"];

channelForm.addEventListener("input", (event) => {
  if (PREVIEW_ON_TYPING.includes(event.target.name)) schedulePreview();
});

$("#title-search").addEventListener("input", renderTitleList);

channelForm.addEventListener("submit", async (event) => {
  event.preventDefault();
  setMessage(channelForm, null);
  const path = editingChannel ? `/api/channels/${editingChannel.id}` : "/api/channels";
  try {
    await busy([$("#channel-save")], () => api(editingChannel ? "PUT" : "POST", path, currentChannelBody()));
    location.hash = "#/guide";
  } catch (err) {
    setMessage(channelForm, "error", err.message);
  }
});

$("#channel-delete").addEventListener("click", async () => {
  if (!editingChannel || !confirm(`Delete ${editingChannel.name}? Its schedule goes with it.`)) return;
  try {
    await api("DELETE", `/api/channels/${editingChannel.id}`);
    location.hash = "#/guide";
  } catch (err) {
    setMessage(channelForm, "error", err.message);
  }
});

// ---- One-time setup wizard --------------------------------------------------

// Set when the user moves back a step; otherwise the step comes from server state.
let wizardStep = null;

async function loadWizard() {
  mountLibraryPanels($("#wizard-slot"));
  $("#save-btn").textContent = "Save and continue";
  await loadConnection();
  libraries = await api("GET", "/api/libraries");
  renderLibraries();

  const step = wizardStep ?? (
    libraries.selectionConfirmed ? 3 : libraries.configured && libraries.reachable ? 2 : 1);

  $("#jellyfin-card").hidden = step !== 1;
  if (step !== 2) $("#libraries-card").hidden = true;
  $("#library-back").hidden = step !== 2;
  $("#wizard-scan").hidden = step !== 3;
  for (const item of document.querySelectorAll("#wizard-steps li")) {
    const number = Number(item.dataset.step);
    item.classList.toggle("current", number === step);
    item.classList.toggle("done", number < step);
    if (number === step) item.setAttribute("aria-current", "step"); else item.removeAttribute("aria-current");
  }

  if (step === 3) await refreshTasks();
}

function wizardOnScanStep() {
  return isVisible("wizard-view") && !$("#wizard-scan").hidden;
}

async function updateWizardScan() {
  const task = tasksState.tasks.find((t) => t.key === SCAN_TASK);
  const progress = $("#wizard-progress");
  const error = $("#wizard-scan-error");

  if (task.running) {
    $("#wizard-scan-status").textContent = progressText(task.running);
    if (task.running.total) {
      progress.max = task.running.total;
      progress.value = task.running.processed;
    } else {
      progress.removeAttribute("value");
    }
    progress.hidden = false;
    error.hidden = true;
    $("#wizard-scan-actions").hidden = true;
    pollTimer = setTimeout(refreshTasks, POLL_RUNNING_MS);
    return;
  }

  const session = await api("GET", "/api/session");
  if (session.setupComplete) {
    history.replaceState(null, "", "#/guide");
    await route();
    return;
  }

  const lastRun = task.recentRuns[0];
  progress.hidden = true;
  $("#wizard-scan-status").textContent = lastRun ? "The first scan didn't finish." : "The first scan hasn't started.";
  error.hidden = !lastRun?.error;
  error.textContent = lastRun?.error ?? "";
  $("#wizard-scan-actions").hidden = false;
  pollTimer = setTimeout(refreshTasks, POLL_IDLE_MS);
}

function showWizardScanError(message) {
  const error = $("#wizard-scan-error");
  error.hidden = false;
  error.textContent = message;
}

$("#wizard-retry").addEventListener("click", () => runTask(SCAN_TASK, showWizardScanError));

$("#wizard-change").addEventListener("click", () => {
  wizardStep = 2;
  pickerOpen = true;
  loadWizard().catch((err) => showWizardScanError(err.message));
});

$("#library-back").addEventListener("click", () => {
  wizardStep = 1;
  loadWizard().catch((err) => setMessage(libraryForm, "error", err.message));
});

// ---- Tasks and scan status --------------------------------------------------

const STATUS_LABELS = {
  running: "Running", succeeded: "Succeeded", partial: "Finished with errors", failed: "Failed",
  cancelled: "Stopped", interrupted: "Interrupted",
};
const TRIGGER_LABELS = {
  initial: "First scan", selection: "Libraries changed", manual: "Manual", scheduled: "Scheduled",
};

let tasksState = null;
let pollTimer = null;
const taskCards = new Map();

function progressText(running) {
  const count = running.total != null
    ? ` (${running.processed.toLocaleString()} of ${running.total.toLocaleString()})`
    : "";
  return `${running.message ?? "Working…"}${count}`;
}

function nextRunText(task) {
  if (task.running) return "After this run finishes";
  if (task.notReadyReason) return task.notReadyReason;
  if (!task.enabled) return "Off. Runs only when you start it.";
  if (!task.nextRunAt) return "Not scheduled yet";
  return new Date(task.nextRunAt) <= new Date() ? "Any moment now" : formatTime(task.nextRunAt);
}

function lastRunText(run) {
  if (!run) return "Never";
  return `${formatTime(run.finishedAt ?? run.startedAt)}: ${STATUS_LABELS[run.status] ?? run.status}`;
}

async function refreshTasks() {
  clearTimeout(pollTimer);
  const wasRunning = tasksState?.tasks.some((t) => t.running) ?? false;
  try {
    tasksState = await api("GET", "/api/tasks");
  } catch {
    return; // Signed out or server gone; route() or the next page load takes over.
  }
  const running = tasksState.tasks.some((t) => t.running);

  renderScanStatus();
  renderTasks();

  if (isVisible("wizard-view")) {
    if (wizardOnScanStep()) await updateWizardScan();
    return;
  }
  if (wasRunning && !running && libraryPageVisible()) {
    await loadLibraries();
    return;
  }
  if (libraryPageVisible() || tasksPageVisible()) {
    pollTimer = setTimeout(refreshTasks, running ? POLL_RUNNING_MS : POLL_IDLE_MS);
  }
}

function renderScanStatus() {
  const task = tasksState.tasks.find((t) => t.key === SCAN_TASK);
  if (!task) return;

  const lastRun = task.running ? null : task.recentRuns[0];
  const status = $("#scan-status");
  status.classList.toggle("running", Boolean(task.running));
  if (task.running) {
    status.textContent = `Scanning: ${progressText(task.running)}`;
  } else if (lastRun) {
    const next = task.enabled && !task.notReadyReason ? ` Next scan: ${nextRunText(task)}.` : "";
    status.textContent = `${lastRunText(lastRun)}. ${lastRun.summary ?? ""}${next}`;
  } else {
    status.textContent = "No scan has run yet.";
  }

  const error = $("#scan-error");
  error.hidden = !lastRun?.error;
  error.textContent = lastRun?.error ?? "";

  $("#scan-now").hidden = Boolean(task.running);
  $("#scan-cancel").hidden = !task.running;
}

$("#scan-now").addEventListener("click", () => runTask(SCAN_TASK, (message) => {
  const error = $("#scan-error");
  error.hidden = false;
  error.textContent = message;
}));

$("#scan-cancel").addEventListener("click", () => cancelTask(SCAN_TASK));

async function runTask(key, onError) {
  try {
    await api("POST", `/api/tasks/${key}/run`);
    await refreshTasks();
  } catch (err) {
    onError(err.message);
  }
}

async function cancelTask(key) {
  try {
    await api("POST", `/api/tasks/${key}/cancel`);
  } catch {
    // It finished on its own; the refresh below shows that.
  }
  await refreshTasks();
}

function intervalParts(minutes) {
  if (minutes % 1440 === 0) return { every: minutes / 1440, unit: "1440" };
  if (minutes % 60 === 0) return { every: minutes / 60, unit: "60" };
  return { every: minutes, unit: "1" };
}

function buildTaskCard(task) {
  const card = $("#task-template").content.firstElementChild.cloneNode(true);
  $('[data-field="name"]', card).textContent = task.name;
  $('[data-field="description"]', card).textContent = task.description;

  const form = $("form", card);
  const fillForm = (source) => {
    const { every, unit } = intervalParts(source.intervalMinutes);
    form.elements.enabled.checked = source.enabled;
    form.elements.every.value = every;
    form.elements.unit.value = unit;
  };
  fillForm(task);

  form.addEventListener("submit", async (event) => {
    event.preventDefault();
    setMessage(form, null);
    const intervalMinutes = Number(form.elements.every.value) * Number(form.elements.unit.value);
    if (!Number.isInteger(intervalMinutes) ||
        intervalMinutes < tasksState.minIntervalMinutes || intervalMinutes > tasksState.maxIntervalMinutes) {
      return setMessage(form, "error", "Choose an interval between 15 minutes and 30 days.");
    }
    try {
      const saved = await busy([$('button[type="submit"]', form)], () => api("PUT", `/api/tasks/${task.key}`, {
        enabled: form.elements.enabled.checked,
        intervalMinutes,
      }));
      fillForm(saved);
      await refreshTasks();
      setMessage(form, "success", "Schedule saved.");
    } catch (err) {
      setMessage(form, "error", err.message);
    }
  });

  $('[data-action="run"]', card).addEventListener("click", () => {
    setMessage(form, null);
    runTask(task.key, (message) => setMessage(form, "error", message));
  });
  $('[data-action="cancel"]', card).addEventListener("click", () => cancelTask(task.key));

  $("#tasks-list").append(card);
  taskCards.set(task.key, card);
  return card;
}

function renderTasks() {
  if (!tasksPageVisible()) return;

  for (const task of tasksState.tasks) {
    const card = taskCards.get(task.key) ?? buildTaskCard(task);
    const field = (name) => $(`[data-field="${name}"]`, card);

    const state = field("state");
    const on = task.enabled && !task.notReadyReason;
    state.textContent = task.running ? "Running" : task.notReadyReason ? "Waiting" : task.enabled ? "On" : "Off";
    state.classList.toggle("ok", Boolean(task.running) || on);

    field("next").textContent = nextRunText(task);
    const finished = task.recentRuns.find((r) => r.status !== "running");
    field("last").textContent = finished
      ? `${lastRunText(finished)}${finished.summary ? `. ${finished.summary}` : ""}`
      : "Never";

    const progress = field("progress");
    progress.hidden = !task.running;
    progress.classList.toggle("running", Boolean(task.running));
    progress.textContent = task.running ? progressText(task.running) : "";

    $('[data-action="run"]', card).hidden = Boolean(task.running);
    $('[data-action="run"]', card).disabled = Boolean(task.notReadyReason);
    $('[data-action="cancel"]', card).hidden = !task.running;

    const rows = field("runs");
    rows.replaceChildren();
    for (const run of task.recentRuns) {
      const row = document.createElement("tr");
      const failed = run.status === "failed" || run.status === "partial";
      row.append(
        cell(formatTime(run.startedAt)),
        cell(TRIGGER_LABELS[run.trigger] ?? run.trigger),
        cell(STATUS_LABELS[run.status] ?? run.status, failed ? "warn" : ""),
        cell([run.summary, run.error].filter(Boolean).join(" ") || "—"),
      );
      rows.append(row);
    }
    field("no-runs").hidden = task.recentRuns.length > 0;
    rows.closest("table").hidden = task.recentRuns.length === 0;
  }
}

route().catch((err) => {
  $("#loading").textContent = `Couldn't reach the PrimeTime TV server: ${err.message}`;
});
