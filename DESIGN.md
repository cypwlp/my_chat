# my_chat 設計文件

- 狀態：**設計階段，尚未動工**（動工前先凍結 §7 驗收條件與 §8 不可破壞行為）
- 最後更新：2026-12-01
- 參考來源：`D:\mypros\signal-rmvc-chat`（ASP.NET MVC 5 / SignalR 2.4.3 / EF6 / SQL Server）
- 定位：**自己開發**的網頁即時聊天（若要「有得用」，Matrix/Rocket.Chat 自架即可，不在本文件範圍）

---

## 1. 目的與非目標

### 1.1 目的

1. **一對一與群組即時通訊**，訊息可離線送達、斷線可補齊、多裝置一致。
2. **可稽核的身分與授權**：每則訊息都能回答「誰能讀、誰讀過」。
3. **單人可維護**：一套 LTS 技術棧、一個部署單元（compose），升級不需要重寫。

### 1.2 非目標（v1 明確不做）

| 非目標 | 理由 |
|---|---|
| 端到端加密（E2EE） | 會拖垮 MVP；v1.1 再評估（libsignal / vodozemac + WASM） |
| 語音／視訊 | 需 SFU，另一個量級 |
| 聯邦（Matrix 協議互通） | 與 SignalR 模型互斥，重寫成本極高 |
| 行動原生 App | 先做 PWA；真要做再評估 MAUI/Tauri Mobile |
| 自建物件儲存以外的 CDN | 先用 MinIO/S3 presigned |

---

## 2. 技術棧決策紀錄（ADR-001，2026-12-01 查證）

| 層 | 選擇 | 版本（查證當日） | 理由 |
|---|---|---|---|
| 後端 | **ASP.NET Core** | .NET **10 LTS**（支援至 2028-11） | 沿用既有 SignalR 領域知識；LTS；本機 SDK 10.0.302 / 執行期 10.0.10 已裝 |
| 即時層 | **SignalR**（含 Redis backplane） | 內建於共用框架 | 重連、群組、背壓、多實例 backplane 全內建 |
| ORM | **EF Core** + Npgsql | 10.x | migrations 成熟；`dotnet ef` 流程簡單 |
| 資料庫 | **PostgreSQL** | 17 | 交易、索引、`FOR UPDATE` 語意可靠；dev 可用 SQLite 但**測試必須打 Postgres** |
| 快取/在線狀態 | **Redis** | 7 | presence TTL、限流計數、backplane |
| 前端 | React + TypeScript + Vite | 19 / 5.x / 7.x | 與 `my_disk`、`QuickArc` 一致 |
| UI | MUI 6 | — | 同上 |
| 資料抓取 | TanStack Query + Zustand | — | 歷史訊息分頁與即時事件分離 |
| SignalR client | `@microsoft/signalr` | 最新 | 官方，支援自動重連 |
| 反向代理 | Caddy 2 | — | 自動 TLS、WebSocket upgrade 免設定 |
| 容器 | Docker Compose | Docker 29.6.2 已裝 | postgres / redis / api / caddy / minio |

### 2.1 為什麼不是 NestJS + Socket.IO（實測差距）

| 指標 | SignalR | Socket.IO |
|---|---|---|
| 前端 client npm 月下載 | 11.76M | **89.51M（7.6×）** |
| npm 相關套件數 | 541 | **6,413** |
| GitHub stars | 38.6k（aspnetcore） | 77.2k（nest）+ 63.3k（socket.io） |

Socket.IO 生態確實大得多。**改選 NestJS 的唯一充分理由是「前後端一個語言 + 範例多」**；本專案選 .NET 的理由是：既有 `signal-rmvc-chat` 的領域模型可直接移植、SignalR 內建重連與 backplane、以及 .NET 10 LTS 的維護週期。若日後發現 SignalR 生態不足（例如特定 UI 套件只有 Socket.IO 版），這是可替換的一層——**因此 §3 要求把即時層包在 `IChatNotifier` 介面後面**，Hub 只是其中一個實作。

