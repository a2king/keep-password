let focused = null;
let notice = null;
let noticeTimer = null;
let chooser = null;
let suppressFocusUntil = 0;
let focusVersion = 0;
let runtimeInvalidated = false;

function retireInvalidContext(message) {
  if (!/extension context invalidated/i.test(message || "")) return false;
  runtimeInvalidated = true;
  chooser = null;
  focused = null;
  ++focusVersion;
  candidateCache = null;
  candidateInflight = null;
  popupDocumentToken = undefined;
  childGeometry.clear();
  unmountChooser();
  clearTimeout(noticeTimer);
  notice?.remove();
  return true;
}

function readRuntime() {
  if (runtimeInvalidated) return null;
  const runtime = chrome.runtime;
  if (runtime) return runtime;
  retireInvalidContext("Extension context invalidated.");
  return null;
}

function sendRuntime(message, done = () => {}) {
  if (runtimeInvalidated) {
    done();
    return;
  }
  try {
    const runtime = readRuntime();
    if (!runtime) return done();
    runtime.sendMessage(message, (reply) => {
      let error;
      try {
        error = readRuntime()?.lastError?.message;
      } catch (exception) {
        if (!retireInvalidContext(exception?.message)) throw exception;
      }
      if (retireInvalidContext(error) || runtimeInvalidated) done();
      else done(reply, error);
    });
  } catch (error) {
    // 扩展重载后，留在旧网页里的脚本会同步抛出错误，回调不会被调用。
    if (!retireInvalidContext(error?.message)) throw error;
    done();
  }
}

function showStatus(response, silent = false) {
  if (silent) return;
  const messages = {
    filled: "已填入登录信息。",
    locked: "请先解锁 Keep Password，再重新填充。",
    noMatch: "没有匹配的网站记录，请检查条目中的网站地址。",
    cancelled: "已取消填充。"
  };
  let text = response.message || messages[response.type] || "没有可填入的记录。";
  if (/native messaging host not found|specified native messaging host|access to the specified native messaging host/i.test(text)) {
    text = "浏览器还没有连上 Keep Password。请先打开桌面端，然后完全退出并重新打开当前浏览器后再试。";
  }
  if (!notice) {
    notice = document.createElement("div");
    notice.setAttribute("role", "status");
    notice.style.cssText = "position:fixed;right:20px;top:20px;z-index:2147483647;max-width:380px;padding:12px 16px;border-radius:8px;background:#202a36;color:white;font:14px/1.5 sans-serif;box-shadow:0 3px 16px #0005;pointer-events:none;";
  }
  notice.textContent = `Keep Password：${text}`;
  (document.documentElement || document.body).appendChild(notice);
  clearTimeout(noticeTimer);
  noticeTimer = setTimeout(() => notice.remove(), 7000);
}

function isPassword(input) {
  return input instanceof HTMLInputElement && input.type === "password" && input.isConnected && !input.disabled && !input.readOnly
    && !/\bnew-password\b/i.test(input.getAttribute("autocomplete") || "");
}

const SIGNUP_PATH = /(?:^|\/)(?:sign-?up|register|registration|create-account)(?:\/|$)/i;
const SIGNUP_LABEL = /注册|\b(?:sign\s*up|register|create\s+(?:an?\s+)?account)\b/i;

let assistUntil = 0;
function observeRegistrationSubmit(event) {
  if (runtimeInvalidated || !event.isTrusted || !isTopFrame() || event.target?.tagName !== "FORM"
    || navigator.userActivation?.isActive === false) return;
  const form = event.target;
  const label = event.submitter?.textContent || event.submitter?.value || "";
  const assisting = location.protocol === "https:" && Date.now() < assistUntil;
  if (!assisting && !SIGNUP_PATH.test(location.pathname) && !SIGNUP_LABEL.test(label)) return;
  const action = event.submitter?.getAttribute("formaction") || form.action || location.href;
  if (!URL.canParse(action, location.href) || new URL(action, location.href).origin !== location.origin) return;
  if (!assisting && form.querySelector('input[autocomplete~="current-password" i]')) return;
  const passwords = Array.from(form.querySelectorAll('input[type="password"]'))
    .filter(field => isVisibleField(field) && !field.disabled && !field.readOnly);
  if (assisting && passwords.length === 1 && !form.querySelector('input[autocomplete~="one-time-code" i]')) {
    const user = form.querySelector('input[autocomplete~="username" i], input[type="email"], input[name="username"], input[name="user"]');
    if (user && isVisibleField(user) && user.value.trim() && passwords[0].value) {
      assistUntil = 0;
      sendRuntime({ type: "registration-submitted", username: user.value.trim(), password: passwords[0].value });
    }
    return;
  }
  const first = passwords.find(field => /\bnew-password\b/i.test(field.getAttribute("autocomplete") || ""));
  if (!first?.value || passwords.length > 2 || passwords.some(field => field.value !== first.value)) return;
  const usernames = Array.from(form.querySelectorAll('input[autocomplete~="username" i], input[type="email"], input[name="username"], input[name="user"]'))
    .filter(field => !field.disabled && isVisibleField(field) && field.value.trim());
  const username = usernames.find(field => /\busername\b/i.test(field.getAttribute("autocomplete") || "")) || usernames[0];
  if (username) sendRuntime({ type: "registration-submitted", username: username.value.trim(), password: first.value });
}

