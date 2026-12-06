import { useSyncExternalStore } from 'react';
import type { Alert, PutBackFile } from './api.ts';
import { browsePath } from './browse.ts';
import { recordPath } from './fields.ts';
import { texts } from './texts.ts';

/** An alert by its file, as one key: the kind, the id, and the trash. */
export function alertKey(alert: Alert): string {
  return `${alert.file}:${alert.id ?? ''}:${alert.inTrash ? 'trash' : 'live'}`;
}

/** The file of an alert as the screen names it: `levels.json`, or the kind and the name, or the id without a name. */
export function alertTitle(alert: Alert): string {
  const t = texts.alerts.files;
  const id = alert.id ?? '';
  switch (alert.file) {
    case 'levels':
      return t.levels;
    case 'settings':
      return t.settings;
    case 'user':
      return t.user(alert.name, id);
    case 'template':
      return t.template(alert.name, id);
    case 'stash':
      return t.stash(alert.name, id);
    case 'record':
      return t.record(alert.name, id);
  }
}

/** What `levels.json` and `settings.json` hold, as their names do not say it; undefined for the other files. */
export function alertAbout(alert: Alert): string | undefined {
  switch (alert.file) {
    case 'levels':
      return texts.alerts.files.levelsAbout;
    case 'settings':
      return texts.alerts.files.settingsAbout;
    default:
      return undefined;
  }
}

/** A link of an alert to where the page shows its file. */
export interface AlertLink {
  to: string;
  text: string;
}

/**
 * Where the page shows the file of an alert, or undefined when it shows it nowhere (M4.19a): the levels screen; the users
 * screen, which lists a user file also when it does not fit, but not one that is gone; the records of a template on the
 * main view, as a template has no screen before PLAN section 10, item 9; the stash screen for a live stash; and the page
 * of a record, or the trash for a record there. A template, a stash or a record without a name does not fit or is gone,
 * so no page has it: such a record is 404, and such a stash is in no list (M4.18b). `settings.json` has no screen before
 * item 11.
 */
export function alertLink(alert: Alert): AlertLink | undefined {
  const t = texts.alerts.links;
  if (alert.file === 'levels') {
    return { to: '/levels', text: t.levels };
  }

  if (alert.file === 'settings' || alert.id === null) {
    return undefined;
  }

  if (alert.file === 'user') {
    const gone = alert.marks.some((mark) => mark.reason === 'changedOutside' && mark.outside === 'gone');
    return gone ? undefined : { to: '/users', text: t.users };
  }

  if (alert.name === null) {
    return undefined;
  }

  switch (alert.file) {
    case 'template':
      return { to: browsePath({ template: alert.id }), text: t.records };
    case 'stash':
      return alert.inTrash ? undefined : { to: '/stashes', text: t.stashes };
    case 'record':
      return alert.inTrash ? { to: '/trash', text: t.trash } : { to: recordPath(alert.id), text: t.record };
  }
}

/**
 * What Kiler takes of `levels.json`, `settings.json` or a template (M4.16a, M4.16b): the version that an admin sealed
 * last, from the shared folder or from the local copy, or, without one, the file as it is, with what that means for the
 * team. Undefined for the other files.
 */
export function sealedLine(alert: Alert): string | undefined {
  const t = texts.alerts.sealed;
  if (alert.file !== 'levels' && alert.file !== 'settings' && alert.file !== 'template') {
    return undefined;
  }

  if (alert.sealed !== null) {
    return alert.sealed.onShare ? t.onShare(alert.sealed.version) : t.inCopy(alert.sealed.version);
  }

  switch (alert.file) {
    case 'levels':
      return t.noneLevels;
    case 'settings':
      return t.noneSettings;
    case 'template':
      return t.noneTemplate;
  }
}

/**
 * The put back of an alert (M4.16c), while Kiler takes a sealed version that is not the file on the shared folder: of
 * `levels.json`, `settings.json` or a template, never of one in the trash. Undefined while there is nothing to put back.
 */
export function putBackOf(alert: Alert): PutBackFile | undefined {
  if (alert.sealed === null || alert.sealed.onShare || alert.inTrash) {
    return undefined;
  }

  switch (alert.file) {
    case 'levels':
    case 'settings':
      return { file: alert.file };
    case 'template':
      return alert.id === null ? undefined : { file: 'template', id: alert.id };
    default:
      return undefined;
  }
}

/**
 * The Alerts screen: the list, the put back under way by the key of its alert, and what the last put back did or why
 * not. A put back reads the list again, as its answer is only the version written.
 */
export interface AlertsState {
  list:
    | { state: 'reading' }
    | { state: 'ready'; alerts: Alert[] }
    | { state: 'failed'; message: string; signInAgain: boolean };
  sending: string | undefined;
  refusal: { message: string; signInAgain: boolean } | undefined;
  done: string | undefined;
}

export type AlertsAction =
  | { type: 'reading' }
  | { type: 'read'; alerts: Alert[] }
  | { type: 'readFailed'; message: string; signInAgain: boolean }
  | { type: 'send'; key: string }
  | { type: 'refused'; message: string; signInAgain: boolean }
  | { type: 'done'; message: string };

export const newAlertsState: AlertsState = {
  list: { state: 'reading' },
  sending: undefined,
  refusal: undefined,
  done: undefined,
};

export function alertsReducer(state: AlertsState, action: AlertsAction): AlertsState {
  switch (action.type) {
    case 'reading':
      // A list that is read again keeps the last one on the screen, and what the last put back said.
      return state.list.state === 'failed' ? { ...state, list: { state: 'reading' } } : state;
    case 'read':
      return { ...state, list: { state: 'ready', alerts: action.alerts } };
    case 'readFailed':
      return { ...state, list: { state: 'failed', message: action.message, signInAgain: action.signInAgain } };
    case 'send':
      return state.sending === undefined
        ? { ...state, sending: action.key, refusal: undefined, done: undefined }
        : state;
    case 'refused':
      return state.sending === undefined
        ? state
        : {
            ...state,
            sending: undefined,
            refusal: { message: action.message, signInAgain: action.signInAgain },
          };
    case 'done':
      return state.sending === undefined ? state : { ...state, sending: undefined, done: action.message };
  }
}

/**
 * The number of the alerts of "Alerts (n)" in the header of an admin (M4.19a): the header reads it when it shows and at
 * each `changed` event, and the Alerts screen sets it at each of its own reads, so the two agree after a put back, which
 * gives no event of its own until the next load (docs/api.md, "The changes of other users"). Undefined until a read
 * gives it, and after one fails.
 */
export class AlertCount {
  #count: number | undefined = undefined;
  readonly #listeners = new Set<() => void>();

  get count(): number | undefined {
    return this.#count;
  }

  set(count: number | undefined): void {
    if (count === this.#count) {
      return;
    }

    this.#count = count;
    for (const listener of this.#listeners) {
      listener();
    }
  }

  /** Calls the listener at each new number. Returns the function that stops the calls. */
  subscribe(listener: () => void): () => void {
    this.#listeners.add(listener);
    return () => this.#listeners.delete(listener);
  }
}

/** The number of the alerts of this page. */
export const alertCount = new AlertCount();

const subscribe = (listener: () => void) => alertCount.subscribe(listener);
const count = () => alertCount.count;

export function useAlertCount(): number | undefined {
  return useSyncExternalStore(subscribe, count);
}
