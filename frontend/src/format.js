const usd = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD' })
export const money = (cents) => usd.format(cents / 100)
export const when = (iso) => new Date(iso).toLocaleString('en-GB', { dateStyle: 'medium', timeStyle: 'short' })
export const label = (code = '') => code.charAt(0) + code.slice(1).toLowerCase().replace(/[_.]/g, ' ')

/** "12.50" -> 1250 cents without floating point. Returns null if not a valid amount. */
export function toCents(input, { signed = false } = {}) {
  const m = input.trim().match(/^(-)?(\d{1,9})(?:\.(\d{1,2}))?$/)
  if (!m || (m[1] && !signed)) return null
  const cents = Number(m[2]) * 100 + Number((m[3] ?? '').padEnd(2, '0'))
  return cents === 0 ? null : m[1] ? -cents : cents
}
