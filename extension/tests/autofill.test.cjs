const assert = require("node:assert/strict");
const { readFileSync } = require("node:fs");
const { join } = require("node:path");
const test = require("node:test");
const vm = require("node:vm");

const backgroundSource = readFileSync(join(__dirname, "..", "background.js"), "utf8");
const contentSource = readFileSync(join(__dirname, "..", "content.js"), "utf8");
const chooserSource = readFileSync(join(__dirname, "..", "chooser.js"), "utf8");
const popupHtml = readFileSync(join(__dirname, "..", "popup.html"), "utf8");

function event() {
  return { listeners: [], addListener(callback) { this.listeners.push(callback); } };
}

test("popup keeps a fixed width so Chrome and Edge action popups cannot collapse", () => {
  assert.match(popupHtml, /html,\s*body\s*\{[^}]*width:\s*392px/);
  assert.match(popupHtml, /html,\s*body\s*\{[^}]*min-width:\s*392px/);
  assert.doesNotMatch(popupHtml, /max-width:\s*100vw/);
  assert.doesNotMatch(popupHtml, /\d+vw/);
});

test("chooser tries the shared session and asks for a key only when locked", () => {
  const elements = new Map();
  const sent = [];
  const port = { onMessage: event(), onDisconnect: event(), postMessage: message => sent.push(message) };
  let hideThumb;
  function element() {
    const classes = new Set();
    return {
      children: [], style: {}, offsetTop: 0, offsetHeight: 42, scrollHeight: 42,
      classList: { add: name => classes.add(name), remove: name => classes.delete(name), contains: name => classes.has(name) },
      listeners: {},
      appendChild(child) { this.children.push(child); },
      replaceChildren() { this.children = []; },
      querySelectorAll() { return this.children; },
      addEventListener(type, callback) { this.listeners[type] = callback; },
      focus() { this.focused = true; }
    };
  }
  const sandbox = {
    setTimeout(callback) { hideThumb = callback; return 1; },
    clearTimeout() { hideThumb = undefined; },
    document: {
      querySelector(selector) {
        if (!elements.has(selector)) elements.set(selector, element());
        return elements.get(selector);
      },
      createElement: element,
      addEventListener() {}
    },
    window: { parent: { postMessage() {} }, addEventListener() {} },
    chrome: { runtime: { connect: () => port } }
  };
  vm.runInNewContext(chooserSource, sandbox);
  const list = elements.get(".list");
  const key = elements.get(".key");
  const input = elements.get(".key-input");
  sandbox.onMessage({ type: "init", candidates: [{
    id: "entry", accountId: "account", username: "tester", name: "后台",
    website: "http://intranet:8080/admin"
  }] });
  assert.equal(key.classList.contains("visible"), false);
  assert.equal(list.classList.contains("scrolling"), false);
  list.listeners.scroll();
  assert.equal(list.classList.contains("scrolling"), true);
  hideThumb();
  assert.equal(list.classList.contains("scrolling"), false);
  assert.equal(list.children[0].children[0].textContent, "tester");
  assert.equal(list.children[0].children[1].textContent, "http://intranet:8080/admin · 后台");
  list.children[0].listeners.click();
  assert.equal(key.classList.contains("visible"), true);
  assert.equal(list.style.display, "none");
  assert.equal(input.hidden, true);
  assert.deepEqual({ ...sent.shift() }, { type: "fill", entryId: "entry", accountId: "account", shortKey: "" });
  sandbox.onMessage({ type: "locked" });
  assert.equal(input.hidden, false);
  assert.equal(input.focused, true);
  input.value = "test-key";
  key.listeners.submit({ preventDefault() {} });
  assert.deepEqual({ ...sent[0] }, { type: "fill", entryId: "entry", accountId: "account", shortKey: "test-key" });
  assert.equal(input.value, "");
  Object.defineProperty(sandbox.chrome.runtime, "lastError", {
    get() { throw new Error("Extension context invalidated."); }
  });
  port.onDisconnect.listeners[0]();
  assert.equal(elements.get(".box").hidden, true);
  assert.equal(sent.length, 1);
});

function background(store = {}, frameReply = null) {
  const sent = [];
  const badges = [];
  const titles = [];
  const nativeMessages = [];
  const ports = [];
  const timers = new Map();
  let timerId = 0;
  const makePort = () => {
    const created = { onMessage: event(), onDisconnect: event(), postMessage(message) { nativeMessages.push(message); }, disconnect() { this.disconnected = true; } };
    ports.push(created);
    return created;
  };
  const port = makePort();
  let connects = 0;
  const chrome = {
    runtime: {
      onMessage: event(), onConnect: event(),
      connectNative: () => (connects++ === 0 ? port : makePort()),
      getURL: (path) => `chrome-extension://kp/${path}`
    },
    storage: { session: {
      set(values, callback) { Object.assign(store, values); callback?.(); },
      get(key, callback) { callback(store); },
      remove(key) { delete store[key]; }
    } },
    action: {
      onClicked: event(), setBadgeText(value) { badges.push(value); },
      setBadgeBackgroundColor() {}, setTitle(value) { titles.push(value); }
    },
    commands: { onCommand: event() },
    tabs: {
      onRemoved: event(), onUpdated: event(),
      sendMessage(tabId, message, target, callback) {
        sent.push({ tabId, message, target });
        callback(frameReply ? frameReply(tabId, message, target) : { type: "filled" });
      }
    }
  };
  vm.runInNewContext(backgroundSource, {
    chrome, URL, crypto: require("node:crypto").webcrypto,
    setTimeout(callback, ms) { timers.set(++timerId, { callback, ms }); return timerId; },
    clearTimeout(id) { timers.delete(id); }
  });
  return { chrome, store, sent, badges, titles, nativeMessages, port, ports, timers,
    connects: () => connects,
    connect: (sender) => {
      const chooserPort = { name: "kp-chooser", sender, onMessage: event(), onDisconnect: event(), posted: [],
        postMessage(message) { this.posted.push(message); }, disconnect() { this.disconnected = true; } };
      chrome.runtime.onConnect.listeners[0](chooserPort);
      return chooserPort;
    },
    receive: chrome.runtime.onMessage.listeners[0], click: chrome.action.onClicked.listeners[0] };
}