（註：2026 年 npm 下載量受 AI agent／CI 灌水，絕對值不可用；比值仍有效。）

---

## 3. 架構

```
my_chat/
  src/
    Chat.Api/            # Minimal API + SignalR Hub + 認證 + OpenAPI
    Chat.Domain/         # 實體、值物件、領域服務（無 EF、無 ASP.NET 依賴）
    Chat.Infrastructure/ # EF Core DbContext、migrations、Redis、物件儲存
    Chat.Tests/          # xUnit 單元 + 整合（Testcontainers Postgres/Redis）
  web/                   # React 19 + TS + Vite
  deploy/
    docker-compose.yml   # postgres, redis, api, caddy, minio
    Caddyfile
  docs/
```

**分層鐵律**：
- `Chat.Domain` 不得引用 `Microsoft.EntityFrameworkCore` 或 `Microsoft.AspNetCore.*`。
- Hub（`Chat.Api/Hubs/ChatHub.cs`）只做三件事：驗身分、呼叫應用服務、回傳結果；**不得**直接碰 `DbContext`。
- 對外即時通知走 `IChatNotifier`（`SendToUser` / `SendToConversation`），SignalR 只是其一實作 → 未來換 Socket.IO 或加 Web Push 不需改領域層。

---

## 4. 資料模型（PostgreSQL）

```sql
CREATE TABLE users (
  id            uuid PRIMARY KEY,
  handle        citext UNIQUE NOT NULL,        -- @handle，唯一
  display_name  text NOT NULL,
  avatar_url    text,
  password_hash text,                          -- Argon2id；OAuth-only 可為 NULL
  created_at    timestamptz NOT NULL DEFAULT now(),
  last_seen_at  timestamptz,
  status        text NOT NULL DEFAULT 'active' -- active | suspended | deleted
);

CREATE TABLE conversations (
  id          uuid PRIMARY KEY,
  kind        text NOT NULL,                   -- direct | group
  title       text,                            -- group 才有
  created_by  uuid REFERENCES users(id),
  created_at  timestamptz NOT NULL DEFAULT now(),
  next_seq    bigint NOT NULL DEFAULT 1        -- 每對話序號發號器
);

CREATE TABLE conversation_members (
  conversation_id uuid NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
  user_id         uuid NOT NULL REFERENCES users(id),
  role            text NOT NULL DEFAULT 'member',  -- owner | admin | member
  joined_at       timestamptz NOT NULL DEFAULT now(),
  last_read_seq   bigint NOT NULL DEFAULT 0,
  muted           boolean NOT NULL DEFAULT false,
  PRIMARY KEY (conversation_id, user_id)
);
CREATE INDEX ON conversation_members (user_id);

CREATE TABLE messages (
  id              uuid PRIMARY KEY,
  conversation_id uuid NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
  seq             bigint NOT NULL,
  sender_id       uuid NOT NULL REFERENCES users(id),
  client_msg_id   text,                        -- 冪等鍵（前端產生 uuid）
  kind            text NOT NULL DEFAULT 'text',-- text | image | file | system
  body            text,
  attachment_id   uuid,
  created_at      timestamptz NOT NULL DEFAULT now(),
  edited_at       timestamptz,
  deleted_at      timestamptz,                 -- soft delete
  UNIQUE (conversation_id, seq),
  UNIQUE (conversation_id, sender_id, client_msg_id)   -- 重送不重複落庫
);
CREATE INDEX ON messages (conversation_id, seq DESC);

CREATE TABLE friend_requests (
  id         uuid PRIMARY KEY,
  from_user  uuid NOT NULL REFERENCES users(id),
  to_user    uuid NOT NULL REFERENCES users(id),
  state      text NOT NULL DEFAULT 'pending',  -- pending | accepted | rejected | blocked
  created_at timestamptz NOT NULL DEFAULT now(),
  resolved_at timestamptz,
  UNIQUE (from_user, to_user)
);

CREATE TABLE attachments (
  id          uuid PRIMARY KEY,
  owner_id    uuid NOT NULL REFERENCES users(id),
  object_key  text NOT NULL,
  mime        text NOT NULL,
  bytes       bigint NOT NULL,
  sha256      text NOT NULL,
  created_at  timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE refresh_tokens (
  id          uuid PRIMARY KEY,
  user_id     uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
  token_hash  text NOT NULL,                   -- 只存雜湊
  user_agent  text, ip inet,
  expires_at  timestamptz NOT NULL,
  revoked_at  timestamptz
);

CREATE TABLE audit_log (
  id        bigserial PRIMARY KEY,
  ts        timestamptz NOT NULL DEFAULT now(),
  user_id   uuid, action text NOT NULL,
  subject   text, detail jsonb
);
```

