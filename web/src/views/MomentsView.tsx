import { useEffect, useState } from "react";
import { api } from "../api";
import { IconEmpty } from "../Icons";
import type { Translate } from "../i18n";
import type { PostView } from "../types";
import { PostCard } from "../components/PostCard";
import { PostComposer } from "../components/PostComposer";

interface Props {
  t: Translate;
  currentUserId: string;
  onError: (message: string) => void;
}

export function MomentsView({ t, currentUserId, onError }: Props) {
  const [posts, setPosts] = useState<PostView[]>([]);
  const [loading, setLoading] = useState(true);

  async function load() {
    try {
      setPosts(await api.feed());
    } catch (error) {
      onError(String(error));
    } finally {
      setLoading(false);
    }
  }

  useEffect(() => {
    void load();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const publish = async (body: string, visibility: "public" | "friends") => {
    try {
      await api.createPost(body, visibility);
      await load();
    } catch (error) {
      onError(String(error));
    }
  };

  const like = async (post: PostView) => {
    try {
      await api.setLike(post.id, !post.likedByMe);
      await load();
    } catch (error) {
      onError(String(error));
    }
  };

  const remove = async (post: PostView) => {
    if (!window.confirm(t("confirmDeletePost"))) return;
    try {
      await api.deletePost(post.id);
      await load();
    } catch (error) {
      onError(String(error));
    }
  };

  return (
    <section className="page">
      <div className="page-header">
        <div>
          <h1>{t("navMoments")}</h1>
          <p>{t("momentsHint")}</p>
        </div>
      </div>

      <div className="page-body">
        <PostComposer t={t} withVisibility onPublish={publish} />

        {loading ? null : posts.length === 0 ? (
          <div className="empty">
            <IconEmpty />
            <span>{t("noPosts")}</span>
          </div>
        ) : (
          <div className="post-list">
            {posts.map((post) => (
              <PostCard
                key={post.id}
                post={post}
                currentUserId={currentUserId}
                t={t}
                onLike={(item) => void like(item)}
                onDelete={(item) => void remove(item)}
              />
            ))}
          </div>
        )}
      </div>
    </section>
  );
}