test("a login form inside an iframe gets its chooser mounted on the top page and filled back in its own frame", () => {
  let mountNonce;
  const harness = background({}, (_tabId, message, target) => {
    if (message.type === "chooser-mount") {
      assert.equal(target.frameId, 0);
      mountNonce = message.nonce;
      return { type: "mounted" };
    }
    return message.type === "chooser-fill" ? { type: "filled" } : { type: "ready" };
  });
  const frameSender = { tab: { id: 9 }, frameId: 3, documentId: "login-doc", url: "https://dl.reg.163.com/webzj/login" };
  let opened;
  harness.receive({ type: "chooser-open", probe: "p1", mode: "password", title: "163",
    candidates: [{ id: "e1", accountId: "a1", name: "163邮箱", username: "kp@163.com", domain: "163.com", password: "leak" }] },
  frameSender, (reply) => { opened = reply; });
  assert.equal(opened.type, "mounting");
  assert.ok(mountNonce && mountNonce.length >= 32);

  const page = { tab: { id: 9 }, frameId: 0, url: "chrome-extension://kp/chooser.html" };
  const forged = harness.connect(page);
  forged.onMessage.listeners[0]({ type: "hello", nonce: "f".repeat(32) });
  assert.equal(forged.posted[0].type, "denied");

  const otherTab = harness.connect({ ...page, tab: { id: 10 } });
  otherTab.onMessage.listeners[0]({ type: "hello", nonce: mountNonce });
  assert.equal(otherTab.posted[0].type, "denied");

  const chooserPort = harness.connect(page);
  chooserPort.onMessage.listeners[0]({ type: "hello", nonce: mountNonce });
  assert.equal(chooserPort.posted[0].type, "init");
  assert.equal(chooserPort.posted[0].candidates[0].username, "kp@163.com");
  assert.equal(chooserPort.posted[0].candidates[0].password, undefined);

  chooserPort.onMessage.listeners[0]({ type: "fill", entryId: "e1", accountId: "a1", shortKey: "1234", url: "https://evil.example" });
  const request = harness.nativeMessages.at(-1);
  assert.equal(request.type, "fill-candidate");
  assert.equal(request.url, "https://dl.reg.163.com/webzj/login");
  assert.equal(request.shortKey, "1234");
  harness.port.onMessage.listeners[0]({ type: "fill", username: "kp@163.com", password: "secret", requestId: request.requestId });

  const fill = harness.sent.find((item) => item.message.type === "chooser-fill");
  assert.equal(fill.target.frameId, 3);
  assert.equal(fill.target.documentId, "login-doc");
  assert.equal(fill.message.password, "");
  assert.ok(harness.sent.some((item) => item.message.type === "chooser-unmount" && item.target.frameId === 0));
  assert.equal(chooserPort.disconnected, true);
});

test("a chooser cannot pick an account that the frame did not offer, and falls back to its own frame when the top page cannot mount", () => {
  const harness = background({}, (_tabId, message) => (message.type === "chooser-mount" ? undefined : { type: "ready" }));
  let opened;
  harness.receive({ type: "chooser-open", probe: "p2", candidates: [{ id: "e1", accountId: "a1" }] },
    { tab: { id: 4 }, frameId: 2, url: "https://login.example/" }, (reply) => { opened = reply; });
  assert.equal(opened.type, "mount-here");
  const chooserPort = harness.connect({ tab: { id: 4 }, frameId: 2, url: "chrome-extension://kp/chooser.html" });
  chooserPort.onMessage.listeners[0]({ type: "hello", nonce: opened.nonce });
  chooserPort.onMessage.listeners[0]({ type: "fill", entryId: "other", accountId: "a1", shortKey: "x" });
  assert.equal(harness.nativeMessages.length, 0);
  assert.equal(chooserPort.posted.at(-1).type, "error");
});

test("a page that is not the extension chooser cannot open a chooser port", () => {
  const harness = background();
  const port = harness.connect({ tab: { id: 1 }, frameId: 0, url: "https://evil.example/" });
  assert.equal(port.disconnected, true);
});

test("only the extension popup can request vault spaces or unlock via browser-spaces", () => {
  const harness = background();
  const msg = { type: "popup-spaces", shortKey: "dummy" };
  const page = { tab: { id: 2 }, url: "https://example.test" };
  assert.equal(harness.receive(msg, page, () => {}), false);
  assert.equal(harness.receive({ type: "browser-spaces" }, page, () => {}), false);
  assert.equal(harness.nativeMessages.length, 0);
  let result;
  harness.receive(msg, { url: "chrome-extension://kp/popup.html" }, reply => { result = reply; });
  const native = harness.nativeMessages[0];
  assert.equal(native.type, "browser-spaces");
  assert.equal(native.shortKey, "dummy");
  harness.port.onMessage.listeners[0]({ type: "spaces", spaces: ["Work"], requestId: native.requestId });
  assert.equal(result.spaces[0], "Work");
});

test("website frames cannot invoke the popup write command and stale popup targets cannot save", () => {
  const harness = background();
  harness.chrome.tabs.query = (_query, callback) => callback([{ id: 2, url: "https://service.example/change" }]);
  const request = { type: "popup-update", url: "https://service.example/old", password: "dummy" };
  assert.equal(harness.receive(request, { tab: { id: 2 }, url: "https://service.example/change" }, () => {}), false);
  let result;
  const popup = { url: "chrome-extension://kp/popup.html" };
  assert.equal(harness.receive(request, popup, reply => { result = reply; }), true);
  assert.equal(result.type, "error");
  assert.equal(harness.nativeMessages.length, 0);

  const current = "https://service.example/change";
  assert.equal(harness.receive({ ...request, url: current }, popup, () => {}), true);
  assert.equal(harness.nativeMessages[0].type, "browser-update");
  assert.equal(harness.nativeMessages[0].url, current);
});

