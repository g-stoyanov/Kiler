import { describe, expect, it, vi } from 'vitest';
import {
  AlertCount,
  alertAbout,
  alertKey,
  alertLink,
  alertsReducer,
  alertTitle,
  newAlertsState,
  putBackOf,
  sealedLine,
  type AlertsState,
} from './alerts.ts';
import type { Alert } from './api.ts';
import { texts } from './texts.ts';

const t = texts.alerts;

function alert(changes: Partial<Alert> = {}): Alert {
  return {
    file: 'record',
    id: 'k3x9q2mf',
    inTrash: false,
    name: 'Payments production database',
    sealed: null,
    marks: [{ reason: 'ownerUnknown' }],
    ...changes,
  };
}

const levels = alert({ file: 'levels', id: null, name: null, sealed: { version: 4, onShare: false } });
const settings = alert({ file: 'settings', id: null, name: null, sealed: { version: 2, onShare: true } });
const template = alert({
  file: 'template',
  id: 'db',
  name: 'Server / database',
  sealed: { version: 1, onShare: false },
});

describe('the file of an alert (M4.19a)', () => {
  it('names each kind of file, by its id when it has no name', () => {
    expect(alertTitle(levels)).toBe(t.files.levels);
    expect(alertTitle(settings)).toBe(t.files.settings);
    expect(alertTitle(alert({ file: 'user', id: 'demo.user', name: 'Demo User' }))).toBe(
      t.files.user('Demo User', 'demo.user'),
    );
    expect(alertTitle(template)).toBe(t.files.template('Server / database', 'db'));
    expect(alertTitle(alert({ file: 'stash', id: 'a1b2c3d4', name: null }))).toBe(t.files.stash(null, 'a1b2c3d4'));
    expect(alertTitle(alert())).toBe(t.files.record('Payments production database', 'k3x9q2mf'));
  });

  it('says what levels.json and settings.json hold, and nothing of the others', () => {
    expect(alertAbout(levels)).toBe(t.files.levelsAbout);
    expect(alertAbout(settings)).toBe(t.files.settingsAbout);
    expect(alertAbout(template)).toBeUndefined();
  });

  it('keys an alert by its kind, its id and the trash', () => {
    expect(alertKey(alert())).not.toBe(alertKey(alert({ inTrash: true })));
    expect(alertKey(levels)).not.toBe(alertKey(settings));
    expect(alertKey(alert({ file: 'stash' }))).not.toBe(alertKey(alert()));
  });
});

describe('alertLink (M4.19a)', () => {
  it.each<[string, Alert, string | undefined]>([
    ['levels.json to the levels', levels, '/levels'],
    ['settings.json nowhere, as it has no screen yet', settings, undefined],
    ['a user to the users', alert({ file: 'user', id: 'demo.user', name: 'Demo User' }), '/users'],
    [
      'a user file that does not fit to the users, which list it',
      alert({ file: 'user', id: 'x', name: null }),
      '/users',
    ],
    [
      'a user file that is gone nowhere',
      alert({
        file: 'user',
        id: 'demo.user',
        name: null,
        marks: [{ reason: 'changedOutside', outside: 'gone', lastGood: 3 }],
      }),
      undefined,
    ],
    ['a template to its records', template, '/?template=db'],
    ['a template without a name nowhere', alert({ ...template, name: null }), undefined],
    ['a stash to the stashes', alert({ file: 'stash', id: 'a1b2c3d4', name: 'Payments' }), '/stashes'],
    [
      'a stash in the trash nowhere',
      alert({ file: 'stash', id: 'a1b2c3d4', name: 'Payments', inTrash: true }),
      undefined,
    ],
    ['a stash that does not fit nowhere', alert({ file: 'stash', id: 'a1b2c3d4', name: null }), undefined],
    ['a record to its page', alert(), '/records/k3x9q2mf'],
    ['a record in the trash to the trash', alert({ inTrash: true }), '/trash'],
    ['a record that does not fit or is gone nowhere', alert({ name: null }), undefined],
  ])('links %s', (_, given, to) => {
    expect(alertLink(given)?.to).toBe(to);
  });

  it('puts the id of a record into the address as one segment', () => {
    expect(alertLink(alert({ id: 'a/b?c' }))?.to).toBe('/records/a%2Fb%3Fc');
  });
});

