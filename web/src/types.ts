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