test("icon import is limited to the extension popup and the current tab", () => {
  const h = background();
  const url = "https://service.example/sign-in";
  h.chrome.tabs.query = (_query, callback) => callback([{ id: 2, url }]);
  const popup = { url: "chrome-extension://kp/popup.html" };
  const msg = { type: "popup-icon", url, iconPng: "iVBORw0KGgoAAA", entryId: "e", accountId: "a" };
  h.receive(msg, { tab: { id: 2 }, url }, () => {});
  h.receive({ ...msg, url: url + "/stale" }, popup, () => {});
  h.receive({ ...msg, iconPng: "not an image" }, popup, () => {});
  assert.equal(h.nativeMessages.length, 0);
  h.receive(msg, popup, () => {});
  assert.equal(h.nativeMessages.length, 1);
  assert.equal(h.nativeMessages[0].type, "browser-icon");
  assert.equal(h.nativeMessages[0].iconPng, msg.iconPng);
  assert.equal(h.nativeMessages[0].url, url);
});

test("the popup sends an OTP to the captured document and receives status only", async () => {
  const harness = background();
  const url = "https://service.example/verify";
  harness.chrome.tabs.query = (_query, callback) => callback([{ id: 2, url }]);
  const messages = [];
  harness.chrome.tabs.sendMessage = async (_tabId, message) => {
    messages.push(message);
    return message.type === "popup-form" ? { token: "current-document" } : { filled: true };
  };
  const result = new Promise(resolve => harness.receive({ type: "popup-otp", url, shortKey: "dummy" },
    { url: "chrome-extension://kp/popup.html" }, resolve));
  await new Promise(resolve => setImmediate(resolve));
  const request = harness.nativeMessages[0];
  assert.equal(request.type, "fill-otp");
  harness.port.onMessage.listeners[0]({ type: "otp", code: "123456", requestId: request.requestId });
  assert.equal((await result).type, "filled");
  assert.equal((await result).code, undefined);
  assert.equal(messages[1].token, "current-document");
  assert.equal(messages[1].url, url);
});

test("only popup can request a global search and search cannot ask for fill", () => {
  const h = background();
  const message = { type: "popup-search", query: " mail ", password: "ignored" };
  h.receive(message, { tab: { id: 2 }, url: "https://example.test" }, () => {});
  assert.equal(h.nativeMessages.length, 0);
  h.receive(message, { url: "chrome-extension://kp/popup.html" }, () => {});
  assert.equal(h.nativeMessages[0].type, "browser-search");
  assert.equal(h.nativeMessages[0].title, "mail");
  assert.equal(h.nativeMessages[0].password, undefined);
});

for (const update of [false, true])
test((update ? "update" : "registration") + " waits for same origin and popup approval", async () => {
  const harness = background();
  let activeTab = { id: 4, url: "https://test.example/signup" };
  harness.chrome.tabs.query = (_query, reply) => reply([activeTab]);
  const popup = { url: "chrome-extension://kp/popup.html" };
  const request = (message, sender = popup) => new Promise(resolve => harness.receive(message, sender, resolve));
  const submission = { type: "registration-submitted", username: "test-user", password: "placeholder" };
  await request(submission, { tab: activeTab, frameId: 0, url: activeTab.url });
  assert.equal((await request({ type: "popup-registration" })).type, "ready");
  assert.equal(harness.nativeMessages.length, 0);
  await request({ type: "registration-completed-page" }, { tab: { id: 8 }, frameId: 0, url: "https://test.example/welcome" });
  await request({ type: "registration-completed-page" }, { tab: activeTab, frameId: 0, url: "https://other.example/welcome" });
  assert.equal((await request({ type: "popup-registration" })).type, "ready");
  const url = "https://test.example/welcome";
  await request({ type: "registration-completed-page" }, { tab: activeTab, documentId: "destination", frameId: 0, url });
  activeTab = { id: 4 };
  harness.chrome.tabs.sendMessage = async (_tabId, message, target) => {
    assert.equal(message.type, "registration-check-document");
    assert.equal(target.documentId, "destination");
    return { url };
  };
  const draft = await request({ type: "popup-registration" });
  assert.equal(draft.username, "test-user");
  assert.equal(draft.password, undefined);
  const save = { type: "popup-registration-save", url, token: draft.token, space: "Work" };
  assert.equal((await request({ ...save, token: "wrong" })).type, "error");
  assert.equal(harness.nativeMessages.length, 0);
  if (update) Object.assign(save, { accountId: "account", entryId: "entry" });
  const lookup = request({ type: "popup-registration-list", url, token: draft.token });
  await new Promise(resolve => setImmediate(resolve));
  const query = harness.nativeMessages.shift();
  assert.equal(query.type, "discover-candidates");
  assert.equal(query.url, "https://test.example");
  harness.port.onMessage.listeners[0]({ type: "noMatch", requestId: query.requestId });
  assert.equal((await lookup).url, url);
  const response = request(save);
  await new Promise(resolve => setImmediate(resolve));
  const native = harness.nativeMessages[0];
  assert.equal(native.type, update ? "browser-update" : "browser-save");
  assert.equal(native.accountId, update ? "account" : undefined);
  assert.equal(native.url, "https://test.example");
  assert.equal(native.password, "placeholder");
  assert.equal(native.space, "Work");
  harness.port.onMessage.listeners[0]({ type: "saved", requestId: native.requestId });
  assert.equal((await response).type, "saved");
  assert.equal((await request({ type: "popup-registration" })).type, "ready");
});

test("one request reaches only the last focused frame, including after worker suspension", () => {
  const first = background();
  first.receive({ type: "password-focused" }, { tab: { id: 7 }, frameId: 0, documentId: "old-document" }, () => {});
  first.receive({ type: "password-focused" }, { tab: { id: 7 }, frameId: 4, documentId: "login-document" }, () => {});
  const restarted = background(first.store);
  restarted.click({ id: 7 });
  assert.equal(restarted.sent.length, 1);
  assert.equal(restarted.sent[0].target.frameId, 4);
  assert.equal(restarted.sent[0].target.documentId, "login-document");
  assert.equal(restarted.badges[0].text, "OK");
  restarted.chrome.tabs.onUpdated.listeners[0](7, { status: "loading" });
  restarted.click({ id: 7 });
  assert.equal(restarted.sent[1].target.frameId, 0);
});

