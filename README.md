# my_chat

自己開發的即時聊天（後端 + 網頁前端）。設計與驗收條件在 [`DESIGN.md`](DESIGN.md)。

- 後端：ASP.NET Core 10 LTS + SignalR + EF Core
- 前端：React 19 + TypeScript + Vite + `@microsoft/signalr`
- 資料：PostgreSQL 17（正式，含 EF migrations）／SQLite（開發與測試）
- 認證：Cookie + PBKDF2-SHA256（210k 迭代）

## 目前完成

| 能力 | 狀態 |
| --- | --- |
| 註冊／登入／登出／`/api/auth/me` | ✅ Cookie 認證，登入端點有固定視窗限流 |
| 一對一對話 | ✅ 重複建立回同一對話 |
| 訊息落庫 + 每對話單調 `seq` | ✅ 交易內以 `UPDATE ... ; SELECT` 配置序號（SQLite 與 Postgres 皆可） |
| SignalR 推送 | ✅ 連線時由伺服器依 membership 加入群組 |
| 斷線補拉（`sinceSeq`） | ✅ 前端保存 `lastSeq` 並在重連後補齊 |
| 冪等（同一 `clientMsgId`） | ✅ 唯一索引 + 回傳既有訊息 |
| 非成員存取 → 404 | ✅ REST 與 Hub 兩層 |
| 好友請求 | ✅ 送出／列出／接受／拒絕，接受後自動建立 direct 對話 |
| 訊息限流 | ✅ 每使用者 20 則／10 秒（Hub 拋 `HubException`） |
| 線上狀態 | ✅ 記憶體 presence + `presence` 事件（多連線計數） |
| 網頁前端 | ✅ 登入／註冊、對話列表與未讀、氣泡式訊息、即時推送、重連補拉、好友邀請卡片、線上人數 |
| PostgreSQL + migrations | ✅ 實測 `smoke 7/7`：seq、推送、冪等、`sinceSeq` 補拉、非成員 404 |

尚未實作：附件上傳、群組管理、Postgres migrations、Redis（presence 與 backplane）、Web Push。

## 開發

```powershell
# 後端（http://127.0.0.1:5210）
dotnet run --project src/Chat.Api --urls http://127.0.0.1:5210

# 前端（http://localhost:5174，已設定 /api 與 /hubs 代理）
cd web
npm install
npm run dev
```

測試：

```powershell
dotnet test Chat.slnx          # 16 個測試
```

`ChatHubTests` 會啟動完整 pipeline（cookie 認證 + Hub + EF Core）並用兩個真實
SignalR client 驗證推送、以 `sinceSeq` 補拉、重送冪等與非成員 404。

## API

| 方法 | 路徑 | 說明 |
| --- | --- | --- |
| POST | `/api/auth/register`、`/api/auth/login`、`/api/auth/logout` | Cookie 認證 |
| GET | `/api/auth/me` | 目前使用者 |
| GET | `/api/users/{handle}` | 以 handle 查使用者（開新對話用） |
| GET | `/api/conversations` | 對話清單（含 `lastSeq`／`lastReadSeq`） |
| POST | `/api/conversations/direct` | `{ otherUserId }` |
| GET | `/api/conversations/{id}/messages?sinceSeq=&limit=` | 分頁／補拉 |
| POST | `/api/conversations/{id}/read` | `{ seq }` |
| POST | `/api/friends/requests` | `{ handle }` |
| GET | `/api/friends/requests` | 待處理邀請 |
| POST | `/api/friends/requests/{id}/accept`、`/reject` | 回覆邀請 |

Hub：`/hubs/chat`
- client → server：`SendMessage(conversationId, clientMsgId, body)`、`SetRead(conversationId, seq)`
- server → client：`message`、`read`、`presence`、`friendRequest`

## 部署

```powershell
cd deploy
$env:POSTGRES_PASSWORD = "change-me"
docker compose up -d --build
```

單一容器同時提供 API 與前端（Dockerfile 先用 Node 建置 `web/`，再複製到 `wwwroot`）。
Caddy 只監聽 `:80`，換成網域後會自動處理 TLS 與 WebSocket upgrade。

## 已知限制

- **presence 與限流都在記憶體**：重啟歸零、多實例不共用。`IPresenceStore` 已是介面，
  換 Redis 只需改註冊；限流同理。
- **migrations 只針對 Postgres**：`src/Chat.Infrastructure/Migrations` 是以 Npgsql 產生的；
  SQLite 仍用 `EnsureCreated()`。兩者都由同一份 model 定義，但只有 Postgres 有版本化遷移。
- **presence／限流仍是單程序狀態**：見上一條。
