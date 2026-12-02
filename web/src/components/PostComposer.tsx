import { useState } from "react";
import type { Translate } from "../i18n";

interface Props {
  t: Translate;
  withVisibility?: boolean;
  placeholder?: string;
  onPublish: (body: string, visibility: "public" | "friends") => Promise<void>;
}

export function PostComposer({ t, withVisibility, placeholder, onPublish }: Props) {
  const [body, setBody] = useState("");
  const [visibility, setVisibility] = useState<"public" | "friends">("public");
  const [busy, setBusy] = useState(false);

  const submit = async () => {
    const text = body.trim();
    if (!text || busy) return;
    setBusy(true);
    try {
      await onPublish(text, visibility);
      setBody("");
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="composer">
      <textarea
        value={body}
        onChange={(event) => setBody(event.target.value)}
        placeholder={placeholder ?? t("composerPlaceholder")}
        rows={2}
        onKeyDown={(event) => {
          if (event.key === "Enter" && (event.ctrlKey || event.metaKey)) {
            event.preventDefault();
            void submit();
          }
        }}
      />
      <div className="composer-bar">
        {withVisibility ? (
          <div className="seg small">
            <button
              className={visibility === "public" ? "active" : ""}
              onClick={() => setVisibility("public")}
            >
              {t("visibilityPublic")}
            </button>
            <button
              className={visibility === "friends" ? "active" : ""}
              onClick={() => setVisibility("friends")}
            >
              {t("visibilityFriends")}
            </button>
          </div>
        ) : (
          <span className="hint">{t("squareHint")}</span>
        )}
        <button className="primary" onClick={() => void submit()} disabled={busy || !body.trim()}>
          {t("publish")}
        </button>
      </div>
    </div>
  );
}
