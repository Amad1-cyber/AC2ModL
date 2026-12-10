import { DurableObject } from "cloudflare:workers";

/**
 * The Legions lobby (AC2ModL): chat rooms, whispers and a friends list for the people playing the Legions world, one Durable Object for the
 * whole world at wss://www.mod-ac2.net/legions/lobby. The AC2ModL launcher signs in with the account name and a PBKDF2 proof of the password
 * (the password itself never leaves the player's PC); the proof is kept hashed again, with a salt, so the next sign-in can be recognised.
 *
 * Frames are JSON text with a "t" field.
 *   client -> service   hello {name, proof} | say {text} | whisper {to, text} | join {room} | friend {op: "add"|"remove", name}
 *   service -> client   welcome {name, rooms, friends, online, inbox} | joined {room, history} | say {room, from, text, at} |
 *                       whisper {from, to, text, at} | online {users} | friends {list} | notice {text} | error {text}
 * The literal text "ping" is answered with "pong" without waking the object (keeps the connection alive). Connections hibernate between
 * messages, so a quiet lobby costs nothing. Only names, hashes, friend names, undelivered whispers and the last 50 lines of each room are kept.
 */
const ROOMS = ["lobby", "trade", "help"] as const;
type Room = (typeof ROOMS)[number];
const NAME = /^[A-Za-z0-9._-]{3,32}$/;
const PROOF = /^[0-9a-f]{64}$/;
const MAX_TEXT = 400;
const MAX_FRIENDS = 100;
const MAX_INBOX = 50;
const MAX_ACCOUNTS = 20000;
const HISTORY = 50;

interface Session {
	name: string;
	room: Room;
	authed: boolean;
}

export class LegionsLobby extends DurableObject<unknown> {
	/** Sign-in failures per name (this run only): five wrong passwords lock the name for a minute. */
	private failures = new Map<string, { count: number; until: number }>();
	/** Recent messages per connection (this run only), for the slow-down rule. */
	private recent = new WeakMap<WebSocket, number[]>();

	constructor(ctx: DurableObjectState, env: unknown) {
		super(ctx, env);
		const sql = ctx.storage.sql;
		sql.exec("CREATE TABLE IF NOT EXISTS accounts (lc TEXT PRIMARY KEY, name TEXT NOT NULL, salt TEXT NOT NULL, hash TEXT NOT NULL, created INTEGER NOT NULL)");
		sql.exec("CREATE TABLE IF NOT EXISTS friends (owner TEXT NOT NULL, lc TEXT NOT NULL, PRIMARY KEY (owner, lc))");
		sql.exec("CREATE TABLE IF NOT EXISTS inbox (id INTEGER PRIMARY KEY AUTOINCREMENT, owner TEXT NOT NULL, sender TEXT NOT NULL, body TEXT NOT NULL, at INTEGER NOT NULL)");
		sql.exec("CREATE TABLE IF NOT EXISTS history (id INTEGER PRIMARY KEY AUTOINCREMENT, room TEXT NOT NULL, sender TEXT NOT NULL, body TEXT NOT NULL, at INTEGER NOT NULL)");
		ctx.setWebSocketAutoResponse(new WebSocketRequestResponsePair("ping", "pong"));
	}

	async fetch(request: Request): Promise<Response> {
		const url = new URL(request.url);
		if (url.pathname.endsWith("/status")) {
			return Response.json({ world: "Legions", online: this.online().length }, { headers: { "Cache-Control": "no-store" } });
		}
		if ((request.headers.get("Upgrade") ?? "").toLowerCase() !== "websocket") {
			return new Response("This address is for the AC2ModL launcher.\n", { status: 426, headers: { "Content-Type": "text/plain; charset=utf-8" } });
		}
		const pair = new WebSocketPair();
		const [client, server] = Object.values(pair);
		this.ctx.acceptWebSocket(server);
		server.serializeAttachment({ name: "", room: "lobby", authed: false } satisfies Session);
		return new Response(null, { status: 101, webSocket: client });
	}

	// ---------------------------------------------------------------- connections

