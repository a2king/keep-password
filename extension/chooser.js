// 候选框界面，运行在扩展自己的 iframe 里（chrome-extension:// 源），网页脚本读不到其中的候选和短密钥。
// 挂载它的内容脚本会用 postMessage 送来一次性 nonce，凭 nonce 连上后台取得候选；
// 选中账号后由桌面端检查锁定状态，并把凭据直接送到密码框所在的 frame。
const NONCE_MESSAGE = "keep-password-nonce";
const SIZE_MESSAGE = "keep-password-chooser-size";
const VISIBLE_ROWS = 4;
const SCROLL_THUMB_DELAY_MS = 550;

const box = document.querySelector(".box");
const list = document.querySelector(".list");
const key = document.querySelector(".key");
const selection = document.querySelector(".selected");
const keyInput = document.querySelector(".key-input");
const fillButton = document.querySelector(".fill");
const error = document.querySelector(".error");
const back = document.querySelector(".back");

let port = null;
let nonce = null;
let authorized = false;
let closed = false;
let selected = null;
let mode = "password";
let shown = "";
let currentCandidates = [];
let scrollThumbTimer;

function send(message) {
  try {
    if (!port) connect();
    port.postMessage(message);
  } catch (error) {
    port = null;
    if (retireInvalidContext(error?.message)) return;
    try {
      connect();
      port.postMessage(message);
    } catch (retryError) {
      if (!retireInvalidContext(retryError?.message)) throw retryError;
    }
  }
}

function retireInvalidContext(message) {
  if (!/extension context invalidated/i.test(message || "")) return false;
  closed = true;
  port = null;
  keyInput.value = "";
  box.hidden = true;
  return true;
}

function connect() {
  port = chrome.runtime.connect({ name: "kp-chooser" });
  port.onMessage.addListener(onMessage);
  port.onDisconnect.addListener(() => {
    // 后台 service worker 被回收时端口会断开：带同一个 nonce 重新连上即可。
    port = null;
    try {
      const runtime = chrome.runtime;
      if (retireInvalidContext(runtime ? runtime.lastError?.message : "Extension context invalidated.")) return;
    } catch (error) {
      if (!retireInvalidContext(error?.message)) throw error;
      return;
    }
    if (!closed && authorized) send({ type: "hello", nonce });
  });
}

function close() {
  if (closed) return;
  closed = true;
  send({ type: "close" });
}

function reportSize() {
  // 报告不受 iframe 高度限制的自然高度，否则候选框被压扁后就再也撑不回来。
  if (!authorized || closed) return;
  const rows = list.querySelectorAll(".candidate");
  const lastVisible = rows[Math.min(rows.length, VISIBLE_ROWS) - 1];
  const listHeight = list.style.display === "none" ? 0
    : lastVisible ? Math.min(list.scrollHeight, lastVisible.offsetTop - rows[0].offsetTop + lastVisible.offsetHeight + 4)
      : list.scrollHeight;
  let height = listHeight + 2;
  for (const child of box.children) {
    if (child !== list) height += Math.max(child.offsetHeight, child.scrollHeight);
  }
  window.parent.postMessage({ kp: SIZE_MESSAGE, height: Math.ceil(height) }, "*");
}

function add(parent, className, text) {
  const element = document.createElement("div");
  element.className = className;
  element.textContent = text;
  parent.appendChild(element);
  return element;
}

function candidateKey(candidates) {
  return JSON.stringify(candidates.map(item =>
    [item.id, item.accountId, item.name, item.username, item.domain, item.website]));
}

