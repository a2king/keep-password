const byId = id => document.getElementById(id);
const password = byId("password");
const shortKey = byId("key");
const controls = byId("controls");
const tools = byId("tools");
let url;
let selected;
let mode;
let busy = false;
let registration;

function status(message, error = false) {
  byId("status").textContent = message;
  byId("status").classList.toggle("error", error);
}

function updateControls() {
  for (const element of document.querySelectorAll("button,input,select")) element.disabled = busy;
  byId("copy").disabled = busy || !password.value;
}

async function request(type, values = {}) {
  if (busy) return null;
  busy = true;
  updateControls();
  try {
    const result = await chrome.runtime.sendMessage({ type, url, ...values });
    if (result?.type === "locked") {
      byId("globalResults").replaceChildren();
      byId("globalSearch").hidden = true;
      byId("connection").hidden = true;
      if (mode) byId("keyField").hidden = false;
      else {
        byId("home").hidden = true;
        byId("list").replaceChildren();
        byId("unlock").hidden = false;
      }
    }
    if (!result || ["error", "locked", "cancelled"].includes(result.type)) {
      status(result?.message || (result?.type === "locked" ? "保险库已锁定，请重新解锁。" : "请检查桌面端连接。"), true);
    }
    return result;
  } catch {
    status("无法连接 Keep Password，请检查桌面端和扩展注册。", true);
    return null;
  } finally {
    busy = false;
    updateControls();
    if (mode && !byId("keyField").hidden) shortKey.focus();
  }
}

let selectedIcon;
const importIcon = byId("importIcon");
importIcon.onclick = async () => {
  if (!selected || busy) return;
  if (!selectedIcon?.naturalWidth) {
    status("浏览器没有可用的网站图标，请在桌面端选择图片。", true);
    return;
  }
  if (importIcon.textContent !== "确认替换") {
    importIcon.textContent = "确认替换";
    status("将替换该条目的图标，其他信息保持不变。");
    return;
  }
  importIcon.textContent = "导入图标";
  try {
    const canvas = document.createElement("canvas");
    canvas.width = canvas.height = 64;
    canvas.getContext("2d").drawImage(selectedIcon, 0, 0, 64, 64);
    const result = await request("popup-icon", { entryId: selected.id, accountId: selected.accountId,
      iconPng: canvas.toDataURL("image/png").split(",")[1] });
    if (result?.type === "saved" || result?.type === "unchanged") status("图标已保存到保险库。");
  } catch {
    status("浏览器无法导出此站点图标，请在桌面端选择图片。", true);
  }
};

function accountRow(account) {
  const record = byId("accountTemplate").content.firstElementChild.cloneNode(true);
  const row = record.querySelector(".account");
  const name = account.username || account.name || "未命名账号";
  const details = [account.website || account.domain, account.name !== name && account.name].filter(Boolean).join(" · ");
  const avatar = row.querySelector(".avatar");
  const host = account.domain || new URL(url).hostname;
  avatar.textContent = host.replace(/^www[.]/, "").slice(0, 2).toUpperCase();
  const icon = new Image();
  const favicon = new URL(chrome.runtime.getURL("/_favicon/"));
  favicon.searchParams.set("pageUrl", new URL(url).origin + "/");
  favicon.searchParams.set("size", "32");
  icon.onload = () => avatar.replaceChildren(icon);
  icon.src = favicon.href;
  row.querySelector(".recent").hidden = account.recentRank == null;
  record.dataset.search = [name, ...details].join(" ").toLowerCase();
  for (const button of record.querySelectorAll("[data-field]")) {
    const field = button.dataset.field;
    button.hidden = (field === "otp" && !account.hasTotp) || (field === "username" && !account.username);
    const label = button.textContent.replace(/^复制/, "");
    button.title = "复制" + label;
    button.setAttribute("aria-label", "复制" + name + "的" + label);
    button.onclick = async () => {
      const result = await request("popup-copy", { field, entryId: account.id, accountId: account.accountId });
      if (result?.type === "locked") {
        await initializePopup();
        return;
      }
      if (result?.type !== "copied") return;
      row.querySelector(".recent").hidden = false;
      status(label + "已复制" + (field === "username" ? "" : "，稍后自动清除"));
    };
  }
  row.querySelector("b").textContent = name;
  row.querySelector(".detail").textContent = details;
  row.title = [name, details].filter(Boolean).join(" · ");
  row.addEventListener("click", () => {
    const expand = row.getAttribute("aria-expanded") !== "true";
    byId("list").querySelector('[aria-expanded="true"]')?.setAttribute("aria-expanded", "false");
    row.setAttribute("aria-expanded", String(expand));
    selected = expand ? account : null;
    selectedIcon = expand ? icon : null;
    importIcon.textContent = "导入图标";
    tools.hidden = !expand;
    if (expand) {
      byId("otp").hidden = account.hasTotp === false;
      record.append(tools);
      tools.scrollIntoView({ block: "nearest" });
    }
    status("");
  });
  return record;
}

