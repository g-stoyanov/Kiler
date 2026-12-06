/** The sentences of the marks of a file (M4.19b), as the users screen, the record page and the audit screen show them. */
export function MarkLines({ lines }: { lines: readonly string[] }) {
  if (lines.length === 0) {
    return null;
  }

  return (
    <ul className="mark-lines">
      {lines.map((line, index) => (
        // The lines of one file do not move: they come in the order of its marks.
        <li key={index}>{line}</li>
      ))}
    </ul>
  );
}
