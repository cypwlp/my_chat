import { Fragment, useEffect, useRef, useState } from "react";
import type { HubConnection } from "@microsoft/signalr";
import { api } from "./api";
import { connectHub, type HubState } from "./signalr";
import { IconChat, IconPaperclip, IconSend } from "./Icons";
import type { ConversationDto, FriendRequestView, MessageDto, UserDto } from "./types";

type AuthMode = "login" | "register";

function hueOf(value: string): number {
  return [...value].reduce((acc, character) => (acc * 31 + character.charCodeAt(0)) % 360, 7);
}

function Avatar({ id, label, small }: { id: string; label: string; small?: boolean }) {
  const hue = hueOf(id);
  const initials = label.replace(/^@/, "").slice(0, 2).toUpperCase() || "?";
  return (
    <span
      className={`avatar ${small ? "sm" : ""}`}
      style={{
        background: `linear-gradient(145deg, hsl(${hue} 62% 54%), hsl(${(hue + 40) % 360} 62% 42%))`,
      }}
    >
      {initials}
    </span>
  );
}

function dayLabel(iso: string): string {
  const date = new Date(iso);
  const today = new Date();
  const yesterday = new Date();
  yesterday.setDate(today.getDate() - 1);
  if (date.toDateString() === today.toDateString()) return "Today";
  if (date.toDateString() === yesterday.toDateString()) return "Yesterday";
  return date.toLocaleDateString(undefined, { month: "short", day: "numeric" });
}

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
  const [groupTitle, setGroupTitle] = useState("");
  const [groupHandles, setGroupHandles] = useState("");
  const [requests, setRequests] = useState<FriendRequestView[]>([]);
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
      void api.markRead(conversationId, last.seq).then(() => refreshConversations()).catch(() => {});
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
      void api
        .markRead(message.conversationId, message.seq)
        .then(() => refreshConversations())
        .catch(() => {});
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

  const createGroup = async () => {
    const title = groupTitle.trim();
    const handles = groupHandles
      .split(",")
      .map((value) => value.trim().replace(/^@/, ""))
      .filter(Boolean);
    if (!title) return;
    setError("");
    try {
      const members = await Promise.all(handles.map((value) => api.userByHandle(value)));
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
          <div className="auth-brand">
            <span className="mark">C</span>
            <div>
              <h1>my_chat</h1>
              <div className="sub">SignalR · Postgres · Redis</div>
            </div>
          </div>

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
  const activeTitle =
    active?.title ?? (active?.peerHandle ? `@${active.peerHandle}` : "Conversation");

  let lastDay = "";

  return (
    <div className="shell">
      <aside className="sidebar">
        <div className="me">
          <Avatar id={user.id} label={user.displayName} />
          <div className="meta">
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
            placeholder="@handle"
            onKeyDown={(event) => {
              if (event.key === "Enter") void startChat();
            }}
          />
          <button onClick={() => void startChat()} title="Open a direct chat">
            <IconChat width={14} height={14} />
          </button>
          <button className="ghost" onClick={() => void addFriend()}>
            Add
          </button>
        </div>

        <div className="new-chat group-create">
          <input
            value={groupTitle}
            onChange={(event) => setGroupTitle(event.target.value)}
            placeholder="New group"
          />
          <input
            value={groupHandles}
            onChange={(event) => setGroupHandles(event.target.value)}
            placeholder="@a, @b"
          />
          <button className="ghost" onClick={() => void createGroup()}>
            Create
          </button>
        </div>

        {requests.length > 0 ? (
          <div className="requests">
            <div className="requests-title">Friend requests</div>
            {requests.map((request) => (
              <div className="request" key={request.id}>
                <Avatar id={request.fromUserId} label={request.fromHandle} small />
                <span className="title">@{request.fromHandle}</span>
                <div className="request-actions">
                  <button onClick={() => void respondToRequest(request.id, true)}>Accept</button>
                  <button className="ghost" onClick={() => void respondToRequest(request.id, false)}>
                    ✕
                  </button>
                </div>
              </div>
            ))}
          </div>
        ) : null}

        <div className="conversations">
          {conversations.length === 0 ? (
            <div className="empty">
              <IconChat />
              <span>No conversations yet.</span>
            </div>
          ) : (
            conversations.map((conversation) => {
              const isActive = conversation.id === activeId;
              const unread = isActive
                ? 0
                : Math.max(0, conversation.lastSeq - conversation.lastReadSeq);
              const title =
                conversation.title ??
                (conversation.peerHandle ? `@${conversation.peerHandle}` : "Direct chat");
              return (
                <button
                  key={conversation.id}
                  className={`conversation ${isActive ? "active" : ""}`}
                  onClick={() => void openConversation(conversation.id)}
                >
                  <Avatar id={conversation.id} label={title} />
                  <span className="body">
                    <span className="title">{title}</span>
                    <span className="meta">
                      {conversation.kind === "group" ? "group" : "direct"} · seq {conversation.lastSeq}
                    </span>
                  </span>
                  {unread > 0 ? <em className="unread">{unread}</em> : null}
                </button>
              );
            })
          )}
        </div>
      </aside>

      <main className="chat">
        <header>
          <Avatar id={active?.id ?? "none"} label={activeTitle} />
          <div className="who">
            <strong>{activeTitle}</strong>
            <div className="sub">
              <span className={`dot ${hubState === "connected" ? "online" : ""}`} />
              {hubState}
              {online.length > 0 ? ` · ${online.length} online` : ""}
            </div>
          </div>
          {error ? <span className="error inline">{error}</span> : null}
        </header>

        <div className="messages" ref={listRef}>
          {messages.length === 0 ? (
            <div className="empty">
              <IconChat />
              <span>No messages yet. Say hi.</span>
            </div>
          ) : (
            messages.map((message) => {
              const day = new Date(message.createdAt).toDateString();
              const showDay = day !== lastDay;
              lastDay = day;
              const mine = message.senderId === user.id;
              return (
                <Fragment key={message.id}>
                  {showDay ? <div className="day">{dayLabel(message.createdAt)}</div> : null}
                  <div className={`msg ${mine ? "mine" : ""}`}>
                    {!mine ? (
                      <Avatar
                        id={message.senderId}
                        label={message.senderHandle ?? message.senderId.slice(0, 2)}
                        small
                      />
                    ) : null}
                    <div className="bubble">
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
                        <div>{message.body}</div>
                      )}
                      <div className="stamp">
                        {new Date(message.createdAt).toLocaleTimeString([], {
                          hour: "2-digit",
                          minute: "2-digit",
                        })}
                        {" · #"}
                        {message.seq}
                      </div>
                    </div>
                  </div>
                </Fragment>
              );
            })
          )}
        </div>

        <footer>
          <label className="icon-btn attach" title="Attach a file">
            <IconPaperclip />
            <input type="file" onChange={(event) => void attach(event)} disabled={!active} />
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
          <button
            className="icon-btn primary"
            onClick={() => void send()}
            disabled={!active || !draft.trim()}
            title="Send"
          >
            <IconSend />
          </button>
        </footer>
      </main>
    </div>
  );
}
