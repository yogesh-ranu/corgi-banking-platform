import { useState } from 'react'
import { api } from '../api'
import { label, money, toCents, when } from '../format'
import { Field, Load, Status, Table, useAction, useApi } from '../ui'

export function Applications() {
  const list = useApi('/onboarding/applications')
  const { busy, run, note } = useAction()

  function decide(b, approved) {
    const reason = window.prompt(`Reason to ${approved ? 'approve' : 'reject'} ${b.legalName}`)?.trim()
    if (!reason) return
    run(async () => {
      await api(`/onboarding/applications/${b.id}/decision`, { method: 'POST', body: { approved, reason } })
      list.reload()
      return `${b.legalName} ${approved ? 'approved' : 'rejected'}.`
    })
  }

  return (
    <>
      <h1>Applications</h1>
      {note}
      <Load state={list} empty="No applications are waiting.">
        {(rows) => (
          <Table head={['Business', 'Registration', 'Applied', 'Decision']}>
            {rows.map((b) => (
              <tr key={b.id}>
                <td>{b.legalName}</td><td>{b.registrationNo}</td><td>{when(b.createdAt)}</td>
                <td className="row">
                  <button disabled={busy} onClick={() => decide(b, true)}>Approve</button>
                  <button className="quiet" disabled={busy} onClick={() => decide(b, false)}>Reject</button>
                </td>
              </tr>
            ))}
          </Table>
        )}
      </Load>
    </>
  )
}

function ProposeForm({ opsCase, onDone }) {
  const accounts = useApi('/ops/accounts')
  const [form, setForm] = useState({ accountId: '', amount: '', reason: '' })
  const { busy, run, note } = useAction()
  const bind = (name) => ({ value: form[name], onChange: (e) => setForm({ ...form, [name]: e.target.value }) })

  function submit(e) {
    e.preventDefault()
    run(async () => {
      const amountCents = toCents(form.amount, { signed: true })
      if (!amountCents) throw new Error('Enter an amount such as 15.00 or -15.00.')
      await api('/ops/corrections', {
        method: 'POST',
        body: { caseId: opsCase.id, accountId: Number(form.accountId), amountCents, reason: form.reason },
      })
      setForm({ accountId: '', amount: '', reason: '' })
      onDone()
      return 'Correction proposed. An approver must now review it.'
    })
  }

  return (
    <article>
      <h2>Propose a correction for case {opsCase.id}</h2>
      {accounts.error && <p className="notice bad">{accounts.error.message}</p>}
      <form onSubmit={submit}>
        <label className="field">Account
          <select required {...bind('accountId')}>
            <option value="">Choose an account</option>
            {accounts.data?.map((a) => <option key={a.id} value={a.id}>{a.legalName}</option>)}
          </select>
        </label>
        <Field title="Amount ($, negative to debit)" {...bind('amount')} />
        <Field title="Reason" {...bind('reason')} />
        <button disabled={busy}>Propose correction</button>
      </form>
      {note}
    </article>
  )
}

export function Cases({ user }) {
  const [status, setStatus] = useState('OPEN')
  const [selected, setSelected] = useState(null)
  const [creating, setCreating] = useState(false)
  const cases = useApi(`/ops/cases?status=${status}`, 15000)
  const canPropose = user.role === 'OPS_REVIEWER' && status !== 'RESOLVED'

  return (
    <>
      <h1>Cases</h1>
      {user.role === 'OPS_REVIEWER' && (
        <button type="button" className="quiet" onClick={() => setCreating((open) => !open)}>
          {creating ? 'Close Create Case' : 'Create Case'}
        </button>
      )}
      {creating && user.role === 'OPS_REVIEWER' && <DummyCases embedded />}
      <label className="field">Show
        <select value={status} onChange={(e) => { setStatus(e.target.value); setSelected(null) }}>
          {['OPEN', 'INVESTIGATING', 'RESOLVED'].map((s) => <option key={s} value={s}>{label(s)}</option>)}
        </select>
      </label>
      {selected && <ProposeForm key={selected.id} opsCase={selected} onDone={cases.reload} />}
      <Load state={cases} empty="No cases with this status.">
        {(rows) => (
          <Table head={['Case', 'Problem', 'Reference', 'Details', 'Opened', '']}>
            {rows.map((c) => (
              <tr key={c.id}>
                <td>{c.id}</td><td>{label(c.caseType)}</td><td>{c.subjectRef}</td>
                <td><details><summary>View</summary><pre>{c.details}</pre></details></td>
                <td>{when(c.createdAt)}</td>
                <td>{canPropose && <button className="quiet" onClick={() => setSelected(c)}>Correct</button>}</td>
              </tr>
            ))}
          </Table>
        )}
      </Load>
    </>
  )
}

