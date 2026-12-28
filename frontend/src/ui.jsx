import { useCallback, useEffect, useState } from 'react'
import { api } from './api'
import { label } from './format'

/** Loads an API path, optionally refreshing on an interval. */
export function useApi(path, refreshMs) {
  const [state, setState] = useState({ data: null, error: null })
  const reload = useCallback(async () => {
    if (!path) {
      setState({ data: null, error: null })
      return
    }
    try {
      setState({ data: await api(path), error: null })
    } catch (error) {
      setState((s) => ({ data: s.data, error }))
    }
  }, [path])

  useEffect(() => {
    setState({ data: null, error: null })
    if (!path) return
    reload()
    if (!refreshMs) return
    const timer = setInterval(reload, refreshMs)
    return () => clearInterval(timer)
  }, [reload, refreshMs])

  return { ...state, reload }
}

export function Load({ state, empty, children }) {
  const { data, error } = state
  return (
    <>
      {error && <p className="notice bad" role="alert">{error.message}{data && ' Showing the last loaded figures.'}</p>}
      {!data && !error && <p>Loading…</p>}
      {data && (Array.isArray(data) && data.length === 0 ? <p className="muted">{empty}</p> : children(data))}
    </>
  )
}

export function Table({ head, children }) {
  return (
    <div className="scroll">
      <table>
        <thead><tr>{head.map((h) => <th key={h}>{h}</th>)}</tr></thead>
        <tbody>{children}</tbody>
      </table>
    </div>
  )
}

export const Status = ({ value }) => (
  <span className={`status s-${value}`}>{value === 'APPROVED' ? 'Hold' : label(value)}</span>
)

export function Field({ title, ...props }) {
  return <label className="field">{title}<input required {...props} /></label>
}

/** Runs one action at a time and reports the outcome. */
export function useAction() {
  const [busy, setBusy] = useState(false)
  const [result, setResult] = useState(null)

  async function run(fn) {
    setBusy(true)
    setResult(null)
    try {
      setResult({ ok: true, text: await fn() })
    } catch (e) {
      setResult({ ok: false, text: e.message })
    } finally {
      setBusy(false)
    }
  }

  const note = result?.text && (
    <p className={`notice ${result.ok ? 'good' : 'bad'}`} role="status">{result.text}</p>
  )
  return { busy, run, note }
}
