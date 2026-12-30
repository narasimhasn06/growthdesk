import { useSearchParams } from 'react-router'
import { Rivals } from '../components/Rivals'
import { SiteChecks } from '../components/SiteChecks'
import { WorkspaceGate } from '../components/WorkspaceGate'
import { PageHeader } from '../components/ui'

const tabs = [['sites', 'Website check'], ['rivals', 'Competitors']] as const

/** Day 35: public web pages, read for two jobs. Every finding and every point shows its proof. */
export default function ResearchPage() {
  const [sp, setSp] = useSearchParams()
  const tab = sp.get('tab') === 'rivals' ? 'rivals' : 'sites'
  return (
    <WorkspaceGate>{info => (
      <section key={info.slug} className="max-w-6xl space-y-5">
        <PageHeader title="Research" subtitle={tab === 'rivals'
          ? 'What changed on competitors’ public pages since the week before, with the line that proves it'
          : 'What keeps a website from being found, with the page and the words or number behind each finding. GrowthDesk changes nothing on the site'} />
        <div role="tablist" aria-label="Research" className="flex gap-1 border-b border-line">
          {tabs.map(([key, label]) => (
            <button key={key} role="tab" aria-selected={tab === key} onClick={() => setSp(key === 'rivals' ? { tab: key } : {}, { replace: true })}
              className={`-mb-px border-b-2 px-3 py-2 text-sm font-medium ${tab === key ? 'border-brand text-brand' : 'border-transparent text-muted hover:text-ink'}`}>{label}</button>
          ))}
        </div>
        {tab === 'rivals' ? <Rivals info={info} /> : <SiteChecks info={info} />}
      </section>
    )}</WorkspaceGate>
  )
}