export function DummyCases({ embedded = false }) {
  const accounts = useApi('/ops/accounts')
  const [form, setForm] = useState({
    scenario: 'CARD_PAYMENT_CASE',
    accountId: '',
    amount: '',
    description: '',
  })
  const { busy, run, note } = useAction()

  const bind = (name) => ({
    value: form[name],
    onChange: (e) => setForm({ ...form, [name]: e.target.value }),
  })

  function submit(e) {
    e.preventDefault()
    run(async () => {
      const amountCents = toCents(form.amount, { signed: true })
      if (!amountCents) throw new Error('Enter a non-zero amount, such as 15.00 or -15.00.')
      if (!form.accountId) throw new Error('Choose an account.')
      if (!form.description.trim()) throw new Error('Enter a description.')

      await api('/ops/dummy-cases', {
        method: 'POST',
        body: {
          scenario: form.scenario,
          accountId: Number(form.accountId),
          amountCents,
          description: form.description.trim(),
        },
      })
      setForm({ scenario: form.scenario, accountId: '', amount: '', description: '' })
      return 'Dummy case or orphan record created.'
    })
  }

  return (
    <>
      {!embedded && <h1>Create case</h1>}
      {!embedded && <p>Create test cases and orphan card/payment records for correction workflows.</p>}
      {embedded && <h2>Create case</h2>}
      <form onSubmit={submit}>
        <label className="field">Scenario
          <select required {...bind('scenario')}>
            <option value="CARD_PAYMENT_CASE">Card payment correction case</option>
            <option value="PAYMENT_CASE">Payment correction case</option>
            <option value="ORPHAN_CARD_PAYMENT">Orphan card payment record + case</option>
            <option value="ORPHAN_PAYMENT">Orphan payment record + case</option>
          </select>
        </label>
        <label className="field">Account
          <select required {...bind('accountId')}>
            <option value="">Choose an account</option>
            {accounts.data?.map((a) => <option key={a.id} value={a.id}>{a.legalName}</option>)}
          </select>
        </label>
        <Field title="Amount ($, negative for a debit)" inputMode="text" {...bind('amount')} />
        <Field title="Description" {...bind('description')} />
        <button disabled={busy}>Create case</button>
      </form>
      {accounts.error && <p className="notice bad">{accounts.error.message}</p>}
      {note}
    </>
  )
}