function reportRegistrationDestination() {
  if (runtimeInvalidated || !isTopFrame() || looksLikeLoginPage() || SIGNUP_PATH.test(location.pathname)
    || /\/(?:reset-password|verify-email|confirm-email)(?:\/|$)/i.test(location.pathname)
    || document.querySelector('input[type="password"], input[autocomplete~="one-time-code" i]')) return;
  sendRuntime({ type: "registration-completed-page" });
}

let popupDocumentToken;
function readNewPasswordForm() {
  const inputs = Array.from(document.querySelectorAll('input[type="password"][autocomplete~="new-password" i]'))
    .filter(input => isVisibleField(input) && !input.disabled && !input.readOnly);
  const groups = new Set(inputs.map(input => input.form));
  if (inputs.length === 0 || groups.size !== 1 || !inputs[0].value
    || inputs.some(input => input.value && input.value !== inputs[0].value)) return null;
  const field = inputs[0];
  const username = usernameFor(field)?.value || "";
  return { type: "form", username, password: field.value };
}

function applyPopupValue(message) {
  if (!popupDocumentToken || message.token !== popupDocumentToken || typeof message.value !== "string") return false;
  const otp = message.type === "popup-otp-fill";
  if (otp) {
    const inputs = Array.from(document.querySelectorAll("input"));
    const targets = inputs.filter(input => otpFields(input)[0] === input);
    const active = document.activeElement;
    const input = otpFields(active).length ? active : targets.length === 1 ? targets[0] : null;
    if (!input) return false;
    writingOtp = true;
    try {
      closeChooser();
      return fillOtp(otpFields(input), input, message.value);
    } finally {
      writingOtp = false;
    }
  }
  const attribute = "new-password";
  const fields = Array.from(document.querySelectorAll(`input[autocomplete~="${attribute}" i]`))
    .filter(input => isVisibleField(input) && !input.disabled && !input.readOnly
      && input.type === "password");
  const target = fields.includes(document.activeElement) ? document.activeElement : fields[0];
  if (!target) return false;
  const targets = !target.form ? [target] : fields.filter(field => field.form === target.form);
  if (targets.length > 2 || targets.some(field => field.value)) return false;
  if (targets.some(field => field.maxLength >= 0 && field.maxLength < message.value.length)) return false;
  targets.forEach(field => fill(field, message.value));
  return true;
}

function isVisibleField(input) {
  if (!input || input.hidden) return false;
  if (typeof input.getClientRects === "function" && input.getClientRects().length === 0) return false;
  if (typeof window !== "undefined" && typeof window.getComputedStyle === "function") {
    const style = window.getComputedStyle(input);
    if (style && (style.display === "none" || style.visibility === "hidden")) return false;
  }
  return true;
}

function looksLikeLoginPage() {
  let path = "";
  try {
    path = new URL(location.href).pathname;
  } catch (_error) {
    path = String((location && (location.pathname || location.href)) || "");
  }
  return /signin|sign-in|login|log-in|identifier|\/auth(?:\/|$)/i.test(path);
}

function pageHasPassword() {
  if (!document.querySelectorAll) return false;
  return Array.from(document.querySelectorAll('input[type="password"]')).some((input) => isPassword(input) && isVisibleField(input));
}

function isIdentifier(input) {
  if (!(input instanceof HTMLInputElement) || !input.isConnected || input.disabled || input.readOnly || isPassword(input)) return false;
  const type = (input.getAttribute("type") || "text").toLowerCase();
  if (!["text", "email", "tel"].includes(type)) return false;
  if (!isVisibleField(input)) return false;
  const autocomplete = (input.getAttribute("autocomplete") || "").toLowerCase().split(/\s+/).filter(Boolean);
  const name = `${input.getAttribute("name") || ""} ${input.getAttribute("id") || ""}`.toLowerCase();
  const loginPage = looksLikeLoginPage();
  const explicitUsername = autocomplete.includes("username")
    || /(^|[^a-z])(identifier|username|loginfmt)([^a-z]|$)/.test(name);
  const emailOnLogin = loginPage && (type === "email" || autocomplete.includes("email") || name.includes("email"));
  if (!explicitUsername && !emailOnLogin) return false;
  if (!loginPage && !autocomplete.includes("username")) return false;
  return !pageHasPassword();
}

function isLoginField(input) {
  return (isPassword(input) || isIdentifier(input)) && !otpFields(input).length;
}

function fillLogin(field, result) {
  if (isPassword(field)) {
    fill(usernameFor(field), result.username || "");
    fill(field, result.password || "");
    return;
  }
  fill(field, result.username || "");
}

function closeChooser() {
  if (!chooser) return;
  const current = chooser;
  chooser = null;
  if (mounted && mounted.probe === current.probe) unmountChooser();
  sendRuntime({ type: "chooser-close", probe: current.probe });
}

