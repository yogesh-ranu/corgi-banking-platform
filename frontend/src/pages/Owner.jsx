import { useEffect, useRef, useState } from 'react'
import { api } from '../api'
import { label, money, toCents, when } from '../format'
import { Field, Load, Status, Table, useAction, useApi } from '../ui'

function pdfText(value) {
  return String(value ?? '')
    .replace(/[^\x20-\x7E]/g, '?')
    .replace(/([\\()])/g, '\\$1')
}

function createStatementPdf(lines) {
  const pageLines = 48
  const pages = []
  for (let i = 0; i < lines.length; i += pageLines)
    pages.push(lines.slice(i, i + pageLines))

  const pageCount = Math.max(pages.length, 1)
  const maxObjectId = 3 + pageCount * 2
  const objects = new Array(maxObjectId + 1)
  objects[1] = '<< /Type /Catalog /Pages 2 0 R >>'
  objects[2] = `<< /Type /Pages /Kids [${Array.from({ length: pageCount }, (_, i) => `${4 + i * 2} 0 R`).join(' ')}] /Count ${pageCount} >>`
  objects[3] = '<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>'

  for (let i = 0; i < pageCount; i++) {
    const pageId = 4 + i * 2
    const contentId = pageId + 1
    objects[pageId] = `<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents ${contentId} 0 R >>`
    const text = (pages[i] ?? []).map((line) => `(${pdfText(line)}) Tj T*`).join('\n')
    const stream = `BT\n/F1 10 Tf\n50 750 Td\n14 TL\n${text}\nET`
    objects[contentId] = `<< /Length ${stream.length} >>\nstream\n${stream}\nendstream`
  }

  let pdf = '%PDF-1.4\n'
  const offsets = [0]
  for (let id = 1; id <= maxObjectId; id++) {
    offsets[id] = pdf.length
    pdf += `${id} 0 obj\n${objects[id]}\nendobj\n`
  }
  const xrefOffset = pdf.length
  pdf += `xref\n0 ${maxObjectId + 1}\n0000000000 65535 f \n`
  for (let id = 1; id <= maxObjectId; id++)
    pdf += `${String(offsets[id]).padStart(10, '0')} 00000 n \n`
  pdf += `trailer\n<< /Size ${maxObjectId + 1} /Root 1 0 R >>\nstartxref\n${xrefOffset}\n%%EOF`

  return new Blob([pdf], { type: 'application/pdf' })
}

function downloadStatement(b, rows) {
  const lines = [
    'NeoBank Account Statement',
    `Generated: ${new Date().toLocaleString()}`,
    '',
    `Account status: ${b.status}`,
    `Recorded balance: ${money(b.recordedCents)}`,
    `Card holds: ${money(b.heldCents)}`,
    `Pending payments: ${money(b.pendingPaymentCents)}`,
    `Available balance: ${money(b.availableCents)}`,
    `Incoming pending: ${money(b.incomingPendingCents)}`,
    '',
    'History',
  ]
  for (const row of rows)
    lines.push(`${when(row.createdAt)} | ${row.description} | ${label(row.entryType)} | ${money(row.amountCents)}`)
  if (!rows.length) lines.push('No transactions')

  const url = URL.createObjectURL(createStatementPdf(lines))
  const link = document.createElement('a')
  link.href = url
  link.download = `neobank-statement-${new Date().toISOString().slice(0, 10)}.pdf`
  link.click()
  setTimeout(() => URL.revokeObjectURL(url), 0)
}

function Breakdown({ b }) {
  const parts = [
    { key: 'available', name: 'Available to spend', value: b.availableCents },
    { key: 'held', name: 'Held for card purchases', value: b.heldCents },
    { key: 'pending', name: 'Payments on their way', value: b.pendingPaymentCents },
  ]
  return (
    <section>
      <h1 className={b.availableCents < 0 ? 'figure negative' : 'figure'}>{money(b.availableCents)}</h1>
      <p>available of {money(b.recordedCents)} recorded balance</p>
      {b.status !== 'OPEN' && <p className="notice bad">This account is {b.status.toLowerCase()}.</p>}
      <div className="bar" aria-hidden="true">
        {parts.map((p) => p.value > 0 && <i key={p.key} className={p.key} style={{ flexGrow: p.value }} />)}
      </div>
      <dl>
        <div><dt>Recorded balance</dt><dd>{money(b.recordedCents)}</dd></div>
        <div><dt><i className="held" />Minus card holds</dt><dd>{money(b.heldCents)}</dd></div>
        <div><dt><i className="pending" />Minus pending payments</dt><dd>{money(b.pendingPaymentCents)}</dd></div>
        <div className="total"><dt><i className="available" />Available</dt><dd>{money(b.availableCents)}</dd></div>
      </dl>
      {b.incomingPendingCents > 0 &&
        <p className="notice">{money(b.incomingPendingCents)} is on its way in. You can spend it once it clears.</p>}
    </section>
  )
}

