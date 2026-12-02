// End-to-end smoke test against a running API (SQLite or Postgres).
//
//   node scripts/smoke.mjs [baseUrl]
//
// Registers two throwaway users, opens two SignalR connections and checks the
// guarantees the design promises: per-conversation ordering, fan-out, catch-up
// by sinceSeq and idempotent retries.
import { HubConnectionBuilder, HttpTransportType } from "@microsoft/signalr";

const base = process.argv[2] ?? "http://127.0.0.1:5210";
const suffix = Date.now().toString(36).slice(-6);
const results = [];

function check(name, ok, extra = "") {
  results.push({ name, ok: Boolean(ok), extra });
}

async function call(path, { method = "GET", cookie, body } = {}) {
  const response = await fetch(base + path, {
    method,
    headers: {
      "Content-Type": "application/json",
      ...(cookie ? { Cookie: cookie } : {}),
    },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  const text = await response.text();
  return {
    status: response.status,
    json: text ? JSON.parse(text) : null,
    cookies: response.headers.getSetCookie?.() ?? [],
  };
}

async function register(handle) {
  const response = await call("/api/auth/register", {
    method: "POST",
    body: { handle, displayName: handle, password: "password123" },
  });
  if (response.status !== 200) {
    throw new Error(`register ${handle}: ${response.status} ${JSON.stringify(response.json)}`);
  }
  const cookie = (response.cookies[0] ?? "").split(";")[0];
  if (!cookie) throw new Error(`register ${handle}: no session cookie`);
  return { user: response.json, cookie };
}

function hub(cookie) {
  return new HubConnectionBuilder()
    .withUrl(`${base}/hubs/chat`, {
      headers: { Cookie: cookie },
      transport: HttpTransportType.LongPolling,
    })
    .build();
}

const alice = await register(`alice_${suffix}`);
const bob = await register(`bob_${suffix}`);

const conversation = await call("/api/conversations/direct", {
  method: "POST",
  cookie: alice.cookie,
  body: { otherUserId: bob.user.id },
});
check("create direct conversation", conversation.status === 200);

const conversationId = conversation.json.id;
const aliceHub = hub(alice.cookie);
const bobHub = hub(bob.cookie);
const received = [];
bobHub.on("message", (message) => received.push(message));

await aliceHub.start();
await bobHub.start();

const first = await aliceHub.invoke("SendMessage", conversationId, "c1", "hello");
const second = await aliceHub.invoke("SendMessage", conversationId, "c2", "second");
const third = await aliceHub.invoke("SendMessage", conversationId, "c3", "third");
check(
  "sequence starts at 1 and increments",
  first.seq === 1 && second.seq === 2 && third.seq === 3,
  JSON.stringify([first.seq, second.seq, third.seq]),
);

await new Promise((resolve) => setTimeout(resolve, 600));
check("bob receives every push", received.length === 3, `received ${received.length}`);

const duplicate = await aliceHub.invoke("SendMessage", conversationId, "c1", "hello");
check("retry of clientMsgId is idempotent", duplicate.id === first.id);

const catchUp = await call(`/api/conversations/${conversationId}/messages?sinceSeq=2&limit=50`, {
  cookie: bob.cookie,
});
check(
  "catch-up returns only newer messages",
  catchUp.json.length === 1 && catchUp.json[0].seq === 3,
  JSON.stringify(catchUp.json.map((message) => message.seq)),
);

const list = await call("/api/conversations", { cookie: bob.cookie });
const summary = list.json.find((item) => item.id === conversationId);
check("conversation reports lastSeq", summary?.lastSeq === 3, JSON.stringify(summary));

const stranger = await register(`carol_${suffix}`);
const forbidden = await call(`/api/conversations/${conversationId}/messages`, {
  cookie: stranger.cookie,
});
check("non-member gets 404", forbidden.status === 404, String(forbidden.status));

await aliceHub.stop();
await bobHub.stop();

for (const result of results) {
  console.log(`${result.ok ? "PASS" : "FAIL"}  ${result.name}${result.extra ? `  :: ${result.extra}` : ""}`);
}

const failed = results.filter((result) => !result.ok).length;
console.log(`\n${results.length - failed}/${results.length} passed against ${base}`);
process.exit(failed === 0 ? 0 : 1);
