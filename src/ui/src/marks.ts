import type { Mark, MarkedFile } from './api.ts';
import { texts } from './texts.ts';

/**
 * What the marks are of: a file of the alerts, or an entry of the audit, whose `ownerNotAllowed` names who made the file
 * of the entries when it is not the account of the entry, not one who is not an admin now (docs/api.md, "Mark"; M4.19b).
 */
export type MarksOf = MarkedFile | 'audit';

/**
 * The lines of the marks of a file (docs/api.md, "Mark"), each a sentence for an admin, in the order that Kiler gives
 * them (M4.19a). A mark by the owner says what the owner is not now, by the kind of the file, as Kiler cannot tell when a
 * right was taken (decided by the user in M4.18). The two marks by the owner of a record or a stash, `ownerNotAllowed`
 * and `ownerNotEditor`, are one line at the place of the first, as they name the same owner (M4.18b).
 */
export function markLines(marks: readonly Mark[], file: MarksOf): string[] {
  const t = texts.marks;
  const notAllowed = ownerOf(marks, 'ownerNotAllowed');
  const both = notAllowed !== undefined && notAllowed === ownerOf(marks, 'ownerNotEditor');
  let merged = false;
  const lines: string[] = [];
  for (const mark of marks) {
    switch (mark.reason) {
      case 'invalid':
        lines.push(t.invalid(mark.invalid));
        break;
      case 'notSealed':
        lines.push(file === 'user' ? t.notSealedUser : t.notSealed);
        break;
      case 'olderSealed':
        lines.push(t.olderSealed);
        break;
      case 'ownerNotAllowed':
      case 'ownerNotEditor':
        if (!both) {
          lines.push(
            mark.reason === 'ownerNotAllowed' ? ownerNotAllowed(mark.owner, file) : t.ownerNotEditor(mark.owner),
          );
        } else if (!merged) {
          lines.push(t.ownerNotAuthorNorEditor(mark.owner));
          merged = true;
        }

        break;
      case 'ownerUnknown':
        lines.push(t.ownerUnknown);
        break;
      case 'changedOutside':
        lines.push(
          mark.lastGood === null ? t.outside[mark.outside] : `${t.outside[mark.outside]} ${t.lastGood(mark.lastGood)}`,
        );
        break;
    }
  }

  return lines;
}

/** The owner that the first mark of `reason` names, if any. */
function ownerOf(marks: readonly Mark[], reason: 'ownerNotAllowed' | 'ownerNotEditor'): string | undefined {
  for (const mark of marks) {
    if ((mark.reason === 'ownerNotAllowed' || mark.reason === 'ownerNotEditor') && mark.reason === reason) {
      return mark.owner;
    }
  }

  return undefined;
}

/** Who else than an admin now may save the file: its user, the author of the last change of a record or a stash, or none. */
function ownerNotAllowed(owner: string, file: MarksOf): string {
  const t = texts.marks;
  switch (file) {
    case 'user':
      return t.ownerNotUser(owner);
    case 'record':
    case 'stash':
      return t.ownerNotAuthor(owner);
    case 'levels':
    case 'settings':
    case 'template':
      return t.ownerNotAdmin(owner);
    case 'audit':
      return t.ownerNotAccount(owner);
  }
}