### 4.1 seq 發號（關鍵正確性）

```sql
-- 在與訊息插入同一交易內
UPDATE conversations SET next_seq = next_seq + 1 WHERE id = $1 RETURNING next_seq - 1;
-- 或 PostgreSQL 17 的 MERGE / 以 advisory lock 保護；重點是同一交易內完成
```

不可用 `bigserial` 當 `seq`：全域序號會有跨對話空洞，且與 `UNIQUE(conversation_id, seq)` 的連續性驗證衝突。

---

## 5. 即時協議

### 5.1 連線與身分

- Hub 端點：`/hubs/chat`，**認證 cookie**（`__Host-chat`，`HttpOnly; Secure; SameSite=Lax`）。
- Hub 類別標註 `[Authorize]`；另外註冊 `IUserIdProvider` 從 `ClaimTypes.NameIdentifier` 取 userId（**絕不**從 query string 取，見 §6.1）。
- 連線成功後由伺服器依 `conversation_members` **自動加入群組**（`conv:{id}`）。客戶端不得請求加入任意群組。

### 5.2 客戶端 → 伺服器

| 方法 | 參數 | 說明 |
|---|---|---|
| `SendMessage` | `{ conversationId, clientMsgId, kind, body, attachmentId? }` | 回傳 `{ messageId, seq, createdAt }` |
| `SetRead` | `{ conversationId, seq }` | 更新 `last_read_seq`，推播給對方 |
| `Typing` | `{ conversationId, isTyping }` | 節流，不落庫 |
| `SubscribePresence` | `{ userIds[] }` | 好友上線狀態 |

### 5.3 伺服器 → 客戶端

| 事件 | 時機 |
|---|---|
| `message` | 新訊息（含自己的，用 `clientMsgId` 對帳） |
| `read` | 已讀更新 |
| `presence` | 上線/離線 |
| `friendRequest` | 好友邀請 |
| `conversationUpdated` | 成員變更、標題變更 |

### 5.4 斷線補拉（必須實作，這是最常被做錯的地方）

1. 客戶端保存每個對話的 `lastSeq`（本地 IndexedDB）。
2. 重連成功 → `GET /api/conversations/{id}/messages?sinceSeq={lastSeq}` → 補齊。
3. 以 `seq` 連續性驗證：若收到的 seq 有跳號，視為漏訊，觸發該對話完整重拉（分頁）。
4. 送出端：`clientMsgId` 相同者伺服器回傳既有訊息（不重複落庫）。

### 5.5 線上狀態（presence）

- 每個連線：Redis `SET presence:{userId}:{connectionId} 1 EX 60`，客戶端每 25s 心跳續期。
- 離線：`OnDisconnectedAsync` 刪除該 connection key；`{userId}` 已無 key ⇒ 離線，更新 `users.last_seen_at`。
- 多裝置：任一裝置在線即視為在線。

---

## 6. 安全