export function CardDemos({ user }) {
  const accounts = useApi('/ops/accounts')
  const [accountId, setAccountId] = useState('')
  const [authorizations, setAuthorizations] = useState([])
  const [authRef, setAuthRef] = useState('')
  const [action, setAction] = useState('SETTLEMENT')
  const [target, setTarget] = useState('HOLD')
  const [settlementRef, setSettlementRef] = useState('')
  const [reversalRef, setReversalRef] = useState('')
  const [amount, setAmount] = useState('')
  const [justSubmitted, setJustSubmitted] = useState(false)
  const { busy, run, note } = useAction()

  const amountFromCents = (cents) => (cents / 100).toFixed(2)

  async function loadAuthorizations() {
    if (!accountId) throw new Error('Choose an account.')
    const rows = await api(`/ops/card-authorizations/${accountId}`)
    setAuthorizations(rows)
  }

  function chooseAuthorization(value) {
    setAuthRef(value)
    const authorization = authorizations.find((a) => a.authRef === value)
    if (!authorization) return
    setAmount(amountFromCents(action === 'SETTLEMENT'
      ? authorization.amountCents
      : target === 'SETTLED' ? (authorization.settledCents ?? authorization.amountCents) : authorization.amountCents))
  }

  async function submit(e) {
    e.preventDefault()
    run(async () => {
      if (!authRef) throw new Error('Choose an authorization.')
      const amountCents = toCents(amount)
      if (!amountCents) throw new Error('Enter a valid amount in USD.')
      if (action === 'SETTLEMENT' && !settlementRef.trim())
        throw new Error('Enter a settlement reference.')
      if (action === 'REVERSAL' && !reversalRef.trim())
        throw new Error('Enter a reversal reference.')

      const result = await api('/ops/dummy-card-events', {
        method: 'POST',
        body: {
          authRef,
          action,
          target: action === 'REVERSAL' ? target : null,
          settlementRef: action === 'SETTLEMENT' ? settlementRef.trim() : null,
          reversalRef: action === 'REVERSAL' ? reversalRef.trim() : null,
          amountCents,
        },
      })
      setAuthRef('')
      setAmount('')
      setSettlementRef('')
      setReversalRef('')
      setJustSubmitted(true)
      if (accountId)
        setAuthorizations(await api(`/ops/card-authorizations/${accountId}`))
      return `${action === 'SETTLEMENT' ? 'Settlement' : 'Reversal'}: ${result.outcome}.`
    })
  }

  if (user.role !== 'OPS_REVIEWER') return <p className="notice bad">Reviewer role required.</p>

  return (
    <>
      <h1>Card Authorization</h1>
      <p>Place a settlement or reversal against an authorization hold or settled charge.</p>
      <form onSubmit={(e) => submit(e)}>
        <label className="field">Action
          <select value={action} onChange={(e) => { setJustSubmitted(false); setAction(e.target.value); setAuthRef(''); setAmount('') }}>
            <option value="SETTLEMENT">Settlement</option>
            <option value="REVERSAL">Reversal</option>
          </select>
        </label>
        {action === 'REVERSAL' && (
          <label className="field">Reverse
            <select value={target} onChange={(e) => { setJustSubmitted(false); setTarget(e.target.value); setAuthRef(''); setAmount('') }}>
              <option value="HOLD">Hold</option>
              <option value="SETTLED">Settled amount</option>
            </select>
          </label>
        )}
        <label className="field">Account
          <select value={accountId} onChange={(e) => { setJustSubmitted(false); setAccountId(e.target.value); setAuthRef(''); setAuthorizations([]) }}>
            <option value="">Choose an account</option>
            {accounts.data?.map((a) => <option key={a.id} value={a.id}>{a.legalName}</option>)}
          </select>
        </label>
        <button type="button" className="quiet" disabled={busy || !accountId} onClick={() => run(loadAuthorizations)}>Load authorizations</button>
        <label className="field">Authorization
          <select value={authRef} onChange={(e) => { setJustSubmitted(false); chooseAuthorization(e.target.value) }}>
            <option value="">Choose an authorization</option>
            {authorizations.filter((a) => action === 'SETTLEMENT'
              ? a.status === 'APPROVED'
              : target === 'HOLD' ? a.status === 'APPROVED' : a.status === 'SETTLED').map((a) =>
              <option key={a.id} value={a.authRef}>{a.authRef} - {a.merchant} - {money(a.amountCents)}</option>)}
          </select>
        </label>
        {action === 'SETTLEMENT'
          ? <Field title="Settlement reference" value={settlementRef} onChange={(e) => setSettlementRef(e.target.value)} />
          : <Field title="Reversal reference" value={reversalRef} onChange={(e) => setReversalRef(e.target.value)} />}
        <Field title="Amount (USD)" value={amount} inputMode="decimal" onChange={(e) => setAmount(e.target.value)} />
        <button disabled={busy}>Send {action.toLowerCase()} event</button>
      </form>
      {note}
      {authorizations.length > 0 && authorizations.every((a) =>
        action === 'SETTLEMENT' ? a.status !== 'APPROVED'
          : target === 'HOLD' ? a.status !== 'APPROVED' : a.status !== 'SETTLED') && !justSubmitted &&
        <p className="notice bad">No authorization matches this action and target.</p>}
    </>
  )
}

export function Corrections({ user }) {
  const list = useApi('/ops/corrections', 15000)
  const { busy, run, note } = useAction()

  function act(c, action) {
    if (!window.confirm(`${label(action.toUpperCase())} correction ${c.id} of ${money(c.amountCents)}?`)) return
    run(async () => {
      await api(`/ops/corrections/${c.id}/${action}`, { method: 'POST' })
      list.reload()
      return action === 'approve' ? 'Correction posted to the ledger.' : 'Correction rejected.'
    })
  }

  return (
    <>
      <h1>Corrections</h1>
      {note}
      <Load state={list} empty="No corrections have been proposed.">
        {(rows) => (
          <Table head={['Case', 'Account', 'Reason', 'Amount', 'Status', '']}>
            {rows.map((c) => (
              <tr key={c.id}>
                <td>{c.caseId}</td><td>{c.accountId}</td><td>{c.reason}</td>
                <td className="num">{money(c.amountCents)}</td>
                <td><Status value={c.status} /></td>
                <td className="row">
                  {user.role === 'OPS_APPROVER' && c.status === 'PROPOSED' && <>
                    <button disabled={busy} onClick={() => act(c, 'approve')}>Approve</button>
                    <button className="quiet" disabled={busy} onClick={() => act(c, 'reject')}>Reject</button>
                  </>}
                </td>
              </tr>
            ))}
          </Table>
        )}
      </Load>
    </>
  )
}

