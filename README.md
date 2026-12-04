# my_chat

自己開發的即時聊天（後端 + 網頁前端）。設計與驗收條件在 [`DESIGN.md`](DESIGN.md)。

- 後端：ASP.NET Core 10 LTS + SignalR + EF Core
- 前端：React 19 + TypeScript + Vite + `@microsoft/signalr`
- 資料：PostgreSQL 17（正式，含 EF migrations）／SQLite（開發與測試）
- 認證：Cookie + PBKDF2-SHA256（210k 迭代）

## Live demo

<https://www.cypilu.cloud/chat/> — sign in with `demo` / `demo12345`
(two friends, a group with messages, and posts in the square).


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
| 網頁前端 | ✅ 登入／註冊、對話列表與未讀、氣泡式訊息（頭像、日期分隔）、即時推送、重連補拉、好友邀請卡片、線上人數 |
| 介面設定 | ✅ 主題（跟隨系統／淺色／深色）、語言（繁中／簡中／英文，自動偵測），存於 localStorage |
| 廣場 | ✅ 所有人公開貼文：發佈、按讚、刪除自己的貼文 |
| 動態 | ✅ 自己＋好友的貼文（好友限定的貼文只出現在這裡） |
| 好友列表 | ✅ 已接受邀請的好友、線上狀態、一鍵開對話 |
| 個人中心 | ✅ 頭像、簡介、加入日期、好友／貼文／對話統計、編輯資料、我的貼文 |
| PostgreSQL + migrations | ✅ 實測 `smoke 13/13`：seq、推送、冪等、`sinceSeq` 補拉、非成員 404、群組、附件 |
| 群組對話 | ✅ 建立（owner 指派成員）／加入／移除／成員清單；只有 owner/admin 能改 |
| Redis（選用） | ✅ presence、限流與 SignalR backplane；未設定時退回單程序實作 |
| 附件 | ✅ `POST /api/attachments`（25 MB／檔、magic-byte 判斷 MIME）、`GET /api/attachments/{id}` |
| 附件治理 | ✅ 每位使用者 500 MB 配額（`Storage:PerUserQuotaBytes`）；12 小時一次清除未被訊息引用的孤兒檔（`Storage:OrphanTtlDays`） |

尚未實作：Web Push、訊息編輯／刪除、附件改存物件儲存（S3/MinIO）。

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
| POST | `/api/conversations/group` | `{ title, memberIds }` |
| GET | `/api/conversations/{id}/members` | 成員清單（owner/admin/member） |
| POST | `/api/conversations/{id}/members` | `{ userId }`（owner/admin） |
| DELETE | `/api/conversations/{id}/members/{userId}` | 移除成員（owner 不可被移除） |
| GET | `/api/friends` | 好友列表（含線上狀態） |
| POST | `/api/posts` | `{ body, visibility: public\|friends, attachmentId? }` |
| GET | `/api/posts/square` | 廣場（公開貼文） |
| GET | `/api/posts/feed` | 動態（自己＋好友） |
| GET | `/api/posts/user/{handle}` | 某人的貼文（依可見性過濾） |
| POST/DELETE | `/api/posts/{id}/like` | 按讚／取消 |
| DELETE | `/api/posts/{id}` | 刪除自己的貼文 |
| GET | `/api/users/{handle}/profile` | 個人資料 + 統計 |
| PATCH | `/api/me` | `{ displayName, bio }` |
| POST | `/api/attachments` | multipart `file`；MIME 由 magic bytes 決定 |
| GET | `/api/attachments/{id}` | 下載（需登入） |
| POST | `/api/friends/requests` | `{ handle }` |
| GET | `/api/friends/requests` | 待處理邀請 |
| POST | `/api/friends/requests/{id}/accept`、`/reject` | 回覆邀請 |

Hub：`/hubs/chat`
- client → server：`SendMessage(conversationId, clientMsgId, body)`、
  `SendAttachment(conversationId, clientMsgId, attachmentId, caption)`、`SetRead(conversationId, seq)`
- server → client：`message`、`read`、`presence`、`friendRequest`、`conversationUpdated`

訊息投遞是**每次送出時依 membership 計算**（`Clients.Users`），不是 SignalR group，
所以被移除的成員會立刻收不到訊息。

## 部署

```powershell
cd deploy
$env:POSTGRES_PASSWORD = "change-me"
docker compose up -d --build
```

單一容器同時提供 API 與前端（Dockerfile 先用 Node 建置 `web/`，再複製到 `wwwroot`）。
Caddy 只監聽 `:80`，換成網域後會自動處理 TLS 與 WebSocket upgrade。

## 已知限制

- **附件存在本機磁碟**（`Storage:Path`，預設 `./uploads`，容器內為 `/app/uploads` 且有
  volume）。配額與孤兒清理已具備，但多實例部署時各實例的磁碟不共用，仍需換成 S3/MinIO。
- **沒有 Redis 時**：presence 與限流退回記憶體實作（重啟歸零、多實例不共用）。
  設定 `ConnectionStrings__Redis` 後會自動切換，compose 預設已啟用。
- **migrations 只針對 Postgres**：`src/Chat.Infrastructure/Migrations` 是以 Npgsql 產生的；
  SQLite 仍用 `EnsureCreated()`。兩者都由同一份 model 定義，但只有 Postgres 有版本化遷移。
- **presence／限流仍是單程序狀態**：見上一條。
