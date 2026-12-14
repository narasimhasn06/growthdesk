export type AlertSettings = {
  enabled: boolean
  errorAlerts: boolean
  throttleMinutes: number
  queueAlerts: boolean
  queueMaxItems: number
  queueMaxHours: number
}
export type AlertRecipient = { id: number; email: string; enabled: boolean; addedBy: string; addedAt: string }
export type AlertHistoryRow = { id: number; at: string; kind: string; subject: string; recipients: number; result: string }
