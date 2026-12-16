const byId = id => document.getElementById(id);
const password = byId("password");
const shortKey = byId("key");
const controls = byId("controls");
const tools = byId("tools");
let url;
let selected;
let mode;
let busy = false;

function status(message, error = false) {
  byId("status").textContent = message;
  byId("status").classList.toggle("error", error);
}

function updateControls() {
  for (const element of document.querySelectorAll("button,input")) element.disabled = busy;
  byId("copy").disabled = busy || !password.value;
}

async function request(type, values = {}) {
  if (busy) return null;
  busy = true;
  updateControls();
  try {
    const result = await chrome.runtime.sendMessage({ type, url, ...values });
    if (!result || ["error", "locked", "cancelled"].includes(result.type)) {
      status(result?.message || (result?.type === "locked" ? "请先在桌面端解锁保险库。" : "请检查桌面端连接。"), true);
    }
    return result;
  } catch {
    status("无法连接 Keep Password，请检查桌面端和扩展注册。", true);
    return null;
  } finally {
    busy = false;
    updateControls();
  }
}

function accountRow(account) {
  const row = byId("accountTemplate").content.firstElementChild.cloneNode(true);
  const name = account.username || account.name || "未命名账号";
  const details = [account.website || account.domain, account.name !== name && account.name].filter(Boolean).join(" · ");
  row.querySelector("b").textContent = name;
  row.querySelector(".detail").textContent = details;
  row.title = [name, details].filter(Boolean).join(" · ");
  row.addEventListener("click", () => {
    const expand = row.getAttribute("aria-expanded") !== "true";
    byId("list").querySelector('[aria-expanded="true"]')?.setAttribute("aria-expanded", "false");
    row.setAttribute("aria-expanded", String(expand));
    selected = expand ? account : null;
    tools.hidden = !expand;
    if (expand) {
      row.after(tools);
      tools.scrollIntoView({ block: "nearest" });
    }
    status("");
  });
  return row;
}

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
  const candidates = result.candidates || [];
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

function showForm(next) {
  mode = next;
  const creating = mode === "create";
  const otp = mode === "otp";
  controls.reset();
  status("");
  byId("home").hidden = !!mode;
  controls.hidden = !mode;
  if (!mode) return;
  byId("title").textContent = creating ? "新建账号" : otp ? "填入验证码" : "更新密码";
  byId("save").textContent = creating ? "保存新账号" : otp ? "确认填入" : "确认更新";
  byId("selected").hidden = creating;
  byId("selected").textContent = creating ? "" :
    [selected.username, selected.name, selected.website || selected.domain].filter(Boolean).join(" · ");
  byId("userField").hidden = byId("spaceField").hidden = !creating;
  byId("passwordField").hidden = byId("passwordTools").hidden = otp;
  updateControls();
  (creating ? byId("username") : otp ? shortKey : password).focus();
}

for (const id of ["create", "add"]) byId(id).onclick = () => showForm("create");
byId("edit").onclick = () => showForm("edit");
byId("otp").onclick = () => showForm("otp");
byId("back").onclick = () => showForm(null);
byId("retry").onclick = loadAccounts;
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
  if (mode !== "otp" && !password.value) {
    status("请填写新密码。", true);
    password.focus();
    return;
  }
  if (!shortKey.value) {
    status("请填写短密钥。", true);
    shortKey.focus();
    return;
  }
  const values = { shortKey: shortKey.value };
  shortKey.value = "";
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
    ...values, username: byId("username").value, space: byId("space").value, password: password.value
  });
  if (!["saved", "unchanged"].includes(result?.type)) return;
  showForm(null);
  if (await loadAccounts()) status(result.type === "unchanged" ? "密码没有变化。" : "已保存到保险库。");
};
loadAccounts();