// RAM can put its MFA heading outside the form and wrap the field in several spans.
function isMfaSecurityCode(input, label, context) {
  if (!/安全码|security[\s_-]*code/i.test(label) || (input.maxLength > 1 && input.maxLength < 6)) return false;
  const mfa = /动态安全码|虚拟\s*MFA|\b(?:MFA|TOTP|authenticator)\b|身份验证器|验证器应用/i;
  const other = /银行卡|信用卡|卡背|card\s*(?:number|security)|cvv|cvc|短信|手机验证码|图形|图片验证码|captcha|\bsms\b|邮箱验证码|邮件验证码/i;
  if (other.test(label) || other.test(context)) return false;
  if (mfa.test(label) || mfa.test(context)) return true;
  let parent = input.parentElement;
  for (let i = 0; parent && parent !== document.body && i < 6; i++, parent = parent.parentElement) {
    const text = parent.textContent || "";
    if (text.length > 1600) break;
    if (other.test(text)) return false;
    if (mfa.test(text)) return true;
  }
  return location.hostname === "signin.aliyun.com" && input.id === "securityCode"
    && /6\s*位数字安全码/.test(input.placeholder);
}

// Only suggest authenticator codes on the top page. A numeric field alone is ambiguous.
function otpFields(input) {
  if (!isTopFrame() || !(input instanceof HTMLInputElement) || !input.isConnected || input.disabled || input.readOnly
    || !["text", "tel", "number", "password"].includes(input.type) || !isVisibleField(input)) return [];
  const label = [input.id, input.name, input.placeholder, input.getAttribute("aria-label"),
    ...(Array.from(input.labels || [], label => label.textContent))].join(" ");
  const auto = input.getAttribute("autocomplete") || "";
  if (/username|current-password|new-password|cc-/i.test(auto)) return [];
  const group = input.maxLength === 1;
  const scope = input.closest?.('[role="group"],fieldset,form') || input.parentElement;
  const context = (scope?.textContent || "").slice(0, 1000);
  const excluded = /短信|手机验证码|邮箱|邮件|图形|图片验证码|captcha|sms|e-?mail|text message|sent to your phone/i;
  const authenticator = /身份验证器|验证器应用|动态口令|动态验证码|authenticator|totp/i;
  if (excluded.test(label) || (excluded.test(context) && !authenticator.test(label + " " + context))) return [];
  const marked = /\bone-time-code\b/i.test(auto) || /(?:^|[^a-z])(?:otp|2fa|mfa|totp)(?:code|[^a-z]|$)/i.test(label)
    || authenticator.test(label);
  const markedGroup = group && scope?.querySelector('input[maxlength="1"][autocomplete~="one-time-code" i]');
  const contextual = authenticator.test(context) && (group || input.maxLength === 6 || /code|验证码/i.test(label));
  if (!marked && !markedGroup && !contextual && !isMfaSecurityCode(input, label, context)) return [];
  if (!group) return [input];
  if (!scope) return [];
  const fields = Array.from(scope.querySelectorAll("input")).filter(field =>
    field.maxLength === 1 && field.isConnected && !field.disabled && !field.readOnly &&
    ["text", "tel", "number", "password"].includes(field.type) && isVisibleField(field));
  return fields.length === 6 && fields.includes(input) ? fields : [];
}

function sameOtpFields(fields, input) {
  const current = otpFields(input);
  return current.length === fields.length && fields.every((field, i) => field === current[i] && !field.value);
}

function fillOtp(fields, input, code) {
  if (!fields.length || !/^\d{6,8}$/.test(code) || !sameOtpFields(fields, input)) return false;
  if (fields.length === 1 && (input.maxLength < 0 || input.maxLength >= code.length)) {
    fill(input, code);
    return true;
  }
  if (fields.length !== code.length) return false;
  return fields.every((field, i) => {
    if (!field.isConnected || field.value || field.disabled || field.readOnly || !isVisibleField(field)) return false;
    fill(field, code[i]);
    return true;
  });
}

const promptedOtp = new WeakSet();
let writingOtp = false;
function promptOtp(input, fields) {
  if (writingOtp || fields.some(field => field.value) || chooser?.otp?.includes(input)) return;
  closeChooser();
  fields.forEach(field => promptedOtp.add(field));
  const version = ++focusVersion;
  const url = location.href;
  fetchCandidates(result => {
    if (version !== focusVersion || url !== location.href || !cacheable(result) || !sameOtpFields(fields, input)) return;
    const matches = result.candidates.filter(item => item.hasTotp === true);
    if (matches.length) showCandidates(matches, input, fields);
  });
}

function scanOtp() {
  if (runtimeInvalidated || chooser || !document.querySelectorAll) return;
  for (const input of document.querySelectorAll("input")) {
    if (promptedOtp.has(input) || input.value) continue;
    const fields = otpFields(input);
    if (fields.length) {
      promptOtp(input, fields);
      return;
    }
  }
}

function rememberPassword(input, automatic = true) {
  if (writingOtp || runtimeInvalidated) return;
  const fields = otpFields(input);
  if (fields.length) {
    if (automatic) promptOtp(input, fields);
    return;
  }
  if (!isLoginField(input)) return;
  focused = input;
  focusVersion += 1;
  if (!automatic || Date.now() < suppressFocusUntil) return;
  closeChooser();
  // 只让后台记住聚焦的 frame（供工具栏按钮和快捷键用）；候选直接在这里查询，不再绕回后台。
  sendRuntime({ type: "password-focused" });
  requestCandidates(input, true, () => {});
}

