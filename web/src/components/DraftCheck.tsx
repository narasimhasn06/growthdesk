import type { Draft } from '../lib/ai'
import { Chip } from './ui'

/** Day 27: what the second model said about a suggested reply. Nothing is shown for a draft that needed no check. */
export function DraftCheck({ draft }: { draft: Draft }) {
  if (!draft.check && !draft.checkNote) return null
  return (
    <p className="flex flex-wrap items-center gap-1.5 text-label text-muted">
      {draft.check === 'Passed' && <Chip tone="ok">Checked</Chip>}
      {draft.check === 'Unchecked' && <Chip tone="warn">Not checked</Chip>}
      <span dir="auto" className="min-w-0">
        {draft.check === 'Passed' ? `${draft.checkedBy} found nothing wrong.`
          : draft.check === 'Unchecked' ? `${(draft.checkNote ?? '').replace(/^Not checked: /, '').replace(/^./, c => c.toUpperCase())} Read it with extra care.`
          : draft.checkNote}
      </span>
    </p>
  )
}
