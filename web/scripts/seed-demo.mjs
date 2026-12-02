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

await demoHub.stop();
await bobHub.stop();

console.log(`seeded: group "${group.title}" (${group.id})`);
console.log(`sign in with  demo / ${PASSWORD}`);
