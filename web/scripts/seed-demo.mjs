// Seeds a demo account and a group with a few messages, so the UI has something
// to show. Idempotent: existing accounts are logged into instead.
//
//   node scripts/seed-demo.mjs http://127.0.0.1:5210
import { HubConnectionBuilder, HttpTransportType } from "@microsoft/signalr";

const base = process.argv[2] ?? "http://127.0.0.1:5210";
const PASSWORD = "demo12345";

async function call(path, { method = "GET", cookie, body } = {}) {
  const response = await fetch(base + path, {
    method,
    headers: { "Content-Type": "application/json", ...(cookie ? { Cookie: cookie } : {}) },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  const text = await response.text();
  return {
    status: response.status,
    json: text ? JSON.parse(text) : null,
    cookies: response.headers.getSetCookie?.() ?? [],
  };
}

async function ensureUser(handle, displayName) {
  const register = await call("/api/auth/register", {
    method: "POST",
    body: { handle, displayName, password: PASSWORD },
  });
  if (register.status === 200) {
    return { user: register.json, cookie: (register.cookies[0] ?? "").split(";")[0] };
  }

  const login = await call("/api/auth/login", {
    method: "POST",
    body: { handle, password: PASSWORD },
  });
  if (login.status !== 200) {
    throw new Error(`${handle}: register ${register.status}, login ${login.status}`);
  }
  return { user: login.json, cookie: (login.cookies[0] ?? "").split(";")[0] };
}

const hub = (cookie) =>
  new HubConnectionBuilder()
    .withUrl(`${base}/hubs/chat`, {
      headers: { Cookie: cookie },
      transport: HttpTransportType.LongPolling,
    })
    .build();

const demo = await ensureUser("demo", "Demo user");
const bob = await ensureUser("bob", "Bob");
const carol = await ensureUser("carol", "Carol");

// Friends: demo → bob (accepted), demo → carol (accepted)
for (const [from, to] of [
  [demo, "bob"],
  [demo, "carol"],
]) {
  const request = await call("/api/friends/requests", {
    method: "POST",
    cookie: from.cookie,
    body: { handle: to },
  });
  if (request.status === 200 && request.json?.state === "pending") {
    await call(`/api/friends/requests/${request.json.id}/accept`, {
      method: "POST",
      cookie: to === "bob" ? bob.cookie : carol.cookie,
    });
  }
}

const conversations = await call("/api/conversations", { cookie: demo.cookie });
let group = conversations.json.find((item) => item.kind === "group" && item.title === "Design team");

if (!group) {
  const created = await call("/api/conversations/group", {
    method: "POST",
    cookie: demo.cookie,
    body: { title: "Design team", memberIds: [bob.user.id] },
  });
  if (created.status !== 200) {
    throw new Error(`create group: ${created.status} ${JSON.stringify(created.json)}`);
  }
  group = created.json;
}

const demoHub = hub(demo.cookie);
const bobHub = hub(bob.cookie);
await demoHub.start();
await bobHub.start();

const existing = await call(`/api/conversations/${group.id}/messages`, { cookie: demo.cookie });
if (existing.json.length === 0) {
  await demoHub.invoke("SendMessage", group.id, crypto.randomUUID(), "嗨！這是 my_chat 的示範群組。");
  await bobHub.invoke("SendMessage", group.id, crypto.randomUUID(), "收到，畫面比 SignalR 那版乾淨多了。");
  await demoHub.invoke("SendMessage", group.id, crypto.randomUUID(), "右邊可以貼圖、丟檔案，左邊換群組或開新對話。");
  await bobHub.invoke("SendMessage", group.id, crypto.randomUUID(), "試試看斷線重連：訊息會用 sinceSeq 補回來。");
}

// Direct conversations: one opener each, so the list shows previews instead of
// empty rows. Skipped when the conversation already has messages.
for (const [peer, greeting] of [
  [bob, "嗨 bob，明天一起看 my_disk 的 treemap？"],
  [carol, "carol 你好，群組裡那張圖是你做的嗎？"],
]) {
  const created = await call("/api/conversations/direct", {
    method: "POST",
    cookie: demo.cookie,
    body: { otherUserId: peer.user.id },
  });
  if (created.status === 200 && (created.json.lastSeq ?? 0) === 0) {
    await demoHub.invoke("SendMessage", created.json.id, crypto.randomUUID(), greeting);
  }
}

// Posts: one per demo account so the square is not all from the same person.
const square = await call("/api/posts/square?limit=20", { cookie: demo.cookie });
const authors = new Set(square.json.map((post) => post.authorHandle));
if (!authors.has("bob")) {
  await call("/api/posts", {
    method: "POST",
    cookie: bob.cookie,
    body: { body: "廣場測試：有人也在用 Rust 寫桌面工具嗎？", visibility: "public" },
  });
}
if (!authors.has("carol")) {
  await call("/api/posts", {
    method: "POST",
    cookie: carol.cookie,
    body: { body: "好友限定的動態只會出現在好友的 feed 裡。", visibility: "friends" },
  });
}
if (square.json.length === 0) {
  await call("/api/posts", {
    method: "POST",
    cookie: demo.cookie,
    body: { body: "第一個公開貼文：my_disk 掃完了 180k 個檔案。", visibility: "public" },
  });
  await call("/api/posts", {
    method: "POST",
    cookie: bob.cookie,
    body: { body: "廣場測試：有人也在用 Rust 寫桌面工具嗎？", visibility: "public" },
  });
  await call("/api/posts", {
    method: "POST",
    cookie: carol.cookie,
    body: { body: "Carol 的公開貼文，只有好友才看得到我的動態。", visibility: "public" },
  });
  await call("/api/posts", {
    method: "POST",
    cookie: bob.cookie,
    body: { body: "好友限定：今晚要一起把 CI 修綠。", visibility: "friends" },
  });
}

await demoHub.stop();
await bobHub.stop();

console.log(`seeded: group "${group.title}" (${group.id}) + friends + posts`);
console.log(`sign in with  demo / ${PASSWORD}`);
