# 部署

單機 Docker Compose：`api` + `postgres` + `redis` + `caddy`。前端由 API 容器
的 `wwwroot` 提供，所以只需要一個對外埠。

## 1. 起服務

```bash
cd deploy
cp .env.example .env          # 改 POSTGRES_PASSWORD
docker compose -p chat up -d --build
curl -s http://127.0.0.1:${HTTP_PORT:-8080}/api/auth/me   # 401 就是通了
```

`.env`：

| 變數 | 說明 |
|---|---|
| `POSTGRES_PASSWORD` | 必填，compose 會擋空值 |
| `HTTP_PORT` / `HTTPS_PORT` | caddy 對外埠（預設 8080 / 8443） |
| `VITE_BASE` | 掛在路徑下時填 `/chat/`，根目錄留 `/` |
| `COMPOSE_PROJECT_NAME` | **必填 `chat`**，否則會跟其他也叫 `deploy` 的專案撞容器名 |

> 專案名很重要：`/opt/my_forum/deploy` 與 `/opt/my_chat/deploy` 目錄名相同，
> 兩邊都用預設專案名 `deploy` 時，`docker compose up` 會把對方的容器接手掌管。

## 2. 掛在既有 nginx 之下（`https://www.cypilu.cloud/chat/`）

nginx 去前綴轉給 caddy，WebSocket 一定要帶升級標頭：

```nginx
# /etc/nginx/conf.d/ws-upgrade.conf
map $http_upgrade $connection_upgrade {
    default upgrade;
    ""      close;
}
```

```nginx
location /chat/ {
    proxy_pass http://127.0.0.1:8091/;      # caddy
    proxy_http_version 1.1;
    proxy_set_header Upgrade $http_upgrade;
    proxy_set_header Connection $connection_upgrade;
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-Proto $scheme;
    proxy_read_timeout 3600s;                # SignalR 長連線
    client_max_body_size 30m;                # 附件上限 25MB
}
```

前端用 `VITE_BASE=/chat/` 打包，`api.ts` 的 `withBase()` 會把 `/api/...` 與
`/hubs/chat` 都加上前綴，所以 nginx 這層去前綴後 API 不需要知道自己在子路徑。

## 3. 驗證

```bash
# 在伺服器上，用容器跑端到端 smoke（會註冊兩個臨時帳號）
docker run --rm --network chat_default \
  --add-host www.cypilu.cloud:129.204.149.106 \
  -v /opt/my_chat/web:/app -w /app node:22-alpine \
  sh -c "npm ci --no-audit --no-fund --silent && node scripts/smoke.mjs https://www.cypilu.cloud/chat"
```

13 項：建對話、序號遞增、雙向推送、冪等重送、sinceSeq 補拉、lastSeq、群組、
成員權限、附件 MIME 嗅探與下載權限。

## 4. 備份

`pg_dump` 與論壇相同的做法，容器名是 `chat-postgres-1`：

```bash
docker compose -p chat exec -T postgres pg_dump -U chat -d chat | gzip > chat-$(date +%F).sql.gz
```

還原：`gunzip -c chat-YYYY-MM-DD.sql.gz | docker compose -p chat exec -T postgres psql -U chat -d chat`