function usernameFor(password) {
  const form = password.form;
  const scope = form || password.parentElement || document;
  const preferred = scope.querySelector('input[autocomplete="username"], input[type="email"], input[name="username"], input[name="user"], input[name="login"]');
  if (preferred && preferred !== password && !preferred.disabled && !preferred.readOnly && !otpFields(preferred).length) return preferred;
  const inputs = Array.from((form || document).querySelectorAll("input"));
  const index = inputs.indexOf(password);
  for (let i = index - 1; i >= 0; i -= 1) {
    const input = inputs[i];
    const type = (input.getAttribute("type") || "text").toLowerCase();
    if ((type === "text" || type === "email" || type === "tel") && !input.disabled && !input.readOnly && !otpFields(input).length) return input;
  }
  return null;
}

function fill(input, value) {
  if (!input || !input.isConnected || input.disabled || input.readOnly) return;
  input.focus();
  const setter = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value").set;
  setter.call(input, value);
  input.dispatchEvent(new Event("input", { bubbles: true }));
  input.dispatchEvent(new Event("change", { bubbles: true }));
}

const CHOOSER_MIN_WIDTH = 260;
const CHOOSER_MAX_WIDTH = 320;
const CHOOSER_GAP = 8;

function hostLabels(value) {
  const text = String(value || "").trim().toLowerCase();
  if (!text) return [];
  let host = text;
  try {
    host = new URL(text.includes("://") ? text : `https://${text}`).hostname;
  } catch (_error) {
    host = text.split("/")[0].split(":")[0];
  }
  const labels = host.replace(/\.$/, "").split(".").filter(Boolean);
  return labels[0] === "www" && labels.length > 1 ? labels.slice(1) : labels;
}

function addressScore(entryHost, pageUrl) {
  const entry = hostLabels(entryHost);
  const page = hostLabels(pageUrl);
  if (entry.length === 0 || page.length === 0) return 0;
  let shared = 0;
  while (shared < entry.length && shared < page.length && entry[entry.length - 1 - shared] === page[page.length - 1 - shared]) {
    shared += 1;
  }
  const leftover = (entry.length - shared) + (page.length - shared);
  return shared * 1000 - leftover * 10 - Math.abs(entry.length - page.length);
}

function sortCandidatesByAddress(candidates, pageUrl) {
  return candidates
    .map((candidate, index) => ({ candidate, index, score: addressScore(candidate && (candidate.domain || candidate.url), pageUrl) }))
    .sort((left, right) => right.score - left.score || left.index - right.index)
    .map((item) => item.candidate);
}

// 候选框贴着输入框左边显示，宽度在可用视口内限制在 260–320px。
// 超出视口右边时整体左移，始终留出 CHOOSER_GAP 边距。
function chooserFrame(rect, viewportWidth) {
  const inputWidth = Math.max(0, (rect.right ?? rect.left) - rect.left);
  const room = Math.max(0, viewportWidth - CHOOSER_GAP * 2);
  const width = Math.min(room, CHOOSER_MAX_WIDTH, Math.max(CHOOSER_MIN_WIDTH, inputWidth));
  const left = Math.max(CHOOSER_GAP, Math.min(rect.left, viewportWidth - CHOOSER_GAP - width));
  return { left, top: rect.bottom + CHOOSER_GAP, width };
}

// 候选框画在扩展自己的 iframe（chooser.html）里，并挂到顶层页面：
// 登录框在 iframe 里时（例如 163 邮箱的 dl.reg.163.com）不会被 iframe 边界裁掉，
// 网页脚本也读不到候选名单和短密钥。账号、短密钥和填入结果都经后台转发，凭据只回到密码框所在的 frame。
// 位置信息沿 frame 链逐级 postMessage 上传，每一级加上自己 iframe 元素的偏移。
const GEOMETRY_MESSAGE = "keep-password-geometry";
const SIZE_MESSAGE = "keep-password-chooser-size";
const CHOOSER_PAD = 10;
let mounted = null;
const childGeometry = new Map();
let lastRelayed = null;

function randomId() {
  const bytes = new Uint8Array(16);
  if (typeof crypto !== "undefined" && crypto.getRandomValues) crypto.getRandomValues(bytes);
  else for (let i = 0; i < bytes.length; i += 1) bytes[i] = Math.floor(Math.random() * 256);
  return Array.from(bytes, (value) => value.toString(16).padStart(2, "0")).join("");
}

function isTopFrame() {
  try {
    return typeof window === "undefined" || window.top === window;
  } catch (_error) {
    return false;
  }
}

function plainRect(rect) {
  return { left: rect.left, top: rect.top, right: rect.right, bottom: rect.bottom };
}

function validRect(rect) {
  return !!rect && ["left", "top", "right", "bottom"].every((key) => Number.isFinite(rect[key]));
}

function shiftRect(rect, offset) {
  return { left: rect.left + offset.left, top: rect.top + offset.top, right: rect.right + offset.left, bottom: rect.bottom + offset.top };
}

