import { useEffect, useState } from "react";
import { api } from "../api";
import { IconEmpty } from "../Icons";
import { Avatar } from "../components/Avatar";
import type { Translate } from "../i18n";
import type { FriendView } from "../types";

interface Props {
  t: Translate;
  onChat: (userId: string) => void;
  onError: (message: string) => void;
}

export function FriendsView({ t, onChat, onError }: Props) {
  const [friends, setFriends] = useState<FriendView[]>([]);
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    void (async () => {
      try {
        setFriends(await api.friends());
      } catch (error) {
        onError(String(error));
      } finally {
        setLoading(false);
      }
    })();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  return (
    <section className="page">
      <div className="page-header">
        <div>
          <h1>{t("navFriends")}</h1>
          <p>{t("friendsHint")}</p>
        </div>
        <span className="count">{friends.length}</span>
      </div>

      <div className="page-body">
        {loading ? null : friends.length === 0 ? (
          <div className="empty">
            <IconEmpty />
            <span>{t("noFriends")}</span>
          </div>
        ) : (
          <ul className="friend-list">
            {friends.map((friend) => (
              <li key={friend.userId}>
                <Avatar id={friend.userId} label={friend.displayName} />
                <span className="who">
                  <strong>{friend.displayName}</strong>
                  <span className="handle">@{friend.handle}</span>
                </span>
                <span className={`status ${friend.online ? "online" : ""}`}>
                  <span className={`dot ${friend.online ? "online" : ""}`} />
                  {friend.online ? t("connected") : t("offline")}
                </span>
                <button className="primary" onClick={() => onChat(friend.userId)}>
                  {t("chatWith")}
                </button>
              </li>
            ))}
          </ul>
        )}
      </div>
    </section>
  );
}
