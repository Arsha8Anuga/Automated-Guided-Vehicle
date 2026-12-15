import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'

export default defineConfig({
  plugins: [vue()],
  build: {
    rollupOptions: { output: { manualChunks(id) {
      if (!id.includes('node_modules')) return
      if (id.includes('echarts') || id.includes('zrender')) return 'charts'
      if (id.includes('@xterm')) return 'terminal'
      if (id.includes('@vue-flow')) return 'navigation'
      if (id.includes('naive-ui') || id.includes('vueuc') || id.includes('vooks') || id.includes('css-render')) return 'ui'
    } } },
  },
  server: {
    port: 5173,
    proxy: {
      '/api': {
        target: 'http://localhost:8000',
        changeOrigin: true,
      },
      '/ws': {
        target: 'ws://localhost:8000',
        ws: true,
        changeOrigin: true,
      },
    },
  },
})
