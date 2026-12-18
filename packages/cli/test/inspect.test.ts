import type { PushInspection } from '../src/inspect.ts'
import type { Sandbox } from './helpers.ts'
import { Buffer } from 'node:buffer'
import { createHash, randomBytes } from 'node:crypto'
import { mkdir, readFile, rm, writeFile } from 'node:fs/promises'
import { join } from 'node:path'
import process from 'node:process'
import { afterEach, describe, expect, it } from 'vitest'
import { createRepository, createSandbox, git, runYunBox } from './helpers.ts'

const sandboxes: Sandbox[] = []
const zero = '0'.repeat(40)

async function fixture() {
  const sandbox = await createSandbox()
  sandboxes.push(sandbox)
  const repo = await createRepository(sandbox)
  return { sandbox, repo }
}

async function commit(sandbox: Sandbox, repo: string) {
  await git(sandbox, repo, 'add', '-A')
  await git(sandbox, repo, 'commit', '-qm', 'test(inspect): record fixture')
  return git(sandbox, repo, 'rev-parse', 'HEAD')
}

function pointer(bytes: number, name = 'asset') {
  const oid = createHash('sha256').update(name).digest('hex')
  return { oid, text: `version https://git-lfs.github.com/spec/v1\noid sha256:${oid}\nsize ${bytes}\n` }
}

afterEach(async () => {
  await Promise.all(sandboxes.splice(0).map(sandbox => sandbox.cleanup()))
})

