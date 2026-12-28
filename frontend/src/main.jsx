import { StrictMode, useState } from 'react'
import { createRoot } from 'react-dom/client'
import { BrowserRouter, NavLink, Navigate, Route, Routes } from 'react-router-dom'
import { readUser, setToken } from './api'
import { useApi } from './ui'
import SignIn from './pages/SignIn'
import Logo from './Logo'
import { Overview, Payments, Cards, CardPaymentEntry, Funding } from './pages/Owner'
import { Applications, CardDemos, Cases, Corrections, Events, Reconcile } from './pages/Ops'
import Neon from './Neon'
import './styles.css'

const reviewer = ['OPS_REVIEWER']
const ops = ['OPS_REVIEWER', 'OPS_APPROVER']
const pages = [
  { path: '/overview', name: 'Balance', roles: ['OWNER'], el: <Overview /> },
  { path: '/payments', name: 'Payments', roles: ['OWNER'], el: <Payments /> },
  { path: '/cards', name: 'Card Activity', roles: ['OWNER'], el: <Cards /> },
  { path: '/funding', name: 'Fund Account', roles: ['OWNER'], el: <Funding /> },
  { path: '/card-payment-entry', name: 'Card Payment Entry', roles: ['MERCHANT'], el: <CardPaymentEntry /> },
  { path: '/applications', name: 'Applications', roles: reviewer, el: <Applications /> },
  { path: '/cases', name: 'Cases', roles: ops, el: <Cases /> },
  { path: '/corrections', name: 'Corrections', roles: ops, el: <Corrections /> },
  { path: '/card-demos', name: 'Card Authorization', roles: ['MERCHANT'], el: <CardDemos /> },
  { path: '/events', name: 'Events', roles: ops, el: <Events /> },
  { path: '/reconcile', name: 'Reconcile', roles: reviewer, el: <Reconcile /> }
  ]

function App() {
  const [user, setUser] = useState(readUser)
  if (!user) return <SignIn onSignedIn={() => setUser(readUser())} />
  if (user.role === 'OWNER') return <OwnerApp user={user} />

  const mine = pages.filter((p) => p.roles.includes(user.role))
  return (
    <>
      <header>
        <Logo compact />
        <nav>{mine.map((p) => <NavLink key={p.path} to={p.path}>{p.name}</NavLink>)}</nav>
        <HeaderActions user={user} />
      </header>
      <main>
        <Routes>
          {mine.map((p) => (
            <Route key={p.path} path={p.path} element={cloneWithUser(p.el, user)} />
          ))}
          <Route path="*" element={<Navigate to={mine[0]?.path ?? '/'} replace />} />
        </Routes>
      </main>
      <Neon />
    </>
  )
}

function OwnerApp({ user }) {
  const status = useApi('/account/status', 10000)
  const ownerPages = pages.filter((p) => p.roles.includes('OWNER'))

  const header = (nav) => (
    <header>
      <Logo compact />
      {nav}
      <HeaderActions user={user} />
    </header>
  )

  if (!status.data && !status.error) {
    return <>{header(null)}<main><p>Loading account status…</p></main><Neon /></>
  }

  if (status.error) {
    return <>{header(null)}<main><p className="notice bad" role="alert">{status.error.message}</p></main><Neon /></>
  }

  const { businessStatus, accountReady } = status.data
  if (businessStatus === 'PENDING') {
    return <>{header(null)}<main><h1>Account opening in progress</h1><p>Your application is under review. We’ll make account features available once approval is complete.</p></main><Neon /></>
  }
  if (businessStatus === 'REJECTED') {
    return <>{header(null)}<main><h1>Application not approved</h1><p>Your account application was not approved. Please contact bank for next steps.</p></main><Neon /></>
  }
  if (businessStatus !== 'APPROVED' || !accountReady) {
    return <>{header(null)}<main><h1>Account setup in progress</h1><p>Your application is approved and account setup is being completed.</p></main><Neon /></>
  }

  return (
    <>
      {header(
        <nav>{ownerPages.map((p) => <NavLink key={p.path} to={p.path}>{p.name}</NavLink>)}</nav>
      )}
      <main>
        <Routes>
          {ownerPages.map((p) => (
            <Route key={p.path} path={p.path} element={cloneWithUser(p.el, user)} />
          ))}
          <Route path="*" element={<Navigate to={ownerPages[0]?.path ?? '/'} replace />} />
        </Routes>
      </main>
      <Neon />
    </>
  )
}

function HeaderActions({ user }) {
  return (
    <div className="header-actions">
      <span className="welcome">Welcome {user.name || 'User'}</span>
      <button className="sign-out" type="button" onClick={() => { setToken(null); window.location.assign('/') }}>
        Sign out
      </button>
    </div>
  )
}

const cloneWithUser = (El, user) => <El.type {...El.props} user={user} />

createRoot(document.getElementById('root')).render(
  <StrictMode><BrowserRouter><App /></BrowserRouter></StrictMode>,
)