// 找到承载 source 窗口的 iframe 元素，返回其内容区左上角在本视口里的位置。
function frameOffset(source) {
  if (!document.querySelectorAll) return null;
  for (const frame of document.querySelectorAll("iframe, frame")) {
    if (frame.contentWindow !== source) continue;
    const box = frame.getBoundingClientRect();
    const style = typeof getComputedStyle === "function" ? getComputedStyle(frame) : null;
    const padLeft = style ? parseFloat(style.paddingLeft) || 0 : 0;
    const padTop = style ? parseFloat(style.paddingTop) || 0 : 0;
    return { left: box.left + (frame.clientLeft || 0) + padLeft, top: box.top + (frame.clientTop || 0) + padTop };
  }
  return null;
}

function relayGeometry(id) {
  const entry = childGeometry.get(id);
  const offset = entry && frameOffset(entry.source);
  if (!offset || isTopFrame()) return;
  lastRelayed = id;
  window.parent.postMessage({ kp: GEOMETRY_MESSAGE, id, rect: shiftRect(entry.rect, offset) }, "*");
}

// 密码框所在 frame：把输入框位置报给挂载候选框的 frame。
function reportGeometry() {
  if (!chooser || !chooser.password || !chooser.password.isConnected || !chooser.password.getBoundingClientRect) return;
  if (mounted && mounted.probe === chooser.probe) layoutMounted();
  if (!isTopFrame()) {
    window.parent.postMessage({ kp: GEOMETRY_MESSAGE, id: chooser.probe, rect: plainRect(chooser.password.getBoundingClientRect()) }, "*");
  }
}

function mountedRect() {
  if (!mounted) return null;
  if (chooser && chooser.probe === mounted.probe) {
    return chooser.password && chooser.password.getBoundingClientRect ? plainRect(chooser.password.getBoundingClientRect()) : null;
  }
  const entry = childGeometry.get(mounted.probe);
  const offset = entry && frameOffset(entry.source);
  return offset ? shiftRect(entry.rect, offset) : null;
}

function setStyle(element, values) {
  for (const [name, value] of Object.entries(values)) element.style.setProperty(name, value, "important");
}

function layoutMounted() {
  if (!mounted || typeof window === "undefined") return;
  const rect = mountedRect();
  if (!rect) return;
  const frame = chooserFrame(rect, window.innerWidth);
  const want = mounted.height || 0;
  const below = window.innerHeight - frame.top - CHOOSER_GAP;
  const above = rect.top - CHOOSER_GAP * 2;
  let top = frame.top;
  let room = below;
  // 下方放不下且上方更宽敞时，翻到输入框上方。
  if (want > below && above > below) {
    room = above;
    top = Math.max(CHOOSER_GAP, rect.top - CHOOSER_GAP - Math.min(want, above));
  }
  const height = Math.max(0, Math.min(want, room));
  setStyle(mounted.iframe, {
    left: `${frame.left - CHOOSER_PAD}px`,
    top: `${top - CHOOSER_PAD}px`,
    width: `${frame.width + CHOOSER_PAD * 2}px`,
    height: `${height + CHOOSER_PAD * 2}px`,
    opacity: want > 0 ? "1" : "0"
  });
}

function unmountChooser() {
  if (!mounted) return;
  const current = mounted;
  mounted = null;
  current.iframe.remove();
}

function mountChooser(probe, nonce) {
  unmountChooser();
  const parent = document.body || document.documentElement;
  if (runtimeInvalidated || !parent || typeof document.createElement !== "function") return false;
  if (parent.tagName && parent.tagName.toUpperCase() === "FRAMESET") return false;
  let source;
  try {
    const runtime = readRuntime();
    if (!runtime?.getURL) return false;
    source = runtime.getURL("chooser.html");
  } catch (error) {
    if (!retireInvalidContext(error?.message)) throw error;
    return false;
  }
  const iframe = document.createElement("iframe");
  iframe.setAttribute("title", "Keep Password 账号选择");
  iframe.setAttribute("allowtransparency", "true");
  iframe.setAttribute("tabindex", "-1");
  setStyle(iframe, {
    position: "fixed", "z-index": "2147483647", border: "0", margin: "0", padding: "0",
    background: "transparent", "color-scheme": "light", display: "block", visibility: "visible",
    "min-width": "0", "min-height": "0", "max-width": "none", "max-height": "none",
    width: "0", height: "0", opacity: "0", transform: "none", transition: "opacity 120ms ease", "pointer-events": "auto"
  });
  iframe.src = source;
  mounted = { probe, iframe, height: 0 };
  // 把一次性 nonce 交给候选框页面，它凭此向后台领取候选。目标源限定为扩展自身。
  iframe.addEventListener("load", () => {
    if (mounted && mounted.iframe === iframe && iframe.contentWindow) {
      iframe.contentWindow.postMessage({ kp: "keep-password-nonce", nonce }, new URL(iframe.src).origin);
    }
  });
  parent.appendChild(iframe);
  trackChooser();
  layoutMounted();
  return true;
}

// 关闭由别的 frame 请求挂载在这里的候选框（点网页其他位置、按 Esc）。
function closeMounted() {
  if (!mounted) return;
  const probe = mounted.probe;
  unmountChooser();
  sendRuntime({ type: "chooser-close", probe });
}

