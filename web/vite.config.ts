import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'
import tailwindcss from '@tailwindcss/vite'

// /.well-known: where Claude reads how to sign in (Day 30)
const proxy = { '/api': 'http://127.0.0.1:8090', '/.well-known': 'http://127.0.0.1:8090' }

export default defineConfig({
  plugins: [react(), tailwindcss()],
  server: { port: 5174, proxy },
  preview: { port: 4174, proxy },   // Playwright tests the built app
})
