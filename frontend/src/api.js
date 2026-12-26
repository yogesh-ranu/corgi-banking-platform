const KEY = 'neobank.token'

export const getToken = () => sessionStorage.getItem(KEY)
export const setToken = (t) => (t ? sessionStorage.setItem(KEY, t) : sessionStorage.removeItem(KEY))

export function readUser() {
  try {
    const part = getToken().split('.')[1].replace(/-/g, '+').replace(/_/g, '/')
    const claims = JSON.parse(atob(part))
    return claims.exp * 1000 > Date.now() ? { id: claims.sub, role: claims.role } : null
  } catch {
    return null
  }
}

export class ApiError extends Error {
  constructor(status, message) {
    super(message)
    this.status = status
  }
}

export async function api(path, { method = 'GET', body, headers = {} } = {}) {
  const token = getToken()
  let res
  try {
    res = await fetch(`/api${path}`, {
      method,
      headers: {
        ...(body && { 'Content-Type': 'application/json' }),
        ...(token && { Authorization: `Bearer ${token}` }),
        ...headers,
      },
      body: body && JSON.stringify(body),
    })
  } catch {
    throw new ApiError(0, 'Cannot reach the bank. Check your connection and try again.')
  }

  const text = await res.text()
  let data = text
  try { data = text ? JSON.parse(text) : null } catch { /* plain text response */ }

  if (res.status === 401 && token) {
    setToken(null)
    window.location.assign('/')
  }
  if (!res.ok) {
    const fieldErrors = data?.errors && Object.values(data.errors).flat().join(' ')
    const message = fieldErrors || data?.title || (typeof data === 'string' && data)
    throw new ApiError(res.status, message || `Request failed (${res.status})`)
  }
  return data
}
