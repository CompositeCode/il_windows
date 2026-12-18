import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { describe, expect, it } from 'vitest'
import { buildSchema, MARK_NAMES, NODE_NAMES } from '../src/schema'
import { SCHEMA_VERSION } from '../src/schema-version'

interface ContractAttr {
  default: unknown
}
interface ContractNode {
  name: string
  content: string
  groups: string[]
  inline: boolean
  attrs: Record<string, ContractAttr>
  marks?: string
}
interface ContractMark {
  name: string
  attrs: Record<string, ContractAttr>
  inclusive?: boolean
  excludes?: string
}

const contract = JSON.parse(
  readFileSync(resolve(__dirname, '../../../tools/contracts/doc-schema.json'), 'utf8'),
) as { schema_version: string; top_node: string; nodes: ContractNode[]; marks: ContractMark[]; yjs: { root: { name: string; type: string }; update_encoding: string } }

const sorted = (values: Iterable<string>) => [...values].sort()

describe('document schema', () => {
  const schema = buildSchema()

  it('targets the contract schema_version', () => {
    expect(SCHEMA_VERSION).toBe(contract.schema_version)
  })

  it('exports exactly the contract node and mark names', () => {
    expect(sorted(NODE_NAMES)).toEqual(sorted(contract.nodes.map((n) => n.name)))
    expect(sorted(MARK_NAMES)).toEqual(sorted(contract.marks.map((m) => m.name)))
  })

  it('builds a ProseMirror schema with the same nodes and marks', () => {
    expect(sorted(Object.keys(schema.nodes))).toEqual(sorted(NODE_NAMES))
    expect(sorted(Object.keys(schema.marks))).toEqual(sorted(MARK_NAMES))
    expect(schema.topNodeType.name).toBe(contract.top_node)
  })

  it.each(contract.nodes.map((n) => [n.name, n] as const))('node %s matches content, groups and attrs', (name, node) => {
    const type = schema.nodes[name]
    const spec = type.spec
    expect(spec.content ?? '').toBe(node.content)
    expect(sorted((spec.group ?? '').split(' ').filter(Boolean))).toEqual(sorted(node.groups))
    expect(type.isInline).toBe(node.inline)
    const attrs = Object.fromEntries(Object.entries(spec.attrs ?? {}).map(([k, v]) => [k, (v as { default?: unknown }).default ?? null]))
    expect(attrs).toEqual(Object.fromEntries(Object.entries(node.attrs).map(([k, v]) => [k, v.default ?? null])))
    if (node.marks !== undefined) expect(spec.marks).toBe(node.marks)
  })

  it.each(contract.marks.map((m) => [m.name, m] as const))('mark %s matches attrs', (name, mark) => {
    const spec = schema.marks[name].spec
    const attrs = Object.fromEntries(Object.entries(spec.attrs ?? {}).map(([k, v]) => [k, (v as { default?: unknown }).default ?? null]))
    expect(attrs).toEqual(Object.fromEntries(Object.entries(mark.attrs).map(([k, v]) => [k, v.default ?? null])))
    if (mark.excludes !== undefined) expect(spec.excludes).toBe(mark.excludes)
    if (mark.inclusive !== undefined) expect(spec.inclusive).toBe(mark.inclusive)
  })

  it('binds to XmlFragment "default" with v1 updates', () => {
    expect(contract.yjs.root).toEqual({ type: 'XmlFragment', name: 'default' })
    expect(contract.yjs.update_encoding).toBe('v1')
  })
})