	async webSocketMessage(ws: WebSocket, message: string | ArrayBuffer): Promise<void> {
		if (typeof message !== "string" || message.length > 4096) return;
		let frame: Record<string, unknown>;
		try {
			frame = JSON.parse(message) as Record<string, unknown>;
		} catch {
			return;
		}
		const session = ws.deserializeAttachment() as Session | null;
		if (!session) return;
		const type = typeof frame.t === "string" ? frame.t : "";

		if (!session.authed) {
			if (type !== "hello") return this.fail(ws, "Sign in first.", 4002);
			return this.hello(ws, frame);
		}
		if (this.tooFast(ws)) return this.send(ws, { t: "notice", text: "You are sending too fast. Wait a moment." });

		switch (type) {
			case "say":
				return this.say(ws, session, frame);
			case "whisper":
				return this.whisper(ws, session, frame);
			case "join":
				return this.join(ws, session, frame);
			case "friend":
				return this.friend(ws, session, frame);
		}
	}

	async webSocketClose(ws: WebSocket, code: number): Promise<void> {
		try {
			ws.close(code === 1005 || code === 1006 ? 1000 : code);
		} catch {
			// already closed
		}
		this.broadcastOnline();
	}

	async webSocketError(ws: WebSocket): Promise<void> {
		try {
			ws.close(1011);
		} catch {
			// already closed
		}
		this.broadcastOnline();
	}

	// ---------------------------------------------------------------- sign-in

	private async hello(ws: WebSocket, frame: Record<string, unknown>): Promise<void> {
		const name = typeof frame.name === "string" ? frame.name : "";
		const proof = typeof frame.proof === "string" ? frame.proof.toLowerCase() : "";
		if (!NAME.test(name) || !PROOF.test(proof)) return this.fail(ws, "The account name or password proof is not valid.", 4003);
		const lc = name.toLowerCase();
		const sql = this.ctx.storage.sql;

		const lock = this.failures.get(lc);
		if (lock && lock.count >= 5 && lock.until > Date.now()) return this.fail(ws, "Too many wrong passwords for that name. Try again in a minute.", 4004);

		const row = sql.exec<{ name: string; salt: string; hash: string }>("SELECT name, salt, hash FROM accounts WHERE lc = ?", lc).toArray()[0];
		let canonical = name;
		if (row) {
			if (!equal(await sha256(row.salt + proof), row.hash)) {
				const failed = { count: (lock?.count ?? 0) + 1, until: Date.now() + 60_000 };
				this.failures.set(lc, failed);
				return this.fail(ws, "That name is already used in the lobby with a different password.", 4001);
			}
			canonical = row.name;
			this.failures.delete(lc);
		} else {
			const count = sql.exec<{ n: number }>("SELECT COUNT(*) AS n FROM accounts").one().n;
			if (count >= MAX_ACCOUNTS) return this.fail(ws, "The lobby is full of accounts right now.", 4005);
			const salt = randomHex(16);
			sql.exec("INSERT INTO accounts (lc, name, salt, hash, created) VALUES (?, ?, ?, ?, ?)", lc, name, salt, await sha256(salt + proof), Date.now());
		}

		// One connection per account: signing in again replaces the older one.
		for (const other of this.ctx.getWebSockets()) {
			if (other === ws) continue;
			const s = other.deserializeAttachment() as Session | null;
			if (s?.authed && s.name.toLowerCase() === lc) {
				this.send(other, { t: "notice", text: "You signed in somewhere else, so this connection was closed." });
				try {
					other.close(4000, "Signed in somewhere else.");
				} catch {
					// already closed
				}
			}
		}

		const session: Session = { name: canonical, room: "lobby", authed: true };
		ws.serializeAttachment(session);

		const inbox = sql.exec<{ sender: string; body: string; at: number }>("SELECT sender, body, at FROM inbox WHERE owner = ? ORDER BY id", lc).toArray();
		sql.exec("DELETE FROM inbox WHERE owner = ?", lc);
		this.send(ws, {
			t: "welcome",
			name: canonical,
			rooms: ROOMS,
			friends: this.friendNames(lc),
			online: this.online(),
			inbox: inbox.map((m) => ({ from: m.sender, to: canonical, text: m.body, at: m.at })),
		});
		this.send(ws, { t: "joined", room: "lobby", history: this.history("lobby") });
		this.broadcastOnline();
	}