test("a password focus only records the frame; the content script queries candidates itself", () => {
  const harness = background();
  let reply;
  harness.receive({ type: "password-focused" }, { tab: { id: 11 }, frameId: 2, documentId: "login" }, (value) => { reply = value; });
  assert.equal(reply.type, "ready");
  assert.equal(harness.sent.length, 0);
  assert.equal(harness.nativeMessages.length, 0);
  assert.deepEqual({ ...harness.store["password-frame-11"] }, { frameId: 2, documentId: "login" });
});

test("requests share one native port and replies are matched by requestId", () => {
  const harness = background();
  const replies = [];
  const sender = { tab: { id: 5 }, url: "https://real.example/login" };
  harness.receive({ type: "discover-candidates" }, sender, (value) => replies.push(["first", value]));
  harness.receive({ type: "discover-candidates" }, sender, (value) => replies.push(["second", value]));
  assert.equal(harness.connects(), 1);
  const [first, second] = harness.nativeMessages;
  assert.notEqual(first.requestId, second.requestId);
  harness.port.onMessage.listeners[0]({ type: "noMatch", requestId: second.requestId });
  harness.port.onMessage.listeners[0]({ type: "candidates", candidates: [], requestId: first.requestId });
  assert.deepEqual(replies.map(([name, value]) => [name, value.type, value.requestId]),
    [["second", "noMatch", undefined], ["first", "candidates", undefined]]);
  harness.receive({ type: "discover-candidates" }, sender, () => {});
  assert.equal(harness.connects(), 1);
});

test("an older host that answers once without requestId still serves every request", () => {
  const harness = background();
  const replies = [];
  const sender = { tab: { id: 5 }, url: "https://real.example/login" };
  harness.receive({ type: "discover-candidates" }, sender, (value) => replies.push(value.type));
  harness.receive({ type: "discover" }, sender, (value) => replies.push(value.type));
  harness.port.onMessage.listeners[0]({ type: "noMatch" });
  harness.port.onDisconnect.listeners[0]();
  assert.deepEqual(replies, ["noMatch"]);
  assert.equal(harness.connects(), 2);
  assert.equal(harness.nativeMessages.at(-1).type, "discover");
  harness.ports[1].onMessage.listeners[0]({ type: "fill", username: "a", password: "b" });
  assert.deepEqual(replies, ["noMatch", "fill"]);
});

test("an idle native port is closed so the worker can sleep", () => {
  const harness = background();
  harness.receive({ type: "discover-candidates" }, { tab: { id: 5 }, url: "https://real.example/login" }, () => {});
  const { requestId } = harness.nativeMessages[0];
  harness.port.onMessage.listeners[0]({ type: "noMatch", requestId });
  const idle = Array.from(harness.timers.values()).find((timer) => timer.ms === 5 * 60 * 1000);
  idle.callback();
  assert.equal(harness.port.disconnected, true);
  harness.receive({ type: "discover-candidates" }, { tab: { id: 5 }, url: "https://real.example/login" }, () => {});
  assert.equal(harness.connects(), 2);
});

test("matching uses the browser-reported frame URL and preserves host errors", () => {
  const harness = background();
  let response;
  harness.receive({ type: "discover", url: "https://forged.example", title: "Login" },
    { tab: { id: 1 }, url: "https://real.example/login" }, (result) => { response = result; });
  assert.equal(harness.nativeMessages[0].url, "https://real.example/login");
  harness.chrome.runtime.lastError = { message: "Specified native messaging host not found." };
  harness.port.onDisconnect.listeners[0]();
  assert.match(response.message, /not found/);
});

test("discovery uses the browser URL and raw content messages cannot request credentials", () => {
  const harness = background();
  harness.receive({ type: "discover-candidates", url: "https://forged.example", title: "Login" },
    { tab: { id: 5 }, url: "https://real.example/login" }, () => {});
  assert.equal(harness.nativeMessages[0].type, "discover-candidates");
  assert.equal(harness.nativeMessages[0].url, "https://real.example/login");

  harness.receive({ type: "fill-candidate", entryId: "entry", accountId: "account", shortKey: "key" },
    { tab: { id: 5 }, url: "https://real.example/login" }, () => {});
  assert.equal(harness.nativeMessages.length, 1);
});

test("a missing content script gives visible toolbar guidance", () => {
  const harness = background();
  harness.chrome.tabs.sendMessage = (_tabId, _message, _target, callback) => {
    harness.chrome.runtime.lastError = { message: "Receiving end does not exist." };
    callback();
    delete harness.chrome.runtime.lastError;
  };
  harness.click({ id: 3 });
  assert.equal(harness.badges[0].text, "!");
  assert.match(harness.titles[0].title, /刷新登录网页/);
});

function content({ readOnly = false } = {}) {
  const listeners = {};
  const inputs = [];
  const requests = [];
  const notices = [];
  class Input {
    constructor(type) {
      this.type = type;
      this.isConnected = true;
      this.disabled = false;
      this.readOnly = false;
      this.events = [];
      this._value = "";
      this.form = { querySelector: () => inputs.find((input) => input.type === "text"), querySelectorAll: () => inputs };
    }
    get value() { return this._value; }
    set value(value) { this._value = value; }
    getAttribute(name) { return name === "type" ? this.type : null; }
    focus() { document.activeElement = this; }
    dispatchEvent(value) { this.events.push(value.type); }
  }
  const username = new Input("text");
  const password = new Input("password");
  password.readOnly = readOnly;
  inputs.push(username, password);
  const document = {
    title: "Login", activeElement: password,
    addEventListener(name, callback) { listeners[name] = callback; },
    createElement() { return { setAttribute() {}, style: {}, remove() {} }; },
    documentElement: { appendChild(value) { notices.push(value.textContent); } }
  };
  const location = { href: "https://real.example/login" };
  const chrome = { runtime: {
    onMessage: event(),
    sendMessage(message, callback) {
      if (message.type === "discover" || message.type === "discover-candidates") { requests.push({ message, callback }); }
      else { callback({ type: "ready" }); }
    }
  } };
  const context = vm.createContext({
    HTMLInputElement: Input, document, location, chrome,
    Event: class { constructor(type) { this.type = type; } },
    setTimeout: () => 1, clearTimeout() {}
  });
  vm.runInContext(contentSource, context);
  return { username, password, notices, requests, location,
    runtime: chrome.runtime, listeners, context, receive: chrome.runtime.onMessage.listeners[0] };
}

