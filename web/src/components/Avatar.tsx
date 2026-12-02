function hueOf(value: string): number {
  return [...value].reduce((acc, character) => (acc * 31 + character.charCodeAt(0)) % 360, 7);
}

export function Avatar({
  id,
  label,
  small,
}: {
  id: string;
  label: string;
  small?: boolean;
}) {
  const hue = hueOf(id);
  const initials = label.replace(/^@/, "").slice(0, 2).toUpperCase() || "?";
  return (
    <span
      className={`avatar ${small ? "sm" : ""}`}
      style={{
        background: `linear-gradient(145deg, hsl(${hue} 62% 54%), hsl(${(hue + 40) % 360} 62% 42%))`,
      }}
    >
      {initials}
    </span>
  );
}
