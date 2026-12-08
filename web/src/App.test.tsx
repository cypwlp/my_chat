import { act, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, expect, it, vi } from "vitest";
import App from "./App";
import { api } from "./api";
import { connectHub } from "./signalr";

vi.mock("./api", () => ({
  api: {
    me: vi.fn(),
    login: vi.fn(),
    register: vi.fn(),
    logout: vi.fn(),
    conversations: vi.fn(),
    userByHandle: vi.fn(),
    createDirect: vi.fn(),
    messages: vi.fn(),
    markRead: vi.fn(),
    friendRequests: vi.fn(),
    sendFriendRequest: vi.fn(),
    acceptFriendRequest: vi.fn(),
    rejectFriendRequest: vi.fn(),
    searchMessages: vi.fn(),
  },
}));

const hubState = vi.hoisted(() => ({ handlers: null as null | Record<string, (payload: unknown) => void> }));

const invoke = vi.fn(async () => ({ id: "m1", seq: 1 }));
const start = vi.fn(async () => {});
const stop = vi.fn(async () => {});

vi.mock("./signalr", () => ({
  connectHub: vi.fn((handlers: Record<string, (payload: unknown) => void>) => {
    hubState.handlers = handlers;
    return { start, stop, invoke, on: vi.fn() };
  }),
}));

const apiMock = vi.mocked(api);
const connectMock = vi.mocked(connectHub);

beforeEach(() => {
  vi.clearAllMocks();
  localStorage.clear();
  apiMock.conversations.mockResolvedValue([
    { id: "c1", kind: "direct", title: "Direct · c1", lastSeq: 1, lastReadSeq: 0 },
  ]);
  apiMock.messages.mockResolvedValue([
    {
      id: "m1",
      conversationId: "c1",
      seq: 1,
      senderId: "u2",
      body: "hello there",
      createdAt: new Date().toISOString(),
      kind: "text",
      attachmentId: null,
      senderHandle: "bob",
    },
  ]);
  apiMock.markRead.mockResolvedValue({ lastReadSeq: 1 });
  apiMock.friendRequests.mockResolvedValue([]);
});

it("shows the sign-in form when there is no session", async () => {
  apiMock.me.mockRejectedValue(new Error("401"));

  render(<App />);

  // "Sign in" labels both the mode tab and the submit button.
  expect((await screen.findAllByRole("button", { name: "Sign in" })).length).toBeGreaterThan(0);
  expect(screen.getByPlaceholderText("alice")).toBeInTheDocument();
});

it("loads conversations after sign-in and sends through the hub", async () => {
  apiMock.me.mockResolvedValue({ id: "u1", handle: "alice", displayName: "Alice" });

  render(<App />);

  // The active conversation title appears in the sidebar and in the header.
  expect((await screen.findAllByText("Direct · c1")).length).toBeGreaterThan(0);
  expect(await screen.findByText("hello there")).toBeInTheDocument();
  expect(connectMock).toHaveBeenCalledOnce();

  const composer = screen.getByPlaceholderText("Write a message…");
  await userEvent.type(composer, "hi back");
  await userEvent.click(screen.getByRole("button", { name: "Send" }));

  await waitFor(() =>
    expect(invoke).toHaveBeenCalledWith(
      "SendMessage",
      "c1",
      expect.any(String),
      "hi back",
    ),
  );
});

it("lists incoming friend requests and accepts them", async () => {
  apiMock.me.mockResolvedValue({ id: "u1", handle: "alice", displayName: "Alice" });
  apiMock.friendRequests
    .mockResolvedValueOnce([
      {
        id: "r1",
        fromUserId: "u2",
        fromHandle: "bob",
        fromDisplayName: "Bob",
        createdAt: new Date().toISOString(),
      },
    ])
    .mockResolvedValue([]);
  apiMock.acceptFriendRequest.mockResolvedValue({
    id: "r1",
    fromUserId: "u2",
    fromHandle: "bob",
    fromDisplayName: "Bob",
    createdAt: new Date().toISOString(),
  });

  render(<App />);

  expect(await screen.findByText("@bob")).toBeInTheDocument();
  await userEvent.click(screen.getByRole("button", { name: "Accept" }));

  await waitFor(() => expect(apiMock.acceptFriendRequest).toHaveBeenCalledWith("r1"));
  await waitFor(() => expect(screen.queryByText("@bob")).not.toBeInTheDocument());
});

it("searches messages and jumps to the hit", async () => {
  apiMock.me.mockResolvedValue({ id: "u1", handle: "alice", displayName: "Alice" });
  apiMock.searchMessages.mockResolvedValue([
    {
      messageId: "m9",
      conversationId: "c1",
      conversationLabel: "Bob",
      conversationKind: "direct",
      seq: 9,
      senderHandle: "bob",
      body: "deployment checklist",
      createdAt: new Date().toISOString(),
    },
  ]);

  render(<App />);
  await screen.findByText("hello there");

  await userEvent.type(screen.getByPlaceholderText("Search messages"), "deploy{Enter}");

  const hit = await screen.findByText("deployment checklist");
  await userEvent.click(hit);

  await waitFor(() => expect(apiMock.searchMessages).toHaveBeenCalledWith("deploy"));
  await waitFor(() => expect(apiMock.messages).toHaveBeenCalledWith("c1", 0));
});

it("shows when the other side is typing", async () => {
  apiMock.me.mockResolvedValue({ id: "u1", handle: "alice", displayName: "Alice" });

  render(<App />);
  await screen.findByText("hello there");

  act(() => {
    hubState.handlers?.onTyping({ conversationId: "c1", userId: "u2" });
  });

  expect(await screen.findByText("typing…")).toBeInTheDocument();
});

it("edits a message through the hub", async () => {
  apiMock.me.mockResolvedValue({ id: "u1", handle: "alice", displayName: "Alice" });
  apiMock.messages.mockResolvedValue([
    {
      id: "m1",
      conversationId: "c1",
      seq: 1,
      senderId: "u1",
      body: "hello there",
      createdAt: new Date().toISOString(),
      kind: "text",
      attachmentId: null,
      senderHandle: "alice",
    },
  ]);
  const edited = {
    id: "m1",
    conversationId: "c1",
    seq: 1,
    senderId: "u1",
    body: "hello again",
    createdAt: new Date().toISOString(),
    kind: "text" as const,
    attachmentId: null,
    senderHandle: "alice",
    editedAt: new Date().toISOString(),
  };
  invoke.mockImplementation(((method: string) =>
    Promise.resolve(method === "EditMessage" ? edited : { id: "m1", seq: 1 })
  ) as unknown as typeof invoke);

  render(<App />);
  await screen.findByText("hello there");

  await userEvent.click(screen.getByTitle("Edit message"));
  const box = document.querySelector(".edit-message textarea") as HTMLTextAreaElement;
  await userEvent.clear(box);
  await userEvent.type(box, "hello again");
  await userEvent.click(screen.getByRole("button", { name: "Save" }));

  await waitFor(() => expect(invoke).toHaveBeenCalledWith("EditMessage", "m1", "hello again"));
  expect(await screen.findByText("hello again")).toBeInTheDocument();
});