describe('push inspection', () => {
  it('re-reads effective push limits on every hook invocation and excludes old payloads', async () => {
    const { sandbox, repo } = await fixture()
    const path = join(repo, 'asset.bin')
    await writeFile(path, pointer(1000000000, 'old').text)
    const base = await commit(sandbox, repo)
    await writeFile(path, pointer(2048, 'new').text)
    const tip = await commit(sandbox, repo)
    const input = `refs/heads/main ${tip} refs/heads/main ${base}\n`
    const check = () => runYunBox(sandbox, repo, ['inspect', '--push', '--stdin', '--json'], input)
    await git(sandbox, repo, 'config', '--global', 'yunbox.inspectLfsBytes', '1k')
    await git(sandbox, repo, 'config', '--local', 'yunbox.inspectLfsBytes', '2k')
    const allowed = await check()
    expect(allowed.code).toBe(0)
    expect(JSON.parse(allowed.stdout)).toMatchObject({
      changes: [{ beforeBytes: 1000000000, afterBytes: 2048 }],
      lfs: { candidateCount: 1, candidateBytes: 2048 },
    })
    await git(sandbox, repo, 'config', '--unset', 'yunbox.inspectLfsBytes')
    expect((await check()).code).toBe(1)
    await git(sandbox, repo, 'config', 'yunbox.inspectGitBytes', 'invalid')
    expect((await check()).code).toBe(2)
  })

  it('works offline without an LFS service and returns versioned JSON', async () => {
    const { sandbox, repo } = await fixture()
    await writeFile(join(repo, 'small.txt'), 'hello\n')
    await commit(sandbox, repo)
    const result = await runYunBox(sandbox, repo, ['inspect', '--push', '--json'])
    const report = JSON.parse(result.stdout) as PushInspection
    expect(result.code).toBe(0)
    expect(result.stderr).toBe('')
    expect(report.schemaVersion).toBe(1)
    expect(report.git.packBytes).toBeGreaterThan(0)
    expect(report.git.packComplete).toBe(true)
    expect(report.git.files[0]).toMatchObject({ bytes: 6, paths: ['small.txt'] })
    expect(report.lfs).toMatchObject({ candidateCount: 0, candidateBytes: 0, uploadBytes: null, remoteChecked: false })
    expect(report.warnings.join(' ')).toContain('upstream')
  })

  it('keeps unique paths and versions when identical content reappears', async () => {
    const { sandbox, repo } = await fixture()
    const names = Array.from({ length: 100 }, (_, i) => `copy-${i}.txt`).sort()
    await Promise.all(names.map(name => writeFile(join(repo, name), 'shared')))
    await commit(sandbox, repo)
    const first = join(repo, names[0]!)
    await writeFile(first, 'changed')
    await commit(sandbox, repo)
    await writeFile(first, 'shared')
    await commit(sandbox, repo)
    const result = await runYunBox(sandbox, repo, ['inspect', '--push', '--json'])
    const report = JSON.parse(result.stdout) as PushInspection
    expect(report.git.files.find(file => file.bytes === 6)?.paths).toEqual(names)
    expect(report.changes.find(change => change.path === names[0])).toMatchObject({ versions: 2, pushBytes: 13 })
  })

  it('separates Git bytes and LFS payloads and retains deleted historical versions', async () => {
    const { sandbox, repo } = await fixture()
    const asset = pointer(64 * 1024)
    await writeFile(join(repo, 'asset.psd'), asset.text)
    await writeFile(join(repo, 'alias.psd'), asset.text)
    await writeFile(join(repo, 'bundle.bin'), randomBytes(32 * 1024))
    await commit(sandbox, repo)
    await writeFile(join(repo, 'bundle.bin'), randomBytes(8 * 1024))
    await rm(join(repo, 'asset.psd'))
    await commit(sandbox, repo)
    await writeFile(join(repo, 'bundle.bin'), randomBytes(128 * 1024))
    await writeFile(join(repo, 'untracked.bin'), randomBytes(128 * 1024))
    await git(sandbox, repo, 'add', 'bundle.bin')
    const result = await runYunBox(sandbox, repo, ['inspect', '--push', '--json', '--git-limit', '1g', '--lfs-limit', '32k', '--file-limit', '16k'])
    const report = JSON.parse(result.stdout) as PushInspection
    expect(result.code).toBe(1)
    expect(report.git.exceedsLimit).toBe(false)
    expect(report.git.files.map(file => file.bytes)).toEqual([32 * 1024, 8 * 1024])
    expect(report.git.pointerBytes).toBe(Buffer.byteLength(asset.text))
    expect(report.git.blobBytes).toBe(40 * 1024 + Buffer.byteLength(asset.text))
    expect(report.lfs.exceedsLimit).toBe(true)
    expect(report.lfs.files).toEqual([{ oid: asset.oid, bytes: 64 * 1024, paths: ['alias.psd', 'asset.psd'], exceedsFileLimit: true }])
    expect(result.stdout).not.toContain('untracked.bin')
  })

  it('reports each changed path with its status, sizes before and after, and uploaded versions', async () => {
    const { sandbox, repo } = await fixture()
    await writeFile(join(repo, 'edited.bin'), randomBytes(1000))
    await writeFile(join(repo, 'removed.txt'), 'old\n')
    await writeFile(join(repo, 'art.psd'), pointer(4096, 'v1').text)
    const base = await commit(sandbox, repo)
    await writeFile(join(repo, 'edited.bin'), randomBytes(3000))
    await writeFile(join(repo, 'art.psd'), pointer(8192, 'v2').text)
    await writeFile(join(repo, 'scratch.bin'), randomBytes(5000))
    await rm(join(repo, 'removed.txt'))
    await commit(sandbox, repo)
    await writeFile(join(repo, 'edited.bin'), randomBytes(2000))
    await writeFile(join(repo, 'added.txt'), 'new\n')
    await rm(join(repo, 'scratch.bin'))
    await commit(sandbox, repo)
    const result = await runYunBox(sandbox, repo, ['inspect', '--push', '--base', base, '--json', '--file-limit', '4k'])
    const report = JSON.parse(result.stdout) as PushInspection
    const blob = (ref: string) => git(sandbox, repo, 'rev-parse', ref)
    expect(report.changes).toEqual([
      { path: 'art.psd', status: 'modified', storage: 'lfs', beforeBytes: 4096, afterBytes: 8192, beforeOid: pointer(4096, 'v1').oid, afterOid: pointer(8192, 'v2').oid, versions: 1, pushBytes: 8192, exceedsFileLimit: true },
      { path: 'edited.bin', status: 'modified', storage: 'git', beforeBytes: 1000, afterBytes: 2000, beforeOid: await blob(`${base}:edited.bin`), afterOid: await blob('HEAD:edited.bin'), versions: 2, pushBytes: 5000, exceedsFileLimit: false },
      { path: 'scratch.bin', status: 'transient', storage: 'git', beforeBytes: null, afterBytes: null, beforeOid: null, afterOid: null, versions: 1, pushBytes: 5000, exceedsFileLimit: true },
      { path: 'added.txt', status: 'added', storage: 'git', beforeBytes: null, afterBytes: 4, beforeOid: null, afterOid: await blob('HEAD:added.txt'), versions: 1, pushBytes: 4, exceedsFileLimit: false },
      { path: 'removed.txt', status: 'deleted', storage: 'git', beforeBytes: 4, afterBytes: null, beforeOid: await blob(`${base}:removed.txt`), afterOid: null, versions: 0, pushBytes: 0, exceedsFileLimit: false },
    ])
    const text = await runYunBox(sandbox, repo, ['inspect', '--push', '--base', base, '--file-limit', '4k'])
    expect(text.stdout).toContain('[超限] 修改')
    expect(text.stdout).toContain('"edited.bin"')
    expect(text.stdout).toContain('1000 B → 1.95 KiB（+1000 B）  2 个版本')
    expect(text.stdout).toContain('临时')
    // Nothing of a deleted path is uploaded, so the ranking leaves it out.
    expect(text.stdout).not.toContain('removed.txt')
  })

  it('asks before an exceeded push and blocks when nobody can confirm', async () => {
    const { sandbox, repo } = await fixture()
    await writeFile(join(repo, 'big.bin'), randomBytes(8192))
    await commit(sandbox, repo)
    const blocked = await runYunBox(sandbox, repo, ['inspect', '--push', '--file-limit', '4k', '--confirm'])
    expect(blocked.code).toBe(1)
    expect(blocked.stdout).toContain('"big.bin"')
    expect(blocked.stderr).toContain('无法请求确认')
    expect((await runYunBox(sandbox, repo, ['inspect', '--push', '--confirm'])).code).toBe(0)
    const json = await runYunBox(sandbox, repo, ['inspect', '--push', '--confirm', '--json'])
    expect(json.code).toBe(2)
    expect(JSON.parse(json.stdout).error.message).toContain('--confirm')
  })

  it('excludes the supplied base from both Git and LFS ranges', async () => {
    const { sandbox, repo } = await fixture()
    await writeFile(join(repo, 'old.bin'), randomBytes(32 * 1024))
    await writeFile(join(repo, 'old.psd'), pointer(500 * 1024).text)
    const base = await commit(sandbox, repo)
    await writeFile(join(repo, 'new.txt'), 'new\n')
    await commit(sandbox, repo)
    const result = await runYunBox(sandbox, repo, ['inspect', '--push', '--base', base, '--json'])
    const report = JSON.parse(result.stdout) as PushInspection
    expect(result.code).toBe(0)
    expect(report.git.files.map(file => file.paths)).toEqual([['new.txt']])
    expect(report.lfs.candidateCount).toBe(0)
  })

  it('uses advertised Git history for a new branch but keeps conservative LFS candidates', async () => {
    const { sandbox, repo } = await fixture()
    await writeFile(join(repo, 'old.bin'), randomBytes(32 * 1024))
    await writeFile(join(repo, 'asset.psd'), pointer(64 * 1024).text)
    await writeFile(join(repo, 'edited.txt'), 'before\n')
    await commit(sandbox, repo)
    const remote = join(sandbox.root, 'remote.git')
    await git(sandbox, repo, 'init', '--bare', '-q', remote)
    await git(sandbox, repo, 'push', remote, 'HEAD:refs/heads/main')
    await writeFile(join(repo, 'small.txt'), 'small\n')
    await writeFile(join(repo, 'edited.txt'), 'after\n')
    const tip = await commit(sandbox, repo)
    const input = `refs/heads/feature ${tip} refs/heads/feature ${zero}\n`
    const result = await runYunBox(sandbox, repo, ['inspect', '--push', '--stdin', '--remote', remote, '--json'], input + input)
    const report = JSON.parse(result.stdout) as PushInspection
    expect(result.code).toBe(0)
    expect(report.git.files.map(file => file.paths).sort()).toEqual([['edited.txt'], ['small.txt']])
    expect(report.changes.find(change => change.path === 'edited.txt')).toMatchObject({ status: 'modified', beforeBytes: 7, afterBytes: 6, versions: 1, pushBytes: 6 })
    expect(report.changes.some(change => change.path === 'old.bin')).toBe(false)
    expect(report.lfs.candidateCount).toBe(1)
    expect(report.lfs.candidateBytes).toBe(64 * 1024)
    expect(report.changes.find(change => change.path === 'asset.psd')).toMatchObject({ versions: 1, pushBytes: 64 * 1024 })
  })

  it('excludes history already on another remote branch when updating an existing branch', async () => {
    const { sandbox, repo } = await fixture()
    await writeFile(join(repo, 'common.txt'), 'common\n')
    const common = await commit(sandbox, repo)
    await writeFile(join(repo, 'old-pr.txt'), 'old PR\n')
    const oldTip = await commit(sandbox, repo)
    const remote = join(sandbox.root, 'remote.git')
    await git(sandbox, repo, 'init', '--bare', '-q', remote)
    await git(sandbox, repo, 'push', remote, 'HEAD:refs/heads/feature')

    await git(sandbox, repo, 'checkout', '-qb', 'dev', common)
    await writeFile(join(repo, 'shared.bin'), randomBytes(1024 * 1024))
    const asset = pointer(64 * 1024)
    await writeFile(join(repo, 'shared.psd'), asset.text)
    await commit(sandbox, repo)
    await git(sandbox, repo, 'push', remote, 'HEAD:refs/heads/dev')
    await writeFile(join(repo, 'new-pr.txt'), 'new PR\n')
    const tip = await commit(sandbox, repo)
    const input = `refs/heads/feature ${tip} refs/heads/feature ${oldTip}\n`
    const args = ['inspect', '--push', '--stdin', '--json', '--remote']

    const checked = await runYunBox(sandbox, repo, [...args, remote], input)
    const report = JSON.parse(checked.stdout) as PushInspection
    expect(checked.code).toBe(0)
    expect(report.git.packBytes).toBeLessThan(900 * 1024)
    expect(report.git.files.map(file => file.paths)).toEqual([['new-pr.txt']])
    expect(report.lfs.candidateCount).toBe(1)
    expect(report.lfs.files[0]?.oid).toBe(asset.oid)

    const unavailable = await runYunBox(sandbox, repo, [...args, join(sandbox.root, 'missing.git')], input)
    const conservative = JSON.parse(unavailable.stdout) as PushInspection
    expect(unavailable.code).toBe(1)
    expect(conservative.git.packBytes).toBeGreaterThan(900 * 1024)
    expect(conservative.warnings.join(' ')).toContain('无法读取远端引用')
  })

  it('requires fetch for a missing remote tip, then reports only the incremental changes', async () => {
    const { sandbox, repo } = await fixture()
    await writeFile(join(repo, 'edited.txt'), 'before\n')
    const base = await commit(sandbox, repo)
    const remote = join(sandbox.root, 'remote')
    await git(sandbox, sandbox.root, 'clone', '-q', repo, remote)
    await writeFile(join(remote, 'remote.txt'), 'remote-only\n')
    const remoteTip = await commit(sandbox, remote)
    await writeFile(join(repo, 'edited.txt'), 'after\n')
    const tip = await commit(sandbox, repo)
    const input = `refs/heads/other ${tip} refs/heads/other ${base}\nrefs/heads/main ${tip} refs/heads/main ${remoteTip}\n`
    const refs = await git(sandbox, repo, 'show-ref')
    const missing = await runYunBox(sandbox, repo, ['inspect', '--push', '--stdin', '--remote', remote, '--json'], input)
    expect(missing.code).toBe(2)
    expect(JSON.parse(missing.stdout)).toMatchObject({ status: 'error', error: { message: expect.stringContaining('git fetch') } })
    expect(missing.stdout).not.toContain('packBytes')
    expect(await git(sandbox, repo, 'show-ref')).toBe(refs)
    await git(sandbox, repo, 'fetch', remote, 'main:refs/remotes/test/main')
    const checked = await runYunBox(sandbox, repo, ['inspect', '--push', '--stdin', '--json'], input)
    const report = JSON.parse(checked.stdout) as PushInspection
    expect(checked.code).toBe(0)
    expect(report.changes).toEqual([expect.objectContaining({ path: 'edited.txt', status: 'modified', beforeBytes: 7, afterBytes: 6 })])
    const explicit = await runYunBox(sandbox, repo, ['inspect', '--push', '--base', remoteTip, '--json'])
    expect(report.git.packBytes).toBe(JSON.parse(explicit.stdout).git.packBytes)
  })

  it('distinguishes raw file content from the delta-compressed pack', async () => {
    const { sandbox, repo } = await fixture()
    const content = randomBytes(128 * 1024)
    await writeFile(join(repo, 'edited.bin'), content)
    const base = await commit(sandbox, repo)
    content[4096] = content[4096]! ^ 1
    await writeFile(join(repo, 'edited.bin'), content)
    await commit(sandbox, repo)
    const result = await runYunBox(sandbox, repo, ['inspect', '--push', '--base', base, '--json'])
    const report = JSON.parse(result.stdout) as PushInspection
    expect(report.git.packBytes).toBeLessThan(content.length / 10)
    expect(report.changes[0]).toMatchObject({ beforeBytes: content.length, afterBytes: content.length, pushBytes: content.length })
    const text = await runYunBox(sandbox, repo, ['inspect', '--push', '--base', base])
    expect(text.stdout).toContain('Git 增量上传')
    expect(text.stdout).toContain('原始内容 128.0 KiB')
    expect(text.stdout).not.toContain('上传 128.0 KiB')
  })

  it('supports opt-in confirmation for under-budget pushes and preserves the default', async () => {
    const { sandbox, repo } = await fixture()
    await writeFile(join(repo, 'small.txt'), 'small\n')
    await commit(sandbox, repo)
    expect((await runYunBox(sandbox, repo, ['inspect', '--push', '--confirm'])).code).toBe(0)
    const always = await runYunBox(sandbox, repo, ['inspect', '--push', '--confirm-always'])
    expect(always.code).toBe(1)
    expect(always.stderr).toContain('无法请求确认')
    expect(always.stderr).not.toContain('超限推送')
    await git(sandbox, repo, 'config', 'yunbox.confirmMode', 'always')
    expect((await runYunBox(sandbox, repo, ['inspect', '--push', '--confirm'])).code).toBe(1)
    expect((await runYunBox(sandbox, repo, ['inspect', '--push', '--confirm', '--confirm-mode', 'exceeded'])).code).toBe(0)
    expect((await runYunBox(sandbox, repo, ['inspect', '--push', '--json'])).code).toBe(0)
    expect((await runYunBox(sandbox, repo, ['inspect', '--push', '--confirm-always', '--json'])).code).toBe(2)
    expect((await runYunBox(sandbox, repo, ['inspect', '--push', '--confirm-always', '--confirm-mode', 'exceeded'])).code).toBe(2)
    await git(sandbox, repo, 'config', 'yunbox.confirmMode', 'invalid')
    expect((await runYunBox(sandbox, repo, ['inspect', '--push', '--confirm'])).code).toBe(2)
  })

  it('handles deletions and an empty hook stream without inspecting HEAD', async () => {
    const { sandbox, repo } = await fixture()
    for (const input of ['', `refs/heads/old ${zero} refs/heads/old ${'a'.repeat(40)}\n`]) {
      const result = await runYunBox(sandbox, repo, ['inspect', '--push', '--stdin', '--json'], input)
      const report = JSON.parse(result.stdout) as PushInspection
      expect(result.code).toBe(0)
      expect(report.git.packBytes).toBe(0)
      expect(report.git.files).toEqual([])
      expect(report.lfs.candidateBytes).toBe(0)
    }
  })

  // Windows file names cannot contain quotes or control characters.
  it.skipIf(process.platform === 'win32')('keeps full JSON details while limiting terminal rankings and escaping paths', async () => {
    const { sandbox, repo } = await fixture()
    const unusualPath = '素材 "one"\n\t\x1B.bin'
    await writeFile(join(repo, unusualPath), randomBytes(4096))
    await writeFile(join(repo, 'smaller.bin'), randomBytes(2048))
    await commit(sandbox, repo)
    const json = await runYunBox(sandbox, repo, ['inspect', '--push', '--top', '1', '--json'])
    expect((JSON.parse(json.stdout) as PushInspection).git.files).toHaveLength(2)
    expect((JSON.parse(json.stdout) as PushInspection).git.files[0]?.paths).toEqual([unusualPath])
    const text = await runYunBox(sandbox, repo, ['inspect', '--push', '--top', '1'])
    expect(text.stdout).toContain(JSON.stringify(unusualPath))
    expect(text.stdout).not.toContain('smaller.bin')
    expect(text.stdout).not.toContain('\x1B')
  })

  it('enforces separate total and per-file budgets, including compressible files', async () => {
    const { sandbox, repo } = await fixture()
    await writeFile(join(repo, 'compressible.txt'), 'x'.repeat(64 * 1024))
    await commit(sandbox, repo)
    await git(sandbox, repo, 'config', 'yunbox.inspectFileBytes', '32k')
    const result = await runYunBox(sandbox, repo, ['inspect', '--push', '--json'])
    const report = JSON.parse(result.stdout) as PushInspection
    expect(result.code).toBe(1)
    expect(report.git.exceedsLimit).toBe(false)
    expect(report.git.files[0]?.exceedsFileLimit).toBe(true)
    const overridden = await runYunBox(sandbox, repo, ['inspect', '--push', '--file-limit', '64KiB', '--json'])
    expect(overridden.code).toBe(0)
  })

  it('caps pack estimation and still reports large file sizes', async () => {
    const { sandbox, repo } = await fixture()
    await writeFile(join(repo, 'large.bin'), randomBytes(11 * 1024 * 1024))
    await commit(sandbox, repo)
    const result = await runYunBox(sandbox, repo, ['inspect', '--push', '--json'])
    const report = JSON.parse(result.stdout) as PushInspection
    expect(result.code).toBe(1)
    expect(report.git.packComplete).toBe(false)
    expect(report.git.packBytes).toBe(10 * 1024 * 1024 + 1)
    expect(report.git.files[0]?.bytes).toBe(11 * 1024 * 1024)
  })

  it('accepts pointers produced by real git-lfs without reading cached payloads', async () => {
    const { sandbox, repo } = await fixture()
    await git(sandbox, repo, 'lfs', 'install', '--local')
    await git(sandbox, repo, 'lfs', 'track', '*.bin')
    await writeFile(join(repo, 'real.bin'), randomBytes(2048))
    await commit(sandbox, repo)
    await rm(join(repo, '.git', 'lfs', 'objects'), { recursive: true, force: true })
    const result = await runYunBox(sandbox, repo, ['inspect', '--push', '--json'])
    const report = JSON.parse(result.stdout) as PushInspection
    expect(result.code).toBe(0)
    expect(report.lfs.candidateBytes).toBe(2048)
    expect(report.lfs.files[0]?.paths).toEqual(['real.bin'])
    expect(report.git.files.some(file => file.paths.includes('real.bin'))).toBe(false)
  })

  it('identifies LFS versions by payload oid, so they can be read from the local LFS store', async () => {
    const { sandbox, repo } = await fixture()
    await git(sandbox, repo, 'lfs', 'install', '--local')
    await git(sandbox, repo, 'lfs', 'track', '*.png')
    const before = randomBytes(2048)
    const after = randomBytes(3072)
    await writeFile(join(repo, 'logo.png'), before)
    const base = await commit(sandbox, repo)
    await writeFile(join(repo, 'logo.png'), after)
    await commit(sandbox, repo)
    const result = await runYunBox(sandbox, repo, ['inspect', '--push', '--base', base, '--json'])
    const change = (JSON.parse(result.stdout) as PushInspection).changes.find(change => change.path === 'logo.png')!
    expect(change).toMatchObject({ status: 'modified', storage: 'lfs', beforeBytes: 2048, afterBytes: 3072 })
    const stored = (oid: string) => readFile(join(repo, '.git', 'lfs', 'objects', oid.slice(0, 2), oid.slice(2, 4), oid))
    expect(await stored(change.beforeOid!)).toEqual(before)
    expect(await stored(change.afterOid!)).toEqual(after)
  })

  it('returns JSON errors without echoing credentials or invalid parameter values', async () => {
    const { sandbox, repo } = await fixture()
    for (const args of [
      ['--unknown=https://user:secret@example.test/a?token=secret'],
      ['--git-limit', 'NaN'],
      ['--stdin', '--base', 'HEAD'],
      ['--base', '--bad-ref'],
    ]) {
      const result = await runYunBox(sandbox, repo, ['inspect', '--push', '--json', ...args])
      expect(result.code).toBe(2)
      expect(JSON.parse(result.stdout)).toMatchObject({ schemaVersion: 1, status: 'error' })
      expect(result.stdout + result.stderr).not.toContain('secret')
      expect(result.stderr).toBe('')
    }
    const invalid = await runYunBox(sandbox, repo, ['inspect', '--push', '--stdin', '--json'], 'invalid input')
    expect(invalid.code).toBe(2)
    expect(JSON.parse(invalid.stdout).status).toBe('error')
  })

  it('fails on malformed LFS sizes instead of silently undercounting them', async () => {
    const { sandbox, repo } = await fixture()
    await writeFile(join(repo, 'bad.psd'), pointer(123).text.replace('size 123', 'size -1'))
    await commit(sandbox, repo)
    const result = await runYunBox(sandbox, repo, ['inspect', '--push', '--json'])
    expect(result.code).toBe(2)
    expect(JSON.parse(result.stdout).error.message).toContain('LFS 指针')
  })

  it('warns when sparse packing resends existing remote blobs on directory moves', async () => {
    const { sandbox, repo } = await fixture()
    await mkdir(join(repo, 'apps/site/public/works'), { recursive: true })
    await writeFile(join(repo, 'apps/site/public/works/art.bin'), randomBytes(200 * 1024))
    const base = await commit(sandbox, repo)
    await mkdir(join(repo, 'demo/public/works'), { recursive: true })
    await git(sandbox, repo, 'mv', 'apps/site/public/works/art.bin', 'demo/public/works/art.bin')
    await commit(sandbox, repo)

    const sparse = await runYunBox(sandbox, repo, ['inspect', '--push', '--base', base, '--git-limit', '64k', '--json'])
    const sparseReport = JSON.parse(sparse.stdout) as PushInspection
    expect(sparse.code).toBe(1)
    expect(sparseReport.git.exceedsLimit).toBe(true)
    expect(sparseReport.git.packBytes).toBeGreaterThanOrEqual(100 * 1024)
    expect(sparseReport.git.files).toEqual([])
    expect(sparseReport.warnings.join(' ')).toContain('pack.useSparse=false')

    await git(sandbox, repo, 'config', 'pack.useSparse', 'false')
    const nonSparse = await runYunBox(sandbox, repo, ['inspect', '--push', '--base', base, '--git-limit', '64k', '--json'])
    const nonSparseReport = JSON.parse(nonSparse.stdout) as PushInspection
    expect(nonSparse.code).toBe(0)
    expect(nonSparseReport.git.exceedsLimit).toBe(false)
    expect(nonSparseReport.git.packBytes).toBeLessThan(16 * 1024)
    expect(nonSparseReport.warnings.join(' ')).not.toContain('pack.useSparse=false')
  })
})
