/**
 * The message contract between the app (C#) and the editor (spec §5.7). Messages are JSON
 * objects with a `type`; binary payloads (Yjs and awareness updates) are base64.
 */

export type Role = 'viewer' | 'commenter' | 'editor' | 'manager' | 'owner'
export type Theme = 'light' | 'dark'

/** C# → JS */
export type HostMessage =
  | {
      type: 'load'
      docId: string
      /** The whole document as one Yjs v1 update (GET /v1/documents/{id}/state). */
      state: string
      watermark: string
      role: Role
      theme: Theme
      locale: string
      /** The schema version the app checked against /v1/doc-schema.json. */
      schemaVersion?: string
      /** Name and colour shown on this person's caret for others. */
      user?: { name: string; color: string }
      /** False when the app shows its own toolbar (the WinUI CommandBar mirror). */
      showToolbar?: boolean
    }
  | { type: 'applyRemoteUpdate'; update: string }
  | { type: 'applyAwareness'; update: string }
  | { type: 'setTheme'; theme: Theme }
  | { type: 'insertImage'; src: string; alt?: string; title?: string }
  | { type: 'exec'; command: string; args?: Record<string, unknown> }
  | { type: 'getSelection' }
  | { type: 'getMarkdown' }
  /** The document is closing: remove our awareness state and send what's pending. */
  | { type: 'close' }

export type SaveState = 'saving' | 'saved' | 'notSaved'

/** JS → C# */
export type EditorMessage =
  | { type: 'ready'; schemaVersion: string }
  | { type: 'loaded'; docId: string; client: number }
  | { type: 'localUpdate'; update: string }
  | { type: 'status'; state: SaveState; bytes?: number }
  | { type: 'selectionChanged'; text: string; hasSelection: boolean }
  | { type: 'requestImageUpload'; name?: string; contentType?: string; data?: string }
  | { type: 'awareness'; update: string; client: number }
  | { type: 'commentQuote'; quote: string }
  | { type: 'markdown'; text: string }
  | { type: 'shortcut'; action: 'toggleComments' | 'comment' }
  | { type: 'openLink'; href: string }
  | { type: 'error'; message: string }

/** Comment anchors quote at most 500 characters of the selection. */
export const MAX_QUOTE_LENGTH = 500

/** How the bridge talks to the host. */
export interface HostChannel {
  post(message: EditorMessage): void
  listen(handler: (message: HostMessage) => void): () => void
}

interface WebView2 {
  postMessage(message: unknown): void
  addEventListener(type: 'message', listener: (event: { data: unknown }) => void): void
  removeEventListener(type: 'message', listener: (event: { data: unknown }) => void): void
}

declare global {
  interface Window {
    chrome?: { webview?: WebView2 }
  }
}

/** The WebView2 channel: `window.chrome.webview.postMessage` / `message` events. */
export function webViewChannel(target: Window = window): HostChannel {
  const webview = target.chrome?.webview
  return {
    post(message) {
      webview?.postMessage(message)
    },
    listen(handler) {
      if (!webview) return () => {}
      const listener = (event: { data: unknown }) => {
        const data = typeof event.data === 'string' ? safeParse(event.data) : event.data
        if (data && typeof data === 'object' && 'type' in data) handler(data as HostMessage)
      }
      webview.addEventListener('message', listener)
      return () => webview.removeEventListener('message', listener)
    },
  }
}

function safeParse(text: string): unknown {
  try {
    return JSON.parse(text)
  } catch {
    return null
  }
}