export function Overview() {
  const balance = useApi('/account/balance', 3000)
  const [page, setPage] = useState(1)
  const history = useApi(`/account/history?page=${page}&pageSize=20`, 3000)

  if (balance.error?.status === 404)
    return <p className="notice">Your account is not open yet. Your application is waiting for a decision.</p>

  return (
    <>
      <Load state={balance}>{(b) => (
        <>
          <p className="row">
            <button type="button" onClick={() => downloadStatement(b, history.data ?? [])}>Download statement PDF</button>
          </p>
          <Breakdown b={b} />
        </>
      )}</Load>
      <h2>History</h2>
      <Load state={history} empty={page === 1 ? 'No transactions yet.' : 'No older transactions.'}>
        {(rows) => (
          <Table head={['Date', 'Description', 'Type', 'Amount']}>
            {rows.map((r) => (
              <tr key={r.entryId}>
                <td>{when(r.createdAt)}</td>
                <td>{r.description}</td>
                <td>{label(r.entryType)}</td>
                <td className="num">{money(r.amountCents)}</td>
              </tr>
            ))}
          </Table>
        )}
      </Load>
      <p className="row">
        <button className="quiet" disabled={page === 1} onClick={() => setPage(page - 1)}>Newer</button>
        <button className="quiet" disabled={(history.data?.length ?? 0) < 20} onClick={() => setPage(page + 1)}>Older</button>
      </p>
    </>
  )
}

export function Payments() {
  const balance = useApi('/account/balance', 10000)
  const payments = useApi('/account/payments', 5000)
  const [form, setForm] = useState({ payeeName: '', payeeAccount: '', amount: '' })
  const { busy, run, note } = useAction()
  // Same key on every retry of the same payment, so it can never be sent twice.
  const key = useRef(crypto.randomUUID())

  const bind = (name) => ({
    value: form[name],
    disabled: busy,
    onChange: (e) => {
      key.current = crypto.randomUUID()
      setForm({ ...form, [name]: e.target.value })
    },
  })

  function submit(e) {
    e.preventDefault()
    run(async () => {
      const amountCents = toCents(form.amount)
      if (!amountCents) throw new Error('Enter an amount above zero, such as 25.00.')
      await api('/account/payments', {
        method: 'POST',
        headers: { 'Idempotency-Key': key.current },
        body: { payeeName: form.payeeName, payeeAccount: form.payeeAccount, amountCents },
      })
      key.current = crypto.randomUUID()
      setForm({ payeeName: '', payeeAccount: '', amount: '' })
      payments.reload()
      balance.reload()
      return `Payment of ${money(amountCents)} is pending.`
    })
  }

  return (
    <>
      <h1>Send a payment</h1>
      {balance.data && <p>{money(balance.data.availableCents)} available</p>}
      <form onSubmit={submit}>
        <Field title="Payee name" {...bind('payeeName')} />
        <Field title="Payee account number" {...bind('payeeAccount')} />
        <Field title="Amount ($)" inputMode="decimal" {...bind('amount')} />
        <button disabled={busy}>{busy ? 'Sending…' : 'Send payment'}</button>
      </form>
      {note}
      <h2>Recent payments</h2>
      <Load state={payments} empty="No payments yet.">
        {(rows) => (
          <Table head={['Date', 'Payee', 'Status', 'Amount']}>
            {rows.map((p) => (
              <tr key={p.id}>
                <td>{when(p.createdAt)}</td>
                <td>{p.payeeName}</td>
                <td><Status value={p.status} /></td>
                <td className="num">{money(p.amountCents)}</td>
              </tr>
            ))}
          </Table>
        )}
      </Load>
    </>
  )
}