function EventDetail({ event }) {
  const detail = useApi(`/ops/events/${encodeURIComponent(event.provider)}/${encodeURIComponent(event.eventId)}`)
  return (
    <article>
      <h2>Event {event.eventId}</h2>
      <Load state={detail}>
        {(d) => (
          <>
            <p>Result: {d.event.outcome}, received {d.event.deliveryCount} time(s)</p>
            <pre>{d.event.payload}</pre>
            {d.entries.length === 0 && <p className="muted">No ledger entries match this event.</p>}
            {d.entries.map((j) => (
              <div key={j.id}>
                <h3>{j.description}</h3>
                <Table head={['Ledger account', 'Amount']}>
                  {d.lines.filter((l) => l.entryId === j.id).map((l) => (
                    <tr key={l.id}><td>{l.ledgerAccountId}</td><td className="num">{money(l.amountCents)}</td></tr>
                  ))}
                </Table>
              </div>
            ))}
          </>
        )}
      </Load>
    </article>
  )
}

export function Events() {
  const events = useApi('/ops/events', 15000)
  const [selected, setSelected] = useState(null)
  return (
    <>
      <h1>Events</h1>
      {selected && <EventDetail key={selected.provider + selected.eventId} event={selected} />}
      <Load state={events} empty="No events received yet.">
        {(rows) => (
          <Table head={['Received', 'From', 'Account', 'Amount', 'Type', 'Result', 'Deliveries', '']}>
            {rows.map((e) => (
              <tr key={e.provider + e.eventId}>
            <td>{when(e.lastReceivedAt)}</td><td>{e.provider}</td>
            <td>{e.accountName ?? (e.accountId ? `Account ${e.accountId}` : '-')}</td>
            <td className="num">{e.amountCents == null ? '-' : money(e.amountCents)}</td>
            <td>{label(e.eventType)}</td>
                <td>{e.outcome}</td><td>{e.deliveryCount}</td>
                <td><button className="quiet" onClick={() => setSelected(e)}>Investigate</button></td>
              </tr>
            ))}
          </Table>
        )}
      </Load>
    </>
  )
}

const TYPES = ['INCOMING_TRANSFER', 'CARD_SETTLEMENT', 'CARD_REVERSAL', 'PAYMENT', 'PAYMENT_RETURN', 'CORRECTION']

/** CSV columns: record_type,external_ref,amount_cents,record_date (no commas inside values). */
function parseCsv(text) {
  return text.trim().split(/\r?\n/).slice(1).filter(Boolean).map((line, i) => {
    const [recordType, externalRef, amount, recordDate] = line.split(',').map((x) => x.trim())
    if (!TYPES.includes(recordType) || !externalRef || !/^-?\d+$/.test(amount) || !/^\d{4}-\d{2}-\d{2}$/.test(recordDate))
      throw new Error(`Row ${i + 2} of the file is not valid.`)
    return { recordType, externalRef, amountCents: Number(amount), recordDate }
  })
}

export function Reconcile() {
  const [file, setFile] = useState(null)
  const { busy, run, note } = useAction()

  function submit(e) {
    e.preventDefault()
    run(async () => {
      const records = parseCsv(await file.text())
      if (!records.length) throw new Error('The file has no records.')
      const r = await api('/ops/reconciliations', { method: 'POST', body: { sourceFile: file.name, records } })
      return `${records.length} records checked, ${r.differences} differences found. See Cases.`
    })
  }

  return (
    <>
      <h1>Reconcile</h1>
      <p>Upload a bank or processor file with this header row. Amounts are in cents (USD), negative for money out.</p>
      <pre>record_type,external_ref,amount_cents,record_date</pre>
      <form onSubmit={submit}>
        <Field title="CSV file" type="file" accept=".csv" onChange={(e) => setFile(e.target.files[0])} />
        <button disabled={busy || !file}>Import and reconcile</button>
      </form>
      {note}
    </>
  )
}
