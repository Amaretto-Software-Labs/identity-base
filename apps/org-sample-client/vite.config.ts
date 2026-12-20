import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react-swc'
import { developmentHttps } from '../dev-https.mjs'

function parsePort(value: string | undefined, fallback: number) {
  const parsed = value ? Number.parseInt(value, 10) : Number.NaN
  return Number.isFinite(parsed) ? parsed : fallback
}

export default defineConfig(({ command }) => ({
  plugins: [react()],
  resolve: { dedupe: ['react', 'react-dom', '@identity-base/react-client'] },
  server: {
    https: command === 'serve' ? developmentHttps() : undefined,
    host: process.env.HOST ?? 'localhost',
    port: parsePort(process.env.PORT ?? process.env.VITE_PORT, 5173),
    proxy: {
      '/users': {
        target: process.env.VITE_API_BASE ?? 'https://localhost:8182',
        changeOrigin: true,
        secure: false,
      },
      '/healthz': {
        target: process.env.VITE_API_BASE ?? 'https://localhost:8182',
        changeOrigin: true,
        secure: false,
      }
    }
  }
}))
