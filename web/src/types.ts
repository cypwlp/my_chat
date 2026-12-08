export interface UserDto {
  id: string;
  handle: string;
  displayName: string;
}

export type MessageKind = "text" | "image" | "file" | "system";

export interface MessageDto {
  id: string;
  conversationId: string;
  seq: number;
  senderId: string;
  body: string | null;
  createdAt: string;
  kind: MessageKind;
  attachmentId: string | null;
  senderHandle: string | null;
  editedAt?: string | null;
}

export interface AttachmentDto {
  id: string;
  fileName: string;
  mime: string;
  bytes: number;
}

export interface MemberView {
  userId: string;
  handle: string;
  displayName: string;
  role: string;
  joinedAt: string;
}

export interface ConversationDto {
  id: string;
  kind: string;
  title: string | null;
  lastSeq: number;
  lastReadSeq: number;
  peerReadSeq?: number;
  peerHandle?: string | null;
  peerDisplayName?: string | null;
}

export interface FriendRequestView {
  id: string;
  fromUserId: string;
  fromHandle: string;
  fromDisplayName: string;
  createdAt: string;
}

export interface PostView {
  id: string;
  authorId: string;
  authorHandle: string;
  authorDisplayName: string;
  body: string;
  visibility: "public" | "friends";
  attachmentId: string | null;
  createdAt: string;
  likeCount: number;
  likedByMe: boolean;
}

export interface FriendView {
  userId: string;
  handle: string;
  displayName: string;
  friendsSince: string;
  online: boolean;
}

export interface ProfileView {
  userId: string;
  handle: string;
  displayName: string;
  bio: string | null;
  createdAt: string;
  friends: number;
  posts: number;
  conversations: number;
}

export interface MessageSearchHit {
  messageId: string;
  conversationId: string;
  conversationLabel: string;
  conversationKind: "direct" | "group";
  seq: number;
  senderHandle: string;
  body: string | null;
  createdAt: string;
}
