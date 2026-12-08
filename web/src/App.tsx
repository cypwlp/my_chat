import { Fragment, useEffect, useMemo, useRef, useState, type ReactElement } from "react";
import type { HubConnection } from "@microsoft/signalr";
import { api, withBase } from "./api";
import { connectHub, type HubState } from "./signalr";
import {
  IconChat,
  IconGlobe,
  IconPaperclip,
  IconSend,
  IconSettings,
  IconSpark,
  IconUser,
  IconUsers,
} from "./Icons";
import { Avatar } from "./components/Avatar";
import { SquareView } from "./views/SquareView";
import { MomentsView } from "./views/MomentsView";
import { FriendsView } from "./views/FriendsView";
import { ProfileView } from "./views/ProfileView";
import { LANGUAGES, detectLang, translator, type Lang, type Translate } from "./i18n";
import type {
  ConversationDto,
  FriendRequestView,
  MemberView,
  MessageSearchHit,
  MessageDto,
  UserDto,
} from "./types";

type AuthMode = "login" | "register";
type Theme = "system" | "light" | "dark";
type View = "chats" | "square" | "moments" | "friends" | "me";

function dayLabel(iso: string, t: Translate): string {
  const date = new Date(iso);
  const today = new Date();
  const yesterday = new Date();
  yesterday.setDate(today.getDate() - 1);
  if (date.toDateString() === today.toDateString()) return t("today");
  if (date.toDateString() === yesterday.toDateString()) return t("yesterday");
  return date.toLocaleDateString(undefined, { month: "short", day: "numeric" });
}