	// ---------------------------------------------------------------- chat

	private say(ws: WebSocket, session: Session, frame: Record<string, unknown>): void {
		const text = clean(frame.text);
		if (!text) return;
		const room = session.room;
		const at = Date.now();
		const sql = this.ctx.storage.sql;
		sql.exec("INSERT INTO history (room, sender, body, at) VALUES (?, ?, ?, ?)", room, session.name, text, at);
		sql.exec("DELETE FROM history WHERE room = ? AND id NOT IN (SELECT id FROM history WHERE room = ? ORDER BY id DESC LIMIT ?)", room, room, HISTORY);
		this.toRoom(room, { t: "say", room, from: session.name, text, at });
	}

	private whisper(ws: WebSocket, session: Session, frame: Record<string, unknown>): void {
		const to = typeof frame.to === "string" ? frame.to : "";
		const text = clean(frame.text);
		if (!text || !NAME.test(to)) return this.send(ws, { t: "notice", text: "Whisper like this:  /w name message" });
		const lc = to.toLowerCase();
		if (lc === session.name.toLowerCase()) return this.send(ws, { t: "notice", text: "You cannot whisper to yourself." });
		const sql = this.ctx.storage.sql;
		const account = sql.exec<{ name: string }>("SELECT name FROM accounts WHERE lc = ?", lc).toArray()[0];
		if (!account) return this.send(ws, { t: "notice", text: `Nobody called ${to} has used the lobby.` });

		const at = Date.now();
		const message = { t: "whisper", from: session.name, to: account.name, text, at };
		let delivered = false;
		for (const other of this.ctx.getWebSockets()) {
			const s = other.deserializeAttachment() as Session | null;
			if (s?.authed && s.name.toLowerCase() === lc && other.readyState === WebSocket.READY_STATE_OPEN) {
				this.send(other, message);
				delivered = true;
			}
		}
		this.send(ws, message); // the sender sees it too
		if (!delivered) {
			const held = sql.exec<{ n: number }>("SELECT COUNT(*) AS n FROM inbox WHERE owner = ?", lc).one().n;
			if (held >= MAX_INBOX) return this.send(ws, { t: "notice", text: `${account.name} is offline and their inbox is full.` });
			sql.exec("INSERT INTO inbox (owner, sender, body, at) VALUES (?, ?, ?, ?)", lc, session.name, text, at);
			this.send(ws, { t: "notice", text: `${account.name} is offline. They will get it when they sign in.` });
		}
	}

	private join(ws: WebSocket, session: Session, frame: Record<string, unknown>): void {
		const room = typeof frame.room === "string" ? frame.room.toLowerCase() : "";
		if (!isRoom(room)) return this.send(ws, { t: "notice", text: "Rooms: " + ROOMS.map((r) => "#" + r).join(", ") });
		session.room = room;
		ws.serializeAttachment(session);
		this.send(ws, { t: "joined", room, history: this.history(room) });
	}

	private friend(ws: WebSocket, session: Session, frame: Record<string, unknown>): void {
		const name = typeof frame.name === "string" ? frame.name : "";
		const owner = session.name.toLowerCase();
		const sql = this.ctx.storage.sql;
		if (!NAME.test(name)) return this.send(ws, { t: "notice", text: "A friend's name is 3-32 letters, digits . - _" });
		const lc = name.toLowerCase();
		if (frame.op === "remove") {
			sql.exec("DELETE FROM friends WHERE owner = ? AND lc = ?", owner, lc);
		} else {
			if (lc === owner) return this.send(ws, { t: "notice", text: "You are always your own friend." });
			const account = sql.exec<{ name: string }>("SELECT name FROM accounts WHERE lc = ?", lc).toArray()[0];
			if (!account) return this.send(ws, { t: "notice", text: `Nobody called ${name} has used the lobby yet.` });
			const count = sql.exec<{ n: number }>("SELECT COUNT(*) AS n FROM friends WHERE owner = ?", owner).one().n;
			if (count >= MAX_FRIENDS) return this.send(ws, { t: "notice", text: `A friends list holds ${MAX_FRIENDS} names.` });
			sql.exec("INSERT OR IGNORE INTO friends (owner, lc) VALUES (?, ?)", owner, lc);
			this.send(ws, { t: "notice", text: `${account.name} is on your friends list.` });
		}
		this.send(ws, { t: "friends", list: this.friendNames(owner) });
	}

