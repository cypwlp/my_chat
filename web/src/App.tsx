import { useEffect, useRef, useState } from "react";
import type { HubConnection } from "@microsoft/signalr";
import { api } from "./api";
import { connectHub, type HubState } from "./signalr";
import type { ConversationDto, FriendRequestView, MessageDto, UserDto } from "./types";

type AuthMode = "login" | "register";

export default function App() {
  const [user, setUser] = useState<UserDto | null>(null);
  const [mode, setMode] = useState<AuthMode>("login");
  const [handle, setHandle] = useState("");
  const [displayName, setDisplayName] = useState("");
  const [password, setPassword] = useState("");
  const [error, setError] = useState("");

  const [conversations, setConversations] = useState<ConversationDto[]>([]);
  const [activeId, setActiveId] = useState<string | null>(null);
  const [messages, setMessages] = useState<MessageDto[]>([]);
  const [draft, setDraft] = useState("");
  const [peerHandle, setPeerHandle] = useState("");
  const [requests, setRequests] = useState<FriendRequestView[]>([]);
  const [groupTitle, setGroupTitle] = useState("");
  const [groupHandles, setGroupHandles] = useState("");
  const [online, setOnline] = useState<string[]>([]);
  const [hubState, setHubState] = useState<HubState>("disconnected");

  const hubRef = useRef<HubConnection | null>(null);
  const activeIdRef = useRef<string | null>(null);
  const lastSeqRef = useRef<Record<string, number>>({});
  const listRef = useRef<HTMLDivElement | null>(null);
  const messageHandlerRef = useRef<(message: MessageDto) => void>(() => {});

  useEffect(() => {
    activeIdRef.current = activeId;
  }, [activeId]);

  useEffect(() => {
    const element = listRef.current;
    if (element) element.scrollTop = element.scrollHeight;
  }, [messages]);

  const storageKey = user ? `mychat:lastseq:${user.id}` : "";

  useEffect(() => {
    if (!storageKey) return;
    try {
      const raw = localStorage.getItem(storageKey);
      lastSeqRef.current = raw ? (JSON.parse(raw) as Record<string, number>) : {};
    } catch {
      lastSeqRef.current = {};
    }
  }, [storageKey]);

  function persistSeqs() {
    if (!storageKey) return;
    localStorage.setItem(storageKey, JSON.stringify(lastSeqRef.current));
  }

  function recordSeq(conversationId: string, seq: number) {
    if (seq <= (lastSeqRef.current[conversationId] ?? 0)) return;
    lastSeqRef.current = { ...lastSeqRef.current, [conversationId]: seq };
    persistSeqs();
  }

  async function refreshRequests() {
    try {
      setRequests(await api.friendRequests());
    } catch {
      setRequests([]);
    }
  }

  async function refreshConversations() {
    const list = await api.conversations();
    setConversations(list);
    return list;
  }

  async function openConversation(conversationId: string) {
    activeIdRef.current = conversationId;
    setActiveId(conversationId);
    const history = await api.messages(conversationId, 0);
    setMessages(history);
    const last = history[history.length - 1];
    if (last) {
      recordSeq(conversationId, last.seq);
      void api.markRead(conversationId, last.seq).catch(() => {});
    }
  }

  async function catchUp() {
    const conversationId = activeIdRef.current;
    const since = conversationId ? (lastSeqRef.current[conversationId] ?? 0) : 0;
    if (conversationId && since > 0) {
      const missed = await api.messages(conversationId, since);
      if (missed.length > 0) {
        setMessages((current) => {
          const seen = new Set(current.map((message) => message.id));
          return [...current, ...missed.filter((message) => !seen.has(message.id))].sort(
            (left, right) => left.seq - right.seq,
          );
        });
        recordSeq(conversationId, missed[missed.length - 1].seq);
        void api.markRead(conversationId, missed[missed.length - 1].seq).catch(() => {});
      }
    }
    await refreshConversations();
  }

  messageHandlerRef.current = (message: MessageDto) => {
    if (message.conversationId === activeIdRef.current) {
      setMessages((current) => {
        if (current.some((existing) => existing.id === message.id)) return current;
        return [...current, message].sort((left, right) => left.seq - right.seq);
      });
      recordSeq(message.conversationId, message.seq);
      void api.markRead(message.conversationId, message.seq).catch(() => {});
    }
    void refreshConversations();
  };

  async function bootstrap() {
    try {
      const connection = connectHub({
        onMessage: (message) => messageHandlerRef.current(message),
        onRead: () => {
          void refreshConversations();
        },
        onState: setHubState,
        onReconnected: () => {
          void catchUp();
        },
        onFriendRequest: () => {
          void refreshRequests();
        },
        onConversationUpdated: () => {
          void refreshConversations();
        },
        onPresence: (userId, isOnline) => {
          setOnline((current) =>
            isOnline
              ? current.includes(userId)
                ? current
                : [...current, userId]
              : current.filter((id) => id !== userId),
          );
        },
      });
      hubRef.current = connection;
      setHubState("connecting");
      await connection.start();
      setHubState("connected");

      const list = await refreshConversations();
      await refreshRequests();
      if (list.length > 0) {
        await openConversation(list[0].id);
      }
    } catch (caught) {
      setError(String(caught));
    }
  }

  useEffect(() => {
    void (async () => {
      try {
        const account = await api.me();
        setUser(account);
        await bootstrap();
      } catch {
        // Not signed in yet.
      }
    })();

    return () => {
      void hubRef.current?.stop();
      hubRef.current = null;
    };
    // Intentionally runs once: bootstrap captures refs, not state.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const submitAuth = async (event: React.FormEvent) => {
    event.preventDefault();
    setError("");
    try {
      const account =
        mode === "login"
          ? await api.login(handle.trim(), password)
          : await api.register(handle.trim(), displayName.trim() || handle.trim(), password);
      setUser(account);
      await bootstrap();
    } catch (caught) {
      setError(String(caught));
    }
  };

  const startChat = async () => {
    const target = peerHandle.trim().replace(/^@/, "");
    if (!target) return;
    setError("");
    try {
      const peer = await api.userByHandle(target);
      const conversation = await api.createDirect(peer.id);
      await refreshConversations();
      await openConversation(conversation.id);
      setPeerHandle("");
    } catch (caught) {
      setError(String(caught));
    }
  };

  const addFriend = async () => {
    const target = peerHandle.trim().replace(/^@/, "");
    if (!target) return;
    setError("");
    try {
      await api.sendFriendRequest(target);
      setPeerHandle("");
      await refreshRequests();
    } catch (caught) {
      setError(String(caught));
    }
  };

  const respondToRequest = async (id: string, accept: boolean) => {
    setError("");
    try {
      if (accept) {
        await api.acceptFriendRequest(id);
      } else {
        await api.rejectFriendRequest(id);
      }
      await refreshRequests();
      await refreshConversations();
    } catch (caught) {
      setError(String(caught));
    }
  };

  const createGroup = async () => {
    const title = groupTitle.trim();
    const handles = groupHandles
      .split(",")
      .map((value) => value.trim().replace(/^@/, ""))
      .filter(Boolean);
    if (!title) return;
    setError("");
    try {
      const members = await Promise.all(handles.map((handle) => api.userByHandle(handle)));
      const conversation = await api.createGroup(
        title,
        members.map((member) => member.id),
      );
      await refreshConversations();
      await openConversation(conversation.id);
      setGroupTitle("");
      setGroupHandles("");
    } catch (caught) {
      setError(String(caught));
    }
  };

  const attach = async (event: React.ChangeEvent<HTMLInputElement>) => {
    const file = event.target.files?.[0];
    event.target.value = "";
    const conversationId = activeIdRef.current;
    if (!file || !conversationId) return;
    setError("");
    try {
      const attachment = await api.uploadAttachment(file);
      await hubRef.current?.invoke(
        "SendAttachment",
        conversationId,
        crypto.randomUUID(),
        attachment.id,
        null,
      );
    } catch (caught) {
      setError(String(caught));
    }
  };

  const send = async () => {
    const conversationId = activeIdRef.current;
    const text = draft.trim();
    if (!conversationId || !text) return;
    setDraft("");
    try {
      await hubRef.current?.invoke("SendMessage", conversationId, crypto.randomUUID(), text);
    } catch (caught) {
      setError(String(caught));
    }
  };

  const logout = async () => {
    await hubRef.current?.stop();
    hubRef.current = null;
    await api.logout().catch(() => {});
    setUser(null);
    setConversations([]);
    setMessages([]);
    setActiveId(null);
    setHubState("disconnected");
  };

  if (!user) {
    return (
      <div className="auth">
        <form className="auth-card" onSubmit={submitAuth}>
          <h1>my_chat</h1>
          <div className="mode">
            <button
              type="button"
              className={mode === "login" ? "active" : ""}
              onClick={() => setMode("login")}
            >
              Sign in
            </button>
            <button
              type="button"
              className={mode === "register" ? "active" : ""}
              onClick={() => setMode("register")}
            >
              Create account
            </button>
          </div>

          <label>
            Handle
            <input
              value={handle}
              onChange={(event) => setHandle(event.target.value)}
              placeholder="alice"
              autoComplete="username"
            />
          </label>

          {mode === "register" ? (
            <label>
              Display name
              <input
                value={displayName}
                onChange={(event) => setDisplayName(event.target.value)}
                placeholder="Alice"
              />
            </label>
          ) : null}

          <label>
            Password
            <input
              type="password"
              value={password}
              onChange={(event) => setPassword(event.target.value)}
              placeholder="at least 8 characters"
              autoComplete={mode === "login" ? "current-password" : "new-password"}
            />
          </label>

          {error ? <div className="error">{error}</div> : null}

          <button className="primary" type="submit">
            {mode === "login" ? "Sign in" : "Create account"}
          </button>
        </form>
      </div>
    );
  }

  const active = conversations.find((conversation) => conversation.id === activeId) ?? null;

  return (
    <div className="shell">
      <aside className="sidebar">
        <div className="me">
          <div>
            <strong>{user.displayName}</strong>
            <span className="handle">@{user.handle}</span>
          </div>
          <button className="ghost" onClick={() => void logout()}>
            Sign out
          </button>
        </div>

        <div className="new-chat">
          <input
            value={peerHandle}
            onChange={(event) => setPeerHandle(event.target.value)}
            placeholder="Start chat with @handle"
            onKeyDown={(event) => {
              if (event.key === "Enter") void startChat();
            }}
          />
          <button onClick={() => void startChat()}>Open</button>
          <button className="ghost" onClick={() => void addFriend()}>
            Add friend
          </button>
        </div>

        <div className="new-chat group-create">
          <input
            value={groupTitle}
            onChange={(event) => setGroupTitle(event.target.value)}
            placeholder="New group title"
          />
          <input
            value={groupHandles}
            onChange={(event) => setGroupHandles(event.target.value)}
            placeholder="@a, @b"
          />
          <button onClick={() => void createGroup()}>Create</button>
        </div>

        {requests.length > 0 ? (
          <div className="requests">
            <div className="requests-title">Friend requests</div>
            {requests.map((request) => (
              <div className="request" key={request.id}>
                <span className="title">@{request.fromHandle}</span>
                <div className="request-actions">
                  <button onClick={() => void respondToRequest(request.id, true)}>Accept</button>
                  <button className="ghost" onClick={() => void respondToRequest(request.id, false)}>
                    Reject
                  </button>
                </div>
              </div>
            ))}
          </div>
        ) : null}

        <div className="conversations">
          {conversations.length === 0 ? (
            <div className="empty">No conversations yet.</div>
          ) : (
            conversations.map((conversation) => {
              const unread = Math.max(0, conversation.lastSeq - conversation.lastReadSeq);
              return (
                <button
                  key={conversation.id}
                  className={`conversation ${conversation.id === activeId ? "active" : ""}`}
                  onClick={() => void openConversation(conversation.id)}
                >
                  <span className="title">
                    {conversation.title ?? `Direct · ${conversation.id.slice(0, 8)}`}
                  </span>
                  <span className="meta">
                    seq {conversation.lastSeq}
                    {unread > 0 ? <em className="unread">{unread}</em> : null}
                  </span>
                </button>
              );
            })
          )}
        </div>
      </aside>

      <main className="chat">
        <header>
          <div>
            <strong>{active ? (active.title ?? "Direct message") : "Pick a conversation"}</strong>
            <span className={`hub ${hubState}`}>{hubState}</span>
          </div>
          {online.length > 0 ? (
            <span className="online-count">{online.length} online</span>
          ) : null}
          {error ? <span className="error inline">{error}</span> : null}
        </header>

        <div className="messages" ref={listRef}>
          {messages.length === 0 ? (
            <div className="empty">No messages yet.</div>
          ) : (
            messages.map((message) => (
              <div
                key={message.id}
                className={`bubble ${message.senderId === user.id ? "mine" : "theirs"} ${message.kind}`}
              >
                {message.kind === "image" && message.attachmentId ? (
                  <img
                    className="attachment"
                    src={`/api/attachments/${message.attachmentId}`}
                    alt={message.body ?? "image"}
                  />
                ) : message.kind === "file" && message.attachmentId ? (
                  <a
                    className="attachment-file"
                    href={`/api/attachments/${message.attachmentId}`}
                    target="_blank"
                    rel="noreferrer"
                  >
                    {message.body}
                  </a>
                ) : (
                  <div className="body">{message.body}</div>
                )}
                <div className="stamp">
                  #{message.seq} · {new Date(message.createdAt).toLocaleTimeString()}
                </div>
              </div>
            ))
          )}
        </div>

        <footer>
          <label className="attach">
            <input type="file" onChange={(event) => void attach(event)} disabled={!active} />
            Attach
          </label>
          <textarea
            value={draft}
            onChange={(event) => setDraft(event.target.value)}
            placeholder={active ? "Write a message…" : "Pick a conversation first"}
            disabled={!active}
            onKeyDown={(event) => {
              if (event.key === "Enter" && !event.shiftKey) {
                event.preventDefault();
                void send();
              }
            }}
          />
          <button className="primary" onClick={() => void send()} disabled={!active || !draft.trim()}>
            Send
          </button>
        </footer>
      </main>
    </div>
  );
}
