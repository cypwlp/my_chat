export interface UserDto {
  id: string;
  handle: string;
  displayName: string;
}

export interface MessageDto {
  id: string;
  conversationId: string;
  seq: number;
  senderId: string;
  body: string | null;
  createdAt: string;
}

export interface ConversationDto {
  id: string;
  kind: string;
  title: string | null;
  lastSeq: number;
  lastReadSeq: number;
}

export interface FriendRequestView {
  id: string;
  fromUserId: string;
  fromHandle: string;
  fromDisplayName: string;
  createdAt: string;
}
