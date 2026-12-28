import { useState } from 'react'
import { api, encodePassword, setToken } from '../api'
import { Field, useAction } from '../ui'
import Logo from '../Logo'

export default function SignIn({ onSignedIn }) {
  const [applying, setApplying] = useState(false)
  const [otpSent, setOtpSent] = useState(false)
  const [form, setForm] = useState({ email: '', password: '', otp: '', legalName: '', registrationNo: '' })
  const { busy, run, note } = useAction()
  const bind = (name) => ({ value: form[name], onChange: (e) => setForm({ ...form, [name]: e.target.value }) })
  const seededPassword = import.meta.env.DEV ? import.meta.env.VITE_SEEDED_PASSWORD : ''

  function submit(e) {
    e.preventDefault()
    run(async () => {
      if (applying) {
        await api('/onboarding/applications', {
          method: 'POST',
          body: { legalName: form.legalName, registrationNo: form.registrationNo, ownerEmail: form.email, password: encodePassword(form.password) },
        })
        setForm({ email: '', password: '', otp: '', legalName: '', registrationNo: '' })
        setOtpSent(false)
        setApplying(false)
        return 'Application sent. You can sign in now to check its progress.'
      }
      if (!otpSent) {
        try {
          const password = encodePassword(form.password)
          const requestResult = await api('/auth/otp/request', { method: 'POST', body: { email: form.email, password } })
          if (!requestResult || typeof requestResult.otpRequired !== 'boolean') {
            throw new Error('The sign-in request returned an invalid response. Check that the API is running and responding successfully.')
          }
          if (requestResult.otpRequired === false) {
            const { token } = await api('/auth/token', { method: 'POST', body: { email: form.email, password } })
            setToken(token)
            onSignedIn()
            return
          }
          setOtpSent(true)
          return 'A sign-in code was sent to your email.'
        } catch (err) {
          if (err.status === 404) throw new Error('No user with that email.')
          if (err.status === 401) throw new Error('Incorrect email or password.')
          if (err.status === 503) throw new Error('Resend OTP email is not configured.')
          throw err
        }
      }

      try {
        const { token } = await api('/auth/otp/verify', { method: 'POST', body: { email: form.email, code: form.otp } })
        setToken(token)
        onSignedIn()
      } catch (err) {
        if (err.status === 401) throw new Error('The code is invalid or has expired.')
        throw err
      }
    })
  }

  function toggleMode() {
    if (applying) {
      setForm({ email: '', password: '', otp: '', legalName: '', registrationNo: '' })
      setOtpSent(false)
    }
    setApplying(!applying)
  }

  return (
    <main className="signin">
      <Logo />
      <h1>{applying ? 'Open a business account' : 'Know what you can spend'}</h1>
      <form onSubmit={submit}>
        {applying && <>
          <Field title="Registered business name" {...bind('legalName')} />
          <Field title="Company registration number" {...bind('registrationNo')} />
        </>}
        <Field title="Email" type="email" {...bind('email')} />
        <Field title="Password" type="password" {...bind('password')} />
        {!applying && otpSent && <Field title="Email sign-in code" inputMode="numeric" {...bind('otp')} />}
        <button disabled={busy}>{applying ? 'Send application' : otpSent ? 'Verify and sign in' : 'Sign-in'}</button>
      </form>
      {note}
      <button className="quiet" onClick={toggleMode}>
        {applying ? 'Back to sign in' : 'Open a business account'}
      </button>
      {seededPassword && <p className="muted">Development password for seeded users: {seededPassword}</p>}
    </main>
  )
}
