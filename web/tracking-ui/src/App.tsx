import { useEffect, useState, type FormEvent } from "react";
import { ApiError, login, myOrders, register, type OrderSummary, type Session } from "./api";
import { OrderMap } from "./OrderMap";
import { useTracking } from "./useTracking";

export function App() {
  // Kept in memory only: a page reload signs you out, but no token sits in storage for an XSS bug to read.
  const [session, setSession] = useState<Session | null>(null);
  const [tracking, setTracking] = useState<string | null>(null);

  if (!session) return <SignIn onSignedIn={setSession} />;

  return (
    <main className="shell">
      <header className="topbar">
        <h1>Order tracking</h1>
        <button className="link" onClick={() => setSession(null)}>Sign out</button>
      </header>
      {tracking ? (
        <TrackOrder orderId={tracking} token={session.accessToken} onBack={() => setTracking(null)} />
      ) : (
        <Orders token={session.accessToken} onTrack={setTracking} onExpired={() => setSession(null)} />
      )}
    </main>
  );
}

function SignIn({ onSignedIn }: { onSignedIn: (session: Session) => void }) {
  const [mode, setMode] = useState<"login" | "register">("login");
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [fullName, setFullName] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function submit(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      if (mode === "register") await register(email, password, fullName);
      onSignedIn(await login(email, password));
    } catch (e) {
      setError(e instanceof Error ? e.message : "Something went wrong.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <main className="shell narrow">
      <h1>Order tracking</h1>
      <form className="card" onSubmit={submit}>
        <h2>{mode === "login" ? "Sign in" : "Create an account"}</h2>
        {mode === "register" && (
          <label>
            Full name
            <input value={fullName} onChange={(e) => setFullName(e.target.value)} required />
          </label>
        )}
        <label>
          Email
          <input type="email" autoComplete="username" value={email} onChange={(e) => setEmail(e.target.value)} required />
        </label>
        <label>
          Password
          <input type="password" autoComplete={mode === "login" ? "current-password" : "new-password"} value={password} onChange={(e) => setPassword(e.target.value)} required />
        </label>
        {error && <p className="error" role="alert">{error}</p>}
        <button type="submit" disabled={busy}>{busy ? "Please wait…" : mode === "login" ? "Sign in" : "Create account"}</button>
        <button type="button" className="link" onClick={() => setMode(mode === "login" ? "register" : "login")}>
          {mode === "login" ? "No account? Create one" : "Have an account? Sign in"}
        </button>
      </form>
    </main>
  );
}

function Orders({ token, onTrack, onExpired }: { token: string; onTrack: (id: string) => void; onExpired: () => void }) {
  const [orders, setOrders] = useState<OrderSummary[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [orderId, setOrderId] = useState("");

  const load = () =>
    myOrders(token)
      .then((items) => {
        setOrders(items);
        setError(null);
      })
      .catch((e: unknown) => (e instanceof ApiError && e.status === 401 ? onExpired() : setError(String(e))));

  useEffect(() => {
    void load();
  }, [token]);

  return (
    <section className="card">
      <div className="row">
        <h2>Your orders</h2>
        <button className="link" onClick={() => void load()}>Refresh</button>
      </div>
      {error && <p className="error">{error}</p>}
      {orders?.length === 0 && <p className="muted">No orders yet. Place one through the API, then refresh.</p>}
      <ul className="orders">
        {orders?.map((o) => (
          <li key={o.id}>
            <button className="order" onClick={() => onTrack(o.id)}>
              <span className={`badge ${o.status.toLowerCase()}`}>{o.status}</span>
              <span>{o.itemCount} item(s) · {o.totalAmount.toFixed(2)} {o.currency}</span>
              <span className="muted">{new Date(o.placedAt).toLocaleString()}</span>
            </button>
          </li>
        ))}
      </ul>
      <form className="row" onSubmit={(e) => { e.preventDefault(); if (orderId) onTrack(orderId.trim()); }}>
        <input placeholder="…or paste an order id" value={orderId} onChange={(e) => setOrderId(e.target.value)} />
        <button type="submit">Track</button>
      </form>
    </section>
  );
}

function TrackOrder({ orderId, token, onBack }: { orderId: string; token: string; onBack: () => void }) {
  const { state, connection, error } = useTracking(orderId, token);
  const progress = Math.round((state?.progress ?? 0) * 100);

  return (
    <section className="card">
      <div className="row">
        <button className="link" onClick={onBack}>← All orders</button>
        <span className={`live ${connection}`}>{connection === "live" ? "● Live" : connection}</span>
      </div>
      <h2 className="mono">{orderId}</h2>
      {error && <p className="error">{error}</p>}
      {!state && !error && <p className="muted">Connecting…</p>}
      {state && (
        <>
          <p>
            Order <span className={`badge ${state.status?.toLowerCase()}`}>{state.status ?? "unknown"}</span>
            {state.trackingNumber && <> · Parcel <span className="mono">{state.trackingNumber}</span> ({state.shipmentStatus})</>}
          </p>
          {state.statusReason && <p className="error">{state.statusReason}</p>}
          <div className="progress" aria-label={`Delivery progress ${progress}%`}>
            <div style={{ width: `${progress}%` }} />
          </div>
          <OrderMap path={state.path} />
          <ol className="timeline">
            {state.history.map((h) => (
              <li key={`${h.kind}-${h.status}`}>
                <strong>{h.kind === "Order" ? "Order" : "Parcel"}: {h.status}</strong>
                <span className="muted">{new Date(h.at).toLocaleTimeString()}</span>
              </li>
            ))}
          </ol>
        </>
      )}
    </section>
  );
}