test("closing a chooser on a page left open across extension reload is silent", () => {
  const harness = content();
  harness.receive({ type: "fill-request" }, {}, () => {});
  harness.requests[0].callback({ type: "candidates", candidates: [{ id: "e", accountId: "a" }] });
  vm.runInContext("mounted = { probe: chooser.probe, iframe: { remove() { globalThis.removed = true; } } };", harness.context);
  let calls = 0;
  harness.runtime.sendMessage = () => {
    calls++;
    throw new Error("Extension context invalidated.");
  };
  harness.listeners.pointerdown({ target: {} });
  harness.listeners.focusin({ target: harness.password, isTrusted: true });
  assert.equal(harness.context.removed, true);
  assert.equal(calls, 1);
  assert.deepEqual(harness.notices, []);
});

test("a discovery callback reporting an invalidated context stays quiet", () => {
  const harness = content();
  let reply;
  harness.receive({ type: "fill-request" }, {}, (value) => { reply = value; });
  harness.runtime.lastError = { message: "Extension context invalidated." };
  harness.requests[0].callback(undefined);
  assert.equal(reply.type, "ready");
  assert.deepEqual(harness.notices, []);
});

test("a throwing lastError getter retires the old page without using its reply", () => {
  const harness = content();
  let reply;
  harness.receive({ type: "fill-request" }, {}, (value) => { reply = value; });
  Object.defineProperty(harness.runtime, "lastError", {
    get() { throw new Error("Extension context invalidated."); }
  });
  const response = { type: "fill", username: "stale", password: "dummy" };
  harness.requests[0].callback(response);
  harness.listeners.focusin({ target: harness.password, isTrusted: true });
  assert.equal(harness.requests.length, 1);
  assert.equal(reply.type, "ready");
  assert.equal(harness.password.value, "");
  assert.deepEqual(harness.notices, []);
});

test("a throwing getURL getter stops old chooser mounts", () => {
  const harness = content();
  Object.defineProperty(harness.runtime, "getURL", {
    get() { throw new Error("Extension context invalidated."); }
  });
  let reply;
  harness.receive({ type: "chooser-mount", probe: "old", nonce: "old" }, {}, value => { reply = value; });
  assert.equal(reply.type, "failed");
  assert.equal(vm.runInContext("runtimeInvalidated && !mounted", harness.context), true);
});

test("controlled inputs get native values and input/change events after approval", () => {
  const harness = content();
  let overriddenSetterCalls = 0;
  Object.defineProperty(harness.password, "value", {
    get() { return this._value; }, set() { overriddenSetterCalls += 1; }
  });
  let result;
  assert.equal(harness.receive({ type: "fill-request" }, {}, (response) => { result = response; }), true);
  const secret = { type: "fill", username: "alice", password: "test-password" };
  harness.requests[0].callback(secret);
  assert.equal(harness.username.value, "alice");
  assert.equal(harness.password.value, "test-password");
  assert.equal(overriddenSetterCalls, 0);
  assert.deepEqual(harness.password.events, ["input", "change"]);
  assert.equal(result.type, "filled");
  assert.equal(secret.password, "");
  assert.match(harness.notices.at(-1), /已填入/);
});

test("host registration and locked-vault errors are visible in the page", () => {
  for (const response of [
    { type: "error", message: "Specified native messaging host not found." },
    { type: "locked" }
  ]) {
    const harness = content();
    harness.receive({ type: "fill-request" }, {}, () => {});
    harness.requests[0].callback(response);
    assert.match(harness.notices.at(-1), response.type === "locked" ? /先解锁/ : /还没有连上/);
    assert.equal(harness.password.value, "");
  }
});

test("navigation or a replaced field while awaiting approval prevents filling", () => {
  for (const change of [
    (harness) => { harness.location.href = "https://real.example/other"; },
    (harness) => { harness.password.isConnected = false; }
  ]) {
    const harness = content();
    let result;
    harness.receive({ type: "fill-request" }, {}, (response) => { result = response; });
    change(harness);
    const secret = { type: "fill", username: "alice", password: "test-password" };
    harness.requests[0].callback(secret);
    assert.equal(harness.password.value, "");
    assert.equal(harness.username.value, "");
    assert.equal(secret.password, "");
    assert.equal(result.type, "error");
  }
});

test("candidates closer to the page address come first and the menu stays under the field", () => {
  const sandbox = {
    HTMLInputElement: function Input() {},
    document: { addEventListener() {}, activeElement: null, createElement() { return { setAttribute() {}, style: {} }; } },
    location: { href: "https://login.example.com/signin" },
    chrome: { runtime: { onMessage: event(), sendMessage(_message, callback) { callback({ type: "ready" }); } } },
    Event: class { constructor(type) { this.type = type; } },
    setTimeout: () => 1,
    clearTimeout() {},
    URL
  };
  vm.runInNewContext(contentSource, sandbox);
  const ordered = sandbox.sortCandidatesByAddress([
    { domain: "shop.example.com", name: "远" },
    { domain: "login.example.com", name: "近" },
    { domain: "example.com", name: "根" }
  ], sandbox.location.href);
  assert.deepEqual(ordered.map((item) => item.name), ["近", "根", "远"]);
  // 宽输入框下方仍显示紧凑的候选面板。
  const frame = sandbox.chooserFrame({ left: 240, right: 640, top: 100, bottom: 132 }, 1000);
  assert.equal(frame.left, 240);
  assert.equal(frame.top, 140);
  assert.equal(frame.width, 320);
  // 很窄的输入框：保持左对齐，宽度不小于 260（短密钥输入行需要空间）。
  const narrow = sandbox.chooserFrame({ left: 240, right: 420, top: 100, bottom: 132 }, 1000);
  assert.equal(narrow.left, 240);
  assert.equal(narrow.width, 260);
  // 靠近视口右边：整体左移，不超出视口。
  const edge = sandbox.chooserFrame({ left: 900, right: 980, top: 100, bottom: 132 }, 1000);
  assert.equal(edge.width, 260);
  assert.ok(edge.left + edge.width <= 1000 - 8);
});