### 6.1 必須修掉的舊專案問題（`signal-rmvc-chat`）

| 舊程式位置 | 問題 | 新做法 |
|---|---|---|
| `ChatHub.cs` `Context.QueryString["clientName"]` | **可偽造身分，任何人可訂閱他人訊息** | Cookie 認證 + `IUserIdProvider` + `[Authorize]` |
| `ChatHub.cs` `static ConcurrentDictionary` 線上名單 | 重啟即失、多實例不一致 | Redis presence（§5.5） |
| `ChatHub.Send` 只推 `Clients.Client(單一連線)` | 多裝置漏訊 | 群組推播 `Clients.Group("conv:{id}")` + 離線補拉 |
| `ChatHub.AddFriend` 直接推播 | 無狀態機、可騷擾 | `friend_requests` + 僅通知被邀請者 + 封鎖清單 |
| `c_record` 未接 hub | 無歷史 | `messages` 表 + 分頁 API |
| `Web.config` 連線字串含 `integrated security` | Windows 綁定 | 環境變數 + compose secrets |

### 6.2 授權規則（每一條都要有測試）

1. 讀取訊息：必須是 `conversation_members` 成員，否則 404（**不回 403，避免洩漏存在性**）。
2. 寫入訊息：同上；被封鎖者對 direct 對話不得寫入。
3. 管理操作（改標題、踢人）：`role IN ('owner','admin')`，且 owner 不可被移除（除非轉移）。
4. Hub 每個方法都要驗 membership（**不依賴群組訂閱狀態**——群組只是通知優化，不是授權依據）。

### 6.3 其他

- **限流**：`SendMessage` 每使用者 20 則/10s、每對話 60 則/60s（Redis token bucket）；超限回 `RateLimited` 事件而非斷線。
- **密碼**：Argon2id（`Isopoh.Cryptography.Argon2` 或 `Konscious.Security.Cryptography`），參數記錄在 `docs/security.md`。
- **上傳**：presigned PUT，伺服器端驗 `Content-Type` 白名單 + 實際 magic bytes + 大小上限（預設 25MB）；下載走短效 presigned GET。
- **XSS**：前端一律以文字渲染，Markdown 若啟用須經 `DOMPurify` 白名單。
- **CSP**：`default-src 'self'; connect-src 'self' wss://...; img-src 'self' blob:;` 不使用 `unsafe-inline`。
- **CSRF**：cookie 認證 + `SameSite=Lax`，狀態變更 API 需 `X-CSRF` 或改為 Bearer（擇一，勿混用）。
- **稽核**：登入、改密碼、封鎖、刪訊息、建立群組寫入 `audit_log`。

---

## 7. 驗收條件（Definition of Done）

### S1 — 帳號 + 一對一 + 落庫 + 補拉

- [ ] **AC-S1-1** 註冊後可登入，`/hubs/chat` negotiate 成功；未登入時 negotiate 回 401。
- [ ] **AC-S1-2** A 送訊息，同帳號另一台裝置與對方裝置都能在 **< 500ms**（同機測試）收到。
- [ ] **AC-S1-3** 訊息送出後立即斷線，重連後仍能看到該訊息（先落庫再推播）。
- [ ] **AC-S1-4** 離線 5 分鐘後重連，以 `sinceSeq` 補拉，訊息**不重不漏**（以 `seq` 連續性 + 總數雙重驗證）。
- [ ] **AC-S1-5** 同一 `clientMsgId` 重送 3 次，資料庫只有 1 筆，客戶端也只顯示 1 筆。
- [ ] **AC-S1-6** 非成員以任何 API 讀取他人對話回 **404**（測試要覆蓋 REST 與 Hub 兩條路徑）。
- [ ] **AC-S1-7** 每對話的 `seq` 從 1 開始嚴格遞增且無空洞（併發 50 則壓力測試下成立）。

### S2 — 好友 + 未讀 + 已讀 + presence

