import type { Editor } from '@tiptap/core'
import { Extension } from '@tiptap/core'

/** Commands the toolbar and the app's CommandBar (`exec {command}`) run. */
export const COMMANDS = [
  'bold',
  'italic',
  'strike',
  'underline',
  'code',
  'link',
  'unlink',
  'paragraph',
  'heading1',
  'heading2',
  'heading3',
  'heading4',
  'heading5',
  'heading6',
  'blockquote',
  'bulletList',
  'orderedList',
  'taskList',
  'codeBlock',
  'horizontalRule',
  'insertTable',
  'addRowBefore',
  'addRowAfter',
  'deleteRow',
  'addColumnBefore',
  'addColumnAfter',
  'deleteColumn',
  'toggleHeaderRow',
  'deleteTable',
  'undo',
  'redo',
] as const

export type CommandName = (typeof COMMANDS)[number]

/** Commands that change the document (disabled for viewers and commenters). */
export function isEditCommand(command: string): boolean {
  return (COMMANDS as readonly string[]).includes(command)
}

/**
 * Runs a command. `link` takes `args.href` (empty/absent removes the link); without args the
 * caller asks for the URL first. Returns false when the command can't run here.
 */
export function runCommand(editor: Editor, command: string, args?: Record<string, unknown>): boolean {
  const chain = editor.chain().focus()
  switch (command) {
    case 'bold':
      return chain.toggleBold().run()
    case 'italic':
      return chain.toggleItalic().run()
    case 'strike':
      return chain.toggleStrike().run()
    case 'underline':
      return chain.toggleUnderline().run()
    case 'code':
      return chain.toggleCode().run()
    case 'link': {
      const href = typeof args?.href === 'string' ? args.href.trim() : ''
      if (!href) return chain.extendMarkRange('link').unsetLink().run()
      return chain.extendMarkRange('link').setLink({ href: normaliseHref(href) }).run()
    }
    case 'unlink':
      return chain.extendMarkRange('link').unsetLink().run()
    case 'paragraph':
      return chain.setParagraph().run()
    case 'heading1':
    case 'heading2':
    case 'heading3':
    case 'heading4':
    case 'heading5':
    case 'heading6': {
      const level = Number(command.slice(-1)) as 1 | 2 | 3 | 4 | 5 | 6
      return chain.toggleHeading({ level }).run()
    }
    case 'blockquote':
      return chain.toggleBlockquote().run()
    case 'bulletList':
      return chain.toggleBulletList().run()
    case 'orderedList':
      return chain.toggleOrderedList().run()
    case 'taskList':
      return chain.toggleTaskList().run()
    case 'codeBlock':
      return chain.toggleCodeBlock().run()
    case 'horizontalRule':
      return chain.setHorizontalRule().run()
    case 'insertTable':
      return chain.insertTable({ rows: 3, cols: 3, withHeaderRow: true }).run()
    case 'addRowBefore':
      return chain.addRowBefore().run()
    case 'addRowAfter':
      return chain.addRowAfter().run()
    case 'deleteRow':
      return chain.deleteRow().run()
    case 'addColumnBefore':
      return chain.addColumnBefore().run()
    case 'addColumnAfter':
      return chain.addColumnAfter().run()
    case 'deleteColumn':
      return chain.deleteColumn().run()
    case 'toggleHeaderRow':
      return chain.toggleHeaderRow().run()
    case 'deleteTable':
      return chain.deleteTable().run()
    case 'undo':
      return chain.undo().run()
    case 'redo':
      return chain.redo().run()
    default:
      return false
  }
}

/** Whether a toolbar button should show as pressed. */
export function isActive(editor: Editor, command: string): boolean {
  switch (command) {
    case 'bold':
    case 'italic':
    case 'strike':
    case 'underline':
    case 'code':
    case 'link':
    case 'blockquote':
    case 'bulletList':
    case 'orderedList':
    case 'taskList':
    case 'codeBlock':
      return editor.isActive(command)
    case 'paragraph':
      return editor.isActive('paragraph')
    default:
      if (command.startsWith('heading')) return editor.isActive('heading', { level: Number(command.slice(-1)) })
      return false
  }
}

function normaliseHref(href: string): string {
  if (/^[a-z][a-z0-9+.-]*:/i.test(href) || href.startsWith('/') || href.startsWith('#')) return href
  return 'https://' + href
}

/**
 * Shortcuts from spec §7.3 that the stock extensions don't bind: Ctrl+Shift+X (strike),
 * Ctrl+K (link), Ctrl+Y (redo), plus Ctrl+Alt+M (comments pane, handled by the app).
 * Ctrl+B, Ctrl+I, Ctrl+E, Ctrl+Alt+1…6 and Ctrl+Z come with the extensions.
 */
export function shortcutsExtension(handlers: {
  editable: () => boolean
  askLink: () => void
  host: (action: 'toggleComments' | 'comment') => void
}) {
  return Extension.create({
    name: 'ilShortcuts',
    addKeyboardShortcuts() {
      return {
        'Mod-Shift-x': () => handlers.editable() && this.editor.chain().focus().toggleStrike().run(),
        'Mod-k': () => {
          if (!handlers.editable()) return false
          handlers.askLink()
          return true
        },
        'Mod-y': () => handlers.editable() && this.editor.chain().focus().redo().run(),
        'Mod-Alt-m': () => {
          handlers.host('toggleComments')
          return true
        },
      }
    },
  })
}