	// ---------------------------------------------------------------- helpers

	private friendNames(owner: string): string[] {
		return this.ctx.storage.sql
			.exec<{ name: string }>("SELECT a.name AS name FROM friends f JOIN accounts a ON a.lc = f.lc WHERE f.owner = ? ORDER BY a.lc", owner)
			.toArray()
			.map((r) => r.name);
	}

	private history(room: Room): { room: string; from: string; text: string; at: number }[] {
		return this.ctx.storage.sql
			.exec<{ sender: string; body: string; at: number }>("SELECT sender, body, at FROM history WHERE room = ? ORDER BY id DESC LIMIT ?", room, HISTORY)
			.toArray()
			.reverse()
			.map((r) => ({ room, from: r.sender, text: r.body, at: r.at }));
	}

	/** The names of everyone signed in right now. */
	private online(): string[] {
		const names: string[] = [];
		for (const ws of this.ctx.getWebSockets()) {
			const s = ws.deserializeAttachment() as Session | null;
			if (s?.authed && ws.readyState === WebSocket.READY_STATE_OPEN) names.push(s.name);
		}
		return names.sort((a, b) => a.toLowerCase().localeCompare(b.toLowerCase()));
	}

	private broadcastOnline(): void {
		const message = JSON.stringify({ t: "online", users: this.online() });
		for (const ws of this.ctx.getWebSockets()) {
			const s = ws.deserializeAttachment() as Session | null;
			if (s?.authed && ws.readyState === WebSocket.READY_STATE_OPEN) ws.send(message);
		}
	}

	private toRoom(room: Room, frame: unknown): void {
		const message = JSON.stringify(frame);
		for (const ws of this.ctx.getWebSockets()) {
			const s = ws.deserializeAttachment() as Session | null;
			if (s?.authed && s.room === room && ws.readyState === WebSocket.READY_STATE_OPEN) ws.send(message);
		}
	}

	private send(ws: WebSocket, frame: unknown): void {
		try {
			ws.send(JSON.stringify(frame));
		} catch {
			// the other end is gone
		}
	}

	private fail(ws: WebSocket, text: string, code: number): void {
		this.send(ws, { t: "error", text });
		try {
			ws.close(code, text.slice(0, 120));
		} catch {
			// already closed
		}
	}

	/** More than six messages in eight seconds from one connection is too fast. */
	private tooFast(ws: WebSocket): boolean {
		const now = Date.now();
		const times = (this.recent.get(ws) ?? []).filter((t) => now - t < 8000);
		times.push(now);
		this.recent.set(ws, times);
		return times.length > 6;
	}
}

function isRoom(value: string): value is Room {
	return (ROOMS as readonly string[]).includes(value);
}

/** A chat line: trimmed, control characters removed, at most 400 characters; empty when nothing is left. */
function clean(value: unknown): string {
	if (typeof value !== "string") return "";
	// eslint-disable-next-line no-control-regex
	return value.replace(/[\u0000-\u001f\u007f]/g, " ").trim().slice(0, MAX_TEXT);
}

async function sha256(text: string): Promise<string> {
	const digest = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(text));
	return [...new Uint8Array(digest)].map((b) => b.toString(16).padStart(2, "0")).join("");
}

function randomHex(bytes: number): string {
	return [...crypto.getRandomValues(new Uint8Array(bytes))].map((b) => b.toString(16).padStart(2, "0")).join("");
}

/** Compares two hex strings without stopping at the first difference. */
function equal(a: string, b: string): boolean {
	if (a.length !== b.length) return false;
	let diff = 0;
	for (let i = 0; i < a.length; i++) diff |= a.charCodeAt(i) ^ b.charCodeAt(i);
	return diff === 0;
}
