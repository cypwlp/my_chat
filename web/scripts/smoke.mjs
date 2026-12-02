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

// Set SMOKE_TRANSPORT=websockets to exercise the real upgrade path (through a
// reverse proxy, for example). Long polling is the default because it needs no
// extra Node dependencies.
const transport =
  process.env.SMOKE_TRANSPORT === "websockets"
    ? HttpTransportType.WebSockets
    : HttpTransportType.LongPolling;

function hub(cookie) {
  return new HubConnectionBuilder()
    .withUrl(`${base}/hubs/chat`, {
      headers: { Cookie: cookie },
      transport,
    })
    .build();
}

const alice = await register(`alice_${suffix}`);
const bob = await register(`bob_${suffix}`);
const stranger = await register(`carol_${suffix}`);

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

// --- groups -----------------------------------------------------------------
const group = await call("/api/conversations/group", {
  method: "POST",
  cookie: alice.cookie,
  body: { title: "Team", memberIds: [bob.user.id] },
});
check("create group", group.status === 200 && group.json.kind === "group", JSON.stringify(group.json));

const members = await call(`/api/conversations/${group.json.id}/members`, { cookie: bob.cookie });
check("group members visible to members", members.json?.length === 2, JSON.stringify(members.json));

const outsiderAdd = await call(`/api/conversations/${group.json.id}/members`, {
  method: "POST",
  cookie: bob.cookie,
  body: { userId: stranger.user.id },
});
check("plain members cannot add people", outsiderAdd.status === 400, String(outsiderAdd.status));

// --- attachments -------------------------------------------------------------
const png = new Uint8Array([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 1, 2, 3]);
const form = new FormData();
form.append("file", new Blob([png], { type: "image/png" }), "pixel.png");
const upload = await fetch(`${base}/api/attachments`, {
  method: "POST",
  headers: { Cookie: alice.cookie },
  body: form,
});
const attachment = await upload.json();
check(
  "upload sniffs the mime type",
  upload.status === 200 && attachment.mime === "image/png",
  JSON.stringify(attachment),
);

const withAttachment = await aliceHub.invoke(
  "SendAttachment",
  conversationId,
  "att-1",
  attachment.id,
  null,
);
check("attachment message kind", withAttachment.kind === "image" && withAttachment.attachmentId === attachment.id);

const download = await fetch(`${base}/api/attachments/${attachment.id}`, {
  headers: { Cookie: bob.cookie },
});
check(
  "members can download the file",
  download.status === 200 && (download.headers.get("content-type") ?? "").startsWith("image/png"),
  String(download.status),
);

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
