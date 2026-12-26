export default function Logo({ compact = false }) {
  return (
    <span className={`brand${compact ? ' brand--compact' : ''}`} aria-label="NeoBank">
      <svg className="brand__mark" viewBox="0 0 48 48" role="img" aria-hidden="true">
        <rect x="3" y="3" width="42" height="42" rx="12" fill="currentColor" opacity=".16" />
        <path d="M11 31V17l13 14V17M24 31V17l13 14V17" fill="none" stroke="currentColor" strokeWidth="4" strokeLinecap="round" strokeLinejoin="round" />
      </svg>
      <span className="brand__name">NeoBank</span>
    </span>
  )
}