function openContent({ href, active = 0, inputs }) {
  const requests = [];
  const notices = [];
  class Input {
    constructor(type, attrs = {}) {
      this.type = type;
      this.attrs = { type, ...attrs };
      this.isConnected = true;
      this.disabled = false;
      this.readOnly = false;
      this.hidden = false;
      this.events = [];
      this._value = "";
    }
    get value() { return this._value; }
    set value(next) { this._value = next; }
    getAttribute(name) { return Object.prototype.hasOwnProperty.call(this.attrs, name) ? this.attrs[name] : null; }
    focus() {}
    dispatchEvent(value) { this.events.push(value.type); }
  }
  const fields = inputs.map(([type, attrs]) => new Input(type, attrs));
  const document = {
    title: "Sign in",
    activeElement: fields[active],
    addEventListener() {},
    createElement() { return { setAttribute() {}, style: {}, remove() {} }; },
    documentElement: { appendChild(value) { notices.push(value.textContent); } },
    querySelectorAll(selector) {
      return selector === 'input[type="password"]' ? fields.filter((field) => field.type === "password") : [];
    }
  };
  const location = { href };
  const chrome = { runtime: {
    onMessage: event(),
    sendMessage(message, callback) {
      if (message.type === "discover" || message.type === "discover-candidates") requests.push({ message, callback });
      else callback({ type: "ready" });
    }
  } };
  vm.runInNewContext(contentSource, {
    HTMLInputElement: Input, document, location, chrome, URL,
    Event: class { constructor(type) { this.type = type; } },
    setTimeout: () => 1, clearTimeout() {}
  });
  return { fields, requests, notices, receive: chrome.runtime.onMessage.listeners[0] };
}

test("google identifier page fills the username without a password field", () => {
  const harness = openContent({
    href: "https://accounts.google.com/v3/signin/identifier?flowName=GlifWebSignIn",
    inputs: [["email", { name: "identifier", id: "identifierId", autocomplete: "username" }]]
  });
  let result;
  assert.equal(harness.receive({ type: "fill-request" }, {}, (response) => { result = response; }), true);
  const secret = { type: "fill", username: "ada@gmail.com", password: "secret" };
  harness.requests[0].callback(secret);
  assert.equal(harness.fields[0].value, "ada@gmail.com");
  assert.equal(result.type, "filled");
  assert.equal(secret.password, "");
  assert.match(harness.notices.at(-1), /已填入/);
});

test("an email field outside a login page does not request credentials", () => {
  const harness = openContent({
    href: "https://shop.example/contact",
    inputs: [["email", { name: "email", id: "email" }]]
  });
  let result;
  harness.receive({ type: "fill-request" }, {}, (response) => { result = response; });
  assert.equal(harness.requests.length, 0);
  assert.equal(result.type, "error");
  assert.equal(harness.fields[0].value, "");
});

test("a username field on a page that already shows a password waits for the password field", () => {
  const harness = openContent({
    href: "https://real.example/login",
    inputs: [
      ["text", { name: "username", autocomplete: "username" }],
      ["password", { name: "password" }]
    ]
  });
  let result;
  harness.receive({ type: "fill-request" }, {}, (response) => { result = response; });
  assert.equal(harness.requests.length, 0);
  assert.equal(result.type, "error");
});

test("a read-only password box does not request credentials", () => {
  const harness = content({ readOnly: true });
  let result;
  harness.receive({ type: "fill-request" }, {}, (response) => { result = response; });
  assert.equal(harness.requests.length, 0);
  assert.equal(result.type, "error");
});

function cachedContent({ loading = false } = {}) {
  const listeners = {};
  const requests = [];
  const notices = [];
  let now = 1_000_000;
  class Input {
    constructor(type) { this.type = type; this.isConnected = true; this.disabled = false; this.readOnly = false; this._value = ""; this.form = null; }
    get value() { return this._value; }
    set value(next) { this._value = next; }
    getAttribute(name) { return name === "type" ? this.type : null; }
    focus() {}
    dispatchEvent() {}
  }
  const password = new Input("password");
  const document = {
    title: "Login", activeElement: null, readyState: loading ? "loading" : "complete",
    addEventListener(name, callback) { listeners[name] = callback; },
    querySelector: (selector) => (selector.includes('input[type="password"]') ? password : null),
    querySelectorAll: () => [password],
    createElement() { return { setAttribute() {}, style: {}, remove() {} }; },
    documentElement: { appendChild(value) { notices.push(value.textContent); } }
  };
  const chrome = { runtime: {
    onMessage: event(),
    sendMessage(message, callback) {
      if (message.type === "discover-candidates") requests.push({ message, callback });
      else callback({ type: "ready" });
    }
  } };
  const FakeDate = class extends Date { static now() { return now; } };
  vm.runInNewContext(contentSource, {
    HTMLInputElement: Input, document, location: { href: "https://real.example/login" }, chrome, URL, Date: FakeDate,
    Event: class { constructor(type) { this.type = type; } },
    setTimeout: () => 1, clearTimeout() {}
  });
  return { password, requests, notices, receive: chrome.runtime.onMessage.listeners[0],
    finishLoading: () => listeners.DOMContentLoaded(),
    setFocusedPassword: () => { document.activeElement = password; },
    focus: () => listeners.focusin({ target: password, isTrusted: true }),
    advance: (ms) => { now += ms; } };
}

test("document-start activation picks up a password box that already has focus at DOMContentLoaded", () => {
  const harness = cachedContent({ loading: true });
  assert.equal(harness.requests.length, 0);
  harness.setFocusedPassword();
  harness.finishLoading();
  assert.equal(harness.requests.length, 1);
  assert.equal(harness.requests[0].message.type, "discover-candidates");
});

