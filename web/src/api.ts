import type {
  MessageSearchHit,
  AttachmentDto,
  ConversationDto,
  FriendRequestView,
  FriendView,
  MemberView,
  MessageDto,
  PostView,
  ProfileView,
  UserDto,
} from "./types";

// Vite rewrites import.meta.env.BASE_URL from the VITE_BASE build arg, so the
// same bundle works at "/" (dev) and at "/chat/" behind the shared nginx.
const BASE = import.meta.env.BASE_URL.replace(/\/$/, "");

/** Prefix an API path with the deployment base ("/chat/api/..." in production). */
export const withBase = (path: string): string => `${BASE}${path}`;

async function request<T>(path: string, init: RequestInit = {}): Promise<T> {
  const response = await fetch(withBase(path), {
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
  createGroup: (title: string, memberIds: string[]) =>
    request<ConversationDto>("/api/conversations/group", {
      method: "POST",
      body: JSON.stringify({ title, memberIds }),
    }),
  searchMessages: (q: string, limit = 20) =>
    request<MessageSearchHit[]>(`/api/conversations/messages/search?q=${encodeURIComponent(q)}&limit=${limit}`),
  members: (conversationId: string) =>
    request<MemberView[]>(`/api/conversations/${conversationId}/members`),
  addMember: (conversationId: string, userId: string) =>
    request<void>(`/api/conversations/${conversationId}/members`, {
      method: "POST",
      body: JSON.stringify({ userId }),
    }),
  setMemberRole: (conversationId: string, userId: string, role: "admin" | "member") =>
    request<void>(`/api/conversations/${conversationId}/members/${userId}/role`, {
      method: "POST",
      body: JSON.stringify({ role }),
    }),
  removeMember: (conversationId: string, userId: string) =>
    request<void>(`/api/conversations/${conversationId}/members/${userId}`, {
      method: "DELETE",
    }),
  uploadAttachment: async (file: File) => {
    const form = new FormData();
    form.append("file", file);
    const response = await fetch(withBase("/api/attachments"), {
      method: "POST",
      credentials: "include",
      body: form,
    });
    if (!response.ok) {
      throw new Error(`${response.status} ${response.statusText}`);
    }
    return (await response.json()) as AttachmentDto;
  },
  friends: () => request<FriendView[]>("/api/friends"),
  square: () => request<PostView[]>("/api/posts/square?limit=40"),
  feed: () => request<PostView[]>("/api/posts/feed?limit=40"),
  userPosts: (handle: string) =>
    request<PostView[]>(`/api/posts/user/${encodeURIComponent(handle)}?limit=40`),
  createPost: (body: string, visibility: "public" | "friends", attachmentId?: string) =>
    request<PostView>("/api/posts", {
      method: "POST",
      body: JSON.stringify({ body, visibility, attachmentId: attachmentId ?? null }),
    }),
  setLike: (postId: string, liked: boolean) =>
    request<void>(`/api/posts/${postId}/like`, { method: liked ? "POST" : "DELETE" }),
  deletePost: (postId: string) =>
    request<void>(`/api/posts/${postId}`, { method: "DELETE" }),
  profile: (handle: string) =>
    request<ProfileView>(`/api/users/${encodeURIComponent(handle)}/profile`),
  updateProfile: (displayName: string, bio: string) =>
    request<{ id: string; handle: string; displayName: string; bio: string | null }>("/api/me", {
      method: "PATCH",
      body: JSON.stringify({ displayName, bio }),
    }),
  markRead: (conversationId: string, seq: number) =>
    request<{ lastReadSeq: number }>(`/api/conversations/${conversationId}/read`, {
      method: "POST",
      body: JSON.stringify({ seq }),
    }),
};