export default function App() {
  const [theme, setTheme] = useState<Theme>(
    () => (localStorage.getItem("mychat:theme") as Theme | null) ?? "system",
  );
  const [lang, setLang] = useState<Lang>(() => detectLang());
  const [settingsOpen, setSettingsOpen] = useState(false);
  const [view, setView] = useState<View>("chats");
  const t = useMemo(() => translator(lang), [lang]);
  const tRef = useRef<Translate>(t);
  tRef.current = t;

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
  const [members, setMembers] = useState<MemberView[]>([]);
  const [showMembers, setShowMembers] = useState(false);
  const [memberHandle, setMemberHandle] = useState("");
  const [hubState, setHubState] = useState<HubState>("disconnected");

  const hubRef = useRef<HubConnection | null>(null);
  const activeIdRef = useRef<string | null>(null);
  const lastSeqRef = useRef<Record<string, number>>({});
  const listRef = useRef<HTMLDivElement | null>(null);
  const messageHandlerRef = useRef<(message: MessageDto) => void>(() => {});

  useEffect(() => {
    localStorage.setItem("mychat:theme", theme);
    const media = window.matchMedia("(prefers-color-scheme: light)");
    const apply = () => {
      const resolved = theme === "system" ? (media.matches ? "light" : "dark") : theme;
      document.documentElement.dataset.theme = resolved;
    };
    apply();
    media.addEventListener("change", apply);
    return () => media.removeEventListener("change", apply);
  }, [theme]);

  useEffect(() => {
    localStorage.setItem("mychat:lang", lang);
    document.documentElement.lang = lang;
  }, [lang]);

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

  async function refreshMembers(conversationId: string) {
    try {
      setMembers(await api.members(conversationId));
    } catch {
      setMembers([]);
    }
  }

  const addMember = async () => {
    const conversationId = activeIdRef.current;
    const target = memberHandle.trim().replace(/^@/, "");
    if (!conversationId || !target) return;
    try {
      const peer = await api.userByHandle(target);
      await api.addMember(conversationId, peer.id);
      setMemberHandle("");
      await refreshMembers(conversationId);
      await refreshConversations();
    } catch (caught) {
      setError(String(caught));
    }
  };

  const setMemberRole = async (userId: string, role: "admin" | "member") => {
    if (!activeId) return;
    try {
      await api.setMemberRole(activeId, userId, role);
      await refreshMembers(activeId);
    } catch (caught) {
      setError(String(caught));
    }
  };

  const removeMember = async (userId: string) => {
    const conversationId = activeIdRef.current;
    if (!conversationId) return;
    try {
      await api.removeMember(conversationId, userId);
      await refreshMembers(conversationId);
      await refreshConversations();
    } catch (caught) {
      setError(String(caught));
    }
  };

  const [peerRead, setPeerRead] = useState<Record<string, number>>({});
  const [searchTerm, setSearchTerm] = useState("");
  const [searchResults, setSearchResults] = useState<MessageSearchHit[] | null>(null);
  const [highlightId, setHighlightId] = useState<string | null>(null);
  const [typingUser, setTypingUser] = useState<string | null>(null);
  const [editingMessage, setEditingMessage] = useState<{ id: string; body: string } | null>(null);
  const typingTimer = useRef<number | null>(null);
  const lastTypingSent = useRef(0);

  async function refreshConversations() {
    const list = await api.conversations();
    setConversations(list);
    setPeerRead((current) => {
      const next = { ...current };
      for (const conversation of list) {
        const seq = conversation.peerReadSeq ?? 0;
        next[conversation.id] = Math.max(next[conversation.id] ?? 0, seq);
      }
      return next;
    });
    return list;
  }

  async function openConversation(conversationId: string) {
    activeIdRef.current = conversationId;
    setActiveId(conversationId);
    setShowMembers(false);
    setMembers([]);
    const history = await api.messages(conversationId, 0);
    setMessages(history);
    const last = history[history.length - 1];
    if (last) {
      recordSeq(conversationId, last.seq);
      void api
        .markRead(conversationId, last.seq)
        .then(() => refreshConversations())
        .catch(() => {});
    }
  }

  async function chatWith(userId: string) {
    try {
      const conversation = await api.createDirect(userId);
      await refreshConversations();
      await openConversation(conversation.id);
      setView("chats");
    } catch (caught) {
      setError(String(caught));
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

  async function runSearch() {
    const term = searchTerm.trim();
    if (term.length < 2) {
      setSearchResults(null);
      return;
    }
    try {
      setSearchResults(await api.searchMessages(term));
    } catch (caught) {
      setError(String(caught));
    }
  }

  async function saveMessageEdit() {
    if (!editingMessage) return;
    try {
      const updated = await hubRef.current?.invoke("EditMessage", editingMessage.id, editingMessage.body.trim());
      if (updated) {
        setMessages((current) =>
          current.map((message) => (message.id === updated.id ? updated : message)),
        );
      }
      setEditingMessage(null);
    } catch (caught) {
      setError(String(caught));
    }
  }

  async function deleteMessage(messageId: string) {
    if (!window.confirm(t("confirmDeleteMessage"))) return;
    try {
      await hubRef.current?.invoke("DeleteMessage", messageId);
    } catch (caught) {
      setError(String(caught));
    }
  }

  function notifyTyping() {
    if (!activeIdRef.current) return;
    const now = Date.now();
    if (now - lastTypingSent.current < 2500) return;
    lastTypingSent.current = now;
    void hubRef.current?.invoke("Typing", activeIdRef.current).catch(() => {});
  }

  async function bootstrap() {
    try {
      const connection = connectHub({
        onMessage: (message) => messageHandlerRef.current(message),
        onTyping: (payload) => {
          if (payload.conversationId !== activeIdRef.current) return;
          setTypingUser(payload.userId);
          if (typingTimer.current) window.clearTimeout(typingTimer.current);
          typingTimer.current = window.setTimeout(() => setTypingUser(null), 4000);
        },
        onMessageEdited: (updated) => {
          setMessages((current) =>
            current.map((message) => (message.id === updated.id ? updated : message)),
          );
        },
        onMessageDeleted: (payload) => {
          setMessages((current) =>
            current.filter((message) => message.id !== payload.messageId),
          );
          void refreshConversations();
        },
        onRead: (payload) => {
          // Our own read marker is not interesting; the peer's is.
          if (payload.userId !== user?.id) {
            setPeerRead((current) => ({
              ...current,
              [payload.conversationId]: Math.max(current[payload.conversationId] ?? 0, payload.seq),
            }));
          }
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

  const settingsModal = settingsOpen ? (
    <div className="modal-backdrop" onClick={() => setSettingsOpen(false)}>
      <div className="modal" onClick={(event) => event.stopPropagation()}>
        <h2>{t("settings")}</h2>

        <div className="field">
          <label>{t("theme")}</label>
          <div className="seg">
            {(["system", "light", "dark"] as Theme[]).map((value) => (
              <button
                key={value}
                className={theme === value ? "active" : ""}
                onClick={() => setTheme(value)}
              >
                {t(
                  value === "system" ? "themeSystem" : value === "light" ? "themeLight" : "themeDark",
                )}
              </button>
            ))}
          </div>
        </div>

        <div className="field">
          <label>{t("language")}</label>
          <div className="seg">
            {LANGUAGES.map((item) => (
              <button
                key={item.id}
                className={lang === item.id ? "active" : ""}
                onClick={() => setLang(item.id)}
              >
                {item.label}
              </button>
            ))}
          </div>
        </div>

        <footer>
          <button onClick={() => setSettingsOpen(false)}>{t("close")}</button>
        </footer>
      </div>
    </div>
  ) : null;

  if (!user) {
    return (
      <div className="auth">
        <form className="auth-card" onSubmit={submitAuth}>
          <div className="auth-brand">
            <span className="mark">C</span>
            <div>
              <h1>my_chat</h1>
              <div className="sub">{t("tagline")}</div>
            </div>
            <button
              type="button"
              className="ghost icon-btn"
              onClick={() => setSettingsOpen(true)}
              title={t("settings")}
            >
              <IconSettings width={16} height={16} />
            </button>
          </div>

          <div className="mode">
            <button
              type="button"
              className={mode === "login" ? "active" : ""}
              onClick={() => setMode("login")}
            >
              {t("signIn")}
            </button>
            <button
              type="button"
              className={mode === "register" ? "active" : ""}
              onClick={() => setMode("register")}
            >
              {t("createAccount")}
            </button>
          </div>

          <label>
            {t("handle")}
            <input
              value={handle}
              onChange={(event) => setHandle(event.target.value)}
              placeholder="alice"
              autoComplete="username"
            />
          </label>

          {mode === "register" ? (
            <label>
              {t("displayName")}
              <input
                value={displayName}
                onChange={(event) => setDisplayName(event.target.value)}
                placeholder="Alice"
              />
            </label>
          ) : null}

          <label>
            {t("password")}
            <input
              type="password"
              value={password}
              onChange={(event) => setPassword(event.target.value)}
              placeholder={t("passwordHint")}
              autoComplete={mode === "login" ? "current-password" : "new-password"}
            />
          </label>

          {error ? <div className="error">{error}</div> : null}

          <button className="primary" type="submit">
            {mode === "login" ? t("signIn") : t("createAccount")}
          </button>
        </form>
        {settingsModal}
      </div>
    );
  }

  const active = conversations.find((conversation) => conversation.id === activeId) ?? null;
  const activeTitle =
    active?.title ?? (active?.peerHandle ? `@${active.peerHandle}` : t("conversation"));

  let lastDay = "";

  const navItems: Array<{ id: View; label: string; icon: ReactElement }> = [
    { id: "chats", label: t("navChats"), icon: <IconChat /> },
    { id: "square", label: t("navSquare"), icon: <IconGlobe /> },
    { id: "moments", label: t("navMoments"), icon: <IconSpark /> },
    { id: "friends", label: t("navFriends"), icon: <IconUsers /> },
    { id: "me", label: t("navMe"), icon: <IconUser /> },
  ];

  return (
    <div className={`shell ${view === "chats" ? "with-sidebar" : ""}`}>
      <nav className="rail">
        <div className="rail-mark">C</div>
        {navItems.map((item) => (
          <button
            key={item.id}
            className={view === item.id ? "active" : ""}
            title={item.label}
            onClick={() => setView(item.id)}
          >
            {item.icon}
          </button>
        ))}
        <div className="rail-spacer" />
        <button title={t("settings")} onClick={() => setSettingsOpen(true)}>
          <IconSettings width={16} height={16} />
        </button>
      </nav>

      {view === "chats" ? (
      <aside className="sidebar">
        <div className="me">
          <Avatar id={user.id} label={user.displayName} />
          <div className="meta">
            <strong>{user.displayName}</strong>
            <span className="handle">@{user.handle}</span>
          </div>
          <button className="ghost" onClick={() => void logout()}>
            {t("signOut")}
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
          <button onClick={() => void startChat()} title={t("startChat")}>
            <IconChat width={14} height={14} />
          </button>
          <button className="ghost" onClick={() => void addFriend()}>
            {t("add")}
          </button>
        </div>

        <div className="new-chat group-create">
          <input
            value={groupTitle}
            onChange={(event) => setGroupTitle(event.target.value)}
            placeholder={t("newGroup")}
          />
          <input
            value={groupHandles}
            onChange={(event) => setGroupHandles(event.target.value)}
            placeholder={t("membersPlaceholder")}
          />
          <button className="ghost" onClick={() => void createGroup()}>
            {t("create")}
          </button>
        </div>

        {requests.length > 0 ? (
          <div className="requests">
            <div className="requests-title">{t("friendRequests")}</div>
            {requests.map((request) => (
              <div className="request" key={request.id}>
                <Avatar id={request.fromUserId} label={request.fromHandle} small />
                <span className="title">@{request.fromHandle}</span>
                <div className="request-actions">
                  <button onClick={() => void respondToRequest(request.id, true)}>
                    {t("accept")}
                  </button>
                  <button
                    className="ghost"
                    onClick={() => void respondToRequest(request.id, false)}
                  >
                    ✕
                  </button>
                </div>
              </div>
            ))}
          </div>
        ) : null}

        <form
          className="message-search"
          onSubmit={(event) => {
            event.preventDefault();
            void runSearch();
          }}
        >
          <input
            value={searchTerm}
            onChange={(event) => {
              setSearchTerm(event.target.value);
              if (event.target.value.trim().length < 2) setSearchResults(null);
            }}
            placeholder={t("searchMessages")}
          />
          {searchResults ? (
            <button type="button" className="ghost" onClick={() => { setSearchResults(null); setSearchTerm(""); }}>
              ×
            </button>
          ) : null}
        </form>

        {searchResults ? (
          <div className="search-results">
            {searchResults.length === 0 ? (
              <div className="empty small">{t("searchMessagesEmpty")}</div>
            ) : (
              searchResults.map((hit) => (
                <button
                  key={hit.messageId}
                  className="search-hit"
                  onClick={() => {
                    setSearchResults(null);
                    setSearchTerm("");
                    setHighlightId(hit.messageId);
                    void openConversation(hit.conversationId);
                  }}
                >
                  <span className="title">{hit.conversationLabel}</span>
                  <span className="snippet">{hit.body}</span>
                  <span className="meta">@{hit.senderHandle}</span>
                </button>
              ))
            )}
          </div>
        ) : (
        <div className="conversations">
          {conversations.length === 0 ? (
            <div className="empty">
              <IconChat />
              <span>{t("noConversations")}</span>
            </div>
          ) : (
            conversations.map((conversation) => {
              const isActive = conversation.id === activeId;
              const unread = isActive
                ? 0
                : Math.max(0, conversation.lastSeq - conversation.lastReadSeq);
              const title =
                conversation.title ??
                (conversation.peerHandle ? `@${conversation.peerHandle}` : t("conversation"));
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
                      {conversation.kind === "group" ? t("group") : t("direct")} · seq{" "}
                      {conversation.lastSeq}
                    </span>
                  </span>
                  {unread > 0 ? <em className="unread">{unread}</em> : null}
                </button>
              );
            })
          )}
        </div>
        )}
      </aside>
      ) : null}

      {view !== "chats" ? (
        view === "square" ? (
          <SquareView t={t} currentUserId={user.id} onError={setError} />
        ) : view === "moments" ? (
          <MomentsView t={t} currentUserId={user.id} onError={setError} />
        ) : view === "friends" ? (
          <FriendsView t={t} onChat={(id) => void chatWith(id)} onError={setError} />
        ) : (
          <ProfileView
            t={t}
            user={user}
            onError={setError}
            onProfileSaved={(name) => setUser({ ...user, displayName: name })}
          />
        )
      ) : null}

      {view === "chats" ? (
      <main className="chat">
        <header>
          <Avatar id={active?.id ?? "none"} label={activeTitle} />
          <div className="who">
            <strong>{activeTitle}</strong>
            <div className="sub">
              <span className={`dot ${hubState === "connected" ? "online" : ""}`} />
              {typingUser ? t("typing") : t(hubState)}
              {online.length > 0 ? ` · ${t("online", { count: online.length })}` : ""}
            </div>
          </div>
          {active?.kind === "group" ? (
            <button
              className="ghost small"
              onClick={() => {
                const next = !showMembers;
                setShowMembers(next);
                if (next && activeId) void refreshMembers(activeId);
              }}
            >
              <IconUsers width={14} height={14} />
              {t("members")}
              {members.length > 0 ? ` ${members.length}` : ""}
            </button>
          ) : null}
          {error ? <span className="error inline">{error}</span> : null}
        </header>

        {showMembers && active?.kind === "group" ? (
          <div className="members-panel">
            <header>
              <strong>{t("members")}</strong>
              <button className="ghost" onClick={() => setShowMembers(false)}>
                ×
              </button>
            </header>
            <ul>
              {members.map((member) => {
                const me = members.find((entry) => entry.userId === user.id);
                const canManage = me?.role === "owner" || me?.role === "admin";
                return (
                  <li key={member.userId}>
                    <Avatar id={member.userId} label={member.displayName} small />
                    <span className="who">
                      <strong>{member.displayName}</strong>
                      <span className="handle">@{member.handle}</span>
                    </span>
                    <span className="role">
                      {t(
                        member.role === "owner"
                          ? "roleOwner"
                          : member.role === "admin"
                            ? "roleAdmin"
                            : "roleMember",
                      )}
                    </span>
                    {canManage && member.role !== "owner" && member.userId !== user.id ? (
                      <>
                        {me?.role === "owner" ? (
                          <button
                            className="ghost small"
                            onClick={() =>
                              void setMemberRole(
                                member.userId,
                                member.role === "admin" ? "member" : "admin",
                              )
                            }
                          >
                            {member.role === "admin" ? t("removeAdmin") : t("makeAdmin")}
                          </button>
                        ) : null}
                        <button className="ghost small" onClick={() => void removeMember(member.userId)}>
                          {t("removeMember")}
                        </button>
                      </>
                    ) : null}
                  </li>
                );
              })}
            </ul>
            {(() => {
              const me = members.find((entry) => entry.userId === user.id);
              const canManage = me?.role === "owner" || me?.role === "admin";
              return canManage ? (
                <div className="members-add">
                  <input
                    value={memberHandle}
                    onChange={(event) => setMemberHandle(event.target.value)}
                    placeholder={t("memberPlaceholder")}
                    onKeyDown={(event) => {
                      if (event.key === "Enter") void addMember();
                    }}
                  />
                  <button className="primary" onClick={() => void addMember()}>
                    {t("addMember")}
                  </button>
                </div>
              ) : null;
            })()}
          </div>
        ) : null}

        <div className="messages" ref={listRef}>
          {messages.length === 0 ? (
            <div className="empty">
              <IconChat />
              <span>{t("noMessages")}</span>
            </div>
          ) : (
            messages.map((message) => {
              const day = new Date(message.createdAt).toDateString();
              const showDay = day !== lastDay;
              lastDay = day;
              const mine = message.senderId === user.id;
              return (
                <Fragment key={message.id}>
                  {showDay ? (
                    <div className="day">{dayLabel(message.createdAt, t)}</div>
                  ) : null}
                  <div
                    className={`msg ${mine ? "mine" : ""} ${highlightId === message.id ? "highlight" : ""}`}
                  >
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
                          src={withBase(`/api/attachments/${message.attachmentId}`)}
                          alt={message.body ?? "image"}
                        />
                      ) : message.kind === "file" && message.attachmentId ? (
                        <a
                          className="attachment-file"
                          href={withBase(`/api/attachments/${message.attachmentId}`)}
                          target="_blank"
                          rel="noreferrer"
                        >
                          {message.body}
                        </a>
                      ) : editingMessage?.id === message.id ? (
                        <div className="edit-message">
                          <textarea
                            value={editingMessage.body}
                            onChange={(event) =>
                              setEditingMessage({ id: message.id, body: event.target.value })
                            }
                          />
                          <div className="edit-actions">
                            <button className="ghost small" onClick={() => setEditingMessage(null)}>
                              {t("cancel")}
                            </button>
                            <button
                              className="primary small"
                              disabled={editingMessage.body.trim().length === 0}
                              onClick={() => void saveMessageEdit()}
                            >
                              {t("save")}
                            </button>
                          </div>
                        </div>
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
                        {message.editedAt ? <span className="edited"> · {t("edited")}</span> : null}
                        {mine && message.kind === "text" ? (
                          <button
                            className="edit-message-button"
                            title={t("editMessage")}
                            onClick={() => setEditingMessage({ id: message.id, body: message.body ?? "" })}
                          >
                            ✎
                          </button>
                        ) : null}
                        {mine ? (
                          <button
                            className="delete-message"
                            title={t("deleteMessage")}
                            onClick={() => void deleteMessage(message.id)}
                          >
                            ×
                          </button>
                        ) : null}
                        {active?.kind === "direct" && mine && message.id === messages[messages.length - 1]?.id ? (
                          <span className="read-state">
                            {" · "}
                            {(peerRead[message.conversationId] ?? 0) >= message.seq
                              ? t("readByPeer")
                              : t("sentNotRead")}
                          </span>
                        ) : null}
                      </div>
                    </div>
                  </div>
                </Fragment>
              );
            })
          )}
        </div>

        <footer>
          <label className="icon-btn attach" title={t("attach")}>
            <IconPaperclip />
            <input type="file" onChange={(event) => void attach(event)} disabled={!active} />
          </label>
          <textarea
            value={draft}
            onChange={(event) => {
              setDraft(event.target.value);
              if (event.target.value.trim().length > 0) notifyTyping();
            }}
            placeholder={active ? t("writeMessage") : t("pickFirst")}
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
            title={t("send")}
          >
            <IconSend />
          </button>
        </footer>
      </main>
      ) : null}

      {settingsModal}
    </div>
  );
}
