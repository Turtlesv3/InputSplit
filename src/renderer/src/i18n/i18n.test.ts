import { baseCompile } from '@intlify/message-compiler'
import { describe, expect, it } from 'vitest'
import { en } from './en'
import { messages } from './index'

type Tree = { [key: string]: string | Tree }

function flatten(tree: Tree, prefix = ''): Map<string, string> {
  const out = new Map<string, string>()
  for (const [key, value] of Object.entries(tree)) {
    const path = prefix ? `${prefix}.${key}` : key
    if (typeof value === 'string') out.set(path, value)
    else for (const [k, v] of flatten(value, path)) out.set(k, v)
  }
  return out
}

describe('english messages', () => {
  it('ships English only', () => {
    expect(Object.keys(messages)).toEqual(['en'])
    expect(messages.en).toBe(en)
  })

  it('has no empty text and every message compiles', () => {
    for (const [key, text] of flatten(en as unknown as Tree)) {
      expect(text.trim(), key).not.toBe('')
      const errors: string[] = []
      baseCompile(text, { onError: (error) => errors.push(error.message) })
      expect(errors, key).toEqual([])
    }
  })
})