test("focus rechecks an earlier no-match and can open the chooser without refreshing", () => {
  const harness = cachedContent();
  assert.equal(harness.requests.length, 1);
  assert.equal(harness.requests[0].message.type, "discover-candidates");
  harness.requests[0].callback({ type: "noMatch" });

  harness.focus();
  assert.equal(harness.requests.length, 2);

  let result;
  assert.equal(harness.receive({ type: "fill-request" }, {}, (value) => { result = value; }), true);
  assert.equal(harness.requests.length, 2);
  harness.requests[1].callback({ type: "candidates", candidates: [{ id: "e", accountId: "a" }] });
  assert.equal(result.type, "candidates");

  harness.advance(3000);
  harness.focus();
  assert.equal(harness.requests.length, 3);
});

test("focus while the prefetch is still pending joins it instead of sending another request", () => {
  const harness = cachedContent();
  harness.focus();
  let result;
  harness.receive({ type: "fill-request" }, {}, (value) => { result = value; });
  assert.equal(harness.requests.length, 1);
  harness.requests[0].callback({ type: "locked" });
  assert.equal(result.type, "locked");
  assert.match(harness.notices.at(-1), /先解锁/);
  harness.receive({ type: "fill-request" }, {}, () => {});
  assert.equal(harness.requests.length, 2);
});

test("OTP chooser filters candidates, rejects stale pages and fills six separate digits", () => {
  for (const stale of [false, true]) {
    const h = content();
    h.requests[0]?.callback({ type: "ready" });
    const fields = Array.from({ length: 6 }, () => new h.context.HTMLInputElement("tel"));
    const scope = { textContent: "验证器应用", querySelectorAll: () => fields, querySelector: () => null };
    for (const field of fields) Object.assign(field, { parentElement: scope, maxLength: 1, name: "otp" });
    h.context.document.querySelectorAll = () => fields;
    let opened;
    h.runtime.sendMessage = (message, callback) => {
      if (message.type === "discover-candidates") return callback({ type: "candidates", candidates: [
        { id: "e", accountId: "a", hasTotp: true }, { id: "e", accountId: "b" }
      ] });
      if (message.type === "chooser-open") opened = message;
      callback({ type: "ready" });
    };
    h.context.scanOtp();
    assert.equal(opened.mode, "otp");
    assert.equal(opened.candidates.length, 1);
    if (stale) h.location.href += "/changed";
    const reply = h.context.receiveFill({ probe: opened.probe, code: "012345" });
    assert.equal(reply.type, stale ? "error" : "filled");
    assert.equal(fields.map(field => field.value).join(""), stale ? "" : "012345");
  }
});

test("RAM virtual MFA securityCode prompts for eligible accounts without automatic fill", () => {
  const h = content();
  h.requests[0]?.callback({ type: "ready" });
  const input = h.username;
  Object.assign(input, { id: "securityCode", placeholder: "请输入 6 位数字安全码", maxLength: -1,
    parentElement: { textContent: "", parentElement: { textContent: "验证虚拟 MFA 设备 请输入您的虚拟 MFA 动态安全码" } }
  });
  h.context.document.querySelectorAll = () => [input];
  let opened;
  h.runtime.sendMessage = (message, callback) => {
    if (message.type === "discover-candidates") return callback({ type: "candidates", candidates: [
      { id: "e", accountId: "a", hasTotp: true }, { id: "e", accountId: "b" }
    ] });
    if (message.type === "chooser-open") opened = message;
    callback({ type: "ready" });
  };
  h.context.scanOtp();
  assert.equal(opened.mode, "otp");
  assert.equal(opened.candidates.length, 1);
  assert.equal(input.value, "");
  assert.equal(h.context.receiveFill({ probe: opened.probe, code: "012345" }).type, "filled");
  assert.equal(input.value, "012345");
});

test("security code needs MFA context or the precise RAM field, never card or SMS fields", () => {
  const h = content();
  const input = h.username;
  Object.assign(input, { id: "securityCode", placeholder: "请输入 6 位数字安全码", maxLength: 6 });
  assert.equal(h.context.otpFields(input).length, 0);
  h.location.hostname = "signin.aliyun.com";
  assert.equal(h.context.otpFields(input).length, 1);
  input.parentElement = { textContent: "", parentElement: { textContent: "短信安全码" } };
  assert.equal(h.context.otpFields(input).length, 0);
  input.parentElement = null;
  input.getAttribute = name => name === "autocomplete" ? "cc-csc" : null;
  assert.equal(h.context.otpFields(input).length, 0);
  input.getAttribute = () => null;
  h.location.hostname = "example.com";
  for (const textContent of ["信用卡安全码 MFA", "短信安全码 MFA", "邮箱验证码 MFA", "CVV MFA"]) {
    input.parentElement = { textContent };
    assert.equal(h.context.otpFields(input).length, 0);
  }
  input.parentElement = { textContent: "虚拟 MFA 设备" };
  input.maxLength = 3;
  assert.equal(h.context.otpFields(input).length, 0);
});

test("OTP recognition excludes SMS, email, captcha and unrelated numeric inputs", () => {
  const h = content();
  const field = h.username;
  field.maxLength = 6;
  assert.equal(h.context.otpFields(field).length, 0);
  field.getAttribute = key => key === "autocomplete" ? "one-time-code" : null;
  for (const label of ["短信验证码", "email code", "captcha"]) {
    field.placeholder = label;
    assert.equal(h.context.otpFields(field).length, 0);
  }
  field.placeholder = "Authenticator code";
  assert.equal(h.context.fillOtp([field], field, "012345"), true);
  assert.equal(field.value, "012345");
  assert.equal(h.context.fillOtp([field], field, "333333"), false);
});