function addAccount(parent, candidate) {
  const website = candidate.website || candidate.domain || "";
  const address = website.replace(/^https:\/\//i, "").replace(/\/$/, "");
  const title = candidate.username || candidate.name || "未命名账号";
  const detail = [
    candidate.recentLogin ? "刚刚登录 · 点击填入验证码" : address,
    candidate.name && candidate.name !== title && candidate.name !== address ? candidate.name : ""
  ].filter(Boolean).join(" · ");
  add(parent, "name", title);
  if (detail) add(parent, "meta", detail);
  parent.title = [title, website, candidate.name].filter(Boolean).join(" · ");
}

function render(candidates) {
  shown = candidateKey(candidates);
  hideScrollThumb();
  list.replaceChildren();
  for (const candidate of candidates) {
    const button = document.createElement("button");
    button.type = "button";
    button.className = "candidate";
    addAccount(button, candidate);
    button.addEventListener("click", () => choose(candidate));
    list.appendChild(button);
  }
  reportSize();
}

function hideScrollThumb() {
  clearTimeout(scrollThumbTimer);
  list.classList.remove("scrolling");
}

function choose(candidate) {
  selected = candidate;
  error.textContent = "";
  list.style.display = "none";
  selection.replaceChildren();
  addAccount(selection, candidate);
  key.classList.add("visible");
  keyInput.value = "";
  fillButton.disabled = false;
  fillButton.textContent = mode === "username" ? "填用户名" : "填入";
  back.disabled = false;
  if (mode === "otp") fillButton.textContent = "填验证码";
  keyInput.hidden = true;
  fillButton.hidden = true;
  submit();
  reportSize();
}

function showList() {
  const previous = selected;
  selected = null;
  error.textContent = "";
  keyInput.value = "";
  key.classList.remove("visible");
  list.style.display = "block";
  render(currentCandidates);
  const index = currentCandidates.findIndex(item => item.id === previous?.id && item.accountId === previous?.accountId);
  const rows = list.querySelectorAll(".candidate");
  (rows[index] || rows[0])?.focus();
}

function submit() {
  if (!selected || fillButton.disabled) return;
  fillButton.disabled = true;
  back.disabled = true;
  error.textContent = mode === "otp" ? "正在获取有效验证码…" : "正在填入…";
  reportSize();
  send({ type: "fill", entryId: selected.id, accountId: selected.accountId, shortKey: keyInput.value || "" });
  keyInput.value = "";
}

function onMessage(message) {
  if (!message || typeof message !== "object") return;
  if (message.type === "init" || message.type === "update") {
    authorized = true;
    mode = message.mode || mode;
    if (mode === "otp") document.querySelector(".foot span").textContent = "Keep Password · 动态验证码";
    currentCandidates = Array.isArray(message.candidates) ? message.candidates : [];
    // 已经选中账号在输入短密钥时，不打断用户；重连后的重复 init 也不重画。
    if (selected || candidateKey(currentCandidates) === shown) return;
    render(currentCandidates);
    return;
  }
  if (message.type === "locked" || message.type === "error") {
    if (message.type === "locked" || message.message?.includes("短密钥")) {
      keyInput.hidden = false;
      fillButton.hidden = false;
      fillButton.textContent = "解锁并填入";
    }
    fillButton.disabled = false;
    back.disabled = false;
    error.textContent = message.type === "locked" ? "保险库已锁定，请输入短密钥。" : message.message || "无法完成填充。";
    if (!keyInput.hidden) keyInput.focus();
    reportSize();
    return;
  }
  if (message.type === "denied" && !authorized) {
    port = null;
  }
}

window.addEventListener("message", (event) => {
  // 网页本身也能往这里发消息，所以只把 nonce 当作“尝试”：后台核对通过才算连上，伪造的不会挡住真的。
  if (authorized || closed || event.source !== window.parent) return;
  const data = event.data;
  if (!data || data.kp !== NONCE_MESSAGE || typeof data.nonce !== "string" || data.nonce.length > 64) return;
  nonce = data.nonce;
  send({ type: "hello", nonce });
});

document.querySelector(".close").addEventListener("click", close);
list.addEventListener("scroll", () => {
  clearTimeout(scrollThumbTimer);
  list.classList.add("scrolling");
  scrollThumbTimer = setTimeout(hideScrollThumb, SCROLL_THUMB_DELAY_MS);
}, { passive: true });
back.addEventListener("click", showList);
key.addEventListener("submit", (event) => {
  event.preventDefault();
  submit();
});
document.addEventListener("keydown", (event) => {
  if (event.key === "Escape") {
    close();
    return;
  }
  if (event.key !== "ArrowDown" && event.key !== "ArrowUp") return;
  const rows = Array.from(list.querySelectorAll(".candidate"));
  if (rows.length === 0 || list.style.display === "none") return;
  event.preventDefault();
  const index = rows.indexOf(document.activeElement);
  const next = event.key === "ArrowDown" ? Math.min(rows.length - 1, index + 1) : Math.max(0, index - 1);
  rows[next].focus();
});
// 点到候选框外的透明留白（阴影区域）时也关闭，和点网页其他位置一致。
document.addEventListener("pointerdown", (event) => {
  if (!box.contains(event.target)) close();
});
if (document.fonts && document.fonts.ready) document.fonts.ready.then(reportSize);