byId("filter").addEventListener("input", event => {
  const query = event.target.value.trim().toLowerCase();
  let visible = 0;
  for (const record of byId("list").children) {
    record.hidden = !record.dataset.search.includes(query);
    if (!record.hidden) visible++;
  }
  byId("noResults").hidden = visible > 0;
  byId("fill").hidden = !visible;
});

async function loadAccounts() {
  byId("retry").hidden = true;
  byId("home").hidden = true;
  status("正在查找账号…");
  const result = await request("popup-list");
  if (!result?.url) {
    if (result?.reason === "unsupported-page") {
      status("请在普通网页中打开扩展，即可查看和填充账号。");
    } else {
      byId("retry").hidden = false;
    }
    return false;
  }
  url = result.url;
  byId("site").textContent = new URL(url).origin;
  if (!["candidates", "noMatch"].includes(result.type)) {
    byId("retry").hidden = false;
    return false;
  }
  const candidates = (result.candidates || []).sort((a, b) => (a.recentRank ?? Infinity) - (b.recentRank ?? Infinity));
  byId("count").textContent = String(candidates.length);
  byId("filter").value = "";
  byId("filter").hidden = candidates.length < 3;
  byId("noResults").hidden = true;
  selected = null;
  tools.hidden = true;
  byId("home").append(tools);
  byId("list").replaceChildren(...candidates.map(accountRow));
  byId("heading").hidden = byId("fill").hidden = !candidates.length;
  byId("empty").hidden = byId("create").hidden = !!candidates.length;
  status("");
  byId("home").hidden = false;
  return true;
}

function toggleSpace(adding) {
  byId("space").hidden = adding;
  byId("newSpace").hidden = !adding;
  byId("spaceLabel").htmlFor = adding ? "newSpace" : "space";
  byId("toggleSpace").textContent = adding ? "返回选择" : "＋ 新增";
}

byId("toggleSpace").onclick = () => {
  const adding = byId("newSpace").hidden;
  toggleSpace(adding);
  byId(adding ? "newSpace" : "space").focus();
};

function showForm(next) {
  mode = next;
  byId("globalSearch").hidden = !!mode;
  byId("globalResults").replaceChildren();
  const creating = mode === "create";
  const otp = mode === "otp";
  const signup = mode === "registration";
  controls.reset();
  byId("keyField").hidden = true;
  status("");
  byId("home").hidden = !!mode;
  controls.hidden = !mode;
  if (!mode) return;
  byId("title").textContent = signup ? "保存新账号？" : creating ? "新建账号" : otp ? "填入验证码" : "更新密码";
  byId("save").textContent = signup || creating ? "保存新账号" : otp ? "确认填入" : "确认更新";
  if (signup && registration.target) {
    byId("title").textContent = "更新已保存的密码？";
    byId("save").textContent = "确认更新";
  }
  byId("registrationDismiss").hidden = !signup;
  byId("selected").hidden = creating;
  byId("selected").textContent = signup ? [registration.username, registration.target?.name].filter(Boolean).join(" · ") : creating ? "" :
    [selected.username, selected.name, selected.website || selected.domain].filter(Boolean).join(" · ");
  byId("userField").hidden = !creating;
  byId("spaceField").hidden = !creating && (!signup || !!registration.target);
  toggleSpace(false);
  byId("passwordField").hidden = byId("passwordTools").hidden = otp || signup;
  updateControls();
  (creating ? byId("username") : otp || signup ? byId("save") : password).focus();
}

async function finishRegistration(message) {
  registration = null;
  showForm(null);
  if (await initializePopup()) status(message);
}

async function dismissRegistration() {
  await request("popup-registration-dismiss", { token: registration.token });
  await finishRegistration("");
}

