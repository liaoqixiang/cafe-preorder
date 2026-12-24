import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { ApiError, api } from '../api/client.ts';
import type { StaffMe } from '../api/types.ts';
import { SiteHeader } from '../customer/SiteHeader.tsx';
import { Board } from './Board.tsx';

type Session = { state: 'checking' } | { state: 'signed-out' } | { state: 'error' } | { state: 'signed-in'; me: StaffMe };

export function StaffPage() {
  const [session, setSession] = useState<Session>({ state: 'checking' });

  const check = useCallback(async () => {
    setSession({ state: 'checking' });
    try {
      setSession({ state: 'signed-in', me: await api.me() });
    } catch (e) {
      setSession(e instanceof ApiError && e.kind === 'http' && e.problem.status === 401 ? { state: 'signed-out' } : { state: 'error' });
    }
  }, []);

  useEffect(() => {
    void check();
  }, [check]);

  useEffect(() => {
    document.title = session.state === 'signed-in' ? `Orders: ${session.me.shop.name}` : 'Staff sign-in';
  }, [session]);

  if (session.state === 'signed-in') {
    return <Board me={session.me} onSignedOut={() => setSession({ state: 'signed-out' })} />;
  }

  return (
    <>
      <SiteHeader />
      <main className="page" id="main">
        <h1>Staff sign-in</h1>
        {session.state === 'checking' && <p role="status">Checking whether you are signed in…</p>}
        {session.state === 'error' && (
          <>
            <div className="notice notice-error" role="alert">
              We couldn't reach the server. Check the connection and try again.
            </div>
            <button type="button" className="button" onClick={() => void check()}>
              Try again
            </button>
          </>
        )}
        {session.state === 'signed-out' && <SignInForm onSignedIn={(me) => setSession({ state: 'signed-in', me })} />}
      </main>
    </>
  );
}

function SignInForm({ onSignedIn }: { onSignedIn: (me: StaffMe) => void }) {
  const [shopSlug, setShopSlug] = useState('');
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function submit(e: FormEvent) {
    e.preventDefault();
    if (busy) return;
    setBusy(true);
    setError(null);
    try {
      // The password lives only in this form's state and the request body. The session is an httpOnly cookie.
      const me = await api.login({ shopSlug: shopSlug.trim(), email: email.trim(), password });
      setPassword('');
      onSignedIn(me);
    } catch (err) {
      if (err instanceof ApiError && err.code === 'invalid_credentials') setError('The shop, email or password is not right.');
      else if (err instanceof ApiError && err.code === 'validation_failed') setError('Fill in the shop, email and password.');
      else if (err instanceof ApiError && err.kind === 'network') setError("We couldn't reach the server. Try again.");
      else setError('Something went wrong on our side. Please try again.');
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="card" onSubmit={submit} aria-label="Staff sign-in">
      {error && (
        <div className="notice notice-error" role="alert">
          {error}
        </div>
      )}
      <div className="field">
        <label htmlFor="shop-slug">Shop</label>
        <input
          id="shop-slug"
          name="shopSlug"
          autoComplete="organization"
          autoCapitalize="none"
          spellCheck={false}
          required
          aria-describedby="shop-slug-hint"
          value={shopSlug}
          onChange={(e) => setShopSlug(e.target.value)}
        />
        <p className="hint" id="shop-slug-hint">
          The short name in your shop's ordering link, for example demo.
        </p>
      </div>
      <div className="field">
        <label htmlFor="email">Email</label>
        <input id="email" name="email" type="email" autoComplete="username" required value={email} onChange={(e) => setEmail(e.target.value)} />
      </div>
      <div className="field">
        <label htmlFor="password">Password</label>
        <input
          id="password"
          name="password"
          type="password"
          autoComplete="current-password"
          required
          value={password}
          onChange={(e) => setPassword(e.target.value)}
        />
      </div>
      <button type="submit" className="button button-primary button-block" disabled={busy}>
        {busy ? 'Signing in…' : 'Sign in'}
      </button>
    </form>
  );
}