function trackChooser() {
  if (typeof window === "undefined" || window.__kpChooserTracked) return;
  window.__kpChooserTracked = true;
  let scheduled = false;
  const refresh = () => {
    scheduled = false;
    if (runtimeInvalidated) return;
    reportGeometry();
    if (mounted) layoutMounted();
    if (lastRelayed && childGeometry.has(lastRelayed)) relayGeometry(lastRelayed);
  };
  const schedule = () => {
    if (scheduled || runtimeInvalidated) return;
    scheduled = true;
    if (typeof requestAnimationFrame === "function") requestAnimationFrame(refresh);
    else refresh();
  };
  window.addEventListener("scroll", schedule, true);
  window.addEventListener("resize", schedule);
}

if (typeof window !== "undefined" && window.addEventListener) {
  window.addEventListener("message", (event) => {
    if (runtimeInvalidated) return;
    const data = event.data;
    if (!data || typeof data !== "object") return;
    if (data.kp === SIZE_MESSAGE) {
      // 只接受我们自己挂上的扩展 iframe 报来的高度。
      if (mounted && event.source === mounted.iframe.contentWindow && Number.isFinite(data.height) && data.height >= 0) {
        mounted.height = Math.min(data.height, 2000);
        layoutMounted();
      }
      return;
    }
    if (data.kp !== GEOMETRY_MESSAGE || typeof data.id !== "string" || data.id.length > 64 || !validRect(data.rect)) return;
    if (!event.source || event.source === window || !frameOffset(event.source)) return;
    childGeometry.set(data.id, { source: event.source, rect: plainRect(data.rect) });
    while (childGeometry.size > 8) childGeometry.delete(childGeometry.keys().next().value);
    trackChooser();
    if (mounted && mounted.probe === data.id) layoutMounted();
    if (!isTopFrame()) relayGeometry(data.id);
  });
}

function showCandidates(candidates, password, otp = null) {
  closeChooser();
  if (runtimeInvalidated || !Array.isArray(candidates) || candidates.length === 0 || !password || !password.isConnected) return;
  const probe = randomId();
  const pageUrl = typeof location !== "undefined" ? location.href : "";
  chooser = { probe, password, otp, version: focusVersion, url: pageUrl };
  const sorted = sortCandidatesByAddress(candidates, pageUrl).map((item) => ({
    id: item.id, accountId: item.accountId, name: item.name, username: item.username, domain: item.domain, website: item.website
  }));
  sendRuntime({
    type: "chooser-open", probe, candidates: sorted,
    mode: otp ? "otp" : isPassword(password) ? "password" : "username", title: document.title
  }, (reply) => {
    if (!chooser || chooser.probe !== probe) return;
    // 顶层页面挂不上（没有内容脚本、frameset 页面等）时，后台让我们在密码框所在的 frame 里显示。
    if (reply && reply.type === "mount-here" && typeof reply.nonce === "string") mountChooser(probe, reply.nonce);
  });
  trackChooser();
  reportGeometry();
}

function updateChooser(candidates) {
  if (!chooser) return;
  const sorted = sortCandidatesByAddress(candidates, chooser.url).map((item) => ({
    id: item.id, accountId: item.accountId, name: item.name, username: item.username, domain: item.domain, website: item.website
  }));
  sendRuntime({ type: "chooser-update", probe: chooser.probe, candidates: sorted });
}

// 后台转来的已授权凭据：只在密码框、页面地址都没变时填入。
function receiveFill(message) {
  const result = { username: message.username || "", password: message.password || "" };
  message.username = "";
  message.password = "";
  try {
    if (!chooser || chooser.probe !== message.probe) {
      return { type: "error", message: "候选框已关闭，请重新点击密码框。" };
    }
    const { password, version, url } = chooser;
    if (chooser.otp) {
      writingOtp = true;
      try {
        if (version !== focusVersion || location.href !== url || typeof message.code !== "string"
          || !fillOtp(chooser.otp, password, message.code))
          return { type: "error", message: "验证码输入框已变化或不匹配，请重新点击。" };
        chooser = null;
        if (mounted?.probe === message.probe) unmountChooser();
        return { type: "filled" };
      } finally {
        writingOtp = false;
        message.code = "";
      }
    }
    if (version !== focusVersion || location.href !== url || !isLoginField(password) || focused !== password) {
      return { type: "error", message: "登录页面或输入框已变化，请重新点击。" };
    }
    suppressFocusUntil = Date.now() + 1600;
    fillLogin(password, result);
    chooser = null;
    if (mounted && mounted.probe === message.probe) unmountChooser();
    showStatus({ type: "filled" });
    scheduleOtpScan();
    return { type: "filled" };
  } catch (_error) {
    return { type: "error", message: "网页不允许填入当前输入框，请刷新网页后重试。" };
  } finally {
    result.username = "";
    result.password = "";
  }
}
// 候选缓存：页面加载时预取，聚焦时直接渲染，再后台刷新一次。只含名称、用户名、域名，不含密码。
// 匹配规则可以包含端口和路径。SPA 跳转到不同路径时重新查询。
const CANDIDATE_TTL_MS = 30 * 1000;
const CANDIDATE_REFRESH_MS = 2 * 1000;
let candidateCache = null;
let candidateInflight = null;

