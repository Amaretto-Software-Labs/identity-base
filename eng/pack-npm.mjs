import { execFileSync } from 'node:child_process'
import { cpSync, existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'

const [version, destination] = process.argv.slice(2)
if (!version || !destination) throw new Error('Provide a version and an output directory.')
const staging = mkdtempSync(join(tmpdir(), 'identity-pack-'))

function prepareManifest(path) {
  const pkg = JSON.parse(readFileSync(path, 'utf8'))
  pkg.version = version
  for (const group of [pkg.dependencies, pkg.peerDependencies]) {
    for (const dependency of Object.keys(group ?? {})) {
      if (dependency.startsWith('@identity-base/')) group[dependency] = version
    }
  }
  delete pkg.devDependencies
  delete pkg.scripts
  writeFileSync(path, JSON.stringify(pkg, null, 2) + '\n')
}

// Keep workspace file links and lockfiles unchanged. Only the staged copies go into tarballs.
try {
  for (const name of ['client-core', 'react-client', 'react-organizations', 'angular-client', 'angular-organizations']) {
    const source = resolve('packages/identity-' + name)
    const target = join(staging, name)
    for (const file of ['dist', 'package.json', 'README.md', 'LICENSE']) {
      if (existsSync(join(source, file))) cpSync(join(source, file), join(target, file), { recursive: true })
    }
    prepareManifest(join(target, 'package.json'))
    const angularManifest = join(target, 'dist/package.json')
    if (existsSync(angularManifest)) prepareManifest(angularManifest)
    execFileSync('npm', ['pack', '--ignore-scripts', '--silent', '--pack-destination', resolve(destination)], {
      cwd: target, stdio: 'inherit',
    })
  }
} finally {
  rmSync(staging, { recursive: true, force: true })
}
