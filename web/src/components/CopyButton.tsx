import { useState } from 'react'
import { Button } from './ui'

export function CopyButton({ label, text }: { label: string; text: string }) {
  const [state, setState] = useState<'idle' | 'done' | 'failed'>('idle')
  const copy = async () => {
    try { await navigator.clipboard.writeText(text); setState('done') } catch { setState('failed') }
    setTimeout(() => setState('idle'), 2000)
  }
  return <Button type="button" variant="quiet" onClick={copy}>{state === 'done' ? 'Copied' : state === 'failed' ? 'Copying was refused' : label}</Button>
}
