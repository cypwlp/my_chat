// Verifies that two API instances sharing Redis behave as one:
//   node scripts/multi-instance.mjs http://127.0.0.1:5213 http://127.0.0.1:5214
//
// Both instances must point at the same database (Postgres) and the same Redis.
import { HubConnectionBuilder, HttpTransportType } from "@microsoft/signalr";

const [instanceA, instanceB] = process.argv.slice(2);
if (!instanceA || !instanceB) {
  console.error("usage: node scripts/multi-instance.mjs <urlA> <urlB>");
  process.exit(2);
}

const suffix = Date.now().toString(36).slice(-6);
const results = [];
const check = (name, ok, extra = "") => results.push({ name, ok: Boolean(ok), extra });

async function call(base, path, { method = "GET", cookie, body } = {}) {
  const response = await fetch(base + path, {
    method,
    headers: { "Content-Type": "application/json", ...(cookie ? { Cookie: cookie } : {}) },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  const text = await response.text();
  return { status: response.status, json: text ? JSON.parse(text) : null, cookies: response.headers.getSetCookie?.() ?? [] };
}

async function register(base, handle) {
  const response = await call(base, "/api/auth/register", {
    method: "POST",
    body: { handle, displayName: handle, password: "password123" },
  });
  if (response.status !== 200) throw new Error(`register ${handle} on ${base}: ${response.status}`);
  return { user: response.json, cookie: (response.cookies[0] ?? "").split(";")[0] };
}

const hub = (base, cookie) =>
  new HubConnectionBuilder()
    .withUrl(`${base}/hubs/chat`, {
      headers: { Cookie: cookie },
      transport: HttpTransportType.LongPolling,
    })
    .build();

const alice = await register(instanceA, `alice_${suffix}`);
const bob = await register(instanceB, `bob_${suffix}`);

const conversation = await call(instanceA, "/api/conversations/direct", {
  method: "POST",
  cookie: alice.cookie,
  body: { otherUserId: bob.user.id },
});
check("conversation created on instance A", conversation.status === 200);

const aliceHub = hub(instanceA, alice.cookie);
const bobHub = hub(instanceB, bob.cookie);

const received = [];
const presence = [];
bobHub.on("message", (message) => received.push(message));
bobHub.on("presence", (event) => presence.push(event));

await bobHub.start();
await aliceHub.start();
await new Promise((resolve) => setTimeout(resolve, 500));

// Alice is connected to A; bob should learn about it through the backplane.
check(
  "presence crosses instances",
  presence.some((event) => event.userId === alice.user.id && event.online),
  JSON.stringify(presence),
);

const conversationId = conversation.json.id;
const first = await aliceHub.invoke("SendMessage", conversationId, "c1", "from A");
const second = await aliceHub.invoke("SendMessage", conversationId, "c2", "still A");
check("sequence allocated once across instances", first.seq === 1 && second.seq === 2, `${first.seq},${second.seq}`);

await new Promise((resolve) => setTimeout(resolve, 800));
check(
  "bob (on instance B) receives A's messages",
  received.length === 2 && received[0].seq === 1,
  JSON.stringify(received.map((message) => message.seq)),
);

// A reply from B must reach A through the same backplane.
const fromBob = await bobHub.invoke("SendMessage", conversationId, "b1", "from B");
check("B can send", fromBob.seq === 3, String(fromBob.seq));

const history = await call(instanceA, `/api/conversations/${conversationId}/messages`, {
  cookie: alice.cookie,
});
check(
  "both instances see the same history",
  history.json.length === 3 && history.json[2].seq === 3,
  JSON.stringify(history.json.map((message) => message.seq)),
);

await aliceHub.stop();
await bobHub.stop();

for (const result of results) {
  console.log(`${result.ok ? "PASS" : "FAIL"}  ${result.name}${result.extra ? `  :: ${result.extra}` : ""}`);
}

const failed = results.filter((result) => !result.ok).length;
console.log(`\n${results.length - failed}/${results.length} passed across two instances`);
process.exit(failed === 0 ? 0 : 1);
