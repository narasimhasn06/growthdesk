import { useState } from 'react'
import { Link } from 'react-router'
import type { ApiError } from '../lib/api'
import type { ContactBody } from '../lib/crm'
import { Field } from './WorkspaceGate'
import { Button, ErrorNote, fieldClass } from './ui'

export function ContactForm({ initial, saving, error, submitLabel, onSubmit, onCancel }: {
  initial: ContactBody; saving: boolean; error: ApiError | null; submitLabel: string
  onSubmit: (body: ContactBody) => void; onCancel?: () => void
}) {
  const [form, setForm] = useState(initial)
  const [tags, setTags] = useState(initial.tags.join(', '))
  const set = (key: keyof ContactBody) => (e: React.ChangeEvent<HTMLInputElement>) => setForm(f => ({ ...f, [key]: e.target.value }))
  const submit = (e: React.FormEvent) => {
    e.preventDefault()
    // Day 9: an empty birthday is sent as null, which the API reads as "none"
    onSubmit({ ...form, tags: tags.split(',').map(t => t.trim()).filter(Boolean), birthday: form.birthday || null })
  }
  return (
    <form onSubmit={submit} className="space-y-3">
      <div className="grid gap-3 sm:grid-cols-2">
        <Field label="First name"><input required maxLength={80} className={fieldClass} value={form.firstName} onChange={set('firstName')} /></Field>
        <Field label="Last name"><input maxLength={80} className={fieldClass} value={form.lastName} onChange={set('lastName')} /></Field>
        <Field label="Email"><input type="email" maxLength={256} className={fieldClass} value={form.email} onChange={set('email')} /></Field>
        <Field label="Phone" hint="Email or phone is required. Without a + it is read in the workspace's country."><input type="tel" maxLength={32} className={fieldClass} value={form.phone} onChange={set('phone')} /></Field>
        <Field label="Company"><input maxLength={120} className={fieldClass} value={form.company} onChange={set('company')} /></Field>
        <Field label="Source" hint="Where the contact came from, e.g. Website form."><input maxLength={40} className={fieldClass} value={form.source} onChange={set('source')} /></Field>
        <Field label="Birthday" hint="Optional. Birthday journeys greet them on the day."><input type="date" className={fieldClass} value={form.birthday ?? ''} onChange={set('birthday')} /></Field>
      </div>
      <Field label="Tags" hint="Comma separated, up to 20. Stored in lower case with hyphens."><input className={fieldClass} value={tags} onChange={e => setTags(e.target.value)} /></Field>
      {error && <ErrorNote message={error.message} details={error.details} />}
      {error?.status === 409 && typeof error.data.contactId === 'string' && (
        <Link to={`/contacts/${error.data.contactId}`} className="text-sm font-medium text-brand hover:underline">Open the existing contact</Link>
      )}
      <div className="flex gap-2">
        <Button type="submit" disabled={saving}>{saving ? 'Saving…' : submitLabel}</Button>
        {onCancel && <Button type="button" variant="quiet" onClick={onCancel}>Cancel</Button>}
      </div>
    </form>
  )
}
