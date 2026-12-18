import { getSchema, type AnyExtension } from '@tiptap/core'
import StarterKit from '@tiptap/starter-kit'
import { TaskItem, TaskList } from '@tiptap/extension-list'
import { Table, TableCell, TableHeader, TableRow } from '@tiptap/extension-table'
import Image from '@tiptap/extension-image'
import { IlEmbed } from './ilEmbed'

/** Node names in the shared document schema (`/v1/doc-schema.json`, spec §5.7). */
export const NODE_NAMES = [
  'doc',
  'paragraph',
  'heading',
  'blockquote',
  'bulletList',
  'orderedList',
  'listItem',
  'taskList',
  'taskItem',
  'codeBlock',
  'horizontalRule',
  'hardBreak',
  'image',
  'table',
  'tableRow',
  'tableHeader',
  'tableCell',
  'text',
  'ilEmbed',
] as const

/** Mark names in the shared document schema. */
export const MARK_NAMES = ['bold', 'italic', 'strike', 'underline', 'code', 'link'] as const

export type NodeName = (typeof NODE_NAMES)[number]
export type MarkName = (typeof MARK_NAMES)[number]

/**
 * The extensions that define the document schema. They must match the web editor's exactly
 * (the same nodes, marks and attributes); anything else is deleted or corrupted for everyone
 * co-editing the document. Behaviour-only extensions (collaboration, carets, shortcuts) are
 * added by the editor on top of these.
 */
export function schemaExtensions(): AnyExtension[] {
  return [
    StarterKit.configure({
      // The Collaboration extension brings its own (Yjs) undo history.
      undoRedo: false,
      link: {
        openOnClick: false,
        autolink: true,
        linkOnPaste: true,
        defaultProtocol: 'https',
      },
    }),
    TaskList,
    TaskItem.configure({ nested: true }),
    Table.configure({ resizable: false }),
    TableRow,
    TableHeader,
    TableCell,
    Image.configure({ inline: true, allowBase64: false }),
    IlEmbed,
  ]
}

/** The ProseMirror schema built from {@link schemaExtensions}. */
export function buildSchema() {
  return getSchema(schemaExtensions())
}
