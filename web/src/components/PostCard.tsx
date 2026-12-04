import { Avatar } from "./Avatar";
import { withBase } from "../api";
import { IconHeart } from "../Icons";
import type { Translate } from "../i18n";
import type { PostView } from "../types";

interface Props {
  post: PostView;
  currentUserId: string;
  t: Translate;
  onLike: (post: PostView) => void;
  onDelete: (post: PostView) => void;
}

export function PostCard({ post, currentUserId, t, onLike, onDelete }: Props) {
  const mine = post.authorId === currentUserId;

  return (
    <article className="post">
      <Avatar id={post.authorId} label={post.authorDisplayName} />
      <div className="post-main">
        <header>
          <strong>{post.authorDisplayName}</strong>
          <span className="handle">@{post.authorHandle}</span>
          <span className="sep">·</span>
          <time>{new Date(post.createdAt).toLocaleString()}</time>
          {post.visibility === "friends" ? (
            <span className="tag">{t("visibilityFriends")}</span>
          ) : null}
        </header>

        {post.body ? <p className="post-body">{post.body}</p> : null}
        {post.attachmentId ? (
          <img className="post-image" src={withBase(`/api/attachments/${post.attachmentId}`)} alt="" />
        ) : null}

        <footer>
          <button
            className={`like ${post.likedByMe ? "on" : ""}`}
            onClick={() => onLike(post)}
            title={t("like")}
          >
            <IconHeart width={14} height={14} />
            {post.likeCount > 0 ? post.likeCount : null}
          </button>
          {mine ? (
            <button className="ghost small" onClick={() => onDelete(post)}>
              {t("delete")}
            </button>
          ) : null}
        </footer>
      </div>
    </article>
  );
}