- [ ] **AC-S2-1** 好友邀請只能被 `to_user` 接受/拒絕；第三方無法操作（回 404）。
- [ ] **AC-S2-2** 未讀數 = `訊息 seq > last_read_seq` 的數量，且在兩台裝置間同步。
- [ ] **AC-S2-3** 已讀回執在對方裝置 1 秒內更新。
- [ ] **AC-S2-4** 關閉瀏覽器後 60 秒內對方看到離線（presence TTL 生效）。
- [ ] **AC-S2-5** 封鎖後，被封鎖者的 direct 訊息被拒絕且不通知對方。

### S3 — 群組 + 附件 + 限流

- [ ] **AC-S3-1** 群組成員變更即時反映（新增者立即能收到新訊息，被移除者立即失去）。
- [ ] **AC-S3-2** 副檔名為 `.jpg` 但內容為 PE 檔的上傳被拒絕（magic bytes 檢查）。
- [ ] **AC-S3-3** 超過速率上限時收到 `RateLimited`，連線**不斷**，且 10 秒後恢復。
- [ ] **AC-S3-4** 25MB 上限、非白名單 MIME 皆被拒，且前端有明確錯誤訊息。

### S4 — 後台 + 部署

- [ ] **AC-S4-1** `docker compose up` 後，全新環境可從零跑起（migrations 自動套用），健康檢查全綠。
- [ ] **AC-S4-2** Caddy 自動取得 TLS，WebSocket 連線在 HTTP/2 環境可升級成功。
- [ ] **AC-S4-3** 管理員可停權使用者、刪除訊息（soft delete）、查稽核紀錄。
- [ ] **AC-S4-4** 重啟 api 容器後，客戶端自動重連並補齊中斷期間的訊息。

---

## 8. 不可破壞的行為（Invariants）

1. **先落庫、再推播**：任何訊息必須先成功寫入 DB 才能通知；順序顛倒會造成「看得到但拉不到」。
2. **seq 單調且在交易內分配**：不得先在記憶體配號。
3. **訊息不可變**：只能 soft delete（`deleted_at`）與編輯（`edited_at`），永不物理刪除以外的覆寫；歷史分頁必須可重現。
4. **授權雙層**：REST 與 Hub 都必須做 membership 檢查，不得只靠群組訂閱。
5. **絕不信任客戶端提供的 userId / membership / seq**。
6. **Hub 方法一律 `[Authorize]`**（以測試掃描 Hub 的所有公開方法強制檢查）。
7. **密鑰不入庫、不入 log**：API key/token 只存雜湊；log 不得含訊息內容。
8. **時間一律 UTC `timestamptz`**，前端負責本地時區顯示。
9. **遷移可回滾**：每個 migration 都要有對應的 rollback 說明；破壞性欄位變更分兩次部署（expand → contract）。
10. **相容性**：舊版客戶端（前一個版本）在後端升級後必須仍可收發文字訊息。

---

## 9. 測試清單

| 層級 | 內容 | 工具 | 何時跑 |
|---|---|---|---|
| 單元 | seq 發號器（併發）、冪等鍵、presence 計算、權限判斷 | xUnit | 每次 commit |
| 單元 | 訊息分頁邊界（空對話、剛好一頁、`sinceSeq` 超出） | xUnit | 每次 commit |
| 整合 | Testcontainers(Postgres+Redis) + `WebApplicationFactory` + 真實 SignalR client 雙連線互傳 | xUnit + `Microsoft.AspNetCore.SignalR.Client` | 每次 commit |
| 整合 | 斷線/重連補拉、重送冪等、限流 | 同上 | 每次 commit |
| 契約 | OpenAPI schema 凍結 → 前端 TS 型別自動產生 | `Microsoft.AspNetCore.OpenApi` + `openapi-typescript` | 每次 commit |
| E2E | 兩瀏覽器 context 互傳、已讀、未讀數 | Playwright | 每次 release 前 |
| 負載 | 1,000 並發連線 / 每秒 200 訊息，觀察 p95 延遲與記憶體 | k6（WebSocket） | 每次 release 前 |
| 安全 | `dotnet list package --vulnerable`、`npm audit`、CSP 檢查 | CI | 每週 + 每次 release |
| 還原 | 從 dump 還原到新環境並驗證 seq 連續 | 腳本 | 每次 release 前 |

