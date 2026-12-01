import type { ConversationDto, FriendRequestView, MessageDto, UserDto } from "./types";

async function request<T>(path: string, init: RequestInit = {}): Promise<T> {
  const response = await fetch(path, {
    credentials: "include",
    ...init,
    headers: {
      "Content-Type": "application/json",
      ...(init.headers ?? {}),
    },
  });

  if (!response.ok) {
    throw new Error(`${response.status} ${response.statusText}`);
  }
  if (response.status === 204) {
    return undefined as T;
  }
  return (await response.json()) as T;
}

export const api = {
  me: () => request<UserDto>("/api/auth/me"),
  login: (handle: string, password: string) =>
    request<UserDto>("/api/auth/login", {
      method: "POST",
      body: JSON.stringify({ handle, password }),
    }),
  register: (handle: string, displayName: string, password: string) =>
    request<UserDto>("/api/auth/register", {
      method: "POST",
      body: JSON.stringify({ handle, displayName, password }),
    }),
  logout: () => request<void>("/api/auth/logout", { method: "POST" }),
  conversations: () => request<ConversationDto[]>("/api/conversations"),
  userByHandle: (handle: string) =>
    request<UserDto>(`/api/users/${encodeURIComponent(handle)}`),
  createDirect: (otherUserId: string) =>
    request<ConversationDto>("/api/conversations/direct", {
      method: "POST",
      body: JSON.stringify({ otherUserId }),
    }),
  messages: (conversationId: string, sinceSeq = 0) =>
    request<MessageDto[]>(
      `/api/conversations/${conversationId}/messages?sinceSeq=${sinceSeq}&limit=200`,
    ),
  friendRequests: () => request<FriendRequestView[]>("/api/friends/requests"),
  sendFriendRequest: (handle: string) =>
    request<FriendRequestView>("/api/friends/requests", {
      method: "POST",
      body: JSON.stringify({ handle }),
    }),
  acceptFriendRequest: (id: string) =>
    request<FriendRequestView>(`/api/friends/requests/${id}/accept`, { method: "POST" }),
  rejectFriendRequest: (id: string) =>
    request<FriendRequestView>(`/api/friends/requests/${id}/reject`, { method: "POST" }),
  markRead: (conversationId: string, seq: number) =>
    request<{ lastReadSeq: number }>(`/api/conversations/${conversationId}/read`, {
      method: "POST",
      body: JSON.stringify({ seq }),
    }),
};
