import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

// The proxy makes API calls same-origin, so the .NET API needs no CORS setup.
export default defineConfig({
  plugins: [react()],
  server: { port: 5173, proxy: { '/api': 'http://localhost:5080' } },
})
