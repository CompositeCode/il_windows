import { readFileSync } from 'node:fs'
import type { Plugin } from 'vite'
import { defineConfig } from 'vitest/config'

/** Emits dist/schema-version.txt so the app can read the version the bundle targets. */
function schemaVersionFile(): Plugin {
  return {
    name: 'il-schema-version',
    apply: 'build',
    generateBundle() {
      // src/schema-version.ts is generated from tools/contracts/doc-schema.json before the build.
      const source = readFileSync(new URL('./src/schema-version.ts', import.meta.url), 'utf8')
      const version = /SCHEMA_VERSION = '([^']+)'/.exec(source)?.[1]
      if (!version) throw new Error('src/schema-version.ts has no SCHEMA_VERSION; run npm run gen:schema-version')
      this.emitFile({ type: 'asset', fileName: 'schema-version.txt', source: version + '\n' })
    },
  }
}

export default defineConfig({
  // Served from https://app.interlinedlist.local/ (a WebView2 virtual host mapped to the
  // Editor folder), so every asset URL is relative and nothing is loaded from the network.
  base: './',
  plugins: [schemaVersionFile()],
  build: {
    outDir: 'dist',
    emptyOutDir: true,
    assetsDir: 'assets',
    sourcemap: false,
    target: 'es2022',
    chunkSizeWarningLimit: 2048,
  },
  test: {
    environment: 'jsdom',
    globals: true,
    include: ['test/**/*.test.ts'],
    setupFiles: ['test/setup.ts'],
  },
})