test("recent login only affects same-origin ordering and OTP still checks desktop lock state", () => {
  const h = background();
  const sender = { tab: { id: 2 }, frameId: 0, documentId: "doc", url: "https://example.com/login" };
  function open(mode, url, probe) {
    let nonce;
    h.receive({ type: "chooser-open", mode, probe, candidates: [{ id: "e", accountId: "a" }] },
      { ...sender, url }, reply => { nonce = reply.nonce; });
    const port = h.connect({ ...sender, url: "chrome-extension://kp/chooser.html" });
    port.onMessage.listeners[0]({ type: "hello", nonce });
    return port;
  }
  const login = open("password", sender.url, "login");
  login.onMessage.listeners[0]({ type: "fill", entryId: "e", accountId: "a", shortKey: "dummy" });
  h.port.onMessage.listeners[0]({ type: "fill", password: "dummy",
    requestId: h.nativeMessages.at(-1).requestId });
  assert.equal(open("otp", "https://other.example", "other").posted[0].candidates[0].recentLogin, undefined);
  const otp = open("otp", "https://example.com/mfa", "otp");
  assert.equal(otp.posted[0].candidates[0].recentLogin, true);
  assert.ok(!JSON.stringify(h.store).includes("dummy"));
  otp.onMessage.listeners[0]({ type: "fill", entryId: "e", accountId: "a" });
  assert.equal(h.nativeMessages.at(-1).type, "fill-otp");
  assert.equal(h.nativeMessages.at(-1).shortKey, "");
  h.port.onMessage.listeners[0]({ type: "locked", requestId: h.nativeMessages.at(-1).requestId });
  assert.equal(otp.posted.at(-1).type, "locked");
  otp.onMessage.listeners[0]({ type: "fill", entryId: "e", accountId: "a", shortKey: "test-key" });
  assert.equal(h.nativeMessages.at(-1).shortKey, "test-key");
  h.port.onMessage.listeners[0]({ type: "otp", code: "123456", requestId: h.nativeMessages.at(-1).requestId });
  assert.equal(h.sent.at(-1).message.type, "chooser-fill");
});

test("popup converts the selected browser favicon only after explicit confirmation", async () => {
  const elements = new Map(), sent = [];
  function byId(id) {
    if (!elements.has(id)) elements.set(id, {
      textContent: "", classList: { toggle() {} }, focus() {}, addEventListener() {}, append() {}, replaceChildren() {}
    });
    return elements.get(id);
  }
  let draws = 0;
  const canvas = { getContext: () => ({ drawImage() { draws++; } }),
    toDataURL: () => "data:image/png;base64,iVBORw0KGgoABC" };
  const sandbox = vm.createContext({
    document: { getElementById: byId, querySelectorAll: () => [], createElement: () => canvas },
    URL, chrome: { runtime: { async sendMessage(message) {
      if (message.type === "popup-list") return { type: "noMatch", url: "https://example.test/" };
      if (message.type === "popup-icon") { sent.push(message); return { type: "saved" }; }
      return { type: "ready" };
    } } }
  });
  await vm.runInContext(readFileSync(join(__dirname, "..", "popup.js"), "utf8"), sandbox);
  vm.runInContext('selected={id:"selected",accountId:"a"}; selectedIcon={naturalWidth:32}', sandbox);
  await byId("importIcon").onclick();
  assert.equal(draws, 0);
  assert.equal(sent.length, 0);
  await byId("importIcon").onclick();
  assert.equal(draws, 1);
  assert.equal(sent[0].entryId, "selected");
  assert.equal(sent[0].iconPng, "iVBORw0KGgoABC");
  assert.equal(sent[0].password, undefined);
});

test("popup saves directly when unlocked and preserves the form if the desktop locks mid-edit", async () => {
  const elements = new Map();
  function byId(id) {
    if (!elements.has(id)) elements.set(id, {
      value: "", classList: { toggle() {} }, focus() {}, reset() {}, addEventListener() {},
      append() {}, replaceChildren() {}
    });
    return elements.get(id);
  }
  const saves = [];
  let locked = false;
  const sandbox = {
    document: { getElementById: byId, querySelectorAll: () => [] },
    URL, Option: class {},
    chrome: { runtime: { async sendMessage(message) {
      if (message.type === "popup-spaces") return { type: "spaces", spaces: [] };
      if (message.type === "popup-list") return { type: "noMatch", url: "https://example.test/" };
      if (message.type === "popup-save") {
        saves.push(message);
        if (locked && !message.shortKey) return { type: "locked" };
        return { type: "saved" };
      }
      return { type: "ready" };
    } } }
  };
  await vm.runInNewContext(readFileSync(join(__dirname, "..", "popup.js"), "utf8"), sandbox);
  const submit = () => byId("controls").onsubmit({ preventDefault() {} });
  for (locked of [false, true]) {
    byId("create").onclick();
    assert.equal(byId("keyField").hidden, true);
    byId("username").value = "user";
    byId("password").value = "example";
    await submit();
    assert.equal(saves.at(-1).shortKey, undefined);
    if (locked) {
      assert.equal(byId("keyField").hidden, false);
      assert.equal(byId("password").value, "example");
      byId("key").value = "test-key";
      await submit();
      assert.equal(saves.at(-1).shortKey, "test-key");
      assert.equal(byId("key").value, "");
    }
    assert.equal(byId("controls").hidden, true);
  }
});

test("copy is popup-only, checks the current page, and returns no credentials", () => {
  const h = background();
  const url = "https://example.com/login";
  h.chrome.tabs.query = (_, callback) => callback([{ id: 2, url }]);
  const popup = { url: "chrome-extension://kp/popup.html" };
  const msg = { type: "popup-copy", field: "password", url, entryId: "entry", accountId: "account" };
  assert.equal(h.receive(msg, { tab: { id: 2 }, url }, () => {}), false);
  for (const invalid of [{ ...msg, url: url + "old" }, { ...msg, field: "secret" }]) {
    let response;
    h.receive(invalid, popup, result => { response = result; });
    assert.equal(response.type, "error");
  }
  assert.equal(h.nativeMessages.length, 0);
  for (const field of ["username", "password", "otp"]) {
    let result;
    h.receive({ ...msg, field }, popup, value => { result = value; });
    const native = h.nativeMessages.at(-1);
    assert.equal(native.type, "copy-" + field);
    assert.equal(native.url, url);
    assert.equal(native.accountId, msg.accountId);
    h.port.onMessage.listeners[0]({ type: "copied", requestId: native.requestId, password: "dummy", code: "012345" });
    assert.deepEqual({ ...result }, { type: "copied" });
  }
  let locked;
  h.receive(msg, popup, value => { locked = value; });
  h.port.onMessage.listeners[0]({ type: "locked", requestId: h.nativeMessages.at(-1).requestId });
  assert.equal(locked.type, "locked");
});
