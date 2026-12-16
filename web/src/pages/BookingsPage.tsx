import { useState } from 'react'
import { Link } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiPost, type ApiError } from '../lib/api'
import { ws, type WorkspaceInfo } from '../lib/crm'
import { formatPhone } from '../lib/format'
import {
  VOICE_BY, addDays, dayKey, dayLabel, hourLabel, mondayOf, textLabel, timeLabel, weekdays,
  type BookingDone, type BookingRow, type BookingSettings, type SlotRow,
} from '../lib/bookings'
import { Field, WorkspaceGate } from '../components/WorkspaceGate'
import { Button, Card, Chip, ErrorNote, PageHeader, SkeletonRows, fieldClass } from '../components/ui'

export default function BookingsPage() {
  return <WorkspaceGate>{info => <Bookings key={info.slug} info={info} />}</WorkspaceGate>
}

/** Day 13: the booking diary. A week at a time, in the workspace's own time zone. The voice agent books into it;
 *  the team can add and cancel bookings too. Every booking sends a confirmation text through the usual send check. */
function Bookings({ info }: { info: WorkspaceInfo }) {
  const tz = info.timeZone
  const [today] = useState(() => dayKey(new Date(), tz))
  const [week, setWeek] = useState(() => mondayOf(today))
  const [adding, setAdding] = useState(false)
  const settings = useQuery({ queryKey: ['bookings', info.slug, 'settings'], queryFn: () => api<BookingSettings>(ws(info.slug, '/bookings/settings')) })
  const list = useQuery({
    queryKey: ['bookings', info.slug, 'week', week],
    queryFn: () => api<BookingRow[]>(ws(info.slug, `/bookings?from=${week}&days=7`)),
    refetchInterval: 30_000,
  })
  const s = settings.data
  const days = Array.from({ length: 7 }, (_, i) => addDays(week, i))

  return (
    <section className="space-y-4">
      <PageHeader title="Bookings" subtitle={`${s?.title || s?.defaultTitle || 'Bookings'} diary · times in ${tz}`}
        actions={info.canEdit && <Button onClick={() => setAdding(a => !a)}>{adding ? 'Close' : 'Add a booking'}</Button>} />

      {s && <VoiceStatus s={s} info={info} />}
      {adding && <AddBooking info={info} onDone={() => setAdding(false)} />}

      <div className="flex flex-wrap items-center gap-2">
        <Button variant="quiet" onClick={() => setWeek(w => addDays(w, -7))}>Previous week</Button>
        <Button variant="quiet" onClick={() => setWeek(mondayOf(today))} disabled={week === mondayOf(today)}>This week</Button>
        <Button variant="quiet" onClick={() => setWeek(w => addDays(w, 7))}>Next week</Button>
        <span className="text-sm text-muted">{dayLabel(week)} to {dayLabel(addDays(week, 6))}</span>
      </div>

      {list.isLoading && <SkeletonRows rows={4} />}
      {list.error && <ErrorNote message={(list.error as Error).message} />}
      {list.data && (
        <div className="grid gap-3 md:grid-cols-7">
          {days.map(d => {
            const open = s ? s.days.includes(new Date(`${d}T12:00:00Z`).getUTCDay()) : true
            const items = list.data.filter(b => dayKey(new Date(b.startsAt), tz) === d)
            return (
              <div key={d} className={`min-h-28 rounded-xl border p-2 ${d === today ? 'border-brand' : 'border-line'} ${open ? 'bg-surface' : 'bg-sunken'}`}>
                <p className={`mb-2 text-sm font-semibold ${d === today ? 'text-brand' : ''}`}>{dayLabel(d)}{d === today && ' · today'}</p>
                {!open && items.length === 0 && <p className="text-label text-muted">Closed</p>}
                {open && items.length === 0 && <p className="text-label text-muted">Nothing booked</p>}
                <ul className="space-y-2">{items.map(b => <BookingCard key={b.id} b={b} info={info} />)}</ul>
              </div>
            )
          })}
        </div>
      )}
    </section>
  )
}

