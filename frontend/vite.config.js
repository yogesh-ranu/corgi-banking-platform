import { defineConfig, loadEnv } from 'vite'
import react from '@vitejs/plugin-react'

// The proxy makes API calls same-origin, so the .NET API needs no CORS setup.
export default defineConfig(({ mode }) => {
  const env = loadEnv(mode, process.cwd(), '')
  const apiUrl = env.VITE_API_URL || 'http://localhost:5082'

  return {
    plugins: [react()],
    server: {
      port: 5173,
      proxy: {
        '/api': apiUrl,
        '/assistant-api': {
          target: env.VITE_ASSISTANT_DEV_URL || 'http://localhost:8000',
          rewrite: (path) => path.replace(/^\/assistant-api/, ''),
        },
      },
    },
  }
})