function pageAddress() {
  try {
    const page = new URL(location.href);
    return page.origin + page.pathname;
  } catch (_error) {
    return String((location && location.href) || "");
  }
}

function cacheable(result) {
  // 只缓存有账号的结果；下次聚焦应能找到刚保存的账号或刚解锁的保险库。
  return result?.type === "candidates" && Array.isArray(result.candidates) && result.candidates.length > 0;
}

function resultKey(result) {
  if (!result) return "";
  const candidates = Array.isArray(result.candidates) ? result.candidates.map(item =>
    [item.id, item.accountId, item.name, item.username, item.domain, item.website]) : [];
  return JSON.stringify([result.type, candidates]);
}

function freshCache(host, maxAge) {
  return candidateCache && candidateCache.host === host && Date.now() - candidateCache.at < maxAge ? candidateCache : null;
}

// 合并同一页面地址上的并发查询。
function fetchCandidates(callback) {
  const host = pageAddress();
  if (candidateInflight && candidateInflight.host === host) {
    if (callback) candidateInflight.callbacks.push(callback);
    return;
  }
  const inflight = { host, callbacks: callback ? [callback] : [] };
  candidateInflight = inflight;
  sendRuntime({ type: "discover-candidates", url: location.href, title: document.title }, (response, error) => {
    const result = runtimeInvalidated ? { type: "ready" } : error ? { type: "error", message: error } : response;
    if (candidateInflight === inflight) candidateInflight = null;
    if (!runtimeInvalidated && host === pageAddress()) {
      if (cacheable(result)) candidateCache = { host, at: Date.now(), result };
      else if (result?.type === "noMatch" || result?.type === "locked") candidateCache = null;
    }
    if (inflight.callbacks.length === 0 && result) {
      // 纯预取时不应收到凭据；万一旧版宿主回了 fill，立即清掉。
      result.username = "";
      result.password = "";
      return;
    }
    if (result && result.type === "fill") {
      // 凭据只交给最后一个等待方（最近一次聚焦或按钮），其余的不重复填入。
      inflight.callbacks.slice(0, -1).forEach((done) => done({ type: "ready" }));
      inflight.callbacks[inflight.callbacks.length - 1](result);
      return;
    }
    for (const done of inflight.callbacks) done(result);
  });
}

function prefetchCandidates() {
  if (!document.querySelector || typeof location === "undefined" || !/^https?:/i.test(location.href || "")) return;
  const hasLogin = document.querySelector('input[type="password"], input[autocomplete~="username"]');
  if (hasLogin && !freshCache(pageAddress(), CANDIDATE_TTL_MS)) fetchCandidates(null);
}

// 把查询结果展示到聚焦的输入框上，返回给工具栏徽标用的状态。
function presentCandidates(result, password, automatic, requestVersion, requestedUrl) {
  if (result?.type === "ready") return { type: "ready" };
  // Keep compatibility with a host from before the candidate protocol. It is
  // still safe because that response was already produced after confirmation.
  if (result?.type === "fill") {
    try {
      if (requestVersion !== focusVersion || location.href !== requestedUrl || !isLoginField(password) || focused !== password) {
        const changed = { type: "error", message: "登录页面或输入框已变化，请重新点击。" };
        showStatus(changed, automatic);
        return changed;
      }
      suppressFocusUntil = Date.now() + 1600;
      fillLogin(password, result);
      showStatus({ type: "filled" }, automatic);
      return { type: "filled" };
    } catch (_error) {
      const failed = { type: "error", message: "网页不允许填入当前输入框，请刷新网页后重试。" };
      showStatus(failed, automatic);
      return failed;
    } finally {
      result.username = "";
      result.password = "";
    }
  }
  if (result?.type === "candidates" && Array.isArray(result.candidates)) {
    if (requestVersion !== focusVersion || location.href !== requestedUrl || !isLoginField(password) || focused !== password) {
      return { type: "ready" };
    }
    showCandidates(result.candidates, password);
    return { type: "candidates" };
  }
  const fallback = result || { type: "error", message: "没有可填入的记录。" };
  showStatus(fallback, automatic && ["noMatch", "cancelled"].includes(fallback.type));
  return fallback;
}

function requestCandidates(password, automatic, sendResponse) {
  if (runtimeInvalidated) {
    sendResponse({ type: "ready" });
    return false;
  }
  const requestVersion = focusVersion;
  const requestedUrl = location.href;
  const host = pageAddress();
  const cached = freshCache(host, CANDIDATE_TTL_MS);
  if (cached) {
    // 有缓存就立即显示，不等本机宿主。
    sendResponse(presentCandidates(cached.result, password, automatic, requestVersion, requestedUrl));
    if (Date.now() - cached.at < CANDIDATE_REFRESH_MS) return false;
    const shownKey = resultKey(cached.result);
    fetchCandidates((fresh) => {
      // 后台刷新只在结果变化、且用户还停在同一个输入框、还没选账号时才更新界面。
      if (resultKey(fresh) === shownKey || requestVersion !== focusVersion
        || location.href !== requestedUrl || focused !== password || chooser?.password !== password) return;
      if (cacheable(fresh)) {
        updateChooser(fresh.candidates);
      } else if (fresh?.type === "noMatch" || fresh?.type === "locked") {
        closeChooser();
      }
    });
    return false;
  }
  fetchCandidates((result) => {
    sendResponse(presentCandidates(result, password, automatic, requestVersion, requestedUrl));
  });
  return true;
}

