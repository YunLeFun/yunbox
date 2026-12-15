import { mkdir, mkdtemp, readdir, rm, stat, writeFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import { LocalMetadataStore } from '../src/metadata-local.ts'
import { describeMetadataStoreContract, sampleToken } from './metadata-contract.ts'

describeMetadataStoreContract('local files', async () => {
  const directory = await mkdtemp(join(tmpdir(), 'yunbox-metadata-test-'))
  return {
    store: new LocalMetadataStore(directory),
    other: new LocalMetadataStore(directory),
    cleanup: () => rm(directory, { recursive: true, force: true }),
  }
})

describe('local metadata files', () => {
  let directory: string

  beforeEach(async () => {
    directory = await mkdtemp(join(tmpdir(), 'yunbox-metadata-local-test-'))
  })

  afterEach(async () => {
    await rm(directory, { recursive: true, force: true })
  })

  it('keeps files owner-only, leaves no temporary or lock files, and separates ids by case', async () => {
    const store = new LocalMetadataStore(directory)
    const token = sampleToken()
    await store.tokens.create(token)
    await store.grants.update('Alice', () => ({ 'team/*': 'read' }))
    await store.grants.update('alice', () => ({ 'team/*': 'write' }))
    await store.tokens.touch(token.id, '2026-10-18T00:00:00.000Z')

    expect((await stat(join(directory, 'tokens', `${token.id}.json`))).mode & 0o777).toBe(0o600)
    expect((await stat(join(directory, 'tokens'))).mode & 0o777).toBe(0o700)
    expect((await store.grants.get('Alice'))?.repos).toEqual({ 'team/*': 'read' })
    expect((await store.grants.get('alice'))?.repos).toEqual({ 'team/*': 'write' })
    for (const collection of ['tokens', 'grants'])
      expect((await readdir(join(directory, collection))).every(name => name.endsWith('.json') && !name.startsWith('.'))).toBe(true)
  })

  it('fails closed on malformed documents', async () => {
    const store = new LocalMetadataStore(directory)
    await mkdir(join(directory, 'tokens'), { recursive: true })
    await writeFile(join(directory, 'tokens', 'tok_0123456789abcdef.json'), '{"id":"tok_0123456789abcdef","etag":"x","data":{"name":"a"}}')
    await expect(store.tokens.list()).rejects.toThrow(/token/)
    await writeFile(join(directory, 'tokens', 'tok_0123456789abcdef.json'), 'not json')
    await expect(store.tokens.list()).rejects.toThrow()
  })

  it('breaks a lock left behind by a crashed process', async () => {
    const store = new LocalMetadataStore(directory)
    const token = sampleToken()
    await store.tokens.create(token)
    const lockPath = join(directory, 'tokens', `${token.id}.json.lock`)
    await writeFile(lockPath, '')
    const { utimes } = await import('node:fs/promises')
    const old = new Date(Date.now() - 60_000)
    await utimes(lockPath, old, old)
    expect(await store.tokens.delete(token.id)).toBe(true)
  })
})
