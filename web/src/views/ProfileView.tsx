import { useEffect, useState } from "react";
import { api } from "../api";
import { IconEmpty } from "../Icons";
import { Avatar } from "../components/Avatar";
import type { Translate } from "../i18n";
import type { PostView, ProfileView, UserDto } from "../types";

interface Props {
  t: Translate;
  user: UserDto;
  onError: (message: string) => void;
  onProfileSaved: (displayName: string) => void;
}

export function ProfileView({ t, user, onError, onProfileSaved }: Props) {
  const [profile, setProfile] = useState<ProfileView | null>(null);
  const [posts, setPosts] = useState<PostView[]>([]);
  const [editing, setEditing] = useState(false);
  const [displayName, setDisplayName] = useState(user.displayName);
  const [bio, setBio] = useState("");
  const [saved, setSaved] = useState(false);

  async function load() {
    try {
      const [loadedProfile, loadedPosts] = await Promise.all([
        api.profile(user.handle),
        api.userPosts(user.handle),
      ]);
      setProfile(loadedProfile);
      setPosts(loadedPosts);
      setBio(loadedProfile.bio ?? "");
      setDisplayName(loadedProfile.displayName);
    } catch (error) {
      onError(String(error));
    }
  }

  useEffect(() => {
    void load();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [user.handle]);

  const save = async () => {
    try {
      const updated = await api.updateProfile(displayName.trim(), bio);
      setSaved(true);
      setEditing(false);
      onProfileSaved(updated.displayName);
      await load();
      setTimeout(() => setSaved(false), 2000);
    } catch (error) {
      onError(String(error));
    }
  };

  return (
    <section className="page">
      <div className="page-header">
        <div>
          <h1>{t("navMe")}</h1>
          <p>{t("editProfile")}</p>
        </div>
        <button className="ghost" onClick={() => setEditing((value) => !value)}>
          {t("editProfile")}
        </button>
      </div>

      <div className="page-body">
        <div className="profile-card">
          <Avatar id={user.id} label={profile?.displayName ?? user.displayName} />
          <div className="profile-main">
            <strong>{profile?.displayName ?? user.displayName}</strong>
            <span className="handle">@{user.handle}</span>
            {profile?.bio ? <p className="bio">{profile.bio}</p> : null}
            {profile ? (
              <span className="joined">
                {t("joined", { date: new Date(profile.createdAt).toLocaleDateString() })}
              </span>
            ) : null}
          </div>
          <div className="profile-stats">
            <div>
              <strong>{profile?.friends ?? 0}</strong>
              <span>{t("statsFriends")}</span>
            </div>
            <div>
              <strong>{profile?.posts ?? 0}</strong>
              <span>{t("statsPosts")}</span>
            </div>
            <div>
              <strong>{profile?.conversations ?? 0}</strong>
              <span>{t("statsConversations")}</span>
            </div>
          </div>
        </div>

        {editing ? (
          <div className="edit-card">
            <label>
              {t("displayNameLabel")}
              <input value={displayName} onChange={(event) => setDisplayName(event.target.value)} />
            </label>
            <label>
              {t("bioLabel")}
              <input
                value={bio}
                onChange={(event) => setBio(event.target.value)}
                placeholder={t("bioPlaceholder")}
                maxLength={280}
              />
            </label>
            <div className="edit-actions">
              {saved ? <span className="saved">{t("saved")}</span> : null}
              <button className="primary" onClick={() => void save()}>
                {t("save")}
              </button>
            </div>
          </div>
        ) : null}

        <h2 className="section-title">{t("myPosts")}</h2>
        {posts.length === 0 ? (
          <div className="empty">
            <IconEmpty />
            <span>{t("noPosts")}</span>
          </div>
        ) : (
          <div className="post-list">
            {posts.map((post) => (
              <article className="post compact" key={post.id}>
                <div className="post-main">
                  <header>
                    <time>{new Date(post.createdAt).toLocaleString()}</time>
                    {post.visibility === "friends" ? (
                      <span className="tag">{t("visibilityFriends")}</span>
                    ) : null}
                  </header>
                  <p className="post-body">{post.body}</p>
                  {post.likeCount > 0 ? <span className="hint">♥ {post.likeCount}</span> : null}
                </div>
              </article>
            ))}
          </div>
        )}
      </div>
    </section>
  );
}
