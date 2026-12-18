import type { Editor } from '@tiptap/core'
import { isActive } from './commands'
import type { EditorBridge } from './bridge'

interface ButtonSpec {
  command: string
  label: string
  title: string
  /** Shown to commenters too. */
  comment?: boolean
}

const GROUPS: ButtonSpec[][] = [
  [
    { command: 'bold', label: 'B', title: 'Bold (Ctrl+B)' },
    { command: 'italic', label: 'I', title: 'Italic (Ctrl+I)' },
    { command: 'strike', label: 'S', title: 'Strikethrough (Ctrl+Shift+X)' },
    { command: 'code', label: '</>', title: 'Inline code (Ctrl+E)' },
    { command: 'link', label: 'Link', title: 'Link (Ctrl+K)' },
  ],
  [
    { command: 'blockquote', label: '❝', title: 'Quote' },
    { command: 'bulletList', label: '•', title: 'Bulleted list' },
    { command: 'orderedList', label: '1.', title: 'Numbered list' },
    { command: 'taskList', label: '☑', title: 'Task list' },
    { command: 'codeBlock', label: '{ }', title: 'Code block' },
    { command: 'horizontalRule', label: '—', title: 'Horizontal rule' },
  ],
  [
    { command: 'insertTable', label: 'Table', title: 'Insert table' },
    { command: 'addRowAfter', label: '+Row', title: 'Add row' },
    { command: 'addColumnAfter', label: '+Col', title: 'Add column' },
    { command: 'deleteRow', label: '−Row', title: 'Remove row' },
    { command: 'deleteColumn', label: '−Col', title: 'Remove column' },
    { command: 'deleteTable', label: '×Table', title: 'Delete table' },
  ],
  [
    { command: 'insertImage', label: 'Image', title: 'Insert image' },
    { command: 'comment', label: 'Comment', title: 'Comment on the selection', comment: true },
  ],
  [
    { command: 'undo', label: '↶', title: 'Undo (Ctrl+Z)' },
    { command: 'redo', label: '↷', title: 'Redo (Ctrl+Y)' },
  ],
]

const BLOCK_TYPES: Array<[string, string]> = [
  ['paragraph', 'Paragraph'],
  ['heading1', 'Heading 1 (Ctrl+Alt+1)'],
  ['heading2', 'Heading 2 (Ctrl+Alt+2)'],
  ['heading3', 'Heading 3 (Ctrl+Alt+3)'],
  ['heading4', 'Heading 4 (Ctrl+Alt+4)'],
  ['heading5', 'Heading 5 (Ctrl+Alt+5)'],
  ['heading6', 'Heading 6 (Ctrl+Alt+6)'],
]

/** Builds the formatting toolbar for the current editor; returns a function that removes it. */
export function mountToolbar(container: HTMLElement, editor: Editor, bridge: EditorBridge): () => void {
  container.replaceChildren()
  container.hidden = !bridge.showToolbar || !bridge.canComment

  const buttons: Array<[HTMLButtonElement, ButtonSpec]> = []
  const select = document.createElement('select')
  select.title = 'Text style'
  select.setAttribute('aria-label', 'Text style')
  for (const [value, label] of BLOCK_TYPES) {
    const option = document.createElement('option')
    option.value = value
    option.textContent = label.replace(/ \(.*\)$/, '')
    option.title = label
    select.append(option)
  }
  select.addEventListener('change', () => bridge.exec(select.value))
  if (bridge.editable) container.append(select)

  for (const group of GROUPS) {
    const wrap = document.createElement('div')
    wrap.className = 'toolbar-group'
    for (const spec of group) {
      if (!bridge.editable && !spec.comment) continue
      const button = document.createElement('button')
      button.type = 'button'
      button.textContent = spec.label
      button.title = spec.title
      button.setAttribute('aria-label', spec.title)
      button.dataset.command = spec.command
      button.addEventListener('mousedown', (e) => e.preventDefault()) // keep the editor selection
      button.addEventListener('click', () => bridge.exec(spec.command))
      wrap.append(button)
      buttons.push([button, spec])
    }
    if (wrap.childElementCount > 0) container.append(wrap)
  }

  const refresh = () => {
    for (const [button, spec] of buttons) button.setAttribute('aria-pressed', String(isActive(editor, spec.command)))
    const level = [1, 2, 3, 4, 5, 6].find((l) => editor.isActive('heading', { level: l }))
    select.value = level ? `heading${level}` : 'paragraph'
  }
  editor.on('transaction', refresh)
  refresh()
  return () => {
    editor.off('transaction', refresh)
    container.replaceChildren()
  }
}