function VoiceStatus({ s, info }: { s: BookingSettings; info: WorkspaceInfo }) {
  return (
    <Card>
      <div className="flex flex-wrap items-center gap-2 text-sm">
        <Chip tone={s.enabled ? 'ok' : 'neutral'}>{s.enabled ? 'Voice agent on' : 'Voice agent off'}</Chip>
        <Chip tone="info">{s.upcomingCount} upcoming</Chip>
        <Chip>{s.byVoiceLast7Days} booked by voice in 7 days</Chip>
        <span className="text-muted">
          {s.days.map(d => weekdays[d]).join(', ')} · {hourLabel(s.startHour)} to {hourLabel(s.endHour)} · {s.minutes} min ·
          {' '}{s.noticeHours} h notice
        </span>
        {info.canManage && <Link to="/workspace" className="font-medium text-brand hover:underline">Change</Link>}
      </div>
      {s.enabled && (
        <p className="mt-2 text-label text-muted">
          The AI receptionist answers calls, says the call is recorded, finds the caller, offers free times and books or
          cancels here. Each booking sends a confirmation text and a team alert.
        </p>
      )}
    </Card>
  )
}

function BookingCard({ b, info }: { b: BookingRow; info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const [confirming, setConfirming] = useState(false)
  const [loadedAt] = useState(() => Date.now())
  const cancel = useMutation({
    mutationFn: () => apiPost<BookingDone>(ws(info.slug, `/bookings/${b.id}/cancel`)),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['bookings', info.slug] }),
  })
  const cancelled = b.status === 'Cancelled'
  const future = new Date(b.startsAt).getTime() > loadedAt
  const end = new Date(new Date(b.startsAt).getTime() + b.minutes * 60_000).toISOString()
  return (
    <li className={`space-y-1 rounded-lg border border-line p-2 text-sm ${cancelled ? 'opacity-60' : ''}`}>
      <p className={`font-medium ${cancelled ? 'line-through' : ''}`}>{timeLabel(b.startsAt, info.timeZone)}–{timeLabel(end, info.timeZone)}</p>
      <p><Link to={`/contacts/${b.contactId}`} className="font-medium text-brand hover:underline">{b.contactName || formatPhone(b.phone)}</Link></p>
      {b.notes && <p className="text-label text-muted">{b.notes}</p>}
      <p className="flex flex-wrap gap-1">
        <Chip tone={b.by === VOICE_BY ? 'info' : 'neutral'}>{b.by === VOICE_BY ? 'Voice agent' : b.by}</Chip>
        {cancelled && <Chip tone="warn">Cancelled</Chip>}
      </p>
      {!cancelled && <p className="text-label text-muted">{textLabel(b.textStatus)}</p>}
      {cancelled && b.cancelledBy && <p className="text-label text-muted">by {b.cancelledBy}</p>}
      {info.canEdit && !cancelled && future && (
        confirming ? (
          <span className="flex flex-wrap gap-2">
            <Button variant="danger" disabled={cancel.isPending} onClick={() => cancel.mutate()}>
              {cancel.isPending ? 'Cancelling…' : 'Yes, cancel'}
            </Button>
            <Button variant="quiet" onClick={() => setConfirming(false)}>Keep</Button>
          </span>
        ) : <button className="text-label font-medium text-brand hover:underline" onClick={() => setConfirming(true)}>Cancel booking</button>
      )}
      {cancel.error && <ErrorNote message={(cancel.error as Error).message} />}
    </li>
  )
}