document.addEventListener("focusin", (event) => rememberPassword(event.target, event.isTrusted !== false), true);
document.addEventListener("keydown", (event) => {
  if (event.key !== "Escape") return;
  focusVersion++;
  closeChooser();
  closeMounted();
}, true);
document.addEventListener("pointerdown", (event) => {
  const onChooser = mounted && event.target === mounted.iframe;
  if (chooser && event.target !== chooser.password && !onChooser) closeChooser();
  else if (!chooser && mounted && !onChooser) closeMounted();
}, true);
// 关掉候选框后再点一次仍处于焦点的输入框，不会触发 focusin：用 click 重新打开。
document.addEventListener("click", (event) => {
  if (runtimeInvalidated) return;
  const target = event.target;
  if (!chooser && event.isTrusted !== false && target === document.activeElement && (isLoginField(target) || otpFields(target).length)) {
    rememberPassword(target, true);
  }
}, true);
function initializeLoginFields() {
  if (runtimeInvalidated) return;
  if (document.activeElement && !focused) rememberPassword(document.activeElement);
  prefetchCandidates();
  scheduleOtpScan();
}

// Check delayed forms briefly after login or navigation, without watching page mutations.
let otpScanTimer;
function scheduleOtpScan() {
  if (!isTopFrame() || !document.querySelectorAll) return;
  clearTimeout(otpScanTimer);
  const delays = [200, 600, 1500, 3000];
  function check() {
    if (runtimeInvalidated) return;
    if (chooser && (!chooser.password.isConnected || chooser.url !== location.href)) closeChooser();
    scanOtp();
    if (delays.length) otpScanTimer = setTimeout(check, delays.shift());
  }
  check();
}

function receiveRuntimeMessage(message, _sender, sendResponse) {
  if (runtimeInvalidated) return false;
  if (message?.type === "registration-check-document" && isTopFrame()) {
    sendResponse({ url: location.href });
    return false;
  }
  if (message?.type === "popup-assist" && isTopFrame() && message.url === location.href && location.protocol === "https:") {
    assistUntil = Date.now() + 120000;
    sendResponse({ type: "armed" });
    return false;
  }
  if (["popup-form", "popup-new-password", "popup-otp-fill", "popup-read"].includes(message?.type)) {
    if (message.url !== location.href) return false;
    if (message.type === "popup-form") {
      popupDocumentToken ??= randomId();
      sendResponse({ token: popupDocumentToken });
    } else if (message.type === "popup-read") {
      sendResponse(readNewPasswordForm());
    } else {
      sendResponse({ filled: applyPopupValue(message) });
    }
    return false;
  }
  if (message && message.type === "chooser-mount") {
    // 只有顶层页面负责挂载；后台已核对这个 probe 来自同一标签页。
    sendResponse({ type: mountChooser(String(message.probe || ""), String(message.nonce || "")) ? "mounted" : "failed" });
    return false;
  }
  if (message && message.type === "chooser-unmount") {
    if (mounted && mounted.probe === message.probe) unmountChooser();
    if (chooser && chooser.probe === message.probe) chooser = null;
    sendResponse({ type: "ready" });
    return false;
  }
  if (message && message.type === "chooser-fill") {
    sendResponse(receiveFill(message));
    return false;
  }
  if (!message || message.type !== "fill-request") return false;
  const automatic = message.automatic === true;
  const active = document.activeElement;
  const password = isLoginField(active) ? active : focused;
  if (!isLoginField(password)) {
    const result = { type: "error", message: "请先聚焦用户名或密码框，再使用扩展按钮或快捷键。" };
    showStatus(result, automatic);
    sendResponse(result);
    return false;
  }
  return requestCandidates(password, automatic, sendResponse);
}

try {
  readRuntime()?.onMessage.addListener(receiveRuntimeMessage);
} catch (error) {
  if (!retireInvalidContext(error?.message)) throw error;
}

if (document.readyState === "loading") {
  document.addEventListener("DOMContentLoaded", initializeLoginFields, { once: true });
} else {
  initializeLoginFields();
}

if (typeof window !== "undefined" && isTopFrame() && typeof document.querySelector === "function") {
  document.addEventListener("submit", observeRegistrationSubmit, true);
  document.addEventListener("submit", scheduleOtpScan, true);
  if (document.readyState === "complete") reportRegistrationDestination();
  else window.addEventListener("load", reportRegistrationDestination, { once: true });
  if (window.navigation) {
    let destinationTimer;
    window.navigation.addEventListener("navigatesuccess", () => {
      scheduleOtpScan();
      clearTimeout(destinationTimer);
      destinationTimer = setTimeout(reportRegistrationDestination, 500);
    });
  }
}
