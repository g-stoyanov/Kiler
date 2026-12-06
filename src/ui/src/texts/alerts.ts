/**
 * The texts of a mark (M4.19a, docs/api.md, "Mark"), which `texts.ts` gives as `texts.marks`: the Alerts screen shows
 * them, and the users screen, the record page and the audit screen too (M4.19b). The owner is the owner of the file in
 * Windows, whoever saved it last through Kiler, as an edit in place keeps it.
 */
export const marks = {
  invalid: (reason: string) => `Cannot be read: ${reason}`,
  notSealedUser:
    'Not sealed by an admin: the rights in it do not count, and the user can only read. A new temporary password seals it.',
  notSealed: 'Not sealed by an admin: someone changed it outside Kiler.',
  olderSealed: 'An older version that an admin sealed, such as one copied back from the history.',
  ownerNotAdmin: (owner: string) => `Saved by ${owner}, who is not an admin now.`,
  ownerNotUser: (owner: string) => `Saved by ${owner}, who is neither this user nor an admin now.`,
  ownerNotAuthor: (owner: string) =>
    `Saved by ${owner}, who is neither the author of its last change nor an admin now.`,
  ownerNotEditor: (owner: string) => `Saved by ${owner}, who is not an editor now.`,
  ownerNotAuthorNorEditor: (owner: string) =>
    `Saved by ${owner}, who is neither the author of its last change nor an editor now.`,
  ownerNotAccount: (owner: string) => `Its file was made by ${owner}, not by this account.`,
  ownerUnknown: 'Saved by an owner that is not the account of a user, or that cannot be read.',
  outside: {
    gone: 'Deleted outside Kiler, not to the trash.',
    damaged: 'Damaged outside Kiler.',
    editedInPlace: 'Edited in place outside Kiler.',
    outOfOrder: 'Replaced outside Kiler with a version out of order, such as a copy put back by hand.',
  },
  lastGood: (version: number) => `The local copy keeps its last good version, ${version}.`,
} as const;

/** The texts of the Alerts screen (M4.19a), which `texts.ts` gives as `texts.alerts`. */
export const alerts = {
  link: (count: number | undefined) => (count === undefined ? 'Alerts' : `Alerts (${count})`),
  title: 'Alerts',
  intro:
    'The files of the team that someone changed outside Kiler, or that someone who may not saved, each with the reasons. The list follows each change of the data.',
  reading: 'Reading the alerts…',
  none: 'No file needs a look.',
  file: 'File',
  reasons: 'Why',
  actions: 'Actions',
  inTrash: 'In the trash',
  files: {
    levels: 'levels.json',
    levelsAbout: 'The levels, with the checks of their keys and the recovery set.',
    settings: 'settings.json',
    settingsAbout: 'The general settings: the guest mode and the automatic lock.',
    user: (name: string | null, account: string) => (name === null ? `User ${account}` : `User ${name} (${account})`),
    template: (name: string | null, id: string) => (name === null ? `Template ${id}` : `Template “${name}”`),
    stash: (name: string | null, id: string) => (name === null ? `Stash ${id}` : `Stash “${name}”`),
    record: (name: string | null, id: string) => (name === null ? `Record ${id}` : `Record “${name}”`),
  },
  links: {
    levels: 'Levels',
    users: 'Users',
    records: 'Its records',
    stashes: 'Stashes',
    record: 'Open the record',
    trash: 'Trash',
  },
  sealed: {
    onShare: (version: number) => `The shared folder has the version that an admin sealed last, ${version}.`,
    inCopy: (version: number) =>
      `Kiler takes version ${version}, which an admin sealed, from its local copy, as the shared folder has another. Put it back, so that every Kiler takes it.`,
    noneLevels:
      'Neither the shared folder nor this Kiler has a version that an admin sealed, so no one can sign in. Copy a sealed version back from the history in the shared folder by hand.',
    noneSettings:
      'Neither the shared folder nor this Kiler has a version that an admin sealed, so Kiler takes it as it is, with the lock after 30 minutes.',
    noneTemplate:
      'Neither the shared folder nor this Kiler has a version that an admin sealed, so its records are read, but no new record or edit takes it.',
  },
  putBack: 'Put back the sealed version',
  puttingBack: 'Putting back…',
  putBackDone: (file: string, version: number) =>
    `${file} is put back: the shared folder has its sealed version again, as version ${version}.`,
} as const;
