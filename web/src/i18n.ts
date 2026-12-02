const en = {
  tagline: "SignalR · Postgres · Redis",
  signIn: "Sign in",
  createAccount: "Create account",
  handle: "Handle",
  displayName: "Display name",
  password: "Password",
  passwordHint: "at least 8 characters",
  signOut: "Sign out",

  startChat: "Start a direct chat",
  addFriend: "Add friend",
  add: "Add",
  newGroup: "New group",
  membersPlaceholder: "@a, @b",
  create: "Create",
  friendRequests: "Friend requests",
  accept: "Accept",

  noConversations: "No conversations yet.",
  group: "group",
  direct: "direct",
  conversation: "Conversation",
  pickConversation: "Pick a conversation",
  today: "Today",
  yesterday: "Yesterday",
  noMessages: "No messages yet. Say hi.",
  writeMessage: "Write a message…",
  pickFirst: "Pick a conversation first",
  attach: "Attach a file",
  send: "Send",

  settings: "Settings",
  theme: "Theme",
  language: "Language",
  themeSystem: "System",
  themeLight: "Light",
  themeDark: "Dark",
  close: "Close",

  connecting: "connecting",
  connected: "connected",
  reconnecting: "reconnecting",
  disconnected: "disconnected",
  online: "{count} online",
};

const zhTW: typeof en = {
  tagline: "SignalR · Postgres · Redis",
  signIn: "登入",
  createAccount: "註冊帳號",
  handle: "帳號",
  displayName: "顯示名稱",
  password: "密碼",
  passwordHint: "至少 8 個字元",
  signOut: "登出",

  startChat: "開啟一對一對話",
  addFriend: "加好友",
  add: "加入",
  newGroup: "新群組",
  membersPlaceholder: "@a, @b",
  create: "建立",
  friendRequests: "好友邀請",
  accept: "接受",

  noConversations: "尚無對話。",
  group: "群組",
  direct: "一對一",
  conversation: "對話",
  pickConversation: "選擇一個對話",
  today: "今天",
  yesterday: "昨天",
  noMessages: "尚無訊息，打聲招呼吧。",
  writeMessage: "輸入訊息…",
  pickFirst: "請先選擇一個對話",
  attach: "附加檔案",
  send: "送出",

  settings: "設定",
  theme: "主題",
  language: "語言",
  themeSystem: "跟隨系統",
  themeLight: "淺色",
  themeDark: "深色",
  close: "關閉",

  connecting: "連線中",
  connected: "已連線",
  reconnecting: "重新連線中",
  disconnected: "已斷線",
  online: "{count} 人在線",
};

const zhCN: typeof en = {
  tagline: "SignalR · Postgres · Redis",
  signIn: "登录",
  createAccount: "注册账号",
  handle: "账号",
  displayName: "显示名称",
  password: "密码",
  passwordHint: "至少 8 个字符",
  signOut: "退出",

  startChat: "打开一对一对话",
  addFriend: "加好友",
  add: "添加",
  newGroup: "新建群组",
  membersPlaceholder: "@a, @b",
  create: "创建",
  friendRequests: "好友请求",
  accept: "接受",

  noConversations: "还没有对话。",
  group: "群组",
  direct: "一对一",
  conversation: "对话",
  pickConversation: "选择一个对话",
  today: "今天",
  yesterday: "昨天",
  noMessages: "还没有消息，打个招呼吧。",
  writeMessage: "输入消息…",
  pickFirst: "请先选择一个对话",
  attach: "添加附件",
  send: "发送",

  settings: "设置",
  theme: "主题",
  language: "语言",
  themeSystem: "跟随系统",
  themeLight: "浅色",
  themeDark: "深色",
  close: "关闭",

  connecting: "连接中",
  connected: "已连接",
  reconnecting: "重新连接中",
  disconnected: "已断开",
  online: "{count} 人在线",
};

export type Lang = "zh-TW" | "zh-CN" | "en";
export type TranslateKey = keyof typeof en;

export const LANGUAGES: Array<{ id: Lang; label: string }> = [
  { id: "zh-TW", label: "繁體中文" },
  { id: "zh-CN", label: "简体中文" },
  { id: "en", label: "English" },
];

const dictionaries: Record<Lang, typeof en> = { "zh-TW": zhTW, "zh-CN": zhCN, en };

export type Translate = (key: TranslateKey, vars?: Record<string, string | number>) => string;

export function translator(lang: Lang): Translate {
  const dictionary = dictionaries[lang] ?? en;
  return (key, vars) => {
    let text: string = dictionary[key] ?? en[key] ?? key;
    if (vars) {
      for (const [name, value] of Object.entries(vars)) {
        text = text.replaceAll(`{${name}}`, String(value));
      }
    }
    return text;
  };
}

export function detectLang(): Lang {
  const stored = localStorage.getItem("mychat:lang");
  if (stored === "zh-TW" || stored === "zh-CN" || stored === "en") {
    return stored;
  }
  const browser = navigator.language.toLowerCase();
  if (browser.startsWith("zh")) {
    return /-(tw|hk|mo)/.test(browser) ? "zh-TW" : "zh-CN";
  }
  return "en";
}
