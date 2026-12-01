# my_chat

自己開發的即時聊天後端與（待補的）前端。設計與驗收條件在 [`DESIGN.md`](DESIGN.md)。

- 後端：ASP.NET Core 10 LTS + SignalR + EF Core
- 資料：SQLite（開發）→ PostgreSQL（目標，S4 切換）
- 認證：Cookie + PBKDF2-SHA256（210k 迭代）

## 目前完成（S1 核心）

| 能力 | 狀態 |
| --- | --- |
| 註冊／登入／登出／`/api/auth/me` | ✅ Cookie 認證，`[Authorize]` 保護 |
| 一對一對話建立（重複建立回同一對話） | ✅ |
| 訊息落庫 + 每對話單調 `seq` | ✅ 交易內發號 |
| SignalR 推送（群組 = 對話） | ✅ 連線時由伺服器依 membership 加入 |
| 斷線補拉（`sinceSeq`） | ✅ REST 分頁 |
| 冪等（重送同一 `clientMsgId` 不重複） | ✅ 唯一索引 + 回傳既有訊息 |
| 非成員存取 → 404（不洩漏存在性） | ✅ |
| 已讀標記（只前進不後退） | ✅ |

尚未實作：好友請求、presence（Redis）、限流、附件上傳、群組管理、前端、Postgres 遷移。

## 開發

```powershell
dotnet build Chat.slnx
dotnet test  Chat.slnx          # 12 個測試，含兩個真實 SignalR client 的推送/補拉
dotnet run --project src/Chat.Api --urls http://127.0.0.1:5210
```

第一次啟動會以 `EnsureCreated()` 建 SQLite schema（`src/Chat.Api/chat.db`）。**上線前**要改成 EF Core migrations + Postgres。

### 快速驗證

```powershell
curl http://127.0.0.1:5210/healthz
curl -c a.jar -X POST http://127.0.0.1:5210/api/auth/register `
  -H "Content-Type: application/json" `
  -d '{"handle":"alice","displayName":"Alice","password":"password123"}'
curl -b a.jar http://127.0.0.1:5210/api/auth/me
```

### SignalR 端點

`/hubs/chat`（cookie 認證）

| 方向 | 方法／事件 | 說明 |
| --- | --- | --- |
| client → server | `SendMessage(conversationId, clientMsgId, body)` | 回傳 `MessageDto` |
| client → server | `SetRead(conversationId, seq)` | 回傳最後已讀 seq |
| server → client | `message`、`read` | 推給該對話群組 |

## 已知限制

- **SQLite 不支援 `DateTimeOffset` 排序**：`ChatDbContext.ConfigureConventions` 用 `DateTimeOffsetToBinaryConverter` 把時間存成 ticks，讓 `ORDER BY` 可用。Postgres 原生支援，切換時應移除該轉換。
- **`seq` 發號目前靠 SQLite 的單寫入者特性**；換 Postgres 時要改成 `SELECT ... FOR UPDATE`（見 `ChatService.AppendMessageAsync` 註解）。
- 沒有內建限流；`SendMessage` 目前只驗 membership 與長度。

## 部署

```powershell
cd deploy
docker compose up -d --build
```

`Caddyfile` 預設只監聽 `:80` 並反向代理到 `api:8080`；換成網域後 Caddy 會自動處理 TLS 與 WebSocket upgrade。Postgres／Redis 服務已在 compose 中註解掉，等 provider 切換時再啟用（`DESIGN.md` §10）。