describe('sealedLine (M4.19a)', () => {
  it('says which sealed version Kiler takes, from the shared folder or from its local copy', () => {
    expect(sealedLine(settings)).toBe(t.sealed.onShare(2));
    expect(sealedLine(levels)).toBe(t.sealed.inCopy(4));
  });

  it('says what a file without a sealed version means, by its kind', () => {
    expect(sealedLine({ ...levels, sealed: null })).toBe(t.sealed.noneLevels);
    expect(sealedLine({ ...settings, sealed: null })).toBe(t.sealed.noneSettings);
    expect(sealedLine({ ...template, sealed: null })).toBe(t.sealed.noneTemplate);
  });

  it('says nothing of a file that has no seal of its own', () => {
    expect(sealedLine(alert())).toBeUndefined();
    expect(sealedLine(alert({ file: 'user', id: 'demo.user' }))).toBeUndefined();
  });
});

describe('putBackOf (M4.19a)', () => {
  it('puts back levels.json, settings.json and a template while their sealed version is not on the shared folder', () => {
    expect(putBackOf(levels)).toEqual({ file: 'levels' });
    expect(putBackOf({ ...settings, sealed: { version: 2, onShare: false } })).toEqual({ file: 'settings' });
    expect(putBackOf(template)).toEqual({ file: 'template', id: 'db' });
  });

  it.each<[string, Alert]>([
    ['the sealed version on the shared folder', settings],
    ['no sealed version', { ...levels, sealed: null }],
    ['a template in the trash', { ...template, inTrash: true }],
    ['a user file', alert({ file: 'user', id: 'demo.user', sealed: { version: 3, onShare: false } })],
    ['a record', alert({ sealed: { version: 3, onShare: false } })],
  ])('offers nothing with %s', (_, given) => {
    expect(putBackOf(given)).toBeUndefined();
  });
});

describe('alertsReducer (M4.19a)', () => {
  const ready: AlertsState = { ...newAlertsState, list: { state: 'ready', alerts: [levels] } };

  it('keeps the last list while it reads again, and leaves a failed read for the new one', () => {
    expect(alertsReducer(ready, { type: 'reading' })).toBe(ready);
    const failed = alertsReducer(ready, { type: 'readFailed', message: 'No.', signInAgain: false });
    expect(alertsReducer(failed, { type: 'reading' }).list).toEqual({ state: 'reading' });
  });

  it('sends one put back at a time, and drops what the last one said', () => {
    const before = { ...ready, done: 'Done.', refusal: { message: 'No.', signInAgain: false } };
    const sending = alertsReducer(before, { type: 'send', key: 'levels::live' });
    expect(sending).toMatchObject({ sending: 'levels::live', done: undefined, refusal: undefined });
    expect(alertsReducer(sending, { type: 'send', key: 'settings::live' })).toBe(sending);
  });

  it('says what the put back did, or why not, and takes no answer without one under way', () => {
    const sending = alertsReducer(ready, { type: 'send', key: 'levels::live' });
    expect(alertsReducer(sending, { type: 'done', message: 'Done.' })).toMatchObject({
      sending: undefined,
      done: 'Done.',
    });
    expect(alertsReducer(sending, { type: 'refused', message: 'No.', signInAgain: true })).toMatchObject({
      sending: undefined,
      refusal: { message: 'No.', signInAgain: true },
    });
    expect(alertsReducer(ready, { type: 'done', message: 'Done.' })).toBe(ready);
    expect(alertsReducer(ready, { type: 'refused', message: 'No.', signInAgain: false })).toBe(ready);
  });

  it('keeps what the put back said over the list that it reads again', () => {
    const done = { ...ready, done: 'Done.' };
    expect(alertsReducer(done, { type: 'read', alerts: [] })).toMatchObject({
      list: { state: 'ready', alerts: [] },
      done: 'Done.',
    });
  });
});

describe('AlertCount (M4.19a)', () => {
  it('tells its listeners of each new number, and only of a new one', () => {
    const count = new AlertCount();
    const listener = vi.fn();
    const stop = count.subscribe(listener);

    count.set(2);
    count.set(2);
    count.set(undefined);
    stop();
    count.set(5);

    expect(listener).toHaveBeenCalledTimes(2);
    expect(count.count).toBe(5);
  });
});
