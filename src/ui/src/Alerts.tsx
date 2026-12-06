import { useEffect, useReducer, useState } from 'react';
import { Link } from 'react-router';
import { getAlerts, messageOf, putBack, type Alert, type PutBackFile } from './api.ts';
import { afterAdminRefusal } from './admin.ts';
import { AdminRefusal } from './AdminRefusal.tsx';
import {
  alertAbout,
  alertCount,
  alertKey,
  alertLink,
  alertsReducer,
  alertTitle,
  newAlertsState,
  putBackOf,
  sealedLine,
} from './alerts.ts';
import './Alerts.css';
import { useChanges } from './changes.ts';
import { markLines } from './marks.ts';
import { useSessionStore } from './session.ts';
import { texts } from './texts.ts';

/**
 * The files that an admin should look at, at `/alerts` (M4.19a, decided by the user in M4.18): each with the reasons of
 * its marks, a link to where the page shows it, and "Put back the sealed version" while Kiler takes a sealed version of
 * `levels.json`, `settings.json` or a template that is not on the shared folder. The list is read again at each change of
 * the data, as the marks follow the files, and after a put back or its refusal; each read gives the header its count.
 */
export function Alerts() {
  const store = useSessionStore();
  const changes = useChanges();
  const [state, dispatch] = useReducer(alertsReducer, newAlertsState);
  // A new value reads the list again; the last list shows meanwhile.
  const [round, setRound] = useState(0);
  const readAgain = () => {
    dispatch({ type: 'reading' });
    setRound((value) => value + 1);
  };

  useEffect(() => {
    const abort = new AbortController();
    getAlerts(abort.signal).then(
      (answer) => {
        if (!abort.signal.aborted) {
          dispatch({ type: 'read', alerts: answer.alerts });
          alertCount.set(answer.count);
        }
      },
      // As on the other admin screens, a refused read only says why.
      (error: unknown) => {
        if (!abort.signal.aborted) {
          const signInAgain = afterAdminRefusal(error) === 'signInAgain';
          dispatch({ type: 'readFailed', message: messageOf(error), signInAgain });
        }
      },
    );
    return () => abort.abort();
  }, [changes, round]);

  const sendPutBack = (alert: Alert, of: PutBackFile) => {
    if (state.sending !== undefined) {
      return;
    }

    dispatch({ type: 'send', key: alertKey(alert) });
    putBack(of).then(
      (version) => {
        dispatch({ type: 'done', message: texts.alerts.putBackDone(alertTitle(alert), version) });
        readAgain();
      },
      (error: unknown) => {
        const after = afterAdminRefusal(error);
        dispatch({ type: 'refused', message: messageOf(error), signInAgain: after === 'signInAgain' });
        if (after === 'readSession') {
          store.reload();
        } else if (after === 'readList') {
          readAgain();
        }
      },
    );
  };

  const t = texts.alerts;
  const list = state.list;
  if (list.state === 'reading') {
    return <p className="muted">{t.reading}</p>;
  }

  if (list.state === 'failed') {
    return (
      <section className="card stack">
        <h1>{t.title}</h1>
        <AdminRefusal message={list.message} signInAgain={list.signInAgain} />
        <div>
          <button type="button" onClick={readAgain}>
            {texts.admin.tryAgain}
          </button>
        </div>
      </section>
    );
  }

  return (
    <section className="card card-wide stack">
      <h1>{t.title}</h1>
      <p className="muted">{t.intro}</p>
      {state.done !== undefined && (
        <p className="banner banner-ok" role="status">
          {state.done}
        </p>
      )}
      {state.refusal !== undefined && (
        <AdminRefusal message={state.refusal.message} signInAgain={state.refusal.signInAgain} />
      )}
      <AlertTable alerts={list.alerts} sending={state.sending} onPutBack={sendPutBack} />
    </section>
  );
}

function AlertTable({
  alerts,
  sending,
  onPutBack,
}: {
  alerts: Alert[];
  sending: string | undefined;
  onPutBack: (alert: Alert, of: PutBackFile) => void;
}) {
  const t = texts.alerts;
  if (alerts.length === 0) {
    return <p className="muted">{t.none}</p>;
  }

  return (
    <div className="table-frame">
      <table className="table alerts-table">
        <thead>
          <tr>
            <th scope="col">{t.file}</th>
            <th scope="col">{t.reasons}</th>
            <th scope="col">
              <span className="visually-hidden">{t.actions}</span>
            </th>
          </tr>
        </thead>
        <tbody>
          {alerts.map((alert) => {
            const key = alertKey(alert);
            const title = alertTitle(alert);
            const about = alertAbout(alert);
            const sealed = sealedLine(alert);
            const link = alertLink(alert);
            const of = putBackOf(alert);
            return (
              <tr key={key} className={key === sending ? 'chosen' : undefined}>
                <th scope="row">
                  <span className="alerts-file">{title}</span>
                  {about !== undefined && <span className="alerts-about muted">{about}</span>}
                  {alert.inTrash && (
                    <span className="marks">
                      <span className="mark">{t.inTrash}</span>
                    </span>
                  )}
                </th>
                <td>
                  <ul className="alerts-reasons">
                    {markLines(alert.marks, alert.file).map((line, index) => (
                      // The lines of one file do not move: they come in the order of its marks.
                      <li key={index}>{line}</li>
                    ))}
                    {sealed !== undefined && <li>{sealed}</li>}
                  </ul>
                </td>
                <td>
                  <div className="buttons">
                    {link !== undefined && (
                      <Link className="button" to={link.to}>
                        {link.text}
                        <span className="visually-hidden">: {title}</span>
                      </Link>
                    )}
                    {of !== undefined && (
                      <button type="button" disabled={sending !== undefined} onClick={() => onPutBack(alert, of)}>
                        {key === sending ? t.puttingBack : t.putBack}
                        <span className="visually-hidden">: {title}</span>
                      </button>
                    )}
                  </div>
                </td>
              </tr>
            );
          })}
        </tbody>
      </table>
    </div>
  );
}