for (const id of ["create", "add"]) byId(id).onclick = () => showForm("create");
byId("edit").onclick = () => showForm("edit");
byId("otp").onclick = () => showForm("otp");
byId("back").onclick = () => mode === "registration" ? dismissRegistration() : showForm(null);
byId("registrationDismiss").onclick = dismissRegistration;
byId("retry").onclick = () => initializePopup();
password.addEventListener("input", updateControls);
byId("fill").onclick = async () => {
  if ((await request("popup-fill"))?.type === "ready") window.close();
};
byId("generate").onclick = async () => {
  const result = await request("popup-generate");
  if (result?.type !== "generated") return;
  password.value = result.password;
  status(result.filled ? "已填入新密码，请确认保存。" : "已生成新密码，可以复制或保存。");
  updateControls();
};
byId("read").onclick = async () => {
  const result = await request("popup-read");
  if (result?.type !== "form") return;
  if (mode === "create" && result.username) byId("username").value = result.username;
  password.value = result.password;
  status("已读取网页的新密码，请核对账号后确认。");
  updateControls();
};
byId("copy").onclick = async () => {
  try {
    await navigator.clipboard.writeText(password.value);
    status("已复制新密码。");
  } catch {
    status("浏览器未允许复制。", true);
  }
};
controls.onsubmit = async event => {
  event.preventDefault();
  if (busy || !url || !mode) return;
  if (mode === "create" && !byId("username").value.trim()) {
    status("请填写用户名。", true);
    byId("username").focus();
    return;
  }
  if (mode !== "otp" && mode !== "registration" && !password.value) {
    status("请填写新密码。", true);
    password.focus();
    return;
  }
  if (!byId("keyField").hidden && !shortKey.value) {
    status("请填写短密钥。", true);
    shortKey.focus();
    return;
  }
  const values = byId("keyField").hidden ? {} : { shortKey: shortKey.value };
  if (mode === "create" || mode === "registration") {
    const adding = !byId("newSpace").hidden;
    values.space = adding ? byId("newSpace").value.trim().replace(/\s+/g, " ") : byId("space").value;
    if (adding && !values.space) {
      status("请填写空间名称，或返回选择已有空间。", true);
      byId("newSpace").focus();
      return;
    }
  }
  shortKey.value = "";
  if (mode === "registration") {
    if (registration.target) {
      values.accountId = registration.target.accountId;
      values.entryId = registration.target.id;
    }
    const result = await request("popup-registration-save", { ...values, token: registration.token });
    if (result?.type === "unchanged") await finishRegistration("密码没有变化。");
    else if (result?.type === "saved") await finishRegistration("已保存到保险库。");
    else shortKey.focus();
    return;
  }
  if (mode !== "create") {
    values.entryId = selected.id;
    values.accountId = selected.accountId;
  }
  if (mode === "otp") {
    if ((await request("popup-otp", values))?.type === "filled") {
      showForm(null);
      status("已填入验证码。");
    }
    return;
  }
  const result = await request(mode === "create" ? "popup-save" : "popup-update", {
    ...values, username: byId("username").value, password: password.value
  });
  if (!["saved", "unchanged"].includes(result?.type)) return;
  showForm(null);
  if (await initializePopup()) status(result.type === "unchanged" ? "密码没有变化。" : "已保存到保险库。");
};
async function initializePopup(key) {
  byId("retry").hidden = true;
  byId("home").hidden = true;
  const pending = await request("popup-registration");
  registration = pending?.type === "registration" ? pending : null;
  if (registration) {
    url = pending.url;
    byId("site").textContent = new URL(url).origin;
  }
  const result = await request("popup-spaces", { shortKey: key });
  if (result?.type === "locked") {
    byId("unlock").hidden = false;
    byId("unlockTitle").textContent = registration ? "解锁以保存新账号" : "解锁保险库";
    byId("skipRegistration").hidden = !registration;
    status("");
    byId("unlockKey").focus();
    return false;
  }
  if (result?.type !== "spaces") {
    byId("retry").hidden = !byId("unlock").hidden;
    byId("unlockKey").focus();
    return false;
  }
  byId("connection").hidden = false;
  byId("unlock").hidden = true;
  byId("space").replaceChildren(new Option("不指定空间", ""), ...result.spaces.map(name => new Option(name, name)));
  if (!registration) {
    byId("globalSearch").hidden = false;
    return loadAccounts();
  }
  const matches = await request("popup-registration-list", { token: registration.token });
  if (matches?.url !== url || !["candidates", "noMatch"].includes(matches.type)) {
    byId("retry").hidden = false;
    return false;
  }
  const existing = (matches.candidates || []).filter(c => c.username === registration.username);
  if (existing.length === 1) registration.target = existing[0];
  if (existing.length > 1) {
    await request("popup-registration-dismiss", { token: registration.token });
    await loadAccounts();
    byId("globalSearch").hidden = false;
    status("有多个同名账号，请手动选择需要更新的账号。");
    return true;
  }
  showForm("registration");
  return true;
}

byId("globalSearch").onsubmit = async event => {
  event.preventDefault();
  const output = byId("globalResults");
  output.replaceChildren();
  const result = await request("popup-search", { query: byId("globalQuery").value });
  if (result?.type !== "candidates") return;
  for (const account of result.candidates) {
    if (!/^https?:\/\//i.test(account.website)) continue;
    const link = document.createElement("button");
    link.className = "text";
    link.style.display = "block";
    link.textContent = [account.name, account.username, account.domain, "↗"].join(" · ");
    link.onclick = () => chrome.tabs.create({ url: account.website });
    output.append(link);
  }
  status(output.children.length ? "选择账号打开对应网站，当前页面不会被填充。" : "没有找到匹配网站。");
};
byId("strong").onclick = async () => {
  showForm("create");
  await byId("generate").onclick();
};
byId("assist").onclick = async () => {
  const result = await request("popup-assist");
  if (result?.type === "armed") status("已开启 2 分钟。提交后仅临时保留 60 秒，确认后才写入密码箱。");
};

byId("unlock").onsubmit = async event => {
  event.preventDefault();
  const key = byId("unlockKey").value;
  byId("unlockKey").value = "";
  if (!busy && key) await initializePopup(key);
};
byId("skipRegistration").onclick = async () => {
  await request("popup-registration-dismiss", { token: registration.token });
  window.close();
};
initializePopup();
