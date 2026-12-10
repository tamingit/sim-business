import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// During development, run the API on :5080 and `npm run dev`; /api calls are proxied.
export default defineConfig({
  plugins: [react()],
  server: {
    proxy: { '/api': 'http://127.0.0.1:5080' },
  },
  build: {
    outDir: 'dist',
    emptyOutDir: true,
  },
});