**測試鐵律**：整合測試一律打真的 Postgres（Testcontainers），不得用 InMemory provider 冒充——`FOR UPDATE`、unique 約束、交易語意都無法在 InMemory 驗證。

---

## 10. 部署

```yaml
# deploy/docker-compose.yml（摘要）
services:
  postgres:  { image: postgres:17, volumes: [pgdata:/var/lib/postgresql/data], healthcheck: pg_isready }
  redis:     { image: redis:7-alpine, command: ["redis-server","--appendonly","yes"] }
  minio:     { image: minio/minio, command: server /data --console-address ":9001" }
  api:       { build: ../src/Chat.Api, depends_on: [postgres, redis], healthcheck: /healthz }
  caddy:     { image: caddy:2, ports: ["80:80","443:443"], volumes: [./Caddyfile:/etc/caddy/Caddyfile] }
volumes: { pgdata: {} }
```

- migrations：啟動時以 `--migrate-only` 的一次性 job 執行，或 `api` 啟動參數 `--apply-migrations`（僅單實例）。
- 設定全部走環境變數；`.env` 不進版控。
- 備份：每日 `pg_dump` + MinIO bucket 版本化；保留 30 天。

---

## 11. 與 `signal-rmvc-chat` 的對照（移植清單）

| 舊 | 判定 | 新 |
|---|---|---|
| `Models/c_user.cs` | 抄概念 | `users` |
| `Models/c_contact.cs` | 抄概念 | `friend_requests` + `conversations(direct)` |
| `Models/c_record.cs` | 抄概念 | `messages` |
| `Models/Model1.edmx`（EF6 database-first） | **丟** | EF Core code-first migrations |
| `ChatHub.Connect/Send/AddFriend` | 抄語意 | `ChatHub` + 應用服務（見 §5） |
| `Controllers/LoginController` | 抄流程 | `/api/auth/*` + cookie |
| `Controllers/AdminController` | 抄功能 | 角色 policy + `audit_log` |
| `Views/*.cshtml` + jQuery + Bootstrap 3 | **丟** | React 19 + MUI 6 |
| `packages.config`（net472, IIS 綁定） | **丟** | .NET 10 + Docker |

---

## 12. 風險與待決事項

| 風險 | 影響 | 對策 |
|---|---|---|
| 反向代理未正確升級 WebSocket | 退回 long polling，延遲變差 | Caddy 內建處理；部署驗收 AC-S4-2 強制驗證 |
| 單實例 SQLite 開發環境掩蓋併發問題 | 上線才爆炸 | 整合測試強制 Postgres（§9） |
| SignalR 生態套件少 | 特定 UI 需求受限 | `IChatNotifier` 抽象（§3），必要時換 Socket.IO |
| 附件儲存成本與濫用 | 費用失控 | 每使用者配額 + 大小上限 + MIME 白名單 + 清理孤兒附件 job |
| 通知（離線）需求 | 使用者收不到 | v1 只做站內未讀；Web Push 列入 v1.1 |

待決：
1. 認證方式：cookie + CSRF 還是 Bearer + refresh？→ 傾向 **cookie（web 同源）+ refresh token**，避免 XSS 取 token。
2. 是否 v1 就做多實例（Redis backplane）？→ 建議先單實例，但 compose 內先放 redis，讓接手時不需改程式。
3. 群組上限（人數、訊息保留期）→ 建議 500 人/群、訊息永久保留但附件 90 天後歸檔。
