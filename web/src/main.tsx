import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { createBrowserRouter, RouterProvider } from 'react-router'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { AuthProvider } from './lib/auth'
import AppLayout from './components/AppLayout'
import LoginPage from './pages/LoginPage'
import ConnectPage from './pages/ConnectPage'
import HomePage from './pages/HomePage'
import SettingsPage from './pages/SettingsPage'
import PipelinePage from './pages/PipelinePage'
import ContactsPage from './pages/ContactsPage'
import ContactPage from './pages/ContactPage'
import LeadPage from './pages/LeadPage'
import WorkspacePage from './pages/WorkspacePage'
import IntakePage from './pages/IntakePage'
import ImportPage from './pages/ImportPage'
import ScoringPage from './pages/ScoringPage'
import ContentPage from './pages/ContentPage'
import ResearchPage from './pages/ResearchPage'
import AssistantPage from './pages/AssistantPage'
import BookingsPage from './pages/BookingsPage'
import CallsPage from './pages/CallsPage'
import InboxPage from './pages/InboxPage'
import AiPage from './pages/AiPage'
import AgentsPage from './pages/AgentsPage'
import JourneysPage from './pages/JourneysPage'
import CommercePage from './pages/CommercePage'
import PaymentsPage from './pages/PaymentsPage'
import WarRoomPage from './pages/WarRoomPage'
import ClientPacksPage from './pages/ClientPacksPage'
import ClientPackPage from './pages/ClientPackPage'
import AutomationsPage from './pages/AutomationsPage'
import './index.css'

const router = createBrowserRouter([
  { path: '/login', element: <LoginPage /> },
  { path: '/connect', element: <ConnectPage /> },   // Day 30: Claude asks to be let in
  {
    element: <AppLayout />,
    children: [
      { path: '/', element: <HomePage /> },
      { path: '/inbox', element: <InboxPage /> },
      { path: '/inbox/:slug/:id', element: <InboxPage /> },
      { path: '/assistant', element: <AssistantPage /> },
      { path: '/bookings', element: <BookingsPage /> },
      { path: '/calls', element: <CallsPage /> },
      { path: '/ai', element: <AiPage /> },
      { path: '/agents', element: <AgentsPage /> },
      { path: '/journeys', element: <JourneysPage /> },
      { path: '/content', element: <ContentPage /> },
      { path: '/research', element: <ResearchPage /> },
      { path: '/commerce', element: <CommercePage /> },
      { path: '/payments', element: <PaymentsPage /> },
      { path: '/war-room', element: <WarRoomPage /> },
      { path: '/automations', element: <AutomationsPage /> },
      { path: '/client-packs', element: <ClientPacksPage /> },
      { path: '/client-packs/:id', element: <ClientPackPage /> },
      { path: '/pipeline', element: <PipelinePage /> },
      { path: '/contacts', element: <ContactsPage /> },
      { path: '/contacts/:id', element: <ContactPage /> },
      { path: '/leads/:id', element: <LeadPage /> },
      { path: '/workspace', element: <WorkspacePage /> },
      { path: '/intake', element: <IntakePage /> },
      { path: '/import', element: <ImportPage /> },
      { path: '/scoring', element: <ScoringPage /> },
      { path: '/settings', element: <SettingsPage /> },
    ],
  },
])

const queryClient = new QueryClient({ defaultOptions: { queries: { retry: 1, staleTime: 30_000 } } })

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <QueryClientProvider client={queryClient}>
      <AuthProvider>
        <RouterProvider router={router} />
      </AuthProvider>
    </QueryClientProvider>
  </StrictMode>,
)
