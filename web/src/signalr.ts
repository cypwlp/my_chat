import { HubConnectionBuilder, LogLevel, type HubConnection } from "@microsoft/signalr";
import { withBase } from "./api";
import type { MessageDto } from "./types";

export type HubState = "connecting" | "connected" | "reconnecting" | "disconnected";

interface Handlers {
  onMessage: (message: MessageDto) => void;
  onRead: (payload: { conversationId: string; userId: string; seq: number }) => void;
  onMessageDeleted: (payload: { conversationId: string; messageId: string; seq: number }) => void;
  onMessageEdited: (message: MessageDto) => void;
  onTyping: (payload: { conversationId: string; userId: string }) => void;
  onState: (state: HubState) => void;
  onReconnected: () => void;
  onFriendRequest: () => void;
  onConversationUpdated: () => void;
  onPresence: (userId: string, online: boolean) => void;
}

export function connectHub(handlers: Handlers): HubConnection {
  const connection = new HubConnectionBuilder()
    .withUrl(withBase("/hubs/chat"))
    .withAutomaticReconnect([0, 1000, 2000, 5000, 10000])
    .configureLogging(LogLevel.Warning)
    .build();

  connection.on("message", handlers.onMessage);
  connection.on("read", handlers.onRead);
  connection.on("messageDeleted", handlers.onMessageDeleted);
  connection.on("messageEdited", handlers.onMessageEdited);
  connection.on("typing", handlers.onTyping);
  connection.on("friendRequest", handlers.onFriendRequest);
  connection.on("conversationUpdated", handlers.onConversationUpdated);
  connection.on("presence", (payload: { userId: string; online: boolean }) =>
    handlers.onPresence(payload.userId, payload.online),
  );
  connection.onreconnecting(() => handlers.onState("reconnecting"));
  connection.onreconnected(() => {
    handlers.onState("connected");
    handlers.onReconnected();
  });
  connection.onclose(() => handlers.onState("disconnected"));

  return connection;
}
