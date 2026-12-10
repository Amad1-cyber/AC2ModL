// Register a Legions account from this page. The browser talks to the world through the same door AC2ModL uses (wss://www.mod-ac2.net/legions/b):
// it asks for the account as a new one and sets its PIN code. The PIN never leaves the browser: the world sends a salt, and only a check value
// made from the PIN and that salt goes back (the world keeps nothing else), the same proof AC2ModL makes. The sign-in itself, to play, is done by
// AC2ModL. The world accepts a few new accounts an hour from one connection, and a name that is taken is told at once.
(() => {
  "use strict";
  const CODE = "legions-open-world-2026"; // the world's join code: public, the same one AC2ModL carries
  const MAX_ITERATIONS = 1000000;
  const enc = new TextEncoder();
  const dec = new TextDecoder();

  // the bridge's messages are [2][kind][body] in binary frames
  const CHANNEL = 2, HELLO = 1, ACCOUNT = 2, CHALLENGE = 3, CLAIM = 5, RESULT = 6, PASSWORDS_REQUIRED = 1, SIGNED_IN = 0;

  const check = (name, pin) => {
    if (!/^[A-Za-z0-9._-]{3,32}$/.test(name)) return "The account name is 3 to 32 letters, digits, dots, dashes or underscores.";
    if (!/^[0-9]{6,12}$/.test(pin)) return "A PIN code is 6 to 12 digits (0 to 9).";
    return null;
  };

  // The check value the world keeps: SHA-256( HMAC-SHA256( PBKDF2-HMAC-SHA256(pin, salt, iterations), "Client Key" ) ).
  async function storedKey(pin, salt, iterations) {
    const subtle = globalThis.crypto && globalThis.crypto.subtle;
    if (!subtle) throw new Error("This browser cannot make the PIN check on this page. Use AC2ModL's REGISTER button instead.");
    const material = await subtle.importKey("raw", enc.encode(pin), "PBKDF2", false, ["deriveBits"]);
    const salted = await subtle.deriveBits({ name: "PBKDF2", hash: "SHA-256", salt, iterations }, material, 256);
    const hmacKey = await subtle.importKey("raw", salted, { name: "HMAC", hash: "SHA-256" }, false, ["sign"]);
    const clientKey = await subtle.sign("HMAC", hmacKey, enc.encode("Client Key"));
    return new Uint8Array(await subtle.digest("SHA-256", clientKey));
  }

  const frame = (kind, body) => {
    const message = new Uint8Array(2 + body.length);
    message[0] = CHANNEL;
    message[1] = kind;
    message.set(body, 2);
    return message;
  };
  const control = (message) => (message && message.length >= 2 && message[0] === CHANNEL ? { kind: message[1], body: message.subarray(2) } : null);
  const said = (body) => (body.length > 1 ? dec.decode(body.subarray(1, Math.min(body.length, 401))) : "The world refused the request.");
  const friendly = (text, name) =>
    text.includes("already has characters") ? `The account name "${name}" is already used on this world. Choose another name.` : text;

  // Opens the WebSocket (the join code rides in the subprotocol, as in AC2ModL) and hands back send / next / close.
  function connect(url, code, WebSocketImpl) {
    return new Promise((resolve, reject) => {
      const socket = new WebSocketImpl(url, ["bridge." + code]);
      socket.binaryType = "arraybuffer";
      const inbox = [];
      let waiter = null;
      let ended = false;
      let opened = false;
      const deliver = (message) => {
        if (waiter) { const w = waiter; waiter = null; w(message); } else inbox.push(message);
      };
      socket.addEventListener("message", (event) => { if (event.data instanceof ArrayBuffer) deliver(new Uint8Array(event.data)); });
      socket.addEventListener("close", () => { ended = true; if (!opened) reject(new Error("closed before it opened")); deliver(null); });
      socket.addEventListener("error", () => {});
      socket.addEventListener("open", () => {
        opened = true;
        resolve({
          send: (bytes) => socket.send(bytes),
          close: () => { try { socket.close(1000, "bye"); } catch (e) { /* already closed */ } },
          next: (ms = 20000) => new Promise((done) => {
            if (inbox.length) return done(inbox.shift());
            if (ended) return done(null);
            const timer = setTimeout(() => { if (waiter === answer) waiter = null; done(null); }, ms);
            const answer = (message) => { clearTimeout(timer); done(message); };
            waiter = answer;
          }),
        });
      });
    });
  }

  // Registers the account. Resolves to { ok, message } (and { taken: true } or { offline: true } when that was the reason); it never rejects.
  async function register(name, pin, options = {}) {
    const problem = check(name, pin);
    if (problem) return { ok: false, message: problem };
    const WebSocketImpl = options.WebSocket || globalThis.WebSocket;
    if (!WebSocketImpl) return { ok: false, message: "This browser cannot open the connection. Use AC2ModL's REGISTER button instead." };
    const url = options.url || ((location.protocol === "https:" ? "wss://" : "ws://") + location.host + "/legions/b");
    let link;
    try {
      link = await connect(url, options.code || CODE, WebSocketImpl);
    } catch (e) {
      return { ok: false, offline: true, message: "The Legions world is not open right now. Try again later (the status at the top of this page shows when it is)." };
    }
    try {
      const hello = control(await link.next(10000));
      if (!hello || hello.kind !== HELLO || hello.body.length === 0) return { ok: false, message: "The world did not greet this page." };
      if ((hello.body[0] & PASSWORDS_REQUIRED) === 0) return { ok: false, message: "This world does not ask for accounts, so there is nothing to register." };
      link.send(frame(ACCOUNT, enc.encode(name)));
      const challenge = control(await link.next());
      if (!challenge) return { ok: false, message: "The world did not answer. Try again." };
      if (challenge.kind === RESULT) return { ok: false, message: friendly(said(challenge.body), name) };
      if (challenge.kind !== CHALLENGE || challenge.body.length !== 37) return { ok: false, message: "The world did not answer the registration." };
      const body = challenge.body;
      if (body[0] === 1) return { ok: false, taken: true, message: `The account name "${name}" is already taken. Choose another name.` };
      const iterations = new DataView(body.buffer, body.byteOffset + 1, 4).getInt32(0, true);
      if (iterations < 10000 || iterations > MAX_ITERATIONS) return { ok: false, message: "The world asked for an unusable PIN check." };
      const salt = body.slice(5, 21);
      link.send(frame(CLAIM, await storedKey(pin, salt, iterations)));
      const result = control(await link.next());
      if (!result || result.kind !== RESULT) return { ok: false, message: "The world did not answer the registration. The account may not have been created." };
      if (result.body[0] !== SIGNED_IN) return { ok: false, message: friendly(said(result.body), name) };
      return { ok: true, message: `Account ${name} is registered. Sign in with it in AC2ModL, using your PIN code.` };
    } catch (e) {
      return { ok: false, message: e && e.message ? e.message : "The registration did not finish." };
    } finally {
      link.close();
    }
  }

  const root = typeof window !== "undefined" ? window : globalThis;
  root.LegionsRegister = { register, check, storedKey };

  // The page's form (nothing happens on a page without it, or outside a browser).
  if (typeof document === "undefined") return;
  const form = document.getElementById("register-form");
  if (!form) return;
  const note = document.getElementById("reg-note");
  const go = document.getElementById("reg-go");
  const nameBox = document.getElementById("reg-name");
  const pinBox = document.getElementById("reg-pin");
  const againBox = document.getElementById("reg-pin2");
  const show = (state, text) => { note.dataset.state = state; note.textContent = text; };
  for (const box of [pinBox, againBox]) {
    box.addEventListener("input", () => { box.value = box.value.replace(/[^0-9]/g, "").slice(0, 12); });
  }
  form.addEventListener("submit", async (event) => {
    event.preventDefault();
    const name = nameBox.value.trim();
    const pin = pinBox.value;
    if (pin !== againBox.value) { show("bad", "The two PIN codes are not the same."); return; }
    go.disabled = true;
    show("busy", "Registering…");
    const result = await register(name, pin);
    go.disabled = false;
    show(result.ok ? "ok" : "bad", result.message);
    if (result.ok) { pinBox.value = ""; againBox.value = ""; }
  });
})();
