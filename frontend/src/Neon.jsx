import { useState } from 'react'

const configuredAssistantUrl = import.meta.env.VITE_ASSISTANT_API_URL?.replace(/\/$/, '')
const assistantBaseUrl = configuredAssistantUrl || (import.meta.env.DEV ? '/assistant-api' : '')

export default function Neon() {
  const [open, setOpen] = useState(false)
  const [input, setInput] = useState('')
  const [messages, setMessages] = useState([
    { role: 'assistant', content: 'Hi, I’m Neon. How can I help?' },
  ])
  const [sending, setSending] = useState(false)

  async function send(event) {
    event.preventDefault()
    const message = input.trim()
    if (!message || sending) return
    if (!assistantBaseUrl) {
      setMessages((current) => [
        ...current,
        { role: 'assistant', content: 'Neon is not configured for this environment. Set VITE_ASSISTANT_API_URL and redeploy.' },
      ])
      return
    }

    setInput('')
    setSending(true)
    setMessages((current) => [...current, { role: 'user', content: message }])
    try {
      const response = await fetch(`${assistantBaseUrl}/chat`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          message,
          history: messages.slice(-10).map(({ role, content }) => ({ role, content })),
        }),
      })
      const text = await response.text()
      let data
      try {
        data = text ? JSON.parse(text) : null
      } catch {
        throw new Error('Neon returned an empty or invalid response. Check the assistant deployment URL and service logs.')
      }
      if (!response.ok) throw new Error(data?.detail || 'Neon could not answer right now.')
      if (!data?.reply) throw new Error('Neon returned an empty response.')
      setMessages((current) => [...current, { role: 'assistant', content: data.reply }])
    } catch (error) {
      setMessages((current) => [
        ...current,
        { role: 'assistant', content: error.message || 'Neon could not answer right now.' },
      ])
    } finally {
      setSending(false)
    }
  }

  return (
    <div className="neon">
      {open && (
        <section className="neon-window" aria-label="Neon AI assistant">
          <header className="neon-window__header">
            <div>
              <strong>Neon</strong>
              <span>AI assistant</span>
            </div>
            <button type="button" onClick={() => setOpen(false)} aria-label="Close Neon">×</button>
          </header>
          <div className="neon-messages" aria-live="polite">
            {messages.map((message, index) => (
              <p key={`${message.role}-${index}`} className={`neon-message neon-message--${message.role}`}>
                {message.content}
              </p>
            ))}
            {sending && <p className="neon-message neon-message--assistant">Thinking…</p>}
          </div>
          <form className="neon-composer" onSubmit={send}>
            <input
              value={input}
              onChange={(event) => setInput(event.target.value)}
              placeholder="Ask Neon..."
              aria-label="Message Neon"
            />
            <button type="submit" disabled={sending || !input.trim()}>Send</button>
          </form>
        </section>
      )}
      <button
        type="button"
        className="neon-launcher"
        onClick={() => setOpen((current) => !current)}
        aria-expanded={open}
        aria-label={open ? 'Close Neon assistant' : 'Open Neon assistant'}
      >
        {open ? (
          <span aria-hidden="true">×</span>
        ) : (
          <span className="neon-launcher__content">
            <svg className="neon-robot" viewBox="0 0 32 32" aria-hidden="true">
              <path d="M16 7V4M13.5 4h5" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" />
              <circle cx="16" cy="3" r="2" fill="currentColor" />
              <rect x="5" y="8" width="22" height="17" rx="5" fill="none" stroke="currentColor" strokeWidth="2" />
              <path d="M5 15H2v7h3M27 15h3v7h-3" fill="none" stroke="currentColor" strokeWidth="2" strokeLinejoin="round" />
              <circle cx="12" cy="16" r="2" fill="currentColor" />
              <circle cx="20" cy="16" r="2" fill="currentColor" />
              <path d="M11 21h10" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" />
            </svg>
            <span className="neon-launcher__label">Neon</span>
          </span>
        )}
      </button>
    </div>
  )
}