function AddBooking({ info, onDone }: { info: WorkspaceInfo; onDone: () => void }) {
  const qc = useQueryClient()
  const [day, setDay] = useState('')
  const [minDay] = useState(() => dayKey(new Date(), info.timeZone))
  const [part, setPart] = useState('')
  const [start, setStart] = useState<string | null>(null)
  const [form, setForm] = useState({ firstName: '', lastName: '', phone: '', email: '', notes: '' })
  const slots = useQuery({
    queryKey: ['bookings', info.slug, 'slots', day, part],
    queryFn: () => api<SlotRow[]>(ws(info.slug, `/bookings/slots?day=${encodeURIComponent(day)}&part=${encodeURIComponent(part)}`)),
  })
  const save = useMutation({
    mutationFn: () => apiPost<BookingDone>(ws(info.slug, '/bookings'), { start, ...form }),
    onSuccess: () => { qc.invalidateQueries({ queryKey: ['bookings', info.slug] }) },
  })
  const error = save.error as ApiError | null
  if (save.data) return (
    <Card title="Booked">
      <p role="status" className="text-sm text-ok">{save.data.say}</p>
      <div className="mt-3 flex gap-2"><Button onClick={onDone}>Done</Button></div>
    </Card>
  )
  return (
    <Card title="Add a booking">
      <div className="space-y-4 text-sm">
        <div className="grid gap-3 sm:grid-cols-2">
          <Field label="Day" hint="Empty: the next free times">
            <input type="date" className={fieldClass} value={day} min={minDay}
              onChange={e => { setDay(e.target.value); setStart(null) }} />
          </Field>
          <Field label="Time of day">
            <select className={fieldClass} value={part} onChange={e => { setPart(e.target.value); setStart(null) }}>
              <option value="">Any time</option><option value="morning">Morning</option><option value="afternoon">Afternoon</option>
            </select>
          </Field>
        </div>
        {slots.isLoading && <SkeletonRows rows={1} />}
        {slots.error && <ErrorNote message={(slots.error as Error).message} />}
        {slots.data?.length === 0 && <p className="text-muted">Nothing free then. Try another day.</p>}
        {slots.data && slots.data.length > 0 && (
          <div className="flex flex-wrap gap-2" role="radiogroup" aria-label="Free times">
            {slots.data.map(s => (
              <button key={s.start} role="radio" aria-checked={start === s.start} onClick={() => setStart(s.start)}
                className={`rounded-lg border px-3 py-1.5 ${start === s.start ? 'border-brand bg-brand text-on-brand' : 'border-line hover:bg-sunken'}`}>
                {s.when}
              </button>
            ))}
          </div>
        )}
        {start && (
          <div className="grid gap-3 sm:grid-cols-2">
            <Field label="First name"><input className={fieldClass} maxLength={80} value={form.firstName} onChange={e => setForm(f => ({ ...f, firstName: e.target.value }))} /></Field>
            <Field label="Last name"><input className={fieldClass} maxLength={80} value={form.lastName} onChange={e => setForm(f => ({ ...f, lastName: e.target.value }))} /></Field>
            <Field label="Mobile" hint="The confirmation goes by text (needs SMS consent on record)">
              <input className={fieldClass} maxLength={24} value={form.phone} placeholder="07700 900123" onChange={e => setForm(f => ({ ...f, phone: e.target.value }))} />
            </Field>
            <Field label="Email (optional)"><input type="email" className={fieldClass} maxLength={200} value={form.email} onChange={e => setForm(f => ({ ...f, email: e.target.value }))} /></Field>
            <div className="sm:col-span-2">
              <Field label="Notes" hint="The address, or what it is about">
                <textarea className={`${fieldClass} min-h-16`} maxLength={300} value={form.notes} onChange={e => setForm(f => ({ ...f, notes: e.target.value }))} />
              </Field>
            </div>
          </div>
        )}
        {error && <ErrorNote message={error.message} details={error.details} />}
        <Button disabled={!start || !form.firstName.trim() || !form.phone.trim() || save.isPending} onClick={() => save.mutate()}>
          {save.isPending ? 'Booking…' : 'Book it'}
        </Button>
      </div>
    </Card>
  )
}
