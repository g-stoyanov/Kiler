import { describe, expect, it } from 'vitest';
import type { Mark, MarkedFile } from './api.ts';
import { markLines } from './marks.ts';
import { texts } from './texts.ts';

const t = texts.marks;

describe('markLines (M4.19a)', () => {
  it('words each reason, in the order of the marks', () => {
    const marks: Mark[] = [
      { reason: 'invalid', invalid: 'The member level is missing.' },
      { reason: 'olderSealed' },
      { reason: 'ownerUnknown' },
      { reason: 'changedOutside', outside: 'outOfOrder', lastGood: 3 },
      { reason: 'changedOutside', outside: 'gone', lastGood: null },
    ];

    expect(markLines(marks, 'levels')).toEqual([
      t.invalid('The member level is missing.'),
      t.olderSealed,
      t.ownerUnknown,
      `${t.outside.outOfOrder} ${t.lastGood(3)}`,
      t.outside.gone,
    ]);
  });

  it('says of a user file that is not sealed that its rights do not count, and of another file that it was changed', () => {
    expect(markLines([{ reason: 'notSealed' }], 'user')).toEqual([t.notSealedUser]);
    expect(markLines([{ reason: 'notSealed' }], 'template')).toEqual([t.notSealed]);
  });

  it.each<[MarkedFile, string]>([
    ['user', t.ownerNotUser('demo.reader')],
    ['record', t.ownerNotAuthor('demo.reader')],
    ['stash', t.ownerNotAuthor('demo.reader')],
    ['levels', t.ownerNotAdmin('demo.reader')],
    ['settings', t.ownerNotAdmin('demo.reader')],
    ['template', t.ownerNotAdmin('demo.reader')],
  ])('names the owner of a %s and says who else may save it', (file, line) => {
    expect(markLines([{ reason: 'ownerNotAllowed', owner: 'demo.reader' }], file)).toEqual([line]);
  });

  it('says that the owner of a record is not an editor now', () => {
    expect(markLines([{ reason: 'ownerNotEditor', owner: 'demo.reader' }], 'record')).toEqual([
      t.ownerNotEditor('demo.reader'),
    ]);
  });

  it('makes the two marks of one owner one line, at the place of the first', () => {
    const marks: Mark[] = [
      { reason: 'ownerNotEditor', owner: 'demo.reader' },
      { reason: 'changedOutside', outside: 'editedInPlace', lastGood: 2 },
      { reason: 'ownerNotAllowed', owner: 'demo.reader' },
    ];

    expect(markLines(marks, 'record')).toEqual([
      t.ownerNotAuthorNorEditor('demo.reader'),
      `${t.outside.editedInPlace} ${t.lastGood(2)}`,
    ]);
  });

  it('keeps the two marks of two owners apart', () => {
    const marks: Mark[] = [
      { reason: 'ownerNotAllowed', owner: 'demo.reader' },
      { reason: 'ownerNotEditor', owner: 'demo.other' },
    ];

    expect(markLines(marks, 'stash')).toEqual([t.ownerNotAuthor('demo.reader'), t.ownerNotEditor('demo.other')]);
  });

  it('says of an entry of the audit who made its file, by the account of the entry (M4.19b)', () => {
    expect(
      markLines([{ reason: 'ownerNotAllowed', owner: 'demo.reader' }, { reason: 'ownerUnknown' }], 'audit'),
    ).toEqual([t.ownerNotAccount('demo.reader'), t.ownerUnknown]);
  });

  it('gives no line without marks', () => {
    expect(markLines([], 'record')).toEqual([]);
  });
});
