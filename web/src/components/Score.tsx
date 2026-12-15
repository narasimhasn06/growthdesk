import { temperatureTone, type Temperature } from '../lib/crm'
import { Chip } from './ui'

/** Hot / Warm / Cool, with the score when there is one. */
export function TemperatureChip({ temperature, score }: { temperature: Temperature | null; score?: number }) {
  if (!temperature) return null
  return (
    <Chip tone={temperatureTone[temperature]}>
      <span aria-label={`${temperature} lead${score != null ? `, score ${score}` : ''}`}>
        {temperature}{score != null && <span className="ml-1 opacity-75">{score}</span>}
      </span>
    </Chip>
  )
}