export function Cards() {
  const timeline = useApi('/account/card-timeline', 10000)
  return (
    <>
      <h1>Card Activity</h1>
      <Load state={timeline} empty="No card purchases yet.">
        {(items) => items.map(({ authorisation: a, entries, lifecycle }) => (
          <article key={a.id}>
            <h3>{a.merchant} <Status value={a.status} /></h3>
            {lifecycle?.length > 1 && (
              <section aria-label="Balance timeline">
                <h4>Balance at each stage</h4>
                <Table head={['Stage', 'Recorded balance', 'Card holds', 'Available']}>
                  {lifecycle.map((s) => (
                    <tr key={s.stage}>
                      <td>{s.stage}</td>
                      <td className="num">{money(s.recordedCents)}</td>
                      <td className="num">{money(s.heldCents)}</td>
                      <td className="num">{money(s.availableCents)}</td>
                    </tr>
                  ))}
                </Table>
              </section>
            )}
            <ol>
              <li><span>{when(a.createdAt)}</span>
                <span>{a.status === 'DECLINED' ? 'Declined' : a.status === 'APPROVED' ? 'Hold' : 'Authorised'}</span>
                <span className="num">{money(a.amountCents)}</span></li>
              {entries.map((e) => (
                <li key={e.entryId}><span>{when(e.createdAt)}</span>
                  <span>{label(e.entryType)}</span>
                  <span className="num">{money(e.amountCents)}</span></li>
              ))}
            </ol>
          </article>
        ))}
      </Load>
    </>
  )
}

export function CardPaymentEntry() {
  const accounts = useApi('/ops/accounts')
  const [accountId, setAccountId] = useState('')
  const payments = useApi(accountId ? `/account/card-payments?accountId=${accountId}` : null, 5000)
  const [form, setForm] = useState({
    merchant: '',
    amount: '',
    reference: '',
  })
  const { busy, run, note } = useAction()

  useEffect(() => {
    setAccountId('')
    setForm({ merchant: '', amount: '', reference: '' })
  }, [])

  const bind = (name) => ({
    value: form[name],
    disabled: busy,
    onChange: (e) => setForm({ ...form, [name]: e.target.value }),
  })

  function submit(e) {
    e.preventDefault()
    run(async () => {
      if (!accountId) throw new Error('Choose an account.')
      const amountCents = toCents(form.amount)
      if (!amountCents) throw new Error('Enter an amount above zero, such as 25.00.')
      if (!form.merchant.trim()) throw new Error('Enter a merchant.')

      await api('/account/card-payments', {
        method: 'POST',
        body: {
          accountId: Number(accountId),
          merchant: form.merchant.trim(),
          amountCents,
          reference: form.reference.trim() || null,
        },
      })
      setForm({ merchant: '', amount: '', reference: '' })
      payments.reload()
      return 'Card payment posted.'
    })
  }

  return (
    <>
      <h1>Card Payment Entry</h1>
      <form onSubmit={submit}>
        <label className="field">Account
          <select value={accountId} onChange={(e) => setAccountId(e.target.value)} disabled={busy}>
            <option value="">Choose an account</option>
            {accounts.data?.map((a) => <option key={a.id} value={a.id}>{a.legalName}</option>)}
          </select>
        </label>
        <Field title="Merchant" {...bind('merchant')} />
        <Field title="Amount ($)" inputMode="decimal" {...bind('amount')} />
        <Field title="Reference (optional)" required={false} {...bind('reference')} />
        <button disabled={busy}>Post card payment</button>
      </form>
      {note}
      <h2>Card payments</h2>
      <Load state={payments} empty="No card payments yet.">
        {(rows) => (
          <Table head={['Reference', 'Merchant', 'Date', 'Status', 'Amount']}>
            {rows.map((entry) => (
              <tr key={entry.id}>
                <td>{entry.authRef}</td>
                <td>{entry.merchant}</td>
                <td>{when(entry.createdAt)}</td>
                <td><Status value={entry.status} /></td>
                <td className="num">{money(entry.amountCents)}</td>
              </tr>
            ))}
          </Table>
        )}
      </Load>
    </>
  )
}

export function Funding() {
  const [amount, setAmount] = useState('')
  const { busy, run, note } = useAction()

  function submit(e) {
    e.preventDefault()
    run(async () => {
      const amountCents = toCents(amount)
      if (!amountCents) throw new Error('Enter an amount above zero.')
      const result = await api('/account/funding/checkout', {
        method: 'POST',
        body: { amountCents },
      })
      window.location.assign(result.url)
    })
  }

  return (
    <>
      <h1>Fund Account</h1>
      <p>Funding is processed securely by Stripe and becomes available after Stripe confirms payment.</p>
      <form onSubmit={submit}>
        <Field title="Amount ($)" inputMode="decimal" value={amount} disabled={busy}
          onChange={(e) => setAmount(e.target.value)} />
        <button disabled={busy}>{busy ? 'Opening Stripe…' : 'Continue to Stripe'}</button>
      </form>
      {note}
    </>
  )
}
